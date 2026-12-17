using System.Xml.Linq;
using Microsoft.Extensions.Options;
using QuanLyBanDienThoai.Models;
using QuanLyBanDienThoai.Services.Payments;

namespace QuanLyBanDienThoai.Services;

public sealed class CustomerOrderService(PrivateXmlStore store, DienThoaiXmlService phones, PhoneDetailXmlService details, SupportChatService chat,
    VoucherService vouchers, IOptions<VnPayOptions> vnPay, BankAccountXmlService bankAccounts)
{
    public List<BuyerOrder> GetAll(string? accountId = null) => store.Read("BuyerOrders.xml", "Orders", root => root.Elements("Order")
        .Where(x => accountId == null || (string?)x.Attribute("accountId") == accountId).Select(Map).OrderByDescending(x => x.CreatedAt).ToList());
    public BuyerOrder? Get(string id) => store.Read("BuyerOrders.xml", "Orders", root => root.Elements("Order").Where(x => (string?)x.Attribute("id") == id).Select(Map).FirstOrDefault());
    public HashSet<string> PurchasedProductIds(string accountId) => GetAll(accountId).Where(x => x.Status == "Delivered")
        .SelectMany(x => x.Items).Where(x => x.Quantity > 0).Select(x => x.ProductId).ToHashSet(StringComparer.OrdinalIgnoreCase);
    public BuyerOrder? DeliveredPurchase(string accountId, string productId) => GetAll(accountId)
        .FirstOrDefault(x => x.Status == "Delivered" && x.Items.Any(i => i.Quantity > 0 && string.Equals(i.ProductId, productId, StringComparison.OrdinalIgnoreCase)));

    public bool IsOnlinePaymentAvailable => vnPay.Value.IsConfigured;
    public bool IsBankTransferAvailable => bankAccounts.GetActive().Count > 0;

    public BuyerOrder Create(string accountId, CustomerOrderRequestModel input)
    {
        if (!Guid.TryParse(input.CheckoutToken, out _) || input.Items.Count is < 1 or > 20 || input.Items.Any(x => x.Quantity is < 1 or > 20))
            throw new InvalidOperationException("Giỏ hàng chưa hợp lệ. Mỗi đơn có tối đa 20 mẫu, mỗi mẫu tối đa 20 máy.");
        if (!PaymentMethods.IsValid(input.PaymentMethod))
            throw new InvalidOperationException("Chọn phương thức thanh toán hợp lệ.");
        if (input.PaymentMethod == PaymentMethods.VnPay && !IsOnlinePaymentAvailable)
            throw new InvalidOperationException("Thanh toán VNPay hiện chưa sẵn sàng. Vui lòng chọn thanh toán khi nhận hàng (COD) hoặc chuyển khoản QR.");
        BankAccountModel? chosenBank = null;
        if (input.PaymentMethod == PaymentMethods.VietQr)
        {
            var activeBanks = bankAccounts.GetActive();
            if (activeBanks.Count == 0)
                throw new InvalidOperationException("Cửa hàng chưa cấu hình tài khoản ngân hàng nhận QR. Vui lòng chọn phương thức thanh toán khác.");
            chosenBank = activeBanks.FirstOrDefault(x => string.Equals(x.Id, input.BankAccountId, StringComparison.OrdinalIgnoreCase))
                         ?? activeBanks.FirstOrDefault(x => x.IsDefault)
                         ?? activeBanks[0];
        }
        lock (PrivateXmlStore.Gate)
        {
            var createdOrder = store.Update("BuyerOrders.xml", "Orders", root =>
            {
                var existing = root.Elements("Order").FirstOrDefault(x => (string?)x.Attribute("accountId") == accountId && (string?)x.Attribute("checkoutToken") == input.CheckoutToken);
                if (existing != null) return Map(existing);
                var quote = Quote(accountId, input.Items, input.VoucherCode);
                var items = quote.Lines.Select(item => new XElement("Item", new XAttribute("productId", item.ProductId), new XElement("Name", item.Name),
                    new XElement("Image", item.Image), new XElement("Options", item.Options), new XElement("UnitPrice", item.UnitPrice),
                    new XElement("Quantity", item.Quantity), new XElement("DiscountAmount", item.DiscountAmount))).ToList();
                var now = DateTimeOffset.UtcNow;
                var order = new XElement("Order", new XAttribute("id", $"DH-{now:yyyyMMdd}-{Guid.NewGuid().ToString("N")[..10].ToUpperInvariant()}"),
                    new XAttribute("accountId", accountId), new XAttribute("checkoutToken", input.CheckoutToken), new XAttribute("createdAt", now.ToString("O")),
                    new XElement("CustomerName", input.CustomerName.Trim()), new XElement("Phone", input.Phone), new XElement("Address", input.Address.Trim()),
                    new XElement("Note", input.Note?.Trim() ?? ""), new XElement("Status", "Pending"), new XElement("Items", items),
                    new XElement("VoucherCode", quote.VoucherCode), new XElement("VoucherTitle", quote.VoucherTitle),
                    new XElement("History", new XElement("Event", new XAttribute("status", "Pending"), new XAttribute("at", now.ToString("O")))),
                    OrderPaymentXml.ToElement(NewPayment(input.PaymentMethod, quote.Lines.Sum(x => x.Total), now, chosenBank?.Id)));
                root.Add(order);
                return Map(order);
            });
            chat.NotifyChanged(accountId);
            return createdOrder;
        }
    }

    public CheckoutQuote Quote(string accountId, List<CustomerOrderRequestItem> requested, string? voucherCode)
    {
        if (requested.Count is < 1 or > 20 || requested.Any(x => x.Quantity is < 1 or > 20))
            throw new InvalidOperationException("Mỗi đơn có từ 1 đến 20 phiên bản, mỗi phiên bản tối đa 20 máy.");
        lock (PrivateXmlStore.Gate)
        {
            var products = phones.GetAll().ToDictionary(x => x.MaSP, StringComparer.OrdinalIgnoreCase);
            var lines = requested.GroupBy(x => x.ProductId, StringComparer.OrdinalIgnoreCase).Select(group =>
            {
                var quantity = group.Sum(x => x.Quantity);
                if (!products.TryGetValue(group.Key ?? "", out var phone) || quantity > Math.Min(20, phone.SoLuongTon))
                    throw new InvalidOperationException("Một sản phẩm đã hết hàng hoặc không đủ số lượng. Hãy cập nhật lại giỏ hàng.");
                var meta = details.GetProductMetadata(phone.MaSP);
                return new BuyerOrderItem { ProductId = phone.MaSP, Name = phone.TenSP, Image = phone.HinhAnh, UnitPrice = phone.GiaBan, Quantity = quantity,
                    Options = $"{meta?.ColorName} · {phone.ThongSo.BoNhoTrong} · Bảo hành {meta?.WarrantyMonths ?? 0} tháng" };
            }).ToList();
            return vouchers.Apply(accountId, voucherCode, lines);
        }
    }

    /// <summary>Đổi trạng thái đơn. <paramref name="ownerId"/> khác null nghĩa là khách tự thao tác (chỉ được hủy).</summary>
    public void ChangeStatus(string id, string next, string? ownerId = null)
    {
        var accountId = "";
        store.UpdateCommerce((root, products, units) =>
        {
            var element = root.Elements("Order").FirstOrDefault(x => (string?)x.Attribute("id") == id);
            if (element == null || (ownerId != null && (string?)element.Attribute("accountId") != ownerId)) throw new InvalidOperationException("Không tìm thấy đơn hàng.");
            var order = Map(element);
            accountId = order.AccountId;
            if (ownerId != null) EnsureCustomerCanCancel(order, next);
            if (!BuyerOrder.NextStatuses(order.Status).Contains(next)) throw new InvalidOperationException("Trạng thái đơn hàng đã thay đổi. Vui lòng tải lại để xem thông tin mới.");
            if (ownerId == null) EnsureAdminCanApply(order, next);

            OrderFulfillment.Apply(element, order, next, products, units);
            if (next == "Cancelled" && order.Payment.IsAwaiting) OrderPaymentXml.SetStatus(element, PaymentStatuses.Cancelled);
        });
        chat.NotifyChanged(accountId);
    }

    /// <summary>
    /// Tự hủy các đơn VNPay quá hạn mà chưa thanh toán (để trả lại lượt voucher).
    /// Chỉ ghi file khi thật sự có đơn quá hạn. Trả về số đơn đã hủy.
    /// </summary>
    public int ExpireOverdueOnlinePayments(DateTimeOffset now)
    {
        var cutoff = now - TimeSpan.FromMinutes(Math.Max(0, vnPay.Value.ExpiryGraceMinutes));
        bool IsOverdue(XElement element) => (string?)element.Element("Status") == "Pending"
            && OrderPaymentXml.Read(element, 0) is { IsOnline: true, IsAwaiting: true, ExpiresAt: { } expiresAt } && expiresAt <= cutoff;

        if (!store.Read("BuyerOrders.xml", "Orders", root => root.Elements("Order").Any(IsOverdue))) return 0;

        var accountIds = store.Update("BuyerOrders.xml", "Orders", root =>
        {
            var expired = root.Elements("Order").Where(IsOverdue).ToList();
            foreach (var element in expired)
            {
                OrderFulfillment.AppendStatus(element, "Cancelled");
                OrderPaymentXml.SetStatus(element, PaymentStatuses.Expired);
            }
            return expired.Select(x => (string)x.Attribute("accountId")!).ToList();
        });
        foreach (var accountId in accountIds.Distinct()) chat.NotifyChanged(accountId);
        return accountIds.Count;
    }

    /// <summary>Admin xác nhận đã nhận tiền chuyển khoản QR và đồng thời duyệt đơn (trừ tồn, giữ mã máy).</summary>
    public void ConfirmBankTransfer(string id)
    {
        var accountId = "";
        store.UpdateCommerce((root, products, units) =>
        {
            var element = root.Elements("Order").FirstOrDefault(x => (string?)x.Attribute("id") == id)
                ?? throw new InvalidOperationException("Không tìm thấy đơn hàng.");
            var order = Map(element);
            accountId = order.AccountId;
            if (!order.Payment.IsBankTransfer)
                throw new InvalidOperationException("Đơn hàng này không sử dụng phương thức chuyển khoản QR.");
            if (order.Payment.IsPaid)
                throw new InvalidOperationException("Đơn hàng này đã được xác nhận thanh toán trước đó.");
            if (order.Status != "Pending")
                throw new InvalidOperationException("Chỉ có thể xác nhận chuyển khoản cho đơn đang chờ xác nhận.");

            order.Payment.Status = PaymentStatuses.Paid;
            order.Payment.PaidAt = DateTimeOffset.UtcNow;
            OrderPaymentXml.Write(element, order.Payment);
            OrderFulfillment.Apply(element, order, "Confirmed", products, units);
        });
        chat.NotifyChanged(accountId);
    }

    private OrderPayment NewPayment(string method, decimal amount, DateTimeOffset now, string? bankAccountId = null) => method switch
    {
        PaymentMethods.VnPay => new OrderPayment { Method = PaymentMethods.VnPay, Status = PaymentStatuses.Unpaid, Amount = amount, ExpiresAt = now.AddMinutes(Math.Max(1, vnPay.Value.ExpireMinutes)) },
        PaymentMethods.VietQr => new OrderPayment { Method = PaymentMethods.VietQr, Status = PaymentStatuses.Unpaid, Amount = amount, BankAccountId = bankAccountId },
        _ => OrderPayment.CodFor(amount)
    };

    private static void EnsureCustomerCanCancel(BuyerOrder order, string next)
    {
        if (order.Status != "Pending" || next != "Cancelled")
            throw new InvalidOperationException("Chỉ có thể hủy đơn đang chờ xác nhận. Hãy nhắn hỗ trợ nếu cần thay đổi đơn đã xác nhận.");
        if (!order.CanCustomerCancel)
            throw new InvalidOperationException("Đơn đã thanh toán online nên không thể tự hủy. Hãy nhắn hỗ trợ để được xử lý.");
    }

    private static void EnsureAdminCanApply(BuyerOrder order, string next)
    {
        if (order.AdminNextStatuses.Contains(next)) return;
        throw new InvalidOperationException(next == "Confirmed"
            ? "Đơn VNPay chưa được thanh toán. Hệ thống sẽ tự xác nhận khi khách thanh toán thành công."
            : "Đơn đã thanh toán online. Chức năng hủy và hoàn tiền chưa được hỗ trợ.");
    }

    internal static BuyerOrder Map(XElement x)
    {
        var order = new BuyerOrder
        {
            Id = (string)x.Attribute("id")!,
            AccountId = (string)x.Attribute("accountId")!,
            CreatedAt = DateTimeOffset.Parse((string)x.Attribute("createdAt")!),
            Status = (string?)x.Element("Status") ?? "Pending",
            CustomerName = (string?)x.Element("CustomerName") ?? "",
            Phone = (string?)x.Element("Phone") ?? "",
            Address = (string?)x.Element("Address") ?? "",
            Note = (string?)x.Element("Note") ?? "",
            VoucherCode = (string?)x.Element("VoucherCode") ?? "",
            VoucherTitle = (string?)x.Element("VoucherTitle") ?? "",
            Items = x.Element("Items")!.Elements("Item").Select(i => new BuyerOrderItem
            {
                ProductId = (string)i.Attribute("productId")!,
                Name = (string)i.Element("Name")!,
                Image = (string?)i.Element("Image") ?? "",
                Options = (string?)i.Element("Options") ?? "",
                UnitPrice = (decimal)i.Element("UnitPrice")!,
                Quantity = (int)i.Element("Quantity")!,
                DiscountAmount = (decimal?)i.Element("DiscountAmount") ?? 0
            }).ToList(),
            History = x.Element("History")!.Elements("Event").Select(e => new OrderEvent((string)e.Attribute("status")!, DateTimeOffset.Parse((string)e.Attribute("at")!))).ToList()
        };
        order.Payment = OrderPaymentXml.Read(x, order.Total);
        return order;
    }
}
