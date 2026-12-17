using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using QuanLyBanDienThoai.Models;

namespace QuanLyBanDienThoai.Services.Payments;

/// <summary>
/// Nghiệp vụ thanh toán online cho đơn mua trực tuyến:
/// bắt đầu một lần thanh toán, xử lý callback VNPay (ReturnUrl/IPN) và xử lý Webhook biến động số dư VietQR (SePay / Postman).
/// Thanh toán thành công thì đơn tự chuyển "Đã xác nhận" (trừ tồn, giữ mã máy) trong cùng một giao dịch ghi.
/// </summary>
public sealed class PaymentService(
    PrivateXmlStore store,
    IPaymentGateway gateway,
    DienThoaiXmlService phones,
    SupportChatService chat,
    BankAccountXmlService bankAccounts,
    IOptions<BankWebhookOptions> webhookOptions,
    ILogger<PaymentService> logger)
{
    private const int MaxAttempts = 10;
    private static readonly Regex OrderIdPattern = new(@"DH-?\d{8}-?[A-Z0-9]{4,20}", RegexOptions.IgnoreCase | RegexOptions.Compiled);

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

    // ───────────────────────────── VietQR Bank Webhook (SePay / Postman) ─────────────────────────────

    public bool VerifyWebhookApiKey(string? authorizationHeader, string? xApiKeyHeader)
    {
        var expected = webhookOptions.Value.ApiKey?.Trim() ?? "";
        if (string.IsNullOrEmpty(expected)) return false;

        string? provided = null;
        if (!string.IsNullOrWhiteSpace(xApiKeyHeader))
        {
            provided = xApiKeyHeader.Trim();
        }
        else if (!string.IsNullOrWhiteSpace(authorizationHeader))
        {
            var raw = authorizationHeader.Trim();
            if (raw.StartsWith("Apikey ", StringComparison.OrdinalIgnoreCase)) provided = raw[7..].Trim();
            else if (raw.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) provided = raw[7..].Trim();
            else provided = raw;
        }

        if (string.IsNullOrEmpty(provided)) return false;
        return CryptographicOperations.FixedTimeEquals(
            SHA256.HashData(Encoding.UTF8.GetBytes(expected)),
            SHA256.HashData(Encoding.UTF8.GetBytes(provided)));
    }

    public BankWebhookResult HandleBankWebhook(BankWebhookPayload payload)
    {
        if (string.Equals(payload.TransferType?.Trim(), "out", StringComparison.OrdinalIgnoreCase))
        {
            return new(200, true, "IGNORED_OUTGOING", "Bỏ qua giao dịch tiền ra (transferType = out).", Ignored: true);
        }

        var receivedAmount = payload.EffectiveAmount;
        if (receivedAmount <= 0)
        {
            return new(400, false, "INVALID_AMOUNT", "Số tiền chuyển khoản (transferAmount / amount) phải lớn hơn 0.", ReceivedAmount: receivedAmount);
        }

        BankAccountModel? matchedBank = null;
        var incomingAcc = Regex.Replace((payload.AccountNumber ?? "").Trim(), @"\s+", "");
        if (!string.IsNullOrEmpty(incomingAcc))
        {
            matchedBank = bankAccounts.GetAll().FirstOrDefault(b =>
                string.Equals(Regex.Replace(b.AccountNumber, @"\s+", ""), incomingAcc, StringComparison.OrdinalIgnoreCase));
            if (matchedBank == null)
            {
                return new(400, false, "UNKNOWN_ACCOUNT",
                    $"Số tài khoản nhận tiền '{incomingAcc}' chưa được đăng ký trong mục Tài khoản QR ngân hàng (/BankAccounts).",
                    ReceivedAmount: receivedAmount);
            }
        }

        BankWebhookResult? result = null;
        string? notifyAccountId = null;

        store.UpdateCommerce((orders, products, units) =>
        {
            var element = ResolveOrderElement(orders, payload);
            if (element == null)
            {
                result = new(404, false, "ORDER_NOT_FOUND",
                    "Không tìm thấy đơn hàng tương ứng trong nội dung chuyển khoản (ví dụ: THANHTOAN DH-YYYYMMDD-XXXXXXXXXX).",
                    ReceivedAmount: receivedAmount);
                return;
            }

            var order = CustomerOrderService.Map(element);
            if (!order.Payment.IsBankTransfer)
            {
                result = new(400, false, "UNSUPPORTED_METHOD",
                    $"Đơn hàng {order.Id} dùng phương thức {order.Payment.MethodLabel}, không phải Chuyển khoản VietQR.",
                    OrderId: order.Id, ExpectedAmount: order.Payment.Amount, ReceivedAmount: receivedAmount,
                    OrderStatus: order.Status, PaymentStatus: order.Payment.Status);
                return;
            }

            var now = DateTimeOffset.UtcNow;
            var rawRef = payload.EffectiveReference;
            var txnRef = !string.IsNullOrWhiteSpace(rawRef)
                ? $"QR-{rawRef}"
                : $"QR-{order.Id}-{now:yyyyMMddHHmmss}";

            if (order.Payment.Attempts.Any(a => string.Equals(a.TxnRef, txnRef, StringComparison.OrdinalIgnoreCase)) || order.Payment.IsPaid)
            {
                result = new(200, true, "ALREADY_PAID",
                    $"Đơn hàng {order.Id} đã được ghi nhận thanh toán trước đó.",
                    OrderId: order.Id, ExpectedAmount: order.Payment.Amount, ReceivedAmount: receivedAmount,
                    OrderStatus: order.Status, PaymentStatus: order.Payment.Status,
                    TransactionNo: order.Payment.SuccessfulAttempt?.TransactionNo ?? rawRef,
                    BankName: matchedBank?.BankName ?? payload.Gateway, AlreadyPaid: true);
                return;
            }

            if (receivedAmount != order.Payment.Amount)
            {
                logger.LogWarning("Webhook VietQR lệch số tiền đơn {OrderId}: nhận {Received}, cần {Expected}", order.Id, receivedAmount, order.Payment.Amount);
                result = new(400, false, "INVALID_AMOUNT",
                    $"Số tiền chuyển khoản ({receivedAmount:N0} ₫) không khớp với số tiền đơn hàng ({order.Payment.Amount:N0} ₫).",
                    OrderId: order.Id, ExpectedAmount: order.Payment.Amount, ReceivedAmount: receivedAmount,
                    OrderStatus: order.Status, PaymentStatus: order.Payment.Status);
                return;
            }

            notifyAccountId = order.AccountId;
            if (matchedBank != null) order.Payment.BankAccountId = matchedBank.Id;

            order.Payment.Attempts.Add(new PaymentAttempt
            {
                TxnRef = txnRef,
                CreatedAt = now,
                ResponseCode = "00",
                TransactionStatus = "00",
                TransactionNo = string.IsNullOrWhiteSpace(rawRef) ? txnRef : rawRef,
                BankCode = matchedBank?.BankCode ?? payload.Gateway ?? "VIETQR",
                PayDate = payload.TransactionDate ?? now.ToOffset(TimeSpan.FromHours(7)).ToString("yyyy-MM-dd HH:mm:ss"),
                Source = nameof(PaymentSource.Ipn),
                ProcessedAt = now
            });

            if (order.Status == "Pending")
            {
                order.Payment.Status = PaymentStatuses.Paid;
                order.Payment.PaidAt = now;
                OrderPaymentXml.Write(element, order.Payment);

                if (OrderFulfillment.HasStockFor(order, products))
                {
                    OrderFulfillment.Apply(element, order, "Confirmed", products, units);
                    result = new(200, true, "PAID_CONFIRMED",
                        $"Thanh toán thành công {receivedAmount:N0} ₫! Đơn hàng {order.Id} đã được tự động xác nhận.",
                        OrderId: order.Id, ExpectedAmount: order.Payment.Amount, ReceivedAmount: receivedAmount,
                        OrderStatus: "Confirmed", PaymentStatus: PaymentStatuses.Paid,
                        TransactionNo: string.IsNullOrWhiteSpace(rawRef) ? txnRef : rawRef,
                        BankName: matchedBank?.BankName ?? payload.Gateway ?? "VietQR");
                }
                else
                {
                    result = new(200, true, "PAID_AWAITING_STOCK",
                        $"Đã nhận thanh toán {receivedAmount:N0} ₫ cho đơn {order.Id}. Cửa hàng đang kiểm tra tồn kho để xác nhận.",
                        OrderId: order.Id, ExpectedAmount: order.Payment.Amount, ReceivedAmount: receivedAmount,
                        OrderStatus: "Pending", PaymentStatus: PaymentStatuses.Paid,
                        TransactionNo: string.IsNullOrWhiteSpace(rawRef) ? txnRef : rawRef,
                        BankName: matchedBank?.BankName ?? payload.Gateway ?? "VietQR");
                }
            }
            else
            {
                order.Payment.Status = PaymentStatuses.PaidLate;
                order.Payment.PaidAt = now;
                OrderPaymentXml.Write(element, order.Payment);
                result = new(200, true, "PAID_LATE",
                    $"Nhận được {receivedAmount:N0} ₫ cho đơn {order.Id} sau khi đơn đã chuyển trạng thái {order.Status}.",
                    OrderId: order.Id, ExpectedAmount: order.Payment.Amount, ReceivedAmount: receivedAmount,
                    OrderStatus: order.Status, PaymentStatus: PaymentStatuses.PaidLate,
                    TransactionNo: string.IsNullOrWhiteSpace(rawRef) ? txnRef : rawRef,
                    BankName: matchedBank?.BankName ?? payload.Gateway ?? "VietQR");
            }
        });

        if (notifyAccountId != null) chat.NotifyChanged(notifyAccountId);
        logger.LogInformation("Webhook VietQR: {Code} | Order={OrderId} | Amount={Amount}", result!.Code, result.OrderId, receivedAmount);
        return result;
    }

    private static XElement? ResolveOrderElement(XElement orders, BankWebhookPayload payload)
    {
        if (!string.IsNullOrWhiteSpace(payload.OrderId))
        {
            var direct = orders.Elements("Order").FirstOrDefault(x =>
                string.Equals((string?)x.Attribute("id"), payload.OrderId.Trim(), StringComparison.OrdinalIgnoreCase));
            if (direct != null) return direct;
        }

        var content = payload.EffectiveContent;
        if (string.IsNullOrWhiteSpace(content)) return null;

        // 1. Thử khớp theo mẫu DH-YYYYMMDD-XXXXXXXXXX (có hoặc không có dấu gạch ngang do ngân hàng tự bỏ)
        foreach (Match m in OrderIdPattern.Matches(content))
        {
            var compactCandidate = m.Value.Replace("-", "", StringComparison.Ordinal).ToUpperInvariant();
            var match = orders.Elements("Order").FirstOrDefault(x =>
            {
                var id = ((string?)x.Attribute("id") ?? "").Replace("-", "", StringComparison.Ordinal).ToUpperInvariant();
                return id == compactCandidate;
            });
            if (match != null) return match;
        }

        // 2. Fallback: tìm mã đơn nằm trực tiếp trong chuỗi nội dung (đã bỏ dấu gạch ngang)
        var compactContent = Regex.Replace(content, @"[^A-Za-z0-9]", "").ToUpperInvariant();
        return orders.Elements("Order").FirstOrDefault(x =>
        {
            var id = (string?)x.Attribute("id") ?? "";
            var compactId = Regex.Replace(id, @"[^A-Za-z0-9]", "").ToUpperInvariant();
            return compactId.Length >= 8 && compactContent.Contains(compactId, StringComparison.Ordinal);
        });
    }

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
