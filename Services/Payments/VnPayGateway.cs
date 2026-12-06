using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;

namespace QuanLyBanDienThoai.Services.Payments;

/// <summary>
/// Cổng VNPay (API phiên bản 2.1.0): tạo URL thanh toán đã ký và kiểm tra chữ ký dữ liệu trả về.
/// Chữ ký = HMAC-SHA512(HashSecret, chuỗi query các tham số vnp_* sắp xếp theo khóa, URL-encode).
/// </summary>
public sealed class VnPayGateway(IOptions<VnPayOptions> options) : IPaymentGateway
{
    private const string SecureHashKey = "vnp_SecureHash";
    private const string SecureHashTypeKey = "vnp_SecureHashType";
    private const string DateFormat = "yyyyMMddHHmmss";
    private static readonly TimeSpan VietnamOffset = TimeSpan.FromHours(7);

    private VnPayOptions Settings => options.Value;

    public bool IsConfigured => Settings.IsConfigured;

    public string CreatePaymentUrl(PaymentRequest request)
    {
        if (!IsConfigured) throw new InvalidOperationException("Chưa cấu hình VNPay (TmnCode/HashSecret).");

        var parameters = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["vnp_Version"] = Settings.Version,
            ["vnp_Command"] = "pay",
            ["vnp_TmnCode"] = Settings.TmnCode,
            ["vnp_Amount"] = ToGatewayAmount(request.Amount),
            ["vnp_CurrCode"] = "VND",
            ["vnp_TxnRef"] = request.TxnRef,
            ["vnp_OrderInfo"] = request.OrderInfo,
            ["vnp_OrderType"] = "other",
            ["vnp_Locale"] = Settings.Locale,
            ["vnp_ReturnUrl"] = request.ReturnUrl,
            ["vnp_IpAddr"] = request.IpAddress,
            ["vnp_CreateDate"] = request.CreatedAt.ToOffset(VietnamOffset).ToString(DateFormat, CultureInfo.InvariantCulture),
            ["vnp_ExpireDate"] = request.ExpiresAt.ToOffset(VietnamOffset).ToString(DateFormat, CultureInfo.InvariantCulture)
        };

        var query = BuildQuery(parameters);
        return $"{Settings.BaseUrl}?{query}&{SecureHashKey}={Sign(query)}";
    }

    public PaymentCallback ParseCallback(IQueryCollection query)
    {
        var parameters = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in query)
        {
            if (key.StartsWith("vnp_", StringComparison.Ordinal) && key is not (SecureHashKey or SecureHashTypeKey))
                parameters[key] = value.ToString();
        }

        var received = query[SecureHashKey].ToString();
        var valid = IsConfigured && received.Length > 0 && SignatureEquals(Sign(BuildQuery(parameters)), received);

        return new PaymentCallback(
            IsSignatureValid: valid,
            TxnRef: Get(parameters, "vnp_TxnRef"),
            Amount: long.TryParse(Get(parameters, "vnp_Amount"), NumberStyles.None, CultureInfo.InvariantCulture, out var amount) ? amount / 100m : null,
            ResponseCode: Get(parameters, "vnp_ResponseCode"),
            TransactionStatus: Get(parameters, "vnp_TransactionStatus"),
            TransactionNo: Get(parameters, "vnp_TransactionNo"),
            BankCode: Get(parameters, "vnp_BankCode"),
            PayDate: Get(parameters, "vnp_PayDate"));
    }

    public string DescribeResponse(string? responseCode) => responseCode switch
    {
        "00" => "Giao dịch thành công.",
        "07" => "Trừ tiền thành công nhưng giao dịch bị nghi ngờ gian lận.",
        "09" => "Thẻ/tài khoản chưa đăng ký dịch vụ Internet Banking.",
        "10" => "Xác thực thông tin thẻ/tài khoản sai quá 3 lần.",
        "11" => "Đã hết hạn chờ thanh toán.",
        "12" => "Thẻ/tài khoản bị khóa.",
        "13" => "Nhập sai mật khẩu xác thực giao dịch (OTP).",
        "24" => "Bạn đã hủy giao dịch.",
        "51" => "Tài khoản không đủ số dư.",
        "65" => "Tài khoản đã vượt hạn mức giao dịch trong ngày.",
        "75" => "Ngân hàng thanh toán đang bảo trì.",
        "79" => "Nhập sai mật khẩu thanh toán quá số lần quy định.",
        null or "" => "Không nhận được kết quả giao dịch.",
        _ => $"Giao dịch không thành công (mã {responseCode})."
    };

    // ───────────────────────────── Ký & kiểm tra ─────────────────────────────

    /// <summary>Nối các cặp key=value đã URL-encode theo thứ tự khóa; bỏ giá trị rỗng (giống thư viện mẫu của VNPay).</summary>
    private static string BuildQuery(SortedDictionary<string, string> parameters) => string.Join('&', parameters
        .Where(x => !string.IsNullOrEmpty(x.Value))
        .Select(x => $"{WebUtility.UrlEncode(x.Key)}={WebUtility.UrlEncode(x.Value)}"));

    private string Sign(string data)
    {
        var hash = HMACSHA512.HashData(Encoding.UTF8.GetBytes(Settings.HashSecret), Encoding.UTF8.GetBytes(data));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    /// <summary>So sánh chữ ký theo thời gian cố định, không phân biệt hoa/thường.</summary>
    private static bool SignatureEquals(string expected, string received) => CryptographicOperations.FixedTimeEquals(
        Encoding.ASCII.GetBytes(expected),
        Encoding.ASCII.GetBytes(received.Trim().ToLowerInvariant()));

    private static string ToGatewayAmount(decimal amount)
    {
        if (amount <= 0 || amount != decimal.Truncate(amount)) throw new InvalidOperationException("Số tiền thanh toán phải là số nguyên dương (VND).");
        return (amount * 100).ToString("0", CultureInfo.InvariantCulture);
    }

    private static string Get(IReadOnlyDictionary<string, string> parameters, string key) =>
        parameters.TryGetValue(key, out var value) ? value : string.Empty;
}

