using MongoDB.Driver;
using QuanLyBanDienThoai.Models;

namespace QuanLyBanDienThoai.Services;

/// <summary>Quản lý Banner quảng cáo trang chủ trên MongoDB (Collection: banners).</summary>
public sealed class QuangCaoService(MongoDbContext db)
{
    public List<QuangCaoModel> GetAll() => db.Banners
        .Find(FilterDefinition<BannerDocument>.Empty)
        .SortBy(x => x.ThuTu)
        .ToList()
        .Select(Map)
        .ToList();

    public List<QuangCaoModel> GetActive() => db.Banners
        .Find(x => x.DangHienThi)
        .SortBy(x => x.ThuTu)
        .ToList()
        .Select(Map)
        .ToList();

    public void Add(QuangCaoModel ad)
    {
        ad.MaQC = Guid.NewGuid().ToString("N");
        db.Banners.InsertOne(ToDoc(ad));
    }

    public bool Update(QuangCaoModel ad)
    {
        var res = db.Banners.ReplaceOne(x => x.MaQC == ad.MaQC, ToDoc(ad));
        return res.MatchedCount > 0;
    }

    public bool SetVisibility(string id, bool enabled)
    {
        var res = db.Banners.UpdateOne(x => x.MaQC == id, Builders<BannerDocument>.Update.Set(x => x.DangHienThi, enabled));
        return res.MatchedCount > 0;
    }

    public bool Delete(string id)
    {
        var res = db.Banners.DeleteOne(x => x.MaQC == id);
        return res.DeletedCount > 0;
    }

    private static BannerDocument ToDoc(QuangCaoModel x) => new()
    {
        MaQC = x.MaQC,
        TieuDe = x.TieuDe.Trim(),
        MoTa = x.MoTa.Trim(),
        HinhAnh = x.HinhAnh.Trim(),
        ThuTu = Math.Max(1, x.ThuTu),
        ThoiGianChuyenGiay = Math.Max(1, x.ThoiGianChuyenGiay),
        DangHienThi = x.DangHienThi,
        PromotionCode = (x.PromotionCode ?? "").Trim()
    };

    private static QuangCaoModel Map(BannerDocument d) => new()
    {
        MaQC = d.MaQC,
        TieuDe = d.TieuDe,
        MoTa = d.MoTa,
        HinhAnh = d.HinhAnh,
        ThuTu = d.ThuTu,
        ThoiGianChuyenGiay = d.ThoiGianChuyenGiay,
        DangHienThi = d.DangHienThi,
        PromotionCode = d.PromotionCode
    };
}
