using System.ComponentModel.DataAnnotations;
using System.Globalization;

namespace QuanLyBanDienThoai.Models;

public sealed record BankCatalogItem(string Code, string Bin, string ShortName, string FullName);

public sealed class BankAccountModel
{
    public string Id { get; set; } = "";
    public string BankCode { get; set; } = "MB";
    public string BankName { get; set; } = "";
    public string Bin { get; set; } = "";
    public string AccountNumber { get; set; } = "";
    public string AccountName { get; set; } = "";
    public string Branch { get; set; } = "";
    public string Label { get; set; } = "";
    public string QrTemplate { get; set; } = "compact2";
    public string CustomQrImage { get; set; } = "";
    public bool IsDefault { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    public bool HasCustomQr => !string.IsNullOrWhiteSpace(CustomQrImage);
    public bool SupportsVietQr => !string.Equals(BankCode, "OTHER", StringComparison.OrdinalIgnoreCase)
        && (!string.IsNullOrWhiteSpace(Bin) || !string.IsNullOrWhiteSpace(BankCode))
        && !string.IsNullOrWhiteSpace(AccountNumber);

    /// <summary>Tạo URL mã VietQR động (NAPAS 247) tự điền sẵn số tiền và nội dung chuyển khoản.</summary>
    public string BuildVietQrUrl(decimal amount = 0, string? transferContent = null)
    {
        if (!SupportsVietQr) return "";
        var bankId = !string.IsNullOrWhiteSpace(Bin) ? Bin : BankCode;
        var tpl = QrTemplate is "compact2" or "compact" or "qr_only" or "print" ? QrTemplate : "compact2";
        var baseUrl = $"https://img.vietqr.io/image/{Uri.EscapeDataString(bankId)}-{Uri.EscapeDataString(AccountNumber)}-{Uri.EscapeDataString(tpl)}.png";

        var query = new List<string>();
        if (amount > 0)
        {
            query.Add("amount=" + decimal.Truncate(amount).ToString("0", CultureInfo.InvariantCulture));
        }
        if (!string.IsNullOrWhiteSpace(transferContent))
        {
            query.Add("addInfo=" + Uri.EscapeDataString(transferContent.Trim()));
        }
        if (!string.IsNullOrWhiteSpace(AccountName))
        {
            query.Add("accountName=" + Uri.EscapeDataString(AccountName.Trim()));
        }

        return query.Count > 0 ? $"{baseUrl}?{string.Join("&", query)}" : baseUrl;
    }

    /// <summary>Trả về ảnh QR ưu tiên (ảnh QR riêng nếu đã upload, ngược lại sinh VietQR động).</summary>
    public string ResolveQrImageUrl(decimal amount = 0, string? transferContent = null) =>
        HasCustomQr ? CustomQrImage : BuildVietQrUrl(amount, transferContent);
}

public sealed class BankAccountInput
{
    public string? Id { get; set; }

    [Required(ErrorMessage = "Vui lòng chọn ngân hàng.")]
    [StringLength(32)]
    public string BankCode { get; set; } = "MB";

    [StringLength(120)]
    public string? CustomBankName { get; set; }

    [Required(ErrorMessage = "Vui lòng nhập số tài khoản ngân hàng.")]
    [RegularExpression(@"^[A-Za-z0-9]{4,32}$", ErrorMessage = "Số tài khoản gồm 4–32 ký tự chữ hoặc số (không khoảng trắng).")]
    public string AccountNumber { get; set; } = "";

    [Required(ErrorMessage = "Vui lòng nhập tên chủ tài khoản.")]
    [StringLength(120, MinimumLength = 2, ErrorMessage = "Tên chủ tài khoản từ 2–120 ký tự.")]
    public string AccountName { get; set; } = "";

    [StringLength(120)]
    public string? Branch { get; set; }

    [StringLength(120)]
    public string? Label { get; set; }

    [RegularExpression("compact2|compact|qr_only|print", ErrorMessage = "Mẫu VietQR không hợp lệ.")]
    public string QrTemplate { get; set; } = "compact2";

    public string? ExistingCustomQrImage { get; set; }
    public bool RemoveCustomQrImage { get; set; }
    public bool IsDefault { get; set; }
    public bool IsActive { get; set; } = true;
}
