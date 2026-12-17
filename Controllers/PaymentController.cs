using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using QuanLyBanDienThoai.Models;
using QuanLyBanDienThoai.Services;
using QuanLyBanDienThoai.Services.Payments;

namespace QuanLyBanDienThoai.Controllers;

/// <summary>Các điểm cuối thanh toán VNPay, Webhook chuyển khoản VietQR (SePay/Postman) và kiểm tra trạng thái real-time.</summary>
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class PaymentController(
    PaymentService payments,
    CustomerOrderService orders,
    BankAccountXmlService bankAccounts,
    IOptions<VnPayOptions> vnPay) : Controller
{
    /// <summary>VNPay yêu cầu phản hồi IPN đúng tên thuộc tính "RspCode"/"Message" (không đổi sang camelCase).</summary>
    private static readonly JsonSerializerOptions IpnJson = new() { PropertyNamingPolicy = null };

    /// <summary>Khách bấm "Thanh toán ngay"/"Thanh toán lại" cho đơn VNPay còn hạn.</summary>
    [Authorize(Roles = "User"), HttpPost, ValidateAntiForgeryToken]
    public IActionResult Start(string id)
    {
        try
        {
            var accountId = User.FindFirstValue(ClaimTypes.NameIdentifier)!;
            return Redirect(payments.StartPayment(id, accountId, HttpContext.GetClientIp(), Url.VnPayReturnUrl(Request, vnPay.Value)));
        }
        catch (InvalidOperationException error)
        {
            TempData["ErrorMessage"] = error.Message;
            return RedirectToAction("Details", "Orders", new { id });
        }
    }

    /// <summary>Trình duyệt được VNPay chuyển về. Dữ liệu có chữ ký nên được xác minh như IPN.</summary>
    [AllowAnonymous, HttpGet]
    public IActionResult VnPayReturn() => View("Result", payments.HandleCallback(Request.Query, PaymentSource.Return));

    /// <summary>VNPay gọi trực tiếp máy chủ (cần URL public). Trả JSON theo chuẩn VNPay.</summary>
    [AllowAnonymous, HttpGet]
    public IActionResult VnPayIpn()
    {
        var result = payments.HandleCallback(Request.Query, PaymentSource.Ipn);
        return Json(new { RspCode = result.RspCode, Message = result.RspMessage }, IpnJson);
    }

    /// <summary>
    /// Webhook nhận thông báo chuyển khoản ngân hàng (tương thích SePay / Casso / Postman).
    /// Header xác thực: Authorization: Apikey &lt;ApiKey&gt; hoặc X-Api-Key: &lt;ApiKey&gt;.
    /// </summary>
    [AllowAnonymous, HttpPost, IgnoreAntiforgeryToken]
    public IActionResult BankWebhook([FromBody] BankWebhookPayload? payload)
    {
        if (!payments.VerifyWebhookApiKey(Request.Headers.Authorization.ToString(), Request.Headers["X-Api-Key"].ToString()))
        {
            return Unauthorized(new
            {
                success = false,
                code = "UNAUTHORIZED",
                message = "Thiếu hoặc sai API Key xác thực Webhook (dùng header Authorization: Apikey <key> hoặc X-Api-Key: <key>)."
            });
        }

        if (payload == null)
        {
            return BadRequest(new
            {
                success = false,
                code = "INVALID_PAYLOAD",
                message = "Body JSON không hợp lệ."
            });
        }

        var result = payments.HandleBankWebhook(payload);
        return StatusCode(result.HttpStatus, new
        {
            success = result.Success,
            code = result.Code,
            message = result.Message,
            orderId = result.OrderId,
            expectedAmount = result.ExpectedAmount,
            receivedAmount = result.ReceivedAmount,
            orderStatus = result.OrderStatus,
            paymentStatus = result.PaymentStatus,
            transactionNo = result.TransactionNo,
            bankName = result.BankName,
            alreadyPaid = result.AlreadyPaid,
            ignored = result.Ignored
        });
    }

    /// <summary>API trạng thái thanh toán real-time để màn hình QR của khách tự động báo "Thanh toán thành công".</summary>
    [Authorize, HttpGet]
    public IActionResult Status(string id)
    {
        var order = orders.Get(id);
        var accountId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (order == null || (!User.IsInRole("Admin") && order.AccountId != accountId))
        {
            return NotFound(new { error = "Không tìm thấy đơn hàng." });
        }

        var bank = order.Payment.IsBankTransfer ? bankAccounts.GetById(order.Payment.BankAccountId) : null;
        return Json(new
        {
            orderId = order.Id,
            orderStatus = order.Status,
            orderStatusLabel = order.StatusLabel,
            paymentMethod = order.Payment.Method,
            paymentMethodLabel = order.Payment.MethodLabel,
            paymentStatus = order.Payment.Status,
            paymentStatusLabel = order.Payment.StatusLabel,
            isPaid = order.Payment.IsPaid,
            amount = order.Payment.Amount,
            paidAt = order.Payment.PaidAt?.ToOffset(TimeSpan.FromHours(7)).ToString("HH:mm dd/MM/yyyy"),
            transactionNo = order.Payment.SuccessfulAttempt?.TransactionNo ?? "",
            bankName = bank?.BankName ?? order.Payment.SuccessfulAttempt?.BankCode ?? "",
            bankAccountNumber = bank?.AccountNumber ?? ""
        });
    }
}
