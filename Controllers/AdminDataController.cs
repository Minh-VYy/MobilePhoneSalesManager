using System.Collections;
using System.Globalization;
using System.Text;
using System.Xml.Linq;
using System.Xml.XPath;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using QuanLyBanDienThoai.Models;
using QuanLyBanDienThoai.Services;

namespace QuanLyBanDienThoai.Controllers;

[Authorize(Roles = "Admin"), ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class AdminDataController(
    DienThoaiXmlService phones,
    HoaDonXmlService invoices,
    XmlValidationService validation,
    PrivateXmlStore store,
    XmlSqlConverterService sqlConverter) : Controller
{
    public IActionResult Index()
    {
        lock (PrivateXmlStore.Gate)
        {
            _ = store.Read("BuyerOrders.xml", "Orders", _ => true);
            _ = store.Read("StockUnits.xml", "StockUnits", _ => true);
            _ = store.Read("SupportChats.xml", "Conversations", _ => true);
            _ = store.Read("ProductReviews.xml", "Reviews", _ => true);

            return View(new List<DataFileStatus>
            {
                Inspect("products", "Danh mục sản phẩm", phones.GetXmlPath(), phones.GetXsdPath(), "DienThoai"),
                Inspect("invoices", "Hóa đơn tại quầy", invoices.GetXmlPath(), invoices.GetXsdPath(), "HoaDon"),
                Inspect("variants", "Phiên bản & thông số mở rộng", store.PathFor("MobileStoreDatabase.xml"), store.PathFor("MobileStoreDatabase.xsd"), "Product"),
                Inspect("vouchers", "Mã & thẻ giảm giá", store.PathFor("Vouchers.xml"), store.PathFor("Vouchers.xsd"), "Voucher"),
                Inspect("orders", "Đơn hàng trực tuyến", store.PathFor("BuyerOrders.xml"), store.PathFor("BuyerOrders.xsd"), "Order"),
                Inspect("ads", "Banner quảng cáo", store.PathFor("QuangCao.xml"), store.PathFor("QuangCao.xsd"), "QuangCao"),
                Inspect("news", "Tin tức công nghệ", store.PathFor("TinTuc.xml"), store.PathFor("TinTuc.xsd"), "TinTuc"),
                Inspect("accounts", "Tài khoản & phân quyền", store.PathFor("Accounts.xml"), store.PathFor("Accounts.xsd"), "Account", allowDownload: false),
                Inspect("stockunits", "Sổ mã máy IMEI / Serial", store.PathFor("StockUnits.xml"), store.PathFor("StockUnits.xsd"), "Unit"),
                Inspect("chats", "Hội thoại tư vấn khách hàng", store.PathFor("SupportChats.xml"), store.PathFor("SupportChats.xsd"), "Conversation"),
                Inspect("reviews", "Đánh giá sản phẩm", store.PathFor("ProductReviews.xml"), store.PathFor("ProductReviews.xsd"), "Review"),
                Inspect("bankaccounts", "Tài khoản QR ngân hàng", store.PathFor("BankAccounts.xml"), store.PathFor("BankAccounts.xsd"), "BankAccount")
            });
        }
    }

    public IActionResult Download(string id)
    {
        var files = Resolve(id);
        if (files == null || !files.Value.AllowDownload) return NotFound();
        var path = files.Value.Xml;
        lock (PrivateXmlStore.Gate)
        {
            _ = store.Read("BuyerOrders.xml", "Orders", _ => true);
            if (!System.IO.File.Exists(path)) return NotFound();
            return File(System.IO.File.ReadAllBytes(path), "application/xml", Path.GetFileName(path));
        }
    }

    public IActionResult Validation(string id)
    {
        var files = Resolve(id);
        if (files == null) return NotFound();
        lock (PrivateXmlStore.Gate) return View(validation.ValidateXml(files.Value.Xml, files.Value.Schema));
    }

    // ==================== XML <-> SQL SERVER (SCRIPT + LIVE CONNECTION) ====================

    [HttpGet]
    public IActionResult SqlConverter(string dataset = "products")
    {
        var normalized = NormalizeSqlDataset(dataset);
        var exportResult = sqlConverter.ExportXmlToSql(normalized);
        ViewBag.Dataset = exportResult.DatasetKey;
        ViewBag.ExportResult = exportResult;
        ViewBag.ConnectionString = sqlConverter.DefaultConnectionString;
        return View();
    }

    [HttpGet]
    public IActionResult DownloadSql(string dataset = "products")
    {
        var normalized = NormalizeSqlDataset(dataset);
        var exportResult = sqlConverter.ExportXmlToSql(normalized);
        if (!exportResult.Success)
        {
            TempData["ErrorMessage"] = exportResult.Message;
            return RedirectToAction(nameof(SqlConverter), new { dataset = normalized });
        }
        var fileName = normalized == "all"
            ? "QuanLyBanDienThoai_SqlServer.sql"
            : $"{exportResult.DatasetKey}_SqlServer.sql";
        var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(exportResult.SqlScript)).ToArray();
        return File(bytes, "application/sql; charset=utf-8", fileName);
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> ImportSqlToXml(string dataset, string? sqlContent, IFormFile? sqlFile, bool applyToSystem = false)
    {
        var normalized = NormalizeSqlDataset(dataset);
        if (normalized == "all") normalized = "products";

        if (sqlFile != null && sqlFile.Length > 0)
        {
            using var reader = new StreamReader(sqlFile.OpenReadStream(), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            sqlContent = await reader.ReadToEndAsync();
        }

        var exportResult = sqlConverter.ExportXmlToSql(normalized);
        var importResult = sqlConverter.ConvertSqlToXml(normalized, sqlContent ?? "");

        if (applyToSystem)
        {
            if (importResult.Success)
            {
                var (applied, applyMsg) = sqlConverter.ApplyXmlToDataset(normalized, importResult.XmlContent);
                if (applied)
                {
                    TempData["SuccessMessage"] = applyMsg;
                    exportResult = sqlConverter.ExportXmlToSql(normalized);
                }
                else
                {
                    TempData["ErrorMessage"] = applyMsg;
                }
            }
            else
            {
                TempData["ErrorMessage"] = importResult.Message;
            }
        }

        ViewBag.Dataset = exportResult.DatasetKey;
        ViewBag.ExportResult = exportResult;
        ViewBag.ImportResult = importResult;
        ViewBag.SqlInput = sqlContent ?? "";
        ViewBag.ConnectionString = sqlConverter.DefaultConnectionString;
        return View("SqlConverter");
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> TestSqlConnection(string dataset, string? connectionString, CancellationToken ct)
    {
        var normalized = NormalizeSqlDataset(dataset);
        var liveResult = await sqlConverter.TestConnectionAsync(connectionString, ct);
        return RenderSqlConverterWithLive(normalized, connectionString, liveResult);
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> PushXmlToSqlServer(string dataset, string? connectionString, bool syncAll = false, CancellationToken ct = default)
    {
        var normalized = NormalizeSqlDataset(dataset);
        var target = syncAll ? "all" : normalized;
        var liveResult = await sqlConverter.PushXmlToSqlServerAsync(target, connectionString, ct);
        if (liveResult.Success) TempData["SuccessMessage"] = liveResult.Message;
        else TempData["ErrorMessage"] = liveResult.Message;
        return RenderSqlConverterWithLive(normalized, connectionString, liveResult);
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> PullSqlServerToXml(string dataset, string? connectionString, bool applyToSystem = false, bool pullAll = false, CancellationToken ct = default)
    {
        var normalized = NormalizeSqlDataset(dataset);
        var target = pullAll ? "all" : normalized;
        var liveResult = await sqlConverter.PullSqlServerToXmlAsync(target, connectionString, applyToSystem, ct);
        if (liveResult.Success) TempData["SuccessMessage"] = liveResult.Message;
        else TempData["ErrorMessage"] = liveResult.Message;
        return RenderSqlConverterWithLive(normalized, connectionString, liveResult);
    }

    [HttpPost, ValidateAntiForgeryToken]
    public IActionResult DownloadConvertedXml(string dataset, string xmlContent)
    {
        if (string.IsNullOrWhiteSpace(xmlContent)) return RedirectToAction(nameof(SqlConverter), new { dataset });
        var bytes = Encoding.UTF8.GetBytes(xmlContent);
        return File(bytes, "application/xml; charset=utf-8", $"{dataset}_converted.xml");
    }

    // ==================== XPATH INTERACTIVE EXPLORER ====================

    [HttpGet]
    public IActionResult XPathExplorer(string dataset = "products", string? xpath = null)
    {
        var queryableDatasets = new List<(string Key, string Name, string File)>
        {
            ("products", "Danh mục sản phẩm", "DienThoai.xml"),
            ("invoices", "Hóa đơn tại quầy", "HoaDon.xml"),
            ("orders", "Đơn hàng trực tuyến", "BuyerOrders.xml"),
            ("vouchers", "Mã giảm giá", "Vouchers.xml"),
            ("ads", "Banner quảng cáo", "QuangCao.xml"),
            ("news", "Tin tức công nghệ", "TinTuc.xml"),
            ("variants", "Phiên bản & thông số", "MobileStoreDatabase.xml"),
            ("stockunits", "Mã máy IMEI / Serial", "StockUnits.xml"),
            ("bankaccounts", "Tài khoản QR ngân hàng", "BankAccounts.xml")
        };

        var selected = queryableDatasets.FirstOrDefault(x => x.Key.Equals(dataset, StringComparison.OrdinalIgnoreCase));
        if (string.IsNullOrEmpty(selected.Key)) selected = queryableDatasets[0];

        var presets = LoadXPathPresets();
        var expr = (xpath ?? "").Trim();
        if (string.IsNullOrEmpty(expr))
        {
            expr = presets.FirstOrDefault(p => p.DatasetKey.Equals(selected.Key, StringComparison.OrdinalIgnoreCase))?.Expression
                   ?? "//*";
        }

        var matchedNodes = new List<string>();
        string? scalarValue = null;
        string? errorMsg = null;
        string summary = "";
        bool success = false;

        var xmlPath = store.PathFor(selected.File);
        try
        {
            XDocument doc;
            lock (PrivateXmlStore.Gate)
            {
                if (!System.IO.File.Exists(xmlPath))
                {
                    return View(new XPathExplorerViewModel(selected.Key, selected.File, expr, queryableDatasets, presets,
                        true, false, "", null, matchedNodes, $"Không tìm thấy tệp Data/{selected.File}."));
                }
                doc = XDocument.Load(xmlPath);
            }

            var evaluated = doc.XPathEvaluate(expr);
            if (evaluated is IEnumerable enumerable and not string)
            {
                const int maxDisplay = 50;
                int total = 0;
                foreach (var item in enumerable)
                {
                    total++;
                    if (matchedNodes.Count < maxDisplay)
                    {
                        matchedNodes.Add(item switch
                        {
                            XElement el => el.ToString(),
                            XAttribute attr => $"{attr.Name}=\"{attr.Value}\"",
                            XText txt => txt.Value,
                            _ => item?.ToString() ?? ""
                        });
                    }
                }
                success = true;
                summary = total > maxDisplay
                    ? $"Tìm thấy {total:N0} nút XML (hiển thị {maxDisplay} kết quả đầu tiên)."
                    : $"Tìm thấy {total:N0} nút XML khớp truy vấn.";
            }
            else
            {
                success = true;
                scalarValue = evaluated switch
                {
                    double d => d.ToString("N0", CultureInfo.GetCultureInfo("vi-VN")),
                    bool b => b ? "true" : "false",
                    _ => evaluated?.ToString() ?? ""
                };
                summary = "Truy vấn trả về giá trị vô hướng (Scalar / Aggregate).";
            }
        }
        catch (Exception ex)
        {
            errorMsg = $"Biểu thức XPath không hợp lệ: {ex.Message}";
        }

        return View(new XPathExplorerViewModel(
            selected.Key, selected.File, expr, queryableDatasets, presets,
            Executed: true, Success: success, ResultSummary: summary,
            ScalarValue: scalarValue, MatchedNodes: matchedNodes, ErrorMessage: errorMsg));
    }

    private IActionResult RenderSqlConverterWithLive(string dataset, string? connectionString, SqlLiveResult liveResult)
    {
        var exportResult = sqlConverter.ExportXmlToSql(dataset);
        ViewBag.Dataset = exportResult.DatasetKey;
        ViewBag.ExportResult = exportResult;
        ViewBag.ConnectionString = string.IsNullOrWhiteSpace(connectionString)
            ? sqlConverter.DefaultConnectionString
            : connectionString.Trim();
        ViewBag.LiveResult = liveResult;
        return View("SqlConverter");
    }

    private static string NormalizeSqlDataset(string? dataset)
    {
        if (string.Equals(dataset, "all", StringComparison.OrdinalIgnoreCase)) return "all";
        return XmlSqlConverterService.Datasets.Any(d => d.Key.Equals(dataset, StringComparison.OrdinalIgnoreCase))
            ? dataset!.ToLowerInvariant()
            : "products";
    }

    private List<XPathPresetItem> LoadXPathPresets()
    {
        var path = store.PathFor("XPathQueries.xml");
        var list = new List<XPathPresetItem>();
        if (!System.IO.File.Exists(path)) return list;
        try
        {
            var doc = XDocument.Load(path);
            foreach (var el in doc.Root?.Elements("TruyVan") ?? Enumerable.Empty<XElement>())
            {
                var expr = el.Element("CauLenhXPath")?.Value?.Trim() ?? "";
                var ds = (string?)el.Attribute("dataset");
                if (string.IsNullOrWhiteSpace(ds))
                {
                    ds = expr.Contains("HoaDon", StringComparison.OrdinalIgnoreCase) ? "invoices"
                       : expr.Contains("Order", StringComparison.OrdinalIgnoreCase) ? "orders"
                       : "products";
                }
                list.Add(new XPathPresetItem(
                    (string?)el.Attribute("id") ?? (list.Count + 1).ToString(),
                    ds,
                    el.Element("MucDich")?.Value?.Trim() ?? "",
                    expr));
            }
        }
        catch (System.Xml.XmlException) { }
        return list;
    }

    private (string Xml, string Schema, bool AllowDownload)? Resolve(string id) => id switch
    {
        "products" => (phones.GetXmlPath(), phones.GetXsdPath(), true),
        "invoices" => (invoices.GetXmlPath(), invoices.GetXsdPath(), true),
        "variants" => (store.PathFor("MobileStoreDatabase.xml"), store.PathFor("MobileStoreDatabase.xsd"), true),
        "vouchers" => (store.PathFor("Vouchers.xml"), store.PathFor("Vouchers.xsd"), true),
        "orders" => (store.PathFor("BuyerOrders.xml"), store.PathFor("BuyerOrders.xsd"), true),
        "ads" => (store.PathFor("QuangCao.xml"), store.PathFor("QuangCao.xsd"), true),
        "news" => (store.PathFor("TinTuc.xml"), store.PathFor("TinTuc.xsd"), true),
        "accounts" => (store.PathFor("Accounts.xml"), store.PathFor("Accounts.xsd"), false),
        "stockunits" => (store.PathFor("StockUnits.xml"), store.PathFor("StockUnits.xsd"), true),
        "chats" => (store.PathFor("SupportChats.xml"), store.PathFor("SupportChats.xsd"), true),
        "reviews" => (store.PathFor("ProductReviews.xml"), store.PathFor("ProductReviews.xsd"), true),
        "bankaccounts" => (store.PathFor("BankAccounts.xml"), store.PathFor("BankAccounts.xsd"), true),
        _ => null
    };

    private DataFileStatus Inspect(string key, string name, string path, string schema, string element, bool allowDownload = true)
    {
        var file = new FileInfo(path);
        var result = validation.ValidateXml(path, schema);
        var count = 0;
        try { if (file.Exists) count = XDocument.Load(path).Root?.Descendants(element).Count() ?? 0; }
        catch (System.Xml.XmlException) { }
        return new(key, name, count, file.Exists ? file.Length : 0, file.Exists ? new DateTimeOffset(file.LastWriteTimeUtc) : null, result, allowDownload);
    }
}
