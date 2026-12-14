using System.Net;
using System.Text.Json.Nodes;
using BillBox.ReceiptScan;
using BillBox.ReceiptScan.Extraction;
using BillBox.ReceiptScan.Learning;
using BillBox.ReceiptScan.Models;
using BillBox.ReceiptScan.Normalization;
using BillBox.ReceiptScan.Templates;
using BillBox.ReceiptScan.Validation;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

var baseDir = AppContext.BaseDirectory;
var fixture = File.ReadAllText(Path.Combine(baseDir, "fixtures", "rk-gold-321.model-reply.txt"));
var peaceEye = File.ReadAllText(Path.Combine(baseDir, "fixtures", "peace-eye-331.model-reply.txt"));
string PeaceVariant(Action<JsonObject> edit)
{
    var node = JsonNode.Parse(peaceEye)!.AsObject();
    edit(node);
    return node.ToJsonString();
}
var templates = TemplateRegistry.LoadFromDirectory(Path.Combine(baseDir, "templates"));
var clock = new FixedClock(new DateTimeOffset(2026, 12, 6, 16, 0, 0, TimeSpan.FromHours(5.75)));
var image = new byte[] { 0xFF, 0xD8, 0xFF, 1, 2, 3 };

// Edits the fixture JSON so each test can describe a variant of the same bill.
string Variant(Action<JsonObject> edit)
{
    var node = JsonNode.Parse(ReceiptJson.ExtractJsonObject(fixture)!)!.AsObject();
    edit(node);
    return node.ToJsonString();
}
string Clean() => Variant(n => n["anomalies"] = new JsonArray());

(ReceiptScanService Svc, InMemoryReceiptDuplicateStore Store) Build(params IVisionProvider[] providers)
{
    var (svc, store, _) = BuildAll(templates, providers);
    return (svc, store);
}

(ReceiptScanService Svc, InMemoryReceiptDuplicateStore Store, ReceiptDigitizer Digitizer) BuildAll(TemplateRegistry registry, params IVisionProvider[] providers)
{
    var opts = new ReceiptScanOptions();
    var chain = new VisionProviderChain(providers, opts, NullLogger<VisionProviderChain>.Instance, clock);
    var store = new InMemoryReceiptDuplicateStore();
    var validator = new ReceiptValidator(clock);
    var svc = new ReceiptScanService(chain, registry, validator, store,
        Options.Create(opts), NullLogger<ReceiptScanService>.Instance);
    return (svc, store, new ReceiptDigitizer(svc, chain, registry, validator));
}

(ReceiptScanService Svc, ReceiptDigitizer Digitizer, LearningService Learning) BuildLearning(TemplateRegistry registry, string dataDir, params IVisionProvider[] providers)
{
    var opts = new ReceiptScanOptions();
    var chain = new VisionProviderChain(providers, opts, NullLogger<VisionProviderChain>.Instance, clock);
    var validator = new ReceiptValidator(clock);
    var learning = new LearningService(new FileLearningStore(dataDir), registry, clock);
    var svc = new ReceiptScanService(chain, registry, validator, new InMemoryReceiptDuplicateStore(),
        Options.Create(opts), NullLogger<ReceiptScanService>.Instance, learning);
    return (svc, new ReceiptDigitizer(svc, chain, registry, validator, learning), learning);
}

string TempTemplates()
{
    var dir = Path.Combine(Path.GetTempPath(), "bb-tpl-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(dir);
    foreach (var f in Directory.GetFiles(Path.Combine(baseDir, "templates"))) File.Copy(f, Path.Combine(dir, Path.GetFileName(f)));
    return dir;
}

// Fake provider that answers the field prompt and the layout prompt differently.
IVisionProvider Dual(string name, string fieldsReply, string layoutReply) => new PromptAwareProvider(name, fieldsReply, layoutReply);

const string LayoutReply = """
{"invocation":"॥ श्री गणेशाय नमः ॥","title":"नमूना स्टोर्स","subtitle":"धरान-५",
 "labels":{"billNumber":"बिल नं.","pan":"पान नं.","total":"जम्मा","rate":""},
 "hasPaisaColumn":false,"termsTitle":"नियम","terms":["१. बेचेको सामान फिर्ता हुँदैन ।","2) Keep this bill."],
 "phones":["९८०००००००१"],"theme":{"primary":"not-a-colour","paper":"#FFF6DD"}}
""";

var tests = new List<(string Name, Func<Task> Run)>
{
    ("Devanagari digits → ASCII", () =>
    {
        Assert.Equal("602688415", NepaliText.DigitsOnly("६ ० २ ६ ८ ८ ४ १ ५"));
        Assert.Equal(1150m, NepaliText.ParseAmount("रू १,१५०/-"));
        Assert.Equal(2m, NepaliText.ParseAmount("2 pic"));
        return Task.CompletedTask;
    }),

    ("BS date parse, canonical form, approx AD", () =>
    {
        Assert.True(BsDate.TryParse("२०८३/८/१८", out var d));
        Assert.Equal("2083/08/18", d.ToString());
        var diff = Math.Abs(d.ApproximateAd().DayNumber - new DateOnly(2026, 12, 4).DayNumber);
        Assert.True(diff <= BsDate.ApproximationToleranceDays, $"approx AD off by {diff} days ({d.ApproximateAd()})");
        Assert.True(BsDate.TryParse("18-08-2083", out var d2) && d2 == d);
        Assert.False(BsDate.TryParse("2083/13/01", out _));
        return Task.CompletedTask;
    }),

    ("JSON pulled out of <think> + ```json fence, lenient numbers", () =>
    {
        var r = ReceiptJson.Parse(fixture);
        Assert.Equal(1150m, r.Total);
        Assert.Equal(2m, r.LineItems[0].Quantity);
        Assert.Equal(6, r.WarrantyMonths);
        return Task.CompletedTask;
    }),

    ("Your receipt: matched by PAN, overwritten 200→150 sends it to review", async () =>
    {
        var (svc, _) = Build(new FakeProvider("gemini", fixture));
        var res = await svc.ScanAsync(image, "image/jpeg");
        Assert.Equal("rk-gold-plated-guarantee-card", res.TemplateId);
        Assert.Equal(TemplateMatchKind.Pan, res.MatchedBy);
        Assert.Equal("602688415", res.Receipt.Seller.Pan);
        Assert.Equal("2083/08/18", res.Receipt.DateBs);
        Assert.Equal(ReceiptStatus.NeedsReview, res.Status);
        Assert.Equal(new[] { "OVERWRITTEN_VALUE" }, res.Issues.Select(i => i.Code).ToArray());
        Assert.NotNull(res.Fingerprint);
    }),

    ("Same receipt without the correction → Verified", async () =>
    {
        var (svc, _) = Build(new FakeProvider("gemini", Clean()));
        var res = await svc.ScanAsync(image, "image/jpeg");
        Assert.Equal(ReceiptStatus.Verified, res.Status, string.Join(", ", res.Issues.Select(i => i.Code)));
    }),

    ("Rows don't add up → TOTAL_MISMATCH", async () =>
    {
        var reply = Variant(n => { n["anomalies"] = new JsonArray(); n["total"] = 1250; });
        // second provider agrees, so the mismatch is real, not a misread
        var (svc, _) = Build(new FakeProvider("gemini", reply), new FakeProvider("claude", reply));
        var res = await svc.ScanAsync(image, "image/jpeg");
        Assert.Contains(res.Issues, i => i.Code == "TOTAL_MISMATCH");
        Assert.Contains(res.Issues, i => i.Code == "SECOND_OPINION_AGREED");
        Assert.Equal(ReceiptStatus.NeedsReview, res.Status);
    }),

    ("429 on first provider → falls back and puts it on cooldown", async () =>
    {
        var limited = new FakeProvider("gemini", null, HttpStatusCode.TooManyRequests);
        var (svc, _) = Build(limited, new FakeProvider("claude", Clean()));
        var r1 = await svc.ScanAsync(image, "image/jpeg");
        Assert.Equal("claude", r1.Provider);
        await svc.ScanAsync(new byte[] { 9, 9, 9 }, "image/jpeg");
        Assert.Equal(1, limited.Calls); // skipped while cooling down
    }),

    ("Low PAN confidence + models disagree → PROVIDER_DISAGREEMENT", async () =>
    {
        var shaky = Variant(n => { n["anomalies"] = new JsonArray(); n["fieldConfidence"]!["seller.pan"] = 0.5; });
        var other = Variant(n => { n["anomalies"] = new JsonArray(); n["seller"]!["pan"] = "602888415"; });
        var (svc, _) = Build(new FakeProvider("gemini", shaky), new FakeProvider("claude", other));
        var res = await svc.ScanAsync(image, "image/jpeg");
        Assert.Equal("claude", res.SecondOpinionProvider);
        Assert.Contains(res.Issues, i => i.Code == "PROVIDER_DISAGREEMENT" && i.Field == "seller.pan");
        Assert.Equal(ReceiptStatus.NeedsReview, res.Status);
    }),

    ("Low confidence but both models agree → Verified", async () =>
    {
        var shaky = Variant(n => { n["anomalies"] = new JsonArray(); n["fieldConfidence"]!["dateBs"] = 0.6; });
        var (svc, _) = Build(new FakeProvider("gemini", shaky), new FakeProvider("claude", Clean()));
        var res = await svc.ScanAsync(image, "image/jpeg");
        Assert.Equal(ReceiptStatus.Verified, res.Status, string.Join(", ", res.Issues.Select(i => i.Code)));
    }),

    ("Same bill uploaded twice (different photo) → Rejected DUPLICATE", async () =>
    {
        var (svc, store) = Build(new FakeProvider("gemini", Clean()));
        var first = await svc.ScanAsync(image, "image/jpeg");
        await store.RememberAsync(first.ImageSha256, first.Fingerprint, default);
        var again = await svc.ScanAsync(new byte[] { 0xFF, 0xD8, 7, 7 }, "image/jpeg");
        Assert.Equal(ReceiptStatus.Rejected, again.Status);
        Assert.Contains(again.Issues, i => i.Code == "DUPLICATE");
    }),

    ("Unknown shop → generic template", async () =>
    {
        var reply = Variant(n =>
        {
            n["anomalies"] = new JsonArray();
            n["seller"]!["pan"] = "301234567";
            n["seller"]!["name"] = "Bhatbhateni Supermarket";
            n["seller"]!["nameNative"] = null;
        });
        var (svc, _) = Build(new FakeProvider("gemini", reply));
        var res = await svc.ScanAsync(image, "image/jpeg");
        Assert.Equal("generic-nepal-bill", res.TemplateId);
        Assert.Equal(TemplateMatchKind.Fallback, res.MatchedBy);
    }),

    ("Name says RK Gold but PAN differs → PAN_MISMATCH", async () =>
    {
        var reply = Variant(n => { n["anomalies"] = new JsonArray(); n["seller"]!["pan"] = "111222333"; });
        var (svc, _) = Build(new FakeProvider("gemini", reply));
        var res = await svc.ScanAsync(image, "image/jpeg");
        Assert.Equal(TemplateMatchKind.SellerName, res.MatchedBy);
        Assert.Contains(res.Issues, i => i.Code == "PAN_MISMATCH");
    }),

    ("Future date → FUTURE_DATE", async () =>
    {
        var reply = Variant(n => { n["anomalies"] = new JsonArray(); n["dateBs"] = "2083/10/01"; });
        var (svc, _) = Build(new FakeProvider("gemini", reply));
        var res = await svc.ScanAsync(image, "image/jpeg");
        Assert.Contains(res.Issues, i => i.Code == "FUTURE_DATE");
    }),

    ("Not a receipt → Rejected", async () =>
    {
        var (svc, _) = Build(new FakeProvider("gemini", """{"isReceipt": false, "isLegible": true}"""));
        var res = await svc.ScanAsync(image, "image/jpeg");
        Assert.Equal(ReceiptStatus.Rejected, res.Status);
    }),

    ("HEIC rejected before any API call", async () =>
    {
        var p = new FakeProvider("gemini", Clean());
        var (svc, _) = Build(p);
        await Assert.ThrowsAsync<InvalidReceiptImageException>(() => svc.ScanAsync(image, "image/heic"));
        Assert.Equal(0, p.Calls);
    }),

    ("Known shop: layout comes from template, no extra model call", async () =>
    {
        var p = new FakeProvider("gemini", Clean());
        var (_, _, dz) = BuildAll(templates, p);
        var res = await dz.DigitizeAsync(image, "image/jpeg");
        Assert.Equal("template", res.LayoutSource);
        Assert.Equal("आर. के. गोल्ड प्लेटेड ज्वेलरी", res.Layout!.Title);
        Assert.Equal(5, res.Layout.Terms.Count);
        Assert.Equal(1, p.Calls);
    }),

    ("Unknown shop: layout read from photo, cleaned, saved as template, then matched", async () =>
    {
        var dir = Path.Combine(Path.GetTempPath(), "bb-tpl-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        foreach (var f in Directory.GetFiles(Path.Combine(baseDir, "templates"))) File.Copy(f, Path.Combine(dir, Path.GetFileName(f)));
        var registry = TemplateRegistry.LoadFromDirectory(dir);

        var fields = Variant(n =>
        {
            n["anomalies"] = new JsonArray();
            n["seller"]!["pan"] = "301234567"; n["seller"]!["name"] = "Namuna Stores"; n["seller"]!["nameNative"] = "नमूना स्टोर्स";
            n["documentType"] = "cash_memo"; n["warrantyMonths"] = null;
        });
        var (_, _, dz) = BuildAll(registry, Dual("gemini", fields, LayoutReply));
        var res = await dz.DigitizeAsync(image, "image/jpeg");
        Assert.Equal("extracted", res.LayoutSource);
        Assert.Equal(new[] { "बेचेको सामान फिर्ता हुँदैन ।", "Keep this bill." }, res.Layout!.Terms.ToArray());
        Assert.Equal("9800000001", res.Layout.Phones[0]);
        Assert.Equal("#8B1E52", res.Layout.Theme.Primary);   // invalid colour replaced
        Assert.False(res.Layout.Labels.ContainsKey("rate")); // empty label dropped

        var t = dz.CreateTemplate(null, null, res.Scan.Receipt, res.Layout, overwrite: false);
        Assert.Equal("namuna-stores-301234567", t.Id);
        Assert.True(File.Exists(Path.Combine(dir, t.Id + ".json")));

        var reloaded = TemplateRegistry.LoadFromDirectory(dir);
        Assert.Equal("नमूना स्टोर्स", reloaded.Find(t.Id)!.Layout!.Title);
        var again = await BuildAll(reloaded, Dual("gemini", fields, LayoutReply)).Digitizer.DigitizeAsync(image, "image/jpeg");
        Assert.Equal(t.Id, again.Scan.TemplateId);
        Assert.Equal("template", again.LayoutSource);

        await Assert.ThrowsAsync<InvalidOperationException>(() => Task.Run(() => dz.CreateTemplate(null, null, res.Scan.Receipt, res.Layout, false)));
        Directory.Delete(dir, true);
    }),

    ("Hand-edited receipt can't come back Verified", () =>
    {
        var (_, _, dz) = BuildAll(templates, new FakeProvider("gemini", Clean()));
        var edited = ReceiptJson.Parse(Clean());
        edited.Total = 1150;
        var r = dz.Revalidate(edited, new List<string> { "total" });
        Assert.Equal(ReceiptStatus.NeedsReview, r.Status);
        Assert.Contains(r.Issues, i => i.Code == "MANUALLY_EDITED" && i.Field == "total");
        Assert.Equal(ReceiptStatus.Verified, dz.Revalidate(ReceiptJson.Parse(Clean()), new List<string>()).Status);
        return Task.CompletedTask;
    }),

    ("Template without a valid PAN is refused", () =>
    {
        var (_, _, dz) = BuildAll(templates, new FakeProvider("gemini", Clean()));
        var r = ReceiptJson.Parse(Clean()); r.Seller.Pan = "1234";
        return Assert.ThrowsAsync<ArgumentException>(() => Task.Run(() => dz.CreateTemplate(null, null, r, new ReceiptLayout { Title = "x" }, false)));
    }),

    ("Dates: AD vs BS decided by year, 2-digit years, day-first", () =>
    {
        ExtractedReceipt R(string? raw, string? bs = null, string? ad = null, string? cal = null) =>
            ReceiptNormalizer.Normalize(new ExtractedReceipt { DateRaw = raw, DateBs = bs, DateAd = ad, DateCalendar = cal });

        var a = R("17-04-13");
        Assert.Equal("2013-04-17", a.DateAd); Assert.Equal(null, a.DateBs); Assert.Equal("AD", a.DateCalendar);

        var moved = R(null, bs: "2013/04/17");                 // model put an AD date in dateBs
        Assert.Equal("2013-04-17", moved.DateAd); Assert.Equal(null, moved.DateBs);

        Assert.Equal("2083/08/18", R("18/8/83").DateBs);       // 2-digit BS year
        Assert.Equal("2083/08/18", R("२०८३/८/१८").DateBs);
        Assert.Equal("2083/08/18", R(null, ad: "2083-08-18", cal: "AD").DateBs); // year wins over the label

        var bad = R("31-02-13");                                // 31 Feb does not exist
        Assert.Equal(null, bad.DateAd); Assert.Equal("31-02-13", bad.DateRaw);
        return Task.CompletedTask;
    }),

    ("Peace Eye bill: AD date, subtotal + VAT reconcile, extra fields kept", async () =>
    {
        var (svc, _) = Build(new FakeProvider("gemini", peaceEye));
        var res = await svc.ScanAsync(image, "image/jpeg");
        Assert.Equal("generic-nepal-bill", res.TemplateId);
        Assert.Equal("2013-04-17", res.Receipt.DateAd);
        Assert.Equal("2013-04-17", res.ApproxDateAd);
        Assert.Equal(20185m, res.Receipt.Subtotal);
        Assert.Equal(20810m, res.Receipt.Total);
        Assert.Equal(null, res.Receipt.LineItems[2].Quantity);  // "2.5+1.5" is not a single number
        Assert.Equal(6m, res.Receipt.LineItems[0].Quantity);
        Assert.Equal("14", res.Receipt.ExtraFields["Room No"]);
        Assert.False(res.Receipt.ExtraFields.ContainsKey("In Words")); // empty values dropped
        Assert.False(res.Issues.Any(i => i.Code is "TOTAL_MISMATCH" or "INVALID_DATE" or "MISSING_FIELD"));
        Assert.Contains(res.Issues, i => i.Code == "OVERWRITTEN_VALUE" && i.Field == "vat");
        Assert.NotNull(res.Fingerprint);
    }),

    ("Peace Eye misread: VAT taken as advance → TOTAL_MISMATCH explains the sum", async () =>
    {
        var misread = PeaceVariant(n => { n["vat"] = null; n["advance"] = 624; n["anomalies"] = new JsonArray(); });
        var (svc, _) = Build(new FakeProvider("gemini", misread));
        var res = await svc.ScanAsync(image, "image/jpeg");
        var mismatch = res.Issues.First(i => i.Code == "TOTAL_MISMATCH");
        Assert.True(mismatch.Message.Contains("advance 624") && mismatch.Message.Contains("19561"), mismatch.Message);
    }),

    ("Template learned from Peace Eye → bad first read is re-read with shop notes", async () =>
    {
        var dir = Path.Combine(Path.GetTempPath(), "bb-tpl-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        foreach (var f in Directory.GetFiles(Path.Combine(baseDir, "templates"))) File.Copy(f, Path.Combine(dir, Path.GetFileName(f)));
        var registry = TemplateRegistry.LoadFromDirectory(dir);

        // Save a template from a good read
        var (_, _, dz) = BuildAll(registry, new FakeProvider("gemini", peaceEye));
        var good = (await dz.DigitizeAsync(image, "image/jpeg", forceLayout: false)).Scan.Receipt;
        var t = dz.CreateTemplate(null, null, good, new ReceiptLayout { Title = "Peace Eye Guest House" }, overwrite: false);
        Assert.True(t.ExtractionHints!.Contains("Gregorian") && t.ExtractionHints.Contains("Room No"), t.ExtractionHints);
        Assert.True(t.Fields.ContainsKey("extra:Nationality"));

        // Next bill: generic prompt gives a sloppy read, the shop-notes prompt gives a good one
        var sloppy = PeaceVariant(n => { n["vat"] = null; n["advance"] = 624; n["dateAd"] = null; n["dateRaw"] = "17-04-I3"; n["extraFields"] = new JsonObject(); });
        var p = new GuidedProvider("gemini", sloppy, peaceEye);
        var (svc2, _, _) = BuildAll(registry, p);
        var res = await svc2.ScanAsync(image, "image/jpeg");
        Assert.Equal(t.Id, res.TemplateId);
        Assert.Contains(res.Issues, i => i.Code == "TEMPLATE_GUIDED_READ");
        Assert.False(res.Issues.Any(i => i.Code is "TOTAL_MISMATCH" or "INVALID_DATE"));
        Assert.Equal("USA", res.Receipt.ExtraFields["Nationality"]);
        Assert.True(p.GuidedCalls >= 1);
        Directory.Delete(dir, true);
    }),

    ("Gemini request: thinkingLevel sent, no temperature, MAX_TOKENS explained", async () =>
    {
        var handler = new CannedHandler("""{"candidates":[{"content":{"parts":[{"text":"{\"documentType\": \"hot"}]},"finishReason":"MAX_TOKENS"}],"usageMetadata":{"thoughtsTokenCount":1990}}""");
        var gemini = new GeminiVisionProvider(new ProviderOptions { Name = "gemini", Model = "gemini-3.5-flash", ThinkingLevel = "low", MaxTokens = 2048 },
            "k", () => new HttpClient(handler));
        var ex = await Assert.ThrowsAsync<System.Text.Json.JsonException>(() =>
            gemini.CompleteAsync(new VisionRequest(image, "image/jpeg", "s", "u"), default));
        Assert.True(ex.Message.Contains("1990 thinking tokens") && ex.Message.Contains("MaxTokens"), ex.Message);

        var gen = JsonNode.Parse(handler.LastBody!)!["generationConfig"]!;
        Assert.Equal("low", gen["thinkingConfig"]!["thinkingLevel"]!.GetValue<string>());
        Assert.True(gen["temperature"] is null, "temperature should be omitted for Gemini by default");
        Assert.Equal(2048, gen["maxOutputTokens"]!.GetValue<int>());
    }),

    ("OpenAI-compatible: cut-off reply and Kimi temperature", async () =>
    {
        var handler = new CannedHandler("""{"choices":[{"message":{"content":"{\"documentType\":"},"finish_reason":"length"}]}""");
        var kimi = new OpenAiCompatibleVisionProvider(new ProviderOptions { Name = "kimi", Model = "kimi-k2.6", BaseUrl = "https://x/v1", Temperature = 1.0, JsonMode = false },
            "k", () => new HttpClient(handler));
        var ex = await Assert.ThrowsAsync<System.Text.Json.JsonException>(() =>
            kimi.CompleteAsync(new VisionRequest(image, "image/jpeg", "s", "u"), default));
        Assert.True(ex.Message.Contains("max_tokens"), ex.Message);
        var body = JsonNode.Parse(handler.LastBody!)!;
        Assert.Equal(1.0, body["temperature"]!.GetValue<double>());
        Assert.True(body["response_format"] is null, "JsonMode=false must not send response_format");
    }),

    ("Unparseable reply: error shows what the model said", async () =>
    {
        var (svc, _) = Build(new FakeProvider("gemini", "I'm sorry, I can't read this image clearly."));
        var ex = await Assert.ThrowsAsync<AllProvidersFailedException>(() => svc.ScanAsync(image, "image/jpeg"));
        Assert.True(ex.Message.Contains("I'm sorry, I can't read"), ex.Message);
    }),

    ("Learning: scan → pending sample → approve records the model's mistakes", async () =>
    {
        var data = Path.Combine(Path.GetTempPath(), "bb-data-" + Guid.NewGuid().ToString("N"));
        var registry = TemplateRegistry.LoadFromDirectory(TempTemplates());
        var misread = Variant(n => { n["anomalies"] = new JsonArray(); n["lineItems"]![0]!["amount"] = 200; n["total"] = 1250; });
        var (_, dz, learning) = BuildLearning(registry, data, new FakeProvider("gemini", misread));

        var r1 = await dz.DigitizeAsync(image, "image/jpeg");
        var r2 = await dz.DigitizeAsync(image, "image/jpeg", forceLayout: true);   // same photo again
        Assert.NotNull(r1.SampleId);
        Assert.Equal(r1.SampleId, r2.SampleId);
        Assert.Equal(SampleStatus.Pending, learning.Store.Get(r1.SampleId!)!.Status);

        var fixedReceipt = ReceiptJson.Parse(Clean());
        var approved = learning.Approve(r1.SampleId!, fixedReceipt, "200 was struck out", null);
        Assert.Equal(SampleStatus.Approved, approved.Status);
        Assert.Equal("rk-gold-plated-guarantee-card", approved.TemplateId);
        Assert.Equal(new[] { "lineItems[0].amount", "total" }, approved.Corrections.Select(c => c.Field).ToArray());
        Assert.Equal("1250", approved.Corrections[1].Read);
        Assert.Equal("1150", approved.Corrections[1].Correct);

        // survives a restart
        var reloaded = new FileLearningStore(data);
        Assert.Equal(2, reloaded.Get(r1.SampleId!)!.Corrections.Count);
        Assert.NotNull(reloaded.GetImage(r1.SampleId!));
        Assert.Equal(null, reloaded.Get("../../etc"));
        Directory.Delete(data, true);
    }),

    ("Learning: next bill from that shop is read with the corrected examples", async () =>
    {
        var data = Path.Combine(Path.GetTempPath(), "bb-data-" + Guid.NewGuid().ToString("N"));
        var registry = TemplateRegistry.LoadFromDirectory(TempTemplates());
        var misread = Variant(n => { n["anomalies"] = new JsonArray(); n["lineItems"]![0]!["amount"] = 200; n["total"] = 1250; });
        var (_, dz, learning) = BuildLearning(registry, data, new FakeProvider("gemini", misread));
        var first = await dz.DigitizeAsync(image, "image/jpeg");
        learning.Approve(first.SampleId!, ReceiptJson.Parse(Clean()), null, null);

        // A new bill whose generic read has NO rule violations: Auto mode still uses what was learned.
        var p = new RecordingProvider("gemini", Clean());
        var (svc, _, _) = BuildLearning(registry, data, p);
        var res = await svc.ScanAsync(new byte[] { 1, 2, 3, 4 }, "image/jpeg");
        var guidedPrompt = p.UserPrompts.Last();
        Assert.True(guidedPrompt.Contains("checked earlier") && guidedPrompt.Contains("total: read \"1250\", correct \"1150\""), guidedPrompt);
        Assert.Contains(res.Issues, i => i.Code == "TEMPLATE_GUIDED_READ" && i.Message.Contains("1 checked bill"));
        Directory.Delete(data, true);
    }),

    ("Learning: stats and fine-tuning export", async () =>
    {
        var data = Path.Combine(Path.GetTempPath(), "bb-data-" + Guid.NewGuid().ToString("N"));
        var registry = TemplateRegistry.LoadFromDirectory(TempTemplates());
        var (_, dz, learning) = BuildLearning(registry, data, new FakeProvider("gemini", Variant(n => { n["anomalies"] = new JsonArray(); n["total"] = 1250; n["lineItems"]![0]!["amount"] = 250; })));
        var a = await dz.DigitizeAsync(image, "image/jpeg");
        learning.Approve(a.SampleId!, ReceiptJson.Parse(Clean()), null, null);
        var b = await dz.DigitizeAsync(new byte[] { 9, 9 }, "image/jpeg");
        learning.Reject(b.SampleId!, "blurry");

        var stats = learning.Stats();
        Assert.Equal(1, stats.Approved); Assert.Equal(1, stats.Rejected); Assert.Equal(0, stats.Pending);
        Assert.Equal(0.0, stats.Fields.First(f => f.Field == "total").Accuracy);
        Assert.Equal(100.0, stats.Fields.First(f => f.Field == "seller.pan").Accuracy);

        using var ms = new MemoryStream();
        Assert.Equal(1, learning.ExportTrainingZip(ms));
        ms.Position = 0;
        using var zip = new System.IO.Compression.ZipArchive(ms);
        var names = zip.Entries.Select(e => e.FullName).ToList();
        Assert.True(names.Contains($"images/{a.SampleId}.jpg") && names.Contains("dataset_info.json"), string.Join(",", names));
        var lines = string.Join("", new[] { "train.jsonl", "test.jsonl" }.Select(n => new StreamReader(zip.GetEntry(n)!.Open()).ReadToEnd()))
            .Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(1, lines.Length);
        var row = JsonNode.Parse(lines[0])!;
        var target = JsonNode.Parse(row["messages"]![2]!["content"]!.GetValue<string>())!;
        Assert.Equal(1150m, target["total"]!.GetValue<decimal>());
        Assert.True(target["fieldConfidence"] is null, "no confidence scores in training targets");
        Assert.True(row["messages"]![1]!["content"]!.GetValue<string>().StartsWith("<image>"), "user turn starts with <image>");
        Directory.Delete(data, true);
    }),

    ("Templates: edit fields, edit fallback, refuse bad input, delete", () =>
    {
        var dir = TempTemplates();
        var registry = TemplateRegistry.LoadFromDirectory(dir);

        var rk = registry.Find("rk-gold-plated-guarantee-card")!;
        rk.Fields["extra:Customer"] = new FieldRule { Required = true };
        rk.Fields.Remove("billNumber");
        registry.Save(rk);
        var again = TemplateRegistry.LoadFromDirectory(dir).Find(rk.Id)!;
        Assert.True(again.Fields.ContainsKey("extra:Customer") && !again.Fields.ContainsKey("billNumber"));

        var generic = registry.Find("generic-nepal-bill")!;
        generic.Rules.MaxAgeDays = 30;
        registry.Save(generic);                                                  // fallback can be edited
        Assert.Equal(30, TemplateRegistry.LoadFromDirectory(dir).Find("generic-nepal-bill")!.Rules.MaxAgeDays);

        ReceiptTemplate Bad(Action<ReceiptTemplate> f) { var t = new ReceiptTemplate { Id = "shop-x", DisplayName = "X" }; f(t); return t; }
        Assert.ThrowsAsync<ArgumentException>(() => Task.Run(() => registry.Save(Bad(t => t.Match.Pans.Add("12345"))))).Wait();
        Assert.ThrowsAsync<ArgumentException>(() => Task.Run(() => registry.Save(Bad(t => t.Fields["colour"] = new FieldRule())))).Wait();
        Assert.ThrowsAsync<ArgumentException>(() => Task.Run(() => registry.Save(Bad(t => t.Fields["total"] = new FieldRule { Pattern = "([" })))).Wait();
        Assert.ThrowsAsync<ArgumentException>(() => Task.Run(() => registry.Save(Bad(t => t.Id = "Bad Id")))).Wait();
        Assert.ThrowsAsync<ArgumentException>(() => Task.Run(() => registry.Delete("generic-nepal-bill"))).Wait();

        Assert.True(registry.Delete(rk.Id));
        Assert.False(File.Exists(Path.Combine(dir, rk.Id + ".json")));
        Assert.Equal(null, registry.Find(rk.Id));
        return Task.CompletedTask;
    }),

    ("Prompt: transcription comes first, field boxes optional", () =>
    {
        var full = ExtractionPrompt.BuildUser(ReadMode.TranscribeFirst, fieldBoxes: true);
        Assert.True(full.IndexOf("\"transcription\"") < full.IndexOf("\"documentType\"") && full.Contains("\"fieldBoxes\""), full);
        var direct = ExtractionPrompt.BuildUser(ReadMode.Direct, fieldBoxes: false);
        Assert.False(direct.Contains("transcription") || direct.Contains("fieldBoxes"));
        return Task.CompletedTask;
    }),

    ("Field boxes: aliases unified, bad boxes dropped", () =>
    {
        var r = ReceiptNormalizer.Normalize(new ExtractedReceipt
        {
            FieldBoxes = new()
            {
                ["pan"] = new() { 100, 200, 140, 600 },
                ["dateBs"] = new() { 90, 650, 120, 900 },
                ["total"] = new() { 800, 700, 790, 900 },      // ymax < ymin
                ["colour"] = new() { 1, 1, 2, 2 },
                ["billNumber"] = new() { 1, 2, 3 }
            }
        });
        Assert.Equal(new[] { "date", "seller.pan" }, r.FieldBoxes!.Keys.Order().ToArray());
        return Task.CompletedTask;
    }),

    ("Focused re-read fixes a misread total and the checks pass", async () =>
    {
        var misread = Variant(n => { n["anomalies"] = new JsonArray(); n["total"] = 1250;
            n["fieldBoxes"] = new JsonObject { ["total"] = new JsonArray(820, 700, 860, 900) }; });
        var reread = """{"fields":{"total":{"value":"१,१५०","confidence":0.9,"note":"the 2 is a 1 with a stroke"}}}""";
        var p = new RereadProvider("gemini", misread, reread);
        var (svc, _) = Build(p);
        var res = await svc.ScanAsync(image, "image/jpeg");
        Assert.Equal(1150m, res.Receipt.Total);
        Assert.False(res.Issues.Any(i => i.Code == "TOTAL_MISMATCH"));
        Assert.Contains(res.Issues, i => i.Code == "REREAD_CHANGED" && i.Severity == IssueSeverity.Info && i.Field == "total");
        Assert.True(p.LastRereadPrompt!.Contains("[820, 700, 860, 900]") && p.LastRereadPrompt.Contains("1250"), p.LastRereadPrompt);
    }),

    ("Focused re-read that disagrees keeps the first value and asks for review", async () =>
    {
        var shaky = Variant(n => { n["anomalies"] = new JsonArray(); n["fieldConfidence"]!["seller.pan"] = 0.5; });
        var reread = """{"fields":{"seller.pan":{"value":"602688416","confidence":0.55}}}""";
        var (svc, _) = Build(new RereadProvider("gemini", shaky, reread));
        var res = await svc.ScanAsync(image, "image/jpeg");
        Assert.Equal("602688415", res.Receipt.Seller.Pan);
        Assert.Contains(res.Issues, i => i.Code == "REREAD_DISAGREES" && i.Field == "seller.pan");
        Assert.Equal(ReceiptStatus.NeedsReview, res.Status);
    }),

    ("Re-read confirming the value raises its confidence", async () =>
    {
        var shaky = Variant(n => { n["anomalies"] = new JsonArray(); n["fieldConfidence"]!["billNumber"] = 0.6; });
        var reread = """{"fields":{"billNumber":{"value":"321","confidence":0.95}}}""";
        var (svc, _) = Build(new RereadProvider("gemini", shaky, reread));
        var res = await svc.ScanAsync(image, "image/jpeg");
        Assert.Contains(res.Issues, i => i.Code == "REREAD_CONFIRMED" && i.Field == "billNumber");
        Assert.Equal(0.95, res.Receipt.FieldConfidence["billNumber"]);
        Assert.Equal(ReceiptStatus.Verified, res.Status, string.Join(",", res.Issues.Select(i => i.Code)));
    }),

    ("Scan settings: one provider only, features switched off", async () =>
    {
        var a = new RecordingProvider("gemini", Clean()); var b = new RecordingProvider("kimi", Clean());
        var (svc, _) = Build(a, b);
        var res = await svc.ScanAsync(image, "image/jpeg",
            new ScanSettings { OnlyProvider = "kimi", ReadMode = ReadMode.Direct, FieldBoxes = false, SkipDuplicateCheck = true });
        Assert.Equal("kimi", res.Provider);
        Assert.Equal(0, a.UserPrompts.Count);
        Assert.False(b.UserPrompts[0].Contains("transcription"));
    }),

    ("A bill is never its own learned example", async () =>
    {
        var data = Path.Combine(Path.GetTempPath(), "bb-data-" + Guid.NewGuid().ToString("N"));
        var registry = TemplateRegistry.LoadFromDirectory(TempTemplates());
        var misread = Variant(n => { n["anomalies"] = new JsonArray(); n["lineItems"]![0]!["amount"] = 200; n["total"] = 1250; });
        var (_, dz, learning) = BuildLearning(registry, data, new FakeProvider("gemini", misread));
        var first = await dz.DigitizeAsync(image, "image/jpeg");
        learning.Approve(first.SampleId!, ReceiptJson.Parse(Clean()), null, null);

        var p = new RecordingProvider("gemini", Clean());
        var (svc, _, _) = BuildLearning(registry, data, p);
        await svc.ScanAsync(image, "image/jpeg");                        // the same photo again
        Assert.True(!p.UserPrompts.Any(u => u.Contains("checked earlier")), "used itself as an example");
        Directory.Delete(data, true);
    }),

    ("Benchmark: scores each model, counts silent errors, saves the run", async () =>
    {
        var data = Path.Combine(Path.GetTempPath(), "bb-data-" + Guid.NewGuid().ToString("N"));
        var registry = TemplateRegistry.LoadFromDirectory(TempTemplates());
        var (_, dz, learning) = BuildLearning(registry, data, new FakeProvider("gemini", Clean()));
        var first = await dz.DigitizeAsync(image, "image/jpeg");
        learning.Approve(first.SampleId!, ReceiptJson.Parse(Clean()), null, null);

        // "good" reads it right; "sloppy" misreads the bill number — no rule can notice that, so it says Verified.
        var good = new FakeProvider("good", Clean());
        var sloppy = new FakeProvider("sloppy", Variant(n => { n["anomalies"] = new JsonArray(); n["billNumber"] = "327"; }));
        var opts = new ReceiptScanOptions { DataPath = data };
        var chain = new VisionProviderChain(new IVisionProvider[] { good, sloppy }, opts, NullLogger<VisionProviderChain>.Instance, clock);
        var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection();
        Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions.AddSingleton(services, chain);
        Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions.AddSingleton(services, registry);
        Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions.AddSingleton(services, new ReceiptValidator(clock));
        Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions.AddSingleton<IReceiptDuplicateStore>(services, new InMemoryReceiptDuplicateStore());
        Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions.AddSingleton(services, Options.Create(opts));
        Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions.AddSingleton(services, learning);
        Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions.AddSingleton<Microsoft.Extensions.Logging.ILogger<ReceiptScanService>>(services, NullLogger<ReceiptScanService>.Instance);
        Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions.AddScoped<ReceiptScanService>(services);
        var sp = Microsoft.Extensions.DependencyInjection.ServiceCollectionContainerBuilderExtensions.BuildServiceProvider(services);
        var bench = new BenchmarkService(
            Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<Microsoft.Extensions.DependencyInjection.IServiceScopeFactory>(sp),
            learning.Store, chain, Options.Create(opts), NullLogger<BenchmarkService>.Instance);

        var run = bench.Start(new BenchmarkRequest { Providers = new() { "good", "sloppy" }, Label = "test" });
        for (var i = 0; i < 100 && bench.Get(run.Id)!.Status == BenchmarkStatus.Running; i++) await Task.Delay(50);
        var done = bench.Get(run.Id)!;
        Assert.Equal(BenchmarkStatus.Done, done.Status);
        Assert.Equal(2, done.Done);
        var g = done.Summary.First(x => x.Provider == "good"); var b = done.Summary.First(x => x.Provider == "sloppy");
        Assert.Equal(100.0, g.CriticalAccuracy); Assert.Equal(0, g.SilentErrors);
        Assert.Equal(0.0, b.CriticalAccuracy); Assert.Equal(1, b.SilentErrors);
        Assert.Equal(0.0, b.FieldAccuracy["billNumber"]); Assert.Equal(100.0, b.FieldAccuracy["total"]);
        Assert.Equal("327", done.Results.First(r => r.Provider == "sloppy").Mismatches.Single().Read);
        Assert.Equal(1, bench.List().Count);                               // saved to disk
        Assert.ThrowsAsync<ArgumentException>(() => Task.Run(() => bench.Start(new BenchmarkRequest { Providers = new() { "nope" } }))).Wait();
        Directory.Delete(data, true);
    }),

    ("Batch: pages read one by one into the review queue; failures can be retried", async () =>
    {
        var data = Path.Combine(Path.GetTempPath(), "bb-data-" + Guid.NewGuid().ToString("N"));
        var registry = TemplateRegistry.LoadFromDirectory(TempTemplates());
        var flaky = new FlakyProvider("gemini", Clean());
        var opts = new ReceiptScanOptions { DataPath = data };
        var chain = new VisionProviderChain(new IVisionProvider[] { flaky }, opts, NullLogger<VisionProviderChain>.Instance, clock);
        var learning = new LearningService(new FileLearningStore(data), registry, clock);
        var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection();
        void Single<T>(T v) where T : class => Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions.AddSingleton(services, v);
        Single(chain); Single(registry); Single(new ReceiptValidator(clock)); Single(Options.Create(opts)); Single(learning);
        Single<IReceiptDuplicateStore>(new InMemoryReceiptDuplicateStore());
        Single<Microsoft.Extensions.Logging.ILogger<ReceiptScanService>>(NullLogger<ReceiptScanService>.Instance);
        Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions.AddScoped<ReceiptScanService>(services);
        Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions.AddScoped<ReceiptDigitizer>(services);
        var sp = Microsoft.Extensions.DependencyInjection.ServiceCollectionContainerBuilderExtensions.BuildServiceProvider(services);
        var batches = new BatchService(
            Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<Microsoft.Extensions.DependencyInjection.IServiceScopeFactory>(sp),
            Options.Create(opts), NullLogger<BatchService>.Instance);

        var pages = new List<(string, byte[], string)>
        {
            ("page-1.jpg", new byte[] { 0xFF, 0xD8, 1 }, "image/jpeg"),
            ("page-2.jpg", new byte[] { 0x00, 0xD8, 2 }, "image/jpeg"),   // the flaky model fails on this one
            ("page-3.jpg", new byte[] { 0xFF, 0xD8, 3 }, "image/jpeg"),
        };
        var batch = batches.Create("bills.pdf", pages);
        async Task<ReceiptBatch> WaitDone() { for (var i = 0; i < 100; i++) { var b = batches.Get(batch.Id)!; if (b.Finished) return b; await Task.Delay(30); } return batches.Get(batch.Id)!; }

        var done = await WaitDone();
        Assert.Equal(new[] { "Done", "Failed", "Done" }, done.Items.Select(i => i.Status.ToString()).ToArray());
        Assert.True(done.Items[1].Error!.Contains("No model could read it"), done.Items[1].Error);
        Assert.Equal(2, learning.Store.All().Count(x => x.Status == SampleStatus.Pending));
        Assert.Equal("321", done.Items[0].BillNumber);

        flaky.Healthy = true;
        Assert.Equal(1, batches.Retry(batch.Id));
        done = await WaitDone();
        Assert.True(done.Items.All(i => i.Status == BatchItemStatus.Done), "retry should succeed");
        Assert.Equal(3, learning.Store.All().Count);

        Assert.ThrowsAsync<ArgumentException>(() => Task.Run(() => batches.Create("x", new List<(string, byte[], string)> { ("a.gif", new byte[] { 1 }, "image/gif") }))).Wait();
        Directory.Delete(data, true);
    }),

    ("All providers fail → AllProvidersFailedException with attempts", async () =>
    {
        var (svc, _) = Build(new FakeProvider("gemini", "sorry, I can't"), new FakeProvider("claude", null, HttpStatusCode.InternalServerError));
        var ex = await Assert.ThrowsAsync<AllProvidersFailedException>(() => svc.ScanAsync(image, "image/jpeg"));
        Assert.Equal(2, ex.Attempts.Count);
    }),
};

int failed = 0;
foreach (var (name, run) in tests)
{
    try { await run(); Console.WriteLine($"PASS  {name}"); }
    catch (Exception ex) { failed++; Console.WriteLine($"FAIL  {name}\n      {ex.Message}"); }
}
Console.WriteLine($"\n{tests.Count - failed}/{tests.Count} passed");
return failed == 0 ? 0 : 1;

sealed class FakeProvider(string name, string? reply, HttpStatusCode? fail = null) : IVisionProvider
{
    public int Calls { get; private set; }
    public string Name => name;

    public Task<string> CompleteAsync(VisionRequest request, CancellationToken ct)
    {
        Calls++;
        if (fail is { } code) throw new ProviderHttpException(code, null, $"{name}: HTTP {(int)code}");
        return Task.FromResult(reply!);
    }
}

sealed class PromptAwareProvider(string name, string fieldsReply, string layoutReply) : IVisionProvider
{
    public string Name => name;
    public Task<string> CompleteAsync(VisionRequest request, CancellationToken ct) =>
        Task.FromResult(request.SystemPrompt == LayoutPrompt.System ? layoutReply : fieldsReply);
}

/// <summary>Answers the generic prompt with one reply and the template-guided prompt with another.</summary>
sealed class GuidedProvider(string name, string genericReply, string guidedReply) : IVisionProvider
{
    public int GuidedCalls { get; private set; }
    public string Name => name;
    public Task<string> CompleteAsync(VisionRequest request, CancellationToken ct)
    {
        if (request.UserPrompt.Contains("known shop")) { GuidedCalls++; return Task.FromResult(guidedReply); }
        return Task.FromResult(genericReply);
    }
}

sealed class RecordingProvider(string name, string reply) : IVisionProvider
{
    public List<string> UserPrompts { get; } = new();
    public string Name => name;
    public Task<string> CompleteAsync(VisionRequest request, CancellationToken ct)
    {
        UserPrompts.Add(request.UserPrompt);
        return Task.FromResult(reply);
    }
}

/// <summary>Answers extraction prompts with one reply and focused re-read prompts with another.</summary>
sealed class RereadProvider(string name, string fieldsReply, string rereadReply) : IVisionProvider
{
    public string? LastRereadPrompt { get; private set; }
    public string Name => name;
    public Task<string> CompleteAsync(VisionRequest request, CancellationToken ct)
    {
        if (request.SystemPrompt == FieldRereader.System) { LastRereadPrompt = request.UserPrompt; return Task.FromResult(rereadReply); }
        return Task.FromResult(fieldsReply);
    }
}

/// <summary>Fails on images that start with 0x00 until Healthy is set.</summary>
sealed class FlakyProvider(string name, string reply) : IVisionProvider
{
    public bool Healthy { get; set; }
    public string Name => name;
    public Task<string> CompleteAsync(VisionRequest request, CancellationToken ct)
    {
        if (!Healthy && request.Image.Length > 0 && request.Image[0] == 0x00)
            throw new ProviderHttpException(HttpStatusCode.InternalServerError, null, $"{name}: HTTP 500 overloaded");
        return Task.FromResult(reply);
    }
}

sealed class CannedHandler(string responseJson) : HttpMessageHandler
{
    public string? LastBody { get; private set; }
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        LastBody = await request.Content!.ReadAsStringAsync(ct);
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(responseJson, System.Text.Encoding.UTF8, "application/json") };
    }
}

sealed class FixedClock(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now.ToUniversalTime();
    public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.CreateCustomTimeZone("NPT", TimeSpan.FromHours(5.75), "NPT", "NPT");
}

static class Assert
{
    public static void True(bool c, string? msg = null) { if (!c) throw new Exception(msg ?? "expected true"); }
    public static void False(bool c) => True(!c, "expected false");
    public static void NotNull(object? o) => True(o is not null, "expected not null");

    public static void Equal<T>(T expected, T actual, string? msg = null)
    {
        var ok = expected is System.Collections.IEnumerable e && actual is System.Collections.IEnumerable a && expected is not string
            ? e.Cast<object>().SequenceEqual(a.Cast<object>())
            : EqualityComparer<T>.Default.Equals(expected, actual);
        if (!ok) throw new Exception($"expected {Show(expected)} but got {Show(actual)}{(msg is null ? "" : $" ({msg})")}");
    }

    public static void Contains<T>(IEnumerable<T> items, Func<T, bool> predicate) =>
        True(items.Any(predicate), "no matching item in: " + string.Join(", ", items));

    public static async Task<TEx> ThrowsAsync<TEx>(Func<Task> f) where TEx : Exception
    {
        try { await f(); }
        catch (TEx ex) { return ex; }
        throw new Exception($"expected {typeof(TEx).Name}");
    }

    private static string Show(object? o) => o is System.Collections.IEnumerable e and not string
        ? "[" + string.Join(", ", e.Cast<object>()) + "]" : o?.ToString() ?? "null";
}
