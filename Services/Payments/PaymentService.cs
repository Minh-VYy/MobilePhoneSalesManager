using System.Xml.Linq;
using Microsoft.AspNetCore.Http;
using QuanLyBanDienThoai.Models;

namespace QuanLyBanDienThoai.Services.Payments;

/// <summary>
/// Nghiệp vụ thanh toán online cho đơn mua trực tuyến:
/// bắt đầu một lần thanh toán và xử lý kết quả cổng gửi về (ReturnUrl/IPN).
/// Thanh toán thành công thì đơn tự chuyển "Đã xác nhận" (trừ tồn, giữ mã máy) trong cùng một giao dịch ghi.
/// </summary>
public sealed class PaymentService(PrivateXmlStore store, IPaymentGateway gateway, DienThoaiXmlService phones, SupportChatService chat, ILogger<PaymentService> logger)
{
    private const int MaxAttempts = 10;

    /// <summary>Tạo một lần thanh toán mới (mã giao dịch riêng) và trả về URL của cổng thanh toán.</summary>
    /// <exception cref="InvalidOperationException">Đơn không thể thanh toán (không thuộc khách, hết hạn, hết hàng...).</exception>
    public string StartPayment(string orderId, string accountId, string clientIp, string returnUrl)
    {
        if (!gateway.IsConfigured) throw new InvalidOperationException("Thanh toán VNPay hiện chưa sẵn sàng.");
        var now = DateTimeOffset.UtcNow;

        var request = store.Update("BuyerOrders.xml", "Orders", root =>
        {
            var element = FindOrder(root, orderId);
            if (element == null || (string?)element.Attribute("accountId") != accountId) throw new InvalidOperationException("Không tìm thấy đơn hàng.");
            var order = CustomerOrderService.Map(element);
            if (!order.CanPayOnline(now))
                throw new InvalidOperationException(order.Payment.IsPaid ? "Đơn hàng đã được thanh toán." : "Đơn hàng không còn chờ thanh toán hoặc đã quá hạn thanh toán.");
            if (order.Payment.Attempts.Count >= MaxAttempts)
                throw new InvalidOperationException("Đơn đã vượt quá số lần thử thanh toán. Hãy hủy đơn và đặt lại.");
            EnsureStockAvailable(order);

            var attempt = new PaymentAttempt { TxnRef = $"{order.Id}-{order.Payment.Attempts.Count + 1}", CreatedAt = now };
            order.Payment.Attempts.Add(attempt);
            OrderPaymentXml.Write(element, order.Payment);

            return new PaymentRequest(attempt.TxnRef, order.Payment.Amount, $"Thanh toan don hang {order.Id}", clientIp, returnUrl, now, order.Payment.ExpiresAt!.Value);
        });
        return gateway.CreatePaymentUrl(request);
    }

    /// <summary>
    /// Xử lý dữ liệu cổng thanh toán gửi về. Thứ tự kiểm tra theo chuẩn IPN của VNPay:
    /// chữ ký (97) → đơn tồn tại (01) → số tiền (04) → đã xử lý (02) → ghi nhận (00).
    /// An toàn khi gọi lặp lại hoặc khi ReturnUrl và IPN đến cùng lúc.
    /// </summary>
    public PaymentCallbackResult HandleCallback(IQueryCollection query, PaymentSource source)
    {
        PaymentCallback callback;
        try { callback = gateway.ParseCallback(query); }
        catch (Exception error) when (error is FormatException or InvalidOperationException)
        {
            logger.LogWarning(error, "Dữ liệu callback thanh toán không đọc được");
            return Result(PaymentOutcome.Error, "99", "Unknown error");
        }
        if (!callback.IsSignatureValid)
        {
            logger.LogWarning("Callback thanh toán sai chữ ký (TxnRef {TxnRef}, nguồn {Source})", callback.TxnRef, source);
            return Result(PaymentOutcome.InvalidSignature, "97", "Invalid Checksum");
        }

        try
        {
            PaymentCallbackResult? result = null;
            string? accountId = null;
            store.UpdateCommerce((orders, products, units) =>
            {
                result = Apply(callback, source, orders, products, units, out accountId);
            });
            if (accountId != null) chat.NotifyChanged(accountId);
            logger.LogInformation("Callback thanh toán {TxnRef} ({Source}): {Outcome} / {RspCode}", callback.TxnRef, source, result!.Outcome, result.RspCode);
            return result;
        }
        catch (Exception error) when (error is InvalidOperationException or InvalidDataException or System.Xml.XmlException)
        {
            logger.LogError(error, "Lỗi xử lý callback thanh toán {TxnRef}", callback.TxnRef);
            return Result(PaymentOutcome.Error, "99", "Unknown error", callback);
        }
    }

    public string DescribeResponse(string? responseCode) => gateway.DescribeResponse(responseCode);

    // ───────────────────────────── Nội bộ ─────────────────────────────

    private PaymentCallbackResult Apply(PaymentCallback callback, PaymentSource source, XElement orders, XElement products, XElement units, out string? accountId)
    {
        accountId = null;
        var element = FindOrder(orders, OrderIdFromTxnRef(callback.TxnRef));
        var order = element == null ? null : CustomerOrderService.Map(element);
        var attempt = order?.Payment.Attempts.FirstOrDefault(x => x.TxnRef == callback.TxnRef);
        if (element == null || order == null || attempt == null || !order.Payment.IsOnline)
            return Result(PaymentOutcome.OrderNotFound, "01", "Order not found", callback);

        if (callback.Amount != order.Payment.Amount)
        {
            logger.LogWarning("Sai số tiền thanh toán đơn {OrderId}: nhận {Received}, cần {Expected}", order.Id, callback.Amount, order.Payment.Amount);
            return Result(PaymentOutcome.InvalidAmount, "04", "Invalid amount", callback, order.Id);
        }

        // Lần thử này đã được ghi nhận (callback lặp, hoặc ReturnUrl và IPN cùng đến): chỉ báo lại trạng thái hiện tại.
        if (attempt.IsProcessed)
            return Result(CurrentOutcome(order), "02", "Order already confirmed", callback, order.Id);

        accountId = order.AccountId;
        attempt.ResponseCode = callback.ResponseCode;
        attempt.TransactionStatus = callback.TransactionStatus;
        attempt.TransactionNo = callback.TransactionNo;
        attempt.BankCode = callback.BankCode;
        attempt.PayDate = callback.PayDate;
        attempt.Source = source.ToString();
        attempt.ProcessedAt = DateTimeOffset.UtcNow;

        // Đơn đã được thanh toán bằng lần thử khác: chỉ lưu lại kết quả để đối soát (có thể là thanh toán trùng).
        if (order.Payment.IsPaid)
        {
            if (callback.IsSuccess) logger.LogWarning("Đơn {OrderId} nhận thêm một giao dịch thành công {TxnRef} – cần đối soát thanh toán trùng", order.Id, callback.TxnRef);
            OrderPaymentXml.Write(element, order.Payment);
            return Result(CurrentOutcome(order), "02", "Order already confirmed", callback, order.Id);
        }

        PaymentOutcome outcome;
        if (!callback.IsSuccess)
        {
            outcome = PaymentOutcome.Failed;
        }
        else if (order.Status != "Pending" || !order.Payment.IsAwaiting)
        {
            // Đơn đã hủy/hết hạn trước khi tiền về: giữ nguyên đơn, đánh dấu để cửa hàng xử lý thủ công.
            order.Payment.Status = PaymentStatuses.PaidLate;
            order.Payment.PaidAt = DateTimeOffset.UtcNow;
            outcome = PaymentOutcome.PaidLate;
        }
        else
        {
            order.Payment.Status = PaymentStatuses.Paid;
            order.Payment.PaidAt = DateTimeOffset.UtcNow;
            outcome = OrderFulfillment.HasStockFor(order, products) ? PaymentOutcome.Confirmed : PaymentOutcome.PaidAwaitingStock;
        }

        OrderPaymentXml.Write(element, order.Payment);
        if (outcome == PaymentOutcome.Confirmed) OrderFulfillment.Apply(element, order, "Confirmed", products, units);
        return Result(outcome, "00", "Confirm Success", callback, order.Id);
    }

    private void EnsureStockAvailable(BuyerOrder order)
    {
        var stock = phones.GetAll().ToDictionary(x => x.MaSP, x => x.SoLuongTon, StringComparer.OrdinalIgnoreCase);
        var shortage = order.Items.FirstOrDefault(item => !stock.TryGetValue(item.ProductId, out var available) || available < item.Quantity);
        if (shortage != null) throw new InvalidOperationException($"Sản phẩm {shortage.Name} không còn đủ hàng. Hãy hủy đơn và đặt lại với số lượng phù hợp.");
    }

    private static PaymentOutcome CurrentOutcome(BuyerOrder order) => order.Payment.Status switch
    {
        PaymentStatuses.PaidLate => PaymentOutcome.PaidLate,
        PaymentStatuses.Paid => order.Status == "Pending" ? PaymentOutcome.PaidAwaitingStock : PaymentOutcome.Confirmed,
        _ => PaymentOutcome.Failed
    };

    private PaymentCallbackResult Result(PaymentOutcome outcome, string rspCode, string message, PaymentCallback? callback = null, string? orderId = null) => new(
        outcome, rspCode, message, orderId, callback?.Amount, callback?.ResponseCode,
        callback == null ? null : gateway.DescribeResponse(callback.ResponseCode), callback?.TransactionNo);

    private static XElement? FindOrder(XElement orders, string? orderId) => string.IsNullOrEmpty(orderId)
        ? null
        : orders.Elements("Order").FirstOrDefault(x => (string?)x.Attribute("id") == orderId);

    /// <summary>Mã giao dịch có dạng {mã đơn}-{số lần thử}.</summary>
    private static string? OrderIdFromTxnRef(string txnRef)
    {
        var separator = txnRef.LastIndexOf('-');
        return separator > 0 ? txnRef[..separator] : null;
    }
}
