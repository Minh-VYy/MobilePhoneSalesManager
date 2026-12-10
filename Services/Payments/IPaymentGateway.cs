using Microsoft.AspNetCore.Http;

namespace QuanLyBanDienThoai.Services.Payments;

/// <summary>Cổng thanh toán online. Tách interface để có thể thêm MoMo/PayOS mà không đổi nghiệp vụ đơn hàng.</summary>
public interface IPaymentGateway
{
    bool IsConfigured { get; }

    /// <summary>Tạo URL chuyển khách sang trang thanh toán, đã ký.</summary>
    string CreatePaymentUrl(PaymentRequest request);

    /// <summary>Đọc và kiểm tra chữ ký dữ liệu cổng thanh toán gửi về (ReturnUrl hoặc IPN).</summary>
    PaymentCallback ParseCallback(IQueryCollection query);

    /// <summary>Mô tả tiếng Việt cho mã phản hồi của cổng.</summary>
    string DescribeResponse(string? responseCode);
}

public sealed record PaymentRequest(
    string TxnRef,
    decimal Amount,
    string OrderInfo,
    string IpAddress,
    string ReturnUrl,
    DateTimeOffset CreatedAt,
    DateTimeOffset ExpiresAt);

public sealed record PaymentCallback(
    bool IsSignatureValid,
    string TxnRef,
    decimal? Amount,
    string ResponseCode,
    string TransactionStatus,
    string TransactionNo,
    string BankCode,
    string PayDate)
{
    public bool IsSuccess => ResponseCode == "00" && TransactionStatus == "00";
}

public enum PaymentSource { Return, Ipn }

public enum PaymentOutcome
{
    /// <summary>Thanh toán thành công, đơn đã tự xác nhận.</summary>
    Confirmed,
    /// <summary>Thanh toán thành công nhưng kho không đủ để tự xác nhận – chờ Admin.</summary>
    PaidAwaitingStock,
    /// <summary>Thanh toán thành công sau khi đơn đã hủy/hết hạn.</summary>
    PaidLate,
    /// <summary>Khách hủy hoặc giao dịch thất bại; đơn vẫn chờ thanh toán.</summary>
    Failed,
    InvalidSignature,
    OrderNotFound,
    InvalidAmount,
    Error
}

/// <summary>
/// Kết quả xử lý callback. <see cref="Outcome"/> phản ánh trạng thái thanh toán hiện tại của đơn
/// (kể cả khi callback bị gửi lặp); <see cref="RspCode"/>/<see cref="RspMessage"/> theo chuẩn phản hồi IPN của VNPay.
/// </summary>
public sealed record PaymentCallbackResult(
    PaymentOutcome Outcome,
    string RspCode,
    string RspMessage,
    string? OrderId = null,
    decimal? Amount = null,
    string? ResponseCode = null,
    string? ResponseDescription = null,
    string? TransactionNo = null)
{
    public bool IsPaid => Outcome is PaymentOutcome.Confirmed or PaymentOutcome.PaidAwaitingStock or PaymentOutcome.PaidLate;
}
