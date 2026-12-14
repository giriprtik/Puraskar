using System.Text.Json;
using System.Text.RegularExpressions;
using BillBox.ReceiptScan.Extraction;
using BillBox.ReceiptScan.Models;
using BillBox.ReceiptScan.Normalization;

namespace BillBox.ReceiptScan.Templates;

/// <summary>
/// One JSON file per known bill layout (per shop, or per bill type).
/// Field keys: seller.name, seller.pan, seller.address, billNumber, date (BS or AD), dateBs, dateAd,
/// subtotal, serviceCharge, vat, advance, total, warrantyMonths, documentType, and extra:&lt;printed label&gt;
/// for fields such as extra:Name or extra:Room No.
/// </summary>
public sealed class ReceiptTemplate
{
    public string Id { get; set; } = "";
    public string DisplayName { get; set; } = "";

    /// <summary>Used when nothing else matches. Exactly one template should set this.</summary>
    public bool IsFallback { get; set; }

    public TemplateMatch Match { get; set; } = new();
    public string? ExpectedDocumentType { get; set; }
    public ExpectedSeller? Seller { get; set; }

    /// <summary>
    /// Notes for the model when it re-reads a bill from this shop, e.g.
    /// "Dates are AD, written DD-MM-YY. The 'Advance' row is often crossed out and used for 13% VAT."
    /// </summary>
    public string? ExtractionHints { get; set; }
    public Dictionary<string, FieldRule> Fields { get; set; } = new();
    public TemplateRules Rules { get; set; } = new();

    /// <summary>Printed layout used to render a clean digital copy. Null = read it from the photo.</summary>
    public ReceiptLayout? Layout { get; set; }
}

public sealed class TemplateMatch
{
    public List<string> Pans { get; set; } = new();
    public List<string> NameContainsAny { get; set; } = new();
}

public sealed class ExpectedSeller
{
    public string? Name { get; set; }
    public string? Pan { get; set; }
    public string? Address { get; set; }
    public List<string> Phones { get; set; } = new();
}

public sealed class FieldRule
{
    public bool Required { get; set; }
    public string? Pattern { get; set; }
    public decimal? Min { get; set; }
    public decimal? Max { get; set; }

    /// <summary>Below this model confidence the field is flagged LOW_CONFIDENCE. 0 = don't check.</summary>
    public double MinConfidence { get; set; }
}

public sealed class TemplateRules
{
    public bool LineItemsMustSumToTotal { get; set; } = true;
    public decimal TotalTolerance { get; set; } = 1m;
    public bool RejectFutureDates { get; set; } = true;

    /// <summary>0 = no limit. Use it for the prize scheme's submission window.</summary>
    public int MaxAgeDays { get; set; }

    /// <summary>If false, any overwritten/struck-through value sends the receipt to review.</summary>
    public bool AllowAnomalies { get; set; }

    public int? WarrantyMonths { get; set; }
}

public sealed partial class TemplateRegistry
{
    private volatile IReadOnlyList<ReceiptTemplate> _templates;
    private readonly object _writeLock = new();

    private ReceiptTemplate Fallback => _templates.First(t => t.IsFallback);

    public TemplateRegistry(IEnumerable<ReceiptTemplate> templates, string? directory = null)
    {
        var list = templates.ToList();
        var duplicates = list.GroupBy(t => t.Id).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
        if (duplicates.Count > 0) throw new InvalidOperationException($"Duplicate template ids: {string.Join(", ", duplicates)}");

        if (list.Count(t => t.IsFallback) != 1)
            throw new InvalidOperationException("Exactly one template must have \"isFallback\": true.");
        _templates = list;
        Directory = directory;
    }

    /// <summary>Folder the templates were loaded from; new templates are saved here.</summary>
    public string? Directory { get; }

    public IReadOnlyList<ReceiptTemplate> All => _templates;

    public ReceiptTemplate? Find(string id) => _templates.FirstOrDefault(t => t.Id == id);

    public static TemplateRegistry LoadFromDirectory(string path)
    {
        if (!System.IO.Directory.Exists(path)) throw new DirectoryNotFoundException($"Receipt templates folder not found: {path}");
        var templates = System.IO.Directory.EnumerateFiles(path, "*.json")
            .Select(f => JsonSerializer.Deserialize<ReceiptTemplate>(File.ReadAllText(f), ReceiptJson.Options)
                         ?? throw new InvalidDataException($"Empty template: {f}"));
        return new TemplateRegistry(templates, path);
    }

    /// <summary>Adds or replaces a shop template and writes it to <see cref="Directory"/> (if loaded from disk).</summary>
    public void Save(ReceiptTemplate template)
    {
        Validate(template);
        if (template.IsFallback && template.Id != Fallback.Id)
            throw new ArgumentException("Only the built-in generic template can be the fallback.");
        if (!template.IsFallback && Find(template.Id)?.IsFallback == true)
            throw new ArgumentException("The generic template must stay the fallback.");

        lock (_writeLock)
        {
            if (Directory is not null)
            {
                var json = JsonSerializer.Serialize(template, new JsonSerializerOptions(ReceiptJson.Options)
                {
                    WriteIndented = true,
                    Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping // keep Devanagari readable
                });
                File.WriteAllText(Path.Combine(Directory, template.Id + ".json"), json);
            }
            _templates = _templates.Where(t => t.Id != template.Id).Append(template).ToList();
        }
    }

    /// <summary>Removes a shop template (and its file). The generic fallback can't be deleted.</summary>
    public bool Delete(string id)
    {
        lock (_writeLock)
        {
            var t = Find(id);
            if (t is null) return false;
            if (t.IsFallback) throw new ArgumentException("The generic fallback template can't be deleted.");
            if (Directory is not null && TemplateId().IsMatch(id))
            {
                var file = Path.Combine(Directory, id + ".json");
                if (File.Exists(file)) File.Delete(file);
            }
            _templates = _templates.Where(x => x.Id != id).ToList();
            return true;
        }
    }

    /// <summary>Rejects templates that would break scanning: bad id, unknown field keys, invalid regex, negative numbers.</summary>
    public static void Validate(ReceiptTemplate t)
    {
        if (!TemplateId().IsMatch(t.Id ?? "")) throw new ArgumentException("Template id must be 2–64 lower-case letters, digits and dashes.");
        if (string.IsNullOrWhiteSpace(t.DisplayName)) throw new ArgumentException("Display name is required.");
        t.Match ??= new(); t.Fields ??= new(); t.Rules ??= new();
        t.Match.Pans = t.Match.Pans.Select(p => Normalization.NepaliText.DigitsOnly(p) ?? "").Where(p => p.Length > 0).Distinct().ToList();
        foreach (var pan in t.Match.Pans)
            if (pan.Length != 9) throw new ArgumentException($"PAN {pan} is not 9 digits.");
        if (t.Seller?.Pan is { Length: > 0 } sp && Normalization.NepaliText.DigitsOnly(sp)?.Length != 9)
            throw new ArgumentException($"Seller PAN {sp} is not 9 digits.");

        var probe = new ExtractedReceipt();
        foreach (var (key, rule) in t.Fields)
        {
            if (key.StartsWith("extra:", StringComparison.Ordinal) && key.Length <= 6)
                throw new ArgumentException("An extra field needs a label, e.g. extra:Room No.");
            try { Validation.ReceiptValidator.GetField(probe, key); }
            catch (ArgumentException) { throw new ArgumentException($"Unknown field '{key}'."); }
            if (rule.Pattern is { Length: > 0 } pattern)
            {
                try { _ = new Regex(pattern, RegexOptions.None, TimeSpan.FromSeconds(1)); }
                catch (ArgumentException ex) { throw new ArgumentException($"Pattern for {key} is not a valid regular expression: {ex.Message}"); }
            }
            if (rule.MinConfidence is < 0 or > 1) throw new ArgumentException($"Min confidence for {key} must be between 0 and 1.");
        }
        if (t.Rules.TotalTolerance < 0 || t.Rules.MaxAgeDays < 0) throw new ArgumentException("Tolerance and max age can't be negative.");
    }

    [GeneratedRegex("^[a-z0-9][a-z0-9-]{1,63}$")]
    private static partial Regex TemplateId();

    /// <summary>PAN is the strongest key; seller name is a fallback for photos where the PAN boxes are unreadable.</summary>
    public (ReceiptTemplate Template, TemplateMatchKind Kind) Match(ExtractedReceipt receipt)
    {
        var specific = _templates.Where(t => !t.IsFallback).ToList();

        if (receipt.Seller.Pan is { } pan)
        {
            var byPan = specific.FirstOrDefault(t => t.Match.Pans.Contains(pan));
            if (byPan is not null) return (byPan, TemplateMatchKind.Pan);
        }

        var names = new[] { receipt.Seller.Name, receipt.Seller.NameNative }
            .Select(NepaliText.NameKey).Where(k => k.Length > 0).ToList();
        if (names.Count > 0)
        {
            var byName = specific.FirstOrDefault(t => t.Match.NameContainsAny
                .Select(NepaliText.NameKey)
                .Any(needle => needle.Length > 0 && names.Any(n => n.Contains(needle))));
            if (byName is not null) return (byName, TemplateMatchKind.SellerName);
        }

        return (Fallback, TemplateMatchKind.Fallback);
    }
}
