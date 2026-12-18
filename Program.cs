using QuanLyBanDienThoai;
using QuanLyBanDienThoai.Services;
using QuanLyBanDienThoai.Services.Payments;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Localization;
using System.Globalization;
using System.Security.Claims;
using System.Threading.RateLimiting;

CultureInfo.DefaultThreadCurrentCulture = CultureInfo.DefaultThreadCurrentUICulture = AppCulture.Data;
CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = AppCulture.Data;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
builder.Services.AddControllersWithViews();
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(options =>
{
    options.Cookie.Name = "PhoneStore.Auth";
    options.Cookie.HttpOnly = true;
    options.Cookie.SameSite = SameSiteMode.Lax;
    options.LoginPath = "/Account/Login";
    options.AccessDeniedPath = "/Account/AccessDenied";
    options.ExpireTimeSpan = TimeSpan.FromMinutes(30);
    options.SlidingExpiration = true;
    options.Events.OnValidatePrincipal = async context =>
    {
        var account = context.HttpContext.RequestServices.GetRequiredService<AccountService>()
            .Find(context.Principal?.FindFirstValue(ClaimTypes.NameIdentifier));
        if (account == null || account.SecurityStamp != context.Principal?.FindFirstValue("SecurityStamp") || account.Role != context.Principal?.FindFirstValue(ClaimTypes.Role))
        { context.RejectPrincipal(); await context.HttpContext.SignOutAsync(); }
    };
    options.Events.OnRedirectToLogin = context =>
    {
        if (context.Request.Headers.Accept.ToString().Contains("application/json") || context.Request.Path.StartsWithSegments("/Support/Events")) context.Response.StatusCode = 401;
        else context.Response.Redirect(context.RedirectUri);
        return Task.CompletedTask;
    };
    options.Events.OnRedirectToAccessDenied = context =>
    {
        if (context.Request.Headers.Accept.ToString().Contains("application/json")) context.Response.StatusCode = 403;
        else context.Response.Redirect(context.RedirectUri);
        return Task.CompletedTask;
    };
});
builder.Services.AddAuthorization();
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = 429;
    options.AddPolicy("auth", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "local", _ => new FixedWindowRateLimiterOptions { PermitLimit = 12, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
    options.AddPolicy("chat", context => RateLimitPartition.GetFixedWindowLimiter(
        context.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "guest", _ => new FixedWindowRateLimiterOptions { PermitLimit = 30, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
});

// Register MongoDB NoSQL Core & Domain Services
builder.Services.AddSingleton<MongoDbContext>();
builder.Services.AddSingleton<AccountService>();
builder.Services.AddSingleton<SupportChatService>();
builder.Services.AddSingleton<BankAccountService>();
builder.Services.AddSingleton<PhoneDetailService>();
builder.Services.AddTransient<DienThoaiService>();
builder.Services.AddTransient<HoaDonService>();
builder.Services.AddTransient<QuangCaoService>();
builder.Services.AddTransient<StockUnitService>();
builder.Services.AddTransient<VoucherService>();
builder.Services.AddTransient<TinTucService>();
builder.Services.AddTransient<CustomerOrderService>();

// Thanh toán online VNPay & VietQR Bank Webhook
builder.Services.Configure<VnPayOptions>(builder.Configuration.GetSection(VnPayOptions.SectionName));
builder.Services.Configure<BankWebhookOptions>(builder.Configuration.GetSection(BankWebhookOptions.SectionName));
builder.Services.AddSingleton<IPaymentGateway, VnPayGateway>();
builder.Services.AddTransient<PaymentService>();
builder.Services.AddHostedService<PaymentExpiryWorker>();

var app = builder.Build();

// Configure the HTTP request pipeline.
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Home/Error");
    app.UseHsts();
}

app.UseHttpsRedirection();
app.UseRequestLocalization(new RequestLocalizationOptions
{
    DefaultRequestCulture = new RequestCulture(AppCulture.Data),
    SupportedCultures = [AppCulture.Data],
    SupportedUICultures = [AppCulture.Data],
    RequestCultureProviders = []
});
app.UseStaticFiles();

app.UseRouting();

app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();

// Khởi tạo Collections kèm $jsonSchema Validator, Indexes và Seed dữ liệu JSON mẫu khi kết nối MongoDB sẵn sàng.
try
{
    var mongo = app.Services.GetRequiredService<MongoDbContext>();
    mongo.EnsureInitialized();
    _ = app.Services.GetRequiredService<AccountService>();
}
catch (Exception ex)
{
    app.Logger.LogWarning(ex, "Chưa thể khởi tạo MongoDB lúc mở ứng dụng. Hãy chạy `docker compose up -d` để bật MongoDB tại localhost:27017.");
}

app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Home}/{action=Index}/{id?}");

app.Run();
