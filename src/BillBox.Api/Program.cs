using BillBox.ReceiptScan;
using System.Text.Json.Serialization;
using BillBox.Api;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Options;

var builder = WebApplication.CreateBuilder(args);

builder.Services.Configure<EsewaOptions>(builder.Configuration.GetSection("Esewa"));
builder.Services.Configure<ReminderOptions>(builder.Configuration.GetSection("Reminders"));
builder.Services.Configure<PrizeOptions>(builder.Configuration.GetSection("Prize"));
builder.Services.Configure<AuthOptions>(builder.Configuration.GetSection("Auth"));
builder.Services.AddSingleton<JsonStore>();
builder.Services.AddSingleton<DrawCalendar>();
builder.Services.AddSingleton<LinkSigner>();
builder.Services.AddSingleton<ISmsSender, LogSmsSender>();
builder.Services.AddHttpClient<EsewaService>(c => c.Timeout = TimeSpan.FromSeconds(15));
builder.Services.Configure<KhaltiOptions>(builder.Configuration.GetSection("Khalti"));
builder.Services.AddHttpClient<KhaltiService>(c => c.Timeout = TimeSpan.FromSeconds(15));
// Receipt reader (src/BillBox.ReceiptScan). Its providers read API keys from environment variables
// (GEMINI_API_KEY, GROQ_API_KEY…). A Gemini key saved as Ocr:GeminiApiKey (user-secrets) is passed on too.
if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("GEMINI_API_KEY")) && builder.Configuration["Ocr:GeminiApiKey"] is { Length: > 0 } gk)
    Environment.SetEnvironmentVariable("GEMINI_API_KEY", gk);
// More keys for fallback providers or more free quota: dotnet user-secrets set "ReceiptScan:Keys:GROQ_API_KEY" "…"
// (also GEMINI_API_KEY_2, GEMINI_API_KEY_3, NVIDIA_API_KEY, CLOUDFLARE_API_KEY + CLOUDFLARE_ACCOUNT_ID, ANTHROPIC_API_KEY, KIMI_API_KEY…)
foreach (var kv in builder.Configuration.GetSection("ReceiptScan:Keys").GetChildren())
    if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable(kv.Key)) && kv.Value is { Length: > 0 } v)
        Environment.SetEnvironmentVariable(kv.Key, v);
builder.Services.AddScoped<BillBox.ReceiptScan.IReceiptDuplicateStore, StoreDuplicateCheck>();
builder.Services.AddReceiptScan(builder.Configuration.GetSection("ReceiptScan"));
builder.Services.Configure<OcrOptions>(builder.Configuration.GetSection("Ocr"));
builder.Services.AddHttpClient<CloudOcr>(c => c.Timeout = TimeSpan.FromSeconds(25));
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));

builder.Services.AddAuthentication(SessionAuthHandler.SchemeName)
    .AddScheme<AuthenticationSchemeOptions, SessionAuthHandler>(SessionAuthHandler.SchemeName, null);
builder.Services.AddAuthorization();

// The mobile app runs from capacitor://localhost (iOS) or http://localhost (Android) and calls this API cross-origin.
// Bearer tokens, no cookies, so any origin is safe to allow. Tighten to known origins for a public deployment.
builder.Services.AddCors(o => o.AddDefaultPolicy(p => p.AllowAnyOrigin().AllowAnyHeader().AllowAnyMethod()));

builder.Services.Configure<ForwardedHeadersOptions>(o =>
{
    // Lets an HTTPS tunnel or reverse proxy in front of the API produce correct eSewa return URLs.
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedHost;
    o.KnownNetworks.Clear();
    o.KnownProxies.Clear();
});

var app = builder.Build();

app.UseForwardedHeaders();
app.UseCors();
app.UseDefaultFiles();
app.UseStaticFiles();
app.UseAuthentication();
app.UseAuthorization();

app.MapGet("/api/config", (EsewaService esewa, CloudOcr ocr, IOptions<PrizeOptions> prize) => new
{
    esewaMode = esewa.Mode,
    cloudOcr = ocr.Enabled,
    minimumAmount = prize.Value.MinimumAmount,
    claimWindowDays = prize.Value.ClaimWindowDays,
    // never expose merchant secrets
    merchants = prize.Value.Merchants.Select(m => new { m.Id, m.Name, m.Pan, m.Area }),
});

app.MapAuth();
app.MapPayments();
app.MapReceipts();
app.MapEntries();
CloudOcr.Map(app);
app.MapScan();
app.MapLottery();

app.Run();
