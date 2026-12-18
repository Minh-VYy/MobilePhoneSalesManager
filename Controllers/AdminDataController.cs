using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using QuanLyBanDienThoai.Models;
using QuanLyBanDienThoai.Services;

namespace QuanLyBanDienThoai.Controllers;

/// <summary>Trung tâm quản trị Cơ sở dữ liệu Phi quan hệ MongoDB: 11 Collections, $jsonSchema Validator, Indexes, Query & Aggregation Explorer, Export/Import JSON và script mongosh.</summary>
[Authorize(Roles = "Admin"), ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class AdminDataController(MongoDbContext mongo) : Controller
{
    public IActionResult Index()
    {
        var ping = mongo.TestConnection();
        ViewBag.ConnectionResult = ping;
        ViewBag.DatabaseName = mongo.DatabaseName;
        ViewBag.ConnectionUri = mongo.ConnectionUri;
        var statuses = ping.Success ? mongo.GetAllCollectionStatuses() : [];
        return View(statuses);
    }

    /// <summary>Kiểm tra chi tiết $jsonSchema Validator, danh sách Index và Document mẫu của 1 Collection.</summary>
    public IActionResult Validation(string id)
    {
        var detail = mongo.InspectCollection(id);
        if (detail == null) return NotFound();
        return View(detail);
    }

    /// <summary>Tải xuống dữ liệu thô dạng JSON của 1 Collection (khóa tải accounts và support_chats để bảo mật).</summary>
    public IActionResult Download(string id)
    {
        var meta = MongoSchemaCatalog.Resolve(id);
        if (meta == null || !meta.AllowDownload) return NotFound();

        var json = mongo.ExportCollectionAsJson(meta.CollectionName);
        return File(Encoding.UTF8.GetBytes(json), "application/json; charset=utf-8", $"{meta.CollectionName}.json");
    }

    // ==================== MONGODB QUERY & AGGREGATION EXPLORER ====================

    [HttpGet]
    public IActionResult QueryExplorer(string collection = "products", string mode = "find", string? query = null, string? preset = null)
    {
        var queryable = MongoSchemaCatalog.Collections
            .Where(c => c.AllowDownload)
            .Select(c => (c.CollectionName, c.DisplayName))
            .ToList();

        var presets = MongoSchemaCatalog.QueryPresets.ToList();
        if (!string.IsNullOrWhiteSpace(preset))
        {
            var found = presets.FirstOrDefault(p => p.Id.Equals(preset.Trim(), StringComparison.OrdinalIgnoreCase));
            if (found != null)
            {
                collection = found.CollectionName;
                mode = found.Mode;
                query = found.QueryJson;
            }
        }

        var selected = MongoSchemaCatalog.Resolve(collection);
        if (selected == null || !selected.AllowDownload)
            selected = MongoSchemaCatalog.Resolve(MongoSchemaCatalog.Products)!;

        mode = string.Equals(mode, "aggregate", StringComparison.OrdinalIgnoreCase) ? "aggregate" : "find";
        var effectiveQuery = (query ?? "").Trim();
        if (string.IsNullOrEmpty(effectiveQuery))
        {
            var fallback = presets.FirstOrDefault(p => p.CollectionName == selected.CollectionName && p.Mode == mode)
                           ?? presets[0];
            selected = MongoSchemaCatalog.Resolve(fallback.CollectionName)!;
            mode = fallback.Mode;
            effectiveQuery = fallback.QueryJson;
        }

        var (ok, summary, elapsed, docs, err) = mongo.ExecuteInteractiveQuery(selected.CollectionName, mode, effectiveQuery);
        return View(new MongoQueryExplorerViewModel(
            selected.CollectionName,
            mode,
            effectiveQuery,
            queryable,
            presets,
            Executed: true,
            Success: ok,
            ResultSummary: summary,
            ElapsedMs: elapsed,
            ResultCount: docs.Count,
            ResultDocumentsJson: docs,
            ErrorMessage: err));
    }

    // ==================== MONGODB TOOLS: SEED, PING, MONGOSH SCRIPT & JSON IMPORT ====================

    [HttpGet]
    public IActionResult MongoTools(string collection = "products")
    {
        return View(BuildToolsModel(collection, actionResult: null));
    }

    [HttpPost, ValidateAntiForgeryToken]
    public IActionResult TestConnection(string collection = "products")
    {
        var result = mongo.TestConnection();
        return View("MongoTools", BuildToolsModel(collection, result));
    }

    [HttpPost, ValidateAntiForgeryToken]
    public IActionResult ApplySchemasAndSeed(string collection = "products", bool overwrite = false)
    {
        try
        {
            mongo.EnsureSchemasAndIndexes();
            int inserted = mongo.SeedFromJson(overwriteExisting: overwrite);
            var ping = mongo.TestConnection();
            var msg = inserted > 0
                ? $"Đã áp dụng $jsonSchema + Indexes cho 11 Collections và nạp {inserted} document mẫu vào MongoDB."
                : "Đã đồng bộ $jsonSchema Validator & Indexes cho 11 Collections (dữ liệu đã sẵn có, không ghi đè).";
            return View("MongoTools", BuildToolsModel(collection,
                new MongoActionResult(true, overwrite ? "Reset & Seed JSON" : "Khởi tạo Schema & Seed", msg, ping.ServerInfo, ping.Collections)));
        }
        catch (Exception ex)
        {
            return View("MongoTools", BuildToolsModel(collection,
                new MongoActionResult(false, "Khởi tạo Schema & Seed", $"Lỗi: {ex.Message}")));
        }
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> ImportJson(string collection, string? jsonContent, IFormFile? jsonFile, bool replaceExisting = false)
    {
        if (jsonFile is { Length: > 0 })
        {
            if (jsonFile.Length > 5 * 1024 * 1024)
            {
                return View("MongoTools", BuildToolsModel(collection,
                    new MongoActionResult(false, "Import JSON", "Tệp JSON vượt quá giới hạn 5 MB.")));
            }
            using var reader = new StreamReader(jsonFile.OpenReadStream(), Encoding.UTF8);
            jsonContent = await reader.ReadToEndAsync();
        }

        if (string.IsNullOrWhiteSpace(jsonContent))
        {
            return View("MongoTools", BuildToolsModel(collection,
                new MongoActionResult(false, "Import JSON", "Vui lòng chọn tệp .json hoặc dán mảng JSON cần nạp.")));
        }

        var result = mongo.ImportJsonIntoCollection(collection, jsonContent, replaceExisting);
        return View("MongoTools", BuildToolsModel(collection, result));
    }

    [HttpGet]
    public IActionResult DownloadMongoshScript()
    {
        var script = mongo.GenerateMongoshScript();
        return File(Encoding.UTF8.GetBytes(script), "application/javascript; charset=utf-8", "PhoneStore_MongoDB.js");
    }

    private MongoToolsViewModel BuildToolsModel(string collection, MongoActionResult? actionResult)
    {
        var meta = MongoSchemaCatalog.Resolve(collection);
        if (meta == null || !meta.AllowDownload) meta = MongoSchemaCatalog.Resolve(MongoSchemaCatalog.Products)!;

        string preview;
        try { preview = mongo.ExportCollectionAsJson(meta.CollectionName, limit: 5); }
        catch (Exception ex) { preview = $"// Không thể đọc preview từ MongoDB: {ex.Message}"; }

        var cols = MongoSchemaCatalog.Collections
            .Select(c => (c.CollectionName, c.DisplayName, c.AllowDownload))
            .ToList();

        return new MongoToolsViewModel(
            meta.CollectionName,
            mongo.ConnectionUri,
            mongo.DatabaseName,
            mongo.GenerateMongoshScript(),
            preview,
            cols,
            actionResult);
    }
}
