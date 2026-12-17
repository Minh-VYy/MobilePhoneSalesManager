namespace QuanLyBanDienThoai.Models;

/// <summary>Phương thức thanh toán của đơn online.</summary>
public static class PaymentMethods
{
    public const string Cod = "COD";
    public const string VnPay = "VNPAY";
    public const string VietQr = "VIETQR";

    public static bool IsValid(string? method) => method is Cod or VnPay or VietQr;
}

/// <summary>Trạng thái thanh toán, tách riêng khỏi trạng thái xử lý đơn.</summary>
public static class PaymentStatuses
{
    /// <summary>Thu tiền khi giao hàng.</summary>
    public const string Cod = "Cod";
    /// <summary>Đơn VNPay đang chờ khách thanh toán.</summary>
    public const string Unpaid = "Unpaid";
    /// <summary>VNPay xác nhận đã thanh toán.</summary>
    public const string Paid = "Paid";
    /// <summary>Quá hạn thanh toán, đơn đã được hệ thống tự hủy.</summary>
    public const string Expired = "Expired";
    /// <summary>Đơn chưa thanh toán bị hủy thủ công.</summary>
    public const string Cancelled = "Cancelled";
    /// <summary>VNPay báo thành công sau khi đơn đã hủy/hết hạn – cần cửa hàng xử lý thủ công.</summary>
    public const string PaidLate = "PaidLate";

    public static string Label(string status) => status switch
    {
        Cod => "Thanh toán khi nhận hàng",
        Unpaid => "Chờ thanh toán",
        Paid => "Đã thanh toán",
        Expired => "Hết hạn thanh toán",
        Cancelled => "Không thanh toán",
        PaidLate => "Đã thanh toán sau khi đơn hủy – cần xử lý",
        _ => status
    };
}

/// <summary>Thông tin thanh toán lưu trong phần tử &lt;Payment&gt; của đơn.</summary>
public sealed class OrderPayment
{
    public string Method { get; set; } = PaymentMethods.Cod;
    public string Status { get; set; } = PaymentStatuses.Cod;
    /// <summary>Số tiền cần thanh toán, chốt tại thời điểm tạo đơn.</summary>
    public decimal Amount { get; set; }
    public DateTimeOffset? ExpiresAt { get; set; }
    public DateTimeOffset? PaidAt { get; set; }
    public string? BankAccountId { get; set; }
    public List<PaymentAttempt> Attempts { get; set; } = [];

    public bool IsOnline => Method == PaymentMethods.VnPay;
    public bool IsBankTransfer => Method == PaymentMethods.VietQr;
    public bool IsPaid => Status is PaymentStatuses.Paid or PaymentStatuses.PaidLate;
    public bool IsAwaiting => Status == PaymentStatuses.Unpaid;
    public string MethodLabel => Method switch
    {
        PaymentMethods.VnPay => "VNPay",
        PaymentMethods.VietQr => "Chuyển khoản QR",
        _ => "COD"
    };
    public string MethodDescription => Method switch
    {
        PaymentMethods.VnPay => "Thanh toán online qua VNPay",
        PaymentMethods.VietQr => "Chuyển khoản ngân hàng qua mã VietQR",
        _ => "Thanh toán khi nhận hàng (COD)"
    };
    public string StatusLabel => PaymentStatuses.Label(Status);
    public PaymentAttempt? SuccessfulAttempt => Attempts.LastOrDefault(x => x.IsSuccess);

    /// <summary>Đơn cũ không có &lt;Payment&gt; được hiểu là COD.</summary>
    public static OrderPayment CodFor(decimal amount) => new() { Amount = amount };
}

/// <summary>Một lần chuyển khách sang cổng thanh toán (mỗi lần có mã giao dịch riêng).</summary>
public sealed class PaymentAttempt
{
    public string TxnRef { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    public string? ResponseCode { get; set; }
    public string? TransactionStatus { get; set; }
    public string? TransactionNo { get; set; }
    public string? BankCode { get; set; }
    public string? PayDate { get; set; }
    /// <summary>Nguồn ghi nhận kết quả: Return (trình duyệt quay về) hoặc IPN (VNPay gọi máy chủ).</summary>
    public string? Source { get; set; }
    public DateTimeOffset? ProcessedAt { get; set; }

    public bool IsProcessed => ProcessedAt.HasValue;
    public bool IsSuccess => ResponseCode == "00" && TransactionStatus == "00";
}

