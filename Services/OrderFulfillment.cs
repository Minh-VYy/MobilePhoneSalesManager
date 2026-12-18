using MongoDB.Driver;
using QuanLyBanDienThoai.Models;

namespace QuanLyBanDienThoai.Services;

/// <summary>
/// Áp dụng chuyển trạng thái đơn online lên các collection MongoDB (orders, products, stock_units) trong cùng khóa đồng bộ.
/// </summary>
public static class OrderFulfillment
{
    public static bool HasStockFor(MongoDbContext db, BuyerOrder order)
    {
        foreach (var group in order.Items.GroupBy(x => x.ProductId, StringComparer.OrdinalIgnoreCase))
        {
            var prod = db.Products.Find(x => x.MaSP == group.Key).FirstOrDefault();
            if (prod == null || prod.SoLuongTon < group.Sum(x => x.Quantity)) return false;
        }
        return true;
    }

    public static void Apply(MongoDbContext db, OrderDocument doc, BuyerOrder order, string next)
    {
        if (next == "Confirmed" || (order.Status == "Confirmed" && next == "Cancelled"))
        {
            // Kiểm tra trước toàn bộ dòng sản phẩm để không trừ dở dang nếu thiếu tồn
            if (next == "Confirmed")
            {
                foreach (var group in order.Items.GroupBy(x => x.ProductId, StringComparer.OrdinalIgnoreCase))
                {
                    var product = db.Products.Find(x => x.MaSP == group.Key).FirstOrDefault()
                        ?? throw new InvalidOperationException("Sản phẩm trong đơn không còn tồn tại.");
                    if (product.SoLuongTon < group.Sum(x => x.Quantity))
                        throw new InvalidOperationException("Kho không đủ hàng để xác nhận đơn. Hãy kiểm tra lại tồn kho.");
                }
            }

            foreach (var item in order.Items)
            {
                var delta = next == "Confirmed" ? -item.Quantity : item.Quantity;
                var res = db.Products.UpdateOne(
                    Builders<ProductDocument>.Filter.Eq(x => x.MaSP, item.ProductId),
                    Builders<ProductDocument>.Update
                        .Inc(x => x.SoLuongTon, delta)
                        .Set(x => x.UpdatedAt, DateTime.UtcNow));
                if (res.MatchedCount == 0)
                    throw new InvalidOperationException("Sản phẩm trong đơn không còn tồn tại.");

                if (next == "Confirmed")
                    StockUnitService.ReserveForOrder(db, item.ProductId, item.Quantity, order.Id);
            }
        }

        StockUnitService.UpdateOrderUnits(db, order, next);
        AppendStatus(doc, next);
    }

    public static void AppendStatus(OrderDocument doc, string next)
    {
        doc.Status = next;
        doc.History.Add(new OrderHistoryDoc { Status = next, At = DateTime.UtcNow });
    }
}
