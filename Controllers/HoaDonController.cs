using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using QuanLyBanDienThoai.Models;
using QuanLyBanDienThoai.Services;

namespace QuanLyBanDienThoai.Controllers
{
    [Authorize(Roles = "Admin"), ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public class HoaDonController(
        HoaDonService hoaDonService,
        DienThoaiService dienThoaiService,
        BankAccountService bankAccounts) : Controller
    {
        public IActionResult Index()
        {
            var invoices = hoaDonService.GetAll();
            return View(invoices);
        }

        [HttpGet]
        public IActionResult Create()
        {
            ViewBag.PhoneList = dienThoaiService.GetAll();
            ViewBag.BankAccounts = bankAccounts.GetActive();
            return View(new CreateHoaDonInputModel { NhanVien = User.FindFirst("DisplayName")?.Value ?? User.Identity!.Name! });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult Create(CreateHoaDonInputModel input)
        {
            input.NhanVien = User.FindFirst("DisplayName")?.Value ?? User.Identity!.Name!;
            ModelState.Remove(nameof(input.NhanVien));
            if (!ModelState.IsValid)
            {
                ViewBag.PhoneList = dienThoaiService.GetAll();
                ViewBag.BankAccounts = bankAccounts.GetActive();
                return View(input);
            }

            var (success, message, newMaHD, valResult) = hoaDonService.CreateInvoice(input);
            if (success)
            {
                TempData["SuccessMessage"] = message;
                return RedirectToAction(nameof(Print), new { id = newMaHD });
            }

            ViewBag.ErrorMessage = message;
            ViewBag.ValidationResult = valResult;
            ViewBag.PhoneList = dienThoaiService.GetAll();
            ViewBag.BankAccounts = bankAccounts.GetActive();
            return View(input);
        }

        /// <summary>Xem & in hóa đơn bán tại quầy (kết xuất trực tiếp từ document MongoDB collection invoices).</summary>
        public IActionResult Print(string id)
        {
            if (string.IsNullOrWhiteSpace(id)) return NotFound();
            var invoice = hoaDonService.GetById(id);
            if (invoice == null) return NotFound();

            ViewBag.InvoiceCode = id;
            return View(invoice);
        }
    }
}
