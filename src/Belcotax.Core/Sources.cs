// Sources de données : lecteurs CSV et Excel (.xlsx) sans dépendance
using System.Globalization;
using System.IO.Compression;
using System.Text.Json.Serialization;
using System.Text;
using System.Xml;

namespace Belcotax.Core;

// ===================== Readers =====================

/// <summary>Une grille de cellules (texte) : base commune CSV / feuille Excel.</summary>
public sealed class CellGrid
{
    private readonly List<string?[]> _rows = new();
    public int RowCount => _rows.Count;
    public int ColumnCount { get; private set; }

    public void Set(int row, int col, string? value)
    {
        while (_rows.Count <= row) _rows.Add(Array.Empty<string?>());
        var r = _rows[row];
        if (r.Length <= col) { Array.Resize(ref r, col + 1); _rows[row] = r; }
        r[col] = value;
        if (col + 1 > ColumnCount) ColumnCount = col + 1;
    }

    public void AddRow(IReadOnlyList<string?> values)
    {
        var row = _rows.Count;
        _rows.Add(Array.Empty<string?>());
        for (var c = 0; c < values.Count; c++) Set(row, c, values[c]);
    }

    /// <summary>Indices 0-based.</summary>
    public string? Get(int row, int col) =>
        row >= 0 && row < _rows.Count && col >= 0 && col < _rows[row].Length ? _rows[row][col] : null;

    public bool IsRowEmpty(int row) =>
        row >= _rows.Count || _rows[row].All(string.IsNullOrWhiteSpace);
}

public static class CellAddress
{
    /// <summary>"B4" → (3, 1) en 0-based.</summary>
    public static bool TryParse(string address, out int row, out int col)
    {
        row = col = -1;
        var a = address.Trim().Replace("$", "").ToUpperInvariant();
        var i = 0;
        var c = 0;
        while (i < a.Length && a[i] is >= 'A' and <= 'Z') { c = c * 26 + (a[i] - 'A' + 1); i++; }
        if (i == 0 || i == a.Length || !int.TryParse(a[i..], out var r) || r < 1) return false;
        row = r - 1;
        col = c - 1;
        return true;
    }

    public static string ColumnLetter(int col)
    {
        var s = "";
        for (col++; col > 0; col = (col - 1) / 26) s = (char)('A' + (col - 1) % 26) + s;
        return s;
    }
}

// ===================== Progress =====================

/// <summary>Avancement d'un traitement long : fraction 0..1 et étape en cours.</summary>
public readonly record struct WorkProgress(double Fraction, string? Step);

/// <summary>
/// Remonte l'avancement d'un traitement découpé en étapes (« Reading the sheet », « Validating »…) et
/// vérifie l'annulation. Les remontées sont espacées (≈ 200 par étape) pour ne pas saturer l'interface.
/// Une étape couvre une plage [from, to] de la plage du reporter ; Sub() crée un reporter pour une sous-plage.
/// </summary>
public sealed class ProgressReporter
{
    private readonly IProgress<WorkProgress>? _progress;
    private readonly double _base, _scale;
    private double _from, _to;
    private string? _step;
    private long _total = 1, _every = 1, _next;

    public CancellationToken Token { get; }

    public ProgressReporter(IProgress<WorkProgress>? progress, CancellationToken token = default) : this(progress, token, 0, 1) { }

    private ProgressReporter(IProgress<WorkProgress>? progress, CancellationToken token, double @base, double scale)
    {
        _progress = progress;
        Token = token;
        _base = @base;
        _scale = scale;
    }

    /// <summary>Sous-plage [from, to] (fractions de la plage de ce reporter).</summary>
    public ProgressReporter Sub(double from, double to) => new(_progress, Token, _base + _scale * from, _scale * (to - from));

    /// <summary>Commence une étape de <paramref name="total"/> unités (lignes, octets…) couvrant [from, to].</summary>
    public void Phase(string step, double from, double to, long total)
    {
        Token.ThrowIfCancellationRequested();
        (_step, _from, _to, _total) = (step, from, to, Math.Max(1, total));
        _every = Math.Max(1, _total / 200);
        _next = _every;
        Report(from);
    }

    /// <summary><paramref name="done"/> unités traitées dans l'étape en cours.</summary>
    public void Tick(long done)
    {
        if (done < _next) return;
        Token.ThrowIfCancellationRequested();
        _next = done + _every;
        Report(_from + (_to - _from) * Math.Min(1.0, (double)done / _total));
    }

    private void Report(double fraction) => _progress?.Report(new WorkProgress(_base + _scale * fraction, _step));
}

/// <summary>Flux en lecture qui signale le nombre d'octets lus (avancement du chargement d'un fichier).</summary>
internal sealed class ProgressStream : Stream
{
    private readonly Stream _inner;
    private readonly ProgressReporter _progress;
    private long _read;

    public ProgressStream(Stream inner, ProgressReporter progress) { _inner = inner; _progress = progress; }

    public override int Read(byte[] buffer, int offset, int count)
    {
        var n = _inner.Read(buffer, offset, count);
        _read += n;
        _progress.Tick(_read);
        return n;
    }

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => _inner.Length;
    public override long Position { get => _read; set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    protected override void Dispose(bool disposing) { if (disposing) _inner.Dispose(); base.Dispose(disposing); }
}

public static class CsvReader
{
    public static (CellGrid CellGrid, char Delimiter, Encoding Encoding) Read(string path, char? delimiter = null, string? encodingName = null,
                                                                            ProgressReporter? progress = null)
    {
        progress?.Phase("Reading the file", 0, 0.05, 1);
        var bytes = ReadShared(path);
        var encoding = encodingName is { Length: > 0 } ? GetEncoding(encodingName) : Detect(bytes);
        var text = encoding.GetString(bytes);
        if (text.Length > 0 && text[0] == '﻿') text = text[1..];
        var delim = delimiter ?? DetectDelimiter(text);
        return (Parse(text, delim, progress), delim, encoding);
    }

    public static CellGrid Parse(string text, char delim, ProgressReporter? progress = null)
    {
        progress?.Phase("Reading the rows", 0.05, 1, text.Length);
        var grid = new CellGrid();
        var row = new List<string?>();
        var field = new StringBuilder();
        var inQuotes = false;

        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (inQuotes)
            {
                if (ch == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"') { field.Append('"'); i++; }
                    else inQuotes = false;
                }
                else field.Append(ch);
            }
            else if (ch == '"' && field.Length == 0) inQuotes = true;
            else if (ch == delim) { row.Add(field.ToString()); field.Clear(); }
            else if (ch is '\r' or '\n')
            {
                if (ch == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                row.Add(field.ToString()); field.Clear();
                grid.AddRow(row); row = new List<string?>();
                progress?.Tick(i);
            }
            else field.Append(ch);
        }
        if (field.Length > 0 || row.Count > 0) { row.Add(field.ToString()); grid.AddRow(row); }
        return grid;
    }

    private static char DetectDelimiter(string text)
    {
        var sample = string.Join("\n", text.Split('\n').Take(20));
        var candidates = new[] { ';', ',', '\t', '|' };
        // Le séparateur le plus présent ET le plus régulier d'une ligne à l'autre
        return candidates
            .Select(c => (c, counts: sample.Split('\n').Where(l => l.Length > 0).Select(l => l.Count(x => x == c)).ToList()))
            .Where(x => x.counts.Count > 0 && x.counts[0] > 0)
            .OrderByDescending(x => x.counts.Count(n => n == x.counts[0]))
            .ThenByDescending(x => x.counts[0])
            .Select(x => x.c)
            .DefaultIfEmpty(';')
            .First();
    }

    private static Encoding Detect(byte[] bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF) return new UTF8Encoding(false);
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE) return Encoding.Unicode;
        try { new UTF8Encoding(false, true).GetString(bytes); return new UTF8Encoding(false); }
        catch (DecoderFallbackException) { return GetEncoding("windows-1252"); } // export Excel « CSV (séparateur : point-virgule) »
    }

    public static Encoding GetEncoding(string name)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(name);
    }

    internal static byte[] ReadShared(string path)
    {
        // FileShare.ReadWrite : le fichier peut rester ouvert dans Excel
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var ms = new MemoryStream();
        fs.CopyTo(ms);
        return ms.ToArray();
    }
}

/// <summary>Lecteur .xlsx minimal (Open XML) : valeurs, textes partagés, formules (valeur en cache), dates.</summary>
public sealed class XlsxWorkbook
{
    private readonly Dictionary<string, string> _sheetPaths = new();
    private readonly Dictionary<string, CellGrid> _cache = new();
    private readonly List<string> _shared = new();
    private readonly HashSet<int> _dateStyles = new();
    private readonly byte[] _bytes;
    private readonly bool _date1904;

    public IReadOnlyList<string> SheetNames { get; }

    public XlsxWorkbook(string path, ProgressReporter? progress = null)
    {
        progress?.Phase("Opening the workbook", 0, 0.02, 1);
        _bytes = CsvReader.ReadShared(path);
        using var zip = Open();

        var rels = new Dictionary<string, string>();
        var relsDoc = Load(zip, "xl/_rels/workbook.xml.rels");
        if (relsDoc != null)
            foreach (XmlElement r in relsDoc.GetElementsByTagName("Relationship"))
            {
                var target = r.GetAttribute("Target").Replace('\\', '/');
                target = target.StartsWith('/') ? target.TrimStart('/') : "xl/" + target;
                rels[r.GetAttribute("Id")] = target;
            }

        var wb = Load(zip, "xl/workbook.xml") ?? throw new InvalidDataException("This file is not a valid .xlsx workbook");
        var names = new List<string>();
        foreach (XmlElement s in wb.GetElementsByTagName("sheet"))
        {
            var rid = s.GetAttribute("id", "http://schemas.openxmlformats.org/officeDocument/2006/relationships");
            if (rels.TryGetValue(rid, out var p)) { _sheetPaths[s.GetAttribute("name")] = p; names.Add(s.GetAttribute("name")); }
        }
        SheetNames = names;
        _date1904 = wb.GetElementsByTagName("workbookPr").OfType<XmlElement>().Any(e => e.GetAttribute("date1904") is "1" or "true");

        var sst = Load(zip, "xl/sharedStrings.xml", progress?.Sub(0.02, 0.9), "Reading the shared texts");
        if (sst != null)
        {
            var items = sst.GetElementsByTagName("si");
            progress?.Phase("Reading the shared texts", 0.9, 1, items.Count);
            foreach (XmlElement si in items)
            {
                _shared.Add(TextOf(si));
                progress?.Tick(_shared.Count);
            }
        }

        LoadDateStyles(Load(zip, "xl/styles.xml"));
    }

    public CellGrid GetSheet(string name, ProgressReporter? progress = null)
    {
        if (_cache.TryGetValue(name, out var g)) return g;
        if (!_sheetPaths.TryGetValue(name, out var path)) throw new KeyNotFoundException($"Sheet not found: {name}");

        g = new CellGrid();
        using var zip = Open();
        var doc = Load(zip, path, progress?.Sub(0, 0.75), $"Reading sheet \"{name}\"") ?? throw new InvalidDataException($"Unreadable sheet: {name}");
        var autoRow = 0;
        var rows = doc.GetElementsByTagName("row");
        progress?.Phase($"Reading the cells of \"{name}\"", 0.75, 1, rows.Count);
        var done = 0;
        foreach (XmlElement row in rows)
        {
            progress?.Tick(++done);
            var r = int.TryParse(row.GetAttribute("r"), out var rn) ? rn - 1 : autoRow;
            autoRow = r + 1;
            var autoCol = 0;
            foreach (XmlElement c in row.ChildNodes.OfType<XmlElement>().Where(e => e.LocalName == "c"))
            {
                var col = CellAddress.TryParse(c.GetAttribute("r"), out _, out var cc) ? cc : autoCol;
                autoCol = col + 1;
                g.Set(r, col, CellValue(c));
            }
        }
        _cache[name] = g;
        return g;
    }

    private string? CellValue(XmlElement c)
    {
        var t = c.GetAttribute("t");
        var v = c.ChildNodes.OfType<XmlElement>().FirstOrDefault(e => e.LocalName == "v")?.InnerText;
        switch (t)
        {
            case "s": return int.TryParse(v, out var i) && i < _shared.Count ? _shared[i] : v;
            case "inlineStr":
                var isEl = c.ChildNodes.OfType<XmlElement>().FirstOrDefault(e => e.LocalName == "is");
                return isEl is null ? null : TextOf(isEl);
            case "b": return v == "1" ? "VRAI" : "FAUX";
            case "e": return null; // #N/A, #DIV/0!…
            case "str": return v;
        }
        if (v is null) return null;
        // Nombre : date si le style de la cellule est un format date
        if (int.TryParse(c.GetAttribute("s"), out var style) && _dateStyles.Contains(style) &&
            double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var serial) && serial is > 0 and < 2958466)
        {
            var date = (_date1904 ? new DateTime(1904, 1, 1) : new DateTime(1899, 12, 30)).AddDays(Math.Floor(serial));
            return date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }
        return v;
    }

    private void LoadDateStyles(XmlDocument? styles)
    {
        if (styles is null) return;
        var custom = new Dictionary<int, string>();
        foreach (XmlElement nf in styles.GetElementsByTagName("numFmt"))
            if (int.TryParse(nf.GetAttribute("numFmtId"), out var id)) custom[id] = nf.GetAttribute("formatCode");

        static bool IsDateFormat(string f)
        {
            // Retire les parties entre guillemets / crochets puis cherche j/m/a/d/y
            var clean = System.Text.RegularExpressions.Regex.Replace(f, "\"[^\"]*\"|\\[[^\\]]*\\]|\\\\.", "");
            return clean.IndexOfAny(new[] { 'd', 'y', 'j', 'a' }) >= 0 || (clean.Contains('m') && !clean.Contains('0') && !clean.Contains('#'));
        }

        var cellXfs = styles.GetElementsByTagName("cellXfs").OfType<XmlElement>().FirstOrDefault();
        if (cellXfs is null) return;
        var index = 0;
        foreach (XmlElement xf in cellXfs.ChildNodes.OfType<XmlElement>().Where(e => e.LocalName == "xf"))
        {
            if (int.TryParse(xf.GetAttribute("numFmtId"), out var fid) &&
                (fid is >= 14 and <= 22 or >= 45 and <= 47 || (custom.TryGetValue(fid, out var code) && IsDateFormat(code))))
                _dateStyles.Add(index);
            index++;
        }
    }

    private ZipArchive Open() => new(new MemoryStream(_bytes), ZipArchiveMode.Read);

    private static XmlDocument? Load(ZipArchive zip, string path, ProgressReporter? progress = null, string? step = null)
    {
        var entry = zip.GetEntry(path) ?? zip.Entries.FirstOrDefault(e => e.FullName.Equals(path, StringComparison.OrdinalIgnoreCase));
        if (entry is null) return null;
        var doc = new XmlDocument { XmlResolver = null };
        progress?.Phase(step ?? "Reading", 0, 1, entry.Length);
        using var s = progress is null ? entry.Open() : new ProgressStream(entry.Open(), progress);
        using var reader = XmlReader.Create(s, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        doc.Load(reader);
        return doc;
    }

    private static string TextOf(XmlElement el)
    {
        // Ignore les annotations phonétiques (rPh), concatène les runs
        var sb = new StringBuilder();
        foreach (XmlElement t in el.GetElementsByTagName("t"))
            if (t.ParentNode?.LocalName != "rPh") sb.Append(t.InnerText);
        return sb.ToString();
    }
}

// ===================== DataSource =====================

public enum SourceKind { Csv, Excel }

/// <summary>Définition d'une source dans le profil (sérialisée).</summary>
public sealed class SourceDefinition
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "Source";
    public string Path { get; set; } = "";
    public SourceKind Kind { get; set; }
    /// <summary>Excel : nom de la feuille contenant le tableau.</summary>
    public string? Sheet { get; set; }
    /// <summary>Numéro (1-based) de la ligne d'en-têtes. 0 = pas d'en-têtes (colonnes A, B, C…).</summary>
    public int HeaderRow { get; set; } = 1;
    /// <summary>Première ligne de données (1-based). null = la ligne qui suit les en-têtes.</summary>
    public int? FirstDataRow { get; set; }
    /// <summary>Dernière ligne de données (1-based), ex. pour s'arrêter avant une ligne de totaux. null = jusqu'à la fin.</summary>
    public int? LastDataRow { get; set; }
    /// <summary>CSV : séparateur forcé (vide = détection automatique).</summary>
    public string? Delimiter { get; set; }
    /// <summary>CSV : encodage forcé (vide = détection automatique).</summary>
    public string? Encoding { get; set; }

    public static SourceKind KindFromPath(string path) =>
        System.IO.Path.GetExtension(path).ToLowerInvariant() is ".xlsx" or ".xlsm" ? SourceKind.Excel : SourceKind.Csv;
}

/// <summary>Une source chargée en mémoire, prête pour le mapping.</summary>
public sealed class LoadedSource
{
    public SourceDefinition Definition { get; }
    public IReadOnlyList<string> Columns { get; }
    /// <summary>Lignes de données (0-based dans la grille).</summary>
    public IReadOnlyList<int> DataRows { get; }
    public IReadOnlyList<string> Sheets { get; }
    public string Info { get; }

    private readonly CellGrid _grid;
    private readonly XlsxWorkbook? _workbook;
    private readonly Dictionary<string, int> _colIndex;      // libellé « C · Brut » → index
    private readonly Dictionary<string, int> _headerIndex;   // en-tête « Brut » → index (configurations existantes)

    /// <summary>Séparateur entre la lettre de colonne et l'en-tête dans les libellés.</summary>
    public const string LabelSeparator = " · ";

    private LoadedSource(SourceDefinition def, CellGrid grid, XlsxWorkbook? wb, string info)
    {
        Definition = def;
        _grid = grid;
        _workbook = wb;
        Info = info;
        Sheets = wb?.SheetNames ?? Array.Empty<string>();

        var header = def.HeaderRow - 1;
        var first = def.FirstDataRow is int f && f > 0 ? f - 1 : Math.Max(header + 1, 0);
        var last = def.LastDataRow is int l && l > 0 ? Math.Min(l - 1, grid.RowCount - 1) : grid.RowCount - 1;

        // Libellé de colonne = lettre + en-tête : « C · Brut » (ou « C » sans en-tête)
        var cols = new List<string>();
        _headerIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var c = 0; c < grid.ColumnCount; c++)
        {
            var name = header >= 0 ? CleanHeader(grid.Get(header, c)) : null;
            var letter = CellAddress.ColumnLetter(c);
            cols.Add(string.IsNullOrWhiteSpace(name) ? letter : letter + LabelSeparator + name);
            if (!string.IsNullOrWhiteSpace(name)) _headerIndex.TryAdd(name, c);
        }
        // Retire les colonnes sans en-tête et vides en fin de tableau
        while (cols.Count > 0 && !cols[^1].Contains(LabelSeparator) &&
               Enumerable.Range(first, Math.Max(0, last - first + 1)).All(r => string.IsNullOrWhiteSpace(grid.Get(r, cols.Count - 1))))
            cols.RemoveAt(cols.Count - 1);
        Columns = cols;
        _colIndex = cols.Select((c, i) => (c, i)).ToDictionary(x => x.c, x => x.i, StringComparer.OrdinalIgnoreCase);

        DataRows = Enumerable.Range(first, Math.Max(0, last - first + 1)).Where(r => !grid.IsRowEmpty(r)).ToList();
    }

    public static LoadedSource Load(SourceDefinition def, ProgressReporter? progress = null)
    {
        if (!File.Exists(def.Path)) throw new FileNotFoundException($"File not found: {def.Path}");
        if (def.Kind == SourceKind.Excel)
        {
            if (Path.GetExtension(def.Path).Equals(".xls", StringComparison.OrdinalIgnoreCase))
                throw new NotSupportedException(".xls format (Excel 97-2003) is not supported: save the file as .xlsx");
            var wb = new XlsxWorkbook(def.Path, progress?.Sub(0, 0.3));
            if (wb.SheetNames.Count == 0) throw new InvalidDataException("The workbook contains no sheet");
            if (def.Sheet is null || !wb.SheetNames.Contains(def.Sheet)) def.Sheet = wb.SheetNames[0];
            return new LoadedSource(def, wb.GetSheet(def.Sheet, progress?.Sub(0.3, 1)), wb, $"Excel, sheet \"{def.Sheet}\"");
        }
        var (grid, delim, enc) = CsvReader.Read(def.Path, def.Delimiter is { Length: > 0 } d ? (d == "\\t" ? '\t' : d[0]) : null, def.Encoding, progress);
        return new LoadedSource(def, grid, null, $"CSV, delimiter \"{(delim == '\t' ? "tab" : delim.ToString())}\", encoding {enc.WebName}");
    }

    /// <summary>
    /// Retrouve une colonne : libellé exact (« C · Brut »), puis en-tête (« Brut », même si la colonne a bougé),
    /// puis lettre (« C », ou la lettre d'un libellé dont l'en-tête a changé).
    /// </summary>
    /// <summary>
    /// En-tête sur une seule ligne : retours à la ligne (Alt+Entrée dans Excel), tabulations et espaces multiples
    /// remplacés par un seul espace — « Montant\nbrut » devient « Montant brut ».
    /// </summary>
    public static string? CleanHeader(string? header) =>
        header is null ? null : System.Text.RegularExpressions.Regex.Replace(header, @"[\s\u00A0]+", " ").Trim();

    public int? ColumnIndex(string column)
    {
        // Même nettoyage que les en-têtes : une configuration enregistrée avec un retour à la ligne est retrouvée
        var c = CleanHeader(column) ?? "";
        if (_colIndex.TryGetValue(c, out var i)) return i;
        var sep = c.IndexOf(LabelSeparator, StringComparison.Ordinal);
        var header = sep >= 0 ? c[(sep + LabelSeparator.Length)..] : c;
        if (_headerIndex.TryGetValue(header, out i)) return i;
        var letter = sep >= 0 ? c[..sep] : c;
        if (System.Text.RegularExpressions.Regex.IsMatch(letter, "^[A-Za-z]{1,3}$") && CellAddress.TryParse(letter + "1", out _, out var col))
            return col;
        return null;
    }

    /// <summary>Valeur de la colonne pour la ligne en cours (ex. colonne C → C2, C3, C4…).</summary>
    public string? Value(int row, string column) =>
        ColumnIndex(column) is int c ? _grid.Get(row, c)?.Trim() : null;

    public bool HasColumn(string column) => ColumnIndex(column) != null;

    /// <summary>Libellé actuel d'une colonne enregistrée (ex. « Brut » → « C · Brut »).</summary>
    public string? LabelOf(string column) =>
        ColumnIndex(column) is int c ? (c < Columns.Count ? Columns[c] : CellAddress.ColumnLetter(c)) : null;

    /// <summary>En-tête seul d'un libellé : « C · Brut » → « Brut ».</summary>
    public static string HeaderOf(string label)
    {
        var sep = label.IndexOf(LabelSeparator, StringComparison.Ordinal);
        return sep >= 0 ? label[(sep + LabelSeparator.Length)..] : label;
    }

    /// <summary>Numéro de ligne tel que vu dans Excel / un éditeur (1-based).</summary>
    public static int DisplayRow(int row) => row + 1;

    /// <summary>Cellule fixe : "B4" (feuille de la source) ou "Feuil2!B4".</summary>
    public string? Cell(string address)
    {
        var sheet = Definition.Sheet;
        var a = address.Trim();
        var bang = a.LastIndexOf('!');
        if (bang > 0) { sheet = a[..bang].Trim('\'', ' '); a = a[(bang + 1)..]; }
        if (!CellAddress.TryParse(a, out var r, out var c)) throw new FormatException($"Invalid cell address: {address}");
        var grid = bang > 0 && _workbook != null ? _workbook.GetSheet(sheet!) : _grid;
        return grid.Get(r, c)?.Trim();
    }

    /// <summary>Premières lignes pour l'aperçu (en-têtes = Columns).</summary>
    public IEnumerable<(int Row, string?[] Values)> Preview(int max) =>
        DataRows.Take(max).Select(r => (r, Columns.Select((_, c) => _grid.Get(r, c)).ToArray()));
}
