using System.Collections.Concurrent;
using System.Threading.Channels;
using MongoDB.Driver;
using QuanLyBanDienThoai.Models;

namespace QuanLyBanDienThoai.Services;

/// <summary>Quản lý hộp thư hỗ trợ & tư vấn khách hàng real-time (SSE) trên MongoDB (Collection: support_chats).</summary>
public sealed class SupportChatService(MongoDbContext db)
{
    private readonly ConcurrentDictionary<Guid, ChatSubscription> _subscriptions = new();

    public List<SupportConversation> Conversations() => db.SupportChats
        .Find(FilterDefinition<SupportChatDocument>.Empty)
        .ToList()
        .Where(c => c.Messages.Count > 0)
        .Select(c =>
        {
            var last = c.Messages[^1];
            var unread = c.Messages.Count(m => m.Id > c.AdminRead && m.Role == "User");
            return new SupportConversation(c.Id, c.Name, last.Text,
                new DateTimeOffset(DateTime.SpecifyKind(last.At, DateTimeKind.Utc)), unread);
        })
        .OrderByDescending(x => x.UpdatedAt)
        .ToList();

    public bool Exists(string id) => db.SupportChats.Find(x => x.Id == id).Any();
    public void NotifyChanged(string accountId) => Publish(accountId);

    public List<SupportMessage> Messages(string id, long after = 0, long? before = null)
    {
        var doc = db.SupportChats.Find(x => x.Id == id).FirstOrDefault();
        if (doc == null) return [];
        return doc.Messages
            .Where(x => x.Id > after && (before == null || x.Id < before))
            .TakeLast(before != null || after == 0 ? 50 : 200)
            .Select(MapMessage)
            .ToList();
    }

    public int Unread(string id)
    {
        var doc = db.SupportChats.Find(x => x.Id == id).FirstOrDefault();
        if (doc == null) return 0;
        return doc.Messages.Count(x => x.Id > doc.CustomerRead && x.Role == "Admin");
    }

    public SupportChatState State(string id)
    {
        var doc = db.SupportChats.Find(x => x.Id == id).FirstOrDefault();
        return new SupportChatState(doc?.ContextVersion ?? 0, MapContext(doc?.Context));
    }

    public void SelectContext(string id, string name, bool admin, SupportContext? context, string clientId)
    {
        lock (MongoDbContext.SyncLock)
        {
            var doc = db.SupportChats.Find(x => x.Id == id).FirstOrDefault();
            if (context == null && doc == null) return;
            doc ??= CreateConversation(id, name, admin);

            var role = admin ? "Admin" : "User";
            if (doc.Messages.Any(x => x.ClientId == clientId && x.Role == role)) return;
            var current = MapContext(doc.Context);
            if (current?.Kind == context?.Kind && current?.ReferenceId == context?.ReferenceId) return;

            var nextId = (doc.Messages.LastOrDefault()?.Id ?? 0) + 1;
            var text = context == null
                ? "Đã bỏ nội dung đang tư vấn."
                : context.Kind == "Product" ? "Đã chọn sản phẩm cần tư vấn." : "Đã chọn đơn hàng cần hỗ trợ.";

            var ctxDoc = ToContextDoc(context);
            doc.Context = ctxDoc;
            doc.ContextVersion = nextId;
            doc.UpdatedAt = DateTime.UtcNow;
            doc.Messages.Add(new SupportMessageDoc
            {
                Id = nextId,
                Role = role,
                Name = name,
                ClientId = clientId,
                Text = text,
                At = DateTime.UtcNow,
                Kind = context == null ? "ContextCleared" : "Context",
                Context = ctxDoc
            });

            db.SupportChats.ReplaceOne(x => x.Id == doc.Id, doc, new ReplaceOptions { IsUpsert = true });
        }
        Publish(id);
    }

    public SupportMessage Send(string id, string name, bool admin, string text, string clientId, SupportContext? currentContext, long? contextVersion = null)
    {
        SupportMessage result;
        lock (MongoDbContext.SyncLock)
        {
            var doc = db.SupportChats.Find(x => x.Id == id).FirstOrDefault() ?? CreateConversation(id, name, admin);
            var role = admin ? "Admin" : "User";
            var duplicate = doc.Messages.FirstOrDefault(x => x.ClientId == clientId && x.Role == role);
            if (duplicate != null) return MapMessage(duplicate);

            if (contextVersion.HasValue && contextVersion != doc.ContextVersion)
                throw new InvalidOperationException("Nội dung tư vấn vừa thay đổi. Hãy kiểm tra thẻ phía trên rồi gửi lại; tin nhắn của bạn vẫn được giữ.");

            var msg = new SupportMessageDoc
            {
                Id = (doc.Messages.LastOrDefault()?.Id ?? 0) + 1,
                Role = role,
                Name = name,
                ClientId = clientId,
                Text = text.Trim(),
                At = DateTime.UtcNow,
                Kind = "Text",
                Context = ToContextDoc(currentContext)
            };
            doc.Messages.Add(msg);
            doc.UpdatedAt = msg.At;

            db.SupportChats.ReplaceOne(x => x.Id == doc.Id, doc, new ReplaceOptions { IsUpsert = true });
            result = MapMessage(msg);
        }
        Publish(id);
        return result;
    }

    public void MarkRead(string id, bool admin, long through)
    {
        lock (MongoDbContext.SyncLock)
        {
            var doc = db.SupportChats.Find(x => x.Id == id).FirstOrDefault();
            if (doc == null) return;
            var last = doc.Messages.LastOrDefault()?.Id ?? 0;
            var nextVal = Math.Min(through, last);
            if (admin)
            {
                db.SupportChats.UpdateOne(x => x.Id == id,
                    Builders<SupportChatDocument>.Update.Set(x => x.AdminRead, Math.Max(doc.AdminRead, nextVal)));
            }
            else
            {
                db.SupportChats.UpdateOne(x => x.Id == id,
                    Builders<SupportChatDocument>.Update.Set(x => x.CustomerRead, Math.Max(doc.CustomerRead, nextVal)));
            }
        }
    }

    public ChatSubscription Subscribe(string accountId, bool admin)
    {
        if (_subscriptions.Values.Count(x => x.AccountId == accountId) >= 8)
            throw new InvalidOperationException("Bạn đang mở quá nhiều cửa sổ chat.");
        var id = Guid.NewGuid();
        var subscription = new ChatSubscription(accountId, admin, () => _subscriptions.TryRemove(id, out _));
        _subscriptions[id] = subscription;
        return subscription;
    }

    private void Publish(string conversationId)
    {
        foreach (var subscription in _subscriptions.Values)
            if (subscription.IsAdmin || subscription.AccountId == conversationId)
                subscription.Channel.Writer.TryWrite(conversationId);
    }

    private static SupportChatDocument CreateConversation(string id, string name, bool admin)
    {
        if (admin) throw new InvalidOperationException("Cuộc hội thoại không còn tồn tại.");
        return new SupportChatDocument { Id = id, Name = name, UpdatedAt = DateTime.UtcNow };
    }

    private static SupportContextDoc? ToContextDoc(SupportContext? c) => c == null ? null : new()
    {
        Kind = c.Kind,
        ReferenceId = c.ReferenceId,
        Title = c.Title,
        Image = c.Image,
        Description = c.Description,
        Amount = c.Amount,
        Status = c.Status,
        Available = c.Available,
        UpdatedAt = c.UpdatedAt.UtcDateTime,
        ChangedBy = c.ChangedBy
    };

    private static SupportContext? MapContext(SupportContextDoc? c) => c == null ? null : new(
        c.Kind, c.ReferenceId, c.Title, c.Image, c.Description, c.Amount, c.Status, c.Available,
        new DateTimeOffset(DateTime.SpecifyKind(c.UpdatedAt, DateTimeKind.Utc)), c.ChangedBy);

    private static SupportMessage MapMessage(SupportMessageDoc m) => new(
        m.Id, m.Role, m.Name, m.Text,
        new DateTimeOffset(DateTime.SpecifyKind(m.At, DateTimeKind.Utc)),
        m.ClientId, MapContext(m.Context), m.Kind);
}

public sealed class ChatSubscription(string accountId, bool admin, Action onDispose) : IDisposable
{
    public string AccountId { get; } = accountId;
    public bool IsAdmin { get; } = admin;
    public Channel<string> Channel { get; } = System.Threading.Channels.Channel.CreateBounded<string>(new BoundedChannelOptions(16) { FullMode = BoundedChannelFullMode.DropOldest });
    public void Dispose() { onDispose(); Channel.Writer.TryComplete(); }
}
