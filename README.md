<p align="center">
  <img src="wwwroot/images/logo.png" width="96" alt="Logo hệ thống quản lý bán điện thoại" />
</p>

# Quản lý bán điện thoại di động — Phiên bản MongoDB (NoSQL)

Đồ án học phần **Cơ sở dữ liệu Phi quan hệ (NoSQL · MongoDB)** *(nhánh Git `nosql-mongodb`, tách từ đồ án PhoneStore gốc ở nhánh `main`)*. Hệ thống xây dựng website tham khảo giá, mua điện thoại trực tuyến, thanh toán **VietQR tự động qua Webhook**, bán hàng tại quầy **POS kèm IMEI/Serial** và quản trị cửa hàng sử dụng **ASP.NET Core MVC (.NET 9)** kết hợp **MongoDB (`MongoDB.Driver`)**.

## 1. Kiến trúc Cơ sở dữ liệu Phi quan hệ (MongoDB)

| Thành phần | Công nghệ / vai trò |
| --- | --- |
| Nền tảng | C#, ASP.NET Core MVC, `.NET 9` |
| CSDL NoSQL | **MongoDB 7** (`MongoDB.Driver 3.2.1`), chạy cục bộ qua `docker compose up -d` hoặc MongoDB Atlas |
| Mô hình dữ liệu | **11 Collections** chuẩn Document Modeling (Embedded Document, Embedded Array, Reference Pattern, Bucket Pattern) |
| Kiểm định Schema | **`$jsonSchema` Validator** gắn trực tiếp lên cả 11 Collections (`validationLevel: "moderate"`, `validationAction: "error"`) |
| Chỉ mục (Indexes) | Unique Index, Compound Index, Sparse Index và **Text Search Index** (`products`, `news`) |
| Truy vấn & Phân tích | `FilterDefinition` (`$gte`, `$lt`, `$regex`, dot notation) & **Aggregation Pipeline** (`$match`, `$group`, `$unwind`, `$lookup`, `$sort`, `$project`) |
| Thanh toán & API | VietQR động đa tài khoản ngân hàng (mặc định MB Bank `0343671496`), Webhook tự động xác nhận + VNPay + JSON REST API (`/api/products`) |
| Xác thực & Chat | Cookie Authentication (`Admin` / `User`), PBKDF2 `PasswordHasher`, hỗ trợ trực tuyến Server-Sent Events (SSE) |

```mermaid
flowchart LR
    Browser["Trình duyệt: Khách / Admin"] --> MVC["ASP.NET Core MVC Controllers"]
    MVC --> Services["12 MongoDB Services"]
    Services --> Mongo["MongoDB Server (PhoneStoreNoSQL · 11 Collections)"]
    Mongo --> Schema["$jsonSchema Validator + Indexes"]
    Mongo --> Agg["Find Filter & Aggregation Pipeline"]
    MVC --> Views["Razor Views + Chart.js + VietQR"]
    Views --> Browser
```

## 2. Danh mục 11 Collections trong `PhoneStoreNoSQL`

| Collection | Vai trò & Mẫu thiết kế NoSQL |
| --- | --- |
| `products` | Danh mục sản phẩm — **nhúng** `thongSo` và `variant` (màu sắc, dung lượng, tình trạng, bảo hành) |
| `orders` | Đơn hàng online — **nhúng** `items[]`, `history[]`, `payment` (kèm `attempts[]`) |
| `invoices` | Hóa đơn bán tại quầy POS — **nhúng** `khachHang` và `chiTiet[]` (kèm `unitCodes[]` IMEI) |
| `accounts` | Tài khoản `Admin`/`User` — Unique Index `usernameLower` & `emailLower`, khóa tải JSON thô |
| `stock_units` | Sổ định danh thiết bị vật lý (`_id = IMEI/Serial`) — Compound Index `(productId, status)` |
| `vouchers` | Mã giảm giá — **nhúng mảng** `productIds[]` phạm vi áp dụng |
| `bank_accounts` | Danh sách tài khoản ngân hàng nhận VietQR (MB Bank `0343671496`, Vietcombank…) |
| `banners` | Banner quảng cáo trang chủ |
| `news` | Tin tức công nghệ — có **Text Index** `(tieuDe, tomTat, noiDung)` & `$inc` đếm lượt xem |
| `support_chats` | Hộp thư tư vấn khách hàng — **nhúng** `context` và `messages[]` |
| `reviews` | Đánh giá sản phẩm (1–5 sao) gắn với đơn hàng đã giao |

## 3. Khởi động nhanh (3 bước)

### Bước 1 — Chạy MongoDB bằng Docker
```powershell
docker compose up -d
```
Kết nối **MongoDB Compass** tới `mongodb://localhost:27017` → database `PhoneStoreNoSQL`.

### Bước 2 — Chạy ứng dụng Web
```powershell
dotnet run --launch-profile http
```
Mở **http://localhost:5193**. Ứng dụng tự động tạo 11 Collections kèm `$jsonSchema`, tạo toàn bộ Indexes, nạp dữ liệu mẫu từ `Data/Seed/*.json` và sinh khóa khởi tạo Admin tại `Data/AdminSetup.key` (mở `/Account/Setup` lần đầu để tạo Quản trị viên).

### Bước 3 — Chạy Kiểm thử tự động
```powershell
dotnet run --project Tests/QuanLyBanDienThoai.Tests
```

## 4. Các đường dẫn trọng tâm cho học phần CSDL Phi quan hệ

| Đường dẫn | Mục đích |
| --- | --- |
| `/AdminData` | Tổng quan **11 Collections**, số Document, dung lượng BSON, Indexes và trạng thái `$jsonSchema` |
| `/AdminData/Validation/{collection}` | Kiểm tra `$jsonSchema` live bằng `$nor: [{ $jsonSchema }]`, danh sách Index & Document mẫu |
| `/AdminData/QueryExplorer` | **MongoDB Query & Aggregation Explorer** với 10 truy vấn mẫu (`$gte`, `$regex`, `$group`, `$unwind`, `$lookup`) & soạn JSON tùy chỉnh |
| `/AdminData/MongoTools` | Ping MongoDB, Seed từ JSON, Export/Import JSON & tải kịch bản `Database/PhoneStore_MongoDB.js` cho `mongosh` / Compass |
| `/DienThoai/Catalogue` | Báo cáo danh mục lọc động trực tiếp từ MongoDB `products` |
| `/api/products` | JSON REST API công khai đọc từ MongoDB (kèm bộ test [Postman/PhoneStore_Payment_Webhook.postman_collection.json](Postman/PhoneStore_Payment_Webhook.postman_collection.json)) |
| `/BankAccounts` | Quản trị tài khoản nhận VietQR (MB Bank `0343671496`) & Webhook tự động |
| `/ThongKe` | Tổng quan doanh thu đa kênh (POS & Online) |

## 5. Tài liệu & Chuyển nhánh Git

- Hướng dẫn chấm bài chi tiết: [HUONG_DAN_CHAM_BAI_MONGODB.md](HUONG_DAN_CHAM_BAI_MONGODB.md)
- Kịch bản MongoDB Shell / Compass: [Database/PhoneStore_MongoDB.js](Database/PhoneStore_MongoDB.js)
- Chuyển về phiên bản **Công nghệ XML**: `git checkout main`
- Chuyển sang phiên bản **CSDL Phi quan hệ (MongoDB)**: `git checkout nosql-mongodb`
