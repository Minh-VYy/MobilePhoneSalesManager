using Microsoft.Extensions.Options;
using MongoDB.Driver;
using QuanLyBanDienThoai.Models;
using QuanLyBanDienThoai.Services.Payments;

namespace QuanLyBanDienThoai.Services;

/// <summary>Quản lý đơn đặt hàng trực tuyến trên MongoDB (Collection: orders).</summary>
public sealed class CustomerOrderService(
    MongoDbContext db,
    DienThoaiService phones,
    PhoneDetailService details,
    SupportChatService chat,
    VoucherService vouchers,
    IOptions<VnPayOptions> vnPay,
    BankAccountService bankAccounts)
{
    public List<BuyerOrder> GetAll(string? accountId = null)
    {
        var filter = accountId == null
            ? FilterDefinition<OrderDocument>.Empty
            : Builders<OrderDocument>.Filter.Eq(x => x.AccountId, accountId);

        return db.Orders.Find(filter)
            .SortByDescending(x => x.CreatedAt)
            .ToList()
            .Select(Map)
            .ToList();
    }

    public BuyerOrder? Get(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        var doc = db.Orders.Find(x => x.Id == id).FirstOrDefault();
        return doc == null ? null : Map(doc);
    }

    public HashSet<string> PurchasedProductIds(string accountId) => GetAll(accountId)
        .Where(x => x.Status == "Delivered")
        .SelectMany(x => x.Items)
        .Where(x => x.Quantity > 0)
        .Select(x => x.ProductId)
        .ToHashSet(StringComparer.OrdinalIgnoreCase);

    public BuyerOrder? DeliveredPurchase(string accountId, string productId) => GetAll(accountId)
        .FirstOrDefault(x => x.Status == "Delivered" && x.Items.Any(i => i.Quantity > 0 && string.Equals(i.ProductId, productId, StringComparison.OrdinalIgnoreCase)));

    public bool IsOnlinePaymentAvailable => vnPay.Value.IsConfigured;
    public bool IsBankTransferAvailable => bankAccounts.GetActive().Count > 0;

    public BuyerOrder Create(string accountId, CustomerOrderRequestModel input)
    {
        if (!Guid.TryParse(input.CheckoutToken, out _) || input.Items.Count is < 1 or > 20 || input.Items.Any(x => x.Quantity is < 1 or > 20))
            throw new InvalidOperationException("Giỏ hàng chưa hợp lệ. Mỗi đơn có tối đa 20 mẫu, mỗi mẫu tối đa 20 máy.");
        if (!PaymentMethods.IsValid(input.PaymentMethod))
            throw new InvalidOperationException("Chọn phương thức thanh toán hợp lệ.");
        if (input.PaymentMethod == PaymentMethods.VnPay && !IsOnlinePaymentAvailable)
            throw new InvalidOperationException("Thanh toán VNPay hiện chưa sẵn sàng. Vui lòng chọn thanh toán khi nhận hàng (COD) hoặc chuyển khoản QR.");

        BankAccountModel? chosenBank = null;
        if (input.PaymentMethod == PaymentMethods.VietQr)
        {
            var activeBanks = bankAccounts.GetActive();
            if (activeBanks.Count == 0)
                throw new InvalidOperationException("Cửa hàng chưa cấu hình tài khoản ngân hàng nhận QR. Vui lòng chọn phương thức thanh toán khác.");
            chosenBank = activeBanks.FirstOrDefault(x => string.Equals(x.Id, input.BankAccountId, StringComparison.OrdinalIgnoreCase))
                         ?? activeBanks.FirstOrDefault(x => x.IsDefault)
                         ?? activeBanks[0];
        }

        BuyerOrder createdOrder;
        lock (MongoDbContext.SyncLock)
        {
            var existing = db.Orders.Find(x => x.AccountId == accountId && x.CheckoutToken == input.CheckoutToken).FirstOrDefault();
            if (existing != null) return Map(existing);

            var quote = Quote(accountId, input.Items, input.VoucherCode);
            var now = DateTimeOffset.UtcNow;
            var total = quote.Lines.Sum(x => x.Total);
            var orderDoc = new OrderDocument
            {
                Id = $"DH-{now:yyyyMMdd}-{Guid.NewGuid().ToString("N")[..10].ToUpperInvariant()}",
                AccountId = accountId,
                CheckoutToken = input.CheckoutToken,
                CreatedAt = now.UtcDateTime,
                CustomerName = input.CustomerName.Trim(),
                Phone = input.Phone,
                Address = input.Address.Trim(),
                Note = input.Note?.Trim() ?? "",
                Status = "Pending",
                VoucherCode = quote.VoucherCode,
                VoucherTitle = quote.VoucherTitle,
                Items = quote.Lines.Select(item => new OrderItemDoc
                {
                    ProductId = item.ProductId,
                    Name = item.Name,
                    Image = item.Image,
                    Options = item.Options,
                    UnitPrice = item.UnitPrice,
                    Quantity = item.Quantity,
                    DiscountAmount = item.DiscountAmount
                }).ToList(),
                History = [new OrderHistoryDoc { Status = "Pending", At = now.UtcDateTime }],
                Payment = ToPaymentDoc(NewPayment(input.PaymentMethod, total, now, chosenBank?.Id))
            };

            db.Orders.InsertOne(orderDoc);
            createdOrder = Map(orderDoc);
        }

        chat.NotifyChanged(accountId);
        return createdOrder;
    }

    public CheckoutQuote Quote(string accountId, List<CustomerOrderRequestItem> requested, string? voucherCode)
    {
        if (requested.Count is < 1 or > 20 || requested.Any(x => x.Quantity is < 1 or > 20))
            throw new InvalidOperationException("Mỗi đơn có từ 1 đến 20 phiên bản, mỗi phiên bản tối đa 20 máy.");

        lock (MongoDbContext.SyncLock)
        {
            var products = phones.GetAll().ToDictionary(x => x.MaSP, StringComparer.OrdinalIgnoreCase);
            var lines = requested.GroupBy(x => x.ProductId, StringComparer.OrdinalIgnoreCase).Select(group =>
            {
                var quantity = group.Sum(x => x.Quantity);
                if (!products.TryGetValue(group.Key ?? "", out var phone) || quantity > Math.Min(20, phone.SoLuongTon))
                    throw new InvalidOperationException("Một sản phẩm đã hết hàng hoặc không đủ số lượng. Hãy cập nhật lại giỏ hàng.");
                var meta = details.GetProductMetadata(phone.MaSP);
                return new BuyerOrderItem
                {
                    ProductId = phone.MaSP,
                    Name = phone.TenSP,
                    Image = phone.HinhAnh,
                    UnitPrice = phone.GiaBan,
                    Quantity = quantity,
                    Options = $"{meta?.ColorName} · {phone.ThongSo.BoNhoTrong} · Bảo hành {meta?.WarrantyMonths ?? 0} tháng"
                };
            }).ToList();
            return vouchers.Apply(accountId, voucherCode, lines);
        }
    }

    public void ChangeStatus(string id, string next, string? ownerId = null)
    {
        var accountId = "";
        lock (MongoDbContext.SyncLock)
        {
            var doc = db.Orders.Find(x => x.Id == id).FirstOrDefault();
            if (doc == null || (ownerId != null && doc.AccountId != ownerId))
                throw new InvalidOperationException("Không tìm thấy đơn hàng.");

            var order = Map(doc);
            accountId = order.AccountId;
            if (ownerId != null) EnsureCustomerCanCancel(order, next);
            if (!BuyerOrder.NextStatuses(order.Status).Contains(next))
                throw new InvalidOperationException("Trạng thái đơn hàng đã thay đổi. Vui lòng tải lại để xem thông tin mới.");
            if (ownerId == null) EnsureAdminCanApply(order, next);

            OrderFulfillment.Apply(db, doc, order, next);
            if (next == "Cancelled" && order.Payment.IsAwaiting)
                doc.Payment.Status = PaymentStatuses.Cancelled;

            db.Orders.ReplaceOne(x => x.Id == doc.Id, doc);
        }
        chat.NotifyChanged(accountId);
    }

    public int ExpireOverdueOnlinePayments(DateTimeOffset now)
    {
        var cutoff = (now - TimeSpan.FromMinutes(Math.Max(0, vnPay.Value.ExpiryGraceMinutes))).UtcDateTime;
        var notified = new List<string>();

        lock (MongoDbContext.SyncLock)
        {
            var overdue = db.Orders.Find(x =>
                x.Status == "Pending" &&
                x.Payment.Method == PaymentMethods.VnPay &&
                x.Payment.Status == PaymentStatuses.Unpaid &&
                x.Payment.ExpiresAt != null &&
                x.Payment.ExpiresAt <= cutoff).ToList();

            if (overdue.Count == 0) return 0;

            foreach (var doc in overdue)
            {
                OrderFulfillment.AppendStatus(doc, "Cancelled");
                doc.Payment.Status = PaymentStatuses.Expired;
                db.Orders.ReplaceOne(x => x.Id == doc.Id, doc);
                notified.Add(doc.AccountId);
            }
        }

        foreach (var accountId in notified.Distinct()) chat.NotifyChanged(accountId);
        return notified.Count;
    }

    public void ConfirmBankTransfer(string id)
    {
        var accountId = "";
        lock (MongoDbContext.SyncLock)
        {
            var doc = db.Orders.Find(x => x.Id == id).FirstOrDefault()
                ?? throw new InvalidOperationException("Không tìm thấy đơn hàng.");
            var order = Map(doc);
            accountId = order.AccountId;

            if (!order.Payment.IsBankTransfer)
                throw new InvalidOperationException("Đơn hàng này không sử dụng phương thức chuyển khoản QR.");
            if (order.Payment.IsPaid)
                throw new InvalidOperationException("Đơn hàng này đã được xác nhận thanh toán trước đó.");
            if (order.Status != "Pending")
                throw new InvalidOperationException("Chỉ có thể xác nhận chuyển khoản cho đơn đang chờ xác nhận.");

            doc.Payment.Status = PaymentStatuses.Paid;
            doc.Payment.PaidAt = DateTime.UtcNow;
            OrderFulfillment.Apply(db, doc, order, "Confirmed");
            db.Orders.ReplaceOne(x => x.Id == doc.Id, doc);
        }
        chat.NotifyChanged(accountId);
    }

    private OrderPayment NewPayment(string method, decimal amount, DateTimeOffset now, string? bankAccountId = null) => method switch
    {
        PaymentMethods.VnPay => new OrderPayment { Method = PaymentMethods.VnPay, Status = PaymentStatuses.Unpaid, Amount = amount, ExpiresAt = now.AddMinutes(Math.Max(1, vnPay.Value.ExpireMinutes)) },
        PaymentMethods.VietQr => new OrderPayment { Method = PaymentMethods.VietQr, Status = PaymentStatuses.Unpaid, Amount = amount, BankAccountId = bankAccountId },
        _ => OrderPayment.CodFor(amount)
    };

    private static void EnsureCustomerCanCancel(BuyerOrder order, string next)
    {
        if (order.Status != "Pending" || next != "Cancelled")
            throw new InvalidOperationException("Chỉ có thể hủy đơn đang chờ xác nhận. Hãy nhắn hỗ trợ nếu cần thay đổi đơn đã xác nhận.");
        if (!order.CanCustomerCancel)
            throw new InvalidOperationException("Đơn đã thanh toán online nên không thể tự hủy. Hãy nhắn hỗ trợ để được xử lý.");
    }

    private static void EnsureAdminCanApply(BuyerOrder order, string next)
    {
        if (order.AdminNextStatuses.Contains(next)) return;
        throw new InvalidOperationException(next == "Confirmed"
            ? "Đơn VNPay chưa được thanh toán. Hệ thống sẽ tự xác nhận khi khách thanh toán thành công."
            : "Đơn đã thanh toán online. Chức năng hủy và hoàn tiền chưa được hỗ trợ.");
    }

    internal static OrderPaymentDoc ToPaymentDoc(OrderPayment p) => new()
    {
        Method = p.Method,
        Status = p.Status,
        BankAccountId = p.BankAccountId,
        Amount = p.Amount,
        ExpiresAt = p.ExpiresAt?.UtcDateTime,
        PaidAt = p.PaidAt?.UtcDateTime,
        Attempts = p.Attempts.Select(a => new PaymentAttemptDoc
        {
            TxnRef = a.TxnRef,
            CreatedAt = a.CreatedAt.UtcDateTime,
            ResponseCode = a.ResponseCode ?? "",
            TransactionStatus = a.TransactionStatus ?? "",
            TransactionNo = a.TransactionNo ?? "",
            BankCode = a.BankCode ?? "",
            PayDate = a.PayDate ?? "",
            Source = a.Source ?? "",
            ProcessedAt = a.ProcessedAt?.UtcDateTime
        }).ToList()
    };

    internal static BuyerOrder Map(OrderDocument d) => new()
    {
        Id = d.Id,
        AccountId = d.AccountId,
        CreatedAt = new DateTimeOffset(DateTime.SpecifyKind(d.CreatedAt, DateTimeKind.Utc)),
        Status = d.Status,
        CustomerName = d.CustomerName,
        Phone = d.Phone,
        Address = d.Address,
        Note = d.Note,
        VoucherCode = d.VoucherCode,
        VoucherTitle = d.VoucherTitle,
        Items = d.Items.Select(i => new BuyerOrderItem
        {
            ProductId = i.ProductId,
            Name = i.Name,
            Image = i.Image,
            Options = i.Options,
            UnitPrice = i.UnitPrice,
            Quantity = i.Quantity,
            DiscountAmount = i.DiscountAmount
        }).ToList(),
        History = d.History.Select(e => new OrderEvent(e.Status, new DateTimeOffset(DateTime.SpecifyKind(e.At, DateTimeKind.Utc)))).ToList(),
        Payment = new OrderPayment
        {
            Method = d.Payment.Method,
            Status = d.Payment.Status,
            BankAccountId = d.Payment.BankAccountId,
            Amount = d.Payment.Amount,
            ExpiresAt = d.Payment.ExpiresAt.HasValue ? new DateTimeOffset(DateTime.SpecifyKind(d.Payment.ExpiresAt.Value, DateTimeKind.Utc)) : null,
            PaidAt = d.Payment.PaidAt.HasValue ? new DateTimeOffset(DateTime.SpecifyKind(d.Payment.PaidAt.Value, DateTimeKind.Utc)) : null,
            Attempts = d.Payment.Attempts.Select(a => new PaymentAttempt
            {
                TxnRef = a.TxnRef,
                CreatedAt = new DateTimeOffset(DateTime.SpecifyKind(a.CreatedAt, DateTimeKind.Utc)),
                ResponseCode = a.ResponseCode,
                TransactionStatus = a.TransactionStatus,
                TransactionNo = a.TransactionNo,
                BankCode = a.BankCode,
                PayDate = a.PayDate,
                Source = a.Source,
                ProcessedAt = a.ProcessedAt.HasValue ? new DateTimeOffset(DateTime.SpecifyKind(a.ProcessedAt.Value, DateTimeKind.Utc)) : null
            }).ToList()
        }
    };
}
