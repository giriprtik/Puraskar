using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.Extensions.Options;

namespace BillBox.Api;

public static class ReceiptEndpoints
{
    public static void MapReceipts(this WebApplication app)
    {
        var api = app.MapGroup("/api").RequireAuthorization();

        // Multipart: image, billNo, sellerPan, amount, billDate (yyyy-MM-dd), keptOriginal, and either
        //   paymentId                     → the bill for a payment made in BillBox (gateway path), or
        //   merchantName + payMethod      → a receipt for something paid outside BillBox (upload path).
        api.MapPost("/receipts", async (HttpRequest req, ClaimsPrincipal user, JsonStore store, DrawCalendar cal, IOptions<PrizeOptions> prize) =>
        {
            if (!req.HasFormContentType) return Results.BadRequest(new { error = "Send multipart/form-data." });
            var uid = user.UserId();
            var form = await req.ReadFormAsync();
            var file = form.Files.GetFile("image");
            var paymentId = form["paymentId"].ToString();
            var billNo = form["billNo"].ToString().Trim();
            var pan = form["sellerPan"].ToString().Trim();
            var billDate = form["billDate"].ToString().Trim();
            var billDateBs = form["billDateBs"].ToString().Trim();
            var merchantName = form["merchantName"].ToString().Trim();
            var method = form["payMethod"].ToString().Trim().ToLowerInvariant();
            var kept = string.Equals(form["keptOriginal"], "true", StringComparison.OrdinalIgnoreCase);
            var details = ScanEndpoints.CleanDetails(form["details"].ToString());
            var fingerprint = form["fingerprint"].ToString() is { Length: > 0 and <= 200 } fpv ? fpv : null;
            decimal.TryParse(form["amount"], NumberStyles.Number, CultureInfo.InvariantCulture, out var amount);
            var upload = string.IsNullOrEmpty(paymentId);

            var errors = new Dictionary<string, string[]>();
            if (file is null || file.Length == 0) errors["image"] = ["A photo of the bill is required."];
            else if (file.Length > 8 * 1024 * 1024) errors["image"] = ["Image must be under 8 MB."];
            if (billNo.Length is 0 or > 60) errors["billNo"] = ["Bill number is required."];
            if (!Loop.Pan().IsMatch(pan)) errors["sellerPan"] = ["Seller PAN must be 9 digits."];
            if (amount <= 0 || amount > 10_000_000) errors["amount"] = ["Amount is required."];
            if (!DateOnly.TryParseExact(billDate, "yyyy-MM-dd", out var bd) || bd > DrawCalendar.TodayInNepal().AddDays(1))
                errors["billDate"] = ["Enter the bill date (not in the future)."];
            if (billDateBs.Length > 20) errors["billDateBs"] = ["Nepali date is too long."];
            if (upload && merchantName.Length is 0 or > 120) errors["merchantName"] = ["Shop name is required."];
            if (upload && !Loop.UploadMethods.Contains(method)) errors["payMethod"] = ["Choose how you paid."];
            if (errors.Count > 0) return Results.ValidationProblem(errors);

            await using var ms = new MemoryStream();
            await file!.CopyToAsync(ms);
            var bytes = ms.ToArray();
            var (ext, contentType) = SniffImage(bytes);
            if (ext is null) return Results.ValidationProblem(new Dictionary<string, string[]> { ["image"] = ["Use a JPEG, PNG or WebP image."] });

            var receiptId = Ids.New("RCP");
            var sha = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

            var result = await store.WriteAsync<(IResult? Error, Receipt? Receipt, string? EntryId)>(d =>
            {
                Payment? p = null;
                if (!upload)
                {
                    p = d.Payments.FirstOrDefault(x => x.Id == paymentId && x.UserId == uid && x.Status == PaymentStatus.Completed);
                    if (p is null) return (Results.NotFound(new { error = "Payment not found." }), null, null);
                    if (p.ReceiptId is not null) return (Results.Conflict(new { error = "This payment already has a bill." }), null, null);
                }
                if (d.Receipts.Any(r => r.UserId == uid && r.Sha256 == sha))
                    return (Results.Conflict(new { error = "You already saved this exact photo." }), null, null);
                // ASSUMPTION: A9 — one invoice registers once; duplicate key = seller PAN + bill number + bill date.
                if (d.Receipts.Any(r => r.UserId == uid && r.SellerPan == pan && r.BillDate == billDate &&
                                        string.Equals(r.BillNo, billNo, StringComparison.OrdinalIgnoreCase)))
                    return (Results.Conflict(new { error = "You already saved this bill (same seller PAN, bill number and date)." }), null, null);

                var r = new Receipt
                {
                    Id = receiptId, UserId = uid, PaymentId = p?.Id, PayMethod = p is null ? method : "esewa",
                    MerchantName = p?.MerchantName ?? merchantName, BillNo = billNo, SellerPan = pan, Amount = amount,
                    BillDate = billDate, BillDateBs = billDateBs.Length > 0 ? billDateBs : null, ImageFile = receiptId + ext, ContentType = contentType!, Sha256 = sha,
                    KeptOriginal = kept, Details = details, Fingerprint = fingerprint, CreatedAt = DateTimeOffset.UtcNow
                };
                d.Receipts.Add(r);
                Loop.OnReceiptSaved(d, r, p, cal, prize.Value);
                var entryId = p?.EntryId ?? d.Entries.FirstOrDefault(e => e.ReceiptId == r.Id)?.Id;
                return (null, r, entryId);
            });

            if (result.Error is not null) return result.Error;
            await File.WriteAllBytesAsync(Path.Combine(store.ReceiptDir, result.Receipt!.ImageFile), bytes);
            return Results.Ok(new { id = receiptId, sha256 = sha, entryId = result.EntryId });
        });

        // Correct what was read from the bill. Same rules as when saving it.
        api.MapPut("/receipts/{id}", (string id, ReceiptUpdateRequest b, ClaimsPrincipal user, JsonStore store, DrawCalendar cal, IOptions<PrizeOptions> prize) =>
        {
            var uid = user.UserId();
            var billNo = b.BillNo?.Trim() ?? ""; var pan = b.SellerPan?.Trim() ?? ""; var billDate = b.BillDate?.Trim() ?? "";
            var bs = b.BillDateBs?.Trim() ?? ""; var name = b.MerchantName?.Trim() ?? ""; var method = (b.PayMethod ?? "").Trim().ToLowerInvariant();
            var errors = new Dictionary<string, string[]>();
            if (billNo.Length is 0 or > 60) errors["billNo"] = ["Bill number is required."];
            if (!Loop.Pan().IsMatch(pan)) errors["sellerPan"] = ["Seller PAN/VAT number must be 9 digits."];
            if (b.Amount is not (> 0 and <= 10_000_000)) errors["amount"] = ["Amount is required."];
            if (!DateOnly.TryParseExact(billDate, "yyyy-MM-dd", out var bd) || bd > DrawCalendar.TodayInNepal().AddDays(1)) errors["billDate"] = ["Enter the bill date (not in the future)."];
            if (bs.Length > 20) errors["billDateBs"] = ["Nepali date is too long."];
            if (name.Length is 0 or > 120) errors["merchantName"] = ["Shop name is required."];
            if (errors.Count > 0) return Task.FromResult(Results.ValidationProblem(errors));

            return store.WriteAsync(d =>
            {
                var r = d.Receipts.FirstOrDefault(x => x.Id == id && x.UserId == uid);
                if (r is null) return Results.NotFound();
                if (d.Receipts.Any(x => x.Id != id && x.UserId == uid && x.SellerPan == pan && x.BillDate == billDate &&
                                        string.Equals(x.BillNo, billNo, StringComparison.OrdinalIgnoreCase)))
                    return Results.Conflict(new { error = "You already saved another bill with this seller PAN, bill number and date." });
                r.BillNo = billNo; r.SellerPan = pan; r.BillDate = billDate; r.BillDateBs = bs.Length > 0 ? bs : null;
                if (b.Details is { } det) r.Details = ScanEndpoints.CleanDetails(det.GetRawText());
                if (r.PaymentId is null)
                {
                    r.Amount = decimal.Round(b.Amount!.Value, 2); r.MerchantName = name;
                    if (Loop.UploadMethods.Contains(method)) r.PayMethod = method;
                }
                Loop.OnReceiptEdited(d, r, cal, prize.Value);
                return Results.Ok(ReceiptDto.From(r));
            });
        });

        api.MapGet("/receipts/{id}/image", async (string id, ClaimsPrincipal user, JsonStore store) =>
        {
            var uid = user.UserId();
            var r = await store.ReadAsync(d => d.Receipts.FirstOrDefault(x => x.Id == id && x.UserId == uid) is { } x
                ? new { x.ImageFile, x.ContentType } : null);
            if (r is null) return Results.NotFound();
            var path = Path.Combine(store.ReceiptDir, r.ImageFile);
            return File.Exists(path) ? Results.File(path, r.ContentType) : Results.NotFound();
        });
    }

    public static (string? Ext, string? ContentType) SniffImage(byte[] b)
    {
        if (b.Length > 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF) return (".jpg", "image/jpeg");
        if (b.Length > 8 && b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47) return (".png", "image/png");
        if (b.Length > 12 && b[0] == 0x52 && b[1] == 0x49 && b[2] == 0x46 && b[3] == 0x46 &&
            b[8] == 0x57 && b[9] == 0x45 && b[10] == 0x42 && b[11] == 0x50) return (".webp", "image/webp");
        return (null, null);
    }
}
