using System.Globalization;

namespace QuanLyBanDienThoai;

/// <summary>
/// Quy ước văn hóa (culture) của ứng dụng, để chạy giống nhau trên mọi máy bất kể ngôn ngữ hệ điều hành:
/// dữ liệu (XML, form, query, kiểm tra hợp lệ) luôn dùng <see cref="Data"/>; số và tiền hiển thị cho người dùng dùng <see cref="Display"/>.
/// </summary>
public static class AppCulture
{
    /// <summary>Đọc/ghi dữ liệu: dấu chấm thập phân, không phụ thuộc máy.</summary>
    public static CultureInfo Data => CultureInfo.InvariantCulture;

    /// <summary>Hiển thị cho người dùng Việt Nam (ví dụ 8.490.000).</summary>
    public static CultureInfo Display { get; } = CultureInfo.GetCultureInfo("vi-VN");
}

