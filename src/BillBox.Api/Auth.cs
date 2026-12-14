using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace BillBox.Api;

/// <summary>Sends the one-time code. Swap <see cref="LogSmsSender"/> for a real gateway (Sparrow SMS, Aakash SMS…).</summary>
public interface ISmsSender
{
    Task SendAsync(string phone, string message, CancellationToken ct);
}

public sealed class LogSmsSender(ILogger<LogSmsSender> log) : ISmsSender
{
    public Task SendAsync(string phone, string message, CancellationToken ct)
    {
        log.LogWarning("SMS to {Phone}: {Message}", phone, message);   // Warning so it stands out in the console
        return Task.CompletedTask;
    }
}

/// <summary>Bearer-token sessions: the client sends "Authorization: Bearer &lt;token&gt;"; only a hash is stored.</summary>
public sealed class SessionAuthHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder, JsonStore store)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "Session";

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var header = Request.Headers.Authorization.ToString();
        if (!header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return AuthenticateResult.NoResult();
        var hash = Auth.Hash(header[7..].Trim());
        var now = DateTimeOffset.UtcNow;
        var user = await store.ReadAsync(d =>
        {
            var s = d.Sessions.FirstOrDefault(x => x.TokenHash == hash && x.ExpiresAt > now);
            return s is null ? null : d.Users.FirstOrDefault(u => u.Id == s.UserId);
        });
        if (user is null) return AuthenticateResult.Fail("Session expired or invalid.");

        var identity = new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, user.Id), new Claim(ClaimTypes.MobilePhone, user.Phone)], SchemeName);
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName));
    }
}

public static partial class Auth
{
    [GeneratedRegex(@"^9[678]\d{8}$")] private static partial Regex NepalMobile();

    public static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    /// <summary>Accepts "98xxxxxxxx", "+977 98xxxxxxxx", "977-98…"; returns the 10-digit number or null.</summary>
    public static string? NormalizePhone(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return null;
        var digits = new string(input.Where(char.IsDigit).ToArray());
        if (digits.StartsWith("977") && digits.Length == 13) digits = digits[3..];
        return NepalMobile().IsMatch(digits) ? digits : null;
    }

    public static void MapAuth(this WebApplication app)
    {
        var auth = app.MapGroup("/api/auth");

        auth.MapPost("/otp", async (OtpRequest body, JsonStore store, ISmsSender sms, IOptions<AuthOptions> opt, CancellationToken ct) =>
        {
            var phone = NormalizePhone(body.Phone);
            if (phone is null)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["phone"] = ["Enter a Nepali mobile number, e.g. 98XXXXXXXX."] });

            var o = opt.Value;
            var now = DateTimeOffset.UtcNow;
            var code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
            var salt = Convert.ToHexString(RandomNumberGenerator.GetBytes(8));

            var wait = await store.WriteAsync(d =>
            {
                d.Otps.RemoveAll(x => x.ExpiresAt < now.AddHours(-1));   // housekeeping
                var last = d.Otps.Where(x => x.Phone == phone).MaxBy(x => x.CreatedAt);
                if (last is not null && (now - last.CreatedAt).TotalSeconds < o.ResendCooldownSeconds)
                    return (int)Math.Ceiling(o.ResendCooldownSeconds - (now - last.CreatedAt).TotalSeconds);
                d.Otps.Add(new OtpChallenge
                {
                    Id = Ids.New("OTP"), Phone = phone, Salt = salt, CodeHash = Hash(salt + code),
                    CreatedAt = now, ExpiresAt = now.AddSeconds(o.CodeTtlSeconds)
                });
                return 0;
            });
            if (wait > 0) return Results.Json(new { error = $"Wait {wait} s before asking for another code.", retryAfter = wait }, statusCode: 429);

            await sms.SendAsync(phone, $"Your BillBox code is {code}. It expires in {o.CodeTtlSeconds / 60} minutes.", ct);
            return Results.Ok(new { phone, expiresIn = o.CodeTtlSeconds, devCode = o.ShowCodeInResponse ? code : null });
        });

        auth.MapPost("/verify", async (VerifyRequest body, JsonStore store, IOptions<AuthOptions> opt) =>
        {
            var phone = NormalizePhone(body.Phone);
            var code = body.Code?.Trim() ?? "";
            if (phone is null || code.Length != 6) return Results.BadRequest(new { error = "Enter the 6-digit code." });

            var o = opt.Value;
            var now = DateTimeOffset.UtcNow;
            var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

            var result = await store.WriteAsync<(string? Error, User? User, bool IsNew)>(d =>
            {
                var c = d.Otps.Where(x => x.Phone == phone && x.UsedAt is null && x.ExpiresAt > now).MaxBy(x => x.CreatedAt);
                if (c is null) return ("The code has expired. Ask for a new one.", null, false);
                if (++c.Attempts > o.MaxAttempts) { c.UsedAt = now; return ("Too many tries. Ask for a new code.", null, false); }
                if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Hash(c.Salt + code)), Encoding.ASCII.GetBytes(c.CodeHash)))
                    return ("That code is not right.", null, false);
                c.UsedAt = now;

                var user = d.Users.FirstOrDefault(u => u.Phone == phone);
                var isNew = user is null;
                if (user is null)
                {
                    user = new User { Id = Ids.New("USR"), Phone = phone, CreatedAt = now };
                    d.Users.Add(user);
                }
                user.LastSeenAt = now;
                d.Sessions.RemoveAll(s => s.ExpiresAt < now);
                d.Sessions.Add(new Session
                {
                    Id = Ids.New("SES"), UserId = user.Id, TokenHash = Hash(token), Device = body.Device?.Trim() is { Length: > 0 } dv ? dv[..Math.Min(dv.Length, 80)] : null,
                    CreatedAt = now, ExpiresAt = now.AddDays(o.SessionDays)
                });
                return (null, user, isNew);
            });

            return result.Error is not null
                ? Results.BadRequest(new { error = result.Error })
                : Results.Ok(new { token, isNew = result.IsNew, user = new { result.User!.Id, result.User.Phone, result.User.Name } });
        });

        var me = app.MapGroup("/api").RequireAuthorization();

        me.MapGet("/me", async (ClaimsPrincipal p, JsonStore store) =>
            await store.ReadAsync(d => d.Users.First(u => u.Id == p.UserId()) is var u ? new { u.Id, u.Phone, u.Name, u.Address, u.CreatedAt } : null));

        me.MapPut("/me", async (ProfileRequest body, ClaimsPrincipal p, JsonStore store) =>
        {
            var name = body.Name?.Trim();
            var address = body.Address?.Trim();
            if (name is { Length: > 60 }) return Results.BadRequest(new { error = "Name is too long." });
            if (address is { Length: > 160 }) return Results.BadRequest(new { error = "Address is too long." });
            await store.WriteAsync(d =>
            {
                var u = d.Users.First(x => x.Id == p.UserId());
                if (body.Name is not null) u.Name = string.IsNullOrEmpty(name) ? null : name;
                if (body.Address is not null) u.Address = string.IsNullOrEmpty(address) ? null : address;
                return 0;
            });
            return Results.NoContent();
        });

        me.MapPost("/auth/logout", async (HttpRequest req, JsonStore store) =>
        {
            var hash = Hash(req.Headers.Authorization.ToString()[7..].Trim());
            await store.WriteAsync(d => d.Sessions.RemoveAll(s => s.TokenHash == hash));
            return Results.NoContent();
        });

        // Store policy: users must be able to delete their account and data from inside the app.
        me.MapDelete("/me", async (ClaimsPrincipal p, JsonStore store) =>
        {
            var uid = p.UserId();
            var files = await store.WriteAsync(d =>
            {
                var f = d.Receipts.Where(r => r.UserId == uid).Select(r => r.ImageFile).ToList();
                d.Receipts.RemoveAll(r => r.UserId == uid);
                d.Payments.RemoveAll(x => x.UserId == uid);
                d.Entries.RemoveAll(x => x.UserId == uid);
                d.Reminders.RemoveAll(x => x.UserId == uid);
                d.Sessions.RemoveAll(x => x.UserId == uid);
                var phone = d.Users.First(u => u.Id == uid).Phone;
                d.Otps.RemoveAll(x => x.Phone == phone);
                d.Users.RemoveAll(u => u.Id == uid);
                return f;
            });
            foreach (var f in files)
            {
                var path = Path.Combine(store.ReceiptDir, f);
                if (File.Exists(path)) File.Delete(path);
            }
            return Results.NoContent();
        });
    }
}
