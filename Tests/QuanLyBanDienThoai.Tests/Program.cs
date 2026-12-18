using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;
using QuanLyBanDienThoai.Models;
using QuanLyBanDienThoai.Services;
using QuanLyBanDienThoai.Services.Payments;

int passed = 0;
int failed = 0;
int skipped = 0;

void RunTest(string name, Action test)
{
    try
    {
        test();
        Console.WriteLine($"[PASS] {name}");
        passed++;
    }
    catch (Exception ex)
    {
        Console.WriteLine($"[FAIL] {name}: {ex.Message}");
        failed++;
    }
}

void Assert(bool condition, string message)
{
    if (!condition) throw new Exception(message);
}

var projectRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
Console.WriteLine($"Project root: {projectRoot}");

// =========================================================================
// 1. OFFLINE SCHEMA, QUERY PRESET & SEED DATA VALIDATION TESTS
// =========================================================================

RunTest("MongoSchemaCatalog defines 11 collections with valid $jsonSchema BSON", () =>
{
    Assert(MongoSchemaCatalog.Collections.Count == 11, $"Expected 11 collections, got {MongoSchemaCatalog.Collections.Count}");
    foreach (var col in MongoSchemaCatalog.Collections)
    {
        var doc = MongoSchemaCatalog.ParseSchemaDocument(col);
        Assert(doc.Contains("bsonType") && doc["bsonType"] == "object", $"Invalid $jsonSchema for {col.CollectionName}");
        Assert(doc.Contains("properties"), $"Missing properties in $jsonSchema for {col.CollectionName}");
    }
});

RunTest("MongoSchemaCatalog defines 10 Find & Aggregation presets with valid JSON/BSON", () =>
{
    Assert(MongoSchemaCatalog.QueryPresets.Count == 10, $"Expected 10 presets, got {MongoSchemaCatalog.QueryPresets.Count}");
    foreach (var preset in MongoSchemaCatalog.QueryPresets)
    {
        Assert(MongoSchemaCatalog.Resolve(preset.CollectionName) != null, $"Unknown collection {preset.CollectionName}");
        if (preset.Mode == "aggregate")
        {
            var arr = BsonSerializer.Deserialize<BsonArray>(preset.QueryJson);
            Assert(arr.Count > 0, $"Empty aggregate pipeline in {preset.Id}");
        }
        else
        {
            var obj = BsonDocument.Parse(preset.QueryJson);
            Assert(obj != null, $"Invalid find filter in {preset.Id}");
        }
    }
});

RunTest("JSON seed fixtures exist and parse cleanly (products, invoices, vouchers, bank_accounts, banners, news, orders)", () =>
{
    var expected = new (string File, int MinCount)[]
    {
        ("products.json", 50),
        ("invoices.json", 20),
        ("vouchers.json", 4),
        ("bank_accounts.json", 2),
        ("banners.json", 3),
        ("news.json", 50),
        ("orders.json", 5)
    };
    foreach (var (file, min) in expected)
    {
        var full = Path.Combine(projectRoot, "Data", "Seed", file);
        Assert(File.Exists(full), $"Missing seed file: {full}");
        using var doc = JsonDocument.Parse(File.ReadAllText(full));
        Assert(doc.RootElement.ValueKind == JsonValueKind.Array, $"{file} must be a JSON array");
        Assert(doc.RootElement.GetArrayLength() >= min, $"{file} has only {doc.RootElement.GetArrayLength()} items (expected >= {min})");
    }
});

RunTest("Homepage keeps the exact SKU, price and stock of one available variant per featured series", () =>
{
    var available = new DienThoaiModel { MaSP = "IP-1", MaHang = "APPLE", ModelSeries = "Pro",
        GiaBan = 12_000_000m, SoLuongTon = 3, IsFeatured = true };
    var items = new List<DienThoaiModel>
    {
        new() { MaSP = "IP-2", MaHang = "apple", ModelSeries = " pro ", GiaBan = 22_000_000m, SoLuongTon = 9 },
        new() { MaSP = "IP-3", MaHang = "APPLE", ModelSeries = "Pro", IsFeatured = true, SoLuongTon = 0 },
        available,
        new() { MaSP = "SS-1", MaHang = "SAMSUNG", ModelSeries = "Pro", GiaBan = 19_000_000m, SoLuongTon = 2 },
        new() { MaSP = "acc-1", MaHang = "Apple", GiaBan = 490_000m, SoLuongTon = 4 },
        new() { MaSP = "DEMO-TEST-1D", MaHang = "APPLE", IsFeatured = true, SoLuongTon = 99 }
    };
    var home = new HomeIndexViewModel(items);
    Assert(ReferenceEquals(home.Catalogue, items), "The header must reuse the catalogue");
    Assert(home.ApplePhones.Count == 4 && home.AndroidPhones.Count == 1 && home.Phukien.Count == 1,
        "Variants, including sold-out and demo SKUs, must remain in their collections");
    Assert(home.Featured.Count == 3 && ReferenceEquals(home.Featured[0], available),
        "Prefer the marked available SKU and keep separate brands and accessories");
    Assert(home.Featured[0].GiaBan == 12_000_000m && home.Featured[0].SoLuongTon == 3,
        "Do not mix price and stock between variants");
});

RunTest("Homepage supports an empty catalogue and caps featured cards without hiding ungrouped SKUs", () =>
{
    var empty = new HomeIndexViewModel([]);
    Assert(empty.Featured.Count == 0 && empty.Catalogue.Count == 0, "Empty catalogue should be safe");
    var items = Enumerable.Range(1, 12).Select(i => new DienThoaiModel
    {
        MaSP = $"SKU-{i}", MaHang = "SAMSUNG", GiaBan = 20_000_000m, SoLuongTon = i
    }).ToList();
    var home = new HomeIndexViewModel(items);
    Assert(home.Featured.Count == 8 && home.AndroidPhones.Count == 12, "Empty model series must fall back to the SKU");
    Assert(home.Featured[0].MaSP == "SKU-12", "Prefer in-stock products with deeper inventory");
});

// =========================================================================
// 2. LIVE MONGODB INTEGRATION TESTS (ISOLATED TEST DATABASE)
// =========================================================================

var mongoUri = Environment.GetEnvironmentVariable("PHONESTORE_TEST_MONGO_URI") ?? "mongodb://localhost:27017";
var testDbName = $"PhoneStoreNoSQL_Test_{Guid.NewGuid().ToString("N")[..8]}";
var tempRoot = Path.Combine(Path.GetTempPath(), $"phonestore_mongo_test_{Guid.NewGuid():N}");
Directory.CreateDirectory(Path.Combine(tempRoot, "Data", "Seed"));
Directory.CreateDirectory(Path.Combine(tempRoot, "wwwroot"));
foreach (var f in Directory.GetFiles(Path.Combine(projectRoot, "Data", "Seed"), "*.json"))
    File.Copy(f, Path.Combine(tempRoot, "Data", "Seed", Path.GetFileName(f)), true);

var mongo = new MongoDbContext(mongoUri, testDbName, tempRoot, autoSeedFromJson: false, NullLogger<MongoDbContext>.Instance);
var ping = mongo.TestConnection();

if (!ping.Success)
{
    Console.WriteLine($"[SKIP] Live MongoDB integration tests skipped (MongoDB not running at {mongoUri}: {ping.Message})");
    skipped += 12;
}
else
{
    try
    {
        var fakeEnv = new FakeWebHostEnvironment(tempRoot);
        var phones = new DienThoaiService(mongo);
        var details = new PhoneDetailService(mongo, phones);
        var accounts = new AccountService(mongo);
        var banks = new BankAccountService(mongo, fakeEnv);
        var banners = new QuangCaoService(mongo);
        var news = new TinTucService(mongo);
        var units = new StockUnitService(mongo, phones);
        var chats = new SupportChatService(mongo);
        var vouchers = new VoucherService(mongo, phones);
        var vnPayOpts = Options.Create(new VnPayOptions());
        var webhookOpts = Options.Create(new BankWebhookOptions { ApiKey = "TEST-WEBHOOK-KEY-2026" });
        var orders = new CustomerOrderService(mongo, phones, details, chats, vouchers, vnPayOpts, banks);
        var invoices = new HoaDonService(mongo, phones);
        var payments = new PaymentService(mongo, new VnPayGateway(vnPayOpts), phones, chats, banks, webhookOpts, NullLogger<PaymentService>.Instance);

        RunTest("MongoDB EnsureSchemasAndIndexes creates 11 collections with $jsonSchema and Indexes", () =>
        {
            mongo.EnsureSchemasAndIndexes();
            var statuses = mongo.GetAllCollectionStatuses();
            Assert(statuses.Count == 11, $"Expected 11 collections, got {statuses.Count}");
            Assert(statuses.All(s => s.HasJsonSchemaValidator), "All 11 collections must have $jsonSchema validator");
            Assert(statuses.Sum(s => s.IndexCount) >= 24, $"Expected >= 24 total indexes, got {statuses.Sum(s => s.IndexCount)}");
        });

        RunTest("MongoDB SeedFromJson imports all datasets and passes 11/11 $jsonSchema validation", () =>
        {
            int count = mongo.SeedFromJson(overwriteExisting: true);
            Assert(count >= 150, $"Expected >= 150 seeded documents, got {count}");
            var home = new HomeIndexViewModel(phones.GetAll());
            Assert(home.Featured.Count == 8 && home.Featured.All(p => p.IsFeatured && p.SoLuongTon > 0),
                "Seeded variant.isFeatured and stock must reach the homepage");
            foreach (var col in MongoSchemaCatalog.Collections)
            {
                var inspection = mongo.InspectCollection(col.CollectionName)!;
                Assert(inspection.IsValid, $"Collection {col.CollectionName} has {inspection.InvalidDocumentCount} invalid docs");
            }
        });

        RunTest("MongoDB $jsonSchema Validator rejects invalid document inserts at database level", () =>
        {
            bool rejected = false;
            try
            {
                mongo.Database.GetCollection<BsonDocument>(MongoSchemaCatalog.Products).InsertOne(new BsonDocument
                {
                    { "_id", "BAD-SKU-NEG" },
                    { "tenSP", "Invalid Phone" },
                    { "maHang", "APPLE" },
                    { "tenHang", "Apple" },
                    { "giaBan", -5000.0 },
                    { "soLuongTon", -10 },
                    { "thongSo", new BsonDocument() }
                });
            }
            catch (MongoWriteException)
            {
                rejected = true;
            }
            Assert(rejected, "MongoDB $jsonSchema Validator should reject negative giaBan/soLuongTon");
        });

        RunTest("DienThoaiService CRUD, SearchAndFilter ($regex/$gte) and atomic Restock ($inc)", () =>
        {
            var apple = phones.SearchAndFilter("Pro Max", "APPLE", 20000000, null);
            Assert(apple.Count > 0, "Expected Apple Pro Max products");

            var newPhone = new DienThoaiModel
            {
                MaSP = "TEST-MONGO-01",
                TenSP = "Test MongoDB Phone 256GB",
                MaHang = "SAMSUNG",
                TenHang = "Samsung",
                GiaBan = 15000000,
                SoLuongTon = 10,
                HinhAnh = "/images/products/test.png",
                MoTa = "Test document",
                ThongSo = new ThongSoKyThuatModel { ManHinh = "6.7 OLED", RAM = "12GB", BoNhoTrong = "256GB", Pin = "5000mAh", Chip = "Snapdragon 8 Gen 3" }
            };
            var (okAdd, msgAdd, _) = phones.Add(newPhone);
            Assert(okAdd, $"Add failed: {msgAdd}");

            var (okRestock, newStock, _) = phones.Restock("TEST-MONGO-01", 5);
            Assert(okRestock && newStock == 15, $"Expected stock 15, got {newStock}");

            Assert(phones.Delete("TEST-MONGO-01"), "Delete should succeed");
            Assert(phones.GetById("TEST-MONGO-01") == null, "Deleted product should be gone");
        });

        RunTest("AccountService setup-key Admin creation, User registration, login & SecurityStamp password rotation", () =>
        {
            accounts.EnsureSetupKeyIfNoAdmin();
            Assert(File.Exists(accounts.SetupKeyPath), "AdminSetup.key should be generated");
            var key = File.ReadAllText(accounts.SetupKeyPath).Trim();

            var adminErr = accounts.Register(new RegisterInput
            {
                FullName = "Admin Test",
                Email = "admin.test@phonestore.vn",
                Phone = "0901234567",
                Username = "admin_test",
                Password = "StrongPassword123!",
                ConfirmPassword = "StrongPassword123!"
            }, admin: true, setupKey: key);
            Assert(adminErr == null, $"Admin setup failed: {adminErr}");
            Assert(!File.Exists(accounts.SetupKeyPath), "AdminSetup.key must be deleted after setup");

            var userErr = accounts.Register(new RegisterInput
            {
                FullName = "Buyer Test",
                Email = "buyer.test@phonestore.vn",
                Phone = "0912345678",
                Address = "48 Cao Thang, Da Nang",
                Username = "buyer_test",
                Password = "BuyerPassword123!",
                ConfirmPassword = "BuyerPassword123!"
            });
            Assert(userErr == null, $"User register failed: {userErr}");

            var auth = accounts.Authenticate("buyer_test", "BuyerPassword123!");
            Assert(auth != null && auth.Role == "User", "Buyer login failed");

            var oldStamp = auth!.SecurityStamp;
            Assert(accounts.ChangePassword(auth.Id, "BuyerPassword123!", "NewBuyerPass123!"), "ChangePassword failed");
            var refreshed = accounts.Find(auth.Id)!;
            Assert(refreshed.SecurityStamp != oldStamp, "SecurityStamp must rotate on password change");
        });

        RunTest("BankAccountService default MB Bank 0343671496 & CRUD", () =>
        {
            var def = banks.GetDefaultActive();
            Assert(def != null && def.AccountNumber == "0343671496", "Default active bank should be MB Bank 0343671496");
            var (ok, _, saved) = banks.Save(new BankAccountInput
            {
                BankCode = "TCB",
                AccountNumber = "190388889999",
                AccountName = "NGUYEN MINH VY",
                IsActive = true
            });
            Assert(ok && saved != null, "Save new bank account failed");
            Assert(banks.Delete(saved!.Id).Success, "Delete bank account failed");
        });

        RunTest("VietQR Order + BankWebhook (INVALID_AMOUNT, UNKNOWN_ACCOUNT, PAID_CONFIRMED, idempotent ALREADY_PAID)", () =>
        {
            var buyer = accounts.Authenticate("buyer_test", "NewBuyerPass123!")!;
            var product = phones.GetById("IPH-16PM-100-256-DES")!;
            int stockBefore = product.SoLuongTon;

            var order = orders.Create(buyer.Id, new CustomerOrderRequestModel
            {
                CheckoutToken = Guid.NewGuid().ToString("N"),
                CustomerName = buyer.FullName,
                Phone = buyer.Phone,
                Address = buyer.Address ?? "48 Cao Thang, Da Nang",
                PaymentMethod = PaymentMethods.VietQr,
                BankAccountId = "BANK-MB-01",
                Items = [new CustomerOrderRequestItem { ProductId = product.MaSP, Quantity = 1 }]
            });
            Assert(order.Status == "Pending" && order.Payment.Status == PaymentStatuses.Unpaid, "New VietQR order must be Pending/Unpaid");

            var badAmt = payments.HandleBankWebhook(new BankWebhookPayload
            {
                Gateway = "MB", AccountNumber = "0343671496",
                Content = $"THANHTOAN {order.Id}", TransferType = "in", TransferAmount = 10000, ReferenceCode = "FT-BAD-1"
            });
            Assert(badAmt.HttpStatus == 400 && badAmt.Code == "INVALID_AMOUNT", $"Expected 400 INVALID_AMOUNT, got {badAmt.Code}");

            var badAcc = payments.HandleBankWebhook(new BankWebhookPayload
            {
                Gateway = "MB", AccountNumber = "999999999999",
                Content = $"THANHTOAN {order.Id}", TransferType = "in", TransferAmount = order.Total, ReferenceCode = "FT-BAD-2"
            });
            Assert(badAcc.HttpStatus == 400 && badAcc.Code == "UNKNOWN_ACCOUNT", $"Expected 400 UNKNOWN_ACCOUNT, got {badAcc.Code}");

            var okPay = payments.HandleBankWebhook(new BankWebhookPayload
            {
                Gateway = "MB", AccountNumber = "0343671496",
                Content = $"THANHTOAN {order.Id.Replace("-", "")}", TransferType = "in", TransferAmount = order.Total, ReferenceCode = "FT-OK-1"
            });
            Assert(okPay.HttpStatus == 200 && okPay.Code == "PAID_CONFIRMED", $"Expected PAID_CONFIRMED, got {okPay.Code}");
            Assert(phones.GetById(product.MaSP)!.SoLuongTon == stockBefore - 1, "Stock should decrement by 1 on confirmation");

            // Idempotent replay must NOT decrement stock a second time!
            var replay = payments.HandleBankWebhook(new BankWebhookPayload
            {
                Gateway = "MB", AccountNumber = "0343671496",
                Content = $"THANHTOAN {order.Id}", TransferType = "in", TransferAmount = order.Total, ReferenceCode = "FT-OK-1"
            });
            Assert(replay.HttpStatus == 200 && replay.Code == "ALREADY_PAID", $"Expected ALREADY_PAID, got {replay.Code}");
            Assert(phones.GetById(product.MaSP)!.SoLuongTon == stockBefore - 1, "Idempotent replay must not double-decrement stock");
        });

        RunTest("StockUnitService + HoaDonService POS sale with IMEI tracking", () =>
        {
            var product = phones.GetById("IPH-16PM-100-256-DES")!;
            int stockBefore = product.SoLuongTon;
            var imei = "359988776655441";
            units.Register(new RegisterStockUnitInput { ProductId = product.MaSP, Code = imei }, "Admin Test");

            var (ok, msg, maHd, _) = invoices.CreateInvoice(new CreateHoaDonInputModel
            {
                CheckoutToken = Guid.NewGuid().ToString("N"),
                TenKH = "Khach Quầy POS",
                SoDienThoai = "0909888777",
                DiaChi = "Đà Nẵng",
                NhanVien = "Admin Test",
                PaymentMethod = "BankTransfer",
                PaymentConfirmed = true,
                Items = [new CreateHoaDonItemInput { MaSP = product.MaSP, SoLuong = 1, UnitCodes = [imei] }]
            });
            Assert(ok && !string.IsNullOrEmpty(maHd), $"POS invoice failed: {msg}");
            Assert(phones.GetById(product.MaSP)!.SoLuongTon == stockBefore - 1, "POS sale should decrement stock by 1");
            var soldUnit = units.Lookup(imei);
            Assert(soldUnit != null && soldUnit.Status == "Sold" && soldUnit.Reference == maHd, "IMEI must be marked Sold with MaHD");
        });

        RunTest("SupportChatService embedded messages & context versioning", () =>
        {
            var buyer = accounts.Authenticate("buyer_test", "NewBuyerPass123!")!;
            var msg = chats.Send(buyer.Id, buyer.FullName, false, "Shop ơi tư vấn giúp mình iPhone 16 Pro Max!", Guid.NewGuid().ToString("N"), null);
            Assert(msg.Id == 1, "First message id should be 1");
            Assert(chats.Conversations().Any(c => c.Id == buyer.Id), "Conversation should appear in admin inbox");
        });

        RunTest("TinTucService CRUD & atomic $inc view counter", () =>
        {
            var added = news.Add(new TinTucModel
            {
                TieuDe = "Bài kiểm thử MongoDB Text Index",
                TomTat = "Tóm tắt bài viết NoSQL",
                NoiDung = "Nội dung chi tiết về MongoDB và Aggregation Pipeline.",
                HinhAnh = "/images/news/sample.jpg",
                DanhMuc = "Công nghệ",
                TacGia = "Admin Test"
            });
            news.IncrementViews(added.MaTT);
            Assert(news.GetById(added.MaTT)!.LuotXem == 1, "IncrementViews should increment view count atomically");
            Assert(news.Delete(added.MaTT), "Delete news failed");
        });

        RunTest("All 10 MongoDB Query & Aggregation Pipeline presets (Q1–Q10) execute cleanly", () =>
        {
            foreach (var preset in MongoSchemaCatalog.QueryPresets)
            {
                var (ok, _, _, docs, err) = mongo.ExecuteInteractiveQuery(preset.CollectionName, preset.Mode, preset.QueryJson);
                Assert(ok, $"Preset {preset.Id} ({preset.CollectionName}.{preset.Mode}) failed: {err}");
                Assert(docs.Count > 0, $"Preset {preset.Id} returned 0 documents");
            }
        });

        RunTest("ExportCollectionAsJson, ImportJsonIntoCollection & GenerateMongoshScript work cleanly", () =>
        {
            var json = mongo.ExportCollectionAsJson(MongoSchemaCatalog.Banners);
            Assert(json.Contains("tieuDe"), "Exported banners JSON should contain tieuDe");
            var importRes = mongo.ImportJsonIntoCollection(MongoSchemaCatalog.Banners, json, replaceExisting: false);
            Assert(importRes.Success, $"Import JSON failed: {importRes.Message}");
            var script = mongo.GenerateMongoshScript();
            Assert(script.Contains("db.createCollection('products'") && script.Contains("$jsonSchema") && script.Contains("createIndex"), "mongosh script missing core commands");
        });
    }
    finally
    {
        try { mongo.Client.DropDatabase(testDbName); } catch { }
        try { Directory.Delete(tempRoot, true); } catch { }
    }
}

Console.WriteLine();
Console.WriteLine($"Test Summary: {passed} passed, {failed} failed, {skipped} skipped (Total run: {passed + failed})");
return failed == 0 ? 0 : 1;

sealed class FakeWebHostEnvironment(string root) : IWebHostEnvironment
{
    public string ApplicationName { get; set; } = "QuanLyBanDienThoai.Tests";
    public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
    public string WebRootPath { get; set; } = Path.Combine(root, "wwwroot");
    public string EnvironmentName { get; set; } = "Development";
    public string ContentRootPath { get; set; } = root;
    public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
}
