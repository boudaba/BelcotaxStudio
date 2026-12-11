// Profil de mapping, conversions de valeurs, suggestions automatiques et génération du JSON Lines
using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Text;

namespace Belcotax.Core;

// ===================== Profile =====================

public enum MappingMode
{
    /// <summary>Zone non utilisée.</summary>
    None,
    /// <summary>Colonne de la source (une valeur par ligne).</summary>
    Column,
    /// <summary>Valeur fixe saisie dans l'interface.</summary>
    Constant,
    /// <summary>Cellule fixe d'Excel/CSV, ex. "B4" ou "Paramètres!C2".</summary>
    Cell,
    /// <summary>Modèle avec colonnes : "{Nom} {Prénom}", "F-{Matricule}", "{#ligne}".</summary>
    Template,
    /// <summary>Référence vers une ressource (débiteur, bénéficiaire, contact…).</summary>
    Resource,
    /// <summary>
    /// Référence choisie ligne par ligne dans l'annuaire (🏢 Directory) : la colonne indiquée contient le code
    /// de la société / du contact (ex. « ACME »), cherché dans les codes, le titre ou le n° BCE des entrées.
    /// </summary>
    Lookup
}

/// <summary>Utilisation de la regex d'une zone.</summary>
public enum RegexMode
{
    /// <summary>Remplacer ce qui est trouvé par le texte de remplacement (vide = supprimer).</summary>
    Replace,
    /// <summary>
    /// Ne garder que ce qui est trouvé : la 1re correspondance, ou son 1er groupe ( ) s'il y en a ;
    /// avec un texte de remplacement, celui-ci met en forme le résultat ($1, $2…). Rien trouvé : zone vide.
    /// </summary>
    Extract
}

public enum TransformKind
{
    None,
    Upper,
    Lower,
    DigitsOnly,
    FirstWord,
    AfterFirstWord,
    LastWord,
    BeforeLastWord,
    /// <summary>Montant arrondi au centime (arrondi commercial : 0,005 → 0,01) ; le SPF n'accepte que 2 décimales.</summary>
    Round2
}

public enum ResourceScope
{
    /// <summary>Une seule ressource pour tout l'envoi (ex. l'employeur, le contact).</summary>
    Fixed,
    /// <summary>Une ressource par ligne de la source (ex. chaque salarié), dédoublonnée par clé.</summary>
    PerRow
}

public sealed class FieldMapping
{
    public MappingMode Mode { get; set; }
    public string? Column { get; set; }
    /// <summary>Constante, adresse de cellule ou modèle selon le mode.</summary>
    public string? Value { get; set; }
    public Guid? ResourceId { get; set; }
    public TransformKind Transform { get; set; }
    /// <summary>Correspondances "Oui=1; Non=0" appliquées après la transformation.</summary>
    public string? ValueMap { get; set; }
    /// <summary>Format de date de la source si la détection automatique ne suffit pas (ex. "dd/MM/yy").</summary>
    public string? DateFormat { get; set; }
    /// <summary>Expression régulière cherchée dans la valeur (après la transformation, avant les correspondances).</summary>
    public string? RegexFind { get; set; }
    /// <summary>Remplacement ($1, ${nom}… acceptés) ; vide = les parties trouvées sont supprimées.</summary>
    public string? RegexReplace { get; set; }
    /// <summary>La regex ne s'applique que lorsque l'anonymisation est activée (masquer une donnée sensible).</summary>
    public bool RegexOnlyWhenAnonymized { get; set; }
    /// <summary>Replace : remplacer ce qui est trouvé ; Extract : ne garder que ce qui est trouvé (1er groupe s'il y en a).</summary>
    public RegexMode RegexMode { get; set; } = RegexMode.Replace;
    /// <summary>
    /// Condition d'activation : la zone n'est produite que si elle est vraie.
    /// Ex. « [2032] = 1 », « {H} = Y », « {Statut} != retraité and [2060] > 0 ».
    /// </summary>
    public string? Condition { get; set; }

    [JsonIgnore] public bool IsUsed => Mode != MappingMode.None;
}

public abstract class TargetMapping
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    /// <summary>Valeur de "$s" (sans langue).</summary>
    public string S { get; set; } = "";
    public Guid? SourceId { get; set; }
    /// <summary>Verrouillée (🔒) : protégée contre les modifications par inadvertance dans l'interface.</summary>
    public bool Locked { get; set; }
    /// <summary>Clé = chemin de la zone ("2060", "a.s"…).</summary>
    public Dictionary<string, FieldMapping> Fields { get; set; } = new();

    public FieldMapping Field(string path)
    {
        if (!Fields.TryGetValue(path, out var f)) Fields[path] = f = new FieldMapping();
        return f;
    }
}

public sealed class ResourceMapping : TargetMapping
{
    public ResourceScope Scope { get; set; } = ResourceScope.Fixed;

    /// <summary>
    /// Codes de recherche pour le mode « Directory (per row) », séparés par « ; » (ex. « ACME; 0123456789 »).
    /// Le titre et le n° BCE / national de l'entrée sont aussi reconnus.
    /// </summary>
    public string? Codes { get; set; }

    /// <summary>
    /// Ressource partagée : sa définition (titre, zones) vient de la bibliothèque commune et sert à tous les types de fiche
    /// qui l'utilisent. Chaque configuration garde seulement sa propre source (SourceId).
    /// </summary>
    public bool Shared { get; set; }
}

/// <summary>
/// Bibliothèque des ressources partagées (contact, débiteur…) : Data\shared-resources.json (voir AppFolders).
/// Une ressource garde le même identifiant dans toutes les configurations : les fiches qui y font référence restent liées.
/// </summary>
public sealed class SharedResources
{
    public string Path { get; }
    public List<ResourceMapping> Items { get; private set; } = new();

    public SharedResources(string path) => Path = path;

    public static SharedResources Load(string path)
    {
        var lib = new SharedResources(path);
        try
        {
            if (File.Exists(path))
                lib.Items = JsonSerializer.Deserialize<List<ResourceMapping>>(File.ReadAllText(path), Profile.JsonOptions) ?? new();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { /* bibliothèque illisible : vide */ }
        return lib;
    }

    public void Save()
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
        File.WriteAllText(Path, JsonSerializer.Serialize(Items, Profile.JsonOptions));
    }

    public ResourceMapping? Find(Guid id) => Items.FirstOrDefault(i => i.Id == id);

    /// <summary>Enregistre (ou met à jour) la définition commune d'une ressource : sans la source propre à la configuration.</summary>
    public void Put(ResourceMapping rm)
    {
        var copy = Clone(rm);
        copy.SourceId = null;
        copy.Shared = true;
        foreach (var k in copy.Fields.Where(f => !f.Value.IsUsed).Select(f => f.Key).ToList()) copy.Fields.Remove(k);
        var at = Items.FindIndex(i => i.Id == rm.Id);
        if (at >= 0) Items[at] = copy; else Items.Add(copy);
    }

    public bool Remove(Guid id) => Items.RemoveAll(i => i.Id == id) > 0;

    /// <summary>Copie de travail pour une configuration, branchée sur sa source.</summary>
    public ResourceMapping? CreateLocal(Guid id, Guid? sourceId)
    {
        if (Find(id) is not { } item) return null;
        var local = Clone(item);
        local.Shared = true;
        local.SourceId = sourceId;
        return local;
    }

    /// <summary>
    /// À l'ouverture d'une configuration : chaque ressource partagée reprend la définition commune (modifiée ailleurs)
    /// en gardant sa source. Une ressource retirée de la bibliothèque devient propre à cette configuration.
    /// </summary>
    public void Sync(Profile profile)
    {
        for (var i = 0; i < profile.Resources.Count; i++)
        {
            var r = profile.Resources[i];
            if (!r.Shared) continue;
            if (CreateLocal(r.Id, r.SourceId) is { } fresh) profile.Resources[i] = fresh;
            else r.Shared = false;
        }
    }

    /// <summary>Ressources partagées d'une configuration → bibliothèque (enregistrement automatique).</summary>
    public void Update(Profile profile)
    {
        foreach (var r in profile.Resources.Where(r => r.Shared)) Put(r);
    }

    private static ResourceMapping Clone(ResourceMapping rm) =>
        JsonSerializer.Deserialize<ResourceMapping>(JsonSerializer.Serialize(rm, Profile.JsonOptions), Profile.JsonOptions)!;
}

public sealed class FicheMapping : TargetMapping
{
    /// <summary>Ignore les lignes dont cette colonne est vide (ex. le matricule). Vide = toutes les lignes non vides.</summary>
    public string? RequiredColumn { get; set; }
    public bool Enabled { get; set; } = true;
}

/// <summary>Configuration complète, enregistrée en .json.</summary>
/// <summary>Ordre des ressources dans le fichier généré (toujours avant les fiches qui les référencent).</summary>
public enum ResourceOrder
{
    /// <summary>Ordre de la liste de l'onglet Resources (▲▼), puis les entrées de l'annuaire ; lignes de la source dans l'ordre.</summary>
    ResourceList,
    /// <summary>Par type : contacts, puis organisations, puis personnes.</summary>
    ByType,
    /// <summary>Dans l'ordre où les fiches les utilisent.</summary>
    FirstUse
}

public sealed class Profile
{
    public int Version { get; set; } = 1;
    public string Name { get; set; } = "New configuration";
    public string? SchemasPath { get; set; }
    public string Lang { get; set; } = "fr";
    public List<SourceDefinition> Sources { get; set; } = new();
    public List<ResourceMapping> Resources { get; set; } = new();
    public List<FicheMapping> Fiches { get; set; } = new();
    /// <summary>Ordre des ressources dans le fichier généré.</summary>
    public ResourceOrder ResourceOrder { get; set; } = ResourceOrder.ResourceList;

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() }
    };

    public void Save(string path)
    {
        // On n'enregistre pas les zones « non utilisées » (sur une copie : l'interface garde ses objets)
        var copy = JsonSerializer.Deserialize<Profile>(JsonSerializer.Serialize(this, JsonOptions), JsonOptions)!;
        foreach (var m in copy.Resources.Cast<TargetMapping>().Concat(copy.Fiches))
            foreach (var k in m.Fields.Where(f => !f.Value.IsUsed).Select(f => f.Key).ToList())
                m.Fields.Remove(k);
        File.WriteAllText(path, JsonSerializer.Serialize(copy, JsonOptions));
    }

    public static Profile Load(string path) =>
        JsonSerializer.Deserialize<Profile>(File.ReadAllText(path), JsonOptions)
        ?? throw new InvalidDataException("Unreadable configuration");
}

// ===================== ValueConverter =====================

/// <summary>
/// Convertit une valeur texte de la source vers le type attendu par la zone :
/// montants "1.234,56 €", dates "31/12/2026" ou numéro de série Excel, codes à choix, NISS avec masque, téléphones…
/// </summary>
public static class ValueConverter
{
    private static readonly string[] DateFormats =
    {
        "yyyy-MM-dd", "dd/MM/yyyy", "d/M/yyyy", "dd-MM-yyyy", "d-M-yyyy", "dd.MM.yyyy", "d.M.yyyy",
        "yyyyMMdd", "yyyy/MM/dd", "dd/MM/yy", "d/M/yy", "yyyy-MM-ddTHH:mm:ss", "yyyy-MM-dd HH:mm:ss",
        "dd/MM/yyyy HH:mm:ss", "dd/MM/yyyy HH:mm", "d/M/yyyy H:mm"
    };

    public static string ApplyTransform(string value, TransformKind t)
    {
        var words = value.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return t switch
        {
            TransformKind.Upper => value.ToUpper(CultureInfo.CurrentCulture),
            TransformKind.Lower => value.ToLower(CultureInfo.CurrentCulture),
            TransformKind.DigitsOnly => new string(value.Where(char.IsDigit).ToArray()),
            TransformKind.FirstWord => words.FirstOrDefault() ?? "",
            TransformKind.AfterFirstWord => string.Join(' ', words.Skip(1)),
            TransformKind.LastWord => words.LastOrDefault() ?? "",
            TransformKind.BeforeLastWord => string.Join(' ', words.SkipLast(1)),
            // Valeur non numérique laissée telle quelle : la conversion la signalera
            TransformKind.Round2 => ParseNumber(value) is decimal d
                ? Math.Round(d, 2, MidpointRounding.AwayFromZero).ToString("0.00", CultureInfo.InvariantCulture)
                : value,
            _ => value
        };
    }

    /// <summary>"Oui=1; Non=0; *=0" (le joker * s'applique à toute autre valeur).</summary>
    public static Dictionary<string, string> ParseValueMap(string? text)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(text)) return map;
        foreach (var part in text.Split(new[] { ';', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = part.IndexOf('=');
            if (eq > 0) map[part[..eq].Trim()] = part[(eq + 1)..].Trim();
        }
        return map;
    }

    public static string ApplyValueMap(string value, Dictionary<string, string> map) =>
        map.Count == 0 ? value
        : map.TryGetValue(value.Trim(), out var v) ? v
        : map.TryGetValue("*", out var star) ? star
        : value;

    /// <summary>Résultat : un nœud JSON prêt à écrire, ou un message d'erreur.</summary>
    public static (JsonNode? Node, string? Error) Convert(string raw, TargetField f, string? dateFormat = null, Dictionary<string, string>? valueMap = null)
    {
        var v = raw.Trim();
        // Zone 0/1 reliée à la source mais vide sur cette ligne : 0 (non) par défaut
        if (v.Length == 0 && IsZeroOne(f)) v = "0";
        if (v.Length == 0) return (null, null);

        if (f.Type == "array")
        {
            var parts = f.Path is "fn" or "ln"
                ? new[] { v } // prénoms/noms : une seule valeur sauf séparateur explicite
                : v.Split(new[] { ',', ';', '|' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (f.Path is "fn" or "ln" && v.Contains('|')) parts = v.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

            var arr = new JsonArray();
            foreach (var p in parts)
            {
                var item = valueMap is null ? p : ApplyValueMap(p, valueMap);
                if (f.Choices.Count > 0)
                {
                    var c = MatchChoice(item, f.Choices);
                    if (c is null) return (null, $"\"{p}\" is not an allowed code ({ChoiceList(f)})");
                    item = c;
                }
                if (f.ItemType is "number" or "integer")
                {
                    if (ParseNumber(item) is not decimal d) return (null, $"\"{p}\" is not a number");
                    arr.Add(JsonValue.Create(d));
                }
                else arr.Add(JsonValue.Create(item));
            }
            return (arr, null);
        }

        if (valueMap != null) v = ApplyValueMap(v, valueMap);

        if (f.Choices.Count > 0 && f.Type == "string")
        {
            var c = MatchChoice(v, f.Choices);
            return c is null ? (null, $"\"{raw}\" is not an allowed code ({ChoiceList(f)})") : (JsonValue.Create(c), null);
        }

        switch (f.Type)
        {
            case "number":
            case "integer":
            {
                var percent = v.Contains('%');
                // Zone numérique 0/1 (minimum 0, maximum 1) : oui/non, Y/N acceptés
                if (f.Minimum == 0 && f.Maximum == 1 && ParseNumber(v) is null && YesNo(v) is bool yn) return (JsonValue.Create(yn ? 1 : 0), null);
                if (ParseNumber(v) is not decimal d) return (null, $"\"{raw}\" is not a number");
                if (percent && f.Unit == "percent") d /= 100m;
                if (f.MultipleOf is double m && m > 0)
                {
                    // Arrondi des imprécisions Excel (1234.5600000001) — pas des vraies décimales en trop
                    var step = (decimal)m;
                    var rounded = Math.Round(d / step) * step;
                    if (Math.Abs(rounded - d) < 0.000001m) d = rounded;
                }
                if (f.Type == "integer" && d != Math.Floor(d)) return (null, $"\"{raw}\" must be a whole number");
                return (JsonValue.Create(d), null);
            }
            case "boolean":
                return v.ToLowerInvariant() switch
                {
                    "1" or "oui" or "true" or "vrai" or "ja" or "x" or "y" or "yes" or "o" or "j" => (JsonValue.Create(true), null),
                    "0" or "non" or "false" or "faux" or "nee" or "n" or "no" => (JsonValue.Create(false), null),
                    _ => (null, $"\"{raw}\" is not yes/no")
                };
        }

        if (f.Format == "date")
        {
            var d = ParseDate(v, dateFormat);
            return d is null ? (null, $"\"{raw}\" is not a recognised date (e.g. 31/12/2026)") : (JsonValue.Create(d), null);
        }

        // Textes avec masque (NISS 00.00.00-000.00, BCE 0000.000.000) : on garde les chiffres
        if (f.Mask != null || f.Code is "ssin" or "cbein")
        {
            v = new string(v.Where(char.IsLetterOrDigit).ToArray());
            // BCE : « BE » retiré d'abord (forme TVA), puis 0 ajouté devant un ancien numéro à 9 chiffres
            if (f.Code == "cbein" && v.StartsWith("BE", StringComparison.OrdinalIgnoreCase)) v = v[2..];
            if (f.Code == "cbein" && v.Length == 9 && v.All(char.IsDigit)) v = "0" + v;
        }
        // Téléphones attendus au format international +32…
        else if (f.Pattern?.StartsWith("^\\+[0-9]") == true)
        {
            v = Regex.Replace(v, @"[\s./()-]", "");
            if (v.StartsWith("00")) v = "+" + v[2..];
            else if (v.StartsWith('0')) v = "+32" + v[1..];
        }
        // Pays : code INS à 3 chiffres, via la table « Country codes »
        else if (IsCountryField(f))
        {
            var ins = CountryTable.Current.Lookup(v);
            if (ins is null) return (null, $"unknown country \"{raw}\": add it in 🌍 Country codes");
            v = ins;
        }

        if (f.MaxLength is int max && v.Length > max)
            return (null, $"Text too long ({v.Length} characters, maximum {max})");
        return (JsonValue.Create(v), null);
    }

    public static decimal? ParseNumber(string s)
    {
        var v = Regex.Replace(s, @"[\s  €%]|EUR", "", RegexOptions.IgnoreCase);
        if (v.Length == 0) return null;
        var neg = v.StartsWith('(') && v.EndsWith(')');
        if (neg) v = v[1..^1];
        int lastDot = v.LastIndexOf('.'), lastComma = v.LastIndexOf(',');
        if (lastDot >= 0 && lastComma >= 0)
            v = lastComma > lastDot ? v.Replace(".", "").Replace(',', '.') : v.Replace(",", "");
        else if (lastComma >= 0)
            v = v.Count(c => c == ',') > 1 ? v.Replace(",", "") : v.Replace(',', '.');
        if (!decimal.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var d)) return null;
        return neg ? -d : d;
    }

    public static string? ParseDate(string v, string? format)
    {
        if (format is { Length: > 0 } &&
            DateTime.TryParseExact(v, format, CultureInfo.InvariantCulture, DateTimeStyles.None, out var custom))
            return custom.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (DateTime.TryParseExact(v, DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
            return d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        // Numéro de série Excel (cellule non formatée en date)
        if (double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var serial) && serial is > 1 and < 2958466)
            return new DateTime(1899, 12, 30).AddDays(Math.Floor(serial)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        return null;
    }

    /// <summary>Zone qui n'accepte que 0 ou 1 : choix 0/1, ou nombre entre 0 et 1 entier.</summary>
    public static bool IsZeroOne(TargetField f) =>
        (f.Choices.Count == 2 && f.Choices.Any(c => c.Value == "0") && f.Choices.Any(c => c.Value == "1"))
        || (f.Type == "integer" && f.Minimum == 0 && f.Maximum == 1);

    /// <summary>Oui/non dans les langues courantes et en abrégé (Y/N, O/J, X).</summary>
    public static bool? YesNo(string v) => Normalize(v) switch
    {
        "1" or "oui" or "o" or "ja" or "j" or "yes" or "y" or "x" or "vrai" or "true" => true,
        "0" or "non" or "nee" or "n" or "no" or "faux" or "false" => false,
        _ => null
    };

    private static string? MatchChoice(string v, IReadOnlyList<Choice> choices)
    {
        var exact = choices.FirstOrDefault(c => c.Value == v);
        if (exact != null) return exact.Value;
        var byTitle = choices.Where(c => Normalize(c.Title) == Normalize(v)).ToList();
        if (byTitle.Count == 1) return byTitle[0].Value;
        // "1" pour "01", "1.0" depuis Excel
        if (ParseNumber(v) is decimal n)
        {
            var num = choices.Where(c => decimal.TryParse(c.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var cv) && cv == n).ToList();
            if (num.Count == 1) return num[0].Value;
        }
        // oui / non vers les codes 1 / 0 quand c'est le sens du choix
        var norm = Normalize(v);
        if (norm is "oui" or "ja" or "yes" or "y" or "o" or "j" or "x" or "vrai" or "true" && choices.Any(c => c.Value == "1") && choices.Any(c => c.Value == "0")) return "1";
        if (norm is "non" or "nee" or "no" or "n" or "faux" or "false" && choices.Any(c => c.Value == "0")) return "0";
        return null;
    }

    private static string ChoiceList(TargetField f) =>
        string.Join(", ", f.Choices.Take(6).Select(c => c.Value)) + (f.Choices.Count > 6 ? ", …" : "");

    public static string Normalize(string s)
    {
        var d = s.Trim().ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder();
        foreach (var ch in d)
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark) sb.Append(ch);
        return Regex.Replace(sb.ToString(), @"[^a-z0-9]+", " ").Trim();
    }

    /// <summary>Zone qui attend un code pays INS à 3 chiffres (pays de l'adresse, nationalité…).</summary>
    public static bool IsCountryField(TargetField f)
    {
        if (f.Pattern != "^[0-9]{3}$") return false;
        if (f.Path.EndsWith(".l")) return true;
        var t = Normalize(f.Title + " " + f.Description);
        return t.Contains("pays") || t.Contains("land") || t.Contains("country") || t.Contains("nationalit");
    }
}

// ===================== AutoMapper =====================

/// <summary>Propose des correspondances colonne → zone d'après les en-têtes (FR / NL / EN).</summary>
public static class AutoMapper
{
    private static readonly Dictionary<string, string[]> Synonyms = new()
    {
        ["fn"] = new[] { "prenom", "prenoms", "first name", "firstname", "voornaam", "voornamen", "vorname" },
        ["ln"] = new[] { "nom", "nom de famille", "last name", "lastname", "achternaam", "familienaam", "naam", "nachname" },
        ["i.ssin"] = new[] { "niss", "inss", "ssin", "numero national", "n national", "registre national", "rijksregisternummer", "rijksregister", "insz", "numero de registre national" },
        ["i.cbein"] = new[] { "bce", "kbo", "cbe", "numero d entreprise", "n entreprise", "ondernemingsnummer", "tva", "btw", "vat", "numero tva" },
        ["i.tin"] = new[] { "tin", "nif", "numero fiscal etranger" },
        ["e"] = new[] { "email", "e mail", "mail", "courriel", "adresse email" },
        ["p.m"] = new[] { "gsm", "mobile", "portable", "telephone mobile" },
        ["p.l"] = new[] { "telephone", "tel", "telefoon", "phone" },
        ["bd"] = new[] { "date de naissance", "naissance", "geboortedatum", "birth date", "date naissance" },
        ["bp"] = new[] { "lieu de naissance", "geboorteplaats", "birth place" },
        ["a.s"] = new[] { "rue", "adresse", "straat", "street", "adres" },
        ["a.n"] = new[] { "numero", "n", "no", "huisnummer", "nr", "number" },
        ["a.b"] = new[] { "boite", "bte", "bus", "box" },
        ["a.p"] = new[] { "code postal", "cp", "postcode", "zip", "postal code" },
        ["a.c"] = new[] { "ville", "localite", "commune", "gemeente", "city", "woonplaats", "stad" },
        ["a.l"] = new[] { "pays", "land", "country", "code pays" },
        ["n.fr"] = new[] { "raison sociale", "denomination", "nom entreprise", "societe", "entreprise", "nom de la societe" },
        ["n.nl"] = new[] { "benaming", "bedrijfsnaam", "naam onderneming" },
        ["f"] = new[] { "forme juridique", "rechtsvorm" },
        ["l"] = new[] { "langue", "taal", "language" }
    };

    /// <summary>Retourne (chemin de zone → colonne) pour les zones encore non utilisées.</summary>
    public static Dictionary<string, string> Suggest(TargetSchema target, IReadOnlyList<string> columns, TargetMapping mapping)
    {
        var result = new Dictionary<string, string>();
        // On compare les en-têtes seuls (« C · Prénom » → « Prénom »)
        var normCols = columns.Select(c => (Col: c, N: ValueConverter.Normalize(LoadedSource.HeaderOf(c)))).ToList();
        var taken = new HashSet<string>(mapping.Fields.Values.Where(f => f.Mode == MappingMode.Column && f.Column != null).Select(f => f.Column!));

        foreach (var f in target.Fields.Where(f => !f.ReadOnly && !f.IsReference && !f.IsKey))
        {
            if (mapping.Fields.TryGetValue(f.Path, out var existing) && existing.IsUsed) continue;
            string? match = null;

            // 1. L'en-tête contient le code de zone : "2060", "2060 Rémunérations", "f10_2060"
            if (char.IsDigit(f.Code[0]))
                match = normCols.FirstOrDefault(c => !taken.Contains(c.Col) &&
                    System.Text.RegularExpressions.Regex.IsMatch(c.N, $@"(^|\D){f.Code}(\D|$)")).Col;

            // 2. Synonymes connus pour les ressources
            if (match is null && Synonyms.TryGetValue(f.Path, out var syn))
                match = normCols.FirstOrDefault(c => !taken.Contains(c.Col) && syn.Contains(c.N)).Col;

            // 3. Libellé identique (ex. colonne « Rémunérations »), seulement s'il n'est pas générique
            if (match is null && f.Title.Length > 6 && !f.Title.StartsWith("Montant", StringComparison.OrdinalIgnoreCase) && !f.Title.StartsWith("Total", StringComparison.OrdinalIgnoreCase))
            {
                var nt = ValueConverter.Normalize(f.Title);
                var sameTitle = target.Fields.Count(x => ValueConverter.Normalize(x.Title) == nt);
                if (sameTitle == 1) match = normCols.FirstOrDefault(c => !taken.Contains(c.Col) && c.N == nt).Col;
            }

            if (match != null) { result[f.Path] = match; taken.Add(match); }
        }
        return result;
    }

    public static int Apply(TargetSchema target, IReadOnlyList<string> columns, TargetMapping mapping)
    {
        var s = Suggest(target, columns, mapping);
        foreach (var (path, col) in s)
        {
            var f = mapping.Field(path);
            f.Mode = MappingMode.Column;
            f.Column = col;
        }
        return s.Count;
    }

    /// <summary>Fiche neuve : clé, débiteur, bénéficiaire et contact reliés aux ressources existantes.</summary>
    public static void InitFiche(FicheMapping fiche, TargetSchema target, IReadOnlyList<ResourceMapping> resources, SchemaCatalog catalog)
    {
        foreach (var f in target.Fields)
        {
            var fm = fiche.Field(f.Path);
            if (fm.IsUsed) continue;
            if (f.IsKey)
            {
                fm.Mode = MappingMode.Template;
                fm.Value = $"F{target.Title.Replace(".", "")}-{{#year}}-{{#row}}"; // l'année : une même clé ne peut pas changer d'année chez le SPF
            }
            else if (f.ZoneType == "contact")
                Link(fm, resources.FirstOrDefault(r => Kind(r, catalog) == LineKind.Contact));
            // Débiteur et bénéficiaire reliés même quand ils sont facultatifs (ex. b de la 281.10)
            else if (f.ZoneType == "entity" && (f.Required || f.Role is "debtor" or "beneficiary"))
            {
                var wantPerson = f.Role != "debtor" && f.Entities.Contains("person");
                var candidates = resources.Where(r => Matches(r, f, catalog)).ToList();
                var pick = f.Role == "debtor"
                    ? candidates.FirstOrDefault(r => r.Scope == ResourceScope.Fixed)
                    : candidates.FirstOrDefault(r => r.Scope == ResourceScope.PerRow && (!wantPerson || Kind(r, catalog) == LineKind.Person));
                Link(fm, pick ?? candidates.FirstOrDefault());
            }
        }
    }

    public static bool Matches(ResourceMapping r, TargetField f, SchemaCatalog catalog)
    {
        var k = Kind(r, catalog);
        if (f.ZoneType == "contact") return k == LineKind.Contact;
        if (f.Entities.Count == 0) return k is LineKind.Person or LineKind.Organisation;
        return (k == LineKind.Person && f.Entities.Contains("person")) || (k == LineKind.Organisation && f.Entities.Contains("organisation"));
    }

    private static LineKind Kind(ResourceMapping r, SchemaCatalog c) => c.Find(r.S)?.Kind ?? LineKind.Unknown;

    private static void Link(FieldMapping fm, ResourceMapping? r)
    {
        if (r is null) return;
        fm.Mode = MappingMode.Resource;
        fm.ResourceId = r.Id;
    }

    /// <summary>Profil de départ : un contact et un débiteur fixes, des bénéficiaires lus ligne par ligne.</summary>
    public static Profile NewProfile(SchemaCatalog catalog)
    {
        var p = new Profile { Lang = catalog.Lang, SchemasPath = catalog.SourcePath };
        string S(LineKind k) => catalog.Resources.First(r => r.Kind == k).S;

        var contact = new ResourceMapping { Name = "Contact", S = S(LineKind.Contact), Scope = ResourceScope.Fixed };
        contact.Field("k").Mode = MappingMode.Constant; contact.Field("k").Value = "CONTACT-1";
        contact.Field("l").Mode = MappingMode.Constant; contact.Field("l").Value = catalog.Lang;

        var debtor = new ResourceMapping { Name = "Debtor", S = S(LineKind.Organisation), Scope = ResourceScope.Fixed };
        debtor.Field("k").Mode = MappingMode.Constant; debtor.Field("k").Value = "DEBTOR-1";
        debtor.Field("a.l").Mode = MappingMode.Constant; debtor.Field("a.l").Value = "150";

        var beneficiaries = new ResourceMapping { Name = "Beneficiaries", S = S(LineKind.Person), Scope = ResourceScope.PerRow };
        beneficiaries.Field("k").Mode = MappingMode.Template; beneficiaries.Field("k").Value = "PERS-{#row}";
        beneficiaries.Field("a.l").Mode = MappingMode.Constant; beneficiaries.Field("a.l").Value = "150"; // Belgique (à remplacer par une colonne si besoin)

        p.Resources.AddRange(new[] { contact, debtor, beneficiaries });
        return p;
    }
}

// ===================== Generator =====================

public sealed class GeneratedLine
{
    public int Index { get; set; }                 // n° de ligne dans le .jsonl (1-based)
    public JsonObject Json { get; init; } = new();
    public LineKind Kind { get; init; }
    public string Title { get; init; } = "";
    public string? Key => Json["k"]?.ToString();
    public string Origin { get; init; } = "";      // "paie.xlsx, ligne 14" ou "valeurs fixes"
    public Guid MappingId { get; init; }
    public List<string> Errors { get; } = new();
    public List<string> Warnings { get; } = new();

    public bool HasErrors => Errors.Count > 0;
    public string Compact => Json.ToJsonString(Generator.CompactJson);
    public string Pretty => Json.ToJsonString(Generator.PrettyJson);
}

public sealed class GenerationResult
{
    /// <summary>Données personnelles remplacées par des valeurs fictives : fichier de test, à ne pas envoyer au SPF.</summary>
    public bool Anonymized { get; set; }

    public List<GeneratedLine> Lines { get; } = new();
    public List<string> Errors { get; } = new();
    public List<string> Warnings { get; } = new();

    public int FicheCount => Lines.Count(l => l.Kind == LineKind.Fiche);
    public int ErrorLineCount => Lines.Count(l => l.HasErrors);
    public bool HasStructuralErrors => Errors.Count > 0 || Lines.Any(l => l.HasErrors);

    public string Verdict
    {
        get
        {
            if (Errors.Count > 0) return "Incomplete configuration: " + Errors[0];
            var faultyRes = Lines.Count(l => l.Kind != LineKind.Fiche && l.HasErrors);
            var faultyFiches = Lines.Count(l => l.Kind == LineKind.Fiche && l.HasErrors);
            if (faultyRes > 0) return $"{faultyRes} resource(s) with errors: the SPF would reject the submission.";
            if (faultyFiches > 0) return $"{faultyFiches} of {FicheCount} fiche(s) with errors: fix them before submitting.";
            return Lines.Count == 0 ? "Nothing to generate." : $"OK — {FicheCount} fiche(s) ready to submit.";
        }
    }

    public string ToJsonl() => string.Join("\n", Lines.Select(l => l.Compact)) + (Lines.Count > 0 ? "\n" : "");

    public void Save(string path) => File.WriteAllText(path, ToJsonl(), new UTF8Encoding(false));

    /// <summary>
    /// Découpe l'envoi (la taille des envois sera limitée par le SPF) :
    /// - separateResources : un fichier de ressources (préambule), puis les fiches ;
    /// - maxFiches : au plus N fiches par fichier. Sans séparation, chaque fichier reprend
    ///   les ressources dont ses fiches ont besoin, pour être complet à lui seul.
    /// Retourne (suffixe, lignes) ; un seul élément avec un suffixe vide si rien n'est découpé.
    /// </summary>
    /// <summary>
    /// Seulement les <paramref name="count"/> premières fiches et les ressources qu'elles référencent (dans l'ordre d'origine) :
    /// pour un envoi de test. Le résultat garde les messages, mais n'est pas revalidé.
    /// </summary>
    /// <summary>
    /// Seulement les fiches sans erreur dont toutes les ressources référencées sont sans erreur, avec ces ressources.
    /// <paramref name="skipped"/> : fiches écartées et la raison (pour le rapport).
    /// </summary>
    public GenerationResult OnlyValid(out List<(GeneratedLine Fiche, string Reason)> skipped)
    {
        skipped = new();
        var resources = Lines.Where(l => l.Kind != LineKind.Fiche).ToList();
        var byKey = resources.Where(r => r.Key != null).GroupBy(r => r.Key!).ToDictionary(g => g.Key, g => g.First());
        var kept = new List<GeneratedLine>();
        var needed = new HashSet<GeneratedLine>();
        foreach (var f in Lines.Where(l => l.Kind == LineKind.Fiche))
        {
            var refs = StringValues(f.Json).Where(byKey.ContainsKey).Select(k => byKey[k]).Distinct().ToList();
            var badRef = refs.FirstOrDefault(r => r.HasErrors);
            if (f.HasErrors) skipped.Add((f, f.Errors[0]));
            else if (badRef != null) skipped.Add((f, $"{badRef.Title} \"{badRef.Key}\": {badRef.Errors[0]}"));
            else { kept.Add(f); foreach (var r in refs) needed.Add(r); }
        }
        if (skipped.Count == 0) return this;
        var valid = new GenerationResult { Anonymized = Anonymized };
        valid.Lines.AddRange(Lines.Where(l => needed.Contains(l) || kept.Contains(l)));
        valid.Errors.AddRange(Errors);
        valid.Warnings.AddRange(Warnings);
        valid.Warnings.Add($"{skipped.Count} fiche(s) with errors left out of the export (see the -skipped.txt report)");
        return valid;
    }

    /// <summary>Déclarants (zone « d » des fiches) : clé, nom lisible, nombre de fiches.</summary>
    public List<(string Key, string Name, int Fiches)> Declarants()
    {
        var byKey = Lines.Where(l => l.Kind != LineKind.Fiche && l.Key != null).GroupBy(l => l.Key!).ToDictionary(g => g.Key, g => g.First());
        return Lines.Where(l => l.Kind == LineKind.Fiche && l.Json["d"] is JsonValue)
            .GroupBy(l => l.Json["d"]!.ToString())
            .Select(g => (g.Key, byKey.TryGetValue(g.Key, out var r) ? DisplayName(r.Json) ?? g.Key : g.Key, g.Count()))
            .ToList();
    }

    private static string? DisplayName(JsonObject o)
    {
        static string? Txt(JsonNode? n) => n is JsonArray a ? string.Join(" ", a.Select(x => x?.ToString())) : n?.ToString();
        if (o["n"] is JsonObject names) return names.Select(kv => kv.Value?.ToString()).FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
        var person = $"{Txt(o["fn"])} {Txt(o["ln"])}".Trim();
        return person.Length > 0 ? person : null;
    }

    /// <summary>
    /// Seulement les fiches d'un déclarant (zone « d » = <paramref name="declarantKey"/>) et les ressources qu'elles
    /// référencent : un envoi au SPF ne contient qu'un déclarant.
    /// </summary>
    public GenerationResult OnlyDeclarant(string declarantKey) => OnlyDeclarant(new HashSet<string> { declarantKey }, declarantKey);

    /// <summary>Déclarant donné par la ressource qui l'a produit (toutes ses clés, ex. ressource par ligne).</summary>
    public GenerationResult OnlyDeclarantResource(Guid resourceId, string name) =>
        OnlyDeclarant(Lines.Where(l => l.Kind != LineKind.Fiche && l.MappingId == resourceId && l.Key != null).Select(l => l.Key!).ToHashSet(), name);

    public GenerationResult OnlyDeclarant(HashSet<string> declarantKeys, string label)
    {
        var fiches = Lines.Where(l => l.Kind == LineKind.Fiche).ToList();
        var kept = fiches.Where(f => f.Json["d"]?.ToString() is string d && declarantKeys.Contains(d)).ToHashSet();
        if (kept.Count == fiches.Count) return this;
        var resources = Lines.Where(l => l.Kind != LineKind.Fiche).ToList();
        var byKey = resources.Where(r => r.Key != null).GroupBy(r => r.Key!).ToDictionary(g => g.Key, g => g.First());
        var needed = new HashSet<GeneratedLine>();
        foreach (var f in kept)
            foreach (var v in StringValues(f.Json))
                if (byKey.TryGetValue(v, out var r)) needed.Add(r);
        var only = new GenerationResult { Anonymized = Anonymized };
        only.Lines.AddRange(Lines.Where(l => kept.Contains(l) || needed.Contains(l)));
        only.Errors.AddRange(Errors);
        only.Warnings.AddRange(Warnings);
        only.Warnings.Add($"Export limited to declarant \"{label}\": {kept.Count} of {fiches.Count} fiches");
        return only;
    }

    public GenerationResult Limit(int count)
    {
        var fiches = Lines.Where(l => l.Kind == LineKind.Fiche).ToList();
        if (count <= 0 || fiches.Count <= count) return this;
        var kept = fiches.Take(count).ToHashSet();
        var resources = Lines.Where(l => l.Kind != LineKind.Fiche).ToList();
        var byKey = resources.Where(r => r.Key != null).GroupBy(r => r.Key!).ToDictionary(g => g.Key, g => g.First());
        var needed = new HashSet<GeneratedLine>();
        foreach (var f in kept)
            foreach (var v in StringValues(f.Json))
                if (byKey.TryGetValue(v, out var r)) needed.Add(r);
        var limited = new GenerationResult { Anonymized = Anonymized };
        limited.Lines.AddRange(Lines.Where(l => kept.Contains(l) || needed.Contains(l)));
        limited.Errors.AddRange(Errors);
        limited.Warnings.AddRange(Warnings);
        limited.Warnings.Add($"Export limited to the first {count} of {fiches.Count} fiches (and the resources they use)");
        return limited;
    }

    public List<(string Suffix, List<GeneratedLine> Lines)> Split(bool separateResources, int? maxFiches)
    {
        var resources = Lines.Where(l => l.Kind != LineKind.Fiche).ToList();
        var fiches = Lines.Where(l => l.Kind == LineKind.Fiche).ToList();
        var size = maxFiches is int m && m > 0 ? m : int.MaxValue;
        var chunks = fiches.Count == 0 ? new List<List<GeneratedLine>>()
            : fiches.Select((f, i) => (f, i)).GroupBy(x => x.i / size).Select(g => g.Select(x => x.f).ToList()).ToList();

        var parts = new List<(string, List<GeneratedLine>)>();
        if (separateResources)
        {
            if (resources.Count > 0) parts.Add(("-1-resources", resources));
            for (var i = 0; i < chunks.Count; i++)
                parts.Add((chunks.Count == 1 ? "-2-fiches" : $"-2-fiches-part{i + 1}", chunks[i]));
            return parts;
        }
        if (chunks.Count <= 1) return new() { ("", Lines.ToList()) };

        // Chaque partie : ressources référencées par ses fiches (dans l'ordre d'origine) + ses fiches
        var byKey = resources.Where(r => r.Key != null).GroupBy(r => r.Key!).ToDictionary(g => g.Key, g => g.First());
        for (var i = 0; i < chunks.Count; i++)
        {
            var needed = new HashSet<GeneratedLine>();
            foreach (var f in chunks[i])
                foreach (var v in StringValues(f.Json))
                    if (byKey.TryGetValue(v, out var r)) needed.Add(r);
            parts.Add(($"-part{i + 1}", resources.Where(needed.Contains).Concat(chunks[i]).ToList()));
        }
        return parts;
    }

    /// <summary>
    /// Écrit l'envoi, découpé ou non. Retourne les fichiers créés.
    /// En cas d'annulation, les fichiers déjà écrits sont supprimés (pas d'envoi à moitié écrit).
    /// </summary>
    public List<string> Save(string path, bool separateResources, int? maxFiches, ProgressReporter? progress = null)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(path))!;
        var name = Path.GetFileNameWithoutExtension(path);
        var ext = Path.GetExtension(path) is { Length: > 0 } e ? e : ".jsonl";
        var parts = Split(separateResources, maxFiches);
        var written = new List<string>();
        progress?.Phase("Writing the file", 0, 1, parts.Sum(p => p.Lines.Count));
        var done = 0;
        try
        {
            foreach (var (suffix, lines) in parts)
            {
                var file = Path.Combine(dir, name + suffix + ext);
                written.Add(file);
                using var w = new StreamWriter(file, false, new UTF8Encoding(false)) { NewLine = "\n" };
                foreach (var l in lines)
                {
                    w.Write(l.Compact);
                    w.Write('\n');
                    progress?.Tick(++done);
                }
            }
        }
        catch (OperationCanceledException)
        {
            foreach (var f in written) try { File.Delete(f); } catch (IOException) { }
            throw;
        }
        return written;
    }

    private static IEnumerable<string> StringValues(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject o: foreach (var (_, v) in o) foreach (var s in StringValues(v)) yield return s; break;
            case JsonArray a: foreach (var v in a) foreach (var s in StringValues(v)) yield return s; break;
            case JsonValue v when v.TryGetValue<string>(out var str): yield return str; break;
        }
    }
}

/// <summary>Contexte d'évaluation : une ligne d'une source (ou aucune pour les valeurs fixes).</summary>
public sealed record RowContext(LoadedSource? Source, int? Row, int Sequence)
{
    public string Describe() => Source is null ? "fixed values"
        : Row is int r ? $"{Path.GetFileName(Source.Definition.Path)}, row {LoadedSource.DisplayRow(r)}"
        : Path.GetFileName(Source.Definition.Path);
}

public sealed class Generator
{
    public static readonly JsonSerializerOptions CompactJson = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    public static readonly JsonSerializerOptions PrettyJson = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, WriteIndented = true };

    private readonly Profile _profile;
    private readonly SchemaCatalog _catalog;
    private readonly IReadOnlyDictionary<Guid, LoadedSource> _sources;

    public Generator(Profile profile, SchemaCatalog catalog, IReadOnlyDictionary<Guid, LoadedSource> sources)
    {
        _profile = profile;
        _catalog = catalog;
        _sources = sources;
    }

    // ---------- Évaluation d'une zone ----------

    /// <summary>Valeur texte brute d'une zone (avant conversion de type).</summary>
    public string? EvaluateRaw(FieldMapping fm, RowContext ctx, out string? error)
    {
        error = null;
        string? v;
        switch (fm.Mode)
        {
            case MappingMode.Column:
                if (ctx.Source is null) { error = "no source selected"; return null; }
                if (ctx.Row is null) { error = "no source row (the source is empty or not chosen)"; return null; }
                if (string.IsNullOrEmpty(fm.Column)) { error = "no column selected"; return null; }
                if (!ctx.Source.HasColumn(fm.Column)) { error = $"column \"{fm.Column}\" not found in the source"; return null; }
                v = ctx.Source.Value(ctx.Row.Value, fm.Column);
                break;
            case MappingMode.Constant:
                v = fm.Value;
                break;
            case MappingMode.Cell:
                if (ctx.Source is null) { error = "no source selected to read the cell from"; return null; }
                if (string.IsNullOrWhiteSpace(fm.Value)) { error = "empty cell address (e.g. B4, C* or Sheet1!B4)"; return null; }
                v = ReadCell(fm.Value, ctx, out error);
                if (error != null) return null;
                break;
            case MappingMode.Template:
                v = ApplyTemplate(fm.Value ?? "", ctx, out error);
                if (error != null) return null;
                if (v.Length == 0) v = null; // modèle sans aucune valeur : zone absente
                break;
            default:
                return null;
        }
        if (v is null) return null;
        v = ValueConverter.ApplyTransform(v, fm.Transform);
        if (!string.IsNullOrEmpty(fm.RegexFind) && (!fm.RegexOnlyWhenAnonymized || Anonymizer != null))
        {
            v = ApplyRegex(v, fm.RegexFind, fm.RegexReplace, fm.RegexMode, out error);
            if (error != null) return null;
        }
        return v;
    }

    private readonly Dictionary<string, Regex?> _regexes = new(StringComparer.Ordinal);

    /// <summary>Rechercher / remplacer par expression régulière (délai max : la regex ne peut pas bloquer la génération).</summary>
    private string? ApplyRegex(string value, string pattern, string? replacement, RegexMode mode, out string? error)
    {
        error = null;
        if (!_regexes.TryGetValue(pattern, out var rx))
        {
            try { rx = new Regex(pattern, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(250)); }
            catch (ArgumentException ex) { rx = null; error = $"invalid regex: {ex.Message}"; }
            _regexes[pattern] = rx;
        }
        if (rx is null) { error ??= "invalid regex"; return null; }
        try
        {
            if (mode == RegexMode.Extract)
            {
                var m = rx.Match(value);
                if (!m.Success) return null; // rien trouvé : zone vide (non envoyée)
                var extracted = !string.IsNullOrEmpty(replacement) ? m.Result(replacement)
                              : m.Groups.Count > 1 ? m.Groups[1].Value : m.Value;
                return string.IsNullOrWhiteSpace(extracted) ? null : extracted.Trim();
            }
            return rx.Replace(value, replacement ?? "").Trim();
        }
        catch (RegexMatchTimeoutException) { error = "the regex takes too long on this value: simplify it"; return null; }
    }

    /// <summary>Anonymisation active : données personnelles remplacées par des valeurs fictives (null = désactivée).</summary>
    public Anonymizer? Anonymizer { get; set; }
    /// <summary>
    /// Organisation choisie à l'export : elle remplace, dans toutes les fiches, chaque zone que le mapping relie à une
    /// ressource Organisation (en pratique le déclarant « d ») — le fichier ne contient alors qu'une organisation.
    /// null = le mapping.
    /// </summary>
    public Guid? BeneficiaryOverride { get; set; }

    /// <summary>Annuaire (🏢 Directory = bibliothèque partagée) pour le mode « Directory (per row) ».</summary>
    public IReadOnlyList<ResourceMapping> Directory { get; set; } = Array.Empty<ResourceMapping>();

    /// <summary>
    /// Entrée de l'annuaire désignée par la ligne : valeur de la colonne (après transformation et regex) comparée,
    /// sans tenir compte des majuscules ni des espaces, aux codes, puis au titre, puis au n° BCE / national (chiffres seuls).
    /// Seules les entrées du bon type pour la zone (organisation, personne, contact) sont candidates.
    /// </summary>
    public ResourceMapping? LookupEntry(FieldMapping fm, TargetField field, RowContext ctx, out string? error)
    {
        error = null;
        var probe = new FieldMapping
        {
            Mode = MappingMode.Column, Column = fm.Column, Transform = fm.Transform,
            RegexFind = fm.RegexFind, RegexReplace = fm.RegexReplace, RegexOnlyWhenAnonymized = fm.RegexOnlyWhenAnonymized
        };
        if (string.IsNullOrEmpty(fm.Column)) { error = "choose the column that contains the company / contact code"; return null; }
        var code = EvaluateRaw(probe, ctx, out error)?.Trim();
        if (error != null) return null;
        if (string.IsNullOrEmpty(code)) { error = $"no code in column \"{fm.Column}\" for this row"; return null; }

        var candidates = Directory.Where(r => AutoMapper.Matches(r, field, _catalog)).ToList();
        static string Norm(string v) => string.Join(" ", v.Split(' ', StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant();
        var wanted = Norm(code);
        var digits = new string(code.Where(char.IsAsciiDigit).ToArray());

        List<ResourceMapping> Find(Func<ResourceMapping, bool> test) => candidates.Where(test).ToList();
        var found = Find(r => (r.Codes ?? "").Split(';').Select(c => Norm(c)).Contains(wanted));
        if (found.Count == 0) found = Find(r => Norm(r.Name) == wanted);
        if (found.Count == 0 && digits.Length >= 9)
            found = Find(r => new[] { "i.cbein", "i.ssin" }.Any(p => r.Fields.TryGetValue(p, out var f) && f.Mode == MappingMode.Constant
                                                                     && new string((f.Value ?? "").Where(char.IsAsciiDigit).ToArray()) == digits));
        if (found.Count == 1) return found[0];
        error = found.Count == 0
            ? $"\"{code}\" is not in the 🏢 Directory (add it, or add this code to the right entry)"
            : $"\"{code}\" matches several Directory entries ({string.Join(", ", found.Select(f => f.Name))}): make the codes unique";
        return null;
    }

    /// <summary>
    /// Lit une cellule : « B4 » (fixe), « Feuil2!B4 », ou « C* » = colonne C de la ligne en cours
    /// (C5 pour la ligne 5, C6 pour la ligne 6…), aussi vers une autre feuille : « Feuil2!C* ».
    /// </summary>
    private static string? ReadCell(string address, RowContext ctx, out string? error)
    {
        error = null;
        var a = address.Trim();
        if (a.EndsWith('*'))
        {
            if (ctx.Row is not int row) { error = $"\"{a}\" follows the current row: use it in the fiche or in a \"per row\" resource, or give a fixed cell such as B4"; return null; }
            a = a[..^1] + LoadedSource.DisplayRow(row);
        }
        try { return ctx.Source!.Cell(a); }
        catch (Exception ex) when (ex is FormatException or KeyNotFoundException) { error = ex.Message; return null; }
    }

    /// <summary>Année de revenus de l'envoi : valeur de {#year} dans les modèles (ex. clés de fiches).</summary>
    public int? IncomeYear { get; set; }

    // ---------- Conditions d'activation d'une zone ----------

    private static readonly Regex ConditionClause = new(
        @"^\s*(?<l>(?:\{[^{}]+\}|\[[^\[\]]+\]|[^\s=!<>+*/()-]+|\d+(?:[.,]\d+)?)(?:\s*[-+*/]\s*(?:\{[^{}]+\}|\[[^\[\]]+\]|[^\s=!<>+*/()-]+|\d+(?:[.,]\d+)?))*)\s*(?:(?<op>!=|<>|>=|<=|=|>|<|\bnot\s+contains\b|\bcontains\b|\bstarts\s+with\b)\s*(?<r>.*?)|(?<op>\bis\s+not\s+empty\b|\bis\s+empty\b|\bnot\s+empty\b|\bempty\b))\s*$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>
    /// Vrai si la zone doit être produite. Syntaxe : <c>gauche opérateur valeur</c>, reliées par <c>and</c> / <c>or</c>
    /// (and prioritaire). Gauche : <c>{colonne}</c> ou <c>{C*}</c> (valeur de la source), <c>[2032]</c> (valeur produite
    /// pour une autre zone de la même fiche/ressource). Opérateurs : = != &gt; &lt; &gt;= &lt;= contains, not contains,
    /// starts with, empty, not empty. Valeurs comparées en nombres si possible, sinon en texte sans casse ; plusieurs
    /// valeurs possibles séparées par | (« {H} = Y|O|1 »).
    /// </summary>
    public bool ConditionHolds(FieldMapping fm, TargetMapping m, RowContext ctx, out string? error)
    {
        error = null;
        var cond = fm.Condition?.Trim();
        if (string.IsNullOrEmpty(cond)) return true;
        var ors = Regex.Split(cond, @"\s+(?:or|ou|\|\|)\s+", RegexOptions.IgnoreCase);
        foreach (var or in ors)
        {
            var all = true;
            foreach (var clause in Regex.Split(or, @"\s+(?:and|et|&&)\s+", RegexOptions.IgnoreCase))
            {
                var mt = ConditionClause.Match(clause);
                if (!mt.Success) { error = $"cannot read \"{clause.Trim()}\" (e.g. [2032] = 1, {{H}} = Y, {{Status}} empty)"; return false; }
                var left = ConditionExpression(mt.Groups["l"].Value.Trim(), m, ctx, out var e);
                if (e != null) { error = e; return false; }
                if (!Compare(left, Regex.Replace(mt.Groups["op"].Value.Trim().ToLowerInvariant(), @"\s+", " "), mt.Groups["r"].Value.Trim().Trim('"', '\''))) { all = false; break; }
            }
            if (all) return true;
        }
        return false;
    }

    private static readonly Regex ExprToken = new(@"\{[^{}]+\}|\[[^\[\]]+\]|[-+*/]|[^\s+*/-]+", RegexOptions.Compiled);

    /// <summary>
    /// Opérande seul, ou calcul : « [2060] + [2061] + [2065] », « {Brut} * 2 + [2065] » (* et / avant + et −).
    /// Une valeur vide ou absente compte pour 0 dans un calcul.
    /// </summary>
    private string ConditionExpression(string expr, TargetMapping m, RowContext ctx, out string? error)
    {
        error = null;
        var tokens = ExprToken.Matches(expr).Select(x => x.Value).ToList();
        if (tokens.Count <= 1) return ConditionValue(expr, m, ctx, out error);
        decimal Operand(string t, out string? err)
        {
            err = null;
            if (ValueConverter.ParseNumber(t) is decimal lit && !t.StartsWith('{') && !t.StartsWith('[') && t.All(c => char.IsDigit(c) || c is '.' or ',')) return lit;
            var v = ConditionValue(t, m, ctx, out err);
            if (string.IsNullOrWhiteSpace(v)) return 0m;
            if (ValueConverter.ParseNumber(v) is decimal d) return d;
            err = $"\"{t}\" = \"{v}\" is not a number";
            return 0m;
        }
        // Termes (* /), puis somme (+ −)
        decimal total = 0m, term = 0m; var addSign = 1; var mulOp = '\0'; var expectOperand = true;
        foreach (var t in tokens)
        {
            if (!expectOperand && t is "+" or "-") { total += addSign * term; addSign = t == "+" ? 1 : -1; mulOp = '\0'; expectOperand = true; continue; }
            if (!expectOperand && t is "*" or "/") { mulOp = t[0]; expectOperand = true; continue; }
            if (!expectOperand) { error = $"operator expected before \"{t}\""; return ""; }
            var v = Operand(t, out var err);
            if (err != null) { error = err; return ""; }
            term = mulOp switch { '*' => term * v, '/' => v == 0 ? 0 : term / v, _ => v };
            expectOperand = false;
        }
        if (expectOperand) { error = "the calculation ends with an operator"; return ""; }
        total += addSign * term;
        return total.ToString(CultureInfo.InvariantCulture);
    }

    private string ConditionValue(string token, TargetMapping m, RowContext ctx, out string? error)
    {
        error = null;
        if (token.StartsWith('{')) return ApplyTemplate(token, ctx, out error);
        var code = token.Trim('[', ']');
        var ts = _catalog.Find(m.S);
        var field = ts?.Fields.FirstOrDefault(f => f.Path == code) ?? ts?.Fields.FirstOrDefault(f => f.Code == code);
        if (field is null)
        {
            // Pas une zone : nom ou lettre de colonne écrit sans accolades
            if (!token.StartsWith('[') && ctx.Source?.HasColumn(code) == true) return ApplyTemplate("{" + code + "}", ctx, out error);
            error = $"zone or column \"{code}\" not found";
            return "";
        }
        if (!m.Fields.TryGetValue(field.Path, out var other) || !other.IsUsed || other.Mode is MappingMode.Resource or MappingMode.Lookup) return "";
        var copy = new FieldMapping
        {
            Mode = other.Mode, Column = other.Column, Value = other.Value, Transform = other.Transform, ValueMap = other.ValueMap, DateFormat = other.DateFormat,
            RegexFind = other.RegexFind, RegexReplace = other.RegexReplace, RegexMode = other.RegexMode, RegexOnlyWhenAnonymized = other.RegexOnlyWhenAnonymized
        };
        var (node, err) = Evaluate(copy, field, ctx); // sans anonymisation : on compare aux vraies valeurs
        return err is null && node is not null ? (node is JsonValue v && v.TryGetValue<string>(out var str) ? str : node.ToJsonString()) : "";
    }

    private static bool Compare(string left, string op, string right)
    {
        static decimal? Num(string x) => ValueConverter.ParseNumber(x);
        bool Eq(string r) => Num(left) is decimal a && Num(r) is decimal b ? a == b : string.Equals(left.Trim(), r.Trim(), StringComparison.OrdinalIgnoreCase);
        int? Cmp() => Num(left) is decimal a && Num(right) is decimal b ? a.CompareTo(b)
            : left.Length > 0 && right.Length > 0 ? string.Compare(left.Trim(), right.Trim(), StringComparison.OrdinalIgnoreCase) : null;
        var options = right.Split('|');
        return op switch
        {
            "=" => options.Any(Eq),
            "!=" or "<>" => !options.Any(Eq),
            ">" => Cmp() > 0, "<" => Cmp() < 0, ">=" => Cmp() >= 0, "<=" => Cmp() <= 0,
            "contains" => options.Any(o => left.Contains(o, StringComparison.OrdinalIgnoreCase)),
            "not contains" => !options.Any(o => left.Contains(o, StringComparison.OrdinalIgnoreCase)),
            "starts with" => options.Any(o => left.StartsWith(o, StringComparison.OrdinalIgnoreCase)),
            "empty" or "is empty" => string.IsNullOrWhiteSpace(left),
            "not empty" or "is not empty" => !string.IsNullOrWhiteSpace(left),
            _ => false
        };
    }

    private string ApplyTemplate(string template, RowContext ctx, out string? error)
    {
        string? err = null;
        int fields = 0, filled = 0; // colonnes/cellules du modèle, et celles qui ont une valeur
        var result = Regex.Replace(template, @"\{([^{}]+)\}", m =>
        {
            var name = m.Groups[1].Value.Trim();
            var v = Resolve(name);
            if (!name.StartsWith('#')) { fields++; if (!string.IsNullOrWhiteSpace(v)) filled++; }
            return v;
        });
        error = err;
        // Toutes les colonnes du modèle sont vides (« BE{H} » sans numéro) : pas de valeur, plutôt qu'un « BE » seul
        if (fields > 0 && filled == 0) return "";
        return result.Trim();

        string Resolve(string name)
        {
            switch (name.ToLowerInvariant())
            {
                case "#ligne": case "#row": return ctx.Row is int r ? LoadedSource.DisplayRow(r).ToString() : "";
                case "#n": return ctx.Sequence.ToString();
                case "#year": case "#annee": case "#année": return (IncomeYear ?? DateTime.Today.Year).ToString(); // année de revenus
            }
            if (ctx.Source is null || ctx.Row is null) { err ??= $"{{{name}}}: no source row"; return ""; }
            // {C*} : cellule de la colonne C sur la ligne en cours (aussi {Feuil2!C*})
            if (name.EndsWith('*')) { var cell = ReadCell(name, ctx, out var cellErr); err ??= cellErr; return cell ?? ""; }
            if (!ctx.Source.HasColumn(name)) { err ??= $"column \"{name}\" not found"; return ""; }
            return ctx.Source.Value(ctx.Row.Value, name) ?? "";
        }
    }

    /// <summary>
    /// Valeur finale d'une zone, telle qu'elle sera écrite dans le JSON.
    /// <paramref name="kind"/> : type de ligne, pour l'anonymisation des données personnelles (personne, contact).
    /// </summary>
    /// <param name="owner">Ressource (ou fiche) qui produit la ligne : règles d'anonymisation propres à cette ressource.</param>
    public (JsonNode? Node, string? Error) Evaluate(FieldMapping fm, TargetField field, RowContext ctx, LineKind? kind = null, Guid? owner = null)
    {
        if (fm.Mode is MappingMode.Resource or MappingMode.Lookup) return (null, null);
        var raw = EvaluateRaw(fm, ctx, out var error);
        if (error != null) return (null, error);
        // Zone 0/1 reliée (colonne, cellule, modèle) mais cellule vide : 0 par défaut
        if (raw is null && fm.Mode is MappingMode.Column or MappingMode.Cell or MappingMode.Template && ValueConverter.IsZeroOne(field)) raw = "";
        if (raw is null) return (null, null);
        var map = ValueConverter.ParseValueMap(fm.ValueMap);
        var (node, err) = ValueConverter.Convert(raw, field, fm.DateFormat, map.Count > 0 ? map : null);
        if (err is null && node != null && Anonymizer != null && kind is LineKind k && !field.IsReference) node = Anonymizer.Field(k, field.Path, node, owner);
        return (node, err);
    }

    // ---------- Génération complète ----------

    /// <summary>
    /// Produit toutes les lignes (ressources puis fiches) et les valide.
    /// <paramref name="progress"/> : avancement et annulation (OperationCanceledException).
    /// </summary>
    public GenerationResult Generate(ProgressReporter? progress = null)
    {
        var result = new GenerationResult();
        var fixedLines = new Dictionary<Guid, GeneratedLine>();
        var perRow = new Dictionary<string, (GeneratedLine Line, Guid Mapping)>(StringComparer.Ordinal);
        var resourceLines = new List<GeneratedLine>();
        var ficheLines = new List<GeneratedLine>();
        var usedResources = new HashSet<Guid>();
        var directoryLines = new Dictionary<Guid, GeneratedLine>();
        // Pour l'ordre des ressources : groupe (position dans la liste Resources / l'annuaire) et ordre d'apparition
        var order = new Dictionary<GeneratedLine, (int Group, int Seq)>();
        int GroupOf(ResourceMapping rm) => _profile.Resources.IndexOf(rm);
        void Track(GeneratedLine l, int group) => order[l] = (group, order.Count);

        var fiches = _profile.Fiches.Where(f => f.Enabled).ToList();
        IncomeYear ??= fiches.Select(f => TargetSchema.YearOf(f.S)).FirstOrDefault(y => y != null);
        if (fiches.Count == 0) result.Errors.Add("no fiche configured (Mapping tab)");

        var totalRows = fiches.Sum(f => f.SourceId is Guid g && _sources.TryGetValue(g, out var src) ? src.DataRows.Count : 0);
        progress?.Phase("Building the fiches", 0, 0.45, totalRows);
        var rowsDone = 0;

        foreach (var fm in fiches)
        {
            var ts = _catalog.Find(fm.S);
            if (ts is null) { result.Errors.Add($"\"{fm.Name}\": fiche type {fm.S} is not in the loaded schemas"); continue; }
            if (fm.SourceId is not Guid sid || !_sources.TryGetValue(sid, out var source))
            { result.Errors.Add($"\"{fm.Name}\": no source loaded"); continue; }

            var seq = 0;
            foreach (var row in source.DataRows)
            {
                progress?.Tick(++rowsDone);
                if (!string.IsNullOrEmpty(fm.RequiredColumn) && string.IsNullOrWhiteSpace(source.Value(row, fm.RequiredColumn))) continue;
                var ctx = new RowContext(source, row, ++seq);

                string? ResolveResource(Guid id, List<string> errors)
                {
                    var rm = _profile.Resources.FirstOrDefault(r => r.Id == id);
                    if (rm is null) { errors.Add("resource deleted from the configuration"); return null; }
                    usedResources.Add(id);
                    if (rm.Scope == ResourceScope.Fixed)
                    {
                        if (!fixedLines.TryGetValue(id, out var fl))
                        {
                            // Ressource fixe : une colonne de la source prend la valeur de la 1re ligne de données
                            var fsrc = rm.SourceId is Guid rs && _sources.TryGetValue(rs, out var src) ? src : null;
                            var rctx = new RowContext(fsrc, fsrc is { DataRows.Count: > 0 } ? fsrc.DataRows[0] : null, 1);
                            fl = BuildLine(rm, rctx, null);
                            fixedLines[id] = fl;
                            resourceLines.Add(fl);
                            Track(fl, GroupOf(rm));
                        }
                        return fl.Key;
                    }
                    var line = BuildLine(rm, ctx, null);
                    if (string.IsNullOrWhiteSpace(line.Key)) { errors.Add($"the key of \"{rm.Name}\" is empty for this row"); return null; }
                    if (perRow.TryGetValue(line.Key!, out var existing))
                    {
                        if (existing.Line.Compact != line.Compact && existing.Line.Warnings.All(w => !w.StartsWith("Same key")))
                            existing.Line.Warnings.Add($"Same key \"{line.Key}\" with different data ({line.Origin}): only the first version is sent");
                    }
                    else
                    {
                        perRow[line.Key!] = (line, id);
                        resourceLines.Add(line);
                        Track(line, GroupOf(rm));
                    }
                    return line.Key;
                }

                // Mode « Directory (per row) » : l'entrée de l'annuaire est produite une fois, puis référencée par sa clé
                string? ResolveLookup(FieldMapping f, TargetField field, List<string> errors)
                {
                    var entry = LookupEntry(f, field, ctx, out var err);
                    if (entry is null) { errors.Add(err!); return null; }
                    if (!directoryLines.TryGetValue(entry.Id, out var dl))
                    {
                        dl = BuildLine(entry, new RowContext(null, null, 1), null);
                        directoryLines[entry.Id] = dl;
                        if (string.IsNullOrWhiteSpace(dl.Key)) dl.Errors.Add($"Directory entry \"{entry.Name}\" has no key (k)");
                        else if (resourceLines.Any(l => l.Key == dl.Key && !ReferenceEquals(l, dl)))
                            dl.Warnings.Add($"Same key \"{dl.Key}\" as another resource of this file: give the Directory entry its own key");
                        resourceLines.Add(dl);
                        Track(dl, _profile.Resources.Count + Directory.ToList().IndexOf(entry));
                    }
                    return dl.Key;
                }

                ficheLines.Add(BuildLine(fm, ctx, ResolveResource, ResolveLookup));
            }
            if (seq == 0) result.Warnings.Add($"\"{fm.Name}\": no data rows in the source");
        }

        foreach (var rm in _profile.Resources.Where(r => !usedResources.Contains(r.Id)))
            result.Warnings.Add($"Resource \"{rm.Name}\" is not used by any fiche: it is not exported");

        // Ressources d'abord (dans l'ordre choisi), puis les fiches
        int KindRank(GeneratedLine l) => l.Kind switch { LineKind.Contact => 0, LineKind.Organisation => 1, _ => 2 };
        result.Lines.AddRange(_profile.ResourceOrder switch
        {
            ResourceOrder.ByType => resourceLines.OrderBy(KindRank).ThenBy(l => order[l].Group).ThenBy(l => order[l].Seq),
            ResourceOrder.FirstUse => resourceLines.OrderBy(l => order[l].Seq),
            _ => resourceLines.OrderBy(l => order[l].Group).ThenBy(l => order[l].Seq)
        });
        result.Lines.AddRange(ficheLines);
        for (var i = 0; i < result.Lines.Count; i++) result.Lines[i].Index = i + 1;
        if (Anonymizer != null) result.Warnings.Insert(0, Anonymizer.Notice);

        Validate(result, progress: progress?.Sub(0.45, 1));
        result.Anonymized = Anonymizer != null;
        return result;
    }

    private GeneratedLine BuildLine(TargetMapping m, RowContext ctx, Func<Guid, List<string>, string?>? resolve,
                                    Func<FieldMapping, TargetField, List<string>, string?>? lookup = null)
    {
        var ts = _catalog.Find(m.S)!;
        var json = new JsonObject { ["$s"] = ts.S };
        var errors = new List<string>();

        foreach (var field in ts.Fields)
        {
            FieldMapping? fm;
            if (!m.Fields.TryGetValue(field.Path, out fm) || !fm.IsUsed) continue;
            if (BeneficiaryOverride is Guid bo && m is not ResourceMapping && fm.Mode == MappingMode.Resource && fm.ResourceId is Guid mapped && mapped != bo
                && _profile.Resources.FirstOrDefault(r => r.Id == mapped) is { } mr && _catalog.Find(mr.S)?.Kind == LineKind.Organisation)
                fm = new FieldMapping { Mode = MappingMode.Resource, ResourceId = bo, Condition = fm.Condition };
            var label = Label(field);
            if (!ConditionHolds(fm, m, ctx, out var condError))
            {
                if (condError != null) errors.Add($"{label}: condition — {condError}");
                continue;
            }
            JsonNode? node;
            if (fm.Mode == MappingMode.Resource)
            {
                if (resolve is null || fm.ResourceId is not Guid rid) { errors.Add($"{label}: no resource selected"); continue; }
                var refErrors = new List<string>();
                var key = resolve(rid, refErrors);
                errors.AddRange(refErrors.Select(e => $"{label}: {e}"));
                if (key is null) continue;
                node = JsonValue.Create(key);
            }
            else if (fm.Mode == MappingMode.Lookup)
            {
                if (lookup is null) { errors.Add($"{label}: \"Directory (per row)\" is only available in fiches"); continue; }
                var refErrors = new List<string>();
                var key = lookup(fm, field, refErrors);
                errors.AddRange(refErrors.Select(e => $"{label}: {e}{Where(fm)}"));
                if (key is null) continue;
                node = JsonValue.Create(key);
            }
            else
            {
                var (n, err) = Evaluate(fm, field, ctx, ts.Kind, m.Id);
                if (err != null) { errors.Add($"{label}: {err}{Where(fm)}"); continue; }
                node = n;
            }
            if (node != null) SetPath(json, field.Path, node);
        }

        var line = new GeneratedLine
        {
            Json = json, Kind = ts.Kind, Title = ts.Kind == LineKind.Fiche ? ts.Title : $"{ts.Title} ({m.Name})",
            Origin = ctx.Describe(), MappingId = m.Id
        };
        line.Errors.AddRange(errors);
        return line;
    }

    /// <summary>
    /// Une ressource « personne » doit représenter un seul individu (pas un couple : « Jean &amp; Marie Dupont »).
    /// Plusieurs prénoms d'une même personne restent permis (« Jean Marie »).
    /// </summary>
    public static string? TwoPeopleWarning(JsonObject person)
    {
        var parts = new[] { "fn", "ln" }
            .SelectMany(k => person[k] is JsonArray a ? a.Select(x => x?.ToString() ?? "") : person[k] is JsonValue v ? new[] { v.ToString() } : Array.Empty<string>())
            .Where(s => s.Length > 0).ToList();
        foreach (var s in parts)
            if (Regex.IsMatch(s, @"(&|\+|/|\s(et|en|and|und|ou|of)\s)", RegexOptions.IgnoreCase))
                return $"\"{s}\" looks like two people: a person resource must represent one single individual (no couples) — split it into two persons";
        return null;
    }

    private static string Where(FieldMapping fm) => fm.Mode switch
    {
        MappingMode.Column => $" [column \"{fm.Column}\"]",
        MappingMode.Cell => $" [cell {fm.Value}]",
        MappingMode.Lookup => $" [column \"{fm.Column}\"]",
        _ => ""
    };

    public static string Label(TargetField f) =>
        f.Title.Length > 0 && f.Title != f.Path ? $"{f.Path} ({(f.Title.Length > 60 ? f.Title[..57] + "…" : f.Title)})" : f.Path;

    private static void SetPath(JsonObject root, string path, JsonNode value)
    {
        var parts = path.Split('.');
        JsonObject cur = root;
        for (var i = 0; i < parts.Length - 1; i++)
        {
            var p = parts[i];
            if (p.EndsWith("[]"))
            {
                var name = p[..^2];
                if (cur[name] is not JsonArray arr) cur[name] = arr = new JsonArray();
                if (arr.Count == 0) arr.Add(new JsonObject());
                cur = (JsonObject)arr[0]!;
            }
            else
            {
                if (cur[p] is not JsonObject o) cur[p] = o = new JsonObject();
                cur = o;
            }
        }
        cur[parts[^1]] = value;
    }

    // ---------- Validation avec les schémas du SPF ----------

    /// <summary>Valide un fichier .jsonl existant (produit par ce programme ou un autre logiciel).</summary>
    public static GenerationResult ValidateFile(string path, SchemaCatalog catalog, ProgressReporter? progress = null)
    {
        var result = new GenerationResult();
        var no = 0;
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        progress?.Phase("Reading the file", 0, 0.2, stream.Length);
        while (reader.ReadLine() is { } text)
        {
            no++;
            progress?.Tick(stream.Position);
            if (string.IsNullOrWhiteSpace(text)) { result.Warnings.Add($"Line {no} is empty (remove it)"); continue; }
            JsonObject? obj = null;
            string? error = null;
            try { obj = JsonNode.Parse(text) as JsonObject; if (obj is null) error = "the line is not a JSON object { … }"; }
            catch (JsonException ex) { error = "Invalid JSON: " + Regex.Replace(ex.Message, @"\s*(LineNumber|Path):.*$", ""); }
            var s = obj?["$s"]?.ToString();
            var ts = catalog.Find(s);
            var gl = new GeneratedLine
            {
                Json = obj ?? new JsonObject(), Kind = Bow2.KindOf(s),
                Title = ts?.Title ?? s ?? "?", Origin = $"{Path.GetFileName(path)}, line {no}"
            };
            if (error != null) gl.Errors.Add(error);
            else if (s is null) gl.Errors.Add("missing \"$s\" field");
            result.Lines.Add(gl);
        }
        for (var i = 0; i < result.Lines.Count; i++) result.Lines[i].Index = i + 1;
        new Generator(new Profile(), catalog, new Dictionary<Guid, LoadedSource>()).Validate(result, skipUnparsable: true, progress?.Sub(0.2, 1));
        return result;
    }

    private void Validate(GenerationResult result, bool skipUnparsable = false, ProgressReporter? progress = null)
    {
        var validator = new SchemaValidator(_catalog.Store);
        var lines = new List<Line>();
        progress?.Phase("Checking against the SPF schemas", 0, 0.95, result.Lines.Count);
        var done = 0;

        foreach (var gl in result.Lines)
        {
            progress?.Tick(++done);
            if (skipUnparsable && gl.HasErrors && gl.Json.Count == 0) continue;
            if (gl.Json["$s"] is null) continue;
            var s = gl.Json["$s"]!.ToString();
            var found = _catalog.Store.FindForS(s, _catalog.Lang);
            var line = new Line
            {
                No = gl.Index, Json = gl.Json, S = s, Kind = Bow2.KindOf(s), Key = gl.Key,
                Schema = found?.Schema, SchemaId = found?.Id, Title = gl.Title
            };
            lines.Add(line);
            if (found is null) { gl.Errors.Add($"no schema found for {s}"); continue; }

            foreach (var e in validator.Validate(gl.Json, found.Value.Schema, found.Value.Base).DistinctBy(e => (e.Path, e.Message)))
            {
                var field = _catalog.Find(s)?.Fields.FirstOrDefault(f => f.Path == Regex.Replace(e.Path, @"\[\d+\]", "[]"));
                var where = e.Path.Length == 0 ? "" : (field != null ? Label(field) : e.Path) + ": ";
                // Évite les doublons avec une erreur de conversion déjà signalée sur la même zone
                if (!gl.Errors.Any(x => x.StartsWith(where) && where.Length > 0) || e.Keyword == "required")
                    gl.Errors.Add(where + e.Message);
            }
            if (gl.Kind == LineKind.Fiche)
                foreach (var z in Bow2.ReadOnlyZones(gl.Json, found.Value.Schema))
                    gl.Warnings.Add($"Zone {z}: computed by Belcotax-on-web, no need to fill it in");
        }

        progress?.Phase("Checking identifiers and references", 0.95, 1, 1);
        var byNo = result.Lines.ToDictionary(l => l.Index);
        foreach (var l in lines) { Bow2.CheckIdentifiers(l, (n, msg) => byNo[n].Errors.Add(msg)); Bow2.CheckBusinessRules(l, (n, msg) => byNo[n].Errors.Add(msg)); }
        foreach (var gl in result.Lines.Where(l => l.Kind == LineKind.Person))
            if (TwoPeopleWarning(gl.Json) is string w) gl.Warnings.Add(w);
        Bow2.CheckReferences(lines, new HashSet<string>(), (n, msg) => byNo[n].Errors.Add(msg), (n, msg) => byNo[n].Warnings.Add(msg));
    }
}

// ===================== Countries =====================

/// <summary>Un pays de référence : code INS (Registre national / Statbel), code ISO, nom.</summary>
public sealed record Country(string Code, string Iso, string Name)
{
    public string Display => $"{Code} — {Name} ({Iso})";
    public override string ToString() => Display;
}

public enum CountryMatchKind
{
    /// <summary>Correspondance de la table « Country codes ».</summary>
    Table,
    /// <summary>Code INS, nom officiel, anglais, local, ISO 2 ou 3 lettres.</summary>
    Known,
    /// <summary>Après nettoyage (« Kingdom of », « Royaume de », parenthèses…).</summary>
    Cleaned,
    /// <summary>Nom de pays contenu dans la valeur (« Bruxelles, Belgique »).</summary>
    Contained,
    /// <summary>Faute de frappe légère (« Belgiun »).</summary>
    Fuzzy
}

public sealed record CountryMatch(string Code, CountryMatchKind Kind)
{
    /// <summary>Correspondance approximative : à faire confirmer par l'utilisateur.</summary>
    public bool IsApproximate => Kind is CountryMatchKind.Contained or CountryMatchKind.Fuzzy;

    public string Describe() => Kind switch
    {
        CountryMatchKind.Table => "from your table",
        CountryMatchKind.Known => "known country name or code",
        CountryMatchKind.Cleaned => "recognised after removing words such as \"Kingdom of\"",
        CountryMatchKind.Contained => "country name found inside the value — please check",
        _ => "close spelling (typo?) — please check"
    };
}

/// <summary>Une correspondance « valeur trouvée dans les fichiers » → code pays INS.</summary>
public sealed class CountryMapping
{
    public string Value { get; set; } = "";
    public string? Code { get; set; }
}

/// <summary>
/// Table des correspondances pays → code INS, enregistrée dans Data\countries.json (voir AppFolders).
/// Pré-remplie avec la liste officielle (annexe 5 « Liste des codes pays », Sécurité sociale, version 2026/2) :
/// nom français, code ISO et noms usuels en néerlandais / anglais pour les pays courants.
/// </summary>
public sealed class CountryTable
{
    public List<CountryMapping> Mappings { get; set; } = new();
    private Dictionary<string, string>? _index;

    private static CountryTable? _current;

    /// <summary>Table utilisée par les conversions (chargée par l'application au démarrage).</summary>
    public static CountryTable Current
    {
        get => _current ??= CreateDefault(); // paresseux : la liste de référence doit être initialisée avant
        set => _current = value;
    }

    public static IReadOnlyList<Country> Reference { get; } = ReferenceData
        .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(l => l.Split(';')).Select(p => new Country(p[0], p[1], p[2]))
        .OrderBy(c => ValueConverter.Normalize(c.Name), StringComparer.Ordinal).ToList();

    public static Country? ByCode(string? code) => Reference.FirstOrDefault(c => c.Code == code);

    /// <summary>Code INS d'une valeur source : « Belgique », « Belgium », « BEL », « Kingdom of Belgium »… null si inconnue.</summary>
    public string? Lookup(string value) => Resolve(value)?.Code;

    /// <summary>
    /// Convertisseur intelligent. Ordre : 1) table de l'utilisateur, 2) code INS / noms connus (français, anglais,
    /// nom local, ISO 2 et 3 lettres), 3) valeur nettoyée (« Kingdom of », « Royaume de », parenthèses…),
    /// 4) nom de pays contenu dans la valeur (« Bruxelles, Belgique »), 5) faute de frappe légère (« Belgiun »).
    /// Les étapes 4 et 5 ne répondent que si un seul pays correspond clairement.
    /// </summary>
    public CountryMatch? Resolve(string value)
    {
        var v = value.Trim();
        if (v.Length == 0) return null;
        _cache ??= new Dictionary<string, CountryMatch?>();
        if (_cache.TryGetValue(v, out var cached)) return cached;
        return _cache[v] = ResolveUncached(v);
    }

    private Dictionary<string, CountryMatch?>? _cache;

    private CountryMatch? ResolveUncached(string v)
    {
        var n = ValueConverter.Normalize(v);

        _index ??= Mappings.Where(m => !string.IsNullOrWhiteSpace(m.Value) && !string.IsNullOrWhiteSpace(m.Code))
                           .GroupBy(m => ValueConverter.Normalize(m.Value))
                           .ToDictionary(g => g.Key, g => g.First().Code!);
        if (_index.TryGetValue(n, out var code)) return new(code, CountryMatchKind.Table);
        if (v.Length == 3 && v.All(char.IsDigit) && ByCode(v) != null) return new(v, CountryMatchKind.Known);
        if (Known.Value.Exact.TryGetValue(n, out code)) return new(code, CountryMatchKind.Known);

        var cleaned = Clean(n);
        if (cleaned.Length > 0 && cleaned != n)
        {
            if (_index.TryGetValue(cleaned, out code)) return new(code, CountryMatchKind.Cleaned);
            if (Known.Value.Exact.TryGetValue(cleaned, out code)) return new(code, CountryMatchKind.Cleaned);
        }
        if (cleaned.Length > 0 && Known.Value.Cleaned.TryGetValue(cleaned, out code)) return new(code, CountryMatchKind.Cleaned);

        // Nom contenu dans la valeur (mots entiers, le plus long l'emporte ; codes à 2-3 lettres exclus : « de », « be »…)
        var padded = " " + n + " ";
        var hits = Known.Value.Names.Concat(_index.Where(kv => kv.Key.Length >= 4))
            .Where(kv => kv.Key.Length >= 4 && padded.Contains(" " + kv.Key + " "))
            .OrderByDescending(kv => kv.Key.Length).ToList();
        if (hits.Count > 0 && hits.Where(h => h.Key.Length == hits[0].Key.Length).Select(h => h.Value).Distinct().Count() == 1)
            return new(hits[0].Value, CountryMatchKind.Contained);

        // Faute de frappe : distance d'édition 1 (5 à 7 lettres) ou 2 (8 lettres et plus), un seul pays au meilleur score
        var target = cleaned.Length > 0 ? cleaned : n;
        var max = target.Length >= 8 ? 2 : target.Length >= 5 ? 1 : 0;
        if (max > 0)
        {
            var scored = Known.Value.Names.Concat(_index)
                .Where(kv => kv.Key.Length >= 4 && Math.Abs(kv.Key.Length - target.Length) <= max)
                .Select(kv => (kv.Value, d: Distance(target, kv.Key)))
                .Where(x => x.d <= max).OrderBy(x => x.d).ToList();
            if (scored.Count > 0)
            {
                var best = scored[0];
                var rival = scored.FirstOrDefault(x => x.Value != best.Value);
                if (rival.Value is null || rival.d > best.d) return new(best.Value, CountryMatchKind.Fuzzy);
            }
        }
        return null;
    }

    private static readonly HashSet<string> StopWords = new()
    {
        "the", "of", "and", "kingdom", "republic", "rep", "royaume", "republique", "de", "du", "la", "le", "les", "des", "d",
        "l", "koninkrijk", "republiek", "van", "het", "der", "federal", "federale", "federation", "fed", "state", "etat",
        "grand", "duche", "duchy", "democratic", "democratique", "dem", "people", "peoples", "s", "pop", "populaire",
        "islamic", "islamique", "arab", "arabe", "united", "unie", "uni", "principality", "principaute", "sar", "ile", "iles"
    };

    /// <summary>« Kingdom of Belgium » → « belgium », « Allemagne (Rép. féd.) » → « allemagne ».</summary>
    private static string Clean(string normalized)
    {
        var noParen = ValueConverter.Normalize(System.Text.RegularExpressions.Regex.Replace(normalized, @"\(.*?\)", " "));
        return string.Join(' ', noParen.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => !StopWords.Contains(w)));
    }

    /// <summary>Noms connus de chaque pays de référence : français, anglais, local (.NET), ISO 2 et 3 lettres.</summary>
    private static readonly Lazy<(Dictionary<string, string> Exact, Dictionary<string, string> Cleaned, List<KeyValuePair<string, string>> Names)> Known = new(() =>
    {
        var exact = new Dictionary<string, string>();
        var cleaned = new Dictionary<string, string>();
        void Add(string? name, string code)
        {
            if (string.IsNullOrWhiteSpace(name)) return;
            var n = ValueConverter.Normalize(name);
            if (n.Length > 0) exact.TryAdd(n, code);
            var c = Clean(n);
            if (c.Length >= 4) cleaned.TryAdd(c, code);
        }
        foreach (var c in Reference)
        {
            Add(c.Name, c.Code);
            Add(c.Iso, c.Code);
            try
            {
                var r = new System.Globalization.RegionInfo(c.Iso);
                Add(r.EnglishName, c.Code);
                Add(r.NativeName, c.Code);
                Add(r.ThreeLetterISORegionName, c.Code);
            }
            catch (ArgumentException) { /* code ISO non connu de .NET (ex. XK selon la plateforme) */ }
        }
        foreach (var line in Aliases.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var p = line.Split(':');
            foreach (var a in p[1].Split(',')) Add(a.Trim(), p[0]);
        }
        var names = exact.Concat(cleaned).Where(kv => kv.Key.Length >= 4).ToList();
        return (exact, cleaned, names);
    });

    private static int Distance(string a, string b)
    {
        var prev = new int[b.Length + 1];
        var cur = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++) prev[j] = j;
        for (var i = 1; i <= a.Length; i++)
        {
            cur[0] = i;
            for (var j = 1; j <= b.Length; j++)
                cur[j] = Math.Min(Math.Min(prev[j] + 1, cur[j - 1] + 1), prev[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            (prev, cur) = (cur, prev);
        }
        return prev[b.Length];
    }

    /// <summary>À appeler après une modification des correspondances.</summary>
    public void Invalidate() { _index = null; _cache = null; }

    public static CountryTable CreateDefault()
    {
        var t = new CountryTable();
        var seen = new HashSet<string>();
        void Add(string value, string code)
        {
            if (!string.IsNullOrWhiteSpace(value) && seen.Add(ValueConverter.Normalize(value)))
                t.Mappings.Add(new CountryMapping { Value = value, Code = code });
        }
        foreach (var c in Reference)
        {
            Add(c.Name, c.Code);
            var simple = System.Text.RegularExpressions.Regex.Replace(c.Name, @"\s*\(.*\)\s*$", "");
            Add(simple, c.Code);
            Add(c.Iso, c.Code);
        }
        foreach (var line in Aliases.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var p = line.Split(':');
            foreach (var a in p[1].Split(',')) Add(a.Trim(), p[0]);
        }
        return t;
    }

    public static string FilePath => Path.Combine(AppFolders.Data, "countries.json");

    public static CountryTable Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var list = JsonSerializer.Deserialize<List<CountryMapping>>(File.ReadAllText(FilePath), Profile.JsonOptions);
                if (list != null) return new CountryTable { Mappings = list };
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { /* table par défaut */ }
        return CreateDefault();
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        var clean = Mappings.Where(m => !string.IsNullOrWhiteSpace(m.Value)).ToList();
        File.WriteAllText(FilePath, JsonSerializer.Serialize(clean, Profile.JsonOptions));
    }

    /// <summary>Noms usuels en néerlandais / anglais / allemand pour les pays les plus fréquents.</summary>
    private const string Aliases = """
        150: Belgium, België, Belgie, Belgien, BEL, Belgique/België
        111: Frankrijk, Frankreich, FRA
        103: Germany, Duitsland, Deutschland, DEU, Allemagne
        129: Netherlands, Nederland, The Netherlands, Holland, Hollande, Niederlande, NLD
        113: Luxemburg, LUX
        112: United Kingdom, UK, Verenigd Koninkrijk, Groot-Brittannië, Great Britain, Angleterre, England, Engeland, GBR
        109: Spain, Spanje, España, Spanien, ESP
        128: Italy, Italië, Italia, Italien, ITA
        123: Portugal, PRT
        127: Switzerland, Zwitserland, Schweiz, CHE
        105: Austria, Oostenrijk, Österreich, AUT
        116: Ireland, Ierland, IRL
        114: Greece, Griekenland, Griechenland, GRC
        122: Poland, Polen, POL
        124: Romania, Roemenië, Rumänien, ROU
        140: Czech Republic, Czechia, Tsjechië, République tchèque, CZE
        108: Denmark, Denemarken, Dänemark, DNK
        126: Sweden, Zweden, Schweden, SWE
        121: Norway, Noorwegen, Norwegen, NOR
        110: Finland, Finnland, FIN
        115: Hungary, Hongarije, Ungarn, HUN
        106: Bulgaria, Bulgarije, Bulgarien, BGR
        354: Morocco, Marokko, MAR
        262: Turkey, Türkiye, Turkije, Türkei, TUR
        357: Tunisia, Tunesië, TUN
        351: Algeria, Algerije, DZA
        402: United States, USA, US, Verenigde Staten, États-Unis, Etats-Unis, America
        401: CAN
        145: Russia, Rusland, Russland, Russie, RUS
        143: Oekraïne, UKR
        218: China, Chine
        207: India, Indië
        306: Congo, RDC, DR Congo, Congo (RDC), COD, Democratic Republic of the Congo
        309: Ivory Coast, Ivoorkust, Elfenbeinküste, Cote d'Ivoire
        206: South Korea, Zuid-Korea, Corée du Sud, Korea
        219: North Korea, Noord-Korea, Corée du Nord
        149: Bosnia, Bosnië, Bosnie
        154: Macedonia, Macédoine, Macedonië
        140: Tchéquie
        """;

    private const string ReferenceData = """
        251;AF;Afghanistan
        325;ZA;Afrique du Sud (Rép. d')
        101;AL;Albanie
        351;DZ;Algérie
        103;DE;Allemagne (Rép. féd.)
        102;AD;Andorre
        341;AO;Angola
        490;AI;Anguilla (R.U.)
        403;AG;Antigua-et-Barbuda
        252;SA;Arabie Saoudite
        343;KM;Archipel des Comores
        511;AR;Argentine
        249;AM;Arménie (Rép.)
        611;AU;Australie
        105;AT;Autriche
        250;AZ;Azerbaïdjan (Rép.)
        425;BS;Bahamas
        268;BH;Bahreïn
        237;BD;Bangladesh
        423;BB;Barbade
        142;BY;Bélarus (Rép.)
        150;BE;Belgique
        430;BZ;Belize
        310;BJ;Bénin (Rép. pop. du)
        485;BM;Bermudes
        223;BT;Bhoutan
        512;BO;Bolivie
        149;BA;Bosnie-Herzégovine (Rép. de)
        302;BW;Botswana
        513;BR;Brésil
        224;BN;Brunei
        106;BG;Bulgarie
        308;BF;Burkina Faso
        303;BI;Burundi
        492;KY;Caïmanes (R.U.)
        216;KH;Cambodge (Royaume du)
        304;CM;Cameroun
        401;CA;Canada
        339;CV;Cap Vert Iles du
        514;CL;Chili
        204;TW;Chine-Taïwan (Rép. de)
        230;HK;Chine (Hong-Kong SAR)
        231;MO;Chine (Macao SAR)
        218;CN;Chine (Rép. pop. de)
        107;CY;Chypre
        515;CO;Colombie
        306;CD;Congo (Rép. dém.)
        307;CG;Congo (Rép. pop. du)
        605;CK;Cook
        219;KP;Corée du Nord (Rép. de)
        206;KR;Corée du Sud (Rép. de)
        411;CR;Costa Rica
        309;CI;Côte d'Ivoire
        146;HR;Croatie (Rép. de)
        412;CU;Cuba
        108;DK;Danemark
        420;DO;Dominicaine (Rép.)
        427;DM;Dominique (République)
        421;SV;El Salvador
        260;AE;Emirats arabes unis
        516;EC;Equateur
        349;ER;Erythrée
        109;ES;Espagne
        136;EE;Estonie
        366;SZ;Eswatini
        402;US;Etats-Unis d'Amérique
        311;ET;Ethiopie
        617;FJ;Fidji
        110;FI;Finlande
        111;FR;France
        312;GA;Gabon
        313;GM;Gambie
        253;GE;Géorgie (Rép.)
        314;GH;Ghana
        180;GI;Gibraltar
        114;GR;Grèce
        426;GD;Grenade
        498;GL;Groenland (D.K.)
        496;GP;Guadeloupe (F.)
        681;GU;Guam
        413;GT;Guatémala
        315;GN;Guinée
        338;GW;Guinée-Bissau
        337;GQ;Guinée équatoriale
        521;GY;Guyane
        581;GF;Guyane Française
        419;HT;Haïti
        414;HN;Honduras
        115;HU;Hongrie
        580;FK;Iles Falkland
        603;MH;Iles Marshall (République des)
        623;SB;Iles Salomon
        488;TC;Iles Turks et Caicos
        478;VI;Iles Vierges américaines (Etats-Unis)
        479;VG;Iles Vierges britanniques (Royaume-Uni)
        207;IN;Inde
        208;ID;Indonésie
        254;IQ;Irak
        255;IR;Iran
        116;IE;Irlande
        117;IS;Islande
        256;IL;Israël
        128;IT;Italie
        415;JM;Jamaïque
        209;JP;Japon
        257;JO;Jordanie
        225;KZ;Kazakhstan (Rép.)
        336;KE;Kenya
        226;KG;Kirghizie (Rép.)
        622;KI;Kiribati
        153;XK;Kosovo
        264;KW;Koweït
        210;LA;Laos
        301;LS;Lesotho
        135;LV;Lettonie
        258;LB;Liban
        318;LR;Libéria
        353;LY;Libye
        118;LI;Liechtenstein
        137;LT;Lituanie
        113;LU;Luxembourg (Grand-Duché)
        154;MK;Macédoine du Nord
        212;MY;Malaisie
        358;MW;Malawi
        222;MV;Maldives
        319;ML;Mali
        119;MT;Malte
        354;MA;Maroc
        497;MQ;Martinique (F.)
        317;MU;Maurice (Ile)
        355;MR;Mauritanie
        416;MX;Mexique
        602;FM;Micronésie
        144;MD;Moldavie (Rép.)
        120;MC;Monaco (Principauté)
        221;MN;Mongolie
        151;ME;Monténégro
        493;MS;Montserrat (R.U.)
        340;MZ;Mozambique
        201;MM;Myanmar
        384;NA;Namibie
        615;NR;Nauru
        213;NP;Népal
        417;NI;Nicaragua
        321;NE;Niger
        322;NG;Nigéria
        604;NU;Niue
        121;NO;Norvège
        683;NC;Nouvelle-Calédonie
        613;NZ;Nouvelle-Zélande
        323;UG;Ouganda
        227;UZ;Ouzbékistan (Rép.)
        259;PK;Pakistan
        679;PW;Palau
        271;PS;Palestine (État de)
        418;PA;Panama
        619;PG;Papouasie-Nouvelle-Guinée
        517;PY;Paraguay
        129;NL;Pays-Bas
        518;PE;Pérou
        214;PH;Philippines
        692;PN;Pitcairn (R.U.)
        122;PL;Pologne
        684;PF;Polynésie française
        487;PR;Porto Rico
        123;PT;Portugal
        267;QA;Qatar
        305;CF;République centrafricaine
        345;DJ;Djibouti
        428;LC;Sainte-Lucie
        141;SK;Slovaquie
        220;VN;Vietnam
        140;CZ;Tchéquie (Rép. tchèque)
        352;EG;Egypte
        324;MG;Madagascar
        387;RE;Réunion
        124;RO;Roumanie
        112;GB;Royaume-Uni
        145;RU;Russie (Fédération de)
        327;RW;Rwanda
        388;EH;Sahara occidental
        499;BL;Saint-Barthélemy (F.)
        125;SM;Saint-Marin
        495;PM;Saint-Pierre-et-Miquelon (F.)
        133;VA;Saint-Siège (Vatican)
        429;VC;Saint-Vincent
        389;SH;Sainte-Hélène
        606;WS;Samoa
        690;AS;Samoa américaines
        346;ST;Sao Tomé-et-Principe
        320;SN;Sénégal
        152;RS;Serbie
        342;SC;Seychelles
        328;SL;Sierra Leone
        205;SG;Singapour
        147;SI;Slovénie
        329;SO;Somalie
        356;SD;Soudan
        365;SS;Soudan du Sud
        203;LK;Sri Lanka
        431;KN;Saint-Kitts-et-Nevis
        126;SE;Suède
        127;CH;Suisse
        266;OM;Oman
        522;SR;Suriname
        261;SY;Syrie
        228;TJ;Tadjikistan
        332;TZ;Tanzanie
        333;TD;Tchad
        235;TH;Thaïlande
        215;TL;Timor-Leste
        334;TG;Togo
        686;TK;Tokelau (N.-Z.)
        616;TO;Tonga
        422;TT;Trinité-et-Tobago
        357;TN;Tunisie
        229;TM;Turkménistan
        262;TR;Turquie
        621;TV;Tuvalu
        143;UA;Ukraine
        519;UY;Uruguay
        624;VU;Vanuatu
        520;VE;Venezuela
        689;WF;Wallis-et-Futuna (F.)
        270;YE;Yémen
        335;ZM;Zambie
        344;ZW;Zimbabwe
        """;
}

// ===================== Anonymisation =====================

/// <summary>
/// Remplace les données personnelles des personnes et des contacts par des valeurs fictives mais valides
/// (le fichier reste conforme aux schémas : n° national avec un bon modulo 97, e-mail et téléphone au bon format…).
/// Une même valeur d'origine donne toujours le même remplaçant (avec le même anonymiseur) : les liens entre
/// fiches et bénéficiaires et les doublons restent visibles. Le sel est aléatoire : impossible de retrouver
/// un n° national en essayant toutes les combinaisons.
/// Conservés : montants, codes postaux, villes, pays, langue, organisations (débiteur…), clés des fiches.
/// </summary>
public sealed class Anonymizer
{
    private readonly byte[] _salt;

    public Anonymizer(byte[]? salt = null) => _salt = salt ?? System.Security.Cryptography.RandomNumberGenerator.GetBytes(32);

    /// <summary>Règles appliquées dans l'ordre (la première qui correspond gagne). Par défaut : AnonymizationRules.Defaults().</summary>
    public List<AnonRule> Rules { get; set; } = AnonymizationRules.Defaults();

    /// <summary>Ressources / fiches non anonymisées : leurs valeurs restent réelles (clés comprises).</summary>
    public HashSet<Guid> Excluded { get; set; } = new();

    public string Notice =>
        "Anonymized with your anonymization rules — fictitious values, for tests or sharing only: do not send this file to the SPF";

    /// <summary>
    /// Remplaçant de la valeur d'une zone : d'abord les règles de la ressource <paramref name="owner"/>, puis les règles
    /// générales ; dans chaque groupe, la première règle active qui correspond gagne (aucune : valeur inchangée).
    /// </summary>
    public JsonNode? Field(LineKind kind, string path, JsonNode value, Guid? owner = null)
    {
        if (owner is Guid ex && Excluded.Contains(ex)) return value;
        var rule = (owner is Guid ownerId ? Rules.FirstOrDefault(r => r.ResourceId == ownerId && r.Matches(kind, path)) : null)
                   ?? Rules.FirstOrDefault(r => r.ResourceId is null && r.Matches(kind, path));
        if (rule is null || rule.Action == AnonAction.Keep) return value;
        // Clé : toujours fictive mais unique (une valeur fixe fusionnerait toutes les ressources)
        if (path == "k") return rule.Action == AnonAction.Remove ? value : BuiltIn(kind, path, value);
        return Apply(rule, kind, path, value, 0);
    }

    /// <summary>
    /// Applique l'action d'une règle. Les valeurs « aléatoires » dépendent de la règle (son ID) et de la valeur d'origine :
    /// deux zones qui utilisent la même règle (directement ou par « Same as rule ») reçoivent la même valeur fictive.
    /// </summary>
    private JsonNode? Apply(AnonRule rule, LineKind kind, string path, JsonNode value, int depth)
    {
        var original = value is JsonArray arr ? string.Join(" ", arr.Select(x => x?.ToString())) : value.ToString();
        var scope = rule.Id ?? path;
        switch (rule.Action)
        {
            case AnonAction.Keep: return value;
            case AnonAction.SameAs:
            {
                // Valeur anonymisée par une autre règle (désignée par son ID), calculée comme pour sa propre zone
                var target = Rules.FirstOrDefault(r => string.Equals(r.Id, rule.Value?.Trim(), StringComparison.OrdinalIgnoreCase));
                if (target is null || depth > 5 || ReferenceEquals(target, rule)) return value;
                var targetPath = (target.Zone ?? "").Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .FirstOrDefault(z => !z.Contains('*')) ?? path;
                return Apply(target, kind, targetPath, value, depth + 1);
            }
            case AnonAction.Remove: return null;
            case AnonAction.Fake: return BuiltIn(kind, path, value);
            case AnonAction.Fixed:
                return Shape(value, rule.Value ?? "");
            case AnonAction.RandomNumber:
            {
                var min = rule.Min ?? 0m;
                var max = rule.Max ?? 1000m;
                if (max < min) (min, max) = (max, min);
                var dec = Math.Clamp(rule.Decimals, 0, 6);
                var factor = (decimal)Math.Pow(10, dec);
                var steps = (long)Math.Floor((max - min) * factor) + 1;
                var n = min + Number($"num:{scope}", original) % Math.Max(1, steps) / factor;
                n = Math.Round(n, dec);
                return value is JsonValue jv && jv.TryGetValue<string>(out _) ? JsonValue.Create(n.ToString(CultureInfo.InvariantCulture)) : JsonValue.Create(n);
            }
            case AnonAction.RandomNear:
            {
                // Date (AAAA-MM-JJ) : décalée de ±Spread jours (30 par défaut), même année si possible
                if (NearDate(scope, original, (int)Math.Max(1, Math.Abs(rule.Spread ?? 30m))) is string nd) return JsonValue.Create(nd);
                if (ValueConverter.ParseNumber(original) is not decimal o) return value; // pas un nombre : inchangé
                var dec = Math.Clamp(rule.Decimals, 0, 6);
                var spread = Math.Abs(rule.Spread ?? 10m) / 100m;
                // Facteur stable entre −spread et +spread (même valeur d'origine → même résultat)
                var unit = Number($"near:{scope}", original) % 2_000_001 / 1_000_000m - 1m;
                var n = Math.Round(o * (1 + unit * spread), dec, MidpointRounding.AwayFromZero);
                if (o >= 0 && n < 0) n = 0;
                return value is JsonValue jv && jv.TryGetValue<string>(out _) ? JsonValue.Create(n.ToString(CultureInfo.InvariantCulture)) : JsonValue.Create(n);
            }
            case AnonAction.RandomText:
                return Shape(value, Pattern(rule.Value is { Length: > 0 } pat ? pat : "Anon@@@@", scope, original)); // lettres seules par défaut : utilisable pour un nom
            default: return value;
        }
    }

    /// <summary>Garde la forme de la valeur d'origine : tableau (prénoms…) ou texte.</summary>
    private static JsonNode Shape(JsonNode original, string text) =>
        original is JsonArray ? new JsonArray(JsonValue.Create(text)) : JsonValue.Create(text);

    /// <summary>
    /// Motif : # = chiffre, @ = lettre majuscule, ? = lettre ou chiffre, \ devant un symbole = le symbole lui-même ;
    /// tout le reste (lettres comprises) est recopié tel quel : « Company #### » → « Company 4821 ».
    /// </summary>
    private string Pattern(string pattern, string scope, string original)
    {
        var bytes = Hash("pat:" + scope + ":" + pattern, original);
        var sb = new StringBuilder();
        var i = 0;
        for (var p = 0; p < pattern.Length; p++)
        {
            var c = pattern[p];
            if (c == '\\' && p + 1 < pattern.Length) { sb.Append(pattern[++p]); continue; }
            var b = bytes[i++ % bytes.Length];
            sb.Append(c switch
            {
                '#' => (char)('0' + b % 10),
                '@' => (char)('A' + b % 26),
                '?' => "ABCDEFGHJKLMNPQRSTUVWXYZ23456789"[b % 32],
                _ => c
            });
        }
        return sb.ToString();
    }

    private static readonly string[] FirstNames =
    {
        "Alex", "Sam", "Charlie", "Robin", "Camille", "Dominique", "Claude", "Jo", "Lou", "Noa",
        "Eden", "Sacha", "Morgan", "Maxime", "Ariel", "Andrea", "Kim", "Jules", "Louison", "Mika"
    };

    /// <summary>
    /// Valeurs fictives mais valides pour le SPF (action « Fake ») : n° national et BCE au bon modulo 97,
    /// e-mail, téléphone, prénoms, noms, adresse, nom d'organisation, clés uniques.
    /// </summary>
    private JsonNode? BuiltIn(LineKind kind, string path, JsonNode value)
    {
        if (path == "k")
            return Text(value, v => (kind switch { LineKind.Person => "P-", LineKind.Contact => "C-", LineKind.Organisation => "O-", _ => "F-" }) + Code(path, v, 8));
        if (path.StartsWith("n.")) return Text(value, v => "Company " + FakeName(path, v)); // nom d'organisation (n.fr, n.nl…)
        switch (path)
        {
            case "fn": return Each(value, v => FirstNames[Number(path, v) % FirstNames.Length]);
            case "ln": return Each(value, v => FakeName(path, v)); // lettres seules, comme un vrai nom
        }
        return path switch
        {
            "e" => Text(value, v => $"anon.{Code(path, v, 6).ToLowerInvariant()}@example.com"),
            "p.m" => Text(value, v => "+32470" + Digits(path, v, 6)),
            "p.l" => Text(value, v => "+3220" + Digits(path, v, 6)),
            "i.ssin" => Text(value, FakeSsin),
            "i.cbein" => Text(value, FakeCbe),
            "i.tin" => Text(value, v => "ANON" + Code(path, v, 8)),
            "bd" => Text(value, v => NearDate(path, v, 60) ?? v), // date proche (± 60 jours, même année) : l'âge reste réaliste
            "bp" => JsonValue.Create("Anonymized"),
            "a.s" => JsonValue.Create("Anonymized street"),
            "a.n" => JsonValue.Create("1"),
            "a.b" => null,
            _ => value
        };
    }

    /// <summary>
    /// N° national fictif : date de naissance 1940–1999 tirée du hasard, modulo 97 correct.
    /// Un n° d'origine invalide donne un n° fictif invalide : l'aperçu anonymisé montre les mêmes erreurs.
    /// </summary>
    private string FakeSsin(string original)
    {
        if (!Mod97Ok(original, 9, allow2000: true)) return Broken(original, Fake(original));
        return Fake(original);
    }

    private string Fake(string original)
    {
        var h = Number("ssin", original);
        var yy = 40 + (int)(h % 60);
        var mm = 1 + (int)(h / 60 % 12);
        var dd = 1 + (int)(h / 720 % 28);
        var seq = 1 + (int)(h / 20160 % 997);
        var basis = long.Parse($"{yy:00}{mm:00}{dd:00}{seq:000}");
        return $"{basis:000000000}{97 - basis % 97:00}";
    }

    /// <summary>N° d'entreprise fictif (0xxxxxxx + modulo 97) ; invalide si celui d'origine l'est.</summary>
    private string FakeCbe(string original)
    {
        var n = 1_000_000 + Number("cbein", original) % 8_999_999;
        var fake = $"{n:00000000}{97 - n % 97:00}";
        return Mod97Ok(original, 8, allow2000: false) ? fake : Broken(original, fake);
    }

    /// <summary>11 (ou 10) chiffres dont les 2 derniers = 97 − (début mod 97) ; nés en 2000+ : « 2 » devant le début.</summary>
    private static bool Mod97Ok(string v, int bodyLength, bool allow2000)
    {
        if (v.Length != bodyLength + 2 || !v.All(char.IsAsciiDigit)) return false;
        var body = long.Parse(v[..bodyLength]);
        var check = long.Parse(v[bodyLength..]);
        return 97 - body % 97 == check || (allow2000 && 97 - (2_000_000_000 + body) % 97 == check);
    }

    /// <summary>Version fictive volontairement invalide (même longueur, contrôle faux) d'un identifiant invalide.</summary>
    private static string Broken(string original, string validFake)
    {
        if (original.Length != validFake.Length || !original.All(char.IsAsciiDigit)) return new string('0', Math.Max(1, original.Length));
        var check = (int.Parse(validFake[^2..]) + 1) % 100;
        return validFake[..^2] + check.ToString("00");
    }

    /// <summary>Date AAAA-MM-JJ décalée de ±1…<paramref name="days"/> jours, dans la même année, stable pour une même valeur d'origine.</summary>
    private string? NearDate(string scope, string original, int days)
    {
        if (!DateTime.TryParseExact(original.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)) return null;
        var shift = (int)(Number($"date:{scope}", original) % (2 * days + 1)) - days;
        if (shift == 0) shift = 1;
        var nd = date.AddDays(shift);
        if (nd.Year != date.Year) nd = date.AddDays(-shift);
        return nd.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    private static JsonNode? Text(JsonNode value, Func<string, string> f) =>
        value is JsonValue v && v.TryGetValue<string>(out var s) ? JsonValue.Create(f(s)) : value;

    private static JsonNode Each(JsonNode value, Func<string, string> f) => value switch
    {
        JsonArray a => new JsonArray(a.Select(x => (JsonNode?)JsonValue.Create(f(x?.ToString() ?? ""))).ToArray()),
        _ => Text(value, f)!
    };

    private byte[] Hash(string scope, string value)
    {
        using var h = new System.Security.Cryptography.HMACSHA256(_salt);
        return h.ComputeHash(Encoding.UTF8.GetBytes(scope + "\u0001" + value.Trim().ToUpperInvariant()));
    }

    private long Number(string scope, string value) => (long)(BitConverter.ToUInt64(Hash(scope, value), 0) % 1_000_000_000_000UL);

    private string Code(string scope, string value, int length)
    {
        const string alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789"; // sans 0/O ni 1/I
        var bytes = Hash(scope, value);
        return new string(Enumerable.Range(0, length).Select(i => alphabet[bytes[i] % alphabet.Length]).ToArray());
    }

    /// <summary>Nom fictif prononçable, lettres seules (ex. « Lomaret ») : pas de chiffre, de tiret ni de caractère spécial.</summary>
    private string FakeName(string scope, string value)
    {
        const string cons = "BCDFGHKLMNPRSTVZ", vow = "AEIOU";
        var b = Hash("name:" + scope, value);
        var n = 2 + b[0] % 2; // 2 ou 3 syllabes
        var sb = new StringBuilder();
        for (var i = 0; i < n; i++) { sb.Append(cons[b[1 + 2 * i] % cons.Length]); sb.Append(vow[b[2 + 2 * i] % vow.Length]); }
        if (b[9] % 2 == 0) sb.Append(cons[b[10] % cons.Length]);
        var t = sb.ToString().ToLowerInvariant();
        return char.ToUpperInvariant(t[0]) + t[1..];
    }

    private string Digits(string scope, string value, int length) =>
        (Number(scope, value) % (long)Math.Pow(10, length)).ToString(new string('0', length));
}

// ===================== Règles d'anonymisation =====================

public enum AnonAction
{
    /// <summary>Garder la vraie valeur.</summary>
    Keep,
    /// <summary>Valeur fictive mais valide pour le SPF (n° national, BCE, e-mail, téléphone, noms…).</summary>
    Fake,
    /// <summary>Valeur par défaut, la même pour toutes les lignes.</summary>
    Fixed,
    /// <summary>Nombre aléatoire entre Min et Max, avec Decimals décimales.</summary>
    RandomNumber,
    /// <summary>Texte aléatoire selon un motif (# chiffre, @ lettre, ? lettre ou chiffre ; le reste est recopié).</summary>
    RandomText,
    /// <summary>Nombre proche de la valeur d'origine : ± Spread % (même ordre de grandeur, montants réalistes).</summary>
    RandomNear,
    /// <summary>Zone retirée du fichier.</summary>
    Remove,
    /// <summary>La valeur anonymisée produite par une autre règle (son ID dans Value, ex. « R4 »).</summary>
    SameAs
}

/// <summary>
/// Une règle : pour un type de ligne (person, contact, organisation, fiche ou any) et une zone (jokers * acceptés :
/// « a.* », « 20* », « * »), l'action à appliquer. Une même valeur d'origine donne toujours le même résultat
/// pendant la session (valeurs « aléatoires » stables : doublons et liens conservés).
/// </summary>
public sealed class AnonRule : ObservableObject
{
    private Guid? _resourceId;
    private string? _resourceName;

    /// <summary>Identifiant unique et lisible (R1, R2…) : sert à « Same as rule ».</summary>
    public string? Id { get; set; }
    public bool Enabled { get; set; } = true;
    /// <summary>Ressource visée (null = toutes) : ses règles passent avant les règles générales.</summary>
    public Guid? ResourceId
    {
        get => _resourceId;
        set { if (SetProperty(ref _resourceId, value)) OnPropertyChanged(nameof(Group)); }
    }
    /// <summary>Nom affiché du groupe (titre de la ressource au moment du choix).</summary>
    public string? ResourceName
    {
        get => _resourceName;
        set { if (SetProperty(ref _resourceName, value)) OnPropertyChanged(nameof(Group)); }
    }
    /// <summary>En-tête de groupe dans la fenêtre des règles.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string Group => ResourceId is null ? "All resources" : $"Resource: {ResourceName ?? "?"}";
    /// <summary>person, contact, organisation, fiche ou any.</summary>
    public string Target
    {
        get => _target;
        set { if (SetProperty(ref _target, value)) OnPropertyChanged(nameof(ZoneOptions)); }
    }
    private string _target = "any";
    /// <summary>Zones proposées selon le type de ligne (fenêtre des règles) : fournies par l'écran, pas enregistrées.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public Func<string, IReadOnlyList<Option<string>>>? ZoneLookup
    {
        get => _zoneLookup;
        set { _zoneLookup = value; OnPropertyChanged(nameof(ZoneOptions)); }
    }
    private Func<string, IReadOnlyList<Option<string>>>? _zoneLookup;
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<Option<string>> ZoneOptions => _zoneLookup?.Invoke(Target) ?? Array.Empty<Option<string>>();
    public string Zone { get; set; } = "*";
    public AnonAction Action { get; set; } = AnonAction.Fake;
    /// <summary>Valeur fixe (Fixed) ou motif (RandomText).</summary>
    public string? Value { get; set; }
    public decimal? Min { get; set; }
    public decimal? Max { get; set; }
    public int Decimals { get; set; } = 2;
    /// <summary>RandomNear : écart maximal en % autour de la valeur d'origine (ex. 10 = ±10 %).</summary>
    public decimal? Spread { get; set; }

    public bool Matches(LineKind kind, string path)
    {
        if (!Enabled) return false;
        var target = (Target ?? "any").Trim().ToLowerInvariant();
        var kindOk = target switch
        {
            "any" or "" => true,
            "person" => kind == LineKind.Person,
            "contact" => kind == LineKind.Contact,
            "organisation" or "organization" => kind == LineKind.Organisation,
            "fiche" => kind == LineKind.Fiche,
            _ => false
        };
        if (!kindOk) return false;
        return (Zone ?? "").Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Any(z => System.Text.RegularExpressions.Regex.IsMatch(path, "^" + System.Text.RegularExpressions.Regex.Escape(z).Replace("\\*", ".*") + "$",
                                                                    System.Text.RegularExpressions.RegexOptions.IgnoreCase));
    }
}

/// <summary>Règles d'anonymisation enregistrées dans Data\anonymization.json (communes à tous les types de fiche).</summary>
public static class AnonymizationRules
{
    public static string FilePath => Path.Combine(AppFolders.Data, "anonymization.json");

    /// <summary>Règles par défaut : personnes, contacts et organisations reçoivent des données fictives valides ; montants gardés.</summary>
    public static List<AnonRule> Defaults()
    {
        var list = DefaultList();
        EnsureIds(list);
        return list;
    }

    private static List<AnonRule> DefaultList() => new()
    {
        new() { Target = "person", Zone = "k; fn; ln; i.ssin; i.tin; i.cbein; bd; bp; a.s; a.n", Action = AnonAction.Fake },
        new() { Target = "person", Zone = "a.b", Action = AnonAction.Remove },
        new() { Target = "contact", Zone = "k; fn; ln; e; p.m; p.l", Action = AnonAction.Fake },
        new() { Target = "organisation", Zone = "k; n.*; i.cbein; a.s; a.n", Action = AnonAction.Fake },
        new() { Target = "organisation", Zone = "a.b", Action = AnonAction.Remove },
        new() { Target = "fiche", Zone = "*", Action = AnonAction.Keep, Enabled = true }
    };

    /// <summary>Contenu du fichier : règles + ressources exclues de l'anonymisation (ancien format : liste de règles seule).</summary>
    public sealed class Settings
    {
        public List<AnonRule> Rules { get; set; } = Defaults();
        /// <summary>Ressources (ou fiches) dont l'anonymisation est désactivée : leurs vraies valeurs sont gardées.</summary>
        public List<Guid> Excluded { get; set; } = new();
    }

    /// <summary>Donne un ID unique (R1, R2…) aux règles qui n'en ont pas ou en ont un en double.</summary>
    public static void EnsureIds(IEnumerable<AnonRule> rules)
    {
        var list = rules.ToList();
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var next = list.Select(r => r.Id is { } id && id.Length > 1 && (id[0] is 'R' or 'r') && int.TryParse(id[1..], out var n) ? n : 0).DefaultIfEmpty(0).Max() + 1;
        foreach (var r in list)
            if (string.IsNullOrWhiteSpace(r.Id) || !used.Add(r.Id)) { r.Id = $"R{next++}"; used.Add(r.Id); }
    }

    public static Settings LoadSettings()
    {
        var st = LoadSettingsRaw();
        EnsureIds(st.Rules);
        return st;
    }

    private static Settings LoadSettingsRaw()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var text = File.ReadAllText(FilePath);
                if (text.TrimStart().StartsWith("["))
                    return new Settings { Rules = JsonSerializer.Deserialize<List<AnonRule>>(text, Profile.JsonOptions) ?? Defaults() };
                if (JsonSerializer.Deserialize<Settings>(text, Profile.JsonOptions) is { } st) return st;
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
        return new Settings();
    }

    public static List<AnonRule> Load() => LoadSettings().Rules;

    public static void Save(List<AnonRule> rules, IEnumerable<Guid>? excluded = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(new Settings { Rules = rules, Excluded = excluded?.ToList() ?? new() }, Profile.JsonOptions));
    }
}

// ===================== Registre des clés (d'une année à l'autre) =====================

/// <summary>Une personne ou une organisation déjà déclarée : sa clé et ce qui permet de la reconnaître.</summary>
public sealed class RegistryEntry : ObservableObject
{
    private string _key = "";

    /// <summary>Clé envoyée au SPF (réutilisée les années suivantes). Modifiable dans la fenêtre du registre.</summary>
    public string Key { get => _key; set => SetProperty(ref _key, value?.Trim() ?? ""); }
    /// <summary>person ou organisation.</summary>
    public string Kind { get; set; } = "person";
    public string? Ssin { get; set; }
    public string? Cbe { get; set; }
    public string? FirstName { get; set; }
    public string? LastName { get; set; }
    /// <summary>Nom de l'organisation.</summary>
    public string? Name { get; set; }
    public string? BirthDate { get; set; }
    public string? PostalCode { get; set; }
    public int FirstYear { get; set; }
    public int LastYear { get; set; }
    /// <summary>Types de fiche où elle a été déclarée (281.10, 281.50…).</summary>
    public List<string> Formats { get; set; } = new();

    [System.Text.Json.Serialization.JsonIgnore]
    public string Display => Kind == "organisation" ? Name ?? "" : $"{LastName} {FirstName}".Trim();
    [System.Text.Json.Serialization.JsonIgnore]
    public string Identifier => Ssin ?? Cbe ?? "—";
    [System.Text.Json.Serialization.JsonIgnore]
    public string Years => FirstYear == LastYear ? $"{FirstYear}" : $"{FirstYear}–{LastYear}";
    [System.Text.Json.Serialization.JsonIgnore]
    public string FormatsLabel => string.Join(", ", Formats);
}

/// <summary>
/// Registre des clés (Data\registry.json) : à l'export, chaque personne et organisation y est notée avec sa clé ;
/// à la génération suivante, la même personne / société reçoit la même clé (le SPF la reconnaît d'une année à l'autre).
/// Reconnaissance : n° national, puis n° BCE, puis nom + prénom + date de naissance, puis nom + prénom (ou nom de
/// l'organisation) s'il n'y a qu'une seule correspondance. En cas de doute, la clé n'est pas reprise (avertissement).
/// </summary>
public sealed class KeyRegistry
{
    public static string DefaultPath => System.IO.Path.Combine(AppFolders.Data, "registry.json");
    public string Path { get; }
    public List<RegistryEntry> Entries { get; private set; } = new();

    public KeyRegistry(string path) => Path = path;

    public static KeyRegistry Load(string? path = null)
    {
        var reg = new KeyRegistry(path ?? DefaultPath);
        try
        {
            if (File.Exists(reg.Path))
                reg.Entries = JsonSerializer.Deserialize<List<RegistryEntry>>(File.ReadAllText(reg.Path), Profile.JsonOptions) ?? new();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
        return reg;
    }

    public void Save()
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
        File.WriteAllText(Path, JsonSerializer.Serialize(Entries, Profile.JsonOptions));
    }

    /// <summary>Identité d'une ligne ressource (personne ou organisation), null pour les autres.</summary>
    private static RegistryEntry? IdentityOf(GeneratedLine l)
    {
        string? S(params string[] path)
        {
            JsonNode? n = l.Json;
            foreach (var p in path) n = n is JsonObject o ? o[p] : null;
            return n switch { JsonArray a => string.Join(" ", a.Select(x => x?.ToString())), null => null, _ => n.ToString() } is { Length: > 0 } v ? v : null;
        }
        string? Digits(string? v) => v is null ? null : new string(v.Where(char.IsAsciiDigit).ToArray()) is { Length: > 0 } d ? d : null;
        if (l.Kind == LineKind.Person)
            return new RegistryEntry { Kind = "person", Ssin = Digits(S("i", "ssin")), Cbe = Digits(S("i", "cbein")), FirstName = S("fn"), LastName = S("ln"),
                                       BirthDate = S("bd"), PostalCode = S("a", "p") };
        if (l.Kind == LineKind.Organisation)
            return new RegistryEntry { Kind = "organisation", Cbe = Digits(S("i", "cbein")),
                                       Name = (l.Json["n"] as JsonObject)?.Select(kv => kv.Value?.ToString()).FirstOrDefault(v => !string.IsNullOrEmpty(v)),
                                       PostalCode = S("a", "p") };
        return null;
    }

    private static string N(string? v) => ValueConverter.Normalize(v ?? "");

    /// <summary>Entrée du registre correspondant à l'identité, ou null (avec la raison si c'est ambigu).</summary>
    public RegistryEntry? Find(RegistryEntry id, out string? ambiguity)
    {
        ambiguity = null;
        var same = Entries.Where(e => e.Kind == id.Kind).ToList();
        if (id.Ssin != null && same.FirstOrDefault(e => e.Ssin == id.Ssin) is { } bySsin) return bySsin;
        if (id.Cbe != null && same.FirstOrDefault(e => e.Cbe == id.Cbe) is { } byCbe) return byCbe;
        List<RegistryEntry> byName = id.Kind == "organisation"
            ? same.Where(e => N(e.Name).Length > 0 && N(e.Name) == N(id.Name)).ToList()
            : same.Where(e => N(e.LastName).Length > 0 && N(e.LastName) == N(id.LastName) && N(e.FirstName) == N(id.FirstName)).ToList();
        // Un identifiant différent des deux côtés : ce n'est pas la même personne
        byName = byName.Where(e => !(e.Ssin != null && id.Ssin != null && e.Ssin != id.Ssin) && !(e.Cbe != null && id.Cbe != null && e.Cbe != id.Cbe)).ToList();
        if (id.BirthDate != null && byName.Where(e => e.BirthDate == id.BirthDate).ToList() is { Count: 1 } byBirth) return byBirth[0];
        if (byName.Count > 1 && id.PostalCode != null && byName.Where(e => e.PostalCode == id.PostalCode).ToList() is { Count: 1 } byPc) return byPc[0];
        if (byName.Count == 1) return byName[0];
        if (byName.Count > 1) ambiguity = $"{byName.Count} entries named \"{id.Display}\" in the key registry and nothing to tell them apart (no national / company number)";
        return null;
    }

    /// <summary>
    /// Génération : reprend les clés du registre pour les personnes et organisations reconnues (fiches mises à jour).
    /// Retourne le nombre de clés reprises.
    /// </summary>
    public int Apply(GenerationResult result)
    {
        if (result.Anonymized) return 0;
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        var used = 0;
        foreach (var l in result.Lines.Where(l => l.Kind is LineKind.Person or LineKind.Organisation && l.Key != null))
        {
            var id = IdentityOf(l)!;
            var e = Find(id, out var amb);
            if (amb != null) { l.Warnings.Add($"Key not reused: {amb}"); continue; }
            if (e is null || e.Key == l.Key || string.IsNullOrEmpty(e.Key)) continue;
            // La clé du registre est déjà prise par une autre ligne de ce fichier : on ne fusionne pas sans le dire
            if (result.Lines.Any(o => !ReferenceEquals(o, l) && o.Key == e.Key && o.Kind != LineKind.Fiche))
            { l.Warnings.Add($"Key \"{e.Key}\" of the registry is already used by another line: kept \"{l.Key}\""); continue; }
            map[l.Key!] = e.Key;
            l.Warnings.Add($"Key \"{e.Key}\" reused from the key registry ({e.Years}) instead of \"{l.Key}\"");
            l.Json["k"] = e.Key;
            used++;
        }
        if (map.Count == 0) return 0;
        // Références des fiches (b, d…) vers les clés remplacées
        foreach (var f in result.Lines.Where(l => l.Kind == LineKind.Fiche))
            foreach (var (prop, node) in f.Json.ToList())
                if (prop != "k" && node is JsonValue v && v.TryGetValue<string>(out var s) && map.TryGetValue(s, out var nk))
                    f.Json[prop] = nk;
        return used;
    }

    /// <summary>Export : note (ou met à jour) chaque personne et organisation exportée avec sa clé.</summary>
    public int Register(GenerationResult result, int year, string format)
    {
        if (result.Anonymized) return 0;
        var added = 0;
        foreach (var l in result.Lines.Where(l => l.Kind is LineKind.Person or LineKind.Organisation && l.Key != null && !l.HasErrors))
        {
            var id = IdentityOf(l)!;
            var e = Entries.FirstOrDefault(x => x.Key == l.Key && x.Kind == id.Kind) ?? Find(id, out _);
            if (e is null)
            {
                e = id;
                e.Key = l.Key!;
                e.FirstYear = year;
                Entries.Add(e);
                added++;
            }
            else
            {
                // Complète ce qui manquait (ex. n° national connu cette année)
                e.Ssin ??= id.Ssin; e.Cbe ??= id.Cbe; e.BirthDate ??= id.BirthDate;
                e.FirstName ??= id.FirstName; e.LastName ??= id.LastName; e.Name ??= id.Name; e.PostalCode = id.PostalCode ?? e.PostalCode;
                if (e.FirstYear == 0 || year < e.FirstYear) e.FirstYear = year;
            }
            if (year > e.LastYear) e.LastYear = year;
            if (!e.Formats.Contains(format)) e.Formats.Add(format);
        }
        return added;
    }
}
