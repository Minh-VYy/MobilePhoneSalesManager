using System.Globalization;
using System.Text.RegularExpressions;
using MongoDB.Bson;
using MongoDB.Driver;
using QuanLyBanDienThoai.Models;

namespace QuanLyBanDienThoai.Services;

/// <summary>Đọc/ghi thông tin biến thể (nhúng trong products) và đánh giá sản phẩm (Collection: reviews).</summary>
public sealed class PhoneDetailService(MongoDbContext db, DienThoaiService phones)
{
    public Dictionary<string, string> GetModelSeriesMap()
    {
        return db.Products.Find(FilterDefinition<ProductDocument>.Empty)
            .Project(x => new { x.MaSP, x.Variant.ModelSeries })
            .ToList()
            .ToDictionary(x => x.MaSP, x => x.ModelSeries ?? string.Empty, StringComparer.OrdinalIgnoreCase);
    }

    public PhoneDetailMetadata? GetProductMetadata(string productId)
    {
        var doc = phones.FindByIdIgnoreCase(productId);
        return doc == null ? null : MapMetadata(doc);
    }

    public List<PhoneDetailMetadata> GetVariants(string productId)
    {
        var doc = phones.FindByIdIgnoreCase(productId);
        if (doc == null) return [];

        var series = doc.Variant.ModelSeries;
        if (string.IsNullOrWhiteSpace(series)) return [MapMetadata(doc)];

        var rx = new BsonRegularExpression($"^{Regex.Escape(series.Trim())}$", "i");
        return db.Products.Find(Builders<ProductDocument>.Filter.Regex("variant.modelSeries", rx))
            .ToList()
            .Select(MapMetadata)
            .OrderBy(x => x.ConditionType, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.ColorName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.Sku, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public List<ProductReviewModel> GetReviews(string productId)
    {
        return db.Reviews.Find(x => x.ProductId == productId)
            .SortByDescending(x => x.CreatedAt)
            .ToList()
            .Select(r => new ProductReviewModel
            {
                ProductId = r.ProductId,
                AccountId = r.AccountId,
                OrderId = r.OrderId,
                CustomerName = r.CustomerName,
                Rating = r.Rating,
                Content = r.Content,
                CreatedAt = DateTime.SpecifyKind(r.CreatedAt, DateTimeKind.Utc)
            })
            .ToList();
    }

    public void AddReview(ProductReviewModel review)
    {
        db.Reviews.InsertOne(new ReviewDocument
        {
            Id = Guid.NewGuid().ToString("N"),
            ProductId = review.ProductId,
            AccountId = review.AccountId,
            OrderId = review.OrderId,
            CustomerName = review.CustomerName,
            Rating = review.Rating,
            Content = review.Content,
            CreatedAt = DateTime.UtcNow
        });
    }

    public (bool Success, string Message) SaveVariant(DienThoaiModel phone, AdminVariantInput input)
    {
        lock (MongoDbContext.SyncLock)
        {
            var existing = phones.FindByIdIgnoreCase(phone.MaSP);
            if (existing == null) return (false, "Không tìm thấy sản phẩm trong MongoDB.");

            var image = string.IsNullOrWhiteSpace(input.ImageUrl) ? phone.HinhAnh : input.ImageUrl.Trim();
            var variant = new ProductVariantDoc
            {
                CategoryId = phone.MaHang == "APPLE" ? "CAT-IPHONE" : "CAT-" + phone.MaHang,
                ModelSeries = input.ModelSeries.Trim(),
                ConditionType = input.ConditionType,
                ConditionGrade = input.ConditionGrade.Trim(),
                ConditionDescription = input.ConditionDescription ?? "",
                WarrantyMonths = input.WarrantyMonths,
                ColorName = input.ColorName.Trim(),
                ColorCode = input.ColorCode,
                PrimaryImage = image,
                OriginalPrice = input.OriginalPrice,
                Sku = string.IsNullOrWhiteSpace(input.Sku) ? phone.MaSP : input.Sku.Trim(),
                IsFeatured = existing.Variant.IsFeatured,
                ScreenSize = phone.ThongSo.ManHinh,
                Resolution = input.Resolution ?? "",
                RAM = phone.ThongSo.RAM,
                Storage = input.StorageGB.ToString(CultureInfo.InvariantCulture),
                Battery = phone.ThongSo.Pin,
                ChargingTechnology = input.ChargingTechnology ?? "",
                Camera = input.Camera ?? "",
                Ports = input.Ports ?? "",
                Weight = input.Weight ?? ""
            };

            var update = Builders<ProductDocument>.Update
                .Set(x => x.Variant, variant)
                .Set(x => x.UpdatedAt, DateTime.UtcNow);
            db.Products.UpdateOne(x => x.MaSP == existing.MaSP, update);
            return (true, "Đã cập nhật thông tin phiên bản nhúng vào MongoDB thành công.");
        }
    }

    private static PhoneDetailMetadata MapMetadata(ProductDocument p) => new()
    {
        ProductId = p.MaSP,
        ModelSeries = p.Variant.ModelSeries,
        ConditionType = p.Variant.ConditionType,
        ConditionGrade = p.Variant.ConditionGrade,
        ConditionDescription = p.Variant.ConditionDescription,
        WarrantyMonths = p.Variant.WarrantyMonths,
        ColorName = p.Variant.ColorName,
        ColorCode = p.Variant.ColorCode,
        Image = string.IsNullOrWhiteSpace(p.Variant.PrimaryImage) ? p.HinhAnh : p.Variant.PrimaryImage,
        OriginalPrice = p.Variant.OriginalPrice,
        Sku = string.IsNullOrWhiteSpace(p.Variant.Sku) ? p.MaSP : p.Variant.Sku,
        ScreenSize = string.IsNullOrWhiteSpace(p.Variant.ScreenSize) ? p.ThongSo.ManHinh : p.Variant.ScreenSize,
        Resolution = p.Variant.Resolution,
        RAM = string.IsNullOrWhiteSpace(p.Variant.RAM) ? p.ThongSo.RAM : p.Variant.RAM,
        Storage = string.IsNullOrWhiteSpace(p.Variant.Storage) ? p.ThongSo.BoNhoTrong : p.Variant.Storage,
        Battery = string.IsNullOrWhiteSpace(p.Variant.Battery) ? p.ThongSo.Pin : p.Variant.Battery,
        Camera = p.Variant.Camera,
        ChargingTechnology = p.Variant.ChargingTechnology,
        Ports = p.Variant.Ports,
        Weight = p.Variant.Weight
    };
}
