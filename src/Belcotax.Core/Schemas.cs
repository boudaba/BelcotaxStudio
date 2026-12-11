// Schémas du SPF : chargement, validation JSON Schema, règles Belcotax (BOW 2.0), catalogue des zones
using System.Globalization;
using System.IO.Compression;
using System.Text.Json.Nodes;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Belcotax.Core;

// ===================== SchemaValidator =====================

public record ValidationError(string Path, string Message, string Keyword);

/// <summary>
/// Charge tous les schémas JSON d'un dossier et résout les $ref entre fichiers.
/// </summary>
public sealed class SchemaStore
{
    private readonly Dictionary<string, JsonNode> _docs = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (JsonNode Node, Uri Base)> _anchors = new(StringComparer.Ordinal);

    public IReadOnlyCollection<string> LoadedFiles => _files;
    private readonly List<string> _files = new();

    public void LoadDirectory(string dir)
    {
        foreach (var file in Directory.EnumerateFiles(dir, "*.json", SearchOption.AllDirectories))
            LoadFile(file);
    }

    public Uri LoadFile(string path)
    {
        var full = Path.GetFullPath(path);
        JsonNode node;
        try
        {
            node = JsonNode.Parse(File.ReadAllText(full),
                       documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true })
                   ?? throw new InvalidDataException("empty schema");
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"Unreadable schema '{full}': {ex.Message}");
        }

        var fileUri = new Uri(full);
        Register(fileUri, node);
        _files.Add(full);

        // Un schéma peut aussi être référencé par son $id
        if (node is JsonObject o && o["$id"] is JsonValue idNode && idNode.TryGetValue<string>(out var id))
        {
            _byId[id] = (node, fileUri);
            // Chaque schéma accepte plusieurs valeurs de "$s" (sans langue, :fr, :nl, :de)
            if (o["properties"]?["$s"] is JsonObject sProp)
            {
                var consts = (sProp["oneOf"] as JsonArray)?.Select(x => x?["const"]?.ToString()).ToList() ?? new();
                if (sProp["const"] is JsonValue cv) consts.Add(cv.ToString());
                foreach (var c in consts.Where(c => c != null))
                {
                    if (!_bySValue.TryGetValue(c!, out var list)) _bySValue[c!] = list = new();
                    list.Add((id, node, fileUri));
                }
            }
            if (Uri.TryCreate(fileUri, id, out var idUri)) Register(idUri, node);
        }

        IndexEmbedded(node, fileUri);
        return fileUri;
    }

    private void Register(Uri uri, JsonNode node) => _docs[StripFragment(uri)] = node;

    private readonly Dictionary<string, (JsonNode Node, Uri Base)> _byId = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Schéma dont le $id vaut exactement cette valeur (ex. "urn:r:person").</summary>
    public (JsonNode Schema, Uri Base)? FindById(string id) => _byId.TryGetValue(id, out var r) ? r : null;

    private readonly Dictionary<string, List<(string Id, JsonNode Node, Uri Base)>> _bySValue = new(StringComparer.Ordinal);

    /// <summary>Schéma qui accepte cette valeur de "$s". Préfère le $id exact, puis la langue demandée.</summary>
    public (JsonNode Schema, Uri Base, string Id)? FindForS(string sValue, string lang)
    {
        if (!_bySValue.TryGetValue(sValue, out var list) || list.Count == 0) return null;
        bool IsLang((string Id, JsonNode Node, Uri Base) x) =>
            x.Id.EndsWith(":" + lang, StringComparison.OrdinalIgnoreCase) ||
            x.Base.LocalPath.EndsWith("_" + lang + ".json", StringComparison.OrdinalIgnoreCase);
        // "$s" avec langue explicite (…:nl) → ce fichier-là ; sinon la langue demandée
        var explicitLang = Regex.Match(sValue, ":(fr|nl|de)$");
        if (explicitLang.Success) lang = explicitLang.Groups[1].Value;
        var pick = list.FirstOrDefault(IsLang);
        if (pick.Node is null) pick = list.FirstOrDefault(x => x.Id == sValue);
        if (pick.Node is null) pick = list[0];
        return (pick.Node, pick.Base, pick.Id);
    }

    /// <summary>Toutes les valeurs de "$s" connues (pour suggérer en cas de faute).</summary>
    public IEnumerable<string> KnownSValues => _bySValue.Keys;

    /// <summary>Indexe les $id imbriqués et les $anchor.</summary>
    private void IndexEmbedded(JsonNode? node, Uri baseUri)
    {
        if (node is JsonObject obj)
        {
            var b = baseUri;
            if (obj["$id"] is JsonValue idv && idv.TryGetValue<string>(out var id) &&
                Uri.TryCreate(baseUri, id, out var nb))
            {
                b = nb;
                if (!id.StartsWith('#')) Register(b, obj);
            }
            if (obj["$anchor"] is JsonValue av && av.TryGetValue<string>(out var anchor))
                _anchors[StripFragment(b) + "#" + anchor] = (obj, b);

            foreach (var (_, child) in obj) IndexEmbedded(child, b);
        }
        else if (node is JsonArray arr)
            foreach (var child in arr) IndexEmbedded(child, baseUri);
    }

    public (JsonNode Schema, Uri Base)? Resolve(Uri baseUri, string reference)
    {
        if (!Uri.TryCreate(baseUri, reference, out var target)) return null;
        var docKey = StripFragment(target);
        var fragment = Uri.UnescapeDataString(target.Fragment.TrimStart('#'));

        if (_byId.TryGetValue(reference.Split('#')[0], out var byId) && fragment.Length == 0) return byId;
        if (fragment.Length > 0 && !fragment.StartsWith('/'))
            return _anchors.TryGetValue(docKey + "#" + fragment, out var a) ? a : null;

        if (!_docs.TryGetValue(docKey, out var doc))
        {
            // Dernière chance : même nom de fichier dans le dossier chargé
            var name = Path.GetFileName(target.IsFile ? target.LocalPath : target.AbsolutePath);
            var match = _docs.FirstOrDefault(kv => kv.Key.EndsWith("/" + name, StringComparison.OrdinalIgnoreCase));
            if (match.Value is null) return null;
            doc = match.Value;
            docKey = match.Key;
        }

        var node = fragment.Length == 0 ? doc : ResolvePointer(doc, fragment);
        return node is null ? null : (node, new Uri(docKey));
    }

    private static JsonNode? ResolvePointer(JsonNode root, string pointer)
    {
        JsonNode? cur = root;
        foreach (var raw in pointer.Split('/').Skip(1))
        {
            var token = raw.Replace("~1", "/").Replace("~0", "~");
            cur = cur switch
            {
                JsonObject o => o.TryGetPropertyValue(token, out var v) ? v : null,
                JsonArray a when int.TryParse(token, out var i) && i >= 0 && i < a.Count => a[i],
                _ => null
            };
            if (cur is null) return null;
        }
        return cur;
    }

    private static string StripFragment(Uri u)
    {
        var abs = u.AbsoluteUri;
        var i = abs.IndexOf('#');
        return i < 0 ? abs : abs[..i];
    }
}

/// <summary>
/// Validateur JSON Schema (drafts 7 / 2019-09 / 2020-12, mots-clés usuels).
/// Les mots-clés non gérés sont signalés, jamais ignorés en silence.
/// </summary>
public sealed class SchemaValidator
{
    private readonly SchemaStore _store;
    public HashSet<string> UnsupportedKeywords { get; } = new();

    private static readonly HashSet<string> Annotations = new()
    {
        "$schema", "$id", "$defs", "definitions", "title", "description", "examples", "default",
        "$comment", "readOnly", "writeOnly", "deprecated", "$anchor", "$dynamicAnchor",
        "contentEncoding", "contentMediaType", "$vocabulary", "discriminator",
        // vocabulaire Belcotax (annotations du méta-schéma SPF)
        "mask", "fiscalCode", "unit", "zoneType", "entities", "role"
    };

    private static readonly HashSet<string> Handled = new()
    {
        "$ref", "type", "enum", "const", "minLength", "maxLength", "pattern", "format",
        "minimum", "maximum", "exclusiveMinimum", "exclusiveMaximum", "multipleOf",
        "required", "properties", "patternProperties", "additionalProperties",
        "minProperties", "maxProperties", "propertyNames", "dependentRequired", "dependencies",
        "items", "prefixItems", "additionalItems", "minItems", "maxItems", "uniqueItems", "contains",
        "allOf", "anyOf", "oneOf", "not", "if", "then", "else"
    };

    public SchemaValidator(SchemaStore store) => _store = store;

    public List<ValidationError> Validate(JsonNode? instance, JsonNode schema, Uri baseUri)
    {
        var errors = new List<ValidationError>();
        Eval(instance, schema, baseUri, "", errors, 0);
        return errors;
    }

    private void Eval(JsonNode? inst, JsonNode? schema, Uri baseUri, string path, List<ValidationError> errs, int depth)
    {
        if (depth > 64) { errs.Add(new(path, "$ref nesting too deep (loop?)", "$ref")); return; }
        if (schema is null) return;

        if (schema is JsonValue bv && bv.TryGetValue<bool>(out var b))
        {
            if (!b) errs.Add(new(path, "No value is allowed here", "false"));
            return;
        }
        if (schema is not JsonObject s) return;

        if (s["$id"] is JsonValue idv && idv.TryGetValue<string>(out var id) && !id.StartsWith('#') &&
            Uri.TryCreate(baseUri, id, out var nb))
            baseUri = nb;

        foreach (var (key, _) in s)
            if (!Handled.Contains(key) && !Annotations.Contains(key) && !key.StartsWith("x-"))
                UnsupportedKeywords.Add(key);

        // $ref
        if (s["$ref"] is JsonValue rv && rv.TryGetValue<string>(out var reference))
        {
            var resolved = _store.Resolve(baseUri, reference);
            if (resolved is null)
                errs.Add(new(path, $"Schema reference not found: {reference}", "$ref"));
            else
                Eval(inst, resolved.Value.Schema, resolved.Value.Base, path, errs, depth + 1);
        }

        // type
        if (s["type"] is JsonNode typeNode)
        {
            var types = typeNode is JsonArray ta ? ta.Select(t => t!.GetValue<string>()).ToList()
                                                 : new List<string> { typeNode.GetValue<string>() };
            if (!types.Any(t => IsType(inst, t)))
            {
                errs.Add(new(path, $"Expected type: {string.Join(" or ", types.Select(TypeFr))}, got: {TypeFr(TypeOf(inst))}", "type"));
                return; // inutile d'aller plus loin sur une valeur du mauvais type
            }
        }

        if (s["enum"] is JsonArray en && !en.Any(e => JsonNode.DeepEquals(e, inst)))
            errs.Add(new(path, $"Value {Show(inst)} not allowed. Allowed values: {string.Join(", ", en.Take(15).Select(Show))}{(en.Count > 15 ? ", …" : "")}", "enum"));

        if (s.ContainsKey("const") && !JsonNode.DeepEquals(s["const"], inst))
            errs.Add(new(path, $"Expected value: {Show(s["const"])}, got: {Show(inst)}", "const"));

        // Chaînes
        if (inst is JsonValue sv && sv.TryGetValue<string>(out var str))
        {
            var len = new StringInfo(str).LengthInTextElements;
            if (Num(s, "minLength") is double minL && len < minL)
                errs.Add(new(path, $"Too short ({len} chars), minimum {minL}", "minLength"));
            if (Num(s, "maxLength") is double maxL && len > maxL)
                errs.Add(new(path, $"Too long ({len} chars), maximum {maxL}", "maxLength"));
            if (s["pattern"] is JsonValue pv && pv.TryGetValue<string>(out var pattern))
            {
                try
                {
                    if (!Regex.IsMatch(str, pattern, RegexOptions.None, TimeSpan.FromSeconds(1)))
                        errs.Add(new(path, s["examples"] is JsonArray ex && ex.Count > 0
                            ? $"\"{Trunc(str)}\" has the wrong format (expected e.g. {Show(ex[0])})"
                            : $"\"{Trunc(str)}\" does not match the format {pattern}", "pattern"));
                }
                catch (ArgumentException) { UnsupportedKeywords.Add($"invalid pattern: {pattern}"); }
            }
            if (s["format"] is JsonValue fv && fv.TryGetValue<string>(out var format) && FormatError(format, str) is string fe)
                errs.Add(new(path, fe, "format"));
        }

        // Nombres
        if (inst is JsonValue nv && TryNumber(nv, out var d))
        {
            if (Num(s, "minimum") is double min && d < min) errs.Add(new(path, $"{d} is below the minimum {min}", "minimum"));
            if (Num(s, "maximum") is double max && d > max) errs.Add(new(path, $"{d} exceeds the maximum {max}", "maximum"));
            if (Num(s, "exclusiveMinimum") is double emin && d <= emin) errs.Add(new(path, $"{d} must be > {emin}", "exclusiveMinimum"));
            if (Num(s, "exclusiveMaximum") is double emax && d >= emax) errs.Add(new(path, $"{d} must be < {emax}", "exclusiveMaximum"));
            if (Num(s, "multipleOf") is double mo && mo > 0)
            {
                var q = (decimal)d / (decimal)mo;
                if (q != decimal.Truncate(q)) errs.Add(new(path, mo == 0.01 ? $"{d} has more than 2 decimals: choose the transformation \"Round to 2 decimals\" in the mapping" : $"{d} must be a multiple of {mo}", "multipleOf"));
            }
        }

        // Objets
        if (inst is JsonObject io)
        {
            if (s["required"] is JsonArray req)
                foreach (var r in req)
                    if (r?.GetValue<string>() is string name && !io.ContainsKey(name))
                        errs.Add(new(Join(path, name), $"Missing required field: {name}", "required"));

            var props = s["properties"] as JsonObject;
            var patProps = s["patternProperties"] as JsonObject;
            foreach (var (name, val) in io)
            {
                var matched = false;
                if (props != null && props.TryGetPropertyValue(name, out var ps))
                {
                    matched = true;
                    Eval(val, ps, baseUri, Join(path, name), errs, depth + 1);
                }
                if (patProps != null)
                    foreach (var (pat, pschema) in patProps)
                        if (Regex.IsMatch(name, pat))
                        {
                            matched = true;
                            Eval(val, pschema, baseUri, Join(path, name), errs, depth + 1);
                        }
                if (!matched && s.ContainsKey("additionalProperties"))
                {
                    var ap = s["additionalProperties"];
                    if (ap is JsonValue apv && apv.TryGetValue<bool>(out var allowed) && !allowed)
                        errs.Add(new(Join(path, name), $"Field not defined in the schema: {name}", "additionalProperties"));
                    else
                        Eval(val, ap, baseUri, Join(path, name), errs, depth + 1);
                }
                if (s["propertyNames"] is JsonNode pn)
                    Eval(JsonValue.Create(name), pn, baseUri, Join(path, name), errs, depth + 1);
            }

            if (Num(s, "minProperties") is double minP && io.Count < minP) errs.Add(new(path, $"At least {minP} fields expected", "minProperties"));
            if (Num(s, "maxProperties") is double maxP && io.Count > maxP) errs.Add(new(path, $"At most {maxP} fields expected", "maxProperties"));

            var depReq = s["dependentRequired"] as JsonObject ?? s["dependencies"] as JsonObject;
            if (depReq != null)
                foreach (var (trigger, deps) in depReq)
                {
                    if (!io.ContainsKey(trigger)) continue;
                    if (deps is JsonArray da)
                    {
                        foreach (var dep in da)
                            if (dep?.GetValue<string>() is string dn && !io.ContainsKey(dn))
                                errs.Add(new(Join(path, dn), $"Field {dn} is required when {trigger} is present", "dependentRequired"));
                    }
                    else Eval(inst, deps, baseUri, path, errs, depth + 1);
                }
        }

        // Tableaux
        if (inst is JsonArray ia)
        {
            var prefix = s["prefixItems"] as JsonArray ?? s["items"] as JsonArray;
            var start = 0;
            if (prefix != null)
            {
                for (var i = 0; i < Math.Min(prefix.Count, ia.Count); i++)
                    Eval(ia[i], prefix[i], baseUri, $"{path}[{i}]", errs, depth + 1);
                start = prefix.Count;
            }
            var rest = s["prefixItems"] != null ? s["items"] : s["items"] is JsonArray ? s["additionalItems"] : s["items"];
            if (rest != null)
                for (var i = start; i < ia.Count; i++)
                    Eval(ia[i], rest, baseUri, $"{path}[{i}]", errs, depth + 1);

            if (Num(s, "minItems") is double minI && ia.Count < minI) errs.Add(new(path, $"At least {minI} item(s) expected, got {ia.Count}", "minItems"));
            if (Num(s, "maxItems") is double maxI && ia.Count > maxI) errs.Add(new(path, $"At most {maxI} item(s) expected, got {ia.Count}", "maxItems"));
            if (s["uniqueItems"] is JsonValue uv && uv.TryGetValue<bool>(out var unique) && unique)
                for (var i = 0; i < ia.Count; i++)
                    for (var j = i + 1; j < ia.Count; j++)
                        if (JsonNode.DeepEquals(ia[i], ia[j]))
                            errs.Add(new($"{path}[{j}]", $"Duplicate of item [{i}]", "uniqueItems"));
            if (s["contains"] is JsonNode cs && !ia.Any(e => Valid(e, cs, baseUri, depth)))
                errs.Add(new(path, "No item matches the 'contains' rule", "contains"));
        }

        // Combinaisons
        if (s["allOf"] is JsonArray all)
            foreach (var sub in all) Eval(inst, sub, baseUri, path, errs, depth + 1);

        if ((s["oneOf"] ?? s["anyOf"]) is JsonArray choices && choices.Count > 0 &&
            choices.All(c => c is JsonObject co && co.ContainsKey("const")))
        {
            if (!choices.Any(c => JsonNode.DeepEquals(c!["const"], inst)))
                errs.Add(new(path, $"Value {Show(inst)} not allowed. Allowed values: " +
                    string.Join(", ", choices.Take(12).Select(c => $"{Show(c!["const"])}{(c["title"] is JsonNode t ? $" ({Trunc(t.ToString())})" : "")}")) +
                    (choices.Count > 12 ? ", …" : ""), "oneOf"));
        }
        else if (s["anyOf"] is JsonArray any)
        {
            var results = any.Select(sub => Sub(inst, sub, baseUri, path, depth)).ToList();
            if (results.All(r => r.Count > 0))
                AddBestBranch(errs, path, results, "anyOf", "Does not match any of the allowed variants");
        }

        if (s["oneOf"] is JsonArray one && !one.All(c => c is JsonObject co && co.ContainsKey("const")))
        {
            var results = one.Select(sub => Sub(inst, sub, baseUri, path, depth)).ToList();
            var valid = results.Count(r => r.Count == 0);
            if (valid == 0)
                AddBestBranch(errs, path, results, "oneOf", "Does not match any variant (oneOf)");
            else if (valid > 1)
                errs.Add(new(path, $"Matches {valid} variants but only one is allowed (oneOf)", "oneOf"));
        }

        if (s["not"] is JsonNode notS && Valid(inst, notS, baseUri, depth))
            errs.Add(new(path, "The value matches a forbidden case (not)", "not"));

        if (s["if"] is JsonNode ifS)
        {
            if (Valid(inst, ifS, baseUri, depth)) { if (s["then"] is JsonNode t) Eval(inst, t, baseUri, path, errs, depth + 1); }
            else if (s["else"] is JsonNode e) Eval(inst, e, baseUri, path, errs, depth + 1);
        }
    }

    /// <summary>Pour oneOf/anyOf : on montre la variante la plus proche plutôt qu'un message vague.</summary>
    private static void AddBestBranch(List<ValidationError> errs, string path, List<List<ValidationError>> results, string kw, string msg)
    {
        // Une variante dont les erreurs ne portent pas sur un 'const'/'enum' de discriminant est souvent la bonne
        var best = results
            .OrderBy(r => r.Any(e => (e.Keyword is "const" or "enum") && e.Path.Count(c => c == '.') <= path.Count(c => c == '.') + 1) ? 1 : 0)
            .ThenBy(r => r.Count)
            .First();
        // On ne garde que les erreurs de la variante la plus proche : plus parlant qu'un message "oneOf" générique
        if (best.Count == 0) errs.Add(new(path, msg, kw));
        else errs.AddRange(best);
    }

    private List<ValidationError> Sub(JsonNode? inst, JsonNode? schema, Uri baseUri, string path, int depth)
    {
        var l = new List<ValidationError>();
        Eval(inst, schema, baseUri, path, l, depth + 1);
        return l;
    }

    private bool Valid(JsonNode? inst, JsonNode? schema, Uri baseUri, int depth) => Sub(inst, schema, baseUri, "", depth).Count == 0;

    // ---------- utilitaires ----------

    private static string? FormatError(string format, string v) => format switch
    {
        "date" => DateTime.TryParseExact(v, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)
                    ? null : $"Invalid date \"{v}\" (expected YYYY-MM-DD)",
        "date-time" => DateTimeOffset.TryParse(v, CultureInfo.InvariantCulture, DateTimeStyles.None, out _) && v.Contains('T')
                    ? null : $"Invalid date-time \"{v}\" (ISO 8601 expected)",
        "email" => Regex.IsMatch(v, @"^[^@\s]+@[^@\s]+\.[^@\s]+$") ? null : $"Invalid e-mail address \"{v}\"",
        "uri" => Uri.TryCreate(v, UriKind.Absolute, out _) ? null : $"Invalid URI \"{v}\"",
        "uuid" => Guid.TryParse(v, out _) ? null : $"Invalid UUID \"{v}\"",
        _ => null
    };

    private static bool IsType(JsonNode? n, string t) => t switch
    {
        "null" => n is null,
        "object" => n is JsonObject,
        "array" => n is JsonArray,
        "string" => n is JsonValue v && v.GetValueKind() == JsonValueKind.String,
        "boolean" => n is JsonValue v && v.GetValueKind() is JsonValueKind.True or JsonValueKind.False,
        "number" => n is JsonValue v && v.GetValueKind() == JsonValueKind.Number,
        "integer" => n is JsonValue v && v.GetValueKind() == JsonValueKind.Number && TryNumber(v, out var d) && d == Math.Floor(d),
        _ => false
    };

    private static string TypeOf(JsonNode? n) => n switch
    {
        null => "null",
        JsonObject => "object",
        JsonArray => "array",
        JsonValue v => v.GetValueKind() switch
        {
            JsonValueKind.String => "string",
            JsonValueKind.Number => "number",
            JsonValueKind.True or JsonValueKind.False => "boolean",
            _ => "null"
        },
        _ => "?"
    };

    private static string TypeFr(string t) => t switch
    {
        "object" => "object", "array" => "list", "string" => "text", "number" => "number",
        "integer" => "integer", "boolean" => "boolean", _ => t
    };

    private static bool TryNumber(JsonValue v, out double d)
    {
        d = 0;
        if (v.GetValueKind() != JsonValueKind.Number) return false;
        return double.TryParse(v.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out d);
    }

    private static double? Num(JsonObject s, string key) =>
        s[key] is JsonValue v && TryNumber(v, out var d) ? d : null;

    private static string Join(string path, string name) => path.Length == 0 ? name : $"{path}.{name}";
    private static readonly JsonSerializerOptions Relaxed = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static string Show(JsonNode? n) => n is null ? "null" : Trunc(n.ToJsonString(Relaxed));
    private static string Trunc(string s) => s.Length > 50 ? s[..47] + "…" : s;
}

// ===================== Bow2 =====================

public enum LineKind { Contact, Person, Organisation, Fiche, DeleteResource, DeleteFiche, Unknown }

public sealed class Line
{
    public int No { get; init; }
    public JsonObject Json { get; init; } = null!;
    public string? S { get; init; }
    public string? Key { get; init; }
    public LineKind Kind { get; init; }
    public JsonNode? Schema { get; set; }
    public string? SchemaId { get; set; }
    public string? Title { get; set; }      // ex. "281.10" ou "Personne"
}

/// <summary>Une zone de fiche qui pointe vers une ressource (zoneType = entity | contact dans le schéma SPF).</summary>
public record Link(string Path, string Value, string ZoneType, string[] Entities, string? Role, string? ZoneTitle);

/// <summary>Règles propres au format Belcotax-on-web 2.0 (JSON Lines).</summary>
public static class Bow2
{
    public static LineKind KindOf(string? s) => s switch
    {
        null => LineKind.Unknown,
        _ when s.StartsWith("urn:r:x:") => LineKind.DeleteResource,
        _ when s.StartsWith("urn:f:x:") => LineKind.DeleteFiche,
        _ when s.StartsWith("urn:r:d:c:") => LineKind.Contact,
        _ when s.StartsWith("urn:r:d:p:") => LineKind.Person,
        _ when s.StartsWith("urn:r:d:o:") => LineKind.Organisation,
        _ when s.StartsWith("urn:f:d:") => LineKind.Fiche,
        _ => LineKind.Unknown
    };

    public static bool IsResource(LineKind k) => k is LineKind.Contact or LineKind.Person or LineKind.Organisation;

    public static string KindFr(LineKind k) => k switch
    {
        LineKind.Contact => "contact",
        LineKind.Person => "person",
        LineKind.Organisation => "organisation",
        LineKind.Fiche => "fiche",
        LineKind.DeleteResource => "resource deletion",
        LineKind.DeleteFiche => "fiche deletion",
        _ => "line"
    };

    private static string RoleFr(string? role) => role switch
    {
        "debtor" => "debtor",
        "beneficiary" => "beneficiary",
        "child" => "child",
        "certificator" => "certifier",
        "entitledperson" => "entitled person",
        "reservedinstitution" => "institution",
        null => "resource",
        _ => role
    };

    // ---------- Liens fiche → ressources, lus dans le schéma ----------

    public static List<Link> CollectLinks(JsonNode? inst, JsonNode? schema, string path = "", int depth = 0)
    {
        var links = new List<Link>();
        Collect(inst, schema, schema, path, links, depth);
        return links;
    }

    private static void Collect(JsonNode? inst, JsonNode? schema, JsonNode? root, string path, List<Link> links, int depth)
    {
        if (depth > 30 || schema is not JsonObject s || inst is null) return;

        if (s["$ref"] is JsonValue rv && rv.ToString() is string r && r.StartsWith("#/"))
            Collect(inst, Pointer(root, r[1..]), root, path, links, depth + 1);

        if (s["zoneType"]?.ToString() is "entity" or "contact" && inst is JsonValue v)
        {
            var ents = (s["entities"] as JsonArray)?.Select(e => e!.ToString()).ToArray() ?? Array.Empty<string>();
            links.Add(new Link(path, v.ToString(), s["zoneType"]!.ToString(), ents, s["role"]?.ToString(), s["title"]?.ToString()));
        }

        if (inst is JsonObject io && s["properties"] is JsonObject props)
            foreach (var (name, val) in io)
                if (props[name] is JsonNode ps)
                    Collect(val, ps, root, path.Length == 0 ? name : $"{path}.{name}", links, depth + 1);

        if (inst is JsonArray ia && s["items"] is JsonNode items)
            for (var i = 0; i < ia.Count; i++)
                Collect(ia[i], items, root, $"{path}[{i}]", links, depth + 1);

        foreach (var comb in new[] { "allOf", "anyOf", "oneOf" })
            if (s[comb] is JsonArray arr)
                foreach (var sub in arr) Collect(inst, sub, root, path, links, depth + 1);
    }

    public static void CheckReferences(List<Line> lines, HashSet<string> knownRefs,
                                       Action<int, string> error, Action<int, string> warning)
    {
        // Les ressources partagent un même espace de clés (la suppression ne donne que "k")
        var resources = new Dictionary<string, Line>(StringComparer.Ordinal);
        var fiches = new Dictionary<string, Line>(StringComparer.Ordinal);

        foreach (var l in lines.Where(l => l.Key != null))
        {
            if (IsResource(l.Kind))
            {
                if (resources.TryGetValue(l.Key!, out var first))
                    error(l.No, $"Key '{l.Key}' already used on line {first.No} ({KindFr(first.Kind)}): a key may appear only once per submission");
                else resources[l.Key!] = l;
            }
            else if (l.Kind == LineKind.Fiche)
            {
                if (fiches.TryGetValue(l.Key!, out var first))
                    error(l.No, $"Fiche key '{l.Key}' already used on line {first.No} ({first.Title})");
                else fiches[l.Key!] = l;
            }
        }

        foreach (var l in lines.Where(l => l.Key != null))
        {
            if (l.Kind == LineKind.DeleteResource && resources.TryGetValue(l.Key!, out var r))
                warning(l.No, $"Resource '{l.Key}' is both sent (line {r.No}) and deleted in this file");
            if (l.Kind == LineKind.DeleteFiche && fiches.TryGetValue(l.Key!, out var f))
                warning(l.No, $"Fiche '{l.Key}' is both sent (line {f.No}) and deleted in this file");
        }

        foreach (var l in lines.Where(l => l.Kind == LineKind.Fiche && l.Schema != null))
            foreach (var link in CollectLinks(l.Json, l.Schema))
            {
                var label = link.ZoneType == "contact" ? "contact" : RoleFr(link.Role);
                var zone = $"{link.Path}{(link.ZoneTitle is null ? "" : $" ({link.ZoneTitle})")}";
                if (!resources.TryGetValue(link.Value, out var target))
                {
                    if (!knownRefs.Contains(link.Value))
                        warning(l.No, $"{zone}: {label} '{link.Value}' is not in this file. It must already exist in Belcotax-on-web, otherwise the fiche will be rejected");
                    continue;
                }
                if (link.ZoneType == "contact" && target.Kind != LineKind.Contact)
                    error(l.No, $"{zone}: '{link.Value}' is a {KindFr(target.Kind)} (line {target.No}), a contact is expected");
                else if (link.ZoneType == "entity")
                {
                    var ok = link.Entities.Length == 0 ||
                             (target.Kind == LineKind.Person && link.Entities.Contains("person")) ||
                             (target.Kind == LineKind.Organisation && link.Entities.Contains("organisation"));
                    if (!ok)
                        error(l.No, $"{zone}: {label} '{link.Value}' is a {KindFr(target.Kind)} (line {target.No}), expected: {string.Join(" or ", link.Entities.Select(e => e == "person" ? "person" : "organisation"))}");
                }
            }
    }

    // ---------- Zones calculées par le SPF ----------

    public static IEnumerable<string> ReadOnlyZones(JsonObject inst, JsonNode? schema)
    {
        if (schema?["properties"] is not JsonObject props) yield break;
        foreach (var (name, _) in inst)
            if (props[name]?["readOnly"] is JsonValue ro && ro.TryGetValue<bool>(out var b) && b)
                yield return $"{name}{(props[name]?["title"] is JsonNode t ? $" ({t})" : "")}";
    }

    /// <summary>Libellé d'une zone (ex. "2060" → "Rémunérations") pour rendre les erreurs lisibles.</summary>
    public static string? ZoneTitle(JsonNode? schema, string path)
    {
        var first = Regex.Match(path, @"^[^.\[]+").Value;
        if (first.Length == 0) return null;
        var t = schema?["properties"]?[first]?["title"]?.ToString();
        return t is null ? null : t.Length > 70 ? t[..67] + "…" : t;
    }

    // ---------- Identifiants belges ----------

    public static void CheckIdentifiers(Line l, Action<int, string> error)
    {
        foreach (var (path, name, value) in Walk(l.Json, ""))
        {
            if (name == "ssin" && Regex.IsMatch(value, @"^\d{9}([0-8]\d|9[0-7])$") && !IsValidSsin(value))
                error(l.No, $"{path}: invalid national number '{value}' (wrong modulo 97 check digits)");
            else if (name == "cbein" && Regex.IsMatch(value, @"^[01]\d{9}$") && !IsValidCbe(value))
                error(l.No, $"{path}: invalid enterprise number '{value}' (wrong modulo 97 check digits)");
        }
    }

    /// <summary>
    /// Règles métier connues du SPF, au-delà du schéma.
    /// 281.50 : « 2065 ne peut valoir 0 que si et seulement si 2031 vaut 1 » (néant = rien payé, avec 2065 = 0).
    /// </summary>
    public static void CheckBusinessRules(Line l, Action<int, string> error)
    {
        var s = l.Json["$s"]?.ToString() ?? "";
        if (Regex.IsMatch(s, @"^urn:f:d:\d{4}:50:"))
        {
            var neant = l.Json["2031"]?.ToString() == "1";
            var paid = l.Json["2065"]?.ToString();
            var paidZero = paid != null && decimal.TryParse(paid, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var p) && p == 0;
            if (neant && !paidZero)
                error(l.No, paid is null
                    ? "2031 = 1 (nothing paid) requires 2065 = 0: map 2065 and send 0 (the SPF rule: 2065 can be 0 if and only if 2031 = 1)"
                    : $"2031 = 1 (nothing paid) but 2065 = {paid}: 2065 must be 0 when 2031 = 1");
            else if (paidZero && !neant)
                error(l.No, "2065 = 0 requires 2031 = 1 (nothing paid in the year)");
        }
    }

    public static bool IsValidSsin(string d)
    {
        var basePart = long.Parse(d[..9]);
        var check = int.Parse(d[9..]);
        return 97 - (basePart % 97) == check || 97 - ((2_000_000_000L + basePart) % 97) == check;
    }

    public static bool IsValidCbe(string d) => 97 - (long.Parse(d[..8]) % 97) == int.Parse(d[8..]);

    private static IEnumerable<(string Path, string Name, string Value)> Walk(JsonNode? node, string path)
    {
        if (node is JsonObject o)
            foreach (var (k, v) in o)
            {
                var p = path.Length == 0 ? k : $"{path}.{k}";
                if (v is JsonValue jv) yield return (p, k, jv.ToString());
                else foreach (var x in Walk(v, p)) yield return x;
            }
        else if (node is JsonArray a)
            for (var i = 0; i < a.Count; i++)
                foreach (var x in Walk(a[i], $"{path}[{i}]")) yield return x;
    }

    private static JsonNode? Pointer(JsonNode? root, string pointer)
    {
        var cur = root;
        foreach (var raw in pointer.Split('/').Skip(1))
        {
            cur = cur is JsonObject o ? o[raw.Replace("~1", "/").Replace("~0", "~")] : null;
            if (cur is null) return null;
        }
        return cur;
    }
}

// ===================== SchemaCatalog =====================

public record Choice(string Value, string Title)
{
    public override string ToString() => $"{Value} — {Title}";
}

/// <summary>Une zone (ou un champ de ressource) telle que décrite par le schéma du SPF.</summary>
public sealed class TargetField
{
    /// <summary>Chemin dans le JSON : "2060", "a.s", "i.ssin", "4020[].2185".</summary>
    public string Path { get; init; } = "";
    public string Code => Path.Split('.', '[').Last().TrimEnd(']');
    public string Title { get; init; } = "";
    public string? Description { get; init; }
    /// <summary>string, number, integer, boolean ou array (tableau de valeurs simples).</summary>
    public string Type { get; init; } = "string";
    public string? Format { get; init; }
    public string? Pattern { get; init; }
    public string? Mask { get; init; }
    public string? Unit { get; init; }
    public double? Minimum { get; init; }
    public double? Maximum { get; init; }
    public double? MultipleOf { get; init; }
    public int? MaxLength { get; init; }
    public bool Required { get; init; }
    /// <summary>
    /// Obligatoire dans son groupe (ex. a.l dans l'adresse a) : devient obligatoire dès qu'une autre zone du groupe est remplie.
    /// </summary>
    public bool RequiredInParent { get; init; }

    /// <summary>Groupe de la zone : « a » pour « a.l », « 4020[] » pour « 4020[].2092 » ; null au premier niveau.</summary>
    public string? Parent => Path.LastIndexOf('.') is var i and > 0 ? Path[..i] : null;
    public bool ReadOnly { get; init; }
    public IReadOnlyList<Choice> Choices { get; init; } = Array.Empty<Choice>();
    /// <summary>Pour un tableau : type des éléments.</summary>
    public string? ItemType { get; init; }
    /// <summary>entity, contact ou key (vocabulaire Belcotax).</summary>
    public string? ZoneType { get; init; }
    public IReadOnlyList<string> Entities { get; init; } = Array.Empty<string>();
    public string? Role { get; init; }
    public string? Example { get; init; }

    public bool IsReference => ZoneType is "entity" or "contact";
    public bool IsKey => Path == "k";

    public string TypeLabel => Type switch
    {
        "number" when Unit == "euro" => "amount €",
        "number" when Unit == "hour" => "hours",
        "number" when Unit == "day" => "days",
        "number" when Unit == "percent" => "percentage",
        "number" or "integer" => "number",
        "array" => Choices.Count > 0 ? "code list" : "list",
        _ when Format == "date" => "date",
        _ when Choices.Count > 0 => "code",
        _ when IsReference => "reference",
        _ => "text"
    };
}

/// <summary>Un type de ligne : une fiche 281.xx, un contact, une personne ou une organisation.</summary>
public sealed class TargetSchema
{
    /// <summary>Valeur de "$s" à écrire, sans suffixe de langue (ex. "urn:f:d:2026:10:2").</summary>
    public string S { get; init; } = "";
    public string Title { get; init; } = "";
    public string? Description { get; init; }
    public LineKind Kind { get; init; }
    public IReadOnlyList<TargetField> Fields { get; init; } = Array.Empty<TargetField>();
    public JsonObject Schema { get; init; } = new();
    /// <summary>Fichier du schéma (extrait du zip), ex. « fiches/fiche_2026_50_2_fr.json ».</summary>
    public string? FilePath { get; init; }

    public string DisplayName => Kind == LineKind.Fiche && Description != null ? $"{Title} — {Description}" : Title;
    public override string ToString() => DisplayName;

    /// <summary>Année de revenus d'une fiche (« urn:f:d:2026:10:2 » → 2026).</summary>
    public int? Year => YearOf(S);

    public static int? YearOf(string? s) =>
        s != null && Regex.Match(s, @"^urn:f:d:(\d{4}):") is { Success: true } m ? int.Parse(m.Groups[1].Value) : null;

    /// <summary>Même type de fiche, toutes années confondues (« urn:f:d:2026:10:2 » ≈ « urn:f:d:2027:10:2 »).</summary>
    public static bool SameFicheType(string? a, string? b) =>
        a != null && b != null && Regex.Replace(a, @"^urn:f:d:\d{4}:", "") == Regex.Replace(b, @"^urn:f:d:\d{4}:", "")
        && a.StartsWith("urn:f:d:") && b.StartsWith("urn:f:d:");
}

/// <summary>
/// Charge le zip (ou dossier) de schémas du SPF : moteur de validation + description des zones pour l'interface.
/// </summary>
public sealed class SchemaCatalog
{
    public SchemaStore Store { get; } = new();
    public string Lang { get; }
    /// <summary>Zips (ou dossiers) chargés : un par année de revenus en général.</summary>
    public IReadOnlyList<string> SourcePaths { get; }
    public string SourcePath => SourcePaths[0];
    public IReadOnlyList<TargetSchema> Fiches { get; private set; } = Array.Empty<TargetSchema>();
    public IReadOnlyList<TargetSchema> Resources { get; private set; } = Array.Empty<TargetSchema>();

    /// <summary>Années de revenus disponibles, la plus récente en premier.</summary>
    public IReadOnlyList<int> Years => Fiches.Select(f => f.Year).OfType<int>().Distinct().OrderByDescending(y => y).ToList();

    /// <summary>Fiche du même type pour une autre année (ex. 281.10 de 2027).</summary>
    public TargetSchema? FicheFor(string? s, int year) =>
        Fiches.FirstOrDefault(f => f.Year == year && TargetSchema.SameFicheType(f.S, s));

    private SchemaCatalog(IReadOnlyList<string> paths, string lang) { SourcePaths = paths; Lang = lang; }

    public TargetSchema? Find(string? s) =>
        s is null ? null : Fiches.Concat(Resources).FirstOrDefault(t => t.S == StripLang(s));

    public static SchemaCatalog Load(string zipOrDirectory, string lang = "fr") => Load(new[] { zipOrDirectory }, lang);

    /// <summary>Charge un ou plusieurs zips de schémas (par ex. revenus 2026 et 2027).</summary>
    public static SchemaCatalog Load(IEnumerable<string> paths, string lang = "fr")
    {
        var list = paths.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (list.Count == 0) throw new FileNotFoundException("No schema zip selected");
        var cat = new SchemaCatalog(list, lang);
        var fiches = new List<TargetSchema>();
        var resources = new List<TargetSchema>();
        var seen = new HashSet<string>();
        foreach (var p in list) cat.LoadOne(p, lang, fiches, resources, seen);
        cat.Fiches = fiches.OrderBy(f => f.Title, StringComparer.Ordinal).ThenByDescending(f => f.Year).ToList();
        cat.Resources = resources.OrderBy(r => r.Kind).ToList();
        if (cat.Fiches.Count == 0) throw new InvalidDataException("No fiche schema found: is this really the SPF Belcotax schema zip?");
        return cat;
    }

    private void LoadOne(string zipOrDirectory, string lang, List<TargetSchema> fiches, List<TargetSchema> resources, HashSet<string> seen)
    {
        var dir = zipOrDirectory;
        if (File.Exists(zipOrDirectory) && zipOrDirectory.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            dir = Path.Combine(Path.GetTempPath(), "belcotax-schemas", Path.GetFileNameWithoutExtension(zipOrDirectory) + "-" + File.GetLastWriteTimeUtc(zipOrDirectory).Ticks);
            if (!Directory.Exists(dir))
            {
                var tmp = dir + ".tmp" + Environment.ProcessId;
                ZipFile.ExtractToDirectory(zipOrDirectory, tmp, overwriteFiles: true);
                try { Directory.Move(tmp, dir); } catch (IOException) { /* déjà extrait par une autre instance */ }
            }
        }
        if (!Directory.Exists(dir)) throw new FileNotFoundException($"Schemas not found: {zipOrDirectory}");
        Store.LoadDirectory(dir);

        // Une seule variante par type : la langue demandée en priorité
        var files = Directory.EnumerateFiles(dir, "*.json", SearchOption.AllDirectories)
            .OrderBy(f => Path.GetFileNameWithoutExtension(f).EndsWith("_" + lang, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(f => f, StringComparer.Ordinal);

        foreach (var file in files)
        {
            if (JsonNode.Parse(File.ReadAllText(file)) is not JsonObject root) continue;
            if (root["$id"]?.ToString() is not string id) continue;
            var s = StripLang(id);
            var kind = Bow2.KindOf(s);
            if (kind is LineKind.Unknown or LineKind.DeleteFiche or LineKind.DeleteResource) continue;
            if (!seen.Add(s)) continue;

            var target = new TargetSchema
            {
                S = s,
                Title = root["title"]?.ToString() ?? s,
                Description = root["description"]?.ToString(),
                Kind = kind,
                Schema = root,
                FilePath = file,
                Fields = Flatten(root)
            };
            (kind == LineKind.Fiche ? fiches : resources).Add(target);
        }
    }

    public static string StripLang(string s) => Regex.Replace(s, ":(fr|nl|de)$", "");

    // ---------- Aplatissement du schéma en liste de zones ----------

    private static List<TargetField> Flatten(JsonObject root)
    {
        var list = new List<TargetField>();
        var required = Req(root);
        if (root["properties"] is JsonObject props)
            foreach (var (name, p) in props)
            {
                if (name is "$s" or "integrityHash" || p is not JsonObject po) continue;
                Add(list, root, Resolve(root, po), name, required.Contains(name), 0);
            }
        // Clé, références puis zones : l'ordre le plus naturel pour l'utilisateur
        return list.OrderBy(f => f.IsKey ? 0 : f.IsReference ? 1 : 2).ThenBy(f => f.Path, NaturalComparer.Instance).ToList();
    }

    private static void Add(List<TargetField> list, JsonObject root, JsonObject p, string path, bool required, int depth, bool requiredInParent = false)
    {
        if (depth > 4) return;
        var type = p["type"]?.ToString();

        if (type == "object" && p["properties"] is JsonObject sub)
        {
            var req = Req(p);
            foreach (var (name, child) in sub)
                if (child is JsonObject co)
                    Add(list, root, Resolve(root, co), $"{path}.{name}", required && req.Contains(name), depth + 1, req.Contains(name));
            return;
        }

        if (type == "array" && p["items"] is JsonObject items0)
        {
            var items = Resolve(root, items0);
            if (items["type"]?.ToString() == "object" && items["properties"] is JsonObject ip)
            {
                // Tableau d'objets (ex. 4020 « Autres codes ») : V1 = un seul élément
                var req = Req(items);
                foreach (var (name, child) in ip)
                    if (child is JsonObject co)
                        Add(list, root, Resolve(root, co), $"{path}[].{name}", false, depth + 1, req.Contains(name));
                return;
            }
            list.Add(Make(p, path, required, "array", items, requiredInParent));
            return;
        }

        list.Add(Make(p, path, required, type ?? (p["oneOf"] != null ? "string" : "string"), null, requiredInParent));
    }

    private static TargetField Make(JsonObject p, string path, bool required, string type, JsonObject? items, bool requiredInParent = false)
    {
        var choiceSource = items ?? p;
        var choices = ((choiceSource["oneOf"] ?? choiceSource["anyOf"]) as JsonArray)?
            .OfType<JsonObject>().Where(c => c.ContainsKey("const"))
            .Select(c => new Choice(c["const"]!.ToString(), c["title"]?.ToString() ?? c["const"]!.ToString()))
            .ToList() ?? new List<Choice>();
        if (choiceSource["enum"] is JsonArray en)
            choices.AddRange(en.Select(e => new Choice(e!.ToString(), e.ToString())));

        return new TargetField
        {
            Path = path,
            Title = p["title"]?.ToString() ?? path,
            Description = p["description"]?.ToString(),
            Type = type,
            Format = p["format"]?.ToString(),
            Pattern = p["pattern"]?.ToString(),
            Mask = p["mask"]?.ToString(),
            Unit = p["unit"]?.ToString(),
            Minimum = Num(p, "minimum"),
            Maximum = Num(p, "maximum"),
            MultipleOf = Num(p, "multipleOf"),
            MaxLength = (int?)Num(p, "maxLength"),
            Required = required,
            RequiredInParent = requiredInParent,
            ReadOnly = p["readOnly"] is JsonValue ro && ro.TryGetValue<bool>(out var b) && b,
            Choices = choices,
            ItemType = items?["type"]?.ToString(),
            ZoneType = p["zoneType"]?.ToString(),
            Entities = (p["entities"] as JsonArray)?.Select(e => e!.ToString()).ToList() ?? new List<string>(),
            Role = p["role"]?.ToString(),
            Example = (p["examples"] as JsonArray)?.FirstOrDefault() is JsonNode ex ? (ex is JsonArray ea ? string.Join(", ", ea) : ex.ToString()) : null
        };
    }

    private static JsonObject Resolve(JsonObject root, JsonObject p)
    {
        for (var i = 0; i < 5 && p["$ref"]?.ToString() is string r && r.StartsWith("#/"); i++)
        {
            JsonNode? cur = root;
            foreach (var part in r[2..].Split('/')) cur = cur?[part];
            if (cur is not JsonObject o) break;
            // Les annotations locales (title…) l'emportent sur la définition référencée
            var merged = (JsonObject)o.DeepClone();
            foreach (var (k, v) in p) if (k != "$ref") merged[k] = v?.DeepClone();
            p = merged;
        }
        return p;
    }

    private static HashSet<string> Req(JsonObject o) =>
        (o["required"] as JsonArray)?.Select(x => x!.ToString()).ToHashSet() ?? new HashSet<string>();

    private static double? Num(JsonObject o, string key) =>
        o[key] is JsonValue v && double.TryParse(v.ToJsonString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : null;
}

/// <summary>Tri "naturel" : 2060 avant 2100, a.b avant a.s.</summary>
public sealed class NaturalComparer : IComparer<string>
{
    public static readonly NaturalComparer Instance = new();
    public int Compare(string? x, string? y)
    {
        var ax = Regex.Split(x ?? "", @"(\d+)");
        var ay = Regex.Split(y ?? "", @"(\d+)");
        for (var i = 0; i < Math.Min(ax.Length, ay.Length); i++)
        {
            var c = long.TryParse(ax[i], out var nx) && long.TryParse(ay[i], out var ny) ? nx.CompareTo(ny) : string.CompareOrdinal(ax[i], ay[i]);
            if (c != 0) return c;
        }
        return ax.Length.CompareTo(ay.Length);
    }
}
