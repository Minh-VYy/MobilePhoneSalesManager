using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using MongoDB.Driver;
using QuanLyBanDienThoai.Models;

namespace QuanLyBanDienThoai.Services.Payments;

/// <summary>
/// Nghiệp vụ thanh toán online cho đơn mua trực tuyến trên MongoDB:
/// VNPay (ReturnUrl/IPN) và Webhook chuyển khoản ngân hàng VietQR (SePay / Postman).
/// </summary>
public sealed class PaymentService(
    MongoDbContext db,
    IPaymentGateway gateway,
    DienThoaiService phones,
    SupportChatService chat,
    BankAccountService bankAccounts,
    IOptions<BankWebhookOptions> webhookOptions,
    ILogger<PaymentService> logger)
{
    private const int MaxAttempts = 10;
    private static readonly Regex OrderIdPattern = new(@"DH-?\d{8}-?[A-Z0-9]{4,20}", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public string StartPayment(string orderId, string accountId, string clientIp, string returnUrl)
    {
        if (!gateway.IsConfigured) throw new InvalidOperationException("Thanh toán VNPay hiện chưa sẵn sàng.");
        var now = DateTimeOffset.UtcNow;

        PaymentRequest request;
        lock (MongoDbContext.SyncLock)
        {
            var doc = db.Orders.Find(x => x.Id == orderId).FirstOrDefault();
            if (doc == null || doc.AccountId != accountId)
                throw new InvalidOperationException("Không tìm thấy đơn hàng.");

            var order = CustomerOrderService.Map(doc);
            if (!order.CanPayOnline(now))
                throw new InvalidOperationException(order.Payment.IsPaid ? "Đơn hàng đã được thanh toán." : "Đơn hàng không còn chờ thanh toán hoặc đã quá hạn thanh toán.");
            if (order.Payment.Attempts.Count >= MaxAttempts)
                throw new InvalidOperationException("Đơn đã vượt quá số lần thử thanh toán. Hãy hủy đơn và đặt lại.");
            EnsureStockAvailable(order);

            var attempt = new PaymentAttempt { TxnRef = $"{order.Id}-{order.Payment.Attempts.Count + 1}", CreatedAt = now };
            order.Payment.Attempts.Add(attempt);
            doc.Payment = CustomerOrderService.ToPaymentDoc(order.Payment);
            db.Orders.ReplaceOne(x => x.Id == doc.Id, doc);

            request = new PaymentRequest(attempt.TxnRef, order.Payment.Amount, $"Thanh toan don hang {order.Id}", clientIp, returnUrl, now, order.Payment.ExpiresAt!.Value);
        }

        return gateway.CreatePaymentUrl(request);
    }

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
            PaymentCallbackResult result;
            string? accountId;
            lock (MongoDbContext.SyncLock)
            {
                result = Apply(callback, source, out accountId);
            }
            if (accountId != null) chat.NotifyChanged(accountId);
            logger.LogInformation("Callback thanh toán {TxnRef} ({Source}): {Outcome} / {RspCode}", callback.TxnRef, source, result.Outcome, result.RspCode);
            return result;
        }
        catch (Exception error) when (error is InvalidOperationException or InvalidDataException or MongoException)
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
            provided = xApiKeyHeader.Trim();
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
            return new(200, true, "IGNORED_OUTGOING", "Bỏ qua giao dịch tiền ra (transferType = out).", Ignored: true);

        var receivedAmount = payload.EffectiveAmount;
        if (receivedAmount <= 0)
            return new(400, false, "INVALID_AMOUNT", "Số tiền chuyển khoản (transferAmount / amount) phải lớn hơn 0.", ReceivedAmount: receivedAmount);

        BankAccountModel? matchedBank = null;
        var incomingAcc = Regex.Replace((payload.AccountNumber ?? "").Trim(), @"\s+", "");
        if (!string.IsNullOrEmpty(incomingAcc))
        {
            matchedBank = bankAccounts.GetAll().FirstOrDefault(b =>
                string.Equals(Regex.Replace(b.AccountNumber, @"\s+", ""), incomingAcc, StringComparison.OrdinalIgnoreCase));
            if (matchedBank == null)
                return new(400, false, "UNKNOWN_ACCOUNT",
                    $"Số tài khoản nhận tiền '{incomingAcc}' chưa được đăng ký trong mục Tài khoản QR ngân hàng (/BankAccounts).",
                    ReceivedAmount: receivedAmount);
        }

        BankWebhookResult result;
        string? notifyAccountId = null;

        lock (MongoDbContext.SyncLock)
        {
            var doc = ResolveOrderDocument(payload);
            if (doc == null)
            {
                return new(404, false, "ORDER_NOT_FOUND",
                    "Không tìm thấy đơn hàng tương ứng trong nội dung chuyển khoản (ví dụ: THANHTOAN DH-YYYYMMDD-XXXXXXXXXX).",
                    ReceivedAmount: receivedAmount);
            }

            var order = CustomerOrderService.Map(doc);
            if (!order.Payment.IsBankTransfer)
            {
                return new(400, false, "UNSUPPORTED_METHOD",
                    $"Đơn hàng {order.Id} dùng phương thức {order.Payment.MethodLabel}, không phải Chuyển khoản VietQR.",
                    OrderId: order.Id, ExpectedAmount: order.Payment.Amount, ReceivedAmount: receivedAmount,
                    OrderStatus: order.Status, PaymentStatus: order.Payment.Status);
            }

            var now = DateTimeOffset.UtcNow;
            var rawRef = payload.EffectiveReference;
            var txnRef = !string.IsNullOrWhiteSpace(rawRef)
                ? $"QR-{rawRef}"
                : $"QR-{order.Id}-{now:yyyyMMddHHmmss}";

            if (order.Payment.Attempts.Any(a => string.Equals(a.TxnRef, txnRef, StringComparison.OrdinalIgnoreCase)) || order.Payment.IsPaid)
            {
                return new(200, true, "ALREADY_PAID",
                    $"Đơn hàng {order.Id} đã được ghi nhận thanh toán trước đó.",
                    OrderId: order.Id, ExpectedAmount: order.Payment.Amount, ReceivedAmount: receivedAmount,
                    OrderStatus: order.Status, PaymentStatus: order.Payment.Status,
                    TransactionNo: order.Payment.SuccessfulAttempt?.TransactionNo ?? rawRef,
                    BankName: matchedBank?.BankName ?? payload.Gateway, AlreadyPaid: true);
            }

            if (receivedAmount != order.Payment.Amount)
            {
                logger.LogWarning("Webhook VietQR lệch số tiền đơn {OrderId}: nhận {Received}, cần {Expected}", order.Id, receivedAmount, order.Payment.Amount);
                return new(400, false, "INVALID_AMOUNT",
                    $"Số tiền chuyển khoản ({receivedAmount:N0} ₫) không khớp với số tiền đơn hàng ({order.Payment.Amount:N0} ₫).",
                    OrderId: order.Id, ExpectedAmount: order.Payment.Amount, ReceivedAmount: receivedAmount,
                    OrderStatus: order.Status, PaymentStatus: order.Payment.Status);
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
                doc.Payment = CustomerOrderService.ToPaymentDoc(order.Payment);

                if (OrderFulfillment.HasStockFor(db, order))
                {
                    OrderFulfillment.Apply(db, doc, order, "Confirmed");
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
                doc.Payment = CustomerOrderService.ToPaymentDoc(order.Payment);
                result = new(200, true, "PAID_LATE",
                    $"Nhận được {receivedAmount:N0} ₫ cho đơn {order.Id} sau khi đơn đã chuyển trạng thái {order.Status}.",
                    OrderId: order.Id, ExpectedAmount: order.Payment.Amount, ReceivedAmount: receivedAmount,
                    OrderStatus: order.Status, PaymentStatus: PaymentStatuses.PaidLate,
                    TransactionNo: string.IsNullOrWhiteSpace(rawRef) ? txnRef : rawRef,
                    BankName: matchedBank?.BankName ?? payload.Gateway ?? "VietQR");
            }

            db.Orders.ReplaceOne(x => x.Id == doc.Id, doc);
        }

        if (notifyAccountId != null) chat.NotifyChanged(notifyAccountId);
        logger.LogInformation("Webhook VietQR: {Code} | Order={OrderId} | Amount={Amount}", result.Code, result.OrderId, receivedAmount);
        return result;
    }

    private OrderDocument? ResolveOrderDocument(BankWebhookPayload payload)
    {
        if (!string.IsNullOrWhiteSpace(payload.OrderId))
        {
            var direct = db.Orders.Find(x => x.Id == payload.OrderId.Trim()).FirstOrDefault();
            if (direct != null) return direct;
        }

        var content = payload.EffectiveContent;
        if (string.IsNullOrWhiteSpace(content)) return null;

        var allOrders = db.Orders.Find(FilterDefinition<OrderDocument>.Empty).ToList();

        foreach (Match m in OrderIdPattern.Matches(content))
        {
            var compactCandidate = m.Value.Replace("-", "", StringComparison.Ordinal).ToUpperInvariant();
            var match = allOrders.FirstOrDefault(x =>
                x.Id.Replace("-", "", StringComparison.Ordinal).ToUpperInvariant() == compactCandidate);
            if (match != null) return match;
        }

        var compactContent = Regex.Replace(content, @"[^A-Za-z0-9]", "").ToUpperInvariant();
        return allOrders.FirstOrDefault(x =>
        {
            var compactId = Regex.Replace(x.Id, @"[^A-Za-z0-9]", "").ToUpperInvariant();
            return compactId.Length >= 8 && compactContent.Contains(compactId, StringComparison.Ordinal);
        });
    }

    private PaymentCallbackResult Apply(PaymentCallback callback, PaymentSource source, out string? accountId)
    {
        accountId = null;
        var orderId = OrderIdFromTxnRef(callback.TxnRef);
        var doc = string.IsNullOrEmpty(orderId) ? null : db.Orders.Find(x => x.Id == orderId).FirstOrDefault();
        var order = doc == null ? null : CustomerOrderService.Map(doc);
        var attempt = order?.Payment.Attempts.FirstOrDefault(x => x.TxnRef == callback.TxnRef);
        if (doc == null || order == null || attempt == null || !order.Payment.IsOnline)
            return Result(PaymentOutcome.OrderNotFound, "01", "Order not found", callback);

        if (callback.Amount != order.Payment.Amount)
        {
            logger.LogWarning("Sai số tiền thanh toán đơn {OrderId}: nhận {Received}, cần {Expected}", order.Id, callback.Amount, order.Payment.Amount);
            return Result(PaymentOutcome.InvalidAmount, "04", "Invalid amount", callback, order.Id);
        }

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

        if (order.Payment.IsPaid)
        {
            if (callback.IsSuccess) logger.LogWarning("Đơn {OrderId} nhận thêm giao dịch thành công {TxnRef}", order.Id, callback.TxnRef);
            doc.Payment = CustomerOrderService.ToPaymentDoc(order.Payment);
            db.Orders.ReplaceOne(x => x.Id == doc.Id, doc);
            return Result(CurrentOutcome(order), "02", "Order already confirmed", callback, order.Id);
        }

        PaymentOutcome outcome;
        if (!callback.IsSuccess)
            outcome = PaymentOutcome.Failed;
        else if (order.Status != "Pending" || !order.Payment.IsAwaiting)
        {
            order.Payment.Status = PaymentStatuses.PaidLate;
            order.Payment.PaidAt = DateTimeOffset.UtcNow;
            outcome = PaymentOutcome.PaidLate;
        }
        else
        {
            order.Payment.Status = PaymentStatuses.Paid;
            order.Payment.PaidAt = DateTimeOffset.UtcNow;
            outcome = OrderFulfillment.HasStockFor(db, order) ? PaymentOutcome.Confirmed : PaymentOutcome.PaidAwaitingStock;
        }

        doc.Payment = CustomerOrderService.ToPaymentDoc(order.Payment);
        if (outcome == PaymentOutcome.Confirmed) OrderFulfillment.Apply(db, doc, order, "Confirmed");
        db.Orders.ReplaceOne(x => x.Id == doc.Id, doc);
        return Result(outcome, "00", "Confirm Success", callback, order.Id);
    }

    private void EnsureStockAvailable(BuyerOrder order)
    {
        var stock = phones.GetAll().ToDictionary(x => x.MaSP, x => x.SoLuongTon, StringComparer.OrdinalIgnoreCase);
        var shortage = order.Items.FirstOrDefault(item => !stock.TryGetValue(item.ProductId, out var available) || available < item.Quantity);
        if (shortage != null)
            throw new InvalidOperationException($"Sản phẩm {shortage.Name} không còn đủ hàng. Hãy hủy đơn và đặt lại với số lượng phù hợp.");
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

    private static string? OrderIdFromTxnRef(string txnRef)
    {
        var separator = txnRef.LastIndexOf('-');
        return separator > 0 ? txnRef[..separator] : null;
    }
}
