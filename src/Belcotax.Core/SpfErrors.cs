using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Belcotax.Core;

/// <summary>Un problème signalé par le SPF, rattaché si possible à une ligne générée et à une zone.</summary>
public sealed class SpfFinding
{
    public string Message { get; init; } = "";
    public int? LineIndex { get; set; }
    public string? Key { get; set; }
    public string? Zone { get; set; }
    public string LineTitle { get; set; } = "";
    public string Origin { get; set; } = "";
    public string ZoneLabel { get; set; } = "";
    public string Value { get; set; } = "";
    public string Advice { get; set; } = "";
    public GeneratedLine? Line { get; set; }
    public bool Matched => Line != null;
    public string Where => Line is null ? (LineIndex is int i ? $"line {i} (not in the last generation)" : Key ?? "—")
        : $"line {Line.Index} · {LineTitle}";
}

/// <summary>
/// Lit le retour d'erreur du SPF (JSON, JSON Lines ou texte : le format exact n'est pas imposé) et rattache chaque
/// message à la ligne du dernier fichier généré (par clé k ou par n° de ligne) et à la zone concernée, avec une
/// explication tirée du schéma (type, valeurs permises, format) et l'endroit où corriger.
/// </summary>
public static class SpfErrorAnalyzer
{
    private static readonly string[] MessageKeys = { "message", "msg", "error", "errormessage", "description", "detail", "details", "reason", "text", "libelle", "label", "omschrijving" };
    private static readonly string[] LineKeys = { "line", "linenumber", "lineno", "row", "rownumber", "index", "lijn", "ligne", "position" };
    private static readonly string[] KeyKeys = { "k", "key", "reference", "ref", "id", "fichekey", "resourcekey", "cle", "sleutel" };
    private static readonly string[] ZoneKeys = { "zone", "field", "property", "path", "pointer", "instancepath", "jsonpath", "location", "loc", "code", "attribute", "veld", "champ" };

    public static List<SpfFinding> Analyze(string text, GenerationResult? result, SchemaCatalog? catalog)
    {
        var findings = new List<SpfFinding>();
        text = (text ?? "").Trim();
        if (text.Length == 0) return findings;

        var parsed = false;
        try
        {
            var node = JsonNode.Parse(text, documentOptions: new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            Walk(node, new Context(), findings);
            parsed = true;
        }
        catch (JsonException)
        {
            // JSON Lines : un objet par ligne
            var lines = text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
            if (lines.Count > 1 && lines.All(l => l.StartsWith('{')))
            {
                try
                {
                    for (var i = 0; i < lines.Count; i++) Walk(JsonNode.Parse(lines[i]), new Context { Line = i + 1 }, findings);
                    parsed = true;
                }
                catch (JsonException) { findings.Clear(); }
            }
        }
        if (!parsed || findings.Count == 0)
        {
            findings.Clear();
            foreach (var l in text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0))
                findings.Add(new SpfFinding { Message = l, LineIndex = FirstInt(l, @"(?:line|ligne|lijn|row|regel)\s*[:#]?\s*(\d+)"), Key = null, Zone = ZoneInText(l) });
        }

        foreach (var f in findings) Resolve(f, result, catalog);
        return findings;
    }

    private sealed class Context
    {
        public int? Line; public string? Key; public string? Zone;
        public Context Copy() => new() { Line = Line, Key = Key, Zone = Zone };
    }

    private static void Walk(JsonNode? node, Context ctx, List<SpfFinding> found)
    {
        switch (node)
        {
            case JsonArray a:
                for (var i = 0; i < a.Count; i++) Walk(a[i], ctx.Copy(), found);
                break;
            case JsonObject o:
            {
                var c = ctx.Copy();
                string? msg = null;
                foreach (var (k, v) in o)
                {
                    var key = k.Replace("_", "").Replace("-", "").ToLowerInvariant();
                    if (v is not JsonValue jv) continue;
                    var s = jv.ToString();
                    if (LineKeys.Contains(key) && int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n)) c.Line = n;
                    else if (KeyKeys.Contains(key) && s.Length > 0) c.Key = s;
                    else if (ZoneKeys.Contains(key) && s.Length > 0) c.Zone = NormalizeZone(s);
                    else if (MessageKeys.Contains(key) && s.Length > 0) msg ??= s;
                }
                if (msg != null)
                {
                    found.Add(new SpfFinding
                    {
                        Message = msg, LineIndex = c.Line ?? FirstInt(msg, @"(?:line|ligne|lijn|row|regel)\s*[:#]?\s*(\d+)"),
                        Key = c.Key, Zone = c.Zone ?? ZoneInText(msg)
                    });
                }
                foreach (var (_, v) in o) if (v is JsonObject or JsonArray) Walk(v, c.Copy(), found);
                break;
            }
            case JsonValue v when ctx.Line is not null || ctx.Key is not null:
                // Liste de messages simples sous une ligne/clé : ["... obligatoire", ...]
                if (v.TryGetValue<string>(out var str) && str.Length > 3)
                    found.Add(new SpfFinding { Message = str, LineIndex = ctx.Line, Key = ctx.Key, Zone = ctx.Zone ?? ZoneInText(str) });
                break;
        }
    }

    /// <summary>« /f/2060 », « $.f.2060 », « f[0].2060 », « #/properties/2060 » → « f.2060 » / « 2060 ».</summary>
    public static string NormalizeZone(string raw)
    {
        var z = raw.Trim().TrimStart('#', '$').Replace("/properties/", "/").Replace('/', '.');
        z = Regex.Replace(z, @"\[\d+\]", "");
        z = Regex.Replace(z, @"(?<=^|\.)\d{1,3}(?=\.|$)", ""); // indices de tableau (0, 1…), pas les codes 2xxx
        z = Regex.Replace(z, @"\.{2,}", ".");
        return z.Trim('.');
    }

    private static string? ZoneInText(string text)
    {
        var m = Regex.Match(text, @"(?<![\d.])(2\d{3}|\d{3}0)(?![\d])");
        if (m.Success) return m.Value;
        m = Regex.Match(text, @"(?:zone|field|champ|veld|property)\s*[""'«]?([a-z]{1,3}(?:\.[a-z0-9]{1,5})*)", RegexOptions.IgnoreCase);
        return m.Success ? m.Groups[1].Value : null;
    }

    private static int? FirstInt(string text, string pattern) =>
        Regex.Match(text, pattern, RegexOptions.IgnoreCase) is { Success: true } m && int.TryParse(m.Groups[1].Value, out var n) ? n : null;

    private static void Resolve(SpfFinding f, GenerationResult? result, SchemaCatalog? catalog)
    {
        var lines = result?.Lines ?? new List<GeneratedLine>();
        GeneratedLine? line = null;
        if (f.Key != null) line = lines.FirstOrDefault(l => string.Equals(l.Key, f.Key, StringComparison.OrdinalIgnoreCase));
        line ??= lines.FirstOrDefault(l => l.Key != null && l.Key.Length >= 3 && f.Message.Contains(l.Key, StringComparison.OrdinalIgnoreCase));
        if (line is null && f.LineIndex is int i) line = lines.FirstOrDefault(l => l.Index == i);
        f.Line = line;
        if (line != null) { f.LineTitle = line.Title; f.Origin = line.Origin; f.Key ??= line.Key; f.LineIndex = line.Index; }

        var schema = (line?.Json["$s"] ?? line?.Json["s"])?.ToString() is string s ? catalog?.Find(s) : null;
        TargetField? field = null;
        if (f.Zone != null && schema != null)
        {
            var z = f.Zone;
            field = schema.Fields.FirstOrDefault(x => x.Path == z) ?? schema.Fields.FirstOrDefault(x => x.Path.EndsWith("." + z) || x.Code == z);
        }
        if (field != null)
        {
            f.Zone = field.Path;
            f.ZoneLabel = $"{field.Path} · {field.Title}";
            f.Value = ValueAt(line!.Json, field.Path) ?? "(absent)";
        }
        f.Advice = Advise(f.Message, field, f.Value, line);
    }

    private static string? ValueAt(JsonNode json, string path)
    {
        JsonNode? n = json;
        foreach (var part in path.Split('.'))
        {
            if (n is JsonArray a) n = a.Count > 0 ? a[0] : null;
            n = n is JsonObject o && o.TryGetPropertyValue(part, out var v) ? v : null;
            if (n is null) return null;
        }
        return n is JsonValue jv ? jv.ToString() : n.ToJsonString(Generator.CompactJson);
    }

    private static string Advise(string message, TargetField? f, string value, GeneratedLine? line)
    {
        var m = message.ToLowerInvariant();
        var tips = new List<string>();
        // Mots entiers (« missing » ne doit pas faire penser à « ssin »)
        bool Has(params string[] w) => w.Any(x => Regex.IsMatch(m, $@"(?<![\p{{L}}\d]){Regex.Escape(x)}"));

        if (Has("required", "obligatoire", "verplicht", "missing", "manquant", "ontbreekt", "absent"))
            tips.Add(f is null ? "A required zone is missing: map it (column, fixed value…) in the fiche or resource." : $"Zone {f.Path} is required: map it to a column or give it a fixed value.");
        if (Has("duplicate", "doublon", "already", "déjà", "reeds", "dubbel", "unique"))
            tips.Add("Duplicate key: two lines share the same « k ». Check the key template (e.g. add {#row}) or the key registry.");
        if (Has("reference", "référence", "verwijzing", "unknown key", "clé inconnue", "not found", "introuvable", "niet gevonden"))
            tips.Add("A reference points to a key that is not in the file: the referenced resource (debtor d, beneficiary b, contact c) must be generated with exactly that key.");
        if (Has("pattern", "format", "formaat", "invalid", "invalide", "ongeldig", "modulo", "check digit", "contrôle"))
            tips.Add(f?.Pattern is string p ? $"Expected format: {p}{(f.Example is string ex ? $" (e.g. {ex})" : "")}." : "The value does not have the expected format.");
        if (Has("enum", "allowed", "autorisé", "permise", "toegestaan", "one of", "valeur"))
            if (f is { Choices.Count: > 0 }) tips.Add("Allowed values: " + string.Join(", ", f.Choices.Take(12).Select(c => $"{c.Value} = {c.Title}")) + (f.Choices.Count > 12 ? "…" : "") + ". Use « Value map » to convert your codes.");
        if (Has("type", "number", "nombre", "getal", "integer", "decimal", "numeric"))
            if (f != null) tips.Add($"Zone {f.Path} expects {f.TypeLabel}.");
        if (Has("maximum", "minimum", "too long", "trop long", "te lang", "length", "longueur"))
            if (f != null) tips.Add($"Limits of {f.Path}:{(f.MaxLength is int ml ? $" max {ml} characters" : "")}{(f.Minimum is double mi ? $" min {mi}" : "")}{(f.Maximum is double ma ? $" max {ma}" : "")}.");
        if (Has("cbe", "bce", "kbo", "enterprise", "entreprise", "onderneming") || f?.Code == "cbein")
            tips.Add("Company number (i.cbein): 10 digits, no « BE », no dots, valid modulo 97.");
        if (Has("ssin", "niss", "insz", "national", "rijksregister") || f?.Code == "ssin")
            tips.Add("National number (i.ssin): 11 digits, valid modulo 97 (date of birth + sequence + check digits).");
        if (Has("country", "pays", "land", "ins"))
            tips.Add("Country: check the code in 🌍 Countries (INS / ISO code expected by the zone).");

        if (Regex.IsMatch(m, @"2065") && Regex.IsMatch(m, @"2031"))
            tips.Add("281.50: when nothing was paid, send BOTH 2031 = 1 and 2065 = 0 (no condition hiding 2065); when something was paid, 2031 absent and 2065 ≠ 0 (or absent if equal to the total).");
        if (tips.Count == 0 && f != null)
        {
            if (f.Choices.Count > 0) tips.Add("Allowed values: " + string.Join(", ", f.Choices.Take(10).Select(c => c.Value)) + ".");
            else if (f.Pattern != null) tips.Add($"Expected format: {f.Pattern}.");
            else tips.Add($"Zone {f.Path} ({f.TypeLabel}): check the value « {value} ».");
        }
        if (line != null && line.Origin.Length > 0) tips.Add($"Source: {line.Origin}.");
        if (tips.Count == 0) tips.Add(line is null ? "Not linked to a line of the last generation: generate the same file again (same data, no limit) so the lines can be matched." : "See the line in the list.");
        return string.Join(" ", tips.Distinct());
    }
}
