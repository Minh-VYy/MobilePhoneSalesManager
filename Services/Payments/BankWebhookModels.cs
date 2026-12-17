namespace QuanLyBanDienThoai.Services.Payments;

/// <summary>
/// Cấu hình Webhook nhận biến động số dư ngân hàng (tương thích SePay / Casso / Postman).
/// Header xác thực: <c>Authorization: Apikey &lt;ApiKey&gt;</c> hoặc <c>X-Api-Key: &lt;ApiKey&gt;</c>.
/// </summary>
public sealed class BankWebhookOptions
{
    public const string SectionName = "BankWebhook";

    public string ApiKey { get; set; } = "PHONESTORE-WEBHOOK-2026";

    public bool IsConfigured => !string.IsNullOrWhiteSpace(ApiKey);
}

/// <summary>Payload JSON chuẩn SePay (đồng thời hỗ trợ các trường rút gọn khi test bằng Postman).</summary>
public sealed class BankWebhookPayload
{
    public long? Id { get; set; }
    public string? Gateway { get; set; }
    public string? TransactionDate { get; set; }
    public string? AccountNumber { get; set; }
    public string? Code { get; set; }
    public string? Content { get; set; }
    public string? Description { get; set; }
    public string? TransferType { get; set; } = "in";
    public decimal? TransferAmount { get; set; }
    public decimal? Amount { get; set; }
    public string? ReferenceCode { get; set; }
    public string? TransactionId { get; set; }
    public string? OrderId { get; set; }

    public decimal EffectiveAmount => TransferAmount ?? Amount ?? 0m;
    public string EffectiveReference => !string.IsNullOrWhiteSpace(ReferenceCode)
        ? ReferenceCode.Trim()
        : !string.IsNullOrWhiteSpace(TransactionId)
            ? TransactionId.Trim()
            : Id.HasValue ? $"SEPAY-{Id.Value}" : "";
    public string EffectiveContent => string.Join(" ", new[] { Code, Content, Description }.Where(s => !string.IsNullOrWhiteSpace(s)));
}

public sealed record BankWebhookResult(
    int HttpStatus,
    bool Success,
    string Code,
    string Message,
    string? OrderId = null,
    decimal? ExpectedAmount = null,
    decimal? ReceivedAmount = null,
    string? OrderStatus = null,
    string? PaymentStatus = null,
    string? TransactionNo = null,
    string? BankName = null,
    bool AlreadyPaid = false,
    bool Ignored = false);
