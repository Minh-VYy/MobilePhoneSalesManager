using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using QuanLyBanDienThoai.Models;
using QuanLyBanDienThoai.Services;
using QuanLyBanDienThoai.Services.Payments;

namespace QuanLyBanDienThoai.Controllers;

[Authorize(Roles = "Admin"), ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class BankAccountsController(BankAccountXmlService bankAccounts, IOptions<BankWebhookOptions> webhookOptions, IWebHostEnvironment env) : Controller
{
    public IActionResult Index()
    {
        ViewBag.WebhookApiKey = webhookOptions.Value.ApiKey;
        ViewBag.WebhookUrl = $"{Request.Scheme}://{Request.Host}/Payment/BankWebhook";
        return View(bankAccounts.GetAll());
    }

    [HttpGet]
    public IActionResult DownloadPostmanCollection()
    {
        var path = Path.Combine(env.ContentRootPath, "Postman", "PhoneStore_Payment_Webhook.postman_collection.json");
        if (!System.IO.File.Exists(path)) return NotFound();
        return File(System.IO.File.ReadAllBytes(path), "application/json; charset=utf-8", "PhoneStore_Payment_Webhook.postman_collection.json");
    }

    [HttpGet]
    public IActionResult Create()
    {
        ViewBag.IsEdit = false;
        ViewBag.Banks = BankAccountXmlService.SupportedBanks;
        return View("Form", new BankAccountInput
        {
            BankCode = "MB",
            QrTemplate = "compact2",
            IsActive = true,
            IsDefault = !bankAccounts.GetActive().Any()
        });
    }

    [HttpGet]
    public IActionResult Edit(string id)
    {
        var item = bankAccounts.GetById(id);
        if (item == null) return NotFound();

        ViewBag.IsEdit = true;
        ViewBag.Banks = BankAccountXmlService.SupportedBanks;
        return View("Form", new BankAccountInput
        {
            Id = item.Id,
            BankCode = item.BankCode,
            CustomBankName = item.BankCode == "OTHER" ? item.BankName : "",
            AccountNumber = item.AccountNumber,
            AccountName = item.AccountName,
            Branch = item.Branch,
            Label = item.Label,
            QrTemplate = item.QrTemplate,
            ExistingCustomQrImage = item.CustomQrImage,
            IsDefault = item.IsDefault,
            IsActive = item.IsActive
        });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Save(BankAccountInput input, IFormFile? customQrFile)
    {
        bool isEdit = !string.IsNullOrWhiteSpace(input.Id);
        ViewBag.IsEdit = isEdit;
        ViewBag.Banks = BankAccountXmlService.SupportedBanks;

        if (!ModelState.IsValid)
        {
            return View("Form", input);
        }

        string? uploadedPath = null;
        if (customQrFile != null && customQrFile.Length > 0)
        {
            var (upOk, relPath, upErr) = await bankAccounts.SaveUploadedQrImageAsync(customQrFile);
            if (!upOk)
            {
                ModelState.AddModelError("", upErr ?? "Không thể tải ảnh QR.");
                return View("Form", input);
            }
            uploadedPath = relPath;
        }

        var (ok, message, _) = bankAccounts.Save(input, uploadedPath);
        if (!ok)
        {
            ModelState.AddModelError("", message);
            return View("Form", input);
        }

        TempData["SuccessMessage"] = message;
        return RedirectToAction(nameof(Index));
    }

    [HttpPost, ValidateAntiForgeryToken]
    public IActionResult SetDefault(string id)
    {
        var (ok, msg) = bankAccounts.SetDefault(id);
        TempData[ok ? "SuccessMessage" : "ErrorMessage"] = msg;
        return RedirectToAction(nameof(Index));
    }

    [HttpPost, ValidateAntiForgeryToken]
    public IActionResult ToggleActive(string id)
    {
        var (ok, msg) = bankAccounts.ToggleActive(id);
        TempData[ok ? "SuccessMessage" : "ErrorMessage"] = msg;
        return RedirectToAction(nameof(Index));
    }

    [HttpPost, ValidateAntiForgeryToken]
    public IActionResult Delete(string id)
    {
        var (ok, msg) = bankAccounts.Delete(id);
        TempData[ok ? "SuccessMessage" : "ErrorMessage"] = msg;
        return RedirectToAction(nameof(Index));
    }
}
