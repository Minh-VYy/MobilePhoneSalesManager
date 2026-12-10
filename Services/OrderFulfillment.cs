using System.Xml.Linq;
using QuanLyBanDienThoai.Models;

namespace QuanLyBanDienThoai.Services;

/// <summary>
/// Áp dụng chuyển trạng thái đơn online lên dữ liệu thương mại (đơn, tồn kho, mã máy) trong cùng một giao dịch
/// <see cref="PrivateXmlStore.UpdateCommerce"/>. Dùng chung cho Admin duyệt đơn COD và VNPay tự xác nhận.
/// </summary>
public static class OrderFulfillment
{
    /// <summary>Kho còn đủ để xác nhận toàn bộ đơn hay không (kiểm tra trước, không thay đổi dữ liệu).</summary>
    public static bool HasStockFor(BuyerOrder order, XElement products) => order.Items
        .GroupBy(x => x.ProductId, StringComparer.OrdinalIgnoreCase)
        .All(group => FindProduct(products, group.Key) is { } product && ((int?)product.Element("SoLuongTon") ?? 0) >= group.Sum(x => x.Quantity));

    /// <summary>
    /// Xác nhận: trừ tồn và giữ mã máy. Hủy đơn đã xác nhận: hoàn tồn và giải phóng mã máy.
    /// Ném <see cref="InvalidOperationException"/> nếu không đủ tồn – giao dịch gọi phía ngoài sẽ không được lưu.
    /// </summary>
    public static void Apply(XElement element, BuyerOrder order, string next, XElement products, XElement units)
    {
        if (next == "Confirmed" || (order.Status == "Confirmed" && next == "Cancelled"))
        {
            foreach (var item in order.Items)
            {
                var product = FindProduct(products, item.ProductId) ?? throw new InvalidOperationException("Sản phẩm trong đơn không còn tồn tại.");
                var stock = (int?)product.Element("SoLuongTon") ?? 0;
                var remaining = checked(stock - (next == "Confirmed" ? item.Quantity : -item.Quantity));
                if (remaining < 0) throw new InvalidOperationException("Kho không đủ hàng để xác nhận đơn. Hãy kiểm tra lại tồn kho.");
                product.SetElementValue("SoLuongTon", remaining);
                if (next == "Confirmed") StockUnitService.ReserveForOrder(units, item.ProductId, item.Quantity, order.Id);
            }
        }
        StockUnitService.UpdateOrderUnits(units, order, next);
        AppendStatus(element, next);
    }

    /// <summary>Đặt trạng thái mới và ghi mốc vào lịch sử đơn.</summary>
    public static void AppendStatus(XElement element, string next)
    {
        element.SetElementValue("Status", next);
        element.Element("History")!.Add(new XElement("Event", new XAttribute("status", next), new XAttribute("at", DateTimeOffset.UtcNow.ToString("O"))));
    }

    private static XElement? FindProduct(XElement products, string productId) =>
        products.Elements("DienThoai").FirstOrDefault(x => (string?)x.Element("MaSP") == productId);
}

