using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using MongoDB.Bson;
using MongoDB.Bson.IO;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;
using QuanLyBanDienThoai.Models;

namespace QuanLyBanDienThoai.Services;

/// <summary>
/// Trung tâm kết nối MongoDB, quản lý 11 Collections, tự động thiết lập $jsonSchema Validator, Indexes và Seed dữ liệu JSON ban đầu.
/// </summary>
public sealed class MongoDbContext
{
    public static object SyncLock { get; } = new();

    private readonly ILogger<MongoDbContext> _logger;
    private readonly string _contentRootPath;
    private bool _initialized;

    public string ConnectionUri { get; }
    public string DatabaseName { get; }
    public bool AutoSeedFromJson { get; }
    public IMongoClient Client { get; }
    public IMongoDatabase Database { get; }

    public IMongoCollection<ProductDocument> Products => Database.GetCollection<ProductDocument>(MongoSchemaCatalog.Products);
    public IMongoCollection<AccountDocument> Accounts => Database.GetCollection<AccountDocument>(MongoSchemaCatalog.Accounts);
    public IMongoCollection<OrderDocument> Orders => Database.GetCollection<OrderDocument>(MongoSchemaCatalog.Orders);
    public IMongoCollection<InvoiceDocument> Invoices => Database.GetCollection<InvoiceDocument>(MongoSchemaCatalog.Invoices);
    public IMongoCollection<StockUnitDocument> StockUnits => Database.GetCollection<StockUnitDocument>(MongoSchemaCatalog.StockUnits);
    public IMongoCollection<VoucherDocument> Vouchers => Database.GetCollection<VoucherDocument>(MongoSchemaCatalog.Vouchers);
    public IMongoCollection<BankAccountDocument> BankAccounts => Database.GetCollection<BankAccountDocument>(MongoSchemaCatalog.BankAccounts);
    public IMongoCollection<BannerDocument> Banners => Database.GetCollection<BannerDocument>(MongoSchemaCatalog.Banners);
    public IMongoCollection<NewsDocument> News => Database.GetCollection<NewsDocument>(MongoSchemaCatalog.News);
    public IMongoCollection<SupportChatDocument> SupportChats => Database.GetCollection<SupportChatDocument>(MongoSchemaCatalog.SupportChats);
    public IMongoCollection<ReviewDocument> Reviews => Database.GetCollection<ReviewDocument>(MongoSchemaCatalog.Reviews);

    public MongoDbContext(IConfiguration configuration, IWebHostEnvironment env, ILogger<MongoDbContext> logger)
        : this(
            configuration.GetConnectionString("MongoDb") ?? "mongodb://localhost:27017",
            configuration["MongoDb:DatabaseName"] ?? "PhoneStoreNoSQL",
            env.ContentRootPath,
            configuration.GetValue("MongoDb:AutoSeedFromJson", true),
            logger)
    {
    }

    public MongoDbContext(string connectionUri, string databaseName, string contentRootPath, bool autoSeedFromJson, ILogger<MongoDbContext> logger)
    {
        ConnectionUri = connectionUri;
        DatabaseName = databaseName;
        _contentRootPath = contentRootPath;
        AutoSeedFromJson = autoSeedFromJson;
        _logger = logger;

        var settings = MongoClientSettings.FromConnectionString(connectionUri);
        settings.ServerSelectionTimeout = TimeSpan.FromSeconds(5);
        settings.ConnectTimeout = TimeSpan.FromSeconds(5);
        Client = new MongoClient(settings);
        Database = Client.GetDatabase(databaseName);
    }

    public string DataPathFor(string fileName) => Path.Combine(_contentRootPath, "Data", fileName);
    public string SeedPathFor(string fileName) => Path.Combine(_contentRootPath, "Data", "Seed", fileName);

    /// <summary>Khởi tạo Collections kèm $jsonSchema Validator, tạo Indexes và tự động Seed nếu DB trống.</summary>
    public void EnsureInitialized(bool forceSeed = false)
    {
        lock (SyncLock)
        {
            if (_initialized && !forceSeed) return;

            EnsureSchemasAndIndexes();
            if (AutoSeedFromJson || forceSeed)
            {
                SeedFromJson(overwriteExisting: forceSeed);
            }
            _initialized = true;
        }
    }

    public void EnsureSchemasAndIndexes()
    {
        var existingNames = Database.ListCollectionNames().ToList().ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var meta in MongoSchemaCatalog.Collections)
        {
            var validator = new BsonDocument("$jsonSchema", MongoSchemaCatalog.ParseSchemaDocument(meta));
            if (!existingNames.Contains(meta.CollectionName))
            {
                Database.RunCommand<BsonDocument>(new BsonDocument
                {
                    { "create", meta.CollectionName },
                    { "validator", validator },
                    { "validationLevel", "moderate" },
                    { "validationAction", "error" }
                });
            }
            else
            {
                try
                {
                    Database.RunCommand<BsonDocument>(new BsonDocument
                    {
                        { "collMod", meta.CollectionName },
                        { "validator", validator },
                        { "validationLevel", "moderate" },
                        { "validationAction", "error" }
                    });
                }
                catch (MongoCommandException ex)
                {
                    _logger.LogWarning(ex, "Không thể cập nhật $jsonSchema bằng collMod cho {Collection}", meta.CollectionName);
                }
            }
        }

        // 1. products indexes
        Products.Indexes.CreateMany([
            new CreateIndexModel<ProductDocument>(Builders<ProductDocument>.IndexKeys.Ascending(x => x.MaHang).Ascending(x => x.GiaBan), new CreateIndexOptions { Name = "idx_products_brand_price" }),
            new CreateIndexModel<ProductDocument>(Builders<ProductDocument>.IndexKeys.Ascending(x => x.SoLuongTon), new CreateIndexOptions { Name = "idx_products_stock" }),
            new CreateIndexModel<ProductDocument>(Builders<ProductDocument>.IndexKeys.Ascending("variant.modelSeries"), new CreateIndexOptions { Name = "idx_products_series" }),
            new CreateIndexModel<ProductDocument>(Builders<ProductDocument>.IndexKeys.Text(x => x.TenSP).Text(x => x.MoTa).Text("thongSo.chip"), new CreateIndexOptions { Name = "idx_products_text" })
        ]);

        // 2. accounts indexes
        Accounts.Indexes.CreateMany([
            new CreateIndexModel<AccountDocument>(Builders<AccountDocument>.IndexKeys.Ascending(x => x.UsernameLower), new CreateIndexOptions { Name = "uq_accounts_username", Unique = true }),
            new CreateIndexModel<AccountDocument>(Builders<AccountDocument>.IndexKeys.Ascending(x => x.EmailLower), new CreateIndexOptions { Name = "uq_accounts_email", Unique = true }),
            new CreateIndexModel<AccountDocument>(Builders<AccountDocument>.IndexKeys.Ascending(x => x.Role).Descending(x => x.CreatedAt), new CreateIndexOptions { Name = "idx_accounts_role_created" })
        ]);

        // 3. orders indexes
        Orders.Indexes.CreateMany([
            new CreateIndexModel<OrderDocument>(Builders<OrderDocument>.IndexKeys.Ascending(x => x.AccountId).Descending(x => x.CreatedAt), new CreateIndexOptions { Name = "idx_orders_account_created" }),
            new CreateIndexModel<OrderDocument>(Builders<OrderDocument>.IndexKeys.Ascending(x => x.Status).Descending(x => x.CreatedAt), new CreateIndexOptions { Name = "idx_orders_status_created" }),
            new CreateIndexModel<OrderDocument>(Builders<OrderDocument>.IndexKeys.Ascending(x => x.AccountId).Ascending(x => x.CheckoutToken), new CreateIndexOptions { Name = "idx_orders_checkout_token" }),
            new CreateIndexModel<OrderDocument>(Builders<OrderDocument>.IndexKeys.Ascending("payment.method").Ascending("payment.status"), new CreateIndexOptions { Name = "idx_orders_payment" })
        ]);

        // 4. invoices indexes
        Invoices.Indexes.CreateMany([
            new CreateIndexModel<InvoiceDocument>(Builders<InvoiceDocument>.IndexKeys.Descending(x => x.NgayLap), new CreateIndexOptions { Name = "idx_invoices_date" }),
            new CreateIndexModel<InvoiceDocument>(Builders<InvoiceDocument>.IndexKeys.Ascending(x => x.CheckoutToken), new CreateIndexOptions { Name = "idx_invoices_token" })
        ]);

        // 5. stock_units indexes
        StockUnits.Indexes.CreateMany([
            new CreateIndexModel<StockUnitDocument>(Builders<StockUnitDocument>.IndexKeys.Ascending(x => x.ProductId).Ascending(x => x.Status), new CreateIndexOptions { Name = "idx_units_product_status" }),
            new CreateIndexModel<StockUnitDocument>(Builders<StockUnitDocument>.IndexKeys.Ascending(x => x.Reference), new CreateIndexOptions { Name = "idx_units_reference" }),
            new CreateIndexModel<StockUnitDocument>(Builders<StockUnitDocument>.IndexKeys.Ascending(x => x.AlternateCode), new CreateIndexOptions { Name = "idx_units_alternate", Sparse = true })
        ]);

        // 6. vouchers indexes
        Vouchers.Indexes.CreateOne(new CreateIndexModel<VoucherDocument>(
            Builders<VoucherDocument>.IndexKeys.Ascending(x => x.Status).Ascending(x => x.IsPublic).Ascending(x => x.ExpiryDate),
            new CreateIndexOptions { Name = "idx_vouchers_active" }));

        // 7. bank_accounts indexes
        BankAccounts.Indexes.CreateOne(new CreateIndexModel<BankAccountDocument>(
            Builders<BankAccountDocument>.IndexKeys.Ascending(x => x.AccountNumber),
            new CreateIndexOptions { Name = "idx_banks_account_number" }));

        // 8. banners indexes
        Banners.Indexes.CreateOne(new CreateIndexModel<BannerDocument>(
            Builders<BannerDocument>.IndexKeys.Ascending(x => x.DangHienThi).Ascending(x => x.ThuTu),
            new CreateIndexOptions { Name = "idx_banners_order" }));

        // 9. news indexes (including Text Index for full-text search)
        News.Indexes.CreateMany([
            new CreateIndexModel<NewsDocument>(Builders<NewsDocument>.IndexKeys.Ascending(x => x.DanhMuc).Descending(x => x.NgayDang), new CreateIndexOptions { Name = "idx_news_category_date" }),
            new CreateIndexModel<NewsDocument>(Builders<NewsDocument>.IndexKeys.Text(x => x.TieuDe).Text(x => x.TomTat).Text(x => x.NoiDung), new CreateIndexOptions { Name = "idx_news_text" })
        ]);

        // 10. support_chats indexes
        SupportChats.Indexes.CreateOne(new CreateIndexModel<SupportChatDocument>(
            Builders<SupportChatDocument>.IndexKeys.Descending(x => x.UpdatedAt),
            new CreateIndexOptions { Name = "idx_chats_updated" }));

        // 11. reviews indexes
        Reviews.Indexes.CreateOne(new CreateIndexModel<ReviewDocument>(
            Builders<ReviewDocument>.IndexKeys.Ascending(x => x.ProductId).Descending(x => x.CreatedAt),
            new CreateIndexOptions { Name = "idx_reviews_product_date" }));
    }

    public int SeedFromJson(bool overwriteExisting = false)
    {
        int totalInserted = 0;
        var opts = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };

        totalInserted += SeedProducts(opts, overwriteExisting);
        totalInserted += SeedInvoices(opts, overwriteExisting);
        totalInserted += SeedVouchers(opts, overwriteExisting);
        totalInserted += SeedBankAccounts(opts, overwriteExisting);
        totalInserted += SeedBanners(opts, overwriteExisting);
        totalInserted += SeedNews(opts, overwriteExisting);
        totalInserted += SeedOrders(opts, overwriteExisting);

        if (totalInserted > 0)
        {
            _logger.LogInformation("Đã tự động nạp {Count} document mẫu từ Data/Seed/*.json vào MongoDB ({Db}).", totalInserted, DatabaseName);
        }
        return totalInserted;
    }

    private int SeedProducts(JsonSerializerOptions opts, bool overwrite)
    {
        if (!overwrite && Products.CountDocuments(FilterDefinition<ProductDocument>.Empty) > 0) return 0;
        var path = SeedPathFor("products.json");
        if (!File.Exists(path)) return 0;

        var items = JsonSerializer.Deserialize<List<ProductDocument>>(File.ReadAllText(path, Encoding.UTF8), opts) ?? [];
        if (items.Count == 0) return 0;

        if (overwrite) Products.DeleteMany(FilterDefinition<ProductDocument>.Empty);
        foreach (var item in items) item.UpdatedAt = DateTime.UtcNow;
        Products.InsertMany(items);
        return items.Count;
    }

    private int SeedInvoices(JsonSerializerOptions opts, bool overwrite)
    {
        if (!overwrite && Invoices.CountDocuments(FilterDefinition<InvoiceDocument>.Empty) > 0) return 0;
        var path = SeedPathFor("invoices.json");
        if (!File.Exists(path)) return 0;

        using var doc = JsonDocument.Parse(File.ReadAllText(path, Encoding.UTF8));
        var list = new List<InvoiceDocument>();
        foreach (var el in doc.RootElement.EnumerateArray())
        {
            var items = new List<InvoiceItemDoc>();
            if (el.TryGetProperty("chiTiet", out var ctArr))
            {
                foreach (var c in ctArr.EnumerateArray())
                {
                    var codes = c.TryGetProperty("unitCodes", out var uc)
                        ? uc.EnumerateArray().Select(x => x.GetString() ?? "").Where(x => x.Length > 0).ToList()
                        : new List<string>();
                    items.Add(new InvoiceItemDoc
                    {
                        MaSP = c.GetProperty("maSP").GetString() ?? "",
                        TenSP = c.GetProperty("tenSP").GetString() ?? "",
                        SoLuong = c.GetProperty("soLuong").GetInt32(),
                        DonGia = c.GetProperty("donGia").GetDecimal(),
                        ThanhTien = c.GetProperty("thanhTien").GetDecimal(),
                        UnitCodes = codes
                    });
                }
            }
            var kh = el.GetProperty("khachHang");
            var ngayStr = el.GetProperty("ngayLap").GetString() ?? "";
            var ngay = DateTime.TryParse(ngayStr, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var parsed)
                ? parsed : DateTime.UtcNow;
            list.Add(new InvoiceDocument
            {
                MaHD = el.GetProperty("maHD").GetString() ?? "",
                NgayLap = DateTime.SpecifyKind(ngay, DateTimeKind.Utc),
                KhachHang = new InvoiceCustomerDoc
                {
                    TenKH = kh.GetProperty("tenKH").GetString() ?? "",
                    SoDienThoai = kh.GetProperty("soDienThoai").GetString() ?? "",
                    DiaChi = kh.GetProperty("diaChi").GetString() ?? ""
                },
                NhanVien = el.GetProperty("nhanVien").GetString() ?? "",
                ChiTiet = items,
                TongTien = el.GetProperty("tongTien").GetDecimal(),
                GhiChu = el.TryGetProperty("ghiChu", out var gc) ? gc.GetString() ?? "" : "",
                CheckoutToken = el.TryGetProperty("checkoutToken", out var tk) ? tk.GetString() ?? "" : "",
                PaymentMethod = el.TryGetProperty("paymentMethod", out var pm) ? pm.GetString() ?? "Cash" : "Cash"
            });
        }

        if (list.Count == 0) return 0;
        if (overwrite) Invoices.DeleteMany(FilterDefinition<InvoiceDocument>.Empty);
        Invoices.InsertMany(list);
        return list.Count;
    }

    private int SeedVouchers(JsonSerializerOptions opts, bool overwrite)
    {
        if (!overwrite && Vouchers.CountDocuments(FilterDefinition<VoucherDocument>.Empty) > 0) return 0;
        var path = SeedPathFor("vouchers.json");
        if (!File.Exists(path)) return 0;

        var items = JsonSerializer.Deserialize<List<VoucherDocument>>(File.ReadAllText(path, Encoding.UTF8), opts) ?? [];
        if (items.Count == 0) return 0;
        if (overwrite) Vouchers.DeleteMany(FilterDefinition<VoucherDocument>.Empty);
        Vouchers.InsertMany(items);
        return items.Count;
    }

    private int SeedBankAccounts(JsonSerializerOptions opts, bool overwrite)
    {
        if (!overwrite && BankAccounts.CountDocuments(FilterDefinition<BankAccountDocument>.Empty) > 0) return 0;
        var path = SeedPathFor("bank_accounts.json");
        if (!File.Exists(path)) return 0;

        var items = JsonSerializer.Deserialize<List<BankAccountDocument>>(File.ReadAllText(path, Encoding.UTF8), opts) ?? [];
        if (items.Count == 0) return 0;
        if (overwrite) BankAccounts.DeleteMany(FilterDefinition<BankAccountDocument>.Empty);
        BankAccounts.InsertMany(items);
        return items.Count;
    }

    private int SeedBanners(JsonSerializerOptions opts, bool overwrite)
    {
        if (!overwrite && Banners.CountDocuments(FilterDefinition<BannerDocument>.Empty) > 0) return 0;
        var path = SeedPathFor("banners.json");
        if (!File.Exists(path)) return 0;

        var items = JsonSerializer.Deserialize<List<BannerDocument>>(File.ReadAllText(path, Encoding.UTF8), opts) ?? [];
        if (items.Count == 0) return 0;
        if (overwrite) Banners.DeleteMany(FilterDefinition<BannerDocument>.Empty);
        Banners.InsertMany(items);
        return items.Count;
    }

    private int SeedNews(JsonSerializerOptions opts, bool overwrite)
    {
        if (!overwrite && News.CountDocuments(FilterDefinition<NewsDocument>.Empty) > 0) return 0;
        var path = SeedPathFor("news.json");
        if (!File.Exists(path)) return 0;

        using var doc = JsonDocument.Parse(File.ReadAllText(path, Encoding.UTF8));
        var list = new List<NewsDocument>();
        foreach (var el in doc.RootElement.EnumerateArray())
        {
            var ngayStr = el.GetProperty("ngayDang").GetString() ?? "";
            var ngay = DateTime.TryParse(ngayStr, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var parsed)
                ? parsed : DateTime.UtcNow;
            list.Add(new NewsDocument
            {
                MaTT = el.GetProperty("maTT").GetString() ?? "",
                TieuDe = el.GetProperty("tieuDe").GetString() ?? "",
                TomTat = el.GetProperty("tomTat").GetString() ?? "",
                NoiDung = el.GetProperty("noiDung").GetString() ?? "",
                HinhAnh = el.GetProperty("hinhAnh").GetString() ?? "",
                NgayDang = DateTime.SpecifyKind(ngay, DateTimeKind.Utc),
                DanhMuc = el.GetProperty("danhMuc").GetString() ?? "Tin công nghệ",
                TacGia = el.GetProperty("tacGia").GetString() ?? "Ban biên tập",
                LienKetGoc = el.TryGetProperty("lienKetGoc", out var lk) ? lk.GetString() ?? "" : "",
                LuotXem = el.GetProperty("luotXem").GetInt32(),
                NoiBat = el.GetProperty("noiBat").GetBoolean()
            });
        }
        if (list.Count == 0) return 0;
        if (overwrite) News.DeleteMany(FilterDefinition<NewsDocument>.Empty);
        News.InsertMany(list);
        return list.Count;
    }

    private int SeedOrders(JsonSerializerOptions opts, bool overwrite)
    {
        if (!overwrite && Orders.CountDocuments(FilterDefinition<OrderDocument>.Empty) > 0) return 0;
        var path = SeedPathFor("orders.json");
        if (!File.Exists(path)) return 0;

        var items = JsonSerializer.Deserialize<List<OrderDocument>>(File.ReadAllText(path, Encoding.UTF8), opts) ?? [];
        if (items.Count == 0) return 0;
        if (overwrite) Orders.DeleteMany(FilterDefinition<OrderDocument>.Empty);
        Orders.InsertMany(items);
        return items.Count;
    }

    // ───────────────────────────── Workbench Inspection & Query APIs ─────────────────────────────

    public MongoActionResult TestConnection()
    {
        try
        {
            var ping = Database.RunCommand<BsonDocument>(new BsonDocument("ping", 1));
            var buildInfo = Database.RunCommand<BsonDocument>(new BsonDocument("buildInfo", 1));
            var version = buildInfo.GetValue("version", "MongoDB").ToString();
            var counts = MongoSchemaCatalog.Collections
                .Select(c => (c.CollectionName, Database.GetCollection<BsonDocument>(c.CollectionName).CountDocuments(FilterDefinition<BsonDocument>.Empty)))
                .ToList();

            return new MongoActionResult(
                true,
                "Ping MongoDB",
                $"Kết nối MongoDB thành công! CSDL [{DatabaseName}] hiện có {counts.Count} Collections ({counts.Sum(x => x.Item2):N0} documents).",
                $"MongoDB Server v{version} · URI: {ConnectionUri} · ok={ping.GetValue("ok", 1)}",
                counts);
        }
        catch (Exception ex)
        {
            return new MongoActionResult(
                false,
                "Ping MongoDB",
                $"Không thể kết nối MongoDB tại '{ConnectionUri}': {ex.Message}. Hãy chạy `docker compose up -d` hoặc khởi động MongoDB Server.");
        }
    }

    public List<MongoCollectionStatus> GetAllCollectionStatuses()
    {
        var listInfo = Database.ListCollections().ToList()
            .ToDictionary(x => x["name"].AsString, x => x, StringComparer.OrdinalIgnoreCase);

        var result = new List<MongoCollectionStatus>();
        foreach (var meta in MongoSchemaCatalog.Collections)
        {
            var col = Database.GetCollection<BsonDocument>(meta.CollectionName);
            long count = col.CountDocuments(FilterDefinition<BsonDocument>.Empty);
            long sizeBytes = 0;
            try
            {
                var stats = Database.RunCommand<BsonDocument>(new BsonDocument("collStats", meta.CollectionName));
                sizeBytes = stats.Contains("size") ? stats["size"].ToInt64() : 0;
            }
            catch { }

            var indexes = col.Indexes.List().ToList()
                .Select(ix => ix.GetValue("name", "").AsString)
                .Where(n => !string.IsNullOrEmpty(n))
                .ToList();

            bool hasValidator = listInfo.TryGetValue(meta.CollectionName, out var info)
                                && info.Contains("options")
                                && info["options"].AsBsonDocument.Contains("validator");

            result.Add(new MongoCollectionStatus(
                meta.Key,
                meta.CollectionName,
                meta.DisplayName,
                meta.ModelingNote,
                count,
                sizeBytes,
                indexes.Count,
                indexes,
                hasValidator,
                meta.AllowDownload));
        }
        return result;
    }

    public MongoCollectionValidationViewModel? InspectCollection(string keyOrName)
    {
        var meta = MongoSchemaCatalog.Resolve(keyOrName);
        if (meta == null) return null;

        var col = Database.GetCollection<BsonDocument>(meta.CollectionName);
        long total = col.CountDocuments(FilterDefinition<BsonDocument>.Empty);

        // Real MongoDB $jsonSchema check: find documents NOT matching the $jsonSchema!
        var schemaDoc = MongoSchemaCatalog.ParseSchemaDocument(meta);
        var invalidFilter = new BsonDocument("$nor", new BsonArray { new BsonDocument("$jsonSchema", schemaDoc) });
        long invalidCount = col.CountDocuments(invalidFilter);
        var invalidIds = invalidCount > 0
            ? col.Find(invalidFilter).Limit(10).ToList().Select(d => d.GetValue("_id", "").ToString() ?? "").ToList()
            : [];

        var indexes = col.Indexes.List().ToList()
            .Select(ix => $"{ix.GetValue("name", "")}: {ix.GetValue("key", new BsonDocument()).ToJson()}")
            .ToList();

        var jsonSettings = new JsonWriterSettings { Indent = true, OutputMode = JsonOutputMode.RelaxedExtendedJson };
        var sampleDocs = meta.AllowDownload
            ? col.Find(FilterDefinition<BsonDocument>.Empty).Limit(3).ToList().Select(d => d.ToJson(jsonSettings)).ToList()
            : ["/* Collection bảo mật (chứa passwordHash / tin nhắn riêng tư) — ẩn xem trước nội dung thô */"];

        return new MongoCollectionValidationViewModel(
            meta.Key,
            meta.CollectionName,
            meta.DisplayName,
            meta.ModelingNote,
            total,
            invalidCount,
            invalidCount == 0,
            schemaDoc.ToJson(jsonSettings),
            indexes,
            invalidIds,
            sampleDocs);
    }

    public (bool Success, string Summary, long ElapsedMs, List<string> DocsJson, string? Error) ExecuteInteractiveQuery(
        string collectionName, string mode, string queryJson)
    {
        var meta = MongoSchemaCatalog.Resolve(collectionName);
        if (meta == null)
            return (false, "Collection không hợp lệ.", 0, [], $"Không tìm thấy collection '{collectionName}'.");
        if (!meta.AllowDownload)
            return (false, "Collection được bảo vệ.", 0, [], $"Collection '{meta.CollectionName}' chứa dữ liệu bảo mật nên không cho phép truy vấn thô qua Query Explorer.");

        var sw = Stopwatch.StartNew();
        try
        {
            var col = Database.GetCollection<BsonDocument>(meta.CollectionName);
            var jsonSettings = new JsonWriterSettings { Indent = true, OutputMode = JsonOutputMode.RelaxedExtendedJson };
            List<BsonDocument> docs;

            if (string.Equals(mode, "aggregate", StringComparison.OrdinalIgnoreCase))
            {
                var arr = BsonSerializer.Deserialize<BsonArray>(string.IsNullOrWhiteSpace(queryJson) ? "[]" : queryJson);
                var stages = arr.Select(s => s.AsBsonDocument).ToList();
                // Disallow mutating stages ($out, $merge) in read-only explorer
                if (stages.Any(st => st.Contains("$out") || st.Contains("$merge")))
                    return (false, "Từ chối pipeline ghi dữ liệu.", 0, [], "Query Explorer chỉ hỗ trợ truy vấn đọc; không cho phép $out hoặc $merge.");

                var pipeline = PipelineDefinition<BsonDocument, BsonDocument>.Create(stages);
                docs = col.Aggregate(pipeline).ToList().Take(50).ToList();
                sw.Stop();
                return (true, $"Aggregation Pipeline trên '{meta.CollectionName}' trả về {docs.Count} document trong {sw.ElapsedMilliseconds} ms.",
                    sw.ElapsedMilliseconds, docs.Select(d => d.ToJson(jsonSettings)).ToList(), null);
            }
            else
            {
                var filter = string.IsNullOrWhiteSpace(queryJson)
                    ? new BsonDocument()
                    : BsonDocument.Parse(queryJson);
                docs = col.Find(filter).Limit(50).ToList();
                sw.Stop();
                return (true, $"Truy vấn Find trên '{meta.CollectionName}' tìm thấy {docs.Count} document (tối đa 50) trong {sw.ElapsedMilliseconds} ms.",
                    sw.ElapsedMilliseconds, docs.Select(d => d.ToJson(jsonSettings)).ToList(), null);
            }
        }
        catch (Exception ex)
        {
            sw.Stop();
            return (false, "Lỗi cú pháp hoặc thực thi MongoDB.", sw.ElapsedMilliseconds, [], ex.Message);
        }
    }

    public string ExportCollectionAsJson(string keyOrName, int? limit = null)
    {
        var meta = MongoSchemaCatalog.Resolve(keyOrName) ?? throw new InvalidOperationException("Collection không tồn tại.");
        if (!meta.AllowDownload) throw new InvalidOperationException("Collection này bị khóa tải thô để bảo mật.");

        var col = Database.GetCollection<BsonDocument>(meta.CollectionName);
        var query = col.Find(FilterDefinition<BsonDocument>.Empty);
        var docs = limit.HasValue ? query.Limit(limit.Value).ToList() : query.ToList();
        var settings = new JsonWriterSettings { Indent = true, OutputMode = JsonOutputMode.RelaxedExtendedJson };
        return new BsonArray(docs).ToJson(settings);
    }

    public MongoActionResult ImportJsonIntoCollection(string keyOrName, string jsonArrayContent, bool replaceExisting)
    {
        var meta = MongoSchemaCatalog.Resolve(keyOrName);
        if (meta == null || !meta.AllowDownload)
            return new MongoActionResult(false, "Import JSON", "Collection không hợp lệ hoặc không cho phép import thô.");

        try
        {
            var bsonArray = BsonSerializer.Deserialize<BsonArray>(jsonArrayContent);
            var docs = bsonArray.Select(x => x.AsBsonDocument).ToList();
            if (docs.Count == 0)
                return new MongoActionResult(false, "Import JSON", "Mảng JSON trống, không có document để nạp.");

            var col = Database.GetCollection<BsonDocument>(meta.CollectionName);
            if (replaceExisting)
            {
                col.DeleteMany(FilterDefinition<BsonDocument>.Empty);
                col.InsertMany(docs);
            }
            else
            {
                foreach (var d in docs)
                {
                    if (d.Contains("_id"))
                        col.ReplaceOne(new BsonDocument("_id", d["_id"]), d, new ReplaceOptions { IsUpsert = true });
                    else
                        col.InsertOne(d);
                }
            }

            return new MongoActionResult(true, "Import JSON",
                $"Đã nạp thành công {docs.Count} document vào collection '{meta.CollectionName}' (đã vượt qua $jsonSchema Validator của MongoDB).");
        }
        catch (Exception ex)
        {
            return new MongoActionResult(false, "Import JSON", $"Nạp JSON thất bại (kiểm tra định dạng JSON hoặc ràng buộc $jsonSchema): {ex.Message}");
        }
    }

    public string GenerateMongoshScript()
    {
        var sb = new StringBuilder();
        var jsonSettings = new JsonWriterSettings { Indent = true, OutputMode = JsonOutputMode.RelaxedExtendedJson };

        sb.AppendLine("// ============================================================================");
        sb.AppendLine("// PHONESTORE — CƠ SỞ DỮ LIỆU PHI QUAN HỆ (MONGODB)");
        sb.AppendLine($"// Database: {DatabaseName}");
        sb.AppendLine($"// Thời điểm xuất: {DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(7)):yyyy-MM-dd HH:mm:ss zzz}");
        sb.AppendLine("// Cách chạy: Mở mongosh hoặc MongoDB Compass -> MONGOSH và chạy script này.");
        sb.AppendLine("// ============================================================================");
        sb.AppendLine();
        sb.AppendLine($"use('{DatabaseName}');");
        sb.AppendLine();
        sb.AppendLine("// 1. TẠO 11 COLLECTIONS KÈM RÀNG BUỘC $jsonSchema VALIDATOR");
        foreach (var meta in MongoSchemaCatalog.Collections)
        {
            var schemaPretty = MongoSchemaCatalog.ParseSchemaDocument(meta).ToJson(jsonSettings);
            sb.AppendLine($"// --- {meta.DisplayName} ({meta.CollectionName}) ---");
            sb.AppendLine($"try {{ db.createCollection('{meta.CollectionName}', {{ validator: {{ $jsonSchema: {schemaPretty} }}, validationLevel: 'moderate', validationAction: 'error' }}); }} catch (e) {{ db.runCommand({{ collMod: '{meta.CollectionName}', validator: {{ $jsonSchema: {schemaPretty} }} }}); }}");
            sb.AppendLine();
        }

        sb.AppendLine("// 2. TẠO CÁC INDEX CHUẨN NOSQL (Unique, Compound, Text Search)");
        sb.AppendLine("db.products.createIndex({ maHang: 1, giaBan: 1 }, { name: 'idx_products_brand_price' });");
        sb.AppendLine("db.products.createIndex({ soLuongTon: 1 }, { name: 'idx_products_stock' });");
        sb.AppendLine("db.products.createIndex({ 'variant.modelSeries': 1 }, { name: 'idx_products_series' });");
        sb.AppendLine("db.products.createIndex({ tenSP: 'text', moTa: 'text', 'thongSo.chip': 'text' }, { name: 'idx_products_text' });");
        sb.AppendLine("db.accounts.createIndex({ usernameLower: 1 }, { name: 'uq_accounts_username', unique: true });");
        sb.AppendLine("db.accounts.createIndex({ emailLower: 1 }, { name: 'uq_accounts_email', unique: true });");
        sb.AppendLine("db.orders.createIndex({ accountId: 1, createdAt: -1 }, { name: 'idx_orders_account_created' });");
        sb.AppendLine("db.orders.createIndex({ status: 1, createdAt: -1 }, { name: 'idx_orders_status_created' });");
        sb.AppendLine("db.orders.createIndex({ 'payment.method': 1, 'payment.status': 1 }, { name: 'idx_orders_payment' });");
        sb.AppendLine("db.invoices.createIndex({ ngayLap: -1 }, { name: 'idx_invoices_date' });");
        sb.AppendLine("db.stock_units.createIndex({ productId: 1, status: 1 }, { name: 'idx_units_product_status' });");
        sb.AppendLine("db.vouchers.createIndex({ status: 1, isPublic: 1, expiryDate: 1 }, { name: 'idx_vouchers_active' });");
        sb.AppendLine("db.bank_accounts.createIndex({ accountNumber: 1 }, { name: 'idx_banks_account_number' });");
        sb.AppendLine("db.banners.createIndex({ dangHienThi: 1, thuTu: 1 }, { name: 'idx_banners_order' });");
        sb.AppendLine("db.news.createIndex({ tieuDe: 'text', tomTat: 'text', noiDung: 'text' }, { name: 'idx_news_text' });");
        sb.AppendLine("db.reviews.createIndex({ productId: 1, createdAt: -1 }, { name: 'idx_reviews_product_date' });");
        sb.AppendLine();

        sb.AppendLine("// 3. CÁC CÂU TRUY VẤN & AGGREGATION PIPELINE MẪU ĐỂ DEMO TRONG MONGOSH / COMPASS");
        foreach (var preset in MongoSchemaCatalog.QueryPresets)
        {
            sb.AppendLine($"// [{preset.Id}] {preset.Purpose}");
            if (preset.Mode == "aggregate")
                sb.AppendLine($"// db.{preset.CollectionName}.aggregate({preset.QueryJson.Trim()});");
            else
                sb.AppendLine($"// db.{preset.CollectionName}.find({preset.QueryJson.Trim()});");
            sb.AppendLine();
        }

        return sb.ToString();
    }
}
