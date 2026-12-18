using System.Text.RegularExpressions;
using MongoDB.Driver;
using QuanLyBanDienThoai.Models;

namespace QuanLyBanDienThoai.Services;

/// <summary>Quản lý sổ mã máy IMEI / Serial trên MongoDB (Collection: stock_units).</summary>
public sealed class StockUnitService(MongoDbContext db, DienThoaiService phones)
{
    public List<StockUnit> GetAll() => db.StockUnits
        .Find(FilterDefinition<StockUnitDocument>.Empty)
        .SortByDescending(x => x.RegisteredAt)
        .ToList()
        .Select(Map)
        .ToList();

    public StockUnit? Lookup(string code)
    {
        var normalized = Normalize(code);
        var doc = FindByCode(db, normalized);
        return doc != null ? Map(doc) : null;
    }

    public void Register(RegisterStockUnitInput input, string employee)
    {
        lock (MongoDbContext.SyncLock)
        {
            var code = Normalize(input.Code);
            var alternate = string.IsNullOrWhiteSpace(input.AlternateCode) ? null : Normalize(input.AlternateCode);
            if (code == alternate || FindByCode(db, code) != null || (alternate != null && FindByCode(db, alternate) != null))
                throw new InvalidOperationException("IMEI/serial này đã được đăng ký. Mỗi máy và mã phụ chỉ được ghi nhận một lần.");

            var phone = phones.GetById(input.ProductId) ?? throw new InvalidOperationException("Phiên bản sản phẩm không còn tồn tại.");
            var registered = db.StockUnits.CountDocuments(x => x.ProductId == phone.MaSP && x.Status == "Available");
            if (registered >= phone.SoLuongTon)
                throw new InvalidOperationException("Số máy đã gắn mã đạt số lượng tồn kho khả dụng. Hãy đối chiếu tồn kho trước khi đăng ký thêm.");

            db.StockUnits.InsertOne(new StockUnitDocument
            {
                Code = code,
                AlternateCode = alternate,
                ProductId = phone.MaSP,
                ProductName = phone.TenSP,
                Status = "Available",
                RegisteredAt = DateTime.UtcNow,
                RegisteredBy = employee
            });
        }
    }

    public static string Normalize(string code)
    {
        var value = (code ?? "").Trim().ToUpperInvariant();
        if (!Regex.IsMatch(value, @"\A[A-Z0-9][A-Z0-9._/-]{2,79}\z"))
            throw new InvalidOperationException("Mã máy chưa hợp lệ. Quét IMEI/serial gồm 3–80 ký tự.");
        return value;
    }

    public void Unregister(string code)
    {
        lock (MongoDbContext.SyncLock)
        {
            var unit = FindByCode(db, Normalize(code)) ?? throw new InvalidOperationException("Mã máy không còn tồn tại.");
            if (unit.Status != "Available" || !string.IsNullOrEmpty(unit.Reference))
                throw new InvalidOperationException("Chỉ được gỡ mã chưa bán và chưa giữ cho đơn hàng.");
            db.StockUnits.DeleteOne(x => x.Code == unit.Code);
        }
    }

    internal static StockUnitDocument? FindByCode(MongoDbContext db, string normalizedCode)
    {
        return db.StockUnits.Find(x => x.Code == normalizedCode || x.AlternateCode == normalizedCode).FirstOrDefault();
    }

    internal static void ReserveForOrder(MongoDbContext db, string productId, int quantity, string orderId)
    {
        var available = db.StockUnits
            .Find(x => x.ProductId == productId && x.Status == "Available")
            .Limit(quantity)
            .ToList();

        foreach (var unit in available)
        {
            db.StockUnits.UpdateOne(x => x.Code == unit.Code, Builders<StockUnitDocument>.Update
                .Set(x => x.Status, "Reserved")
                .Set(x => x.Reference, orderId)
                .Set(x => x.Channel, "Online"));
        }
    }

    internal static void UpdateOrderUnits(MongoDbContext db, BuyerOrder order, string next)
    {
        var reserved = db.StockUnits.Find(x => x.Reference == order.Id && x.Status == "Reserved").ToList();
        if (reserved.Count == 0) return;

        var remainders = order.Items.ToDictionary(
            x => x.ProductId,
            x => x.Total - decimal.Floor(x.Total / x.Quantity) * x.Quantity,
            StringComparer.OrdinalIgnoreCase);

        foreach (var unit in reserved)
        {
            if (next == "Cancelled")
            {
                db.StockUnits.UpdateOne(x => x.Code == unit.Code, Builders<StockUnitDocument>.Update
                    .Set(x => x.Status, "Available")
                    .Set(x => x.Reference, "")
                    .Set(x => x.Channel, ""));
            }
            else if (next == "Delivered")
            {
                var item = order.Items.First(x => string.Equals(x.ProductId, unit.ProductId, StringComparison.OrdinalIgnoreCase));
                var extra = Math.Min(1, remainders[item.ProductId]);
                remainders[item.ProductId] -= extra;
                MarkSold(db, unit.Code, order.Id, "Online", decimal.Floor(item.Total / item.Quantity) + extra, "Đơn trực tuyến");
            }
        }
    }

    internal static void MarkSold(MongoDbContext db, string canonicalCode, string reference, string channel, decimal price, string employee)
    {
        db.StockUnits.UpdateOne(x => x.Code == canonicalCode, Builders<StockUnitDocument>.Update
            .Set(x => x.Status, "Sold")
            .Set(x => x.Reference, reference)
            .Set(x => x.Channel, channel)
            .Set(x => x.SoldAt, DateTime.UtcNow)
            .Set(x => x.SalePrice, price)
            .Set(x => x.Employee, employee));
    }

    private static StockUnit Map(StockUnitDocument d) => new(
        d.Code,
        d.AlternateCode,
        d.ProductId,
        d.ProductName,
        d.Status,
        new DateTimeOffset(DateTime.SpecifyKind(d.RegisteredAt, DateTimeKind.Utc)),
        d.Reference,
        d.Channel,
        d.SoldAt.HasValue ? new DateTimeOffset(DateTime.SpecifyKind(d.SoldAt.Value, DateTimeKind.Utc)) : null,
        d.SalePrice,
        d.Employee);
}
