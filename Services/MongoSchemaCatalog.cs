using MongoDB.Bson;
using QuanLyBanDienThoai.Models;

namespace QuanLyBanDienThoai.Services;

public sealed record MongoCollectionMeta(
    string Key,
    string CollectionName,
    string DisplayName,
    string ModelingNote,
    bool AllowDownload,
    string JsonSchema);

/// <summary>
/// Danh mục 11 Collections chuẩn NoSQL MongoDB kèm ràng buộc $jsonSchema Validator và 10 câu truy vấn / Aggregation Pipeline mẫu.
/// </summary>
public static class MongoSchemaCatalog
{
    public const string Products = "products";
    public const string Accounts = "accounts";
    public const string Orders = "orders";
    public const string Invoices = "invoices";
    public const string StockUnits = "stock_units";
    public const string Vouchers = "vouchers";
    public const string BankAccounts = "bank_accounts";
    public const string Banners = "banners";
    public const string News = "news";
    public const string SupportChats = "support_chats";
    public const string Reviews = "reviews";

    public static IReadOnlyList<MongoCollectionMeta> Collections { get; } =
    [
        new(
            "products", Products, "Danh mục sản phẩm & biến thể",
            "Embedded Document: gộp thông số kỹ thuật (thongSo) và cấu hình phiên bản/màu/bảo hành (variant) vào cùng 1 document.",
            true,
            """
            {
              "bsonType": "object",
              "required": ["_id", "tenSP", "maHang", "tenHang", "giaBan", "soLuongTon", "thongSo"],
              "properties": {
                "_id": { "bsonType": "string", "minLength": 2, "maxLength": 64 },
                "tenSP": { "bsonType": "string", "minLength": 1 },
                "maHang": { "bsonType": "string", "minLength": 2 },
                "tenHang": { "bsonType": "string", "minLength": 1 },
                "giaBan": { "bsonType": ["double", "int", "long", "decimal"], "minimum": 0 },
                "soLuongTon": { "bsonType": "int", "minimum": 0 },
                "thongSo": {
                  "bsonType": "object",
                  "properties": {
                    "manHinh": { "bsonType": "string" },
                    "ram": { "bsonType": "string" },
                    "boNhoTrong": { "bsonType": "string" },
                    "pin": { "bsonType": "string" },
                    "chip": { "bsonType": "string" }
                  }
                },
                "variant": { "bsonType": "object" }
              }
            }
            """
        ),
        new(
            "orders", Orders, "Đơn hàng trực tuyến",
            "Embedded Document + Array: nhúng trực tiếp items[], history[] và sub-document payment (kèm attempts[]) để đọc/ghi 1 đơn nguyên tử.",
            true,
            """
            {
              "bsonType": "object",
              "required": ["_id", "accountId", "status", "customerName", "phone", "items", "history", "payment"],
              "properties": {
                "_id": { "bsonType": "string", "minLength": 5 },
                "accountId": { "bsonType": "string", "minLength": 1 },
                "status": { "enum": ["Pending", "Confirmed", "Shipping", "Delivered", "Cancelled"] },
                "customerName": { "bsonType": "string", "minLength": 1 },
                "items": {
                  "bsonType": "array",
                  "minItems": 1,
                  "items": {
                    "bsonType": "object",
                    "required": ["productId", "name", "unitPrice", "quantity"],
                    "properties": {
                      "productId": { "bsonType": "string" },
                      "quantity": { "bsonType": "int", "minimum": 1 },
                      "unitPrice": { "bsonType": ["double", "int", "long", "decimal"], "minimum": 0 }
                    }
                  }
                },
                "payment": {
                  "bsonType": "object",
                  "required": ["method", "status", "amount"],
                  "properties": {
                    "method": { "enum": ["COD", "VNPAY", "VIETQR"] },
                    "status": { "enum": ["Unpaid", "Paid", "Failed", "Expired", "Cancelled", "PaidLate"] },
                    "amount": { "bsonType": ["double", "int", "long", "decimal"], "minimum": 0 }
                  }
                }
              }
            }
            """
        ),
        new(
            "invoices", Invoices, "Hóa đơn bán tại quầy (POS)",
            "Embedded Document: nhúng khachHang và mảng chiTiet[] (gồm mảng unitCodes[] IMEI đã bán) vào từng chứng từ POS.",
            true,
            """
            {
              "bsonType": "object",
              "required": ["_id", "ngayLap", "khachHang", "chiTiet", "tongTien"],
              "properties": {
                "_id": { "bsonType": "string", "minLength": 2 },
                "khachHang": {
                  "bsonType": "object",
                  "required": ["tenKH"],
                  "properties": { "tenKH": { "bsonType": "string", "minLength": 1 } }
                },
                "chiTiet": { "bsonType": "array", "minItems": 1 },
                "tongTien": { "bsonType": ["double", "int", "long", "decimal"], "minimum": 0 }
              }
            }
            """
        ),
        new(
            "accounts", Accounts, "Tài khoản & phân quyền",
            "Unique Index trên usernameLower và emailLower. Bị khóa tải JSON thô để bảo vệ passwordHash và securityStamp.",
            false,
            """
            {
              "bsonType": "object",
              "required": ["_id", "username", "email", "role", "passwordHash"],
              "properties": {
                "_id": { "bsonType": "string", "minLength": 1 },
                "username": { "bsonType": "string", "minLength": 3 },
                "email": { "bsonType": "string", "minLength": 3 },
                "role": { "enum": ["Admin", "User"] },
                "passwordHash": { "bsonType": "string", "minLength": 10 }
              }
            }
            """
        ),
        new(
            "stock_units", StockUnits, "Sổ mã máy IMEI / Serial",
            "Reference Pattern: mỗi thiết bị vật lý là 1 document (_id = IMEI/Serial) có Compound Index (productId, status) để giữ máy khi duyệt đơn.",
            true,
            """
            {
              "bsonType": "object",
              "required": ["_id", "productId", "status", "registeredAt"],
              "properties": {
                "_id": { "bsonType": "string", "minLength": 3, "maxLength": 80 },
                "productId": { "bsonType": "string", "minLength": 1 },
                "status": { "enum": ["Available", "Reserved", "Sold"] }
              }
            }
            """
        ),
        new(
            "vouchers", Vouchers, "Mã & thẻ giảm giá",
            "Embedded Array: lưu trực tiếp mảng productIds[] phạm vi áp dụng ngay trong document Voucher (thay bảng trung gian N-N).",
            true,
            """
            {
              "bsonType": "object",
              "required": ["_id", "title", "discountType", "discountValue", "status"],
              "properties": {
                "_id": { "bsonType": "string", "minLength": 3, "maxLength": 32 },
                "title": { "bsonType": "string", "minLength": 1 },
                "discountType": { "enum": ["FixedAmount", "Percentage"] },
                "discountValue": { "bsonType": ["double", "int", "long", "decimal"], "minimum": 1 },
                "status": { "enum": ["unused", "disabled"] },
                "productIds": { "bsonType": "array", "items": { "bsonType": "string" } }
              }
            }
            """
        ),
        new(
            "bank_accounts", BankAccounts, "Tài khoản QR ngân hàng",
            "Cấu hình đa tài khoản VietQR nhận chuyển khoản (MB Bank, Vietcombank…) dùng cho cả Online Checkout, POS và đối soát Webhook.",
            true,
            """
            {
              "bsonType": "object",
              "required": ["_id", "bankCode", "bankName", "accountNumber", "accountName"],
              "properties": {
                "_id": { "bsonType": "string", "minLength": 2 },
                "bankCode": { "bsonType": "string", "minLength": 2 },
                "accountNumber": { "bsonType": "string", "minLength": 4, "maxLength": 32 },
                "accountName": { "bsonType": "string", "minLength": 2 },
                "isDefault": { "bsonType": "bool" },
                "isActive": { "bsonType": "bool" }
              }
            }
            """
        ),
        new(
            "banners", Banners, "Banner quảng cáo trang chủ",
            "Lưu thứ tự hiển thị (Index thuTu), thời gian chuyển slide và mã ưu đãi liên kết.",
            true,
            """
            {
              "bsonType": "object",
              "required": ["_id", "tieuDe", "thuTu", "dangHienThi"],
              "properties": {
                "_id": { "bsonType": "string", "minLength": 1 },
                "tieuDe": { "bsonType": "string", "minLength": 1 },
                "thuTu": { "bsonType": "int", "minimum": 1 },
                "dangHienThi": { "bsonType": "bool" }
              }
            }
            """
        ),
        new(
            "news", News, "Tin tức công nghệ",
            "Trang bị MongoDB Text Index trên (tieuDe, tomTat, noiDung) và Index (danhMuc, ngayDang) phục vụ tìm kiếm bài viết nhanh.",
            true,
            """
            {
              "bsonType": "object",
              "required": ["_id", "tieuDe", "danhMuc", "ngayDang"],
              "properties": {
                "_id": { "bsonType": "string", "minLength": 2 },
                "tieuDe": { "bsonType": "string", "minLength": 1 },
                "danhMuc": { "bsonType": "string", "minLength": 1 },
                "luotXem": { "bsonType": "int", "minimum": 0 },
                "noiBat": { "bsonType": "bool" }
              }
            }
            """
        ),
        new(
            "support_chats", SupportChats, "Hội thoại tư vấn khách hàng",
            "Embedded Bucket Pattern: nhúng context sản phẩm/đơn đang tư vấn và mảng messages[] vào mỗi hội thoại khách hàng.",
            false,
            """
            {
              "bsonType": "object",
              "required": ["_id", "name", "messages"],
              "properties": {
                "_id": { "bsonType": "string", "minLength": 1 },
                "name": { "bsonType": "string" },
                "messages": { "bsonType": "array" }
              }
            }
            """
        ),
        new(
            "reviews", Reviews, "Đánh giá sản phẩm",
            "Compound Index (productId, createdAt) để tải nhanh nhận xét theo từng SKU và đối chiếu đơn đã giao.",
            true,
            """
            {
              "bsonType": "object",
              "required": ["_id", "productId", "accountId", "rating", "content"],
              "properties": {
                "_id": { "bsonType": "string" },
                "productId": { "bsonType": "string", "minLength": 1 },
                "accountId": { "bsonType": "string", "minLength": 1 },
                "rating": { "bsonType": "int", "minimum": 1, "maximum": 5 },
                "content": { "bsonType": "string", "minLength": 1, "maxLength": 1200 }
              }
            }
            """
        )
    ];

    public static MongoCollectionMeta? Resolve(string? keyOrName) =>
        string.IsNullOrWhiteSpace(keyOrName)
            ? null
            : Collections.FirstOrDefault(c =>
                c.Key.Equals(keyOrName.Trim(), StringComparison.OrdinalIgnoreCase) ||
                c.CollectionName.Equals(keyOrName.Trim(), StringComparison.OrdinalIgnoreCase));

    public static BsonDocument ParseSchemaDocument(MongoCollectionMeta meta) => BsonDocument.Parse(meta.JsonSchema);

    /// <summary>10 câu truy vấn Find & Aggregation Pipeline kinh điển cho môn Cơ sở dữ liệu Phi quan hệ (MongoDB).</summary>
    public static IReadOnlyList<MongoQueryPreset> QueryPresets { get; } =
    [
        new(
            "Q1", Products, "find",
            "Lọc điện thoại Apple có giá từ 25 triệu ($gte)",
            """{ "maHang": "APPLE", "giaBan": { "$gte": 25000000 } }""",
            "Truy vấn Find cơ bản kết hợp điều kiện bằng và toán tử so sánh $gte."
        ),
        new(
            "Q2", Products, "find",
            "Tìm sản phẩm dùng chip Snapdragon ($regex trên sub-document)",
            """{ "thongSo.chip": { "$regex": "Snapdragon", "$options": "i" } }""",
            "Truy vấn xuyên vào trường lồng nhau (dot notation: thongSo.chip) với biểu thức chính quy không phân biệt hoa thường."
        ),
        new(
            "Q3", Products, "find",
            "Cảnh báo sản phẩm sắp hết hàng (soLuongTon < 5)",
            """{ "soLuongTon": { "$lt": 5 } }""",
            "Lọc tồn kho thấp bằng toán tử $lt để quản trị viên nhập hàng kịp thời."
        ),
        new(
            "Q4", Products, "aggregate",
            "Thống kê số phiên bản, tổng tồn kho & giá TB theo từng hãng ($group)",
            """
            [
              {
                "$group": {
                  "_id": "$tenHang",
                  "soPhienBan": { "$sum": 1 },
                  "tongTonKho": { "$sum": "$soLuongTon" },
                  "giaTrungBinh": { "$avg": "$giaBan" },
                  "giaTriTonKho": { "$sum": { "$multiply": ["$giaBan", "$soLuongTon"] } }
                }
              },
              { "$sort": { "tongTonKho": -1 } }
            ]
            """,
            "Aggregation Pipeline dùng $group, $sum, $avg, $multiply và $sort."
        ),
        new(
            "Q5", Products, "aggregate",
            "Tính tổng toàn bộ số máy tồn kho & giá trị kho ($group _id: null)",
            """
            [
              {
                "$group": {
                  "_id": null,
                  "tongSKU": { "$sum": 1 },
                  "tongSoMayTon": { "$sum": "$soLuongTon" },
                  "tongGiaTriKho": { "$sum": { "$multiply": ["$giaBan", "$soLuongTon"] } }
                }
              }
            ]
            """,
            "Tổng hợp toàn Collection tương đương hàm sum() trên toàn cửa hàng."
        ),
        new(
            "Q6", Invoices, "aggregate",
            "Top 5 sản phẩm bán chạy nhất tại quầy POS ($unwind + $group)",
            """
            [
              { "$unwind": "$chiTiet" },
              {
                "$group": {
                  "_id": "$chiTiet.maSP",
                  "tenSP": { "$first": "$chiTiet.tenSP" },
                  "soMayDaBan": { "$sum": "$chiTiet.soLuong" },
                  "doanhThuPOS": { "$sum": "$chiTiet.thanhTien" }
                }
              },
              { "$sort": { "doanhThuPOS": -1 } },
              { "$limit": 5 }
            ]
            """,
            "Tách mảng nhúng chiTiet[] bằng $unwind rồi gom nhóm tính doanh thu POS theo từng SKU."
        ),
        new(
            "Q7", Orders, "aggregate",
            "Phân bố đơn hàng trực tuyến theo trạng thái & doanh thu ($group)",
            """
            [
              {
                "$group": {
                  "_id": "$status",
                  "soDonHang": { "$sum": 1 },
                  "tongGiaTri": { "$sum": "$payment.amount" }
                }
              },
              { "$sort": { "soDonHang": -1 } }
            ]
            """,
            "Tổng hợp trạng thái đơn hàng trực tuyến (Pending/Confirmed/Shipping/Delivered/Cancelled) cùng giá trị từ payment.amount."
        ),
        new(
            "Q8", Orders, "aggregate",
            "Nối đơn hàng VietQR với thông tin ngân hàng nhận tiền ($lookup)",
            """
            [
              { "$match": { "payment.method": "VIETQR" } },
              {
                "$lookup": {
                  "from": "bank_accounts",
                  "localField": "payment.bankAccountId",
                  "foreignField": "_id",
                  "as": "nganHangNhan"
                }
              },
              {
                "$project": {
                  "_id": 1,
                  "customerName": 1,
                  "status": 1,
                  "paymentStatus": "$payment.status",
                  "amount": "$payment.amount",
                  "bank": { "$arrayElemAt": ["$nganHangNhan.bankName", 0] },
                  "accountNumber": { "$arrayElemAt": ["$nganHangNhan.accountNumber", 0] }
                }
              }
            ]
            """,
            "Minh họa phép nối $lookup giữa collection orders và bank_accounts kèm $project."
        ),
        new(
            "Q9", News, "aggregate",
            "Thống kê số bài viết và tổng lượt xem theo chuyên mục tin tức",
            """
            [
              {
                "$group": {
                  "_id": "$danhMuc",
                  "soBaiViet": { "$sum": 1 },
                  "tongLuotXem": { "$sum": "$luotXem" }
                }
              },
              { "$sort": { "tongLuotXem": -1 } }
            ]
            """,
            "Phân tích nội dung bài viết công nghệ trong collection news."
        ),
        new(
            "Q10", Vouchers, "find",
            "Lọc voucher đang mở công khai có áp dụng danh sách SKU ($size / $exists)",
            """{ "status": "unused", "isPublic": true }""",
            "Truy vấn nhanh các thẻ ưu đãi đang hiệu lực hiển thị cho khách hàng."
        )
    ];
}
