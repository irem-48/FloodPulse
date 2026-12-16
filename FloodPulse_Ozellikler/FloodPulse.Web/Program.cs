using System.Security.Claims;
using System.Threading.RateLimiting;
using FloodPulse.Business.Configuration;
using FloodPulse.Business.External;
using FloodPulse.Business.Interfaces;
using FloodPulse.Business.Services;
using FloodPulse.Business.Storage;
using FloodPulse.DataAccess.Context;
using FloodPulse.DataAccess.Seed;
using FloodPulse.Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

var connectionString = builder.Configuration.GetConnectionString("DefaultConnection")
    ?? throw new InvalidOperationException("DefaultConnection bulunamadı.");

builder.Services.AddDbContext<ApplicationDbContext>(options =>
    options.UseSqlServer(connectionString, sql => sql.MigrationsAssembly("FloodPulse.DataAccess")));

builder.Services.AddIdentity<ApplicationUser, IdentityRole>(options =>
    {
        options.Password.RequiredLength = 8;
        options.Password.RequireNonAlphanumeric = false;
        options.User.RequireUniqueEmail = true;
        options.SignIn.RequireConfirmedAccount = false; // MVP: e-posta doğrulaması yok
    })
    .AddEntityFrameworkStores<ApplicationDbContext>()
    .AddDefaultTokenProviders();

builder.Services.ConfigureApplicationCookie(o =>
{
    o.LoginPath = "/Account/Login";
    o.AccessDeniedPath = "/Account/AccessDenied";
    o.Cookie.HttpOnly = true;
    o.Cookie.SameSite = SameSiteMode.Lax;
});

// Varsayılan olarak TÜM sayfalar oturum ister. Giriş/kayıt/hata sayfaları [AllowAnonymous] ile açıktır.
builder.Services.AddAuthorization(options =>
{
    options.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build();
});

// Yüklenen fotoğraflar wwwroot DIŞINDA saklanır (varsayılan: <proje>/App_Data/uploads)
var uploadsPath = builder.Configuration["Storage:UploadsPath"]
    ?? Path.Combine(builder.Environment.ContentRootPath, "App_Data", "uploads");
builder.Services.AddSingleton<IFileStorage>(_ => new LocalFileStorage(uploadsPath));
builder.Services.AddScoped<IReportService, ReportService>();
builder.Services.AddScoped<IReviewService, ReviewService>();

// Aşama 4: pilot bölge + çevresel veri (Open-Meteo)
builder.Services.Configure<PilotRegionOptions>(builder.Configuration.GetSection(PilotRegionOptions.SectionName));
builder.Services.AddSingleton<IPilotRegion, PilotRegion>();
builder.Services.AddHttpClient<IWeatherDataProvider, OpenMeteoClient>(client =>
{
    client.Timeout = TimeSpan.FromSeconds(15);
    client.DefaultRequestHeaders.UserAgent.ParseAdd("FloodPulse-Prototype/1.0");
});
builder.Services.AddScoped<IEnvironmentalDataService, EnvironmentalDataService>();

// Aşama 5: kural tabanlı risk analizi
builder.Services.Configure<RiskOptions>(builder.Configuration.GetSection(RiskOptions.SectionName));
builder.Services.AddScoped<IRiskAnalysisService, RiskAnalysisService>();

// Aşama 7: yetkili bildirimleri + yağış haritası
builder.Services.AddScoped<INotificationService, NotificationService>();
builder.Services.Configure<WeatherMapOptions>(builder.Configuration.GetSection(WeatherMapOptions.SectionName));
builder.Services.AddHttpClient<IPrecipitationGridProvider, OpenMeteoGridClient>(client =>
{
    client.Timeout = TimeSpan.FromSeconds(30);
    client.DefaultRequestHeaders.UserAgent.ParseAdd("FloodPulse-Prototype/1.0");
});
builder.Services.AddScoped<IPrecipitationMapService, PrecipitationMapService>();

// Aşama 6: müdahale görevleri + dashboard
builder.Services.AddScoped<IInterventionService, InterventionService>();
builder.Services.AddScoped<IDashboardService, DashboardService>();

// Güvenlik: tüm POST/PUT/DELETE istekleri için otomatik CSRF (antiforgery) doğrulaması (derinlemesine savunma)
builder.Services.AddControllersWithViews(options =>
{
    options.Filters.Add(new AutoValidateAntiforgeryTokenAttribute());
});

// Güvenlik: kötüye kullanıma karşı hız sınırı (yalnızca bildirim oluşturma ve giriş/kayıt)
// Geliştirmede test rahatlığı için bildirim sınırı yüksektir. Üretimde varsayılan: saatte 10.
var reportsPerHour = builder.Configuration.GetValue<int?>("RateLimit:ReportsPerHour")
    ?? (builder.Environment.IsDevelopment() ? 1000 : 10);
var authAttemptsPer10Min = builder.Configuration.GetValue<int?>("RateLimit:AuthPer10Minutes") ?? 30;

builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.OnRejected = async (context, ct) =>
    {
        context.HttpContext.Response.ContentType = "text/plain; charset=utf-8";
        await context.HttpContext.Response.WriteAsync("Çok fazla istek gönderdiniz. Lütfen biraz bekleyip tekrar deneyin.", ct);
    };

    options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(ctx =>
    {
        if (HttpMethods.IsPost(ctx.Request.Method))
        {
            var path = ctx.Request.Path;
            var ip = ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown";

            if (path.Equals("/Report/Create", StringComparison.OrdinalIgnoreCase))
            {
                var key = ctx.User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? ip;
                return RateLimitPartition.GetFixedWindowLimiter($"report:{key}", _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = reportsPerHour,
                    Window = TimeSpan.FromHours(1),
                    QueueLimit = 0
                });
            }

            if (path.Equals("/Account/Login", StringComparison.OrdinalIgnoreCase) ||
                path.Equals("/Account/Register", StringComparison.OrdinalIgnoreCase))
            {
                return RateLimitPartition.GetFixedWindowLimiter($"auth:{ip}", _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = authAttemptsPer10Min,
                    Window = TimeSpan.FromMinutes(10),
                    QueueLimit = 0
                });
            }
        }

        return RateLimitPartition.GetNoLimiter("none");
    });
});

var app = builder.Build();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Home/Error");
    app.UseHsts();
}

// Güvenlik başlıkları
app.Use(async (ctx, next) =>
{
    var headers = ctx.Response.Headers;
    headers["X-Content-Type-Options"] = "nosniff";
    headers["X-Frame-Options"] = "DENY";
    headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
    await next();
});

app.UseHttpsRedirection();
app.UseStaticFiles();
app.UseRouting();
app.UseAuthentication();
app.UseRateLimiter();   // kullanıcı kimliğini okuyabilmesi için kimlik doğrulamadan sonra
app.UseAuthorization();

app.MapControllerRoute(name: "default", pattern: "{controller=Home}/{action=Index}/{id?}");

await IdentitySeeder.SeedAsync(app.Services);
await DemoDataSeeder.SeedAsync(app.Services);   // yalnızca "Seed:DemoData": true ise çalışır

app.Run();
