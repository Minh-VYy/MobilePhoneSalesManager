namespace QuanLyBanDienThoai.Services.Payments;

/// <summary>
/// Cấu hình VNPay (section "VnPay"). <see cref="TmnCode"/> và <see cref="HashSecret"/> là bí mật:
/// lưu bằng <c>dotnet user-secrets</c>, không ghi vào appsettings.json.
/// </summary>
public sealed class VnPayOptions
{
    public const string SectionName = "VnPay";

    public string BaseUrl { get; set; } = "https://sandbox.vnpaytest.vn/paymentv2/vpcpay.html";
    public string Version { get; set; } = "2.1.0";
    public string Locale { get; set; } = "vn";
    public string TmnCode { get; set; } = "";
    public string HashSecret { get; set; } = "";

    /// <summary>Thời gian khách được thanh toán kể từ khi đặt đơn.</summary>
    public int ExpireMinutes { get; set; } = 15;

    /// <summary>Thời gian chờ thêm sau hạn thanh toán trước khi tự hủy đơn (phòng kết quả VNPay về chậm).</summary>
    public int ExpiryGraceMinutes { get; set; } = 2;

    /// <summary>Địa chỉ public của website (ví dụ URL tunnel). Để trống thì dùng địa chỉ của request hiện tại.</summary>
    public string PublicBaseUrl { get; set; } = "";

    public bool IsConfigured => !string.IsNullOrWhiteSpace(TmnCode) && !string.IsNullOrWhiteSpace(HashSecret);
}

