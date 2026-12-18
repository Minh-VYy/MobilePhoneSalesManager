namespace QuanLyBanDienThoai.Models
{
    public class HomeIndexViewModel
    {
        public IReadOnlyList<QuangCaoModel> QuangCao { get; init; } = [];
        public IReadOnlyList<VoucherDefinition> Promotions { get; init; } = [];
        public IReadOnlyList<TinTucModel> TinTuc { get; init; } = [];
        public IReadOnlyList<DienThoaiModel> Catalogue { get; }
        public IReadOnlyList<DienThoaiModel> Featured { get; }
        public IReadOnlyList<DienThoaiModel> ApplePhones { get; }
        public IReadOnlyList<DienThoaiModel> AndroidPhones { get; }
        public IReadOnlyList<DienThoaiModel> Phukien { get; }

        public HomeIndexViewModel(IReadOnlyList<DienThoaiModel> products)
        {
            Catalogue = products;
            var phones = products.Where(p => !IsAccessory(p)).ToList();
            ApplePhones = phones.Where(IsApple).ToList();
            AndroidPhones = phones.Where(p => !IsApple(p)).ToList();
            Phukien = products.Where(IsAccessory).ToList();

            // Keep each price, stock figure and product link on the same SKU.
            // Use one representative per series in the showcase only.
            Featured = products.Where(p => p.SoLuongTon > 0 &&
                    !p.MaSP.StartsWith("DEMO-", StringComparison.OrdinalIgnoreCase) &&
                    (p.IsFeatured || p.GiaBan > 15_000_000m || IsAccessory(p)))
                .OrderByDescending(p => p.IsFeatured)
                .ThenByDescending(p => p.SoLuongTon)
                .ThenBy(p => p.MaSP, StringComparer.OrdinalIgnoreCase)
                .DistinctBy(p => string.IsNullOrWhiteSpace(p.ModelSeries)
                    ? p.MaSP : $"{p.MaHang}/{p.ModelSeries.Trim()}", StringComparer.OrdinalIgnoreCase)
                .Take(8)
                .ToList();
        }

        private static bool IsApple(DienThoaiModel p) =>
            string.Equals(p.MaHang, "APPLE", StringComparison.OrdinalIgnoreCase);

        private static bool IsAccessory(DienThoaiModel p) =>
            p.MaSP.StartsWith("ACC-", StringComparison.OrdinalIgnoreCase);
    }
}
