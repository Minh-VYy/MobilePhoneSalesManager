using System.Text;
using System.Text.RegularExpressions;
using MongoDB.Driver;
using QuanLyBanDienThoai.Models;

namespace QuanLyBanDienThoai.Services;

/// <summary>Quản lý danh sách tài khoản ngân hàng nhận VietQR trên MongoDB (Collection: bank_accounts).</summary>
public sealed class BankAccountService(MongoDbContext db, IWebHostEnvironment env)
{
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

    public List<BankAccountModel> GetAll() => db.BankAccounts
        .Find(FilterDefinition<BankAccountDocument>.Empty)
        .ToList()
        .Select(Map)
        .OrderByDescending(x => x.IsDefault)
        .ThenByDescending(x => x.IsActive)
        .ThenBy(x => x.CreatedAt)
        .ToList();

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
            return (false, "Số tài khoản phải gồm 4–32 ký tự chữ hoặc số (không khoảng trắng).", null);

        var accountName = Regex.Replace((input.AccountName ?? "").Trim(), @"\s+", " ").ToUpperInvariant();
        if (accountName.Length < 2)
            return (false, "Tên chủ tài khoản không hợp lệ.", null);

        var template = input.QrTemplate is "compact2" or "compact" or "qr_only" or "print" ? input.QrTemplate : "compact2";

        lock (MongoDbContext.SyncLock)
        {
            var all = db.BankAccounts.Find(FilterDefinition<BankAccountDocument>.Empty).ToList();
            var editingId = (input.Id ?? "").Trim();
            var existing = string.IsNullOrEmpty(editingId)
                ? null
                : all.FirstOrDefault(x => x.Id.Equals(editingId, StringComparison.OrdinalIgnoreCase));

            var previousImage = existing?.CustomQrImage ?? "";
            var customQr = newUploadedQrPath != null
                ? newUploadedQrPath
                : input.RemoveCustomQrImage ? "" : previousImage;

            if (bankMeta.Code == "OTHER" && string.IsNullOrWhiteSpace(customQr))
                return (false, "Khi chọn 'Ngân hàng / Ví khác', vui lòng tải lên ảnh mã QR của bạn.", null);

            var isDefault = input.IsDefault;
            var isActive = input.IsActive;
            if (isDefault && !isActive) isActive = true;

            if (all.Count == 0 || (existing == null && !all.Any(x => x.IsDefault && x.IsActive)))
            {
                if (isActive) isDefault = true;
            }

            if (isDefault)
            {
                db.BankAccounts.UpdateMany(FilterDefinition<BankAccountDocument>.Empty,
                    Builders<BankAccountDocument>.Update.Set(x => x.IsDefault, false));
            }

            var id = existing?.Id ?? GenerateId(all, bankMeta.Code);
            var doc = new BankAccountDocument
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
                CreatedAt = existing?.CreatedAt ?? DateTime.UtcNow
            };

            db.BankAccounts.ReplaceOne(x => x.Id == id, doc, new ReplaceOptions { IsUpsert = true });
            EnsureSingleActiveDefault();

            if (!string.IsNullOrWhiteSpace(previousImage) && !string.Equals(previousImage, customQr, StringComparison.OrdinalIgnoreCase))
                TryDeleteManagedQrFile(previousImage);

            return (true, existing != null
                ? $"Đã cập nhật tài khoản {doc.BankName} ({doc.AccountNumber})."
                : $"Đã thêm tài khoản nhận QR {doc.BankName} ({doc.AccountNumber}).", Map(doc));
        }
    }

    public (bool Success, string Message) SetDefault(string id)
    {
        lock (MongoDbContext.SyncLock)
        {
            var target = db.BankAccounts.Find(x => x.Id == id).FirstOrDefault();
            if (target == null) return (false, "Không tìm thấy tài khoản ngân hàng.");

            db.BankAccounts.UpdateMany(FilterDefinition<BankAccountDocument>.Empty,
                Builders<BankAccountDocument>.Update.Set(x => x.IsDefault, false));
            db.BankAccounts.UpdateOne(x => x.Id == target.Id,
                Builders<BankAccountDocument>.Update.Set(x => x.IsDefault, true).Set(x => x.IsActive, true));
            return (true, $"Đã đặt {target.BankName} ({target.AccountNumber}) làm tài khoản QR mặc định.");
        }
    }

    public (bool Success, string Message) ToggleActive(string id)
    {
        lock (MongoDbContext.SyncLock)
        {
            var target = db.BankAccounts.Find(x => x.Id == id).FirstOrDefault();
            if (target == null) return (false, "Không tìm thấy tài khoản ngân hàng.");

            var next = !target.IsActive;
            var update = Builders<BankAccountDocument>.Update.Set(x => x.IsActive, next);
            if (!next) update = update.Set(x => x.IsDefault, false);
            db.BankAccounts.UpdateOne(x => x.Id == target.Id, update);
            EnsureSingleActiveDefault();
            return (true, next ? "Đã bật hiển thị tài khoản QR này." : "Đã tạm ẩn tài khoản QR này.");
        }
    }

    public (bool Success, string Message) Delete(string id)
    {
        lock (MongoDbContext.SyncLock)
        {
            var target = db.BankAccounts.Find(x => x.Id == id).FirstOrDefault();
            if (target == null) return (false, "Không tìm thấy tài khoản ngân hàng.");

            db.BankAccounts.DeleteOne(x => x.Id == target.Id);
            EnsureSingleActiveDefault();
            TryDeleteManagedQrFile(target.CustomQrImage);
            return (true, "Đã xóa tài khoản ngân hàng khỏi danh sách QR.");
        }
    }

    public async Task<(bool Success, string? RelativePath, string? Error)> SaveUploadedQrImageAsync(IFormFile file)
    {
        const long maxBytes = 2 * 1024 * 1024;
        if (file.Length == 0) return (true, null, null);
        if (file.Length > maxBytes) return (false, null, "Ảnh QR vượt quá giới hạn 2 MB.");

        var ext = Path.GetExtension(file.FileName).ToLowerInvariant();
        if (ext is not (".png" or ".jpg" or ".jpeg" or ".webp"))
            return (false, null, "Chỉ hỗ trợ tệp ảnh QR định dạng PNG, JPG hoặc WebP.");

        byte[] header = new byte[12];
        int read;
        await using (var s = file.OpenReadStream())
            read = await s.ReadAsync(header.AsMemory(0, header.Length));

        bool validMagic =
            (read >= 8 && header[0] == 0x89 && header[1] == 0x50 && header[2] == 0x4E && header[3] == 0x47)
            || (read >= 3 && header[0] == 0xFF && header[1] == 0xD8 && header[2] == 0xFF)
            || (read >= 12 && Encoding.ASCII.GetString(header, 0, 4) == "RIFF" && Encoding.ASCII.GetString(header, 8, 4) == "WEBP");

        if (!validMagic) return (false, null, "Nội dung tệp tải lên không phải ảnh hợp lệ.");

        var qrFolder = Path.Combine(env.WebRootPath, "images", "qr");
        Directory.CreateDirectory(qrFolder);
        var safeName = $"qr-{DateTimeOffset.UtcNow:yyyyMMddHHmmss}-{Guid.NewGuid():N}"[..36] + ext;
        var fullPath = Path.Combine(qrFolder, safeName);

        await using (var outStream = File.Create(fullPath))
            await file.CopyToAsync(outStream);

        return (true, $"/images/qr/{safeName}", null);
    }

    private void TryDeleteManagedQrFile(string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath) || !relativePath.StartsWith("/images/qr/", StringComparison.OrdinalIgnoreCase)) return;
        try
        {
            var full = Path.Combine(env.WebRootPath, "images", "qr", Path.GetFileName(relativePath));
            if (File.Exists(full)) File.Delete(full);
        }
        catch (IOException) { }
    }

    private void EnsureSingleActiveDefault()
    {
        var all = db.BankAccounts.Find(FilterDefinition<BankAccountDocument>.Empty).ToList();
        var active = all.Where(x => x.IsActive).ToList();
        if (active.Count == 0)
        {
            db.BankAccounts.UpdateMany(FilterDefinition<BankAccountDocument>.Empty,
                Builders<BankAccountDocument>.Update.Set(x => x.IsDefault, false));
            return;
        }
        var currentDefaults = active.Where(x => x.IsDefault).ToList();
        if (currentDefaults.Count == 1) return;

        db.BankAccounts.UpdateMany(FilterDefinition<BankAccountDocument>.Empty,
            Builders<BankAccountDocument>.Update.Set(x => x.IsDefault, false));
        var chosen = currentDefaults.FirstOrDefault() ?? active[0];
        db.BankAccounts.UpdateOne(x => x.Id == chosen.Id,
            Builders<BankAccountDocument>.Update.Set(x => x.IsDefault, true));
    }

    private static string GenerateId(List<BankAccountDocument> existing, string bankCode)
    {
        var prefix = Regex.Replace(bankCode.ToUpperInvariant(), @"[^A-Z0-9]", "");
        if (string.IsNullOrEmpty(prefix)) prefix = "CUSTOM";
        int seq = existing.Count + 1;
        string candidate;
        do
        {
            candidate = $"BANK-{prefix}-{seq:D2}";
            seq++;
        } while (existing.Any(x => x.Id.Equals(candidate, StringComparison.OrdinalIgnoreCase)));
        return candidate;
    }

    private static BankAccountModel Map(BankAccountDocument d) => new()
    {
        Id = d.Id,
        BankCode = d.BankCode,
        BankName = d.BankName,
        Bin = d.Bin,
        AccountNumber = d.AccountNumber,
        AccountName = d.AccountName,
        Branch = d.Branch,
        Label = d.Label,
        QrTemplate = d.QrTemplate,
        CustomQrImage = d.CustomQrImage,
        IsDefault = d.IsDefault,
        IsActive = d.IsActive,
        CreatedAt = new DateTimeOffset(DateTime.SpecifyKind(d.CreatedAt, DateTimeKind.Utc))
    };
}
