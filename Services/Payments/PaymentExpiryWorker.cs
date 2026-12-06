namespace QuanLyBanDienThoai.Services.Payments;

/// <summary>Chạy nền mỗi phút: tự hủy đơn VNPay quá hạn mà chưa thanh toán để trả lại lượt voucher.</summary>
public sealed class PaymentExpiryWorker(IServiceScopeFactory scopes, ILogger<PaymentExpiryWorker> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval);
        do
        {
            try
            {
                using var scope = scopes.CreateScope();
                var expired = scope.ServiceProvider.GetRequiredService<CustomerOrderService>().ExpireOverdueOnlinePayments(DateTimeOffset.UtcNow);
                if (expired > 0) logger.LogInformation("Đã tự hủy {Count} đơn VNPay quá hạn thanh toán", expired);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                logger.LogError(error, "Lỗi khi hủy đơn VNPay quá hạn");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}

