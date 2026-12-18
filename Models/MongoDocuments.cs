using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;

namespace QuanLyBanDienThoai.Models;

/// <summary>Collection: products — Mô hình hóa chuẩn NoSQL: nhúng thông số kỹ thuật và siêu dữ liệu biến thể trong cùng một Document.</summary>
[BsonIgnoreExtraElements]
public sealed class ProductDocument
{
    [BsonId]
    [BsonElement("_id")]
    public string MaSP { get; set; } = string.Empty;

    [BsonElement("tenSP")]
    public string TenSP { get; set; } = string.Empty;

    [BsonElement("maHang")]
    public string MaHang { get; set; } = string.Empty;

    [BsonElement("tenHang")]
    public string TenHang { get; set; } = string.Empty;

    [BsonElement("giaBan")]
    [BsonRepresentation(BsonType.Double)]
    public decimal GiaBan { get; set; }

    [BsonElement("soLuongTon")]
    public int SoLuongTon { get; set; }

    [BsonElement("hinhAnh")]
    public string HinhAnh { get; set; } = string.Empty;

    [BsonElement("moTa")]
    public string MoTa { get; set; } = string.Empty;

    [BsonElement("thongSo")]
    public ProductSpecsDoc ThongSo { get; set; } = new();

    [BsonElement("variant")]
    public ProductVariantDoc Variant { get; set; } = new();

    [BsonElement("updatedAt")]
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

[BsonIgnoreExtraElements]
public sealed class ProductSpecsDoc
{
    [BsonElement("manHinh")] public string ManHinh { get; set; } = string.Empty;
    [BsonElement("ram")] public string RAM { get; set; } = string.Empty;
    [BsonElement("boNhoTrong")] public string BoNhoTrong { get; set; } = string.Empty;
    [BsonElement("pin")] public string Pin { get; set; } = string.Empty;
    [BsonElement("chip")] public string Chip { get; set; } = string.Empty;
}

[BsonIgnoreExtraElements]
public sealed class ProductVariantDoc
{
    [BsonElement("categoryId")] public string CategoryId { get; set; } = string.Empty;
    [BsonElement("modelSeries")] public string ModelSeries { get; set; } = string.Empty;
    [BsonElement("conditionType")] public string ConditionType { get; set; } = "New";
    [BsonElement("conditionGrade")] public string ConditionGrade { get; set; } = "100%";
    [BsonElement("conditionDescription")] public string ConditionDescription { get; set; } = string.Empty;
    [BsonElement("warrantyMonths")] public int WarrantyMonths { get; set; } = 12;
    [BsonElement("colorName")] public string ColorName { get; set; } = string.Empty;
    [BsonElement("colorCode")] public string ColorCode { get; set; } = "#969696";
    [BsonElement("primaryImage")] public string PrimaryImage { get; set; } = string.Empty;
    [BsonElement("originalPrice")] [BsonRepresentation(BsonType.Double)] public decimal OriginalPrice { get; set; }
    [BsonElement("sku")] public string Sku { get; set; } = string.Empty;
    [BsonElement("isFeatured")] public bool IsFeatured { get; set; }
    [BsonElement("screenSize")] public string ScreenSize { get; set; } = string.Empty;
    [BsonElement("resolution")] public string Resolution { get; set; } = string.Empty;
    [BsonElement("ram")] public string RAM { get; set; } = string.Empty;
    [BsonElement("storage")] public string Storage { get; set; } = string.Empty;
    [BsonElement("battery")] public string Battery { get; set; } = string.Empty;
    [BsonElement("chargingTechnology")] public string ChargingTechnology { get; set; } = string.Empty;
    [BsonElement("camera")] public string Camera { get; set; } = string.Empty;
    [BsonElement("ports")] public string Ports { get; set; } = string.Empty;
    [BsonElement("weight")] public string Weight { get; set; } = string.Empty;
}

/// <summary>Collection: accounts — Tài khoản quản trị và khách hàng.</summary>
[BsonIgnoreExtraElements]
public sealed class AccountDocument
{
    [BsonId]
    [BsonElement("_id")]
    public string Id { get; set; } = string.Empty;

    [BsonElement("username")] public string Username { get; set; } = string.Empty;
    [BsonElement("usernameLower")] public string UsernameLower { get; set; } = string.Empty;
    [BsonElement("fullName")] public string FullName { get; set; } = string.Empty;
    [BsonElement("email")] public string Email { get; set; } = string.Empty;
    [BsonElement("emailLower")] public string EmailLower { get; set; } = string.Empty;
    [BsonElement("phone")] public string Phone { get; set; } = string.Empty;
    [BsonElement("address")] public string Address { get; set; } = string.Empty;
    [BsonElement("role")] public string Role { get; set; } = "User";
    [BsonElement("passwordHash")] public string PasswordHash { get; set; } = string.Empty;
    [BsonElement("securityStamp")] public string SecurityStamp { get; set; } = string.Empty;
    [BsonElement("createdAt")] public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    [BsonElement("failures")] public int Failures { get; set; }
    [BsonElement("lockedUntil")] public DateTime? LockedUntil { get; set; }
}

/// <summary>Collection: orders — Đơn hàng trực tuyến (nhúng items[], history[], payment + attempts[]).</summary>
[BsonIgnoreExtraElements]
public sealed class OrderDocument
{
    [BsonId]
    [BsonElement("_id")]
    public string Id { get; set; } = string.Empty;

    [BsonElement("accountId")] public string AccountId { get; set; } = string.Empty;
    [BsonElement("checkoutToken")] public string CheckoutToken { get; set; } = string.Empty;
    [BsonElement("createdAt")] public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    [BsonElement("customerName")] public string CustomerName { get; set; } = string.Empty;
    [BsonElement("phone")] public string Phone { get; set; } = string.Empty;
    [BsonElement("address")] public string Address { get; set; } = string.Empty;
    [BsonElement("note")] public string Note { get; set; } = string.Empty;
    [BsonElement("status")] public string Status { get; set; } = "Pending";
    [BsonElement("voucherCode")] public string VoucherCode { get; set; } = string.Empty;
    [BsonElement("voucherTitle")] public string VoucherTitle { get; set; } = string.Empty;
    [BsonElement("items")] public List<OrderItemDoc> Items { get; set; } = [];
    [BsonElement("history")] public List<OrderHistoryDoc> History { get; set; } = [];
    [BsonElement("payment")] public OrderPaymentDoc Payment { get; set; } = new();
}

[BsonIgnoreExtraElements]
public sealed class OrderItemDoc
{
    [BsonElement("productId")] public string ProductId { get; set; } = string.Empty;
    [BsonElement("name")] public string Name { get; set; } = string.Empty;
    [BsonElement("image")] public string Image { get; set; } = string.Empty;
    [BsonElement("options")] public string Options { get; set; } = string.Empty;
    [BsonElement("unitPrice")] [BsonRepresentation(BsonType.Double)] public decimal UnitPrice { get; set; }
    [BsonElement("quantity")] public int Quantity { get; set; }
    [BsonElement("discountAmount")] [BsonRepresentation(BsonType.Double)] public decimal DiscountAmount { get; set; }
}

[BsonIgnoreExtraElements]
public sealed class OrderHistoryDoc
{
    [BsonElement("status")] public string Status { get; set; } = string.Empty;
    [BsonElement("at")] public DateTime At { get; set; } = DateTime.UtcNow;
}

[BsonIgnoreExtraElements]
public sealed class OrderPaymentDoc
{
    [BsonElement("method")] public string Method { get; set; } = PaymentMethods.Cod;
    [BsonElement("status")] public string Status { get; set; } = PaymentStatuses.Unpaid;
    [BsonElement("bankAccountId")] public string? BankAccountId { get; set; }
    [BsonElement("amount")] [BsonRepresentation(BsonType.Double)] public decimal Amount { get; set; }
    [BsonElement("expiresAt")] public DateTime? ExpiresAt { get; set; }
    [BsonElement("paidAt")] public DateTime? PaidAt { get; set; }
    [BsonElement("attempts")] public List<PaymentAttemptDoc> Attempts { get; set; } = [];
}

[BsonIgnoreExtraElements]
public sealed class PaymentAttemptDoc
{
    [BsonElement("txnRef")] public string TxnRef { get; set; } = string.Empty;
    [BsonElement("createdAt")] public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    [BsonElement("responseCode")] public string ResponseCode { get; set; } = string.Empty;
    [BsonElement("transactionStatus")] public string TransactionStatus { get; set; } = string.Empty;
    [BsonElement("transactionNo")] public string TransactionNo { get; set; } = string.Empty;
    [BsonElement("bankCode")] public string BankCode { get; set; } = string.Empty;
    [BsonElement("payDate")] public string PayDate { get; set; } = string.Empty;
    [BsonElement("source")] public string Source { get; set; } = string.Empty;
    [BsonElement("processedAt")] public DateTime? ProcessedAt { get; set; }
}

/// <summary>Collection: invoices — Hóa đơn bán hàng tại quầy POS (nhúng khachHang & chiTiet[]).</summary>
[BsonIgnoreExtraElements]
public sealed class InvoiceDocument
{
    [BsonId]
    [BsonElement("_id")]
    public string MaHD { get; set; } = string.Empty;

    [BsonElement("ngayLap")] public DateTime NgayLap { get; set; } = DateTime.UtcNow;
    [BsonElement("khachHang")] public InvoiceCustomerDoc KhachHang { get; set; } = new();
    [BsonElement("nhanVien")] public string NhanVien { get; set; } = string.Empty;
    [BsonElement("chiTiet")] public List<InvoiceItemDoc> ChiTiet { get; set; } = [];
    [BsonElement("tongTien")] [BsonRepresentation(BsonType.Double)] public decimal TongTien { get; set; }
    [BsonElement("ghiChu")] public string GhiChu { get; set; } = string.Empty;
    [BsonElement("checkoutToken")] public string CheckoutToken { get; set; } = string.Empty;
    [BsonElement("paymentMethod")] public string PaymentMethod { get; set; } = "Cash";
}

[BsonIgnoreExtraElements]
public sealed class InvoiceCustomerDoc
{
    [BsonElement("tenKH")] public string TenKH { get; set; } = string.Empty;
    [BsonElement("soDienThoai")] public string SoDienThoai { get; set; } = string.Empty;
    [BsonElement("diaChi")] public string DiaChi { get; set; } = string.Empty;
}

[BsonIgnoreExtraElements]
public sealed class InvoiceItemDoc
{
    [BsonElement("maSP")] public string MaSP { get; set; } = string.Empty;
    [BsonElement("tenSP")] public string TenSP { get; set; } = string.Empty;
    [BsonElement("soLuong")] public int SoLuong { get; set; }
    [BsonElement("donGia")] [BsonRepresentation(BsonType.Double)] public decimal DonGia { get; set; }
    [BsonElement("thanhTien")] [BsonRepresentation(BsonType.Double)] public decimal ThanhTien { get; set; }
    [BsonElement("unitCodes")] public List<string> UnitCodes { get; set; } = [];
}

/// <summary>Collection: stock_units — Sổ định danh từng thiết bị theo IMEI / Serial.</summary>
[BsonIgnoreExtraElements]
public sealed class StockUnitDocument
{
    [BsonId]
    [BsonElement("_id")]
    public string Code { get; set; } = string.Empty;

    [BsonElement("alternateCode")] public string? AlternateCode { get; set; }
    [BsonElement("productId")] public string ProductId { get; set; } = string.Empty;
    [BsonElement("productName")] public string ProductName { get; set; } = string.Empty;
    [BsonElement("status")] public string Status { get; set; } = "Available";
    [BsonElement("registeredAt")] public DateTime RegisteredAt { get; set; } = DateTime.UtcNow;
    [BsonElement("registeredBy")] public string RegisteredBy { get; set; } = string.Empty;
    [BsonElement("reference")] public string Reference { get; set; } = string.Empty;
    [BsonElement("channel")] public string Channel { get; set; } = string.Empty;
    [BsonElement("soldAt")] public DateTime? SoldAt { get; set; }
    [BsonElement("salePrice")] [BsonRepresentation(BsonType.Double)] public decimal SalePrice { get; set; }
    [BsonElement("employee")] public string Employee { get; set; } = string.Empty;
}

/// <summary>Collection: vouchers — Mã và thẻ giảm giá (nhúng mảng productIds[]).</summary>
[BsonIgnoreExtraElements]
public sealed class VoucherDocument
{
    [BsonId]
    [BsonElement("_id")]
    public string Code { get; set; } = string.Empty;

    [BsonElement("title")] public string Title { get; set; } = string.Empty;
    [BsonElement("discountType")] public string DiscountType { get; set; } = "FixedAmount";
    [BsonElement("discountValue")] [BsonRepresentation(BsonType.Double)] public decimal DiscountValue { get; set; }
    [BsonElement("minOrderAmount")] [BsonRepresentation(BsonType.Double)] public decimal MinOrderAmount { get; set; }
    [BsonElement("maxDiscount")] [BsonRepresentation(BsonType.Double)] public decimal? MaxDiscount { get; set; }
    [BsonElement("startDate")] public string StartDate { get; set; } = string.Empty;
    [BsonElement("expiryDate")] public string ExpiryDate { get; set; } = string.Empty;
    [BsonElement("status")] public string Status { get; set; } = "unused";
    [BsonElement("usageLimit")] public int UsageLimit { get; set; } = 1;
    [BsonElement("perAccountLimit")] public int PerAccountLimit { get; set; } = 1;
    [BsonElement("isPublic")] public bool IsPublic { get; set; }
    [BsonElement("description")] public string Description { get; set; } = string.Empty;
    [BsonElement("benefits")] public string Benefits { get; set; } = string.Empty;
    [BsonElement("productIds")] public List<string> ProductIds { get; set; } = [];
}

/// <summary>Collection: bank_accounts — Tài khoản ngân hàng nhận thanh toán VietQR.</summary>
[BsonIgnoreExtraElements]
public sealed class BankAccountDocument
{
    [BsonId]
    [BsonElement("_id")]
    public string Id { get; set; } = string.Empty;

    [BsonElement("bankCode")] public string BankCode { get; set; } = "MB";
    [BsonElement("bankName")] public string BankName { get; set; } = string.Empty;
    [BsonElement("bin")] public string Bin { get; set; } = string.Empty;
    [BsonElement("accountNumber")] public string AccountNumber { get; set; } = string.Empty;
    [BsonElement("accountName")] public string AccountName { get; set; } = string.Empty;
    [BsonElement("branch")] public string Branch { get; set; } = string.Empty;
    [BsonElement("label")] public string Label { get; set; } = string.Empty;
    [BsonElement("qrTemplate")] public string QrTemplate { get; set; } = "compact2";
    [BsonElement("customQrImage")] public string CustomQrImage { get; set; } = string.Empty;
    [BsonElement("isDefault")] public bool IsDefault { get; set; }
    [BsonElement("isActive")] public bool IsActive { get; set; } = true;
    [BsonElement("createdAt")] public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>Collection: banners — Banner quảng cáo trang chủ.</summary>
[BsonIgnoreExtraElements]
public sealed class BannerDocument
{
    [BsonId]
    [BsonElement("_id")]
    public string MaQC { get; set; } = string.Empty;

    [BsonElement("tieuDe")] public string TieuDe { get; set; } = string.Empty;
    [BsonElement("moTa")] public string MoTa { get; set; } = string.Empty;
    [BsonElement("hinhAnh")] public string HinhAnh { get; set; } = string.Empty;
    [BsonElement("thuTu")] public int ThuTu { get; set; } = 1;
    [BsonElement("thoiGianChuyenGiay")] public int ThoiGianChuyenGiay { get; set; } = 6;
    [BsonElement("dangHienThi")] public bool DangHienThi { get; set; } = true;
    [BsonElement("promotionCode")] public string PromotionCode { get; set; } = string.Empty;
}

/// <summary>Collection: news — Bài viết tin tức công nghệ (có Text Index tìm kiếm toàn văn).</summary>
[BsonIgnoreExtraElements]
public sealed class NewsDocument
{
    [BsonId]
    [BsonElement("_id")]
    public string MaTT { get; set; } = string.Empty;

    [BsonElement("tieuDe")] public string TieuDe { get; set; } = string.Empty;
    [BsonElement("tomTat")] public string TomTat { get; set; } = string.Empty;
    [BsonElement("noiDung")] public string NoiDung { get; set; } = string.Empty;
    [BsonElement("hinhAnh")] public string HinhAnh { get; set; } = string.Empty;
    [BsonElement("ngayDang")] public DateTime NgayDang { get; set; } = DateTime.UtcNow;
    [BsonElement("danhMuc")] public string DanhMuc { get; set; } = "Tin công nghệ";
    [BsonElement("tacGia")] public string TacGia { get; set; } = "Ban biên tập";
    [BsonElement("lienKetGoc")] public string LienKetGoc { get; set; } = string.Empty;
    [BsonElement("luotXem")] public int LuotXem { get; set; }
    [BsonElement("noiBat")] public bool NoiBat { get; set; }
}

/// <summary>Collection: support_chats — Hội thoại tư vấn khách hàng (nhúng context và mảng messages[]).</summary>
[BsonIgnoreExtraElements]
public sealed class SupportChatDocument
{
    [BsonId]
    [BsonElement("_id")]
    public string Id { get; set; } = string.Empty;

    [BsonElement("name")] public string Name { get; set; } = string.Empty;
    [BsonElement("adminRead")] public long AdminRead { get; set; }
    [BsonElement("customerRead")] public long CustomerRead { get; set; }
    [BsonElement("contextVersion")] public long ContextVersion { get; set; }
    [BsonElement("context")] public SupportContextDoc? Context { get; set; }
    [BsonElement("messages")] public List<SupportMessageDoc> Messages { get; set; } = [];
    [BsonElement("updatedAt")] public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

[BsonIgnoreExtraElements]
public sealed class SupportContextDoc
{
    [BsonElement("kind")] public string Kind { get; set; } = string.Empty;
    [BsonElement("referenceId")] public string ReferenceId { get; set; } = string.Empty;
    [BsonElement("title")] public string Title { get; set; } = string.Empty;
    [BsonElement("image")] public string Image { get; set; } = string.Empty;
    [BsonElement("description")] public string Description { get; set; } = string.Empty;
    [BsonElement("amount")] [BsonRepresentation(BsonType.Double)] public decimal Amount { get; set; }
    [BsonElement("status")] public string Status { get; set; } = string.Empty;
    [BsonElement("available")] public bool Available { get; set; }
    [BsonElement("updatedAt")] public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    [BsonElement("changedBy")] public string ChangedBy { get; set; } = string.Empty;
}

[BsonIgnoreExtraElements]
public sealed class SupportMessageDoc
{
    [BsonElement("id")] public long Id { get; set; }
    [BsonElement("role")] public string Role { get; set; } = "User";
    [BsonElement("name")] public string Name { get; set; } = string.Empty;
    [BsonElement("text")] public string Text { get; set; } = string.Empty;
    [BsonElement("at")] public DateTime At { get; set; } = DateTime.UtcNow;
    [BsonElement("clientId")] public string ClientId { get; set; } = string.Empty;
    [BsonElement("kind")] public string Kind { get; set; } = "Text";
    [BsonElement("context")] public SupportContextDoc? Context { get; set; }
}

/// <summary>Collection: reviews — Đánh giá sản phẩm từ khách hàng đã mua hàng thành công.</summary>
[BsonIgnoreExtraElements]
public sealed class ReviewDocument
{
    [BsonId]
    [BsonElement("_id")]
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    [BsonElement("productId")] public string ProductId { get; set; } = string.Empty;
    [BsonElement("accountId")] public string AccountId { get; set; } = string.Empty;
    [BsonElement("orderId")] public string OrderId { get; set; } = string.Empty;
    [BsonElement("customerName")] public string CustomerName { get; set; } = string.Empty;
    [BsonElement("rating")] public int Rating { get; set; }
    [BsonElement("content")] public string Content { get; set; } = string.Empty;
    [BsonElement("createdAt")] public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
