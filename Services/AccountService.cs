using System.Security.Cryptography;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using MongoDB.Driver;
using QuanLyBanDienThoai.Models;

namespace QuanLyBanDienThoai.Services;

/// <summary>Quản lý tài khoản, xác thực băm mật khẩu và phân quyền trên MongoDB (Collection: accounts).</summary>
public sealed class AccountService
{
    private readonly MongoDbContext _db;
    private readonly PasswordHasher<AccountRecord> _hasher = new(Options.Create(new PasswordHasherOptions { IterationCount = 210_000 }));
    private readonly string _dummyHash;

    public AccountService(MongoDbContext db)
    {
        _db = db;
        _dummyHash = _hasher.HashPassword(new(), Guid.NewGuid().ToString());
        EnsureSetupKeyIfNoAdmin();
    }

    public string SetupKeyPath => _db.DataPathFor("AdminSetup.key");
    public bool HasAdmin => _db.Accounts.Find(x => x.Role == "Admin").Any();
    public int CustomerCount => (int)_db.Accounts.CountDocuments(x => x.Role == "User");

    public void EnsureSetupKeyIfNoAdmin()
    {
        lock (MongoDbContext.SyncLock)
        {
            if (!HasAdmin && !File.Exists(SetupKeyPath))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(SetupKeyPath)!);
                File.WriteAllText(SetupKeyPath, Convert.ToHexString(RandomNumberGenerator.GetBytes(32)));
            }
        }
    }

    public List<AdminCustomer> Customers() => _db.Accounts
        .Find(x => x.Role == "User")
        .SortByDescending(x => x.CreatedAt)
        .ToList()
        .Select(x => new AdminCustomer(x.Id, x.Username, x.FullName, x.Email, x.Phone, x.Address, new DateTimeOffset(DateTime.SpecifyKind(x.CreatedAt, DateTimeKind.Utc))))
        .ToList();

    public AccountRecord? Find(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        var doc = _db.Accounts.Find(x => x.Id == id).FirstOrDefault();
        return doc == null ? null : Map(doc);
    }

    public AccountRecord? Authenticate(string username, string password)
    {
        var key = (username ?? "").Trim().ToLowerInvariant();
        var doc = _db.Accounts.Find(x => x.UsernameLower == key || x.EmailLower == key).FirstOrDefault();
        if (doc == null)
        {
            _hasher.VerifyHashedPassword(new(), _dummyHash, password);
            return null;
        }

        if (doc.LockedUntil.HasValue && doc.LockedUntil.Value > DateTime.UtcNow)
            return null;

        var account = Map(doc);
        var result = _hasher.VerifyHashedPassword(account, account.PasswordHash, password);
        if (result == PasswordVerificationResult.Failed)
        {
            var failures = doc.Failures + 1;
            var update = failures >= 5
                ? Builders<AccountDocument>.Update.Set(x => x.Failures, 0).Set(x => x.LockedUntil, DateTime.UtcNow.AddMinutes(15))
                : Builders<AccountDocument>.Update.Set(x => x.Failures, failures);
            _db.Accounts.UpdateOne(x => x.Id == doc.Id, update);
            return null;
        }

        var resetUpdate = Builders<AccountDocument>.Update
            .Set(x => x.Failures, 0)
            .Set(x => x.LockedUntil, (DateTime?)null);
        if (result == PasswordVerificationResult.SuccessRehashNeeded)
        {
            var rehashed = _hasher.HashPassword(account, password);
            resetUpdate = resetUpdate.Set(x => x.PasswordHash, rehashed);
            account.PasswordHash = rehashed;
        }
        _db.Accounts.UpdateOne(x => x.Id == doc.Id, resetUpdate);
        return account;
    }

    public string? Register(RegisterInput input, bool admin = false, string? setupKey = null)
    {
        lock (MongoDbContext.SyncLock)
        {
            if (admin && (HasAdmin || !File.Exists(SetupKeyPath) || !CryptographicOperations.FixedTimeEquals(
                SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(setupKey ?? "")),
                SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(File.ReadAllText(SetupKeyPath).Trim())))))
                return "Mã khởi tạo không hợp lệ hoặc quản trị viên đã được tạo.";

            var userLower = input.Username.Trim().ToLowerInvariant();
            var emailLower = input.Email.Trim().ToLowerInvariant();
            if (_db.Accounts.Find(x => x.UsernameLower == userLower || x.EmailLower == emailLower).Any())
                return "Tên đăng nhập hoặc email đã được sử dụng.";

            var account = new AccountRecord { Id = Guid.NewGuid().ToString("N") };
            var doc = new AccountDocument
            {
                Id = account.Id,
                Username = input.Username.Trim(),
                UsernameLower = userLower,
                FullName = input.FullName.Trim(),
                Email = input.Email.Trim(),
                EmailLower = emailLower,
                Phone = input.Phone.Trim(),
                Address = (input.Address ?? "").Trim(),
                Role = admin ? "Admin" : "User",
                SecurityStamp = Guid.NewGuid().ToString("N"),
                PasswordHash = _hasher.HashPassword(account, input.Password),
                CreatedAt = DateTime.UtcNow,
                Failures = 0
            };

            _db.Accounts.InsertOne(doc);
            if (admin && File.Exists(SetupKeyPath)) File.Delete(SetupKeyPath);
            return null;
        }
    }

    public string? UpdateProfile(string id, ProfileInput input)
    {
        lock (MongoDbContext.SyncLock)
        {
            var emailLower = input.Email.Trim().ToLowerInvariant();
            if (_db.Accounts.Find(x => x.Id != id && x.EmailLower == emailLower).Any())
                return "Email đã được sử dụng.";

            var update = Builders<AccountDocument>.Update
                .Set(x => x.FullName, input.FullName.Trim())
                .Set(x => x.Email, input.Email.Trim())
                .Set(x => x.EmailLower, emailLower)
                .Set(x => x.Phone, input.Phone.Trim())
                .Set(x => x.Address, (input.Address ?? "").Trim());
            _db.Accounts.UpdateOne(x => x.Id == id, update);
            return null;
        }
    }

    public bool ChangePassword(string id, string currentPassword, string password)
    {
        lock (MongoDbContext.SyncLock)
        {
            var doc = _db.Accounts.Find(x => x.Id == id).FirstOrDefault();
            if (doc == null) return false;
            var account = Map(doc);
            if (_hasher.VerifyHashedPassword(account, account.PasswordHash, currentPassword) == PasswordVerificationResult.Failed)
                return false;

            var update = Builders<AccountDocument>.Update
                .Set(x => x.PasswordHash, _hasher.HashPassword(account, password))
                .Set(x => x.SecurityStamp, Guid.NewGuid().ToString("N"));
            _db.Accounts.UpdateOne(x => x.Id == id, update);
            return true;
        }
    }

    private static AccountRecord Map(AccountDocument d) => new()
    {
        Id = d.Id,
        Username = d.Username,
        FullName = d.FullName,
        Email = d.Email,
        Phone = d.Phone,
        Address = d.Address,
        Role = d.Role,
        PasswordHash = d.PasswordHash,
        SecurityStamp = d.SecurityStamp
    };
}
