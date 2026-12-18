using System.Text.RegularExpressions;
using MongoDB.Bson;
using MongoDB.Driver;
using QuanLyBanDienThoai.Models;

namespace QuanLyBanDienThoai.Services;

/// <summary>Quản lý danh mục sản phẩm điện thoại trên MongoDB (Collection: products).</summary>
public sealed class DienThoaiService(MongoDbContext db)
{
    public List<DienThoaiModel> GetAll()
    {
        return db.Products.Find(FilterDefinition<ProductDocument>.Empty)
            .ToList()
            .Select(MapToModel)
            .ToList();
    }

    public DienThoaiModel? GetById(string maSp)
    {
        if (string.IsNullOrWhiteSpace(maSp)) return null;
        var doc = FindByIdIgnoreCase(maSp);
        return doc != null ? MapToModel(doc) : null;
    }

    public List<DienThoaiModel> SearchAndFilter(string? keyword, string? maHang, decimal? minGia, decimal? maxGia)
    {
        var fb = Builders<ProductDocument>.Filter;
        var filters = new List<FilterDefinition<ProductDocument>>();

        if (!string.IsNullOrWhiteSpace(maHang) && !maHang.Equals("ALL", StringComparison.OrdinalIgnoreCase))
        {
            if (!Regex.IsMatch(maHang, "^[a-zA-Z0-9_-]{1,30}$")) return [];
            filters.Add(fb.Eq(x => x.MaHang, maHang.Trim().ToUpperInvariant()));
        }

        if (minGia.HasValue) filters.Add(fb.Gte(x => x.GiaBan, minGia.Value));
        if (maxGia.HasValue) filters.Add(fb.Lte(x => x.GiaBan, maxGia.Value));

        if (!string.IsNullOrWhiteSpace(keyword))
        {
            var escaped = Regex.Escape(keyword.Trim());
            var rx = new BsonRegularExpression(escaped, "i");
            filters.Add(fb.Or(
                fb.Regex(x => x.TenSP, rx),
                fb.Regex(x => x.MaSP, rx),
                fb.Regex(x => x.TenHang, rx),
                fb.Regex(x => x.MoTa, rx),
                fb.Regex("thongSo.chip", rx)));
        }

        var combined = filters.Count == 0 ? fb.Empty : fb.And(filters);
        return db.Products.Find(combined).ToList().Select(MapToModel).ToList();
    }

    public (bool Success, string Message, ValidationResultModel? Validation) Add(DienThoaiModel model)
    {
        lock (MongoDbContext.SyncLock)
        {
            if (string.IsNullOrWhiteSpace(model.MaSP))
            {
                int maxId = 0;
                foreach (var code in db.Products.Find(FilterDefinition<ProductDocument>.Empty).Project(x => x.MaSP).ToList())
                {
                    if (code.StartsWith("SP", StringComparison.OrdinalIgnoreCase) && int.TryParse(code[2..], out int idVal) && idVal > maxId)
                        maxId = idVal;
                }
                model.MaSP = $"SP{(maxId + 1):D3}";
            }
            else
            {
                model.MaSP = model.MaSP.Trim().ToUpperInvariant();
            }

            if (FindByIdIgnoreCase(model.MaSP) != null)
                return (false, $"Mã sản phẩm '{model.MaSP}' đã tồn tại trong MongoDB.", null);

            var doc = MapToDocument(model, existing: null);
            try
            {
                db.Products.InsertOne(doc);
                return (true, "Thêm sản phẩm điện thoại mới vào MongoDB thành công!",
                    new ValidationResultModel { CollectionName = MongoSchemaCatalog.Products, IsValid = true });
            }
            catch (MongoWriteException ex)
            {
                return (false, "Dữ liệu sản phẩm vi phạm ràng buộc $jsonSchema hoặc khóa duy nhất trong MongoDB!",
                    new ValidationResultModel
                    {
                        CollectionName = MongoSchemaCatalog.Products,
                        IsValid = false,
                        Errors = [new SchemaValidationError { Field = "products", Message = ex.WriteError?.Message ?? ex.Message }]
                    });
            }
        }
    }

    public (bool Success, string Message, ValidationResultModel? Validation) Update(DienThoaiModel model)
    {
        lock (MongoDbContext.SyncLock)
        {
            var registered = db.StockUnits.CountDocuments(x => x.ProductId == model.MaSP && x.Status == "Available");
            if (model.SoLuongTon < registered)
                return (false, $"Có {registered} máy đã gắn IMEI/serial còn trong kho. Không thể đặt tồn kho thấp hơn số máy này.", null);

            var existing = FindByIdIgnoreCase(model.MaSP);
            if (existing == null)
                return (false, $"Không tìm thấy sản phẩm có mã '{model.MaSP}'.", null);

            model.MaSP = existing.MaSP;
            var updated = MapToDocument(model, existing);
            try
            {
                db.Products.ReplaceOne(x => x.MaSP == existing.MaSP, updated);
                return (true, "Cập nhật sản phẩm điện thoại trong MongoDB thành công!",
                    new ValidationResultModel { CollectionName = MongoSchemaCatalog.Products, IsValid = true });
            }
            catch (MongoWriteException ex)
            {
                return (false, "Cập nhật thất bại do dữ liệu vi phạm ràng buộc $jsonSchema!",
                    new ValidationResultModel
                    {
                        CollectionName = MongoSchemaCatalog.Products,
                        IsValid = false,
                        Errors = [new SchemaValidationError { Field = "products", Message = ex.WriteError?.Message ?? ex.Message }]
                    });
            }
        }
    }

    public bool Delete(string maSp)
    {
        lock (MongoDbContext.SyncLock)
        {
            var existing = FindByIdIgnoreCase(maSp);
            if (existing == null) return false;

            var hasActiveUnits = db.StockUnits.Find(x =>
                x.ProductId == existing.MaSP && (x.Status == "Available" || x.Status == "Reserved")).Any();
            if (hasActiveUnits) return false;

            var res = db.Products.DeleteOne(x => x.MaSP == existing.MaSP);
            return res.DeletedCount > 0;
        }
    }

    public bool UpdateStock(string maSp, int quantitySold)
    {
        if (quantitySold < 0) return false;
        lock (MongoDbContext.SyncLock)
        {
            var existing = FindByIdIgnoreCase(maSp);
            if (existing == null || existing.SoLuongTon < quantitySold) return false;

            var filter = Builders<ProductDocument>.Filter.And(
                Builders<ProductDocument>.Filter.Eq(x => x.MaSP, existing.MaSP),
                Builders<ProductDocument>.Filter.Gte(x => x.SoLuongTon, quantitySold));
            var update = Builders<ProductDocument>.Update
                .Inc(x => x.SoLuongTon, -quantitySold)
                .Set(x => x.UpdatedAt, DateTime.UtcNow);
            var res = db.Products.UpdateOne(filter, update);
            return res.ModifiedCount > 0;
        }
    }

    public (bool Success, int NewStock, string Message) Restock(string maSp, int quantityToAdd)
    {
        if (quantityToAdd < 1 || quantityToAdd > 1000)
            return (false, 0, "Số lượng nhập thêm phải từ 1 đến 1.000 máy.");

        lock (MongoDbContext.SyncLock)
        {
            var existing = FindByIdIgnoreCase(maSp);
            if (existing == null) return (false, 0, $"Không tìm thấy sản phẩm mã {maSp}.");

            var updated = db.Products.FindOneAndUpdate(
                Builders<ProductDocument>.Filter.Eq(x => x.MaSP, existing.MaSP),
                Builders<ProductDocument>.Update
                    .Inc(x => x.SoLuongTon, quantityToAdd)
                    .Set(x => x.UpdatedAt, DateTime.UtcNow),
                new FindOneAndUpdateOptions<ProductDocument> { ReturnDocument = ReturnDocument.After });

            var newStock = updated?.SoLuongTon ?? existing.SoLuongTon + quantityToAdd;
            return (true, newStock, $"Đã nhập thêm {quantityToAdd} máy cho {existing.MaSP} (tồn hiện tại: {newStock} máy).");
        }
    }

    internal ProductDocument? FindByIdIgnoreCase(string maSp)
    {
        var exact = db.Products.Find(x => x.MaSP == maSp).FirstOrDefault();
        if (exact != null) return exact;
        var rx = new BsonRegularExpression($"^{Regex.Escape(maSp.Trim())}$", "i");
        return db.Products.Find(Builders<ProductDocument>.Filter.Regex(x => x.MaSP, rx)).FirstOrDefault();
    }

    internal static DienThoaiModel MapToModel(ProductDocument d) => new()
    {
        MaSP = d.MaSP,
        TenSP = d.TenSP,
        MaHang = d.MaHang,
        TenHang = d.TenHang,
        GiaBan = d.GiaBan,
        SoLuongTon = d.SoLuongTon,
        ThongSo = new ThongSoKyThuatModel
        {
            ManHinh = d.ThongSo.ManHinh,
            RAM = d.ThongSo.RAM,
            BoNhoTrong = d.ThongSo.BoNhoTrong,
            Pin = d.ThongSo.Pin,
            Chip = d.ThongSo.Chip
        },
        HinhAnh = d.HinhAnh,
        MoTa = d.MoTa,
        ModelSeries = d.Variant.ModelSeries,
        IsFeatured = d.Variant.IsFeatured
    };

    private static ProductDocument MapToDocument(DienThoaiModel m, ProductDocument? existing)
    {
        var maHang = (m.MaHang ?? "OTHER").Trim().ToUpperInvariant();
        var variant = existing?.Variant ?? new ProductVariantDoc
        {
            CategoryId = maHang == "APPLE" ? "CAT-IPHONE" : $"CAT-{maHang}",
            ModelSeries = m.TenSP.Split(" - ", 2)[0].Trim(),
            ConditionType = "New",
            ConditionGrade = "100%",
            ConditionDescription = "Sản phẩm chính hãng nguyên bản.",
            WarrantyMonths = 12,
            ColorName = "Mặc định",
            ColorCode = "#173453",
            PrimaryImage = m.HinhAnh,
            OriginalPrice = m.GiaBan,
            Sku = m.MaSP,
            ScreenSize = m.ThongSo.ManHinh,
            RAM = m.ThongSo.RAM,
            Storage = m.ThongSo.BoNhoTrong,
            Battery = m.ThongSo.Pin
        };

        variant.ScreenSize = m.ThongSo.ManHinh;
        variant.RAM = m.ThongSo.RAM;
        variant.Battery = m.ThongSo.Pin;
        if (string.IsNullOrWhiteSpace(variant.PrimaryImage)) variant.PrimaryImage = m.HinhAnh;

        return new ProductDocument
        {
            MaSP = m.MaSP,
            TenSP = m.TenSP.Trim(),
            MaHang = maHang,
            TenHang = m.TenHang.Trim(),
            GiaBan = m.GiaBan,
            SoLuongTon = m.SoLuongTon,
            HinhAnh = m.HinhAnh.Trim(),
            MoTa = (m.MoTa ?? "").Trim(),
            ThongSo = new ProductSpecsDoc
            {
                ManHinh = m.ThongSo.ManHinh.Trim(),
                RAM = m.ThongSo.RAM.Trim(),
                BoNhoTrong = m.ThongSo.BoNhoTrong.Trim(),
                Pin = m.ThongSo.Pin.Trim(),
                Chip = m.ThongSo.Chip.Trim()
            },
            Variant = variant,
            UpdatedAt = DateTime.UtcNow
        };
    }
}
