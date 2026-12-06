using System.Net;
using Microsoft.AspNetCore.Mvc;

namespace QuanLyBanDienThoai.Services.Payments;

/// <summary>Lấy thông tin từ request HTTP cần cho việc tạo giao dịch thanh toán.</summary>
public static class PaymentHttpExtensions
{
    /// <summary>Địa chỉ IP của khách (IPv4 nếu có thể; localhost IPv6 được đổi thành 127.0.0.1).</summary>
    public static string GetClientIp(this HttpContext context)
    {
        var address = context.Connection.RemoteIpAddress;
        if (address == null || IPAddress.IPv6Loopback.Equals(address)) return "127.0.0.1";
        return (address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address).ToString();
    }

    /// <summary>URL tuyệt đối để cổng thanh toán chuyển khách quay về; ưu tiên <see cref="VnPayOptions.PublicBaseUrl"/> nếu có.</summary>
    public static string VnPayReturnUrl(this IUrlHelper url, HttpRequest request, VnPayOptions options)
    {
        var path = url.Action("VnPayReturn", "Payment")!;
        return string.IsNullOrWhiteSpace(options.PublicBaseUrl)
            ? $"{request.Scheme}://{request.Host}{path}"
            : $"{options.PublicBaseUrl.TrimEnd('/')}{path}";
    }
}

