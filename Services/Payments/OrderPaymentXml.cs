using System.Globalization;
using System.Xml.Linq;
using QuanLyBanDienThoai.Models;

namespace QuanLyBanDienThoai.Services.Payments;

/// <summary>
/// Đọc/ghi phần tử &lt;Payment&gt; trong &lt;Order&gt; của BuyerOrders.xml.
/// Đơn cũ không có &lt;Payment&gt; được hiểu là COD.
/// </summary>
public static class OrderPaymentXml
{
    private const string PaymentTag = "Payment";

    public static OrderPayment Read(XElement order, decimal fallbackAmount)
    {
        if (order.Element(PaymentTag) is not { } payment) return OrderPayment.CodFor(fallbackAmount);

        return new OrderPayment
        {
            Method = (string?)payment.Attribute("method") ?? PaymentMethods.Cod,
            Status = (string?)payment.Attribute("status") ?? PaymentStatuses.Cod,
            Amount = (decimal?)payment.Element("Amount") ?? fallbackAmount,
            ExpiresAt = ParseDate((string?)payment.Element("ExpiresAt")),
            PaidAt = ParseDate((string?)payment.Element("PaidAt")),
            BankAccountId = (string?)payment.Attribute("bankAccountId"),
            Attempts = payment.Element("Attempts")?.Elements("Attempt").Select(ReadAttempt).ToList() ?? []
        };
    }

    public static XElement ToElement(OrderPayment payment) => new(PaymentTag,
        new XAttribute("method", payment.Method),
        new XAttribute("status", payment.Status),
        Optional("bankAccountId", payment.BankAccountId),
        new XElement("Amount", payment.Amount.ToString("0", CultureInfo.InvariantCulture)),
        payment.ExpiresAt is { } expires ? new XElement("ExpiresAt", expires.ToString("O")) : null,
        payment.PaidAt is { } paid ? new XElement("PaidAt", paid.ToString("O")) : null,
        new XElement("Attempts", payment.Attempts.Select(ToElement)));

    /// <summary>Ghi đè toàn bộ &lt;Payment&gt; của đơn bằng trạng thái mới.</summary>
    public static void Write(XElement order, OrderPayment payment)
    {
        order.Element(PaymentTag)?.Remove();
        order.Add(ToElement(payment));
    }

    /// <summary>Đổi trạng thái thanh toán nếu đơn có &lt;Payment&gt; (không tạo mới cho đơn cũ).</summary>
    public static void SetStatus(XElement order, string status) => order.Element(PaymentTag)?.SetAttributeValue("status", status);

    private static PaymentAttempt ReadAttempt(XElement attempt) => new()
    {
        TxnRef = (string?)attempt.Attribute("txnRef") ?? "",
        CreatedAt = ParseDate((string?)attempt.Attribute("createdAt")) ?? DateTimeOffset.MinValue,
        ResponseCode = (string?)attempt.Attribute("responseCode"),
        TransactionStatus = (string?)attempt.Attribute("transactionStatus"),
        TransactionNo = (string?)attempt.Attribute("transactionNo"),
        BankCode = (string?)attempt.Attribute("bankCode"),
        PayDate = (string?)attempt.Attribute("payDate"),
        Source = (string?)attempt.Attribute("source"),
        ProcessedAt = ParseDate((string?)attempt.Attribute("processedAt"))
    };

    private static XElement ToElement(PaymentAttempt attempt) => new("Attempt",
        new XAttribute("txnRef", attempt.TxnRef),
        new XAttribute("createdAt", attempt.CreatedAt.ToString("O")),
        Optional("responseCode", attempt.ResponseCode),
        Optional("transactionStatus", attempt.TransactionStatus),
        Optional("transactionNo", attempt.TransactionNo),
        Optional("bankCode", attempt.BankCode),
        Optional("payDate", attempt.PayDate),
        Optional("source", attempt.Source),
        attempt.ProcessedAt is { } processed ? new XAttribute("processedAt", processed.ToString("O")) : null);

    private static XAttribute? Optional(string name, string? value) => string.IsNullOrEmpty(value) ? null : new XAttribute(name, value);

    private static DateTimeOffset? ParseDate(string? value) =>
        DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var date) ? date : null;
}

