using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using QuanLyBanDienThoai.Models;

namespace QuanLyBanDienThoai.Services;

public sealed class BankAccountXmlService
{
    private const string FileName = "BankAccounts.xml";
    private const string SchemaName = "BankAccounts.xsd";
    private const string RootName = "BankAccounts";

    private readonly string _xmlPath;
    private readonly string _xsdPath;
    private readonly string _webRootPath;
    private readonly XmlValidationService _validation;

    public static IReadOnlyList<BankCatalogItem> SupportedBanks { get; } =
    [
        new("MB", "970422", "MB Bank", "MB Bank (Ngân hàng Quân đội)"),
        new("VCB", "970436", "Vietcombank", "Vietcombank (Ngoại thương Việt Nam)"),
        new("TCB", "970407", "Techcombank", "Techcombank (Kỹ thương Việt Nam)"),
        new("BIDV", "970418", "BIDV", "BIDV (Đầu tư và Phát triển Việt Nam)"),
        new("ICB", "970415", "VietinBank", "VietinBank (Công thương Việt Nam)"),
        new("ACB", "970416", "ACB", "ACB (Ngân hàng Á Châu)"),
        new("VPB", "970432", "VPBank", "VPBank (Việt Nam Thịnh Vượng)"),
        new("TPB", "970423", "TPBank", "TPBank (Tiên Phong)"),
        new("STB", "970403", "Sacombank", "Sacombank (Sài Gòn Thương Tín)"),
        new("VBA", "970405", "Agribank", "Agribank (Nông nghiệp & PTNT)"),
        new("HDB", "970437", "HDBank", "HDBank (Phát triển TP.HCM)"),
        new("VIB", "970441", "VIB", "VIB (Quốc tế Việt Nam)"),
        new("SHB", "970443", "SHB", "SHB (Sài Gòn – Hà Nội)"),
        new("MSB", "970426", "MSB", "MSB (Hàng Hải Việt Nam)"),
        new("OCB", "970448", "OCB", "OCB (Phương Đông)"),
        new("EIB", "970431", "Eximbank", "Eximbank (Xuất Nhập Khẩu)"),
        new("SEAB", "970440", "SeABank", "SeABank (Đông Nam Á)"),
        new("LPB", "970449", "LPBank", "LPBank (Lộc Phát Việt Nam)"),
        new("CAKE", "546034", "CAKE", "CAKE by VPBank"),
        new("TIMO", "963388", "Timo", "Timo Digital Bank"),
        new("OTHER", "", "Khác", "Ngân hàng / Ví điện tử khác (dùng ảnh QR riêng)")
    ];

    public BankAccountXmlService(IWebHostEnvironment env, XmlValidationService validation)
        : this(Path.Combine(env.ContentRootPath, "Data"), env.WebRootPath, validation)
    {
    }

    public BankAccountXmlService(string dataDirectory, string webRootPath, XmlValidationService validation)
    {
        _xmlPath = Path.Combine(dataDirectory, FileName);
        _xsdPath = Path.Combine(dataDirectory, SchemaName);
        _webRootPath = webRootPath;
        _validation = validation;
    }

    public string GetXmlPath() => _xmlPath;
    public string GetXsdPath() => _xsdPath;

    public List<BankAccountModel> GetAll()
    {
        lock (PrivateXmlStore.Gate)
        {
            EnsureFileExists();
            var doc = XDocument.Load(_xmlPath);
            return (doc.Root?.Elements("BankAccount").Select(Map).ToList() ?? [])
                .OrderByDescending(x => x.IsDefault)
                .ThenByDescending(x => x.IsActive)
                .ThenBy(x => x.CreatedAt)
                .ToList();
        }
    }

    public List<BankAccountModel> GetActive() => GetAll().Where(x => x.IsActive).ToList();

    public BankAccountModel? GetById(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        return GetAll().FirstOrDefault(x => string.Equals(x.Id, id.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    public BankAccountModel? GetDefaultActive()
    {
        var active = GetActive();
        return active.FirstOrDefault(x => x.IsDefault) ?? active.FirstOrDefault();
    }

    public (bool Success, string Message, BankAccountModel? Account) Save(BankAccountInput input, string? newUploadedQrPath = null)
    {
        var code = (input.BankCode ?? "MB").Trim().ToUpperInvariant();
        var bankMeta = SupportedBanks.FirstOrDefault(b => b.Code.Equals(code, StringComparison.OrdinalIgnoreCase))
                       ?? SupportedBanks.Last();

        var bankName = bankMeta.Code == "OTHER"
            ? (string.IsNullOrWhiteSpace(input.CustomBankName) ? "Ngân hàng / Ví khác" : input.CustomBankName.Trim())
            : bankMeta.FullName;

        var accountNumber = Regex.Replace((input.AccountNumber ?? "").Trim(), @"\s+", "");
        if (!Regex.IsMatch(accountNumber, @"^[A-Za-z0-9]{4,32}$"))
        {
            return (false, "Số tài khoản phải gồm 4–32 ký tự chữ hoặc số (không khoảng trắng).", null);
        }

        var accountName = NormalizeAccountHolder(input.AccountName);
        if (accountName.Length < 2)
        {
            return (false, "Tên chủ tài khoản không hợp lệ.", null);
        }

        var template = input.QrTemplate is "compact2" or "compact" or "qr_only" or "print"
            ? input.QrTemplate
            : "compact2";

        lock (PrivateXmlStore.Gate)
        {
            EnsureFileExists();
            var doc = XDocument.Load(_xmlPath);
            var root = doc.Root ?? new XElement(RootName);
            if (doc.Root == null) doc.Add(root);

            var editingId = (input.Id ?? "").Trim();
            var existing = string.IsNullOrEmpty(editingId)
                ? null
                : root.Elements("BankAccount").FirstOrDefault(x => string.Equals((string?)x.Attribute("id"), editingId, StringComparison.OrdinalIgnoreCase));

            var previousImage = (string?)existing?.Element("CustomQrImage") ?? "";
            var customQr = newUploadedQrPath != null
                ? newUploadedQrPath
                : input.RemoveCustomQrImage
                    ? ""
                    : previousImage;

            if (bankMeta.Code == "OTHER" && string.IsNullOrWhiteSpace(customQr))
            {
                return (false, "Khi chọn 'Ngân hàng / Ví khác', vui lòng tải lên ảnh mã QR của bạn.", null);
            }

            var isDefault = input.IsDefault;
            var isActive = input.IsActive;
            if (isDefault && !isActive) isActive = true;

            var allExisting = root.Elements("BankAccount").ToList();
            if (allExisting.Count == 0 || (existing == null && !allExisting.Any(x => (bool?)x.Element("IsDefault") == true && (bool?)x.Element("IsActive") == true)))
            {
                if (isActive) isDefault = true;
            }

            if (isDefault)
            {
                foreach (var other in allExisting)
                {
                    other.SetElementValue("IsDefault", "false");
                }
            }

            var id = existing != null
                ? (string)existing.Attribute("id")!
                : GenerateId(root, bankMeta.Code);
            var createdAt = existing != null && DateTimeOffset.TryParse((string?)existing.Element("CreatedAt"), out var dt)
                ? dt
                : DateTimeOffset.UtcNow;

            var model = new BankAccountModel
            {
                Id = id,
                BankCode = bankMeta.Code,
                BankName = bankName,
                Bin = bankMeta.Bin,
                AccountNumber = accountNumber,
                AccountName = accountName,
                Branch = (input.Branch ?? "").Trim(),
                Label = (input.Label ?? "").Trim(),
                QrTemplate = template,
                CustomQrImage = customQr,
                IsDefault = isDefault,
                IsActive = isActive,
                CreatedAt = createdAt
            };

            var element = ToElement(model);
            if (existing != null) existing.ReplaceWith(element);
            else root.Add(element);

            EnsureSingleActiveDefault(root);

            var check = ValidateBeforeSave(doc);
            if (!check.IsValid)
            {
                return (false, $"Dữ liệu vi phạm lược đồ {SchemaName}: {check.Errors.FirstOrDefault()?.Message}", null);
            }

            PrivateXmlStore.Save(doc, _xmlPath);

            if (!string.IsNullOrWhiteSpace(previousImage) && !string.Equals(previousImage, customQr, StringComparison.OrdinalIgnoreCase))
            {
                TryDeleteManagedQrFile(previousImage);
            }

            return (true, existing != null ? $"Đã cập nhật tài khoản {model.BankName} ({model.AccountNumber})." : $"Đã thêm tài khoản nhận QR {model.BankName} ({model.AccountNumber}).", model);
        }
    }

    public (bool Success, string Message) SetDefault(string id)
    {
        lock (PrivateXmlStore.Gate)
        {
            EnsureFileExists();
            var doc = XDocument.Load(_xmlPath);
            var root = doc.Root!;
            var target = root.Elements("BankAccount").FirstOrDefault(x => string.Equals((string?)x.Attribute("id"), id, StringComparison.OrdinalIgnoreCase));
            if (target == null) return (false, "Không tìm thấy tài khoản ngân hàng.");

            foreach (var el in root.Elements("BankAccount"))
            {
                el.SetElementValue("IsDefault", el == target ? "true" : "false");
            }
            target.SetElementValue("IsActive", "true");

            var check = ValidateBeforeSave(doc);
            if (!check.IsValid) return (false, check.Errors.FirstOrDefault()?.Message ?? "Lỗi XSD.");

            PrivateXmlStore.Save(doc, _xmlPath);
            return (true, $"Đã đặt {(string?)target.Element("BankName")} ({(string?)target.Element("AccountNumber")}) làm tài khoản QR mặc định.");
        }
    }

    public (bool Success, string Message) ToggleActive(string id)
    {
        lock (PrivateXmlStore.Gate)
        {
            EnsureFileExists();
            var doc = XDocument.Load(_xmlPath);
            var root = doc.Root!;
            var target = root.Elements("BankAccount").FirstOrDefault(x => string.Equals((string?)x.Attribute("id"), id, StringComparison.OrdinalIgnoreCase));
            if (target == null) return (false, "Không tìm thấy tài khoản ngân hàng.");

            var next = !((bool?)target.Element("IsActive") ?? true);
            target.SetElementValue("IsActive", next ? "true" : "false");
            if (!next) target.SetElementValue("IsDefault", "false");

            EnsureSingleActiveDefault(root);

            var check = ValidateBeforeSave(doc);
            if (!check.IsValid) return (false, check.Errors.FirstOrDefault()?.Message ?? "Lỗi XSD.");

            PrivateXmlStore.Save(doc, _xmlPath);
            return (true, next ? "Đã bật hiển thị tài khoản QR này." : "Đã tạm ẩn tài khoản QR này.");
        }
    }

    public (bool Success, string Message) Delete(string id)
    {
        lock (PrivateXmlStore.Gate)
        {
            EnsureFileExists();
            var doc = XDocument.Load(_xmlPath);
            var root = doc.Root!;
            var target = root.Elements("BankAccount").FirstOrDefault(x => string.Equals((string?)x.Attribute("id"), id, StringComparison.OrdinalIgnoreCase));
            if (target == null) return (false, "Không tìm thấy tài khoản ngân hàng.");

            var oldImage = (string?)target.Element("CustomQrImage") ?? "";
            target.Remove();
            EnsureSingleActiveDefault(root);

            var check = ValidateBeforeSave(doc);
            if (!check.IsValid) return (false, check.Errors.FirstOrDefault()?.Message ?? "Lỗi XSD.");

            PrivateXmlStore.Save(doc, _xmlPath);
            TryDeleteManagedQrFile(oldImage);
            return (true, "Đã xóa tài khoản ngân hàng khỏi danh sách QR.");
        }
    }

    public async Task<(bool Success, string? RelativePath, string? Error)> SaveUploadedQrImageAsync(IFormFile file)
    {
        const long maxBytes = 2 * 1024 * 1024; // 2 MB
        if (file.Length == 0) return (true, null, null);
        if (file.Length > maxBytes) return (false, null, "Ảnh QR vượt quá giới hạn 2 MB.");

        var ext = Path.GetExtension(file.FileName).ToLowerInvariant();
        if (ext is not (".png" or ".jpg" or ".jpeg" or ".webp"))
        {
            return (false, null, "Chỉ hỗ trợ tệp ảnh QR định dạng PNG, JPG hoặc WebP.");
        }

        // Verify file magic bytes so non-image payloads cannot be uploaded
        byte[] header = new byte[12];
        int read;
        await using (var s = file.OpenReadStream())
        {
            read = await s.ReadAsync(header.AsMemory(0, header.Length));
        }
        bool validMagic =
            (read >= 8 && header[0] == 0x89 && header[1] == 0x50 && header[2] == 0x4E && header[3] == 0x47) // PNG
            || (read >= 3 && header[0] == 0xFF && header[1] == 0xD8 && header[2] == 0xFF) // JPEG
            || (read >= 12 && Encoding.ASCII.GetString(header, 0, 4) == "RIFF" && Encoding.ASCII.GetString(header, 8, 4) == "WEBP"); // WebP

        if (!validMagic) return (false, null, "Nội dung tệp tải lên không phải ảnh hợp lệ.");

        var qrFolder = Path.Combine(_webRootPath, "images", "qr");
        Directory.CreateDirectory(qrFolder);
        var safeName = $"qr-{DateTimeOffset.UtcNow:yyyyMMddHHmmss}-{Guid.NewGuid():N}"[..36] + ext;
        var fullPath = Path.Combine(qrFolder, safeName);

        await using (var outStream = File.Create(fullPath))
        {
            await file.CopyToAsync(outStream);
        }

        return (true, $"/images/qr/{safeName}", null);
    }

    private void TryDeleteManagedQrFile(string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath) || !relativePath.StartsWith("/images/qr/", StringComparison.OrdinalIgnoreCase)) return;
        try
        {
            var fileName = Path.GetFileName(relativePath);
            var full = Path.Combine(_webRootPath, "images", "qr", fileName);
            if (File.Exists(full)) File.Delete(full);
        }
        catch (IOException) { }
    }

    private void EnsureFileExists()
    {
        if (File.Exists(_xmlPath)) return;
        Directory.CreateDirectory(Path.GetDirectoryName(_xmlPath)!);
        PrivateXmlStore.Save(new XDocument(new XElement(RootName)), _xmlPath);
    }

    private ValidationResultModel ValidateBeforeSave(XDocument doc) =>
        File.Exists(_xsdPath)
            ? _validation.ValidateXmlContent("<?xml version=\"1.0\" encoding=\"utf-8\"?>\n" + doc.ToString(), _xsdPath)
            : new ValidationResultModel { IsValid = true };

    private static void EnsureSingleActiveDefault(XElement root)
    {
        var active = root.Elements("BankAccount").Where(x => (bool?)x.Element("IsActive") == true).ToList();
        if (active.Count == 0)
        {
            foreach (var el in root.Elements("BankAccount")) el.SetElementValue("IsDefault", "false");
            return;
        }
        var currentDefaults = active.Where(x => (bool?)x.Element("IsDefault") == true).ToList();
        if (currentDefaults.Count == 1) return;
        foreach (var el in root.Elements("BankAccount")) el.SetElementValue("IsDefault", "false");
        (currentDefaults.FirstOrDefault() ?? active[0]).SetElementValue("IsDefault", "true");
    }

    private static string GenerateId(XElement root, string bankCode)
    {
        var prefix = Regex.Replace(bankCode.ToUpperInvariant(), @"[^A-Z0-9]", "");
        if (string.IsNullOrEmpty(prefix)) prefix = "CUSTOM";
        int seq = root.Elements("BankAccount").Count() + 1;
        string candidate;
        do
        {
            candidate = $"BANK-{prefix}-{seq:D2}";
            seq++;
        } while (root.Elements("BankAccount").Any(x => string.Equals((string?)x.Attribute("id"), candidate, StringComparison.OrdinalIgnoreCase)));
        return candidate;
    }

    private static string NormalizeAccountHolder(string? name) =>
        Regex.Replace((name ?? "").Trim(), @"\s+", " ").ToUpperInvariant();

    private static XElement ToElement(BankAccountModel m) => new("BankAccount",
        new XAttribute("id", m.Id),
        new XElement("BankCode", m.BankCode),
        new XElement("BankName", m.BankName),
        new XElement("Bin", m.Bin),
        new XElement("AccountNumber", m.AccountNumber),
        new XElement("AccountName", m.AccountName),
        new XElement("Branch", m.Branch),
        new XElement("Label", m.Label),
        new XElement("QrTemplate", m.QrTemplate),
        new XElement("CustomQrImage", m.CustomQrImage),
        new XElement("IsDefault", m.IsDefault ? "true" : "false"),
        new XElement("IsActive", m.IsActive ? "true" : "false"),
        new XElement("CreatedAt", m.CreatedAt.ToString("O")));

    private static BankAccountModel Map(XElement x) => new()
    {
        Id = (string?)x.Attribute("id") ?? "",
        BankCode = (string?)x.Element("BankCode") ?? "MB",
        BankName = (string?)x.Element("BankName") ?? "",
        Bin = (string?)x.Element("Bin") ?? "",
        AccountNumber = (string?)x.Element("AccountNumber") ?? "",
        AccountName = (string?)x.Element("AccountName") ?? "",
        Branch = (string?)x.Element("Branch") ?? "",
        Label = (string?)x.Element("Label") ?? "",
        QrTemplate = (string?)x.Element("QrTemplate") ?? "compact2",
        CustomQrImage = (string?)x.Element("CustomQrImage") ?? "",
        IsDefault = (bool?)x.Element("IsDefault") ?? false,
        IsActive = (bool?)x.Element("IsActive") ?? true,
        CreatedAt = DateTimeOffset.TryParse((string?)x.Element("CreatedAt"), out var dt) ? dt : DateTimeOffset.UtcNow
    };
}
