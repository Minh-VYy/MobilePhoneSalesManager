using System.Xml.Linq;
using QuanLyBanDienThoai.Models;
using QuanLyBanDienThoai.Services;

var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
var dataDir = Path.Combine(root, "Data");
var validator = new XmlValidationService();
var xslt = new XsltTransformService(root);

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

void Assert(bool condition, string message)
{
    if (!condition) throw new Exception(message);
}

// 1. Validate all 7 XML/XSD pairs
var schemaPairs = new (string Xml, string Xsd)[]
{
    ("DienThoai.xml", "DienThoai.xsd"),
    ("HoaDon.xml", "HoaDon.xsd"),
    ("MobileStoreDatabase.xml", "MobileStoreDatabase.xsd"),
    ("Vouchers.xml", "Vouchers.xsd"),
    ("BuyerOrders.xml", "BuyerOrders.xsd"),
    ("QuangCao.xml", "QuangCao.xsd"),
    ("TinTuc.xml", "TinTuc.xsd")
};

foreach (var (xml, xsd) in schemaPairs)
{
    Run($"XSD Validation: {xml} <-> {xsd}", () =>
    {
        var result = validator.ValidateXml(Path.Combine(dataDir, xml), Path.Combine(dataDir, xsd));
        Assert(result.IsValid, string.Join("; ", result.Errors.Select(e => $"L{e.LineNumber}: {e.Message}")));
    });
}

// 2. Negative XSD validation test
Run("XSD Validation rejects invalid XML content", () =>
{
    var badXml = "<DanhSachTinTuc><TinTuc><MaTT>INVALID</MaTT></TinTuc></DanhSachTinTuc>";
    var result = validator.ValidateXmlContent(badXml, Path.Combine(dataDir, "TinTuc.xsd"));
    Assert(!result.IsValid && result.Errors.Count > 0, "Expected invalid XML to fail XSD validation.");
});

// 3. XSLT Catalogue & Invoice tests
Run("XSLT Transform: DienThoaiCatalogue.xslt produces HTML", () =>
{
    var html = xslt.TransformXmlToHtml(Path.Combine("Data", "DienThoai.xml"), Path.Combine("XSLT", "DienThoaiCatalogue.xslt"));
    Assert(!string.IsNullOrWhiteSpace(html) && !html.Contains("alert-danger"), "XSLT catalogue transform failed.");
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

// 6. XML <-> SQL Server T-SQL round-trip conversion tests (with XSD verification)
var converter = new XmlSqlConverterService(dataDir, validator);
foreach (var key in new[] { "products", "invoices", "news" })
{
    Run($"XML <-> SQL Round-Trip ({key}): Export T-SQL -> Reconstruct XML -> XSD Valid", () =>
    {
        var exported = converter.ExportXmlToSql(key);
        Assert(exported.Success && exported.RecordCount > 0 && exported.SqlScript.Contains("INSERT INTO"), $"Export failed for {key}: {exported.Message}");

        var imported = converter.ConvertSqlToXml(key, exported.SqlScript);
        Assert(imported.Success && imported.Validation.IsValid, $"Reconstructed XML invalid for {key}: {imported.Message}");
        Assert(imported.RecordCount == exported.RecordCount, $"Record count mismatch for {key}: exported {exported.RecordCount}, imported {imported.RecordCount}");
    });
}

Console.WriteLine();
Console.WriteLine($"Test Summary: {passed} passed, {failed} failed (Total: {passed + failed})");
return failed == 0 ? 0 : 1;
