namespace QuanLyBanDienThoai.Models;

// Contact projection deliberately excludes authentication fields.
public sealed record AdminCustomer(string Id, string Username, string FullName, string Email, string Phone, string Address, DateTimeOffset? CreatedAt);
public sealed record CustomerSummary(AdminCustomer Customer, int OrderCount, int PendingCount, decimal DeliveredTotal, DateTimeOffset? LastOrderAt);
public sealed record CustomerDetailsModel(CustomerSummary Summary, List<BuyerOrder> Orders, bool HasConversation);

/// <summary>Thông tin tổng quan 1 Collection trong MongoDB (số Document, kích thước, Index, trạng thái $jsonSchema).</summary>
public sealed record MongoCollectionStatus(
    string Key,
    string CollectionName,
    string DisplayName,
    string ModelingNote,
    long DocumentCount,
    long StorageBytes,
    int IndexCount,
    List<string> IndexNames,
    bool HasJsonSchemaValidator,
    bool AllowDownload = true);

/// <summary>Chi tiết kiểm tra $jsonSchema Validator, Indexes và dữ liệu mẫu của 1 Collection MongoDB.</summary>
public sealed record MongoCollectionValidationViewModel(
    string Key,
    string CollectionName,
    string DisplayName,
    string ModelingNote,
    long DocumentCount,
    long InvalidDocumentCount,
    bool IsValid,
    string JsonSchemaText,
    List<string> Indexes,
    List<string> SampleInvalidIds,
    List<string> SampleDocumentsJson);

/// <summary>Câu truy vấn / Aggregation Pipeline mẫu trong MongoDB Query Explorer.</summary>
public sealed record MongoQueryPreset(
    string Id,
    string CollectionName,
    string Mode, // "find" or "aggregate"
    string Purpose,
    string QueryJson,
    string Description);

/// <summary>ViewModel cho trình thực thi MongoDB Query & Aggregation Pipeline trực tiếp.</summary>
public sealed record MongoQueryExplorerViewModel(
    string CollectionName,
    string Mode,
    string QueryJson,
    List<(string CollectionName, string DisplayName)> Collections,
    List<MongoQueryPreset> Presets,
    bool Executed,
    bool Success,
    string ResultSummary,
    long ElapsedMs,
    int ResultCount,
    List<string> ResultDocumentsJson,
    string? ErrorMessage);

/// <summary>Kết quả kiểm tra kết nối, seed hoặc import MongoDB.</summary>
public sealed record MongoActionResult(
    bool Success,
    string ActionName,
    string Message,
    string? ServerInfo = null,
    List<(string CollectionName, long DocumentCount)>? Collections = null);

/// <summary>ViewModel cho trang Xuất/Nhập JSON & Kịch bản mongosh/Compass.</summary>
public sealed record MongoToolsViewModel(
    string SelectedCollection,
    string ConnectionUri,
    string DatabaseName,
    string GeneratedMongoshScript,
    string CollectionJsonPreview,
    List<(string CollectionName, string DisplayName, bool AllowDownload)> Collections,
    MongoActionResult? ActionResult = null);
