using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using QuanLyBanDienThoai.Services.Payments;

namespace QuanLyBanDienThoai.Controllers;

/// <summary>Các điểm cuối thanh toán VNPay: thanh toán lại, trang kết quả (ReturnUrl) và IPN.</summary>
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class PaymentController(PaymentService payments, IOptions<VnPayOptions> vnPay) : Controller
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
}

