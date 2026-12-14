using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using BillBox.ReceiptScan.Extraction;
using BillBox.ReceiptScan.Models;
using BillBox.ReceiptScan.Normalization;
using BillBox.ReceiptScan.Templates;

namespace BillBox.ReceiptScan.Learning;

public sealed record FieldStat(string Field, int Checked, int Correct, double Accuracy);
public sealed record TemplateStat(string TemplateId, string? Name, int Approved, int WithCorrections, int Corrections);
public sealed record RecentCorrection(string SampleId, string TemplateId, DateTimeOffset At, string Field, string? Read, string? Correct);
public sealed record LearningStats(
    int Pending, int Approved, int Rejected, int BillsFullyCorrect,
    IReadOnlyList<FieldStat> Fields, IReadOnlyList<TemplateStat> Templates, IReadOnlyList<RecentCorrection> Recent);

/// <summary>
/// The review → learn loop:
/// scans become pending samples; a person approves (with corrections) or rejects them;
/// approved samples of a shop are fed back into that shop's prompt as worked examples,
/// counted into accuracy stats, and exported as fine-tuning data.
/// </summary>
public sealed class LearningService(ILearningStore store, TemplateRegistry templates, TimeProvider? clock = null)
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public ILearningStore Store => store;

    /// <summary>Keep a scan for review. Re-reading the same photo updates its pending sample.</summary>
    public ReceiptSample RecordScan(ReceiptScanResult scan, byte[] image, string mimeType, ReceiptLayout? layout, string? layoutSource)
    {
        var sample = store.FindPendingByImage(scan.ImageSha256) ?? new ReceiptSample
        {
            Id = FileLearningStore.NewId(),
            CreatedAt = _clock.GetUtcNow(),
            ImageSha256 = scan.ImageSha256,
            MimeType = mimeType
        };
        sample.ModelRead = Clone(scan.Receipt);
        sample.Provider = scan.Provider;
        sample.SecondOpinionProvider = scan.SecondOpinionProvider;
        sample.TemplateId = scan.TemplateId;
        sample.MatchedBy = scan.MatchedBy;
        sample.ScanStatus = scan.Status;
        sample.ScanIssues = scan.Issues.ToList();
        sample.Layout = layout;
        sample.LayoutSource = layoutSource;
        store.Save(sample, image);
        return sample;
    }

    /// <summary>A person checked the bill: store the approved values and what the model got wrong.</summary>
    public ReceiptSample Approve(string id, ExtractedReceipt corrected, string? note, ReceiptLayout? layout = null)
    {
        var sample = store.Get(id) ?? throw new KeyNotFoundException($"Sample {id} not found.");
        var approved = ReceiptNormalizer.Normalize(Clone(corrected));
        approved.FieldConfidence = new();               // a person's answer, not a model guess

        var (template, kind) = templates.Match(approved);
        sample.Corrected = approved;
        sample.Corrections = ReceiptDiff.Compare(sample.ModelRead, approved);
        sample.TemplateId = template.Id;
        sample.MatchedBy = kind;
        sample.Status = SampleStatus.Approved;
        sample.ReviewedAt = _clock.GetUtcNow();
        sample.ReviewNote = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        if (layout is not null) sample.Layout = layout;
        store.Save(sample);
        return sample;
    }

    public ReceiptSample Reject(string id, string? note)
    {
        var sample = store.Get(id) ?? throw new KeyNotFoundException($"Sample {id} not found.");
        sample.Status = SampleStatus.Rejected;
        sample.ReviewedAt = _clock.GetUtcNow();
        sample.ReviewNote = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        store.Save(sample);
        return sample;
    }

    /// <summary>Approved bills of a shop, those with corrections first, newest first.</summary>
    public IReadOnlyList<ReceiptSample> Examples(string templateId, int max = 3, string? excludeImageSha = null) =>
        store.All()
            .Where(s => s.Status == SampleStatus.Approved && s.TemplateId == templateId && s.Corrected is not null
                        && s.ImageSha256 != excludeImageSha)
            .OrderByDescending(s => s.Corrections.Count > 0)
            .ThenByDescending(s => s.ReviewedAt)
            .Take(max)
            .ToList();

    /// <summary>Worked examples for the prompt: the model's past mistakes on this shop's bills and the right answers.</summary>
    public static string? PromptBlock(IReadOnlyList<ReceiptSample> examples)
    {
        if (examples.Count == 0) return null;
        var sb = new StringBuilder();
        sb.AppendLine("Bills from this same shop that a person checked earlier. Read this bill the same way, and do not repeat the mistakes listed:");
        var n = 0;
        foreach (var s in examples)
        {
            n++;
            var c = s.Corrected!;
            sb.Append($"Example {n} (bill {c.BillNumber ?? "?"}): ");
            sb.AppendLine(s.Corrections.Count == 0
                ? "the model read it correctly."
                : "mistakes — " + string.Join("; ", s.Corrections.Take(12).Select(x => $"{x.Field}: read \"{x.Read ?? "(empty)"}\", correct \"{x.Correct ?? "(empty)"}\"")) + ".");
            sb.AppendLine("Correct result: " + CompactJson(c));
        }
        return sb.ToString().TrimEnd();
    }

    public LearningStats Stats()
    {
        var all = store.All();
        var approved = all.Where(s => s.Status == SampleStatus.Approved && s.Corrected is not null).ToList();

        var fields = ReceiptDiff.Groups.Select(g =>
        {
            var relevant = approved.Where(s => HasValue(s.ModelRead, g) || HasValue(s.Corrected!, g)).ToList();
            var correct = relevant.Count(s => !s.Corrections.Any(c => ReceiptDiff.GroupOf(c.Field) == g));
            return new FieldStat(g, relevant.Count, correct, relevant.Count == 0 ? 0 : Math.Round(100.0 * correct / relevant.Count, 1));
        }).Where(f => f.Checked > 0).ToList();

        var byTemplate = approved.GroupBy(s => s.TemplateId).Select(g => new TemplateStat(
            g.Key, templates.Find(g.Key)?.DisplayName, g.Count(), g.Count(s => s.Corrections.Count > 0), g.Sum(s => s.Corrections.Count)))
            .OrderByDescending(t => t.Approved).ToList();

        var recent = approved.OrderByDescending(s => s.ReviewedAt)
            .SelectMany(s => s.Corrections.Select(c => new RecentCorrection(s.Id, s.TemplateId, s.ReviewedAt ?? s.CreatedAt, c.Field, c.Read, c.Correct)))
            .Take(40).ToList();

        return new LearningStats(
            all.Count(s => s.Status == SampleStatus.Pending), approved.Count, all.Count(s => s.Status == SampleStatus.Rejected),
            approved.Count(s => s.Corrections.Count == 0), fields, byTemplate, recent);
    }

    /// <summary>
    /// Approved bills as a fine-tuning dataset (LLaMA-Factory "sharegpt" format; Unsloth reads the same JSONL):
    /// images/, train.jsonl, test.jsonl (every 10th bill), dataset_info.json, README.txt.
    /// </summary>
    public int ExportTrainingZip(Stream output)
    {
        var approved = store.All().Where(s => s.Status == SampleStatus.Approved && s.Corrected is not null)
                                  .OrderBy(s => s.CreatedAt).ToList();
        var instruction = "<image>" + ExtractionPrompt.BuildUser(ReadMode.Direct, fieldBoxes: false);
        using var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
        var train = new StringBuilder(); var test = new StringBuilder();
        var count = 0;

        foreach (var s in approved)
        {
            var image = store.GetImage(s.Id);
            if (image is null) continue;
            var imagePath = $"images/{s.Id}.jpg";
            using (var e = zip.CreateEntry(imagePath, CompressionLevel.NoCompression).Open()) e.Write(image);

            var row = new JsonObject
            {
                ["messages"] = new JsonArray(
                    new JsonObject { ["role"] = "system", ["content"] = ExtractionPrompt.System },
                    new JsonObject { ["role"] = "user", ["content"] = instruction },
                    new JsonObject { ["role"] = "assistant", ["content"] = CompactJson(s.Corrected!) }),
                ["images"] = new JsonArray(imagePath)
            };
            (StableBucket(s.Id) == 0 ? test : train).AppendLine(row.ToJsonString(Unescaped));
            count++;
        }

        Write(zip, "train.jsonl", train.ToString());
        Write(zip, "test.jsonl", test.ToString());
        Write(zip, "dataset_info.json", """
{
  "billbox_receipts": {
    "file_name": "train.jsonl",
    "formatting": "sharegpt",
    "columns": { "messages": "messages", "images": "images" },
    "tags": { "role_tag": "role", "content_tag": "content", "user_tag": "user", "assistant_tag": "assistant", "system_tag": "system" }
  }
}
""");
        Write(zip, "README.txt", $"""
BillBox receipt fine-tuning data — {count} approved bills, exported {_clock.GetUtcNow():yyyy-MM-dd HH:mm} UTC.

train.jsonl / test.jsonl: one bill per line, chat format with one image:
  system = extraction rules, user = "<image>" + JSON shape (fields only), assistant = the approved JSON.
test.jsonl holds about 1 in 10 bills. Never train on it; use it to measure the fine-tuned model.

LLaMA-Factory: copy this folder into LLaMA-Factory/data, merge dataset_info.json into data/dataset_info.json,
then train a vision model (e.g. Qwen3-VL) with dataset: billbox_receipts, finetuning_type: lora.
Unsloth: load train.jsonl, open each "images" path with PIL, and build the messages list in its vision format.

After training, serve the model with an OpenAI-compatible server (vLLM, Ollama, LM Studio) and add it to
ReceiptScan:Providers with "Kind": "OpenAiCompatible". Send the same system + user prompt it was trained on.
""");
        return count;
    }

    private static readonly JsonSerializerOptions Unescaped = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static readonly JsonSerializerOptions Compact = new(ReceiptJson.Options)
    {
        WriteIndented = false,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    /// <summary>The approved receipt as the model should output it (no confidence scores).</summary>
    public static string CompactJson(ExtractedReceipt r)
    {
        var copy = Clone(r);
        copy.FieldConfidence = new();
        var node = JsonSerializer.SerializeToNode(copy, Compact)!.AsObject();
        node.Remove("fieldConfidence"); node.Remove("transcription"); node.Remove("fieldBoxes");
        return node.ToJsonString(Compact);
    }

    private static ExtractedReceipt Clone(ExtractedReceipt r) =>
        JsonSerializer.Deserialize<ExtractedReceipt>(JsonSerializer.Serialize(r, ReceiptJson.Options), ReceiptJson.Options)!;

    private static int StableBucket(string id) => (int)(BitConverter.ToUInt32(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(id)), 0) % 10);

    private static void Write(ZipArchive zip, string name, string text)
    {
        using var w = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false));
        w.Write(text);
    }

    public static bool HasValue(ExtractedReceipt r, string group) => group switch
    {
        "seller.name" => r.Seller.Name is not null || r.Seller.NameNative is not null,
        "seller.address" => r.Seller.Address is not null,
        "seller.pan" => r.Seller.Pan is not null,
        "seller.phones" => r.Seller.Phones.Count > 0,
        "billNumber" => r.BillNumber is not null,
        "date" => r.DateBs is not null || r.DateAd is not null,
        "documentType" => r.DocumentType is not null,
        "lineItems" => r.LineItems.Count > 0,
        "subtotal" => r.Subtotal is not null,
        "discount" => r.Discount is not null,
        "serviceCharge" => r.ServiceCharge is not null,
        "vat" => r.Vat is not null,
        "advance" => r.Advance is not null,
        "total" => r.Total is not null,
        "warrantyMonths" => r.WarrantyMonths is not null,
        "extraFields" => r.ExtraFields.Count > 0,
        _ => false
    };
}
