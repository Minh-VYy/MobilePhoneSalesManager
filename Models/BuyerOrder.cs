namespace QuanLyBanDienThoai.Models;

public sealed class BuyerOrder
{
    public string Id { get; set; } = "";
    public string AccountId { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    public string Status { get; set; } = "Pending";
    public string CustomerName { get; set; } = "";
    public string Phone { get; set; } = "";
    public string Address { get; set; } = "";
    public string Note { get; set; } = "";
    public string VoucherCode { get; set; } = "";
    public string VoucherTitle { get; set; } = "";
    public List<BuyerOrderItem> Items { get; set; } = [];
    public List<OrderEvent> History { get; set; } = [];
    public OrderPayment Payment { get; set; } = new();
    public decimal Subtotal => Items.Sum(x => x.Subtotal);
    public decimal DiscountAmount => Items.Sum(x => x.DiscountAmount);
    public decimal Total => Items.Sum(x => x.Total);
    public string StatusLabel => StatusName(Status);
    public bool IsInProgress => Status is "Pending" or "Confirmed" or "Shipping";

    /// <summary>Khách chỉ tự hủy đơn đang chờ xác nhận và chưa thanh toán online.</summary>
    public bool CanCustomerCancel => Status == "Pending" && !Payment.IsPaid;

    /// <summary>Đơn VNPay còn trong hạn và chưa thanh toán thì được thanh toán lại.</summary>
    public bool CanPayOnline(DateTimeOffset now) => Status == "Pending" && Payment.IsOnline && Payment.IsAwaiting && Payment.ExpiresAt > now;

    /// <summary>Đơn Admin cần xử lý: COD chờ duyệt, hoặc VNPay đã trả tiền nhưng chưa tự xác nhận được (thiếu tồn).</summary>
    public bool NeedsAdminAction => Status == "Pending" && (!Payment.IsOnline || Payment.IsPaid);

    /// <summary>Đơn VNPay đã thanh toán nhưng chưa tự xác nhận được vì kho không đủ.</summary>
    public bool IsPaidAwaitingStock => Status == "Pending" && Payment.IsOnline && Payment.IsPaid;

    /// <summary>Bước tiếp theo Admin được phép: không duyệt đơn VNPay chưa trả tiền, không hủy đơn đã trả tiền (chưa hỗ trợ hoàn tiền).</summary>
    public string[] AdminNextStatuses => NextStatuses(Status).Where(next => next switch
    {
        "Confirmed" => !Payment.IsOnline || Payment.IsPaid,
        "Cancelled" => !Payment.IsPaid,
        _ => true
    }).ToArray();
    public static string StatusName(string status) => status switch
    {
        "Pending" => "Chờ xác nhận",
        "Confirmed" => "Đã xác nhận",
        "Shipping" => "Đang giao hàng",
        "Delivered" => "Đã giao hàng",
        "Cancelled" => "Đã hủy",
        _ => status
    };
    public static string[] NextStatuses(string status) => status switch
    {
        "Pending" => ["Confirmed", "Cancelled"],
        "Confirmed" => ["Shipping", "Cancelled"],
        "Shipping" => ["Delivered"],
        _ => []
    };
    public static string ActionName(string status) => status switch
    {
        "Confirmed" => "Xác nhận đơn hàng", "Shipping" => "Bắt đầu giao hàng", "Delivered" => "Xác nhận đã giao", "Cancelled" => "Hủy đơn hàng", _ => status
    };
}
public sealed class BuyerOrderItem
{
    public string ProductId { get; set; } = "";
    public string Name { get; set; } = "";
    public string Image { get; set; } = "";
    public string Options { get; set; } = "";
    public decimal UnitPrice { get; set; }
    public int Quantity { get; set; }
    public decimal DiscountAmount { get; set; }
    public decimal Subtotal => UnitPrice * Quantity;
    public decimal Total => Subtotal - DiscountAmount;
}
public sealed record OrderEvent(string Status, DateTimeOffset At);
