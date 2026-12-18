using System.Text.RegularExpressions;
using MongoDB.Bson;
using MongoDB.Driver;
using QuanLyBanDienThoai.Models;

namespace QuanLyBanDienThoai.Services;

/// <summary>Quản lý bài viết tin tức công nghệ trên MongoDB (Collection: news, có Text Index).</summary>
public sealed class TinTucService(MongoDbContext db)
{
    public List<TinTucModel> GetAll() => db.News
        .Find(FilterDefinition<NewsDocument>.Empty)
        .SortByDescending(x => x.NgayDang)
        .ToList()
        .Select(Map)
        .ToList();

    public TinTucModel? GetById(string maTT)
    {
        if (string.IsNullOrWhiteSpace(maTT)) return null;
        var exact = db.News.Find(x => x.MaTT == maTT).FirstOrDefault();
        if (exact != null) return Map(exact);
        var rx = new BsonRegularExpression($"^{Regex.Escape(maTT.Trim())}$", "i");
        var found = db.News.Find(Builders<NewsDocument>.Filter.Regex(x => x.MaTT, rx)).FirstOrDefault();
        return found != null ? Map(found) : null;
    }

    public List<TinTucModel> GetHotNews(int count = 4) => GetAll()
        .Where(x => !string.IsNullOrWhiteSpace(x.HinhAnh))
        .OrderByDescending(x => x.NgayDang)
        .ThenByDescending(x => x.NoiBat)
        .Take(count)
        .ToList();

    public List<TinTucModel> GetLatest(int count = 6) => db.News
        .Find(FilterDefinition<NewsDocument>.Empty)
        .SortByDescending(x => x.NgayDang)
        .Limit(count)
        .ToList()
        .Select(Map)
        .ToList();

    public List<TinTucModel> SearchAndFilter(string? keyword, string? danhMuc)
    {
        var fb = Builders<NewsDocument>.Filter;
        var filters = new List<FilterDefinition<NewsDocument>>();

        if (!string.IsNullOrWhiteSpace(danhMuc) && !danhMuc.Equals("ALL", StringComparison.OrdinalIgnoreCase))
        {
            filters.Add(fb.Regex(x => x.DanhMuc, new BsonRegularExpression($"^{Regex.Escape(danhMuc.Trim())}$", "i")));
        }

        if (!string.IsNullOrWhiteSpace(keyword))
        {
            var rx = new BsonRegularExpression(Regex.Escape(keyword.Trim()), "i");
            filters.Add(fb.Or(
                fb.Regex(x => x.TieuDe, rx),
                fb.Regex(x => x.TomTat, rx),
                fb.Regex(x => x.DanhMuc, rx)));
        }

        var combined = filters.Count == 0 ? fb.Empty : fb.And(filters);
        return db.News.Find(combined).SortByDescending(x => x.NgayDang).ToList().Select(Map).ToList();
    }

    public TinTucModel Add(TinTucModel item)
    {
        lock (MongoDbContext.SyncLock)
        {
            int max = 0;
            foreach (var id in db.News.Find(FilterDefinition<NewsDocument>.Empty).Project(x => x.MaTT).ToList())
            {
                if (id.StartsWith("TT", StringComparison.OrdinalIgnoreCase) && int.TryParse(id[2..], out int num) && num > max)
                    max = num;
            }
            item.MaTT = $"TT{(max + 1):D3}";
            item.LuotXem = Math.Max(0, item.LuotXem);
            if (item.NgayDang == default) item.NgayDang = DateTime.UtcNow;

            db.News.InsertOne(ToDoc(item));
            return item;
        }
    }

    public bool Update(TinTucModel item)
    {
        var existing = GetById(item.MaTT);
        if (existing == null) return false;

        item.MaTT = existing.MaTT;
        item.LuotXem = Math.Max(0, existing.LuotXem);
        if (item.NgayDang == default) item.NgayDang = DateTime.UtcNow;

        var res = db.News.ReplaceOne(x => x.MaTT == existing.MaTT, ToDoc(item));
        return res.MatchedCount > 0;
    }

    public bool SetFeatured(string maTT, bool featured)
    {
        var existing = GetById(maTT);
        if (existing == null) return false;
        var res = db.News.UpdateOne(x => x.MaTT == existing.MaTT, Builders<NewsDocument>.Update.Set(x => x.NoiBat, featured));
        return res.MatchedCount > 0;
    }

    public bool Delete(string maTT)
    {
        var existing = GetById(maTT);
        if (existing == null) return false;
        var res = db.News.DeleteOne(x => x.MaTT == existing.MaTT);
        return res.DeletedCount > 0;
    }

    public void IncrementViews(string maTT)
    {
        var existing = GetById(maTT);
        if (existing == null) return;
        db.News.UpdateOne(x => x.MaTT == existing.MaTT, Builders<NewsDocument>.Update.Inc(x => x.LuotXem, 1));
    }

    private static NewsDocument ToDoc(TinTucModel item) => new()
    {
        MaTT = item.MaTT,
        TieuDe = item.TieuDe.Trim(),
        TomTat = item.TomTat.Trim(),
        NoiDung = item.NoiDung.Trim(),
        HinhAnh = item.HinhAnh.Trim(),
        NgayDang = DateTime.SpecifyKind(item.NgayDang, DateTimeKind.Utc),
        DanhMuc = item.DanhMuc.Trim(),
        TacGia = item.TacGia.Trim(),
        LienKetGoc = (item.LienKetGoc ?? "").Trim(),
        LuotXem = Math.Max(0, item.LuotXem),
        NoiBat = item.NoiBat
    };

    private static TinTucModel Map(NewsDocument d) => new()
    {
        MaTT = d.MaTT,
        TieuDe = d.TieuDe,
        TomTat = d.TomTat,
        NoiDung = d.NoiDung,
        HinhAnh = d.HinhAnh,
        NgayDang = DateTime.SpecifyKind(d.NgayDang, DateTimeKind.Utc),
        DanhMuc = d.DanhMuc,
        TacGia = d.TacGia,
        LienKetGoc = d.LienKetGoc,
        LuotXem = d.LuotXem,
        NoiBat = d.NoiBat
    };
}
