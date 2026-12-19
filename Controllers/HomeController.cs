using System.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using QuanLyBanDienThoai.Models;
using QuanLyBanDienThoai.Services;

namespace QuanLyBanDienThoai.Controllers;

public class HomeController : Controller
{
    private readonly VoucherService _vouchers;
    private readonly QuangCaoService _quangCaoService;
    private readonly DienThoaiService _dienThoaiService;
    private readonly TinTucService _tinTucService;

    public HomeController(
        VoucherService vouchers,
        QuangCaoService quangCaoService,
        DienThoaiService dienThoaiService,
        TinTucService tinTucService)
    {
        _vouchers = vouchers;
        _quangCaoService = quangCaoService;
        _dienThoaiService = dienThoaiService;
        _tinTucService = tinTucService;
    }

    public IActionResult Index()
    {
        var ads = _quangCaoService.GetActive();
        // Keep payment test SKUs accessible by direct link, outside the public showcase and its filters.
        var products = _dienThoaiService.GetAll()
            .Where(p => !p.MaSP.StartsWith("DEMO-", StringComparison.OrdinalIgnoreCase))
            .ToList();
        var viewModel = new HomeIndexViewModel(products)
        {
            QuangCao = ads,
            Promotions = ads.Any(ad => !string.IsNullOrWhiteSpace(ad.PromotionCode))
                ? _vouchers.PublicCards() : [],
            TinTuc = _tinTucService.GetLatest(6)
        };

        return View(viewModel);
    }

    public IActionResult Privacy() => RedirectToAction(nameof(Policies));
    public IActionResult Policies() => View();

    [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
    public IActionResult Error() => View(new ErrorViewModel { RequestId = Activity.Current?.Id ?? HttpContext.TraceIdentifier });
}
