using System.Data;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using QuanLyBanDienThoai.Models;

namespace QuanLyBanDienThoai.Services;

public sealed record XmlToSqlResult(
    bool Success,
    string DatasetKey,
    string DatasetName,
    string SqlScript,
    int RecordCount,
    ValidationResultModel Validation,
    string Message);

public sealed record SqlToXmlResult(
    bool Success,
    string DatasetKey,
    string DatasetName,
    string XmlContent,
    int RecordCount,
    ValidationResultModel Validation,
    string Message);

public sealed record SqlLiveTableStatus(string TableName, int RowCount);

public sealed record SqlLiveResult(
    bool Success,
    string Direction,
    string DatasetKey,
    int RecordCount,
    string Message,
    string? XmlPreview = null,
    ValidationResultModel? Validation = null,
    string? ServerInfo = null,
    List<SqlLiveTableStatus>? Tables = null);

public sealed class XmlSqlConverterService
{
    public const string FallbackConnectionString =
        "Server=(localdb)\\MSSQLLocalDB;Database=QuanLyBanDienThoai;Integrated Security=True;TrustServerCertificate=True;";

    private static readonly Regex SafeDbNameRegex = new(@"^[A-Za-z0-9_.\-]{1,128}$", RegexOptions.Compiled);

    private readonly string _dataDir;
    private readonly XmlValidationService _validation;

    public string DefaultConnectionString { get; }

    [ActivatorUtilitiesConstructor]
    public XmlSqlConverterService(IWebHostEnvironment env, XmlValidationService validation, IConfiguration configuration)
        : this(Path.Combine(env.ContentRootPath, "Data"), validation, configuration.GetConnectionString("SqlServer"))
    {
    }

    public XmlSqlConverterService(IWebHostEnvironment env, XmlValidationService validation)
        : this(Path.Combine(env.ContentRootPath, "Data"), validation, null)
    {
    }

    public XmlSqlConverterService(string dataDirectory, XmlValidationService validation, string? defaultConnectionString = null)
    {
        _dataDir = dataDirectory;
        _validation = validation;
        DefaultConnectionString = string.IsNullOrWhiteSpace(defaultConnectionString)
            ? FallbackConnectionString
            : defaultConnectionString.Trim();
    }

    public static IReadOnlyList<(string Key, string Name, string XmlFile, string XsdFile, string Tables)> Datasets =>
    [
        ("products", "Danh mục sản phẩm", "DienThoai.xml", "DienThoai.xsd", "dbo.DienThoai"),
        ("invoices", "Hóa đơn POS (1-N)", "HoaDon.xml", "HoaDon.xsd", "dbo.HoaDon + dbo.ChiTietHoaDon"),
        ("orders", "Đơn hàng Online (1-N)", "BuyerOrders.xml", "BuyerOrders.xsd", "dbo.DonHangOnline + dbo.ChiTietDonHangOnline + dbo.LichSuDonHang"),
        ("vouchers", "Mã giảm giá (1-N)", "Vouchers.xml", "Vouchers.xsd", "dbo.Voucher + dbo.VoucherSanPham"),
        ("ads", "Banner quảng cáo", "QuangCao.xml", "QuangCao.xsd", "dbo.QuangCao"),
        ("news", "Tin tức công nghệ", "TinTuc.xml", "TinTuc.xsd", "dbo.TinTuc")
    ];

    // ==================== OFFLINE SCRIPT CONVERSION (XML <-> T-SQL) ====================

    public XmlToSqlResult ExportXmlToSql(string datasetKey)
    {
        if (string.Equals(datasetKey, "all", StringComparison.OrdinalIgnoreCase))
        {
            return ExportAllXmlToSql();
        }

        var meta = ResolveDataset(datasetKey);
        if (meta == null)
        {
            return new(false, datasetKey, datasetKey, "", 0, new ValidationResultModel { IsValid = false }, "Bộ dữ liệu không hợp lệ.");
        }

        var xmlPath = Path.Combine(_dataDir, meta.Value.XmlFile);
        var xsdPath = Path.Combine(_dataDir, meta.Value.XsdFile);

        lock (PrivateXmlStore.Gate)
        {
            var validation = _validation.ValidateXml(xmlPath, xsdPath);
            if (!File.Exists(xmlPath))
            {
                return new(false, meta.Value.Key, meta.Value.Name, "", 0, validation, $"Không tìm thấy tệp {meta.Value.XmlFile}.");
            }

            var doc = XDocument.Load(xmlPath);
            var (sql, count) = meta.Value.Key switch
            {
                "products" => BuildProductsSql(doc),
                "invoices" => BuildInvoicesSql(doc),
                "orders" => BuildOrdersSql(doc),
                "vouchers" => BuildVouchersSql(doc),
                "ads" => BuildAdsSql(doc),
                "news" => BuildNewsSql(doc),
                _ => ("", 0)
            };

            return new(true, meta.Value.Key, meta.Value.Name, sql, count, validation,
                $"Đã chuyển đổi {count} bản ghi từ {meta.Value.XmlFile} sang T-SQL (SQL Server).");
        }
    }

    public XmlToSqlResult ExportAllXmlToSql()
    {
        var sb = new StringBuilder();
        sb.AppendLine("-- =============================================================================");
        sb.AppendLine("-- CO SO DU LIEU SQL SERVER DAY DU: HE THONG QUAN LY BAN DIEN THOAI (XML -> SQL)");
        sb.AppendLine($"-- Thoi diem xuat: {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}");
        sb.AppendLine("-- Huong dan: Chay truc tiep tren SQL Server Management Studio (SSMS) hoac LocalDB");
        sb.AppendLine("-- =============================================================================");
        sb.AppendLine("IF DB_ID(N'QuanLyBanDienThoai') IS NULL");
        sb.AppendLine("BEGIN");
        sb.AppendLine("    CREATE DATABASE QuanLyBanDienThoai;");
        sb.AppendLine("END;");
        sb.AppendLine("GO");
        sb.AppendLine("USE QuanLyBanDienThoai;");
        sb.AppendLine("GO");
        sb.AppendLine();

        int total = 0;
        var mergedValidation = new ValidationResultModel
        {
            FileName = "Toàn bộ hệ thống XML",
            SchemaName = "6 lược đồ XSD chính",
            IsValid = true
        };

        foreach (var ds in Datasets)
        {
            var part = ExportXmlToSql(ds.Key);
            if (part.Success)
            {
                sb.AppendLine(part.SqlScript);
                sb.AppendLine();
                total += part.RecordCount;
            }
            if (!part.Validation.IsValid)
            {
                mergedValidation.IsValid = false;
                mergedValidation.Errors.AddRange(part.Validation.Errors);
            }
        }

        // Thêm bảng dbo.KhachHang (chỉ gồm thông tin liên hệ, không xuất PasswordHash / SecurityStamp)
        var accountsPath = Path.Combine(_dataDir, "Accounts.xml");
        lock (PrivateXmlStore.Gate)
        {
            if (File.Exists(accountsPath))
            {
                var (accSql, accCount) = BuildAccountsProjectionSql(XDocument.Load(accountsPath));
                sb.AppendLine(accSql);
                total += accCount;
            }
        }

        return new(true, "all", "Toàn bộ CSDL (7 nhóm bảng)", sb.ToString(), total, mergedValidation,
            $"Đã xuất toàn bộ CSDL SQL Server gồm {total} bản ghi từ các tệp XML nghiệp vụ.");
    }

    public SqlToXmlResult ConvertSqlToXml(string datasetKey, string sqlScript)
    {
        var meta = ResolveDataset(datasetKey);
        if (meta == null)
        {
            return new(false, datasetKey, datasetKey, "", 0, new ValidationResultModel { IsValid = false }, "Bộ dữ liệu không hợp lệ.");
        }

        if (string.IsNullOrWhiteSpace(sqlScript))
        {
            return new(false, meta.Value.Key, meta.Value.Name, "", 0, new ValidationResultModel { IsValid = false }, "Vui lòng nhập hoặc tải lên nội dung script T-SQL.");
        }

        var xsdPath = Path.Combine(_dataDir, meta.Value.XsdFile);
        var inserts = ParseInsertStatements(sqlScript);

        XDocument doc;
        int count;
        try
        {
            (doc, count) = meta.Value.Key switch
            {
                "products" => BuildProductsXml(inserts),
                "invoices" => BuildInvoicesXml(inserts),
                "orders" => BuildOrdersXml(inserts),
                "vouchers" => BuildVouchersXml(inserts),
                "ads" => BuildAdsXml(inserts),
                "news" => BuildNewsXml(inserts),
                _ => (new XDocument(), 0)
            };
        }
        catch (Exception ex)
        {
            return new(false, meta.Value.Key, meta.Value.Name, "", 0, new ValidationResultModel { IsValid = false },
                $"Lỗi phân tích câu lệnh SQL: {ex.Message}");
        }

        if (count == 0)
        {
            return new(false, meta.Value.Key, meta.Value.Name, "", 0, new ValidationResultModel { IsValid = false },
                $"Không tìm thấy câu lệnh INSERT INTO phù hợp cho bảng {meta.Value.Tables}.");
        }

        var xmlText = FormatXml(doc);
        var validation = _validation.ValidateXmlContent(xmlText, xsdPath);
        var msg = validation.IsValid
            ? $"Chuyển đổi thành công {count} bản ghi sang XML và đạt chuẩn {meta.Value.XsdFile}."
            : $"Đã tạo XML ({count} bản ghi) nhưng có {validation.Errors.Count} lỗi vi phạm {meta.Value.XsdFile}.";

        return new(validation.IsValid, meta.Value.Key, meta.Value.Name, xmlText, count, validation, msg);
    }

    public (bool Success, string Message) ApplyXmlToDataset(string datasetKey, string xmlContent)
    {
        var meta = ResolveDataset(datasetKey);
        if (meta == null) return (false, "Bộ dữ liệu không hợp lệ.");

        var xmlPath = Path.Combine(_dataDir, meta.Value.XmlFile);
        var xsdPath = Path.Combine(_dataDir, meta.Value.XsdFile);

        var validation = _validation.ValidateXmlContent(xmlContent, xsdPath);
        if (!validation.IsValid)
        {
            return (false, $"Từ chối lưu: XML không đạt chuẩn {meta.Value.XsdFile} ({validation.Errors.FirstOrDefault()?.Message}).");
        }

        lock (PrivateXmlStore.Gate)
        {
            if (File.Exists(xmlPath))
            {
                File.Copy(xmlPath, xmlPath + ".bak", overwrite: true);
            }
            var doc = XDocument.Parse(xmlContent);
            PrivateXmlStore.Save(doc, xmlPath);
        }

        return (true, $"Đã đồng bộ dữ liệu XML vào Data/{meta.Value.XmlFile} (đã tạo bản sao lưu .bak).");
    }

    // ==================== DIRECT SQL SERVER LIVE SYNC (Microsoft.Data.SqlClient) ====================

    public async Task<SqlLiveResult> TestConnectionAsync(string? connectionString, CancellationToken ct = default)
    {
        var connStr = ResolveConnectionString(connectionString);
        SqlConnectionStringBuilder builder;
        try
        {
            builder = new SqlConnectionStringBuilder(connStr);
            if (builder.ConnectTimeout > 10 || builder.ConnectTimeout == 15) builder.ConnectTimeout = 8;
        }
        catch (Exception ex)
        {
            return new(false, "Test", "connection", 0, $"Chuỗi kết nối SQL Server không hợp lệ: {ex.Message}");
        }

        var targetDb = string.IsNullOrWhiteSpace(builder.InitialCatalog) ? "QuanLyBanDienThoai" : builder.InitialCatalog;
        if (!SafeDbNameRegex.IsMatch(targetDb))
        {
            return new(false, "Test", "connection", 0, $"Tên CSDL '{targetDb}' chứa ký tự không hợp lệ.");
        }

        try
        {
            var masterBuilder = new SqlConnectionStringBuilder(builder.ConnectionString) { InitialCatalog = "master" };
            string serverVersion;
            bool dbExists;

            await using (var masterConn = new SqlConnection(masterBuilder.ConnectionString))
            {
                await masterConn.OpenAsync(ct);
                await using (var verCmd = new SqlCommand("SELECT LEFT(@@VERSION, CHARINDEX(CHAR(10), @@VERSION + CHAR(10)) - 1)", masterConn))
                {
                    serverVersion = (await verCmd.ExecuteScalarAsync(ct))?.ToString()?.Trim() ?? "SQL Server";
                }
                await using (var dbCmd = new SqlCommand("SELECT CASE WHEN DB_ID(@db) IS NOT NULL THEN 1 ELSE 0 END", masterConn))
                {
                    dbCmd.Parameters.AddWithValue("@db", targetDb);
                    dbExists = Convert.ToInt32(await dbCmd.ExecuteScalarAsync(ct)) == 1;
                }
            }

            var tables = new List<SqlLiveTableStatus>();
            if (dbExists)
            {
                builder.InitialCatalog = targetDb;
                await using var dbConn = new SqlConnection(builder.ConnectionString);
                await dbConn.OpenAsync(ct);
                const string tableQuery = @"
                    SELECT t.name, SUM(p.rows) AS TotalRows
                    FROM sys.tables t
                    INNER JOIN sys.partitions p ON t.object_id = p.object_id AND p.index_id IN (0, 1)
                    WHERE t.is_ms_shipped = 0
                    GROUP BY t.name
                    ORDER BY t.name;";
                await using var tblCmd = new SqlCommand(tableQuery, dbConn);
                await using var reader = await tblCmd.ExecuteReaderAsync(ct);
                while (await reader.ReadAsync(ct))
                {
                    tables.Add(new SqlLiveTableStatus("dbo." + reader.GetString(0), Convert.ToInt32(reader.GetInt64(1))));
                }
            }

            var statusMsg = dbExists
                ? $"Kết nối SQL Server thành công! CSDL [{targetDb}] đã tồn tại với {tables.Count} bảng."
                : $"Kết nối SQL Server thành công! CSDL [{targetDb}] chưa tồn tại (sẽ tự động tạo khi bạn bấm Đẩy XML → SQL Server).";

            return new(true, "Test", "connection", tables.Sum(t => t.RowCount), statusMsg, ServerInfo: serverVersion, Tables: tables);
        }
        catch (Exception ex)
        {
            return new(false, "Test", "connection", 0, $"Không thể kết nối SQL Server: {ex.Message}");
        }
    }

    public async Task<SqlLiveResult> PushXmlToSqlServerAsync(string datasetKey, string? connectionString, CancellationToken ct = default)
    {
        var connStr = ResolveConnectionString(connectionString);
        bool pushAll = string.Equals(datasetKey, "all", StringComparison.OrdinalIgnoreCase);
        if (!pushAll && ResolveDataset(datasetKey) == null)
        {
            return new(false, "XML→SQL", datasetKey, 0, "Bộ dữ liệu không hợp lệ.");
        }

        try
        {
            var effectiveConnStr = await EnsureDatabaseExistsAsync(connStr, ct);
            var keysToPush = pushAll ? Datasets.Select(d => d.Key).ToList() : new List<string> { datasetKey };

            // Snapshot XML documents safely under file lock before network I/O
            var docs = new Dictionary<string, XDocument>(StringComparer.OrdinalIgnoreCase);
            XDocument? accountsDoc = null;
            lock (PrivateXmlStore.Gate)
            {
                foreach (var k in keysToPush)
                {
                    var meta = ResolveDataset(k)!.Value;
                    var path = Path.Combine(_dataDir, meta.XmlFile);
                    if (File.Exists(path)) docs[k] = XDocument.Load(path);
                }
                if (pushAll)
                {
                    var accPath = Path.Combine(_dataDir, "Accounts.xml");
                    if (File.Exists(accPath)) accountsDoc = XDocument.Load(accPath);
                }
            }

            int totalRows = 0;
            await using var conn = new SqlConnection(effectiveConnStr);
            await conn.OpenAsync(ct);

            await EnsureTablesCreatedAsync(conn, keysToPush, pushAll && accountsDoc != null, ct);

            await using var tx = (SqlTransaction)await conn.BeginTransactionAsync(ct);
            try
            {
                foreach (var k in keysToPush)
                {
                    if (!docs.TryGetValue(k, out var doc)) continue;
                    totalRows += k switch
                    {
                        "products" => await PushProductsLiveAsync(conn, tx, doc, ct),
                        "invoices" => await PushInvoicesLiveAsync(conn, tx, doc, ct),
                        "orders" => await PushOrdersLiveAsync(conn, tx, doc, ct),
                        "vouchers" => await PushVouchersLiveAsync(conn, tx, doc, ct),
                        "ads" => await PushAdsLiveAsync(conn, tx, doc, ct),
                        "news" => await PushNewsLiveAsync(conn, tx, doc, ct),
                        _ => 0
                    };
                }

                if (pushAll && accountsDoc != null)
                {
                    totalRows += await PushAccountsProjectionLiveAsync(conn, tx, accountsDoc, ct);
                }

                await tx.CommitAsync(ct);
            }
            catch
            {
                await tx.RollbackAsync(ct);
                throw;
            }

            var scopeLabel = pushAll ? "toàn bộ 7 nhóm bảng" : ResolveDataset(datasetKey)!.Value.Tables;
            return new(true, "XML→SQL", datasetKey, totalRows,
                $"Đã đồng bộ trực tiếp {totalRows} bản ghi từ XML vào SQL Server ({scopeLabel}) thành công!");
        }
        catch (Exception ex)
        {
            return new(false, "XML→SQL", datasetKey, 0, $"Lỗi đồng bộ XML → SQL Server: {ex.Message}");
        }
    }

    public async Task<SqlLiveResult> PullSqlServerToXmlAsync(string datasetKey, string? connectionString, bool applyToSystem, CancellationToken ct = default)
    {
        var connStr = ResolveConnectionString(connectionString);
        bool pullAll = string.Equals(datasetKey, "all", StringComparison.OrdinalIgnoreCase);

        if (pullAll)
        {
            int totalRecords = 0;
            var messages = new List<string>();
            var combinedPreview = new StringBuilder();
            bool allValid = true;
            var mergedValidation = new ValidationResultModel { FileName = "SQL Server FOR XML PATH (6 tập)", SchemaName = "6 XSD", IsValid = true };

            foreach (var ds in Datasets)
            {
                var sub = await PullSqlServerToXmlAsync(ds.Key, connStr, applyToSystem, ct);
                if (!sub.Success)
                {
                    allValid = false;
                    mergedValidation.IsValid = false;
                    if (sub.Validation != null) mergedValidation.Errors.AddRange(sub.Validation.Errors);
                    messages.Add($"{ds.XmlFile}: {sub.Message}");
                }
                else
                {
                    totalRecords += sub.RecordCount;
                    messages.Add($"{ds.XmlFile} ({sub.RecordCount})");
                    combinedPreview.AppendLine($"<!-- === {ds.XmlFile} ({sub.RecordCount} bản ghi) === -->");
                    combinedPreview.AppendLine(sub.XmlPreview);
                    combinedPreview.AppendLine();
                }
            }

            return new(allValid, "SQL→XML", "all", totalRecords,
                allValid
                    ? $"Đã nạp trực tiếp từ SQL Server (FOR XML PATH) {totalRecords} bản ghi: {string.Join(", ", messages)}." + (applyToSystem ? " Đã ghi đè an toàn vào thư mục Data/ (.bak)." : "")
                    : $"Đồng bộ hoàn tất một phần: {string.Join(" | ", messages)}",
                XmlPreview: combinedPreview.ToString(),
                Validation: mergedValidation);
        }

        var meta = ResolveDataset(datasetKey);
        if (meta == null)
        {
            return new(false, "SQL→XML", datasetKey, 0, "Bộ dữ liệu không hợp lệ.");
        }

        try
        {
            var builder = new SqlConnectionStringBuilder(connStr);
            if (builder.ConnectTimeout > 10 || builder.ConnectTimeout == 15) builder.ConnectTimeout = 8;

            string rawXml;
            await using (var conn = new SqlConnection(builder.ConnectionString))
            {
                await conn.OpenAsync(ct);
                var forXmlQuery = GetForXmlPathQuery(meta.Value.Key);
                await using var cmd = new SqlCommand(forXmlQuery, conn);
                var scalar = await cmd.ExecuteScalarAsync(ct);
                rawXml = scalar?.ToString() ?? "";
            }

            if (string.IsNullOrWhiteSpace(rawXml))
            {
                return new(false, "SQL→XML", meta.Value.Key, 0,
                    $"Bảng {meta.Value.Tables} trên SQL Server hiện chưa có dữ liệu để xuất XML.");
            }

            var parsed = XDocument.Parse(rawXml);
            var formattedXml = FormatXml(parsed);
            int recordCount = parsed.Root?.Elements().Count() ?? 0;

            var xsdPath = Path.Combine(_dataDir, meta.Value.XsdFile);
            var validation = _validation.ValidateXmlContent(formattedXml, xsdPath);

            if (!validation.IsValid)
            {
                return new(false, "SQL→XML", meta.Value.Key, recordCount,
                    $"Đã truy vấn FOR XML PATH ({recordCount} bản ghi) nhưng có {validation.Errors.Count} lỗi vi phạm {meta.Value.XsdFile}.",
                    XmlPreview: formattedXml, Validation: validation);
            }

            string extra = "";
            if (applyToSystem)
            {
                var (applied, applyMsg) = ApplyXmlToDataset(meta.Value.Key, formattedXml);
                if (!applied)
                {
                    return new(false, "SQL→XML", meta.Value.Key, recordCount, applyMsg, XmlPreview: formattedXml, Validation: validation);
                }
                extra = " " + applyMsg;
            }

            return new(true, "SQL→XML", meta.Value.Key, recordCount,
                $"Đã xuất trực tiếp {recordCount} bản ghi từ SQL Server (FOR XML PATH) sang XML đạt chuẩn {meta.Value.XsdFile}.{extra}",
                XmlPreview: formattedXml, Validation: validation);
        }
        catch (Exception ex)
        {
            return new(false, "SQL→XML", meta.Value.Key, 0, $"Lỗi truy vấn SQL Server → XML: {ex.Message}");
        }
    }

    private string ResolveConnectionString(string? input) =>
        string.IsNullOrWhiteSpace(input) ? DefaultConnectionString : input.Trim();

    private async Task<string> EnsureDatabaseExistsAsync(string connectionString, CancellationToken ct)
    {
        var builder = new SqlConnectionStringBuilder(connectionString);
        if (builder.ConnectTimeout > 10 || builder.ConnectTimeout == 15) builder.ConnectTimeout = 8;

        var targetDb = string.IsNullOrWhiteSpace(builder.InitialCatalog) ? "QuanLyBanDienThoai" : builder.InitialCatalog;
        if (!SafeDbNameRegex.IsMatch(targetDb))
        {
            throw new InvalidOperationException($"Tên cơ sở dữ liệu '{targetDb}' không hợp lệ.");
        }

        var masterBuilder = new SqlConnectionStringBuilder(builder.ConnectionString) { InitialCatalog = "master" };
        await using (var masterConn = new SqlConnection(masterBuilder.ConnectionString))
        {
            await masterConn.OpenAsync(ct);
            await using var checkCmd = new SqlCommand("SELECT CASE WHEN DB_ID(@db) IS NOT NULL THEN 1 ELSE 0 END", masterConn);
            checkCmd.Parameters.AddWithValue("@db", targetDb);
            bool exists = Convert.ToInt32(await checkCmd.ExecuteScalarAsync(ct)) == 1;
            if (!exists)
            {
                var safeBracketed = "[" + targetDb.Replace("]", "]]") + "]";
                await using var createCmd = new SqlCommand($"CREATE DATABASE {safeBracketed};", masterConn);
                await createCmd.ExecuteNonQueryAsync(ct);
            }
        }

        builder.InitialCatalog = targetDb;
        return builder.ConnectionString;
    }

    private static async Task EnsureTablesCreatedAsync(SqlConnection conn, IEnumerable<string> keys, bool includeAccounts, CancellationToken ct)
    {
        foreach (var k in keys)
        {
            var ddl = GetTableDdl(k);
            if (!string.IsNullOrWhiteSpace(ddl))
            {
                await using var cmd = new SqlCommand(ddl, conn);
                await cmd.ExecuteNonQueryAsync(ct);
            }
        }

        if (includeAccounts)
        {
            await using var cmd = new SqlCommand(AccountsProjectionDdl, conn);
            await cmd.ExecuteNonQueryAsync(ct);
        }
    }

    private static async Task<int> PushProductsLiveAsync(SqlConnection conn, SqlTransaction tx, XDocument doc, CancellationToken ct)
    {
        await ExecuteNonQueryAsync(conn, tx, "DELETE FROM dbo.DienThoai;", ct);
        const string sql = @"
            INSERT INTO dbo.DienThoai (MaSP, TenSP, MaHang, TenHang, GiaBan, SoLuongTon, ManHinh, RAM, BoNhoTrong, Pin, Chip, HinhAnh, MoTa)
            VALUES (@MaSP, @TenSP, @MaHang, @TenHang, @GiaBan, @SoLuongTon, @ManHinh, @RAM, @BoNhoTrong, @Pin, @Chip, @HinhAnh, @MoTa);";
        int count = 0;
        foreach (var el in doc.Root?.Elements("DienThoai") ?? Enumerable.Empty<XElement>())
        {
            var ts = el.Element("ThongSoKyThuat");
            await using var cmd = new SqlCommand(sql, conn, tx);
            cmd.Parameters.AddWithValue("@MaSP", el.Element("MaSP")?.Value ?? "");
            cmd.Parameters.AddWithValue("@TenSP", el.Element("TenSP")?.Value ?? "");
            cmd.Parameters.AddWithValue("@MaHang", el.Element("MaHang")?.Value ?? "");
            cmd.Parameters.AddWithValue("@TenHang", el.Element("TenHang")?.Value ?? "");
            cmd.Parameters.AddWithValue("@GiaBan", ParseDec(el.Element("GiaBan")?.Value));
            cmd.Parameters.AddWithValue("@SoLuongTon", ParseInt(el.Element("SoLuongTon")?.Value));
            cmd.Parameters.AddWithValue("@ManHinh", ts?.Element("ManHinh")?.Value ?? "");
            cmd.Parameters.AddWithValue("@RAM", ts?.Element("RAM")?.Value ?? "");
            cmd.Parameters.AddWithValue("@BoNhoTrong", ts?.Element("BoNhoTrong")?.Value ?? "");
            cmd.Parameters.AddWithValue("@Pin", ts?.Element("Pin")?.Value ?? "");
            cmd.Parameters.AddWithValue("@Chip", ts?.Element("Chip")?.Value ?? "");
            cmd.Parameters.AddWithValue("@HinhAnh", el.Element("HinhAnh")?.Value ?? "");
            cmd.Parameters.AddWithValue("@MoTa", DbStrOrNull(el.Element("MoTa")?.Value));
            await cmd.ExecuteNonQueryAsync(ct);
            count++;
        }
        return count;
    }

    private static async Task<int> PushInvoicesLiveAsync(SqlConnection conn, SqlTransaction tx, XDocument doc, CancellationToken ct)
    {
        await ExecuteNonQueryAsync(conn, tx, "DELETE FROM dbo.ChiTietHoaDon_MaMay; DELETE FROM dbo.ChiTietHoaDon; DELETE FROM dbo.HoaDon;", ct);
        const string hdSql = @"
            INSERT INTO dbo.HoaDon (MaHD, NgayLap, TenKH, SoDienThoai, DiaChi, NhanVien, TongTien, GhiChu, CheckoutToken, PaymentMethod)
            VALUES (@MaHD, @NgayLap, @TenKH, @SoDienThoai, @DiaChi, @NhanVien, @TongTien, @GhiChu, @CheckoutToken, @PaymentMethod);";
        const string ctSql = @"
            INSERT INTO dbo.ChiTietHoaDon (MaHD, MaSP, TenSP, SoLuong, DonGia, ThanhTien)
            OUTPUT INSERTED.Id
            VALUES (@MaHD, @MaSP, @TenSP, @SoLuong, @DonGia, @ThanhTien);";
        const string codeSql = @"
            INSERT INTO dbo.ChiTietHoaDon_MaMay (ChiTietId, Code) VALUES (@ChiTietId, @Code);";

        int count = 0;
        foreach (var hd in doc.Root?.Elements("HoaDon") ?? Enumerable.Empty<XElement>())
        {
            var maHd = hd.Element("MaHD")?.Value ?? "";
            var kh = hd.Element("KhachHang");
            await using (var cmd = new SqlCommand(hdSql, conn, tx))
            {
                cmd.Parameters.AddWithValue("@MaHD", maHd);
                cmd.Parameters.AddWithValue("@NgayLap", hd.Element("NgayLap")?.Value ?? "");
                cmd.Parameters.AddWithValue("@TenKH", kh?.Element("TenKH")?.Value ?? "");
                cmd.Parameters.AddWithValue("@SoDienThoai", kh?.Element("SoDienThoai")?.Value ?? "");
                cmd.Parameters.AddWithValue("@DiaChi", kh?.Element("DiaChi")?.Value ?? "");
                cmd.Parameters.AddWithValue("@NhanVien", hd.Element("NhanVien")?.Value ?? "");
                cmd.Parameters.AddWithValue("@TongTien", ParseDec(hd.Element("TongTien")?.Value));
                cmd.Parameters.AddWithValue("@GhiChu", DbStrOrNull(hd.Element("GhiChu")?.Value));
                cmd.Parameters.AddWithValue("@CheckoutToken", DbStrOrNull(hd.Element("CheckoutToken")?.Value));
                cmd.Parameters.AddWithValue("@PaymentMethod", DbStrOrNull(hd.Element("PaymentMethod")?.Value));
                await cmd.ExecuteNonQueryAsync(ct);
            }

            foreach (var ctEl in hd.Element("ChiTietHoaDon")?.Elements("ChiTiet") ?? Enumerable.Empty<XElement>())
            {
                int detailId;
                await using (var cmd = new SqlCommand(ctSql, conn, tx))
                {
                    cmd.Parameters.AddWithValue("@MaHD", maHd);
                    cmd.Parameters.AddWithValue("@MaSP", ctEl.Element("MaSP")?.Value ?? "");
                    cmd.Parameters.AddWithValue("@TenSP", ctEl.Element("TenSP")?.Value ?? "");
                    cmd.Parameters.AddWithValue("@SoLuong", Math.Max(1, ParseInt(ctEl.Element("SoLuong")?.Value, 1)));
                    cmd.Parameters.AddWithValue("@DonGia", ParseDec(ctEl.Element("DonGia")?.Value));
                    cmd.Parameters.AddWithValue("@ThanhTien", ParseDec(ctEl.Element("ThanhTien")?.Value));
                    detailId = Convert.ToInt32(await cmd.ExecuteScalarAsync(ct));
                }

                foreach (var codeEl in ctEl.Element("UnitCodes")?.Elements("Code") ?? Enumerable.Empty<XElement>())
                {
                    if (string.IsNullOrWhiteSpace(codeEl.Value)) continue;
                    await using var codeCmd = new SqlCommand(codeSql, conn, tx);
                    codeCmd.Parameters.AddWithValue("@ChiTietId", detailId);
                    codeCmd.Parameters.AddWithValue("@Code", codeEl.Value.Trim());
                    await codeCmd.ExecuteNonQueryAsync(ct);
                }
            }
            count++;
        }
        return count;
    }

    private static async Task<int> PushOrdersLiveAsync(SqlConnection conn, SqlTransaction tx, XDocument doc, CancellationToken ct)
    {
        await ExecuteNonQueryAsync(conn, tx, "DELETE FROM dbo.LichSuDonHang; DELETE FROM dbo.ChiTietDonHangOnline; DELETE FROM dbo.DonHangOnline;", ct);
        const string orderSql = @"
            INSERT INTO dbo.DonHangOnline
                (OrderId, AccountId, CheckoutToken, CreatedAt, CustomerName, Phone, Address, Note, Status, VoucherCode, VoucherTitle, PaymentXml)
            VALUES
                (@OrderId, @AccountId, @CheckoutToken, @CreatedAt, @CustomerName, @Phone, @Address, @Note, @Status, @VoucherCode, @VoucherTitle, @PaymentXml);";
        const string itemSql = @"
            INSERT INTO dbo.ChiTietDonHangOnline
                (OrderId, ProductId, Name, Image, Options, UnitPrice, Quantity, DiscountAmount)
            VALUES
                (@OrderId, @ProductId, @Name, @Image, @Options, @UnitPrice, @Quantity, @DiscountAmount);";
        const string histSql = @"
            INSERT INTO dbo.LichSuDonHang (OrderId, Status, EventAt)
            VALUES (@OrderId, @Status, @EventAt);";

        int count = 0;
        foreach (var o in doc.Root?.Elements("Order") ?? Enumerable.Empty<XElement>())
        {
            var orderId = (string?)o.Attribute("id") ?? "";
            await using (var cmd = new SqlCommand(orderSql, conn, tx))
            {
                cmd.Parameters.AddWithValue("@OrderId", orderId);
                cmd.Parameters.AddWithValue("@AccountId", (string?)o.Attribute("accountId") ?? "");
                cmd.Parameters.AddWithValue("@CheckoutToken", DbStrOrNull((string?)o.Attribute("checkoutToken")));
                cmd.Parameters.AddWithValue("@CreatedAt", (string?)o.Attribute("createdAt") ?? "");
                cmd.Parameters.AddWithValue("@CustomerName", o.Element("CustomerName")?.Value ?? "");
                cmd.Parameters.AddWithValue("@Phone", o.Element("Phone")?.Value ?? "");
                cmd.Parameters.AddWithValue("@Address", o.Element("Address")?.Value ?? "");
                cmd.Parameters.AddWithValue("@Note", DbStrOrNull(o.Element("Note")?.Value));
                cmd.Parameters.AddWithValue("@Status", o.Element("Status")?.Value ?? "Pending");
                cmd.Parameters.AddWithValue("@VoucherCode", DbStrOrNull(o.Element("VoucherCode")?.Value));
                cmd.Parameters.AddWithValue("@VoucherTitle", DbStrOrNull(o.Element("VoucherTitle")?.Value));
                var paymentEl = o.Element("Payment");
                cmd.Parameters.AddWithValue("@PaymentXml", paymentEl == null ? DBNull.Value : paymentEl.ToString(SaveOptions.DisableFormatting));
                await cmd.ExecuteNonQueryAsync(ct);
            }

            foreach (var it in o.Element("Items")?.Elements("Item") ?? Enumerable.Empty<XElement>())
            {
                await using var cmd = new SqlCommand(itemSql, conn, tx);
                cmd.Parameters.AddWithValue("@OrderId", orderId);
                cmd.Parameters.AddWithValue("@ProductId", (string?)it.Attribute("productId") ?? "");
                cmd.Parameters.AddWithValue("@Name", it.Element("Name")?.Value ?? "");
                cmd.Parameters.AddWithValue("@Image", DbStrOrNull(it.Element("Image")?.Value));
                cmd.Parameters.AddWithValue("@Options", DbStrOrNull(it.Element("Options")?.Value));
                cmd.Parameters.AddWithValue("@UnitPrice", ParseDec(it.Element("UnitPrice")?.Value));
                cmd.Parameters.AddWithValue("@Quantity", Math.Max(1, ParseInt(it.Element("Quantity")?.Value, 1)));
                var disc = it.Element("DiscountAmount")?.Value;
                cmd.Parameters.AddWithValue("@DiscountAmount", string.IsNullOrWhiteSpace(disc) ? DBNull.Value : ParseDec(disc));
                await cmd.ExecuteNonQueryAsync(ct);
            }

            foreach (var ev in o.Element("History")?.Elements("Event") ?? Enumerable.Empty<XElement>())
            {
                await using var cmd = new SqlCommand(histSql, conn, tx);
                cmd.Parameters.AddWithValue("@OrderId", orderId);
                cmd.Parameters.AddWithValue("@Status", (string?)ev.Attribute("status") ?? "Pending");
                cmd.Parameters.AddWithValue("@EventAt", (string?)ev.Attribute("at") ?? "");
                await cmd.ExecuteNonQueryAsync(ct);
            }
            count++;
        }
        return count;
    }

    private static async Task<int> PushVouchersLiveAsync(SqlConnection conn, SqlTransaction tx, XDocument doc, CancellationToken ct)
    {
        await ExecuteNonQueryAsync(conn, tx, "DELETE FROM dbo.VoucherSanPham; DELETE FROM dbo.Voucher;", ct);
        const string vSql = @"
            INSERT INTO dbo.Voucher
                (Code, Title, DiscountType, DiscountValue, MinOrderAmount, ExpiryDate, Status, StartDate, MaxDiscount, UsageLimit, PerAccountLimit, IsPublic, Description, Benefits)
            VALUES
                (@Code, @Title, @DiscountType, @DiscountValue, @MinOrderAmount, @ExpiryDate, @Status, @StartDate, @MaxDiscount, @UsageLimit, @PerAccountLimit, @IsPublic, @Description, @Benefits);";
        const string pSql = @"INSERT INTO dbo.VoucherSanPham (Code, ProductId) VALUES (@Code, @ProductId);";

        int count = 0;
        foreach (var v in doc.Root?.Elements("Voucher") ?? Enumerable.Empty<XElement>())
        {
            var code = (string?)v.Attribute("code") ?? "";
            await using (var cmd = new SqlCommand(vSql, conn, tx))
            {
                cmd.Parameters.AddWithValue("@Code", code);
                cmd.Parameters.AddWithValue("@Title", v.Element("Title")?.Value ?? "");
                cmd.Parameters.AddWithValue("@DiscountType", v.Element("DiscountType")?.Value ?? "FixedAmount");
                cmd.Parameters.AddWithValue("@DiscountValue", ParseDec(v.Element("DiscountValue")?.Value));
                cmd.Parameters.AddWithValue("@MinOrderAmount", ParseDec(v.Element("MinOrderAmount")?.Value));
                cmd.Parameters.AddWithValue("@ExpiryDate", v.Element("ExpiryDate")?.Value ?? "");
                cmd.Parameters.AddWithValue("@Status", v.Element("Status")?.Value ?? "unused");
                cmd.Parameters.AddWithValue("@StartDate", DbStrOrNull(v.Element("StartDate")?.Value));
                cmd.Parameters.AddWithValue("@MaxDiscount", string.IsNullOrWhiteSpace(v.Element("MaxDiscount")?.Value) ? DBNull.Value : ParseDec(v.Element("MaxDiscount")?.Value));
                cmd.Parameters.AddWithValue("@UsageLimit", string.IsNullOrWhiteSpace(v.Element("UsageLimit")?.Value) ? DBNull.Value : ParseInt(v.Element("UsageLimit")?.Value));
                cmd.Parameters.AddWithValue("@PerAccountLimit", string.IsNullOrWhiteSpace(v.Element("PerAccountLimit")?.Value) ? DBNull.Value : ParseInt(v.Element("PerAccountLimit")?.Value));
                var pub = v.Element("Public")?.Value;
                cmd.Parameters.AddWithValue("@IsPublic", string.IsNullOrWhiteSpace(pub) ? DBNull.Value : (bool.TryParse(pub, out var b) && b));
                cmd.Parameters.AddWithValue("@Description", DbStrOrNull(v.Element("Description")?.Value));
                cmd.Parameters.AddWithValue("@Benefits", DbStrOrNull(v.Element("Benefits")?.Value));
                await cmd.ExecuteNonQueryAsync(ct);
            }

            foreach (var idEl in v.Element("ProductIds")?.Elements("Id") ?? Enumerable.Empty<XElement>())
            {
                if (string.IsNullOrWhiteSpace(idEl.Value)) continue;
                await using var cmd = new SqlCommand(pSql, conn, tx);
                cmd.Parameters.AddWithValue("@Code", code);
                cmd.Parameters.AddWithValue("@ProductId", idEl.Value.Trim());
                await cmd.ExecuteNonQueryAsync(ct);
            }
            count++;
        }
        return count;
    }

    private static async Task<int> PushAdsLiveAsync(SqlConnection conn, SqlTransaction tx, XDocument doc, CancellationToken ct)
    {
        await ExecuteNonQueryAsync(conn, tx, "DELETE FROM dbo.QuangCao;", ct);
        const string sql = @"
            INSERT INTO dbo.QuangCao (MaQC, TieuDe, MoTa, HinhAnh, ThuTu, ThoiGianChuyenGiay, DangHienThi, PromotionCode)
            VALUES (@MaQC, @TieuDe, @MoTa, @HinhAnh, @ThuTu, @ThoiGianChuyenGiay, @DangHienThi, @PromotionCode);";
        int count = 0;
        foreach (var el in doc.Root?.Elements("QuangCao") ?? Enumerable.Empty<XElement>())
        {
            await using var cmd = new SqlCommand(sql, conn, tx);
            cmd.Parameters.AddWithValue("@MaQC", el.Element("MaQC")?.Value ?? "");
            cmd.Parameters.AddWithValue("@TieuDe", el.Element("TieuDe")?.Value ?? "");
            cmd.Parameters.AddWithValue("@MoTa", el.Element("MoTa")?.Value ?? "");
            cmd.Parameters.AddWithValue("@HinhAnh", el.Element("HinhAnh")?.Value ?? "");
            cmd.Parameters.AddWithValue("@ThuTu", ParseInt(el.Element("ThuTu")?.Value, 1));
            cmd.Parameters.AddWithValue("@ThoiGianChuyenGiay", Math.Max(1, ParseInt(el.Element("ThoiGianChuyenGiay")?.Value, 6)));
            cmd.Parameters.AddWithValue("@DangHienThi", bool.TryParse(el.Element("DangHienThi")?.Value, out var d) && d);
            cmd.Parameters.AddWithValue("@PromotionCode", DbStrOrNull(el.Element("PromotionCode")?.Value));
            await cmd.ExecuteNonQueryAsync(ct);
            count++;
        }
        return count;
    }

    private static async Task<int> PushNewsLiveAsync(SqlConnection conn, SqlTransaction tx, XDocument doc, CancellationToken ct)
    {
        await ExecuteNonQueryAsync(conn, tx, "DELETE FROM dbo.TinTuc;", ct);
        const string sql = @"
            INSERT INTO dbo.TinTuc (MaTT, TieuDe, TomTat, NoiDung, HinhAnh, NgayDang, DanhMuc, TacGia, LienKetGoc, LuotXem, NoiBat)
            VALUES (@MaTT, @TieuDe, @TomTat, @NoiDung, @HinhAnh, @NgayDang, @DanhMuc, @TacGia, @LienKetGoc, @LuotXem, @NoiBat);";
        int count = 0;
        foreach (var el in doc.Root?.Elements("TinTuc") ?? Enumerable.Empty<XElement>())
        {
            await using var cmd = new SqlCommand(sql, conn, tx);
            cmd.Parameters.AddWithValue("@MaTT", el.Element("MaTT")?.Value ?? "");
            cmd.Parameters.AddWithValue("@TieuDe", el.Element("TieuDe")?.Value ?? "");
            cmd.Parameters.AddWithValue("@TomTat", el.Element("TomTat")?.Value ?? "");
            cmd.Parameters.AddWithValue("@NoiDung", el.Element("NoiDung")?.Value ?? "");
            cmd.Parameters.AddWithValue("@HinhAnh", el.Element("HinhAnh")?.Value ?? "");
            cmd.Parameters.AddWithValue("@NgayDang", el.Element("NgayDang")?.Value ?? "");
            cmd.Parameters.AddWithValue("@DanhMuc", el.Element("DanhMuc")?.Value ?? "");
            cmd.Parameters.AddWithValue("@TacGia", el.Element("TacGia")?.Value ?? "");
            cmd.Parameters.AddWithValue("@LienKetGoc", DbStrOrNull(el.Element("LienKetGoc")?.Value));
            cmd.Parameters.AddWithValue("@LuotXem", ParseInt(el.Element("LuotXem")?.Value));
            cmd.Parameters.AddWithValue("@NoiBat", bool.TryParse(el.Element("NoiBat")?.Value, out var nb) && nb);
            await cmd.ExecuteNonQueryAsync(ct);
            count++;
        }
        return count;
    }

    private static async Task<int> PushAccountsProjectionLiveAsync(SqlConnection conn, SqlTransaction tx, XDocument doc, CancellationToken ct)
    {
        await ExecuteNonQueryAsync(conn, tx, "DELETE FROM dbo.KhachHang;", ct);
        const string sql = @"
            INSERT INTO dbo.KhachHang (AccountId, Username, FullName, Email, Phone, Address, Role, CreatedAt)
            VALUES (@AccountId, @Username, @FullName, @Email, @Phone, @Address, @Role, @CreatedAt);";
        int count = 0;
        foreach (var el in doc.Root?.Elements("Account") ?? Enumerable.Empty<XElement>())
        {
            await using var cmd = new SqlCommand(sql, conn, tx);
            cmd.Parameters.AddWithValue("@AccountId", (string?)el.Attribute("id") ?? "");
            cmd.Parameters.AddWithValue("@Username", el.Element("Username")?.Value ?? "");
            cmd.Parameters.AddWithValue("@FullName", el.Element("FullName")?.Value ?? "");
            cmd.Parameters.AddWithValue("@Email", el.Element("Email")?.Value ?? "");
            cmd.Parameters.AddWithValue("@Phone", el.Element("Phone")?.Value ?? "");
            cmd.Parameters.AddWithValue("@Address", el.Element("Address")?.Value ?? "");
            cmd.Parameters.AddWithValue("@Role", el.Element("Role")?.Value ?? "User");
            cmd.Parameters.AddWithValue("@CreatedAt", el.Element("CreatedAt")?.Value ?? "");
            await cmd.ExecuteNonQueryAsync(ct);
            count++;
        }
        return count;
    }

    private static async Task ExecuteNonQueryAsync(SqlConnection conn, SqlTransaction tx, string sql, CancellationToken ct)
    {
        await using var cmd = new SqlCommand(sql, conn, tx);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static string GetForXmlPathQuery(string key) => key switch
    {
        "products" => @"
            SELECT CAST((
                SELECT
                    MaSP, TenSP, MaHang, TenHang,
                    CAST(GiaBan AS DECIMAL(18, 0)) AS GiaBan,
                    SoLuongTon,
                    ManHinh AS [ThongSoKyThuat/ManHinh],
                    RAM AS [ThongSoKyThuat/RAM],
                    BoNhoTrong AS [ThongSoKyThuat/BoNhoTrong],
                    Pin AS [ThongSoKyThuat/Pin],
                    Chip AS [ThongSoKyThuat/Chip],
                    HinhAnh,
                    MoTa
                FROM dbo.DienThoai
                ORDER BY MaSP
                FOR XML PATH('DienThoai'), ROOT('DanhSachDienThoai'), TYPE
            ) AS NVARCHAR(MAX));",

        "invoices" => @"
            SELECT CAST((
                SELECT
                    h.MaHD, h.NgayLap,
                    h.TenKH AS [KhachHang/TenKH],
                    h.SoDienThoai AS [KhachHang/SoDienThoai],
                    h.DiaChi AS [KhachHang/DiaChi],
                    h.NhanVien,
                    (
                        SELECT
                            c.MaSP, c.TenSP, c.SoLuong,
                            CAST(c.DonGia AS DECIMAL(18, 0)) AS DonGia,
                            CAST(c.ThanhTien AS DECIMAL(18, 0)) AS ThanhTien,
                            (
                                SELECT m.Code AS [Code]
                                FROM dbo.ChiTietHoaDon_MaMay m
                                WHERE m.ChiTietId = c.Id
                                ORDER BY m.Id
                                FOR XML PATH(''), TYPE
                            ) AS UnitCodes
                        FROM dbo.ChiTietHoaDon c
                        WHERE c.MaHD = h.MaHD
                        ORDER BY c.Id
                        FOR XML PATH('ChiTiet'), TYPE
                    ) AS ChiTietHoaDon,
                    CAST(h.TongTien AS DECIMAL(18, 0)) AS TongTien,
                    h.GhiChu,
                    h.CheckoutToken,
                    h.PaymentMethod
                FROM dbo.HoaDon h
                ORDER BY h.MaHD
                FOR XML PATH('HoaDon'), ROOT('DanhSachHoaDon'), TYPE
            ) AS NVARCHAR(MAX));",

        "orders" => @"
            SELECT CAST((
                SELECT
                    o.OrderId AS [@id],
                    o.AccountId AS [@accountId],
                    o.CheckoutToken AS [@checkoutToken],
                    o.CreatedAt AS [@createdAt],
                    o.CustomerName,
                    o.Phone,
                    o.Address,
                    o.Note,
                    o.Status,
                    (
                        SELECT
                            i.ProductId AS [@productId],
                            i.Name,
                            i.Image,
                            i.Options,
                            CAST(i.UnitPrice AS DECIMAL(18, 0)) AS UnitPrice,
                            i.Quantity,
                            CAST(i.DiscountAmount AS DECIMAL(18, 0)) AS DiscountAmount
                        FROM dbo.ChiTietDonHangOnline i
                        WHERE i.OrderId = o.OrderId
                        ORDER BY i.Id
                        FOR XML PATH('Item'), TYPE
                    ) AS Items,
                    o.VoucherCode,
                    o.VoucherTitle,
                    (
                        SELECT
                            e.Status AS [@status],
                            e.EventAt AS [@at]
                        FROM dbo.LichSuDonHang e
                        WHERE e.OrderId = o.OrderId
                        ORDER BY e.Id
                        FOR XML PATH('Event'), TYPE
                    ) AS History,
                    TRY_CAST(o.PaymentXml AS XML)
                FROM dbo.DonHangOnline o
                ORDER BY o.CreatedAt DESC, o.OrderId
                FOR XML PATH('Order'), ROOT('Orders'), TYPE
            ) AS NVARCHAR(MAX));",

        "vouchers" => @"
            SELECT CAST((
                SELECT
                    v.Code AS [@code],
                    v.Title,
                    v.DiscountType,
                    CAST(v.DiscountValue AS DECIMAL(18, 0)) AS DiscountValue,
                    CAST(v.MinOrderAmount AS DECIMAL(18, 0)) AS MinOrderAmount,
                    v.ExpiryDate,
                    v.Status,
                    v.StartDate,
                    CAST(v.MaxDiscount AS DECIMAL(18, 0)) AS MaxDiscount,
                    v.UsageLimit,
                    v.PerAccountLimit,
                    CASE WHEN v.IsPublic = 1 THEN 'true' WHEN v.IsPublic = 0 THEN 'false' END AS [Public],
                    v.Description,
                    v.Benefits,
                    (
                        SELECT p.ProductId AS [Id]
                        FROM dbo.VoucherSanPham p
                        WHERE p.Code = v.Code
                        ORDER BY p.ProductId
                        FOR XML PATH(''), TYPE
                    ) AS ProductIds
                FROM dbo.Voucher v
                ORDER BY v.Code
                FOR XML PATH('Voucher'), ROOT('Vouchers'), TYPE
            ) AS NVARCHAR(MAX));",

        "ads" => @"
            SELECT CAST((
                SELECT
                    MaQC, TieuDe, MoTa, HinhAnh, ThuTu, ThoiGianChuyenGiay,
                    CASE WHEN DangHienThi = 1 THEN 'true' ELSE 'false' END AS DangHienThi,
                    PromotionCode
                FROM dbo.QuangCao
                ORDER BY ThuTu, MaQC
                FOR XML PATH('QuangCao'), ROOT('DanhSachQuangCao'), TYPE
            ) AS NVARCHAR(MAX));",

        "news" => @"
            SELECT CAST((
                SELECT
                    MaTT, TieuDe, TomTat, NoiDung, HinhAnh, NgayDang, DanhMuc, TacGia, LienKetGoc, LuotXem,
                    CASE WHEN NoiBat = 1 THEN 'true' ELSE 'false' END AS NoiBat
                FROM dbo.TinTuc
                ORDER BY MaTT
                FOR XML PATH('TinTuc'), ROOT('DanhSachTinTuc'), TYPE
            ) AS NVARCHAR(MAX));",

        _ => throw new InvalidOperationException("Bộ dữ liệu không được hỗ trợ.")
    };

    private static string GetTableDdl(string key) => key switch
    {
        "products" => @"
IF OBJECT_ID(N'dbo.DienThoai', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.DienThoai (
        MaSP NVARCHAR(64) PRIMARY KEY,
        TenSP NVARCHAR(250) NOT NULL,
        MaHang NVARCHAR(32) NOT NULL,
        TenHang NVARCHAR(100) NOT NULL,
        GiaBan DECIMAL(18, 0) NOT NULL,
        SoLuongTon INT NOT NULL,
        ManHinh NVARCHAR(250) NOT NULL,
        RAM NVARCHAR(50) NOT NULL,
        BoNhoTrong NVARCHAR(50) NOT NULL,
        Pin NVARCHAR(100) NOT NULL,
        Chip NVARCHAR(200) NOT NULL,
        HinhAnh NVARCHAR(500) NOT NULL,
        MoTa NVARCHAR(MAX) NULL
    );
END;",
        "invoices" => @"
IF OBJECT_ID(N'dbo.HoaDon', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.HoaDon (
        MaHD NVARCHAR(64) PRIMARY KEY,
        NgayLap NVARCHAR(40) NOT NULL,
        TenKH NVARCHAR(150) NOT NULL,
        SoDienThoai NVARCHAR(20) NOT NULL,
        DiaChi NVARCHAR(300) NOT NULL,
        NhanVien NVARCHAR(150) NOT NULL,
        TongTien DECIMAL(18, 0) NOT NULL,
        GhiChu NVARCHAR(500) NULL,
        CheckoutToken NVARCHAR(100) NULL,
        PaymentMethod NVARCHAR(40) NULL
    );
END;
IF COL_LENGTH(N'dbo.HoaDon', N'CheckoutToken') IS NULL
    ALTER TABLE dbo.HoaDon ADD CheckoutToken NVARCHAR(100) NULL;
IF OBJECT_ID(N'dbo.ChiTietHoaDon', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.ChiTietHoaDon (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        MaHD NVARCHAR(64) NOT NULL FOREIGN KEY REFERENCES dbo.HoaDon(MaHD) ON DELETE CASCADE,
        MaSP NVARCHAR(64) NOT NULL,
        TenSP NVARCHAR(250) NOT NULL,
        SoLuong INT NOT NULL,
        DonGia DECIMAL(18, 0) NOT NULL,
        ThanhTien DECIMAL(18, 0) NOT NULL
    );
END;
IF OBJECT_ID(N'dbo.ChiTietHoaDon_MaMay', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.ChiTietHoaDon_MaMay (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        ChiTietId INT NOT NULL FOREIGN KEY REFERENCES dbo.ChiTietHoaDon(Id) ON DELETE CASCADE,
        Code NVARCHAR(80) NOT NULL
    );
END;",
        "orders" => @"
IF OBJECT_ID(N'dbo.DonHangOnline', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.DonHangOnline (
        OrderId NVARCHAR(64) PRIMARY KEY,
        AccountId NVARCHAR(64) NOT NULL,
        CheckoutToken NVARCHAR(100) NULL,
        CreatedAt NVARCHAR(50) NOT NULL,
        CustomerName NVARCHAR(150) NOT NULL,
        Phone NVARCHAR(30) NOT NULL,
        Address NVARCHAR(400) NOT NULL,
        Note NVARCHAR(500) NULL,
        Status NVARCHAR(32) NOT NULL,
        VoucherCode NVARCHAR(64) NULL,
        VoucherTitle NVARCHAR(250) NULL,
        PaymentXml NVARCHAR(MAX) NULL
    );
END;
IF OBJECT_ID(N'dbo.ChiTietDonHangOnline', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.ChiTietDonHangOnline (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        OrderId NVARCHAR(64) NOT NULL FOREIGN KEY REFERENCES dbo.DonHangOnline(OrderId) ON DELETE CASCADE,
        ProductId NVARCHAR(64) NOT NULL,
        Name NVARCHAR(250) NOT NULL,
        Image NVARCHAR(500) NULL,
        Options NVARCHAR(300) NULL,
        UnitPrice DECIMAL(18, 0) NOT NULL,
        Quantity INT NOT NULL,
        DiscountAmount DECIMAL(18, 0) NULL
    );
END;
IF OBJECT_ID(N'dbo.LichSuDonHang', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.LichSuDonHang (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        OrderId NVARCHAR(64) NOT NULL FOREIGN KEY REFERENCES dbo.DonHangOnline(OrderId) ON DELETE CASCADE,
        Status NVARCHAR(32) NOT NULL,
        EventAt NVARCHAR(50) NOT NULL
    );
END;",
        "vouchers" => @"
IF OBJECT_ID(N'dbo.Voucher', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Voucher (
        Code NVARCHAR(32) PRIMARY KEY,
        Title NVARCHAR(250) NOT NULL,
        DiscountType NVARCHAR(32) NOT NULL,
        DiscountValue DECIMAL(18, 0) NOT NULL,
        MinOrderAmount DECIMAL(18, 0) NOT NULL,
        ExpiryDate NVARCHAR(20) NOT NULL,
        Status NVARCHAR(20) NOT NULL,
        StartDate NVARCHAR(20) NULL,
        MaxDiscount DECIMAL(18, 0) NULL,
        UsageLimit INT NULL,
        PerAccountLimit INT NULL,
        IsPublic BIT NULL,
        Description NVARCHAR(500) NULL,
        Benefits NVARCHAR(1000) NULL
    );
END;
IF OBJECT_ID(N'dbo.VoucherSanPham', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.VoucherSanPham (
        Code NVARCHAR(32) NOT NULL FOREIGN KEY REFERENCES dbo.Voucher(Code) ON DELETE CASCADE,
        ProductId NVARCHAR(64) NOT NULL,
        CONSTRAINT PK_VoucherSanPham PRIMARY KEY (Code, ProductId)
    );
END;",
        "ads" => @"
IF OBJECT_ID(N'dbo.QuangCao', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.QuangCao (
        MaQC NVARCHAR(64) PRIMARY KEY,
        TieuDe NVARCHAR(250) NOT NULL,
        MoTa NVARCHAR(600) NOT NULL,
        HinhAnh NVARCHAR(500) NOT NULL,
        ThuTu INT NOT NULL,
        ThoiGianChuyenGiay INT NOT NULL,
        DangHienThi BIT NOT NULL,
        PromotionCode NVARCHAR(64) NULL
    );
END;",
        "news" => @"
IF OBJECT_ID(N'dbo.TinTuc', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.TinTuc (
        MaTT NVARCHAR(16) PRIMARY KEY,
        TieuDe NVARCHAR(250) NOT NULL,
        TomTat NVARCHAR(600) NOT NULL,
        NoiDung NVARCHAR(MAX) NOT NULL,
        HinhAnh NVARCHAR(500) NOT NULL,
        NgayDang NVARCHAR(40) NOT NULL,
        DanhMuc NVARCHAR(100) NOT NULL,
        TacGia NVARCHAR(120) NOT NULL,
        LienKetGoc NVARCHAR(500) NULL,
        LuotXem INT NOT NULL,
        NoiBat BIT NOT NULL
    );
END;",
        _ => ""
    };

    private const string AccountsProjectionDdl = @"
IF OBJECT_ID(N'dbo.KhachHang', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.KhachHang (
        AccountId NVARCHAR(64) PRIMARY KEY,
        Username NVARCHAR(64) NOT NULL,
        FullName NVARCHAR(150) NOT NULL,
        Email NVARCHAR(150) NOT NULL,
        Phone NVARCHAR(30) NOT NULL,
        Address NVARCHAR(300) NOT NULL,
        Role NVARCHAR(20) NOT NULL,
        CreatedAt NVARCHAR(50) NOT NULL
    );
END;";

    private static (string Key, string Name, string XmlFile, string XsdFile, string Tables)? ResolveDataset(string key)
    {
        foreach (var item in Datasets)
        {
            if (string.Equals(item.Key, key, StringComparison.OrdinalIgnoreCase)) return item;
        }
        return null;
    }

    // ==================== XML -> T-SQL SCRIPT GENERATORS ====================

    private static (string Sql, int Count) BuildProductsSql(XDocument doc)
    {
        var sb = new StringBuilder();
        sb.AppendLine("-- =============================================================");
        sb.AppendLine("-- CHUYEN DOI XML -> SQL SERVER (T-SQL) | BANG: dbo.DienThoai");
        sb.AppendLine($"-- Thoi diem tao: {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}");
        sb.AppendLine("-- =============================================================");
        sb.AppendLine(GetTableDdl("products").Trim());
        sb.AppendLine("GO");
        sb.AppendLine("DELETE FROM dbo.DienThoai;");
        sb.AppendLine();

        int count = 0;
        foreach (var el in doc.Root?.Elements("DienThoai") ?? Enumerable.Empty<XElement>())
        {
            var ts = el.Element("ThongSoKyThuat");
            sb.Append("INSERT INTO dbo.DienThoai (MaSP, TenSP, MaHang, TenHang, GiaBan, SoLuongTon, ManHinh, RAM, BoNhoTrong, Pin, Chip, HinhAnh, MoTa) VALUES (");
            sb.Append(SqlStr(el.Element("MaSP")?.Value)).Append(", ");
            sb.Append(SqlStr(el.Element("TenSP")?.Value)).Append(", ");
            sb.Append(SqlStr(el.Element("MaHang")?.Value)).Append(", ");
            sb.Append(SqlStr(el.Element("TenHang")?.Value)).Append(", ");
            sb.Append(SqlNum(el.Element("GiaBan")?.Value)).Append(", ");
            sb.Append(SqlInt(el.Element("SoLuongTon")?.Value)).Append(", ");
            sb.Append(SqlStr(ts?.Element("ManHinh")?.Value)).Append(", ");
            sb.Append(SqlStr(ts?.Element("RAM")?.Value)).Append(", ");
            sb.Append(SqlStr(ts?.Element("BoNhoTrong")?.Value)).Append(", ");
            sb.Append(SqlStr(ts?.Element("Pin")?.Value)).Append(", ");
            sb.Append(SqlStr(ts?.Element("Chip")?.Value)).Append(", ");
            sb.Append(SqlStr(el.Element("HinhAnh")?.Value)).Append(", ");
            sb.Append(SqlStrOrNull(el.Element("MoTa")?.Value)).AppendLine(");");
            count++;
        }

        sb.AppendLine("GO");
        sb.AppendLine("-- Mau truy van SQL Server xuat nguoc bang dbo.DienThoai ra XML (FOR XML PATH):");
        sb.AppendLine("/*");
        sb.AppendLine(GetForXmlPathQuery("products").Trim());
        sb.AppendLine("*/");
        return (sb.ToString(), count);
    }

    private static (string Sql, int Count) BuildInvoicesSql(XDocument doc)
    {
        var sb = new StringBuilder();
        sb.AppendLine("-- =============================================================================");
        sb.AppendLine("-- CHUYEN DOI XML -> SQL SERVER (T-SQL) | BANG QUAN HE 1-N: HoaDon & ChiTietHoaDon");
        sb.AppendLine($"-- Thoi diem tao: {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}");
        sb.AppendLine("-- =============================================================================");
        sb.AppendLine(GetTableDdl("invoices").Trim());
        sb.AppendLine("GO");
        sb.AppendLine("DELETE FROM dbo.ChiTietHoaDon_MaMay;");
        sb.AppendLine("DELETE FROM dbo.ChiTietHoaDon;");
        sb.AppendLine("DELETE FROM dbo.HoaDon;");
        sb.AppendLine();

        int count = 0;
        foreach (var hd in doc.Root?.Elements("HoaDon") ?? Enumerable.Empty<XElement>())
        {
            var maHd = hd.Element("MaHD")?.Value ?? "";
            var kh = hd.Element("KhachHang");
            sb.Append("INSERT INTO dbo.HoaDon (MaHD, NgayLap, TenKH, SoDienThoai, DiaChi, NhanVien, TongTien, GhiChu, CheckoutToken, PaymentMethod) VALUES (");
            sb.Append(SqlStr(maHd)).Append(", ");
            sb.Append(SqlStr(hd.Element("NgayLap")?.Value)).Append(", ");
            sb.Append(SqlStr(kh?.Element("TenKH")?.Value)).Append(", ");
            sb.Append(SqlStr(kh?.Element("SoDienThoai")?.Value)).Append(", ");
            sb.Append(SqlStr(kh?.Element("DiaChi")?.Value)).Append(", ");
            sb.Append(SqlStr(hd.Element("NhanVien")?.Value)).Append(", ");
            sb.Append(SqlNum(hd.Element("TongTien")?.Value)).Append(", ");
            sb.Append(SqlStrOrNull(hd.Element("GhiChu")?.Value)).Append(", ");
            sb.Append(SqlStrOrNull(hd.Element("CheckoutToken")?.Value)).Append(", ");
            sb.Append(SqlStrOrNull(hd.Element("PaymentMethod")?.Value)).AppendLine(");");

            foreach (var ct in hd.Element("ChiTietHoaDon")?.Elements("ChiTiet") ?? Enumerable.Empty<XElement>())
            {
                sb.Append("INSERT INTO dbo.ChiTietHoaDon (MaHD, MaSP, TenSP, SoLuong, DonGia, ThanhTien) VALUES (");
                sb.Append(SqlStr(maHd)).Append(", ");
                sb.Append(SqlStr(ct.Element("MaSP")?.Value)).Append(", ");
                sb.Append(SqlStr(ct.Element("TenSP")?.Value)).Append(", ");
                sb.Append(SqlInt(ct.Element("SoLuong")?.Value)).Append(", ");
                sb.Append(SqlNum(ct.Element("DonGia")?.Value)).Append(", ");
                sb.Append(SqlNum(ct.Element("ThanhTien")?.Value)).AppendLine(");");
            }
            count++;
        }

        sb.AppendLine("GO");
        sb.AppendLine("-- Mau truy van SQL Server xuat nguoc HoaDon + ChiTietHoaDon ra XML long nhau:");
        sb.AppendLine("/*");
        sb.AppendLine(GetForXmlPathQuery("invoices").Trim());
        sb.AppendLine("*/");
        return (sb.ToString(), count);
    }

    private static (string Sql, int Count) BuildOrdersSql(XDocument doc)
    {
        var sb = new StringBuilder();
        sb.AppendLine("-- =============================================================================");
        sb.AppendLine("-- CHUYEN DOI XML -> SQL SERVER (T-SQL) | BANG QUAN HE 1-N: DonHangOnline");
        sb.AppendLine($"-- Thoi diem tao: {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}");
        sb.AppendLine("-- =============================================================================");
        sb.AppendLine(GetTableDdl("orders").Trim());
        sb.AppendLine("GO");
        sb.AppendLine("DELETE FROM dbo.LichSuDonHang;");
        sb.AppendLine("DELETE FROM dbo.ChiTietDonHangOnline;");
        sb.AppendLine("DELETE FROM dbo.DonHangOnline;");
        sb.AppendLine();

        int count = 0;
        foreach (var o in doc.Root?.Elements("Order") ?? Enumerable.Empty<XElement>())
        {
            var id = (string?)o.Attribute("id") ?? "";
            var payEl = o.Element("Payment");
            sb.Append("INSERT INTO dbo.DonHangOnline (OrderId, AccountId, CheckoutToken, CreatedAt, CustomerName, Phone, Address, Note, Status, VoucherCode, VoucherTitle, PaymentXml) VALUES (");
            sb.Append(SqlStr(id)).Append(", ");
            sb.Append(SqlStr((string?)o.Attribute("accountId"))).Append(", ");
            sb.Append(SqlStrOrNull((string?)o.Attribute("checkoutToken"))).Append(", ");
            sb.Append(SqlStr((string?)o.Attribute("createdAt"))).Append(", ");
            sb.Append(SqlStr(o.Element("CustomerName")?.Value)).Append(", ");
            sb.Append(SqlStr(o.Element("Phone")?.Value)).Append(", ");
            sb.Append(SqlStr(o.Element("Address")?.Value)).Append(", ");
            sb.Append(SqlStrOrNull(o.Element("Note")?.Value)).Append(", ");
            sb.Append(SqlStr(o.Element("Status")?.Value)).Append(", ");
            sb.Append(SqlStrOrNull(o.Element("VoucherCode")?.Value)).Append(", ");
            sb.Append(SqlStrOrNull(o.Element("VoucherTitle")?.Value)).Append(", ");
            sb.Append(payEl == null ? "NULL" : SqlStr(payEl.ToString(SaveOptions.DisableFormatting))).AppendLine(");");

            foreach (var it in o.Element("Items")?.Elements("Item") ?? Enumerable.Empty<XElement>())
            {
                sb.Append("INSERT INTO dbo.ChiTietDonHangOnline (OrderId, ProductId, Name, Image, Options, UnitPrice, Quantity, DiscountAmount) VALUES (");
                sb.Append(SqlStr(id)).Append(", ");
                sb.Append(SqlStr((string?)it.Attribute("productId"))).Append(", ");
                sb.Append(SqlStr(it.Element("Name")?.Value)).Append(", ");
                sb.Append(SqlStrOrNull(it.Element("Image")?.Value)).Append(", ");
                sb.Append(SqlStrOrNull(it.Element("Options")?.Value)).Append(", ");
                sb.Append(SqlNum(it.Element("UnitPrice")?.Value)).Append(", ");
                sb.Append(SqlInt(it.Element("Quantity")?.Value)).Append(", ");
                sb.Append(SqlNumOrNull(it.Element("DiscountAmount")?.Value)).AppendLine(");");
            }

            foreach (var ev in o.Element("History")?.Elements("Event") ?? Enumerable.Empty<XElement>())
            {
                sb.Append("INSERT INTO dbo.LichSuDonHang (OrderId, Status, EventAt) VALUES (");
                sb.Append(SqlStr(id)).Append(", ");
                sb.Append(SqlStr((string?)ev.Attribute("status"))).Append(", ");
                sb.Append(SqlStr((string?)ev.Attribute("at"))).AppendLine(");");
            }
            count++;
        }

        sb.AppendLine("GO");
        sb.AppendLine("-- Mau truy van SQL Server xuat nguoc DonHangOnline ra XML (FOR XML PATH):");
        sb.AppendLine("/*");
        sb.AppendLine(GetForXmlPathQuery("orders").Trim());
        sb.AppendLine("*/");
        return (sb.ToString(), count);
    }

    private static (string Sql, int Count) BuildVouchersSql(XDocument doc)
    {
        var sb = new StringBuilder();
        sb.AppendLine("-- =============================================================");
        sb.AppendLine("-- CHUYEN DOI XML -> SQL SERVER (T-SQL) | BANG: Voucher & VoucherSanPham");
        sb.AppendLine($"-- Thoi diem tao: {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}");
        sb.AppendLine("-- =============================================================");
        sb.AppendLine(GetTableDdl("vouchers").Trim());
        sb.AppendLine("GO");
        sb.AppendLine("DELETE FROM dbo.VoucherSanPham;");
        sb.AppendLine("DELETE FROM dbo.Voucher;");
        sb.AppendLine();

        int count = 0;
        foreach (var v in doc.Root?.Elements("Voucher") ?? Enumerable.Empty<XElement>())
        {
            var code = (string?)v.Attribute("code") ?? "";
            var pub = v.Element("Public")?.Value;
            var pubSql = string.IsNullOrWhiteSpace(pub) ? "NULL" : (bool.TryParse(pub, out var b) && b ? "1" : "0");
            sb.Append("INSERT INTO dbo.Voucher (Code, Title, DiscountType, DiscountValue, MinOrderAmount, ExpiryDate, Status, StartDate, MaxDiscount, UsageLimit, PerAccountLimit, IsPublic, Description, Benefits) VALUES (");
            sb.Append(SqlStr(code)).Append(", ");
            sb.Append(SqlStr(v.Element("Title")?.Value)).Append(", ");
            sb.Append(SqlStr(v.Element("DiscountType")?.Value)).Append(", ");
            sb.Append(SqlNum(v.Element("DiscountValue")?.Value)).Append(", ");
            sb.Append(SqlNum(v.Element("MinOrderAmount")?.Value)).Append(", ");
            sb.Append(SqlStr(v.Element("ExpiryDate")?.Value)).Append(", ");
            sb.Append(SqlStr(v.Element("Status")?.Value)).Append(", ");
            sb.Append(SqlStrOrNull(v.Element("StartDate")?.Value)).Append(", ");
            sb.Append(SqlNumOrNull(v.Element("MaxDiscount")?.Value)).Append(", ");
            sb.Append(SqlIntOrNull(v.Element("UsageLimit")?.Value)).Append(", ");
            sb.Append(SqlIntOrNull(v.Element("PerAccountLimit")?.Value)).Append(", ");
            sb.Append(pubSql).Append(", ");
            sb.Append(SqlStrOrNull(v.Element("Description")?.Value)).Append(", ");
            sb.Append(SqlStrOrNull(v.Element("Benefits")?.Value)).AppendLine(");");

            foreach (var idEl in v.Element("ProductIds")?.Elements("Id") ?? Enumerable.Empty<XElement>())
            {
                if (string.IsNullOrWhiteSpace(idEl.Value)) continue;
                sb.Append("INSERT INTO dbo.VoucherSanPham (Code, ProductId) VALUES (");
                sb.Append(SqlStr(code)).Append(", ");
                sb.Append(SqlStr(idEl.Value.Trim())).AppendLine(");");
            }
            count++;
        }

        sb.AppendLine("GO");
        sb.AppendLine("-- Mau truy van SQL Server xuat nguoc Voucher ra XML (FOR XML PATH):");
        sb.AppendLine("/*");
        sb.AppendLine(GetForXmlPathQuery("vouchers").Trim());
        sb.AppendLine("*/");
        return (sb.ToString(), count);
    }

    private static (string Sql, int Count) BuildAdsSql(XDocument doc)
    {
        var sb = new StringBuilder();
        sb.AppendLine("-- =============================================================");
        sb.AppendLine("-- CHUYEN DOI XML -> SQL SERVER (T-SQL) | BANG: dbo.QuangCao");
        sb.AppendLine($"-- Thoi diem tao: {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}");
        sb.AppendLine("-- =============================================================");
        sb.AppendLine(GetTableDdl("ads").Trim());
        sb.AppendLine("GO");
        sb.AppendLine("DELETE FROM dbo.QuangCao;");
        sb.AppendLine();

        int count = 0;
        foreach (var el in doc.Root?.Elements("QuangCao") ?? Enumerable.Empty<XElement>())
        {
            bool visible = bool.TryParse(el.Element("DangHienThi")?.Value, out var d) && d;
            sb.Append("INSERT INTO dbo.QuangCao (MaQC, TieuDe, MoTa, HinhAnh, ThuTu, ThoiGianChuyenGiay, DangHienThi, PromotionCode) VALUES (");
            sb.Append(SqlStr(el.Element("MaQC")?.Value)).Append(", ");
            sb.Append(SqlStr(el.Element("TieuDe")?.Value)).Append(", ");
            sb.Append(SqlStr(el.Element("MoTa")?.Value)).Append(", ");
            sb.Append(SqlStr(el.Element("HinhAnh")?.Value)).Append(", ");
            sb.Append(SqlInt(el.Element("ThuTu")?.Value)).Append(", ");
            sb.Append(SqlInt(el.Element("ThoiGianChuyenGiay")?.Value)).Append(", ");
            sb.Append(visible ? "1" : "0").Append(", ");
            sb.Append(SqlStrOrNull(el.Element("PromotionCode")?.Value)).AppendLine(");");
            count++;
        }

        sb.AppendLine("GO");
        sb.AppendLine("-- Mau truy van SQL Server xuat nguoc dbo.QuangCao ra XML (FOR XML PATH):");
        sb.AppendLine("/*");
        sb.AppendLine(GetForXmlPathQuery("ads").Trim());
        sb.AppendLine("*/");
        return (sb.ToString(), count);
    }

    private static (string Sql, int Count) BuildNewsSql(XDocument doc)
    {
        var sb = new StringBuilder();
        sb.AppendLine("-- =============================================================");
        sb.AppendLine("-- CHUYEN DOI XML -> SQL SERVER (T-SQL) | BANG: dbo.TinTuc");
        sb.AppendLine($"-- Thoi diem tao: {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}");
        sb.AppendLine("-- =============================================================");
        sb.AppendLine(GetTableDdl("news").Trim());
        sb.AppendLine("GO");
        sb.AppendLine("DELETE FROM dbo.TinTuc;");
        sb.AppendLine();

        int count = 0;
        foreach (var el in doc.Root?.Elements("TinTuc") ?? Enumerable.Empty<XElement>())
        {
            bool featured = bool.TryParse(el.Element("NoiBat")?.Value, out var nb) && nb;
            sb.Append("INSERT INTO dbo.TinTuc (MaTT, TieuDe, TomTat, NoiDung, HinhAnh, NgayDang, DanhMuc, TacGia, LienKetGoc, LuotXem, NoiBat) VALUES (");
            sb.Append(SqlStr(el.Element("MaTT")?.Value)).Append(", ");
            sb.Append(SqlStr(el.Element("TieuDe")?.Value)).Append(", ");
            sb.Append(SqlStr(el.Element("TomTat")?.Value)).Append(", ");
            sb.Append(SqlStr(el.Element("NoiDung")?.Value)).Append(", ");
            sb.Append(SqlStr(el.Element("HinhAnh")?.Value)).Append(", ");
            sb.Append(SqlStr(el.Element("NgayDang")?.Value)).Append(", ");
            sb.Append(SqlStr(el.Element("DanhMuc")?.Value)).Append(", ");
            sb.Append(SqlStr(el.Element("TacGia")?.Value)).Append(", ");
            sb.Append(SqlStrOrNull(el.Element("LienKetGoc")?.Value)).Append(", ");
            sb.Append(SqlInt(el.Element("LuotXem")?.Value)).Append(", ");
            sb.Append(featured ? "1" : "0").AppendLine(");");
            count++;
        }

        sb.AppendLine("GO");
        sb.AppendLine("-- Mau truy van SQL Server xuat nguoc bang dbo.TinTuc ra XML (FOR XML PATH):");
        sb.AppendLine("/*");
        sb.AppendLine(GetForXmlPathQuery("news").Trim());
        sb.AppendLine("*/");
        return (sb.ToString(), count);
    }

    private static (string Sql, int Count) BuildAccountsProjectionSql(XDocument doc)
    {
        var sb = new StringBuilder();
        sb.AppendLine("-- =============================================================================");
        sb.AppendLine("-- BANG KHACH HANG / TAI KHOAN (Chi trich xuat thong tin lien he, khong gom PasswordHash)");
        sb.AppendLine("-- =============================================================================");
        sb.AppendLine(AccountsProjectionDdl.Trim());
        sb.AppendLine("GO");
        sb.AppendLine("DELETE FROM dbo.KhachHang;");
        sb.AppendLine();

        int count = 0;
        foreach (var el in doc.Root?.Elements("Account") ?? Enumerable.Empty<XElement>())
        {
            sb.Append("INSERT INTO dbo.KhachHang (AccountId, Username, FullName, Email, Phone, Address, Role, CreatedAt) VALUES (");
            sb.Append(SqlStr((string?)el.Attribute("id"))).Append(", ");
            sb.Append(SqlStr(el.Element("Username")?.Value)).Append(", ");
            sb.Append(SqlStr(el.Element("FullName")?.Value)).Append(", ");
            sb.Append(SqlStr(el.Element("Email")?.Value)).Append(", ");
            sb.Append(SqlStr(el.Element("Phone")?.Value)).Append(", ");
            sb.Append(SqlStr(el.Element("Address")?.Value)).Append(", ");
            sb.Append(SqlStr(el.Element("Role")?.Value)).Append(", ");
            sb.Append(SqlStr(el.Element("CreatedAt")?.Value)).AppendLine(");");
            count++;
        }
        sb.AppendLine("GO");
        return (sb.ToString(), count);
    }

    // ==================== T-SQL -> XML RECONSTRUCTORS ====================

    private static (XDocument Doc, int Count) BuildProductsXml(List<ParsedInsert> inserts)
    {
        var root = new XElement("DanhSachDienThoai");
        int count = 0;

        foreach (var row in inserts.Where(x => x.Table.Equals("DienThoai", StringComparison.OrdinalIgnoreCase)))
        {
            var el = new XElement("DienThoai",
                new XElement("MaSP", row.Get("MaSP")),
                new XElement("TenSP", row.Get("TenSP")),
                new XElement("MaHang", row.Get("MaHang")),
                new XElement("TenHang", row.Get("TenHang")),
                new XElement("GiaBan", row.Get("GiaBan", "0")),
                new XElement("SoLuongTon", row.Get("SoLuongTon", "0")),
                new XElement("ThongSoKyThuat",
                    new XElement("ManHinh", row.Get("ManHinh")),
                    new XElement("RAM", row.Get("RAM")),
                    new XElement("BoNhoTrong", row.Get("BoNhoTrong")),
                    new XElement("Pin", row.Get("Pin")),
                    new XElement("Chip", row.Get("Chip"))),
                new XElement("HinhAnh", row.Get("HinhAnh")));
            var moTa = row.Get("MoTa");
            if (!string.IsNullOrEmpty(moTa)) el.Add(new XElement("MoTa", moTa));
            root.Add(el);
            count++;
        }

        return (new XDocument(root), count);
    }

    private static (XDocument Doc, int Count) BuildInvoicesXml(List<ParsedInsert> inserts)
    {
        var root = new XElement("DanhSachHoaDon");
        var detailsByInvoice = inserts
            .Where(x => x.Table.Equals("ChiTietHoaDon", StringComparison.OrdinalIgnoreCase))
            .GroupBy(x => x.Get("MaHD"), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

        int count = 0;
        foreach (var row in inserts.Where(x => x.Table.Equals("HoaDon", StringComparison.OrdinalIgnoreCase)))
        {
            var maHd = row.Get("MaHD");
            var chiTietEl = new XElement("ChiTietHoaDon");
            if (detailsByInvoice.TryGetValue(maHd, out var lines))
            {
                foreach (var line in lines)
                {
                    chiTietEl.Add(new XElement("ChiTiet",
                        new XElement("MaSP", line.Get("MaSP")),
                        new XElement("TenSP", line.Get("TenSP")),
                        new XElement("SoLuong", line.Get("SoLuong", "1")),
                        new XElement("DonGia", line.Get("DonGia", "0")),
                        new XElement("ThanhTien", line.Get("ThanhTien", "0"))));
                }
            }

            var hdEl = new XElement("HoaDon",
                new XElement("MaHD", maHd),
                new XElement("NgayLap", row.Get("NgayLap")),
                new XElement("KhachHang",
                    new XElement("TenKH", row.Get("TenKH")),
                    new XElement("SoDienThoai", row.Get("SoDienThoai")),
                    new XElement("DiaChi", row.Get("DiaChi"))),
                new XElement("NhanVien", row.Get("NhanVien")),
                chiTietEl,
                new XElement("TongTien", row.Get("TongTien", "0")));

            var ghiChu = row.Get("GhiChu");
            if (!string.IsNullOrEmpty(ghiChu)) hdEl.Add(new XElement("GhiChu", ghiChu));
            var tok = row.Get("CheckoutToken");
            if (!string.IsNullOrWhiteSpace(tok)) hdEl.Add(new XElement("CheckoutToken", tok));
            var pm = row.Get("PaymentMethod");
            if (!string.IsNullOrWhiteSpace(pm)) hdEl.Add(new XElement("PaymentMethod", pm));

            root.Add(hdEl);
            count++;
        }

        return (new XDocument(root), count);
    }

    private static (XDocument Doc, int Count) BuildOrdersXml(List<ParsedInsert> inserts)
    {
        var root = new XElement("Orders");
        var itemsByOrder = inserts
            .Where(x => x.Table.Equals("ChiTietDonHangOnline", StringComparison.OrdinalIgnoreCase))
            .GroupBy(x => x.Get("OrderId"), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
        var histByOrder = inserts
            .Where(x => x.Table.Equals("LichSuDonHang", StringComparison.OrdinalIgnoreCase))
            .GroupBy(x => x.Get("OrderId"), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

        int count = 0;
        foreach (var row in inserts.Where(x => x.Table.Equals("DonHangOnline", StringComparison.OrdinalIgnoreCase)))
        {
            var id = row.Get("OrderId");
            var orderEl = new XElement("Order",
                new XAttribute("id", id),
                new XAttribute("accountId", row.Get("AccountId")));

            var tok = row.Get("CheckoutToken");
            if (!string.IsNullOrWhiteSpace(tok)) orderEl.Add(new XAttribute("checkoutToken", tok));
            orderEl.Add(new XAttribute("createdAt", row.Get("CreatedAt")));

            orderEl.Add(
                new XElement("CustomerName", row.Get("CustomerName")),
                new XElement("Phone", row.Get("Phone")),
                new XElement("Address", row.Get("Address")));
            var note = row.Get("Note");
            if (!string.IsNullOrEmpty(note)) orderEl.Add(new XElement("Note", note));
            orderEl.Add(new XElement("Status", row.Get("Status", "Pending")));

            var itemsEl = new XElement("Items");
            if (itemsByOrder.TryGetValue(id, out var items))
            {
                foreach (var it in items)
                {
                    var itemEl = new XElement("Item",
                        new XAttribute("productId", it.Get("ProductId")),
                        new XElement("Name", it.Get("Name")));
                    var img = it.Get("Image");
                    if (!string.IsNullOrWhiteSpace(img)) itemEl.Add(new XElement("Image", img));
                    var opt = it.Get("Options");
                    if (!string.IsNullOrWhiteSpace(opt)) itemEl.Add(new XElement("Options", opt));
                    itemEl.Add(
                        new XElement("UnitPrice", it.Get("UnitPrice", "0")),
                        new XElement("Quantity", it.Get("Quantity", "1")));
                    var disc = it.Get("DiscountAmount");
                    if (!string.IsNullOrWhiteSpace(disc)) itemEl.Add(new XElement("DiscountAmount", disc));
                    itemsEl.Add(itemEl);
                }
            }
            orderEl.Add(itemsEl);

            var vc = row.Get("VoucherCode");
            if (!string.IsNullOrWhiteSpace(vc)) orderEl.Add(new XElement("VoucherCode", vc));
            var vt = row.Get("VoucherTitle");
            if (!string.IsNullOrWhiteSpace(vt)) orderEl.Add(new XElement("VoucherTitle", vt));

            var histEl = new XElement("History");
            if (histByOrder.TryGetValue(id, out var events) && events.Count > 0)
            {
                foreach (var ev in events)
                {
                    histEl.Add(new XElement("Event",
                        new XAttribute("status", ev.Get("Status", "Pending")),
                        new XAttribute("at", ev.Get("EventAt"))));
                }
            }
            else
            {
                histEl.Add(new XElement("Event",
                    new XAttribute("status", row.Get("Status", "Pending")),
                    new XAttribute("at", row.Get("CreatedAt"))));
            }
            orderEl.Add(histEl);

            var payXml = row.Get("PaymentXml");
            if (!string.IsNullOrWhiteSpace(payXml))
            {
                orderEl.Add(XElement.Parse(payXml));
            }

            root.Add(orderEl);
            count++;
        }

        return (new XDocument(root), count);
    }

    private static (XDocument Doc, int Count) BuildVouchersXml(List<ParsedInsert> inserts)
    {
        var root = new XElement("Vouchers");
        var productsByCode = inserts
            .Where(x => x.Table.Equals("VoucherSanPham", StringComparison.OrdinalIgnoreCase))
            .GroupBy(x => x.Get("Code"), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Select(x => x.Get("ProductId")).Where(s => !string.IsNullOrWhiteSpace(s)).ToList(), StringComparer.OrdinalIgnoreCase);

        int count = 0;
        foreach (var row in inserts.Where(x => x.Table.Equals("Voucher", StringComparison.OrdinalIgnoreCase)))
        {
            var code = row.Get("Code");
            var el = new XElement("Voucher",
                new XAttribute("code", code),
                new XElement("Title", row.Get("Title")),
                new XElement("DiscountType", row.Get("DiscountType", "FixedAmount")),
                new XElement("DiscountValue", row.Get("DiscountValue", "0")),
                new XElement("MinOrderAmount", row.Get("MinOrderAmount", "0")),
                new XElement("ExpiryDate", row.Get("ExpiryDate")),
                new XElement("Status", row.Get("Status", "unused")));

            var start = row.Get("StartDate");
            if (!string.IsNullOrWhiteSpace(start)) el.Add(new XElement("StartDate", start));
            var maxDisc = row.Get("MaxDiscount");
            if (!string.IsNullOrWhiteSpace(maxDisc)) el.Add(new XElement("MaxDiscount", maxDisc));
            var ul = row.Get("UsageLimit");
            if (!string.IsNullOrWhiteSpace(ul)) el.Add(new XElement("UsageLimit", ul));
            var pal = row.Get("PerAccountLimit");
            if (!string.IsNullOrWhiteSpace(pal)) el.Add(new XElement("PerAccountLimit", pal));
            var pub = row.Get("IsPublic");
            if (!string.IsNullOrWhiteSpace(pub))
            {
                var isPub = pub == "1" || pub.Equals("true", StringComparison.OrdinalIgnoreCase);
                el.Add(new XElement("Public", isPub ? "true" : "false"));
            }
            var desc = row.Get("Description");
            if (!string.IsNullOrWhiteSpace(desc)) el.Add(new XElement("Description", desc));
            var ben = row.Get("Benefits");
            if (!string.IsNullOrWhiteSpace(ben)) el.Add(new XElement("Benefits", ben));

            if (productsByCode.TryGetValue(code, out var pids) && pids.Count > 0)
            {
                el.Add(new XElement("ProductIds", pids.Select(p => new XElement("Id", p))));
            }

            root.Add(el);
            count++;
        }

        return (new XDocument(root), count);
    }

    private static (XDocument Doc, int Count) BuildAdsXml(List<ParsedInsert> inserts)
    {
        var root = new XElement("DanhSachQuangCao");
        int count = 0;

        foreach (var row in inserts.Where(x => x.Table.Equals("QuangCao", StringComparison.OrdinalIgnoreCase)))
        {
            var rawVis = row.Get("DangHienThi", "1").Trim();
            var isVis = rawVis == "1" || rawVis.Equals("true", StringComparison.OrdinalIgnoreCase);
            var el = new XElement("QuangCao",
                new XElement("MaQC", row.Get("MaQC")),
                new XElement("TieuDe", row.Get("TieuDe")),
                new XElement("MoTa", row.Get("MoTa")),
                new XElement("HinhAnh", row.Get("HinhAnh")),
                new XElement("ThuTu", row.Get("ThuTu", "1")),
                new XElement("ThoiGianChuyenGiay", row.Get("ThoiGianChuyenGiay", "6")),
                new XElement("DangHienThi", isVis ? "true" : "false"));

            var promo = row.Get("PromotionCode");
            if (!string.IsNullOrWhiteSpace(promo)) el.Add(new XElement("PromotionCode", promo));

            root.Add(el);
            count++;
        }

        return (new XDocument(root), count);
    }

    private static (XDocument Doc, int Count) BuildNewsXml(List<ParsedInsert> inserts)
    {
        var root = new XElement("DanhSachTinTuc");
        int count = 0;

        foreach (var row in inserts.Where(x => x.Table.Equals("TinTuc", StringComparison.OrdinalIgnoreCase)))
        {
            var rawFeat = row.Get("NoiBat", "0").Trim();
            var isFeatured = rawFeat == "1" || rawFeat.Equals("true", StringComparison.OrdinalIgnoreCase);

            var ttEl = new XElement("TinTuc",
                new XElement("MaTT", row.Get("MaTT")),
                new XElement("TieuDe", row.Get("TieuDe")),
                new XElement("TomTat", row.Get("TomTat")),
                new XElement("NoiDung", row.Get("NoiDung")),
                new XElement("HinhAnh", row.Get("HinhAnh")),
                new XElement("NgayDang", row.Get("NgayDang")),
                new XElement("DanhMuc", row.Get("DanhMuc")),
                new XElement("TacGia", row.Get("TacGia")));

            var link = row.Get("LienKetGoc");
            if (!string.IsNullOrWhiteSpace(link))
            {
                ttEl.Add(new XElement("LienKetGoc", link));
            }

            ttEl.Add(
                new XElement("LuotXem", row.Get("LuotXem", "0")),
                new XElement("NoiBat", isFeatured ? "true" : "false"));

            root.Add(ttEl);
            count++;
        }

        return (new XDocument(root), count);
    }

    // ==================== SAFE SQL LITERAL & INSERT PARSER ====================

    private sealed class ParsedInsert
    {
        public string Table { get; init; } = "";
        public Dictionary<string, string> Columns { get; } = new(StringComparer.OrdinalIgnoreCase);
        public string Get(string col, string fallback = "") => Columns.TryGetValue(col, out var val) ? val : fallback;
    }

    private static List<ParsedInsert> ParseInsertStatements(string sql)
    {
        var result = new List<ParsedInsert>();
        int i = 0, len = sql.Length;

        while (i < len)
        {
            if (i + 1 < len && sql[i] == '-' && sql[i + 1] == '-')
            {
                while (i < len && sql[i] != '\n') i++;
                continue;
            }
            if (i + 1 < len && sql[i] == '/' && sql[i + 1] == '*')
            {
                i += 2;
                while (i + 1 < len && !(sql[i] == '*' && sql[i + 1] == '/')) i++;
                i += 2;
                continue;
            }

            if (MatchKeyword(sql, i, "INSERT"))
            {
                int pos = i + 6;
                SkipWs(sql, ref pos);
                if (!MatchKeyword(sql, pos, "INTO")) { i++; continue; }
                pos += 4;
                SkipWs(sql, ref pos);

                var rawTable = ReadIdentifier(sql, ref pos);
                var tableName = rawTable.Contains('.') ? rawTable[(rawTable.LastIndexOf('.') + 1)..] : rawTable;
                tableName = tableName.Trim('[', ']', '`', '"');
                SkipWs(sql, ref pos);

                if (pos >= len || sql[pos] != '(') { i = pos; continue; }
                pos++;
                var cols = new List<string>();
                while (pos < len && sql[pos] != ')')
                {
                    SkipWs(sql, ref pos);
                    var col = ReadIdentifier(sql, ref pos).Trim('[', ']', '`', '"');
                    if (!string.IsNullOrEmpty(col)) cols.Add(col);
                    SkipWs(sql, ref pos);
                    if (pos < len && sql[pos] == ',') pos++;
                }
                if (pos < len && sql[pos] == ')') pos++;
                SkipWs(sql, ref pos);

                if (!MatchKeyword(sql, pos, "VALUES")) { i = pos; continue; }
                pos += 6;
                SkipWs(sql, ref pos);
                if (pos >= len || sql[pos] != '(') { i = pos; continue; }
                pos++;

                var vals = new List<string>();
                while (pos < len && sql[pos] != ')')
                {
                    SkipWs(sql, ref pos);
                    vals.Add(ReadSqlValue(sql, ref pos));
                    SkipWs(sql, ref pos);
                    if (pos < len && sql[pos] == ',') pos++;
                }
                if (pos < len && sql[pos] == ')') pos++;

                var parsed = new ParsedInsert { Table = tableName };
                for (int c = 0; c < Math.Min(cols.Count, vals.Count); c++)
                {
                    parsed.Columns[cols[c]] = vals[c];
                }
                result.Add(parsed);
                i = pos;
                continue;
            }

            i++;
        }

        return result;
    }

    private static bool MatchKeyword(string s, int index, string keyword)
    {
        if (index + keyword.Length > s.Length) return false;
        if (!s.AsSpan(index, keyword.Length).Equals(keyword, StringComparison.OrdinalIgnoreCase)) return false;
        if (index > 0 && (char.IsLetterOrDigit(s[index - 1]) || s[index - 1] == '_')) return false;
        int end = index + keyword.Length;
        if (end < s.Length && (char.IsLetterOrDigit(s[end]) || s[end] == '_')) return false;
        return true;
    }

    private static void SkipWs(string s, ref int pos)
    {
        while (pos < s.Length && char.IsWhiteSpace(s[pos])) pos++;
    }

    private static string ReadIdentifier(string s, ref int pos)
    {
        int start = pos;
        while (pos < s.Length && (char.IsLetterOrDigit(s[pos]) || s[pos] is '_' or '.' or '[' or ']' or '"' or '`')) pos++;
        return s[start..pos];
    }

    private static string ReadSqlValue(string s, ref int pos)
    {
        if (pos >= s.Length) return "";
        if ((s[pos] == 'N' || s[pos] == 'n') && pos + 1 < s.Length && s[pos + 1] == '\'') pos++;
        if (s[pos] == '\'')
        {
            pos++;
            var sb = new StringBuilder();
            while (pos < s.Length)
            {
                if (s[pos] == '\'')
                {
                    if (pos + 1 < s.Length && s[pos + 1] == '\'')
                    {
                        sb.Append('\'');
                        pos += 2;
                        continue;
                    }
                    pos++;
                    break;
                }
                sb.Append(s[pos++]);
            }
            return sb.ToString();
        }

        int start = pos;
        while (pos < s.Length && s[pos] != ',' && s[pos] != ')') pos++;
        var token = s[start..pos].Trim();
        return token.Equals("NULL", StringComparison.OrdinalIgnoreCase) ? "" : token;
    }

    private static string FormatXml(XDocument doc) =>
        "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n" + doc.ToString();

    private static object DbStrOrNull(string? value) =>
        string.IsNullOrWhiteSpace(value) ? DBNull.Value : value.Trim();

    private static decimal ParseDec(string? value) =>
        decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out var n) ? n : 0m;

    private static int ParseInt(string? value, int fallback = 0) =>
        int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : fallback;

    private static string SqlStr(string? value) =>
        string.IsNullOrEmpty(value) ? "N''" : "N'" + value.Replace("'", "''") + "'";

    private static string SqlStrOrNull(string? value) =>
        string.IsNullOrWhiteSpace(value) ? "NULL" : "N'" + value.Trim().Replace("'", "''") + "'";

    private static string SqlNum(string? value) =>
        decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out var n)
            ? n.ToString(CultureInfo.InvariantCulture)
            : "0";

    private static string SqlNumOrNull(string? value) =>
        decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out var n)
            ? n.ToString(CultureInfo.InvariantCulture)
            : "NULL";

    private static string SqlInt(string? value) =>
        int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n)
            ? n.ToString(CultureInfo.InvariantCulture)
            : "0";

    private static string SqlIntOrNull(string? value) =>
        int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n)
            ? n.ToString(CultureInfo.InvariantCulture)
            : "NULL";
}
