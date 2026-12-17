using System.Collections;
using System.Xml.Linq;
using System.Xml.XPath;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using QuanLyBanDienThoai.Models;
using QuanLyBanDienThoai.Services;
using QuanLyBanDienThoai.Services.Payments;

var dir = new DirectoryInfo(AppContext.BaseDirectory);
while (dir != null && !File.Exists(Path.Combine(dir.FullName, "QuanLyBanDienThoai.csproj"))) dir = dir.Parent;
var root = dir?.FullName ?? Directory.GetCurrentDirectory();
var dataDir = Path.Combine(root, "Data");
var validator = new XmlValidationService();
var xslt = new XsltTransformService(root);

if (args.Length >= 2 && args[0] == "--export-sql")
{
    var exporter = new XmlSqlConverterService(dataDir, validator);
    var fullSql = exporter.ExportAllXmlToSql();
    var outPath = Path.IsPathRooted(args[1]) ? args[1] : Path.Combine(root, args[1]);
    Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
    File.WriteAllText(outPath, fullSql.SqlScript, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
    Console.WriteLine($"Exported {fullSql.RecordCount} records to {outPath}");
    return fullSql.Success ? 0 : 1;
}

int passed = 0, failed = 0;

void Run(string name, Action test)
{
    try
    {
        test();
        Console.WriteLine($"[PASS] {name}");
        passed++;
    }
    catch (Exception ex)
    {
        Console.WriteLine($"[FAIL] {name}: {ex.Message}");
        failed++;
    }
}

async Task RunAsync(string name, Func<Task> test)
{
    try
    {
        await test();
        Console.WriteLine($"[PASS] {name}");
        passed++;
    }
    catch (Exception ex)
    {
        Console.WriteLine($"[FAIL] {name}: {ex.Message}");
        failed++;
    }
}

void Assert(bool condition, string message)
{
    if (!condition) throw new Exception(message);
}

// 1. Validate all 11 XML/XSD pairs (100% schema coverage)
var schemaPairs = new (string Xml, string Xsd)[]
{
    ("DienThoai.xml", "DienThoai.xsd"),
    ("HoaDon.xml", "HoaDon.xsd"),
    ("MobileStoreDatabase.xml", "MobileStoreDatabase.xsd"),
    ("Vouchers.xml", "Vouchers.xsd"),
    ("BuyerOrders.xml", "BuyerOrders.xsd"),
    ("QuangCao.xml", "QuangCao.xsd"),
    ("TinTuc.xml", "TinTuc.xsd"),
    ("Accounts.xml", "Accounts.xsd"),
    ("StockUnits.xml", "StockUnits.xsd"),
    ("SupportChats.xml", "SupportChats.xsd"),
    ("ProductReviews.xml", "ProductReviews.xsd"),
    ("BankAccounts.xml", "BankAccounts.xsd")
};

foreach (var (xml, xsd) in schemaPairs)
{
    Run($"XSD Validation: {xml} <-> {xsd}", () =>
    {
        var result = validator.ValidateXml(Path.Combine(dataDir, xml), Path.Combine(dataDir, xsd));
        Assert(result.IsValid, string.Join("; ", result.Errors.Select(e => $"L{e.LineNumber}: {e.Message}")));
    });
}

// 2. Negative XSD validation tests
Run("XSD Validation rejects invalid XML content (TinTuc & Accounts)", () =>
{
    var badNews = "<DanhSachTinTuc><TinTuc><MaTT>INVALID</MaTT></TinTuc></DanhSachTinTuc>";
    var res1 = validator.ValidateXmlContent(badNews, Path.Combine(dataDir, "TinTuc.xsd"));
    Assert(!res1.IsValid && res1.Errors.Count > 0, "Expected invalid TinTuc XML to fail XSD validation.");

    var badAcc = "<Accounts><Account id='1'><Username>u</Username><FullName>A</FullName><Email>a@b.c</Email><Phone>090</Phone><Address></Address><Role>SuperAdmin</Role><SecurityStamp>s</SecurityStamp><PasswordHash>h</PasswordHash><CreatedAt>2026-01-01T00:00:00Z</CreatedAt></Account></Accounts>";
    var res2 = validator.ValidateXmlContent(badAcc, Path.Combine(dataDir, "Accounts.xsd"));
    Assert(!res2.IsValid && res2.Errors.Count > 0, "Expected invalid Account Role to fail Accounts.xsd.");
});

// 3. XSLT Catalogue (unfiltered + dynamic <xsl:param>) & Invoice tests
Run("XSLT Transform: DienThoaiCatalogue.xslt produces HTML and supports <xsl:param> filtering", () =>
{
    var htmlAll = xslt.TransformXmlToHtml(Path.Combine("Data", "DienThoai.xml"), Path.Combine("XSLT", "DienThoaiCatalogue.xslt"));
    Assert(!string.IsNullOrWhiteSpace(htmlAll) && !htmlAll.Contains("alert-danger"), "XSLT catalogue transform failed.");

    var htmlApple = xslt.TransformXmlToHtml(Path.Combine("Data", "DienThoai.xml"), Path.Combine("XSLT", "DienThoaiCatalogue.xslt"),
        new Dictionary<string, object> { ["MaHang"] = "APPLE", ["TuKhoa"] = "Pro Max" });
    Assert(htmlApple.Contains("iPhone") && !htmlApple.Contains("Samsung Galaxy"), "XSLT <xsl:param> filter did not restrict to Apple Pro Max.");

    var htmlNone = xslt.TransformXmlToHtml(Path.Combine("Data", "DienThoai.xml"), Path.Combine("XSLT", "DienThoaiCatalogue.xslt"),
        new Dictionary<string, object> { ["MaHang"] = "APPLE", ["TuKhoa"] = "KHONGTONTAI_XYZ_999" });
    Assert(htmlNone.Contains("Không có sản phẩm nào khớp điều kiện lọc XSLT"), "Expected empty state message for non-matching XSLT param.");
});

Run("XSLT Transform: HoaDonIn.xslt transforms real invoice and resists XPath injection", () =>
{
    var doc = XDocument.Load(Path.Combine(dataDir, "HoaDon.xml"));
    var firstId = (string?)doc.Root?.Elements("HoaDon").FirstOrDefault()?.Element("MaHD");
    Assert(!string.IsNullOrWhiteSpace(firstId), "No invoice found in HoaDon.xml.");

    var html = xslt.TransformSingleInvoiceToHtml(firstId!);
    Assert(!string.IsNullOrWhiteSpace(html) && !html.Contains("alert-danger") && !html.Contains("alert-warning"), "Single invoice transform failed.");

    var injected = xslt.TransformSingleInvoiceToHtml("' or '1'='1");
    Assert(injected.Contains("alert-warning"), "XPath injection input should not match any invoice.");
});

// 3b. XPath presets verification
Run("XPath Presets: All queries in Data/XPathQueries.xml execute without error", () =>
{
    var qDoc = XDocument.Load(Path.Combine(dataDir, "XPathQueries.xml"));
    var presets = qDoc.Root!.Elements("TruyVan").ToList();
    Assert(presets.Count >= 8, $"Expected at least 8 XPath presets, found {presets.Count}.");

    foreach (var q in presets)
    {
        var ds = (string?)q.Attribute("dataset") ?? "products";
        var expr = q.Element("CauLenhXPath")!.Value.Trim();
        var file = ds switch { "invoices" => "HoaDon.xml", "orders" => "BuyerOrders.xml", _ => "DienThoai.xml" };
        var targetDoc = XDocument.Load(Path.Combine(dataDir, file));
        var eval = targetDoc.XPathEvaluate(expr);
        if (eval is IEnumerable seq and not string)
        {
            int count = seq.Cast<object>().Count();
            Assert(count >= 0, $"Preset {expr} failed.");
        }
        else
        {
            Assert(eval != null, $"Scalar preset {expr} returned null.");
        }
    }
});

// 4. TinTucXmlService CRUD + XSD validation in isolated temp folder
Run("TinTucXmlService: Add, Update, SetFeatured, Delete with XSD enforcement", () =>
{
    var tempDir = Path.Combine(Path.GetTempPath(), $"PhoneStoreTests_{Guid.NewGuid():N}");
    Directory.CreateDirectory(tempDir);
    try
    {
        File.Copy(Path.Combine(dataDir, "TinTuc.xsd"), Path.Combine(tempDir, "TinTuc.xsd"));
        var service = new TinTucXmlService(tempDir, validator);

        var added = service.Add(new TinTucModel
        {
            TieuDe = "Bài viết kiểm thử tự động",
            TomTat = "Tóm tắt bài kiểm thử",
            NoiDung = "Nội dung chi tiết kiểm thử CRUD XML.",
            HinhAnh = "/images/logo.png",
            DanhMuc = "Tin công nghệ",
            TacGia = "QA Bot",
            NoiBat = false
        });
        Assert(added.MaTT == "TT001", $"Expected TT001, got {added.MaTT}");

        service.IncrementViews(added.MaTT);
        added.TieuDe = "Bài viết đã cập nhật";
        Assert(service.Update(added), "Update should return true.");

        var fetched = service.GetById(added.MaTT);
        Assert(fetched != null && fetched.TieuDe == "Bài viết đã cập nhật" && fetched.LuotXem == 1, "Updated title or preserved view count mismatch.");

        Assert(service.SetFeatured(added.MaTT, true), "SetFeatured should return true.");
        Assert(service.GetById(added.MaTT)?.NoiBat == true, "NoiBat should be true.");

        var xsdCheck = validator.ValidateXml(Path.Combine(tempDir, "TinTuc.xml"), Path.Combine(tempDir, "TinTuc.xsd"));
        Assert(xsdCheck.IsValid, "Generated TinTuc.xml failed XSD validation.");

        Assert(service.Delete(added.MaTT), "Delete should return true.");
        Assert(service.GetAll().Count == 0, "Expected 0 articles after delete.");
    }
    finally
    {
        if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
    }
});

// 5. VoucherService normalization test
Run("VoucherService: Normalize accepts valid codes and rejects invalid ones", () =>
{
    Assert(VoucherService.Normalize("  sale-2026 ") == "SALE-2026", "Expected normalized uppercase code.");
    bool threw = false;
    try { VoucherService.Normalize("a"); } catch (InvalidOperationException) { threw = true; }
    Assert(threw, "Expected too-short voucher code to throw.");
});

// 6. Offline XML <-> SQL Server T-SQL round-trip conversion tests (all 6 datasets + full export)
var converter = new XmlSqlConverterService(dataDir, validator);
foreach (var key in new[] { "products", "invoices", "orders", "vouchers", "ads", "news" })
{
    Run($"XML <-> SQL Script Round-Trip ({key}): Export T-SQL -> Reconstruct XML -> XSD Valid", () =>
    {
        var exported = converter.ExportXmlToSql(key);
        Assert(exported.Success && exported.RecordCount > 0 && exported.SqlScript.Contains("INSERT INTO"), $"Export failed for {key}: {exported.Message}");

        var imported = converter.ConvertSqlToXml(key, exported.SqlScript);
        Assert(imported.Success && imported.Validation.IsValid,
            $"Reconstructed XML invalid for {key}: {imported.Message} | {string.Join("; ", imported.Validation.Errors.Select(e => $"L{e.LineNumber}: {e.Message}"))}");
        Assert(imported.RecordCount == exported.RecordCount, $"Record count mismatch for {key}: exported {exported.RecordCount}, imported {imported.RecordCount}");
    });
}

Run("XML -> Full SQL Database Export (all 7 table groups)", () =>
{
    var full = converter.ExportAllXmlToSql();
    Assert(full.Success && full.RecordCount > 0 && full.SqlScript.Contains("CREATE DATABASE QuanLyBanDienThoai") && full.SqlScript.Contains("dbo.KhachHang"),
        $"Full DB export failed: {full.Message}");
});

// 6b. Live SQL Server LocalDB test (Push ALL -> Pull FOR XML PATH -> XSD Validate)
var connTest = await converter.TestConnectionAsync(XmlSqlConverterService.FallbackConnectionString);
if (connTest.Success)
{
    await RunAsync("Live SQL Server (LocalDB): Push ALL XML -> SQL Server -> Pull FOR XML PATH -> XSD Valid", async () =>
    {
        var pushRes = await converter.PushXmlToSqlServerAsync("all", XmlSqlConverterService.FallbackConnectionString);
        Assert(pushRes.Success && pushRes.RecordCount > 0, $"Push ALL failed: {pushRes.Message}");

        foreach (var ds in XmlSqlConverterService.Datasets)
        {
            var pullRes = await converter.PullSqlServerToXmlAsync(ds.Key, XmlSqlConverterService.FallbackConnectionString, applyToSystem: false);
            Assert(pullRes.Success && pullRes.Validation is { IsValid: true } && pullRes.RecordCount > 0,
                $"Pull FOR XML PATH failed for {ds.Key}: {pullRes.Message} | {string.Join("; ", pullRes.Validation?.Errors.Select(e => $"L{e.LineNumber}: {e.Message}") ?? [])}");
        }
    });
}
else
{
    Console.WriteLine($"[SKIP] Live SQL Server LocalDB test skipped: {connTest.Message}");
}

// 7. Practical Business Logic Tests (Sale schedule, Voucher scoping, Order state-machine)
Run("Business Logic: Voucher StartDate / ExpiryDate UTC+7 scheduling works accurately", () =>
{
    var today = VoucherDefinition.Today;
    var future = new VoucherDefinition { Enabled = true, StartDate = today.AddDays(3), ExpiryDate = today.AddDays(10), UsageLimit = 10 };
    Assert(!future.Available && future.StatusLabel == "Chưa bắt đầu", $"Expected future voucher unavailable, got {future.StatusLabel}");

    var expired = new VoucherDefinition { Enabled = true, StartDate = today.AddDays(-10), ExpiryDate = today.AddDays(-1), UsageLimit = 10 };
    Assert(!expired.Available && expired.StatusLabel == "Đã kết thúc", $"Expected expired voucher unavailable, got {expired.StatusLabel}");

    var soldOut = new VoucherDefinition { Enabled = true, StartDate = today.AddDays(-1), ExpiryDate = today.AddDays(5), UsageLimit = 5, UsedCount = 5 };
    Assert(!soldOut.Available && soldOut.StatusLabel == "Hết lượt", $"Expected sold-out voucher unavailable, got {soldOut.StatusLabel}");

    var active = new VoucherDefinition { Enabled = true, StartDate = today, ExpiryDate = today.AddDays(5), UsageLimit = 10, UsedCount = 2 };
    Assert(active.Available && active.Remaining == 8 && active.StatusLabel == "Đang áp dụng", "Expected active voucher available.");
});

Run("Business Logic: Scoped Vouchers.xml enforces product category & Likenew eligibility", () =>
{
    var vDoc = XDocument.Load(Path.Combine(dataDir, "Vouchers.xml"));
    var vipApple = vDoc.Root!.Elements("Voucher").First(x => (string?)x.Attribute("code") == "VIPAPPLE500");
    var appleIds = vipApple.Element("ProductIds")!.Elements("Id").Select(x => x.Value).ToHashSet(StringComparer.OrdinalIgnoreCase);
    Assert(appleIds.Contains("IPH-16PM-100-256-DES"), "VIPAPPLE500 must apply to iPhone 16 Pro Max New.");
    Assert(!appleIds.Contains("SS-S24U-100-256-GRY"), "VIPAPPLE500 must NOT apply to Samsung.");

    var likenew = vDoc.Root!.Elements("Voucher").First(x => (string?)x.Attribute("code") == "LIKENEW300");
    var likenewIds = likenew.Element("ProductIds")!.Elements("Id").Select(x => x.Value).ToHashSet(StringComparer.OrdinalIgnoreCase);
    Assert(likenewIds.Contains("IPH-16PM-99-256-DES"), "LIKENEW300 must apply to Likenew 99%.");
    Assert(!likenewIds.Contains("IPH-16PM-100-256-DES"), "LIKENEW300 must NOT apply to New 100%.");

    var benefits = new VoucherDefinition { Benefits = (string?)vipApple.Element("Benefits") }.BenefitLines.ToList();
    Assert(benefits.Count >= 2, $"Expected multiple parsed benefit lines, got {benefits.Count}");
});

Run("Business Logic: Order status state-machine prevents invalid transitions", () =>
{
    Assert(BuyerOrder.NextStatuses("Pending").Contains("Confirmed") && BuyerOrder.NextStatuses("Pending").Contains("Cancelled"), "Pending transitions invalid.");
    Assert(!BuyerOrder.NextStatuses("Delivered").Any(), "Delivered must be terminal.");
    Assert(!BuyerOrder.NextStatuses("Cancelled").Any(), "Cancelled must be terminal.");
});

// 8. BankAccountXmlService CRUD, XSD validation, VietQR dynamic URL & BuyerOrders VIETQR schema test
Run("BankAccountXmlService: Add, Update, SetDefault, ToggleActive, Delete, VietQR URL & XSD check", () =>
{
    var tempDir = Path.Combine(Path.GetTempPath(), $"PhoneStoreBankTests_{Guid.NewGuid():N}");
    var tempWeb = Path.Combine(tempDir, "wwwroot");
    Directory.CreateDirectory(tempDir);
    Directory.CreateDirectory(tempWeb);
    try
    {
        File.Copy(Path.Combine(dataDir, "BankAccounts.xsd"), Path.Combine(tempDir, "BankAccounts.xsd"));
        var svc = new BankAccountXmlService(tempDir, tempWeb, validator);

        var (ok1, _, acc1) = svc.Save(new BankAccountInput
        {
            BankCode = "TCB",
            AccountNumber = "19031234567890",
            AccountName = "nguyen van a",
            Branch = "Đà Nẵng",
            Label = "Tài khoản cá nhân",
            QrTemplate = "compact2",
            IsActive = true
        });
        Assert(ok1 && acc1 != null && acc1.IsDefault && acc1.AccountName == "NGUYEN VAN A", "First bank account should auto-default and uppercase holder.");

        var qrUrl = acc1!.ResolveQrImageUrl(25990000, "THANHTOAN DH-001");
        Assert(qrUrl.StartsWith("https://img.vietqr.io/image/970407-19031234567890-compact2.png?") && qrUrl.Contains("amount=25990000") && qrUrl.Contains("THANHTOAN"), $"Unexpected VietQR URL: {qrUrl}");

        var (ok2, _, acc2) = svc.Save(new BankAccountInput
        {
            BankCode = "VCB",
            AccountNumber = "0071001234567",
            AccountName = "TRAN THI B",
            QrTemplate = "compact",
            IsDefault = true,
            IsActive = true
        });
        Assert(ok2 && acc2 != null && acc2.IsDefault, "Second bank account should become default.");
        Assert(!svc.GetById(acc1.Id)!.IsDefault, "Previous default should be cleared.");

        Assert(svc.ToggleActive(acc2!.Id).Success, "ToggleActive should succeed.");
        Assert(svc.GetDefaultActive()?.Id == acc1.Id, "Disabling default should promote remaining active account.");

        var xsdCheck = validator.ValidateXml(Path.Combine(tempDir, "BankAccounts.xml"), Path.Combine(tempDir, "BankAccounts.xsd"));
        Assert(xsdCheck.IsValid, "Generated BankAccounts.xml failed XSD validation.");

        Assert(svc.Delete(acc2.Id).Success && svc.GetAll().Count == 1, "Delete should leave 1 account.");
    }
    finally
    {
        if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
    }
});

Run("BuyerOrders.xsd accepts VIETQR payment method with bankAccountId attribute", () =>
{
    var sampleXml = @"<?xml version=""1.0"" encoding=""utf-8""?>
<Orders>
  <Order id=""DH-20261217-TESTQR01"" accountId=""acc1"" createdAt=""2026-12-17T14:00:00Z"">
    <CustomerName>Nguyễn Văn A</CustomerName>
    <Phone>0901234567</Phone>
    <Address>Đà Nẵng</Address>
    <Status>Pending</Status>
    <Items>
      <Item productId=""IPH-16PM-100-256-DES"">
        <Name>iPhone 16 Pro Max</Name>
        <UnitPrice>34990000</UnitPrice>
        <Quantity>1</Quantity>
      </Item>
    </Items>
    <History>
      <Event status=""Pending"" at=""2026-12-17T14:00:00Z"" />
    </History>
    <Payment method=""VIETQR"" status=""Unpaid"" bankAccountId=""BANK-MB-01"">
      <Amount>34990000</Amount>
      <Attempts />
    </Payment>
  </Order>
</Orders>";
    var res = validator.ValidateXmlContent(sampleXml, Path.Combine(dataDir, "BuyerOrders.xsd"));
    Assert(res.IsValid, string.Join("; ", res.Errors.Select(e => $"L{e.LineNumber}: {e.Message}")));
});

// 9. BankWebhook end-to-end test (API Key, MB Bank 0343671496, wrong amount, hyphen-stripped content, auto-confirm & idempotency)
Run("PaymentService.HandleBankWebhook: Verifies API Key, MB Bank 0343671496, exact amount, hyphen-stripped content, auto-confirm & idempotency", () =>
{
    var tempRoot = Path.Combine(Path.GetTempPath(), $"PhoneStoreWebhookTest_{Guid.NewGuid():N}");
    var tempData = Path.Combine(tempRoot, "Data");
    var tempWeb = Path.Combine(tempRoot, "wwwroot");
    Directory.CreateDirectory(tempData);
    Directory.CreateDirectory(tempWeb);
    try
    {
        File.Copy(Path.Combine(dataDir, "DienThoai.xml"), Path.Combine(tempData, "DienThoai.xml"));
        File.Copy(Path.Combine(dataDir, "DienThoai.xsd"), Path.Combine(tempData, "DienThoai.xsd"));
        File.Copy(Path.Combine(dataDir, "BankAccounts.xml"), Path.Combine(tempData, "BankAccounts.xml"));
        File.Copy(Path.Combine(dataDir, "BankAccounts.xsd"), Path.Combine(tempData, "BankAccounts.xsd"));
        File.Copy(Path.Combine(dataDir, "BuyerOrders.xsd"), Path.Combine(tempData, "BuyerOrders.xsd"));
        File.WriteAllText(Path.Combine(tempData, "StockUnits.xml"), "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<StockUnits />");
        File.WriteAllText(Path.Combine(tempData, "SupportChats.xml"), "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<Conversations />");

        var testOrderId = "DH-20261217-TESTMB0001";
        var ordersXml = $@"<?xml version=""1.0"" encoding=""utf-8""?>
<Orders>
  <Order id=""{testOrderId}"" accountId=""acc1"" createdAt=""2026-12-17T14:00:00Z"">
    <CustomerName>Khách Test Webhook</CustomerName>
    <Phone>0901234567</Phone>
    <Address>Đà Nẵng</Address>
    <Status>Pending</Status>
    <Items>
      <Item productId=""IPH-16PM-100-256-DES"">
        <Name>iPhone 16 Pro Max 256GB</Name>
        <UnitPrice>34990000</UnitPrice>
        <Quantity>1</Quantity>
      </Item>
    </Items>
    <History>
      <Event status=""Pending"" at=""2026-12-17T14:00:00Z"" />
    </History>
    <Payment method=""VIETQR"" status=""Unpaid"" bankAccountId=""BANK-MB-01"">
      <Amount>34990000</Amount>
      <Attempts />
    </Payment>
  </Order>
</Orders>";
        File.WriteAllText(Path.Combine(tempData, "BuyerOrders.xml"), ordersXml);

        var env = new FakeHostEnv(tempRoot, tempWeb);
        var store = new PrivateXmlStore(env);
        var phonesSvc = new DienThoaiXmlService(env, validator, store);
        var chatSvc = new SupportChatService(store);
        var bankSvc = new BankAccountXmlService(tempData, tempWeb, validator);
        var gw = new VnPayGateway(Options.Create(new VnPayOptions()));
        var whOpts = Options.Create(new BankWebhookOptions { ApiKey = "PHONESTORE-WEBHOOK-2026" });
        var paySvc = new PaymentService(store, gw, phonesSvc, chatSvc, bankSvc, whOpts, NullLogger<PaymentService>.Instance);

        // API Key verification
        Assert(paySvc.VerifyWebhookApiKey("Apikey PHONESTORE-WEBHOOK-2026", null), "Valid Apikey header should pass.");
        Assert(paySvc.VerifyWebhookApiKey(null, "PHONESTORE-WEBHOOK-2026"), "Valid X-Api-Key header should pass.");
        Assert(!paySvc.VerifyWebhookApiKey("Apikey WRONG", null), "Wrong API key must fail.");

        // Unknown account rejected
        var unknownAcc = paySvc.HandleBankWebhook(new BankWebhookPayload
        {
            Gateway = "MB", AccountNumber = "9999999999", Content = $"THANHTOAN {testOrderId}", TransferAmount = 34990000, ReferenceCode = "FT000"
        });
        Assert(unknownAcc.HttpStatus == 400 && unknownAcc.Code == "UNKNOWN_ACCOUNT", $"Expected UNKNOWN_ACCOUNT, got {unknownAcc.Code}");

        // Wrong amount rejected
        var wrongAmt = paySvc.HandleBankWebhook(new BankWebhookPayload
        {
            Gateway = "MB", AccountNumber = "0343671496", Content = $"THANHTOAN {testOrderId}", TransferAmount = 10000, ReferenceCode = "FT001"
        });
        Assert(wrongAmt.HttpStatus == 400 && wrongAmt.Code == "INVALID_AMOUNT", $"Expected INVALID_AMOUNT, got {wrongAmt.Code}");

        // Exact amount + MB Bank 0343671496 + bank-stripped hyphens -> PAID_CONFIRMED!
        var stockBefore = phonesSvc.GetById("IPH-16PM-100-256-DES")!.SoLuongTon;
        var okRes = paySvc.HandleBankWebhook(new BankWebhookPayload
        {
            Gateway = "MB", AccountNumber = "0343671496", Content = "THANHTOAN DH20261217TESTMB0001", TransferAmount = 34990000, ReferenceCode = "FT26351999001"
        });
        Assert(okRes.Success && okRes.Code == "PAID_CONFIRMED" && okRes.OrderStatus == "Confirmed" && okRes.PaymentStatus == "Paid",
            $"Expected PAID_CONFIRMED, got {okRes.Code}: {okRes.Message}");
        Assert(phonesSvc.GetById("IPH-16PM-100-256-DES")!.SoLuongTon == stockBefore - 1, "Stock must be decremented by 1 on auto-confirm.");

        // Updated BuyerOrders.xml remains 100% XSD valid
        var xsdAfter = validator.ValidateXml(Path.Combine(tempData, "BuyerOrders.xml"), Path.Combine(tempData, "BuyerOrders.xsd"));
        Assert(xsdAfter.IsValid, "BuyerOrders.xml after webhook failed XSD: " + string.Join("; ", xsdAfter.Errors.Select(e => e.Message)));

        // Duplicate webhook is idempotent (no second stock deduction)
        var dupRes = paySvc.HandleBankWebhook(new BankWebhookPayload
        {
            Gateway = "MB", AccountNumber = "0343671496", Content = $"THANHTOAN {testOrderId}", TransferAmount = 34990000, ReferenceCode = "FT26351999001"
        });
        Assert(dupRes.Success && dupRes.AlreadyPaid, "Duplicate webhook should return AlreadyPaid=true.");
        Assert(phonesSvc.GetById("IPH-16PM-100-256-DES")!.SoLuongTon == stockBefore - 1, "Duplicate webhook must NOT deduct stock twice.");
    }
    finally
    {
        if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true);
    }
});

Console.WriteLine();
Console.WriteLine($"Test Summary: {passed} passed, {failed} failed (Total: {passed + failed})");
return failed == 0 ? 0 : 1;

sealed class FakeHostEnv(string contentRoot, string webRoot) : Microsoft.AspNetCore.Hosting.IWebHostEnvironment
{
    public string ApplicationName { get; set; } = "QuanLyBanDienThoai.Tests";
    public Microsoft.Extensions.FileProviders.IFileProvider WebRootFileProvider { get; set; } = new Microsoft.Extensions.FileProviders.NullFileProvider();
    public string WebRootPath { get; set; } = webRoot;
    public string EnvironmentName { get; set; } = "Development";
    public string ContentRootPath { get; set; } = contentRoot;
    public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = new Microsoft.Extensions.FileProviders.NullFileProvider();
}
