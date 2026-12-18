using MongoDB.Driver;
using QuanLyBanDienThoai.Models;

namespace QuanLyBanDienThoai.Services;

/// <summary>Quản lý hóa đơn bán hàng tại quầy POS trên MongoDB (Collection: invoices).</summary>
public sealed class HoaDonService(MongoDbContext db, DienThoaiService phones)
{
    public List<HoaDonModel> GetAll() => db.Invoices
        .Find(FilterDefinition<InvoiceDocument>.Empty)
        .SortByDescending(x => x.NgayLap)
        .ToList()
        .Select(Map)
        .ToList();

    public HoaDonModel? GetById(string maHd)
    {
        if (string.IsNullOrWhiteSpace(maHd)) return null;
        var doc = db.Invoices.Find(x => x.MaHD == maHd).FirstOrDefault();
        return doc == null ? null : Map(doc);
    }

    public (bool Success, string Message, string MaHD, ValidationResultModel? Validation) CreateInvoice(CreateHoaDonInputModel input)
    {
        try
        {
            if (!Guid.TryParse(input.CheckoutToken, out _))
                throw new InvalidOperationException("Mã phiên lập hóa đơn không hợp lệ. Hãy mở lại màn hình POS.");
            if (!input.PaymentConfirmed || input.PaymentMethod is not ("Cash" or "BankTransfer"))
                throw new InvalidOperationException("Xác nhận thanh toán và chọn tiền mặt hoặc chuyển khoản trước khi xuất hóa đơn.");
            if (input.Items == null || input.Items.Count is < 1 or > 100 || input.Items.Any(x => x.SoLuong is < 1 or > 999))
                throw new InvalidOperationException("Chọn từ 1 đến 100 phiên bản, số lượng mỗi phiên bản từ 1 đến 999.");

            lock (MongoDbContext.SyncLock)
            {
                var existing = db.Invoices.Find(x => x.CheckoutToken == input.CheckoutToken).FirstOrDefault();
                if (existing != null)
                    return (true, "Hóa đơn này đã được lưu trước đó.", existing.MaHD, null);

                int maxNum = 0;
                foreach (var id in db.Invoices.Find(FilterDefinition<InvoiceDocument>.Empty).Project(x => x.MaHD).ToList())
                {
                    if (int.TryParse(id.Replace("HD", "", StringComparison.OrdinalIgnoreCase), out var n) && n > maxNum)
                        maxNum = n;
                }

                var invoice = new HoaDonModel
                {
                    MaHD = $"HD{(maxNum + 1):D3}",
                    CheckoutToken = input.CheckoutToken,
                    PaymentMethod = input.PaymentMethod,
                    NgayLap = DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(7)).DateTime,
                    KhachHang = new KhachHangModel
                    {
                        TenKH = input.TenKH.Trim(),
                        SoDienThoai = input.SoDienThoai.Trim(),
                        DiaChi = input.DiaChi.Trim()
                    },
                    NhanVien = input.NhanVien,
                    GhiChu = input.GhiChu
                };

                var lines = input.Items.GroupBy(x => x.MaSP, StringComparer.OrdinalIgnoreCase)
                    .Select(group => new
                    {
                        Id = group.Key,
                        Quantity = group.Sum(x => x.SoLuong),
                        Codes = group.SelectMany(x => x.UnitCodes ?? []).Select(StockUnitService.Normalize).ToList()
                    }).ToList();

                var usedCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var line in lines)
                {
                    var phone = phones.FindByIdIgnoreCase(line.Id)
                        ?? throw new InvalidOperationException($"Sản phẩm {line.Id} không còn tồn tại.");
                    if (line.Quantity > 999 || phone.SoLuongTon < line.Quantity)
                        throw new InvalidOperationException($"Sản phẩm {phone.TenSP} không đủ tồn kho cho số lượng đã chọn.");
                    if (line.Codes.Count != line.Quantity)
                        throw new InvalidOperationException($"Cần quét đủ {line.Quantity} mã IMEI/serial cho {phone.TenSP} trước khi xuất hóa đơn.");

                    var canonicalCodes = new List<string>();
                    foreach (var code in line.Codes)
                    {
                        var unit = StockUnitService.FindByCode(db, code)
                            ?? throw new InvalidOperationException($"Mã máy {code} chưa được đăng ký trong kho.");
                        if (!string.Equals(unit.ProductId, phone.MaSP, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidOperationException($"Mã máy {code} không thuộc phiên bản đang chọn.");
                        if (unit.Status != "Available")
                            throw new InvalidOperationException($"Máy {code} đã bán hoặc đang được giữ cho một đơn trực tuyến. Không thể bán lại.");
                        if (!usedCodes.Add(unit.Code))
                            throw new InvalidOperationException($"Máy {unit.Code} được quét trùng trong hóa đơn.");
                        canonicalCodes.Add(unit.Code);
                    }

                    invoice.ChiTiet.Add(new ChiTietHoaDonModel
                    {
                        MaSP = phone.MaSP,
                        TenSP = phone.TenSP,
                        SoLuong = line.Quantity,
                        UnitCodes = canonicalCodes,
                        DonGia = phone.GiaBan
                    });
                }

                invoice.TongTien = invoice.ChiTiet.Sum(x => x.ThanhTien);

                var doc = new InvoiceDocument
                {
                    MaHD = invoice.MaHD,
                    NgayLap = DateTime.SpecifyKind(invoice.NgayLap, DateTimeKind.Utc),
                    KhachHang = new InvoiceCustomerDoc
                    {
                        TenKH = invoice.KhachHang.TenKH,
                        SoDienThoai = invoice.KhachHang.SoDienThoai,
                        DiaChi = invoice.KhachHang.DiaChi
                    },
                    NhanVien = invoice.NhanVien,
                    ChiTiet = invoice.ChiTiet.Select(c => new InvoiceItemDoc
                    {
                        MaSP = c.MaSP,
                        TenSP = c.TenSP,
                        SoLuong = c.SoLuong,
                        DonGia = c.DonGia,
                        ThanhTien = c.ThanhTien,
                        UnitCodes = c.UnitCodes
                    }).ToList(),
                    TongTien = invoice.TongTien,
                    GhiChu = invoice.GhiChu ?? "",
                    CheckoutToken = invoice.CheckoutToken,
                    PaymentMethod = invoice.PaymentMethod
                };

                db.Invoices.InsertOne(doc);

                foreach (var line in invoice.ChiTiet)
                {
                    db.Products.UpdateOne(x => x.MaSP == line.MaSP, Builders<ProductDocument>.Update
                        .Inc(x => x.SoLuongTon, -line.SoLuong)
                        .Set(x => x.UpdatedAt, DateTime.UtcNow));
                    foreach (var code in line.UnitCodes)
                        StockUnitService.MarkSold(db, code, invoice.MaHD, "POS", line.DonGia, invoice.NhanVien);
                }

                return (true, $"Đã lưu hóa đơn {invoice.MaHD} vào MongoDB và cập nhật tồn kho.", invoice.MaHD,
                    new ValidationResultModel { CollectionName = MongoSchemaCatalog.Invoices, IsValid = true });
            }
        }
        catch (InvalidOperationException error)
        {
            return (false, error.Message, "", null);
        }
        catch (MongoWriteException ex)
        {
            return (false, "Hóa đơn vi phạm ràng buộc $jsonSchema trong MongoDB.", "",
                new ValidationResultModel
                {
                    CollectionName = MongoSchemaCatalog.Invoices,
                    IsValid = false,
                    Errors = [new SchemaValidationError { Field = "invoices", Message = ex.WriteError?.Message ?? ex.Message }]
                });
        }
    }

    private static HoaDonModel Map(InvoiceDocument d) => new()
    {
        MaHD = d.MaHD,
        CheckoutToken = d.CheckoutToken,
        PaymentMethod = string.IsNullOrWhiteSpace(d.PaymentMethod) ? "Unknown" : d.PaymentMethod,
        NgayLap = DateTime.SpecifyKind(d.NgayLap, DateTimeKind.Utc),
        KhachHang = new KhachHangModel
        {
            TenKH = d.KhachHang.TenKH,
            SoDienThoai = d.KhachHang.SoDienThoai,
            DiaChi = d.KhachHang.DiaChi
        },
        NhanVien = d.NhanVien,
        ChiTiet = d.ChiTiet.Select(c => new ChiTietHoaDonModel
        {
            MaSP = c.MaSP,
            TenSP = c.TenSP,
            SoLuong = c.SoLuong,
            UnitCodes = c.UnitCodes ?? [],
            DonGia = c.DonGia
        }).ToList(),
        TongTien = d.TongTien,
        GhiChu = d.GhiChu
    };
}
