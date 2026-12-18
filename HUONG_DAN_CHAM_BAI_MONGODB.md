# Hướng dẫn Chạy & Chấm bài — PhoneStore (Học phần Cơ sở dữ liệu Phi quan hệ · MongoDB)

> **Nhánh Git:** `nosql-mongodb` *(nhánh `main` vẫn giữ nguyên phiên bản học phần Công nghệ XML để đối chiếu hoặc chuyển lại bất cứ lúc nào bằng `git checkout main`).*

---

## 1. Kiến trúc Dữ liệu Phi quan hệ (MongoDB Document Modeling)

Hệ thống chuyển đổi 100% tầng lưu trữ sang **MongoDB (`MongoDB.Driver` 3.2.1)** trên nền **ASP.NET Core MVC (.NET 9)** với **11 Collections**, áp dụng đầy đủ các mẫu thiết kế tài liệu (NoSQL Patterns):

| # | Collection | Mẫu thiết kế NoSQL áp dụng | Indexes nổi bật |
|---|---|---|---|
| 1 | `products` | **Embedded Document:** gộp thông số kỹ thuật (`thongSo`) và cấu hình phiên bản/màu/bảo hành (`variant`) vào cùng 1 document | Compound `(maHang, giaBan)`, `soLuongTon`, `variant.modelSeries`, **Text Index** `(tenSP, moTa, thongSo.chip)` |
| 2 | `orders` | **Embedded Document + Array:** nhúng trực tiếp `items[]`, `history[]`, `payment` (kèm `attempts[]`) | Compound `(accountId, createdAt)`, `(status, createdAt)`, `(payment.method, payment.status)` |
| 3 | `invoices` | **Embedded Document:** nhúng `khachHang` và mảng `chiTiet[]` (kèm `unitCodes[]` IMEI đã bán) | `ngayLap` (desc), `checkoutToken` |
| 4 | `accounts` | Bảo mật mật khẩu băm PBKDF2 (`PasswordHasher`, khóa tải JSON thô) | **Unique** `usernameLower`, **Unique** `emailLower`, `(role, createdAt)` |
| 5 | `stock_units` | **Reference Pattern:** mỗi thiết bị vật lý là 1 document (`_id = IMEI/Serial`) | Compound `(productId, status)`, `reference`, **Sparse** `alternateCode` |
| 6 | `vouchers` | **Embedded Array:** lưu mảng `productIds[]` trực tiếp trong document (thay bảng trung gian N-N) | Compound `(status, isPublic, expiryDate)` |
| 7 | `bank_accounts` | Đa tài khoản nhận VietQR (mặc định MB Bank `0343671496` + Vietcombank) | `accountNumber` |
| 8 | `banners` | Banner trang chủ liên kết mã ưu đãi | Compound `(dangHienThi, thuTu)` |
| 9 | `news` | Bài viết công nghệ kèm đếm lượt xem nguyên tử (`$inc`) | Compound `(danhMuc, ngayDang)`, **Text Index** `(tieuDe, tomTat, noiDung)` |
| 10 | `support_chats` | **Embedded Bucket Pattern:** nhúng `context` và mảng `messages[]` cho chat SSE real-time | `updatedAt` (desc) |
| 11 | `reviews` | Đánh giá từ khách đã nhận hàng (`Delivered`) | Compound `(productId, createdAt)` |

Toàn bộ **11 Collections** đều được cài đặt **`$jsonSchema` Validator** trực tiếp trên MongoDB Server (`validationLevel: "moderate"`, `validationAction: "error"`).

---

## 2. Cách khởi động nhanh (3 bước)

### Bước 1 — Bật MongoDB bằng Docker
```powershell
docker compose up -d
```
- MongoDB 7 chạy tại **`mongodb://localhost:27017`**, database **`PhoneStoreNoSQL`**.
- Có thể mở **MongoDB Compass** kết nối thẳng tới `mongodb://localhost:27017` để quan sát toàn bộ 11 Collections, Indexes và Schema Validation trực quan.
- *(Nếu dùng MongoDB Atlas cloud, chỉ cần sửa `ConnectionStrings:MongoDb` trong `appsettings.json` thành chuỗi `mongodb+srv://...`).*

### Bước 2 — Chạy ứng dụng Web
```powershell
dotnet run --launch-profile http
```
- Lần chạy đầu tiên, `MongoDbContext.EnsureInitialized()` tự động:
  1. Tạo đủ **11 Collections** kèm **`$jsonSchema` Validator**.
  2. Tạo toàn bộ **Indexes** (Unique, Compound, Sparse, Text).
  3. Tự động nạp dữ liệu mẫu từ `Data/Seed/*.json` (60 sản phẩm, 24 hóa đơn POS, 20 đơn mẫu, 4 voucher, 2 tài khoản QR ngân hàng, 3 banner, 81 tin tức).
  4. Nếu chưa có tài khoản Admin, sinh mã khởi tạo một lần tại `Data/AdminSetup.key` → mở `http://localhost:5193/Account/Setup` để tạo Quản trị viên.

### Bước 3 — Chạy bộ Kiểm thử tự động
```powershell
dotnet run --project Tests/QuanLyBanDienThoai.Tests
```
- Kiểm thử tự động trên database tách biệt `PhoneStoreNoSQL_Test_*` (tự động xóa sau khi chạy xong): kiểm tra `$jsonSchema` từ chối dữ liệu sai ở mức DB, CRUD + `$inc`, 10/10 truy vấn Find & Aggregation Pipeline, thanh toán VietQR Webhook (chống lệch tiền, chống STK lạ, chống trừ kho trùng), POS IMEI và Export/Import JSON.

---

## 3. Các màn hình trọng tâm để Demo môn CSDL Phi quan hệ

| STT | Tính năng NoSQL / MongoDB | Đường dẫn | Nội dung trình diễn |
|---|---|---|---|
| 1 | **Tổng quan 11 Collections, `$jsonSchema` & Indexes** | `/AdminData` | Xem số Document, dung lượng BSON, số Index, trạng thái `$jsonSchema OK` của 11 Collections. Bấm **Xem $jsonSchema & Index** ở bất kỳ thẻ nào để kiểm tra `$nor: [{ $jsonSchema }]` trực tiếp trên MongoDB. |
| 2 | **MongoDB Query & Aggregation Explorer** | `/AdminData/QueryExplorer` | Chạy trực tiếp 10 truy vấn mẫu (`$gte`, `$lt`, `$regex` dot notation, `$group`, `$sum`, `$avg`, `$unwind`, `$lookup`, `$project`) hoặc tự gõ JSON Find / Pipeline xem kết quả + thời gian thực thi (ms). |
| 3 | **Công cụ Seed, Export/Import JSON & Script `mongosh`** | `/AdminData/MongoTools` | Bấm **Ping MongoDB**, **Áp dụng $jsonSchema + Seed**, xem trước/Import JSON (có kiểm định `$jsonSchema` thật) và tải kịch bản `Database/PhoneStore_MongoDB.js` để chạy trên **MongoDB Compass**. |
| 4 | **Báo cáo danh mục lọc động & JSON REST API** | `/DienThoai/Catalogue` & `/api/products` | Lọc trực tiếp từ `db.products` bằng `FilterDefinition` / `$regex` và gọi API JSON trên Postman (`Postman/PhoneStore_Payment_Webhook.postman_collection.json`). |
| 5 | **Thanh toán VietQR tự động + POS IMEI + Thống kê 90 ngày** | `/BankAccounts`, `/HoaDon/Create`, `/ThongKe` | Quét/gửi Webhook MB Bank `0343671496` → tự động cập nhật `orders` & trừ tồn `products` trên MongoDB trong 2–3 giây. |

---

## 4. Chuyển đổi qua lại giữa 2 học phần bằng Git

```powershell
# Chuyển sang nhánh học phần Công nghệ XML
git checkout main

# Chuyển sang nhánh học phần CSDL Phi quan hệ (MongoDB)
git checkout nosql-mongodb
```
