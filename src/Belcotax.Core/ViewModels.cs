// Logique de l'interface (MVVM) : indépendante de WPF, testable sur toute plateforme
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Data;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using System.Text.Json;
using System.Windows.Input;

namespace Belcotax.Core;

// ===================== Infrastructure =====================

public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    protected bool SetProperty<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(name);
        return true;
    }
}

public sealed class RelayCommand : ICommand
{
    private readonly Action<object?> _execute;
    private readonly Func<object?, bool>? _canExecute;

    public RelayCommand(Action execute, Func<bool>? canExecute = null)
        : this(_ => execute(), canExecute is null ? null : _ => canExecute()) { }

    public RelayCommand(Action<object?> execute, Func<object?, bool>? canExecute = null)
    {
        _execute = execute;
        _canExecute = canExecute;
    }

    public event EventHandler? CanExecuteChanged;
    public bool CanExecute(object? parameter) => _canExecute?.Invoke(parameter) ?? true;
    public void Execute(object? parameter) => _execute(parameter);
    public void Refresh() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}

/// <summary>Élément de liste déroulante : valeur + libellé affiché.</summary>
public sealed record Option<T>(T Value, string Label)
{
    public override string ToString() => Label;
}

/// <summary>
/// Exécute un traitement long hors du fil de l'interface, avec barre de progression et bouton Annuler.
/// Les traitements passent l'un après l'autre. <paramref name="onDone"/> s'exécute sur le fil de l'interface
/// avant le traitement suivant. Retourne null si l'utilisateur a annulé.
/// </summary>
public interface IBusyRunner
{
    /// <param name="modal">true : fenêtre de progression qui bloque l'écran ; false : progression dans la barre d'état, l'écran reste utilisable.</param>
    Task<T?> RunBusyAsync<T>(string title, Func<ProgressReporter, T> work, Action<T>? onDone = null, bool modal = true) where T : class;
}

/// <summary>Services propres à la plateforme (implémentés par l'application WPF).</summary>
public interface IDialogService
{
    string? OpenFile(string title, string filter);
    string? SaveFile(string title, string filter, string defaultName);
    void Error(string message);
    void Info(string message);
    bool Confirm(string message);
    void CopyToClipboard(string text);
    /// <summary>Ouvre un dossier dans l'explorateur de fichiers.</summary>
    void OpenFolder(string path);
}

/// <summary>
/// Dossier des données de l'application : préférences (settings.json), configurations par format (configs\),
/// codes pays (countries.json), ressources partagées (shared-resources.json) et zips des schémas du SPF.
/// Par défaut « Data » à côté de BelcotaxStudio.exe (application portable : on copie le dossier, tout suit).
/// Si le dossier du .exe n'est pas accessible en écriture (ex. Program Files) : %AppData%\BelcotaxStudio.
/// La variable d'environnement BELCOTAX_DATA permet d'imposer un autre dossier (tests).
/// </summary>
public static class AppFolders
{
    private static readonly Lazy<string> _data = new(Resolve);

    public static string Data => _data.Value;

    /// <summary>Le dossier Data est à côté du .exe (sinon : AppData).</summary>
    public static bool IsPortable => string.Equals(Path.GetFullPath(Data).TrimEnd(Path.DirectorySeparatorChar),
                                                   Path.GetFullPath(PortableFolder).TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase);

    public static string PortableFolder => Path.Combine(AppContext.BaseDirectory, "Data");

    /// <summary>Ancien emplacement (versions précédentes) : %AppData%\BelcotaxStudio.</summary>
    public static string LegacyFolder
    {
        get
        {
            // GetFolderPath renvoie "" si le dossier n'existe pas : jamais de chemin relatif au dossier courant
            var root = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.Create);
            if (string.IsNullOrEmpty(root)) root = Path.GetTempPath();
            return Path.Combine(root, "BelcotaxStudio");
        }
    }

    private static string Resolve()
    {
        if (Environment.GetEnvironmentVariable("BELCOTAX_DATA") is { Length: > 0 } forced)
        {
            Directory.CreateDirectory(forced);
            return forced;
        }
        if (IsWritable(PortableFolder))
        {
            Migrate(LegacyFolder, PortableFolder);
            return PortableFolder;
        }
        return LegacyFolder;
    }

    private static bool IsWritable(string folder)
    {
        try
        {
            Directory.CreateDirectory(folder);
            var probe = Path.Combine(folder, $".write-test-{Guid.NewGuid():N}");
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException) { return false; }
    }

    /// <summary>
    /// Premier lancement avec le dossier Data : reprend les préférences et configurations de l'ancien emplacement
    /// (copie, l'ancien dossier n'est pas touché). Ne fait rien si Data contient déjà des préférences.
    /// </summary>
    public static bool Migrate(string legacy, string data)
    {
        if (!Directory.Exists(legacy) || File.Exists(Path.Combine(data, "settings.json"))) return false;
        if (!File.Exists(Path.Combine(legacy, "settings.json")) && !Directory.Exists(Path.Combine(legacy, "configs"))) return false;
        try
        {
            foreach (var file in Directory.EnumerateFiles(legacy, "*", SearchOption.AllDirectories))
            {
                var target = Path.Combine(data, Path.GetRelativePath(legacy, file));
                if (File.Exists(target)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(file, target);
            }
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Chemin enregistré dans les préférences : relatif s'il est dans Data (le dossier peut être déplacé).</summary>
    public static string ToStored(string path)
    {
        var full = Path.GetFullPath(path);
        var rel = Path.GetRelativePath(Data, full);
        return rel.StartsWith("..") || Path.IsPathRooted(rel) ? full : rel;
    }

    /// <summary>Chemin réel d'un chemin enregistré (relatif = dans Data).</summary>
    public static string FromStored(string stored) => Path.IsPathRooted(stored) ? stored : Path.Combine(Data, stored);

    public static bool IsInData(string path)
    {
        var rel = Path.GetRelativePath(Data, Path.GetFullPath(path));
        return !rel.StartsWith("..") && !Path.IsPathRooted(rel);
    }
}

/// <summary>Préférences locales : derniers fichiers utilisés.</summary>
/// <summary>Position et taille de la fenêtre principale (hors agrandissement) + état agrandi.</summary>
public sealed record WindowBounds(double Left, double Top, double Width, double Height, bool Maximized);

public sealed class AppSettings
{
    public string? LastSchemas { get; set; }
    /// <summary>Zips de schémas chargés (un par année de revenus en général).</summary>
    public List<string>? SchemaPaths { get; set; }
    /// <summary>Année de revenus sélectionnée.</summary>
    public int? IncomeYear { get; set; }
    public string? LastProfile { get; set; }
    public string Lang { get; set; } = "fr";
    /// <summary>Formats d'attestation cochés dans les préférences ("$s" sans langue). Aucun par défaut.</summary>
    public List<string>? VisibleFiches { get; set; }
    /// <summary>Dernier format ouvert, rouvert au démarrage.</summary>
    public string? LastFormat { get; set; }
    /// <summary>Export : ressources (préambule) et fiches dans des fichiers séparés.</summary>
    public bool ExportSeparateResources { get; set; }
    /// <summary>Export : nombre maximal de fiches par fichier (null = pas de limite).</summary>
    public int? ExportMaxFiches { get; set; }
    /// <summary>Export : seulement les N premières fiches (null = toutes) — envoi de test.</summary>
    public int? ExportFicheLimit { get; set; }
    /// <summary>Export : écarter les fiches en erreur (ou qui dépendent d'une ressource en erreur).</summary>
    public bool ExportSkipInvalid { get; set; }
    /// <summary>Registre des clés : reprendre d'une année à l'autre les clés des personnes et organisations.</summary>
    public bool RegistryEnabled { get; set; }
    /// <summary>Taille et position de la fenêtre à la dernière fermeture.</summary>
    public WindowBounds? Window { get; set; }
    /// <summary>Zips du dossier Data déjà vus : seuls les nouveaux sont chargés automatiquement au démarrage.</summary>
    public List<string>? KnownDataZips { get; set; }

    /// <summary>Dossier Data (à côté du .exe) : préférences et configurations par format. Voir AppFolders.</summary>
    public static string Folder => AppFolders.Data;

    private static string PathFile => Path.Combine(Folder, "settings.json");

    public static AppSettings Load()
    {
        try { return File.Exists(PathFile) ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(PathFile)) ?? new() : new(); }
        catch { return new(); }
    }

    public void Save()
    {
        try
        {
            // Zips déjà vus : fusion avec le fichier (une autre instance a pu en ajouter) — jamais de « nouveau » zip fantôme
            if (File.Exists(PathFile) && JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(PathFile))?.KnownDataZips is { } onDisk)
                KnownDataZips = (KnownDataZips ?? new()).Union(onDisk, StringComparer.OrdinalIgnoreCase).ToList();
            Directory.CreateDirectory(Path.GetDirectoryName(PathFile)!);
            File.WriteAllText(PathFile, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { /* préférences non critiques */ }
    }
}

// ===================== SourceViewModel =====================

public sealed class SourceViewModel : ObservableObject
{
    private readonly IDialogService _dialogs;
    private readonly IBusyRunner? _runner;
    private LoadedSource? _loaded;
    private string? _error;
    private DataTable? _preview;

    public SourceDefinition Definition { get; }
    public ObservableCollection<string> Columns { get; } = new();
    public ObservableCollection<string> Sheets { get; } = new();
    public event EventHandler? Reloaded;

    /// <param name="runner">Chargement en arrière-plan avec progression ; null = chargement immédiat (bloquant).</param>
    public SourceViewModel(SourceDefinition def, IDialogService dialogs, IBusyRunner? runner = null)
    {
        Definition = def;
        _dialogs = dialogs;
        _runner = runner;
        ReloadCommand = new RelayCommand(Reload);
        ChangeFileCommand = new RelayCommand(ChangeFile);
        Reload();
    }

    public RelayCommand ReloadCommand { get; }
    public RelayCommand ChangeFileCommand { get; }

    public LoadedSource? Loaded => _loaded;
    public bool IsExcel => Definition.Kind == SourceKind.Excel;
    public bool IsCsv => !IsExcel;
    public string FileName => System.IO.Path.GetFileName(Definition.Path);

    public string Name
    {
        get => Definition.Name;
        set { if (Definition.Name != value) { Definition.Name = value; OnPropertyChanged(); OnPropertyChanged(nameof(Display)); } }
    }

    public string Display => $"{Name}  ·  {FileName}";
    public override string ToString() => Display;
    public string Path => Definition.Path;

    public string? Sheet
    {
        get => Definition.Sheet;
        set
        {
            // Pendant la mise à jour de la liste des feuilles, la liste déroulante renvoie la première feuille ajoutée :
            // ce n'est pas un choix de l'utilisateur, on garde la feuille choisie.
            if (_applying || value is null || Definition.Sheet == value) return;
            Definition.Sheet = value;
            OnPropertyChanged();
            Reload();
        }
    }

    private bool _applying;

    public int HeaderRow
    {
        get => Definition.HeaderRow;
        set { if (value >= 0 && Definition.HeaderRow != value) { Definition.HeaderRow = value; OnPropertyChanged(); Reload(); } }
    }

    /// <summary>Première ligne lue (1-based). Vide = la ligne après les en-têtes.</summary>
    public string FirstDataRow
    {
        get => Definition.FirstDataRow?.ToString() ?? "";
        set => SetRow(value, v => Definition.FirstDataRow = v, Definition.FirstDataRow);
    }

    /// <summary>Dernière ligne lue (1-based). Vide = jusqu'à la fin.</summary>
    public string LastDataRow
    {
        get => Definition.LastDataRow?.ToString() ?? "";
        set => SetRow(value, v => Definition.LastDataRow = v, Definition.LastDataRow);
    }

    public string FirstDataRowPlaceholder => $"auto ({Definition.HeaderRow + 1})";

    private void SetRow(string text, Action<int?> apply, int? current)
    {
        int? v = int.TryParse(text?.Trim(), out var n) && n > 0 ? n : null;
        if (v == current) { OnPropertyChanged(nameof(FirstDataRow)); OnPropertyChanged(nameof(LastDataRow)); return; }
        apply(v);
        OnPropertyChanged(nameof(FirstDataRow));
        OnPropertyChanged(nameof(LastDataRow));
        Reload();
    }

    /// <summary>Vide = automatique. "\t" pour tabulation.</summary>
    public string Delimiter
    {
        get => Definition.Delimiter ?? "";
        set { var v = string.IsNullOrEmpty(value) ? null : value; if (Definition.Delimiter != v) { Definition.Delimiter = v; OnPropertyChanged(); Reload(); } }
    }

    public string? Error { get => _error; private set { SetProperty(ref _error, value); OnPropertyChanged(nameof(HasError)); } }
    public bool HasError => _error != null;
    public string Info => _loaded is null ? "" : $"{_loaded.Info} — {_loaded.Columns.Count} columns, {_loaded.DataRows.Count} data rows";
    public DataTable? Preview { get => _preview; private set => SetProperty(ref _preview, value); }

    /// <summary>Chargement en cours (ou terminé) : la génération l'attend avant de lire la source.</summary>
    public Task LoadTask { get; private set; } = Task.CompletedTask;

    private sealed record LoadOutcome(LoadedSource? Loaded, string? Error, DataTable? Table = null);

    /// <summary>Relit le fichier : en arrière-plan avec barre de progression quand un runner est fourni.</summary>
    public void Reload() => LoadTask = ReloadAsync();

    private async Task ReloadAsync()
    {
        if (_runner is null) { Apply(TryLoad(Definition, null)); return; }
        var def = Definition;
        var done = await _runner.RunBusyAsync($"Loading {FileName}", p => TryLoad(def, p), Apply, modal: false);
        if (done is null && _loaded is null) Error = "Loading cancelled — click Reload to read the file.";
    }

    private static LoadOutcome TryLoad(SourceDefinition def, ProgressReporter? progress)
    {
        try
        {
            var loaded = LoadedSource.Load(def, progress);
            return new LoadOutcome(loaded, null, BuildTable(loaded)); // aperçu préparé hors du fil de l'interface
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or NotSupportedException or UnauthorizedAccessException
                                         or System.Xml.XmlException or KeyNotFoundException)
        {
            return new LoadOutcome(null, ex.Message);
        }
    }

    private void Apply(LoadOutcome outcome)
    {
        _loaded = outcome.Loaded;
        Error = outcome.Error;

        _applying = true;
        try
        {
            // Mise à jour sur place : la feuille sélectionnée n'est jamais retirée de la liste
            SyncList(Sheets, _loaded?.Sheets ?? Array.Empty<string>());
            Columns.Clear();
            foreach (var c in _loaded?.Columns ?? Array.Empty<string>()) Columns.Add(c);
        }
        finally { _applying = false; }

        Preview = outcome.Table ?? BuildTable(_loaded);
        OnPropertyChanged(nameof(Sheet));
        OnPropertyChanged(nameof(Info));
        OnPropertyChanged(nameof(FirstDataRowPlaceholder));
        Reloaded?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Aperçu des 200 premières lignes de données (préparé en arrière-plan lors d'un chargement).</summary>
    private static DataTable BuildTable(LoadedSource? loaded)
    {
        var _loaded = loaded;
        var table = new DataTable();
        if (_loaded != null)
        {
            // Noms techniques C0, C1… (les caractères . / ( [ des en-têtes cassent le binding WPF) ; libellé réel dans Caption
            table.Columns.Add(new DataColumn("L", typeof(int)) { Caption = "Row" });
            for (var i = 0; i < _loaded.Columns.Count; i++)
                table.Columns.Add(new DataColumn("C" + i, typeof(string)) { Caption = _loaded.Columns[i] });
            foreach (var (row, values) in _loaded.Preview(200))
            {
                var r = table.NewRow();
                r[0] = LoadedSource.DisplayRow(row);
                for (var i = 0; i < values.Length && i + 1 < table.Columns.Count; i++) r[i + 1] = values[i];
                table.Rows.Add(r);
            }
        }
        return table;
    }

    private static void SyncList(ObservableCollection<string> target, IReadOnlyList<string> fresh)
    {
        for (var i = target.Count - 1; i >= 0; i--)
            if (!fresh.Contains(target[i])) target.RemoveAt(i);
        for (var i = 0; i < fresh.Count; i++)
        {
            var at = target.IndexOf(fresh[i]);
            if (at < 0) target.Insert(i, fresh[i]);
            else if (at != i) target.Move(at, i);
        }
    }

    private void ChangeFile()
    {
        var path = _dialogs.OpenFile("Choose the source file", "Data files (*.csv;*.txt;*.xlsx;*.xlsm)|*.csv;*.txt;*.xlsx;*.xlsm|All files (*.*)|*.*");
        if (path is null) return;
        Definition.Path = path;
        Definition.Kind = SourceDefinition.KindFromPath(path);
        OnPropertyChanged(nameof(Path));
        OnPropertyChanged(nameof(FileName));
        OnPropertyChanged(nameof(Display));
        OnPropertyChanged(nameof(IsExcel));
        OnPropertyChanged(nameof(IsCsv));
        Reload();
    }
}

// ===================== FieldViewModel =====================

/// <summary>Une ligne de la grille de mapping : une zone du schéma + sa source de valeur.</summary>
public sealed class FieldViewModel : ObservableObject
{
    private readonly MappingViewModel _parent;
    private string _preview = "";
    private bool _previewError;

    public TargetField Field { get; }
    public FieldMapping Model { get; }
    public ObservableCollection<Option<Guid?>> ResourceOptions { get; } = new();

    public FieldViewModel(TargetField field, FieldMapping model, MappingViewModel parent)
    {
        Field = field;
        Model = model;
        _parent = parent;
        ModeOptions = BuildModes(field, parent.IsFiche, parent.IsDirectoryEntry);
        RefreshResourceOptions();
    }

    // ---------- Description de la zone (lecture seule) ----------

    public string Path => Field.Path;
    public string Title => Field.Title;
    public string TypeLabel => Field.TypeLabel;
    public bool Required => Field.Required;
    public bool IsReference => Field.IsReference;

    /// <summary>Obligatoire maintenant : toujours, ou parce qu'une autre zone de son groupe (ex. l'adresse) est remplie.</summary>
    public bool IsRequiredNow => Field.Required || (Field.RequiredInParent && _parent.GroupUsed(Field.Parent, this));
    public string RequiredMark => IsRequiredNow ? "●" : "";
    internal void NotifyRequired() { OnPropertyChanged(nameof(RequiredMark)); OnPropertyChanged(nameof(IsRequiredNow)); }

    public string Tooltip
    {
        get
        {
            var lines = new List<string> { $"{Field.Path} — {Field.Title}" };
            if (Field.Description != null && Field.Description != Field.Title) lines.Add(Field.Description);
            lines.Add($"Type: {Field.TypeLabel}{(Field.Required ? " (required)" : Field.RequiredInParent ? $" (required when another zone of \"{Field.Parent}\" is filled in)" : "")}");
            if (Field.Minimum != null || Field.Maximum != null) lines.Add($"Limits: {Field.Minimum?.ToString() ?? "…"} to {Field.Maximum?.ToString() ?? "…"}");
            if (Field.MaxLength != null) lines.Add($"Max length: {Field.MaxLength}");
            if (Field.Example != null) lines.Add($"Example: {Field.Example}");
            if (Field.ReadOnly) lines.Add("Zone computed by Belcotax-on-web: no need to fill it in.");
            if (Field.Choices.Count > 0)
            {
                lines.Add("Allowed values:");
                lines.AddRange(Field.Choices.Take(25).Select(c => $"   {c.Value} — {c.Title}"));
                if (Field.Choices.Count > 25) lines.Add("   …");
            }
            return string.Join("\n", lines);
        }
    }

    // ---------- Mode et valeur ----------

    public IReadOnlyList<Option<MappingMode>> ModeOptions { get; }

    private static IReadOnlyList<Option<MappingMode>> BuildModes(TargetField f, bool isFiche, bool isDirectoryEntry)
    {
        var list = new List<Option<MappingMode>> { new(MappingMode.None, "— not used —") };
        // Entrée de l'annuaire : pas de source, uniquement des valeurs saisies
        if (isDirectoryEntry) { list.Add(new(MappingMode.Constant, "Fixed value")); return list; }
        if (f.IsReference) list.Add(new(MappingMode.Resource, "Resource"));
        if (f.IsReference && isFiche) list.Add(new(MappingMode.Lookup, "Directory (per row)"));
        list.Add(new(MappingMode.Column, "Column"));
        list.Add(new(MappingMode.Constant, "Fixed value"));
        list.Add(new(MappingMode.Cell, "Cell"));
        list.Add(new(MappingMode.Template, "Template"));
        return list;
    }

    public MappingMode Mode
    {
        get => Model.Mode;
        set
        {
            if (_parent.IsLocked) { OnPropertyChanged(); return; } // 🔒 refusé : l'écran reprend la valeur
            if (Model.Mode == value) return;
            Model.Mode = value;
            // Valeur fixe d'un code à choix : proposer la première valeur permise
            if (value == MappingMode.Constant && string.IsNullOrEmpty(Model.Value) && Field.Choices.Count > 0) Model.Value = Field.Choices[0].Value;
            if (value == MappingMode.Resource && Model.ResourceId is null) Model.ResourceId = ResourceOptions.FirstOrDefault()?.Value;
            NotifyMode();
            Changed();
        }
    }

    public bool IsUsed => Model.IsUsed;
    /// <summary>La liste des colonnes est affichée : colonne de la valeur, ou colonne du code (mode Directory).</summary>
    public bool IsColumnMode => Model.Mode is MappingMode.Column or MappingMode.Lookup;

    /// <summary>Modifiable (élément non verrouillé 🔒).</summary>
    public bool IsEditable => !_parent.IsLocked;
    internal void NotifyEditable() => OnPropertyChanged(nameof(IsEditable));
    public bool IsTextMode => Model.Mode is MappingMode.Constant or MappingMode.Cell or MappingMode.Template;
    public bool IsResourceMode => Model.Mode == MappingMode.Resource;
    public bool IsChoiceConstant => Model.Mode == MappingMode.Constant && Field.Choices.Count > 0 && Field.Type != "array";
    public bool IsFreeText => IsTextMode && !IsChoiceConstant;
    public bool CanTransform => Model.IsUsed && Model.Mode != MappingMode.Resource;

    public string ValuePlaceholder => Model.Mode switch
    {
        MappingMode.Cell => "e.g. C* (column C, current row), B4, Settings!B2",
        MappingMode.Template => "e.g. {B} {C}, F-{A*}, {LastName} ({#row}, {#n})",
        MappingMode.Constant => Field.Example ?? "",
        _ => ""
    };

    // Les listes déroulantes renvoient null quand leur liste est rechargée ou la ligne recyclée :
    // on l'ignore pour ne jamais effacer un mapping « en silence » (on retire une zone via « non utilisée »).
    public string? Column
    {
        get => Model.Column;
        set { if (_parent.IsLocked) { OnPropertyChanged(); return; } if (value != null && Model.Column != value) { Model.Column = value; OnPropertyChanged(); Changed(); } }
    }

    public string? Value
    {
        get => Model.Value;
        set { if (_parent.IsLocked) { OnPropertyChanged(); return; } if (Model.Value != value) { Model.Value = value; OnPropertyChanged(); Changed(); } }
    }

    public IReadOnlyList<Choice> Choices => Field.Choices;

    public string? ChoiceValue
    {
        get => Model.Value;
        set { if (_parent.IsLocked) { OnPropertyChanged(); return; } if (value != null) Value = value; }
    }

    public Guid? ResourceId
    {
        get => Model.ResourceId;
        set { if (_parent.IsLocked) { OnPropertyChanged(); return; } if (value != null && Model.ResourceId != value) { Model.ResourceId = value; OnPropertyChanged(); OnPropertyChanged(nameof(SelectedResourceName)); Changed(); } }
    }

    public string? SelectedResourceName => ResourceOptions.FirstOrDefault(o => o.Value == Model.ResourceId)?.Label;

    // ---------- Options ----------

    public static IReadOnlyList<Option<TransformKind>> TransformOptions { get; } = new[]
    {
        new Option<TransformKind>(TransformKind.None, "—"),
        new Option<TransformKind>(TransformKind.Upper, "UPPERCASE"),
        new Option<TransformKind>(TransformKind.Lower, "lowercase"),
        new Option<TransformKind>(TransformKind.DigitsOnly, "Digits only"),
        new Option<TransformKind>(TransformKind.FirstWord, "First word"),
        new Option<TransformKind>(TransformKind.AfterFirstWord, "After first word"),
        new Option<TransformKind>(TransformKind.LastWord, "Last word"),
        new Option<TransformKind>(TransformKind.BeforeLastWord, "Before last word"),
        new Option<TransformKind>(TransformKind.Round2, "Round to 2 decimals")
    };

    public TransformKind Transform
    {
        get => Model.Transform;
        set { if (_parent.IsLocked) { OnPropertyChanged(); return; } if (Model.Transform != value) { Model.Transform = value; OnPropertyChanged(); Changed(); } }
    }

    public bool IsDate => Field.Format == "date";

    /// <summary>Date : format source (ex. dd/MM/yy). Autres : correspondances "Oui=1; Non=0".</summary>
    public string? Options
    {
        get => IsDate ? Model.DateFormat : Model.ValueMap;
        set
        {
            if (_parent.IsLocked) { OnPropertyChanged(); return; } // 🔒 refusé : l'écran reprend la valeur
            var v = string.IsNullOrWhiteSpace(value) ? null : value;
            if (IsDate) { if (Model.DateFormat == v) return; Model.DateFormat = v; }
            else { if (Model.ValueMap == v) return; Model.ValueMap = v; }
            OnPropertyChanged();
            Changed();
        }
    }

    public string OptionsPlaceholder => IsDate ? "auto (or dd/MM/yy…)" : Field.Choices.Count > 0 ? "e.g. Yes=1; No=0" : "e.g. FR=111; *=150";

    // ---------- Regex : rechercher / remplacer ----------

    /// <summary>Expression régulière cherchée dans la valeur source (après la transformation).</summary>
    public string? RegexFind
    {
        get => Model.RegexFind;
        set
        {
            if (_parent.IsLocked) { OnPropertyChanged(); return; } // 🔒 refusé : l'écran reprend la valeur
            var v = string.IsNullOrEmpty(value) ? null : value;
            if (Model.RegexFind == v) return;
            Model.RegexFind = v;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasRegex));
            Changed();
        }
    }

    /// <summary>Remplacement : $1, ${name}… ; vide = supprimer ce qui est trouvé.</summary>
    public string? RegexReplace
    {
        get => Model.RegexReplace;
        set
        {
            if (_parent.IsLocked) { OnPropertyChanged(); return; } // 🔒 refusé : l'écran reprend la valeur
            var v = string.IsNullOrEmpty(value) ? null : value;
            if (Model.RegexReplace == v) return;
            Model.RegexReplace = v;
            OnPropertyChanged();
            Changed();
        }
    }

    /// <summary>La regex ne s'applique que lorsque « Anonymize » est coché.</summary>
    public bool RegexOnlyWhenAnonymized
    {
        get => Model.RegexOnlyWhenAnonymized;
        set
        {
            if (_parent.IsLocked) { OnPropertyChanged(); return; } // 🔒 refusé : l'écran reprend la valeur
            if (Model.RegexOnlyWhenAnonymized == value) return;
            Model.RegexOnlyWhenAnonymized = value;
            OnPropertyChanged();
            Changed();
        }
    }

    public bool HasRegex => !string.IsNullOrEmpty(Model.RegexFind);

    // ---------- Condition d'activation ----------

    /// <summary>La zone n'est produite que si la condition est vraie (ex. « [2032] = 1 », « {H} = Y »).</summary>
    public string? Condition
    {
        get => Model.Condition;
        set
        {
            if (_parent.IsLocked) { OnPropertyChanged(); return; } // 🔒 refusé : l'écran reprend la valeur
            var v = string.IsNullOrWhiteSpace(value) ? null : value;
            if (Model.Condition == v) return;
            Model.Condition = v;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasCondition));
            _parent.RefreshPreview(); // une condition peut dépendre d'autres zones : tout l'aperçu
        }
    }
    public bool HasCondition => !string.IsNullOrWhiteSpace(Model.Condition);
    private bool _conditionOff;
    /// <summary>Condition fausse sur la ligne d'aperçu : la zone ne sera pas produite.</summary>
    public bool IsConditionOff { get => _conditionOff; private set => SetProperty(ref _conditionOff, value); }

    public static IReadOnlyList<Option<RegexMode>> RegexModeOptions { get; } = new[]
    {
        new Option<RegexMode>(RegexMode.Replace, "Replace"),
        new Option<RegexMode>(RegexMode.Extract, "Extract")
    };

    /// <summary>Replace : remplacer ce qui est trouvé ; Extract : ne garder que ce qui est trouvé.</summary>
    public RegexMode RegexMode
    {
        get => Model.RegexMode;
        set
        {
            if (_parent.IsLocked) { OnPropertyChanged(); return; }
            if (Model.RegexMode == value) return;
            Model.RegexMode = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(RegexReplacePlaceholder));
            Changed();
        }
    }

    public string RegexReplacePlaceholder => Model.RegexMode == RegexMode.Extract
        ? "format (optional), e.g. $1-$2"
        : "replace with (empty = remove)";

    // ---------- Aperçu ----------

    public string Preview { get => _preview; private set => SetProperty(ref _preview, value); }
    public bool HasPreviewError { get => _previewError; private set => SetProperty(ref _previewError, value); }

    internal void UpdatePreview(Generator? gen, RowContext ctx)
    {
        IsConditionOff = false;
        if (!Model.IsUsed || gen is null) { Preview = ""; HasPreviewError = false; return; }
        if (!gen.ConditionHolds(Model, _parent.Model, ctx, out var condError))
        {
            Preview = condError is null ? "⏸ off — condition not met on this row" : "condition: " + condError;
            HasPreviewError = condError != null;
            IsConditionOff = condError is null;
            return;
        }
        if (Model.Mode == MappingMode.Resource)
        {
            Preview = SelectedResourceName is string n ? $"→ {n}" : "choose a resource";
            HasPreviewError = SelectedResourceName is null;
            return;
        }
        if (Model.Mode == MappingMode.Lookup)
        {
            var entry = gen.LookupEntry(Model, Field, ctx, out var lookupError);
            Preview = entry is null ? lookupError! : $"→ 🏢 {entry.Name}";
            HasPreviewError = entry is null;
            return;
        }
        var (node, error) = gen.Evaluate(Model, Field, ctx, _parent.Kind, _parent.Model.Id);
        if (error != null) { Preview = error; HasPreviewError = true; return; }
        HasPreviewError = false;
        Preview = node is null ? "(empty)" : node.ToJsonString(Generator.CompactJson);
    }

    // ---------- Plomberie ----------

    public void RefreshResourceOptions()
    {
        // Mise à jour sur place : la sélection courante reste dans la liste
        var fresh = _parent.ResourceOptionsFor(Field).ToList();
        for (var i = ResourceOptions.Count - 1; i >= 0; i--)
            if (fresh.All(o => o.Value != ResourceOptions[i].Value)) ResourceOptions.RemoveAt(i);
        for (var i = 0; i < fresh.Count; i++)
        {
            var existing = ResourceOptions.FirstOrDefault(o => o.Value == fresh[i].Value);
            if (existing is null) ResourceOptions.Insert(Math.Min(i, ResourceOptions.Count), fresh[i]);
            else if (existing.Label != fresh[i].Label) ResourceOptions[ResourceOptions.IndexOf(existing)] = fresh[i]; // renommage
        }
        OnPropertyChanged(nameof(ResourceId));
        OnPropertyChanged(nameof(SelectedResourceName));
    }

    /// <summary>Après une modification externe du modèle (suggestion automatique).</summary>
    public void Reload()
    {
        NotifyMode();
        OnPropertyChanged(nameof(Column));
        OnPropertyChanged(nameof(Value));
        OnPropertyChanged(nameof(ChoiceValue));
        OnPropertyChanged(nameof(ResourceId));
        OnPropertyChanged(nameof(Transform));
        OnPropertyChanged(nameof(Options));
    }

    private void NotifyMode()
    {
        OnPropertyChanged(nameof(Mode));
        OnPropertyChanged(nameof(IsUsed));
        OnPropertyChanged(nameof(IsColumnMode));
        OnPropertyChanged(nameof(IsTextMode));
        OnPropertyChanged(nameof(IsResourceMode));
        OnPropertyChanged(nameof(IsChoiceConstant));
        OnPropertyChanged(nameof(IsFreeText));
        OnPropertyChanged(nameof(CanTransform));
        OnPropertyChanged(nameof(RegexFind));
        OnPropertyChanged(nameof(RegexReplace));
        OnPropertyChanged(nameof(RegexOnlyWhenAnonymized));
        OnPropertyChanged(nameof(RegexMode));
        OnPropertyChanged(nameof(RegexReplacePlaceholder));
        OnPropertyChanged(nameof(HasRegex));
        OnPropertyChanged(nameof(ValuePlaceholder));
        OnPropertyChanged(nameof(Value));
        OnPropertyChanged(nameof(ChoiceValue));
        OnPropertyChanged(nameof(ResourceId));
    }

    private void Changed() => _parent.OnFieldChanged(this);
}

// ===================== MappingViewModel =====================

/// <summary>Configuration d'une ressource (contact, débiteur, bénéficiaires…) ou d'une fiche 281.xx.</summary>
public sealed class MappingViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private TargetSchema? _target;
    private SourceViewModel? _source;
    private string _search = "";
    private bool _onlyUsed;
    private bool _showReadOnly;
    private int _previewIndex;
    private List<FieldViewModel> _allFields = new();

    public TargetMapping Model { get; }
    public bool IsFiche => Model is FicheMapping;
    public bool IsResource => !IsFiche;

    /// <summary>Entrée de l'annuaire (fenêtre 🏢 Directory) plutôt que ressource d'un type de fiche.</summary>
    public bool IsDirectoryEntry { get; }
    public bool IsNotDirectoryEntry => !IsDirectoryEntry;

    /// <summary>Boutons Share / Delete et bandeau « partagée » : seulement dans l'onglet Resources.</summary>
    public bool ShowResourceActions => IsResource && !IsDirectoryEntry;

    /// <summary>Codes de recherche de l'entrée (mode « Directory (per row) ») : « ACME; 0123456789 ».</summary>
    public string? Codes
    {
        get => (Model as ResourceMapping)?.Codes;
        set
        {
            if (IsLocked) { OnPropertyChanged(); return; } // 🔒
            if (Model is not ResourceMapping rm) return;
            var v = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
            if (rm.Codes == v) return;
            rm.Codes = v;
            OnPropertyChanged();
            OnPropertyChanged(nameof(Display));
            _main.MarkDirty();
        }
    }

    public ObservableCollection<FieldViewModel> VisibleFields { get; } = new();
    public IReadOnlyList<FieldViewModel> AllFields => _allFields;
    public ObservableCollection<string> Columns { get; } = new();
    /// <summary>Colonnes précédées d'un choix vide (pour « aucune »).</summary>
    public ObservableCollection<string> ColumnsWithNone { get; } = new() { NoColumn };
    /// <summary>Colonnes avec leur valeur sur la ligne d'aperçu (listes déroulantes du mapping). Objets stables : seule la valeur change.</summary>
    public ObservableCollection<ColumnChoice> ColumnChoices { get; } = new();
    public ObservableCollection<ColumnChoice> ColumnChoicesWithNone { get; } = new() { new ColumnChoice(NoColumn) };
    public const string NoColumn = "(none)";

    /// <param name="isDirectoryEntry">Entrée de l'annuaire (🏢 Directory) : valeurs saisies seulement, avec des codes de recherche.</param>
    public MappingViewModel(TargetMapping model, MainViewModel main, bool isDirectoryEntry = false)
    {
        Model = model;
        _main = main;
        IsDirectoryEntry = isDirectoryEntry;
        AutoMapCommand = new RelayCommand(AutoMap, () => !Model.Locked && _target != null && _source?.Loaded != null);
        ClearCommand = new RelayCommand(ClearAll, () => !Model.Locked);
        NextRowCommand = new RelayCommand(() => PreviewIndex++, () => _source?.Loaded is { } l && _previewIndex < l.DataRows.Count - 1);
        PrevRowCommand = new RelayCommand(() => PreviewIndex--, () => _previewIndex > 0);
        ShowJsonCommand = new RelayCommand(() => OnPropertyChanged(nameof(PreviewJson)));
        _target = main.Catalog?.Find(model.S);
        _source = main.Sources.FirstOrDefault(s => s.Definition.Id == model.SourceId);
        // Sans source (ou source d'une autre configuration, ex. ressource reprise de la bibliothèque) : la première source chargée
        if (_source is null && main.Sources.FirstOrDefault() is { } first) { _source = first; model.SourceId = first.Definition.Id; }
        if (_source != null) _source.Reloaded += OnSourceReloaded;
        RebuildFields();
        RefreshColumns();
    }

    public RelayCommand AutoMapCommand { get; }
    public RelayCommand ClearCommand { get; }
    public RelayCommand NextRowCommand { get; }
    public RelayCommand PrevRowCommand { get; }
    public RelayCommand ShowJsonCommand { get; }

    // ---------- En-tête ----------

    public string Name
    {
        get => Model.Name;
        set { if (IsLocked) { OnPropertyChanged(); return; } if (Model.Name != value) { Model.Name = value; OnPropertyChanged(); OnPropertyChanged(nameof(Display)); _main.OnResourcesRenamed(); } }
    }

    // ---------- Verrou 🔒 : pas de modification par inadvertance ----------

    public bool IsLocked
    {
        get => Model.Locked;
        set
        {
            if (Model.Locked == value) return;
            Model.Locked = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsEditable));
            OnPropertyChanged(nameof(LockIcon));
            OnPropertyChanged(nameof(LockTooltip));
            foreach (var f in _allFields) f.NotifyEditable();
            AutoMapCommand.Refresh();
            ClearCommand.Refresh();
            _main.MarkDirty();
            _main.NotifyLocks();
        }
    }

    public bool IsEditable => !Model.Locked;
    /// <summary>Segoe MDL2 : cadenas fermé (E72E) / ouvert (E785).</summary>
    public string LockIcon => Model.Locked ? "\uE72E" : "\uE785";
    public string LockTooltip => Model.Locked
        ? "Locked: this element cannot be changed. Click to unlock."
        : "Unlocked: click to lock this element and avoid changing it by mistake.";
    public RelayCommand ToggleLockCommand => _toggleLock ??= new RelayCommand(() => IsLocked = !IsLocked);
    private RelayCommand? _toggleLock;

    public string Display => IsFiche
        ? $"{_target?.Title ?? "?"}  ·  {Name}"
        : IsDirectoryEntry
            ? $"{Name}  ·  {KindLabel}{(Codes is { Length: > 0 } c ? $"  ·  {c}" : "")}"
            : $"{(IsShared ? "🔗 " : "")}{Name}  ·  {KindLabel}{(Model is ResourceMapping { Scope: ResourceScope.PerRow } ? " (per row)" : "")}";

    /// <summary>Ressource partagée entre les types de fiche (bibliothèque commune).</summary>
    public bool IsShared => Model is ResourceMapping { Shared: true };
    public bool IsNotShared => IsResource && !IsShared;

    /// <summary>Bulle de la corbeille : supprimer (ressource propre) ou délier (ressource partagée).</summary>
    public string BinTooltip => IsShared
        ? "Unlink from this certificate type (stays in the shared library)"
        : "Delete this resource";

    /// <summary>Bandeau affiché sur une ressource partagée : où elle est utilisée.</summary>
    public string SharedInfo => IsShared
        ? $"🔗 Shared resource — changes apply to every certificate type that uses it ({_main.SharedUsage(Model.Id)}). Each type keeps its own source."
        : "";

    public void NotifyShared()
    {
        OnPropertyChanged(nameof(IsShared));
        OnPropertyChanged(nameof(IsNotShared));
        OnPropertyChanged(nameof(BinTooltip));
        OnPropertyChanged(nameof(SharedInfo));
        OnPropertyChanged(nameof(Display));
    }

    /// <summary>Type de ligne produit (personne, contact…) : sert à l'anonymisation des aperçus.</summary>
    public LineKind? Kind => _target?.Kind;

    public string KindLabel => _target?.Kind switch
    {
        LineKind.Contact => "contact",
        LineKind.Person => "person",
        LineKind.Organisation => "organisation",
        _ => _target?.Title ?? "?"
    };

    /// <summary>Types proposés : les 36 fiches, ou les 3 types de ressources.</summary>
    public IEnumerable<TargetSchema> TargetOptions =>
        IsFiche
            ? (_main.Catalog?.Fiches ?? Enumerable.Empty<TargetSchema>()).Where(f => _main.IsFormatVisible(f) || ReferenceEquals(f, _target))
            : _main.Catalog?.Resources ?? Enumerable.Empty<TargetSchema>();

    public void RefreshTargetOptions() => OnPropertyChanged(nameof(TargetOptions));

    public TargetSchema? Target
    {
        get => _target;
        set
        {
            if (value is null || ReferenceEquals(_target, value)) return;
            // Les codes de zones n'ont pas le même sens d'une fiche à l'autre : on repart de zéro (sauf la clé)
            if (_target != null && IsFiche && Model.Fields.Any(f => f.Key != "k" && f.Value.IsUsed) &&
                !_main.Dialogs.Confirm($"Switch to {value.Title}? The zones already configured for {_target.Title} will be removed."))
            { OnPropertyChanged(); return; }
            _target = value;
            Model.S = value.S;
            _main.RefreshFormatUsage();
            if (Model is FicheMapping fm && _main.Catalog != null)
            {
                foreach (var k in fm.Fields.Keys.Where(k => k != "k").ToList()) fm.Fields.Remove(k);
                if (fm.Fields.TryGetValue("k", out var key) && key.Mode == MappingMode.Template && key.Value?.StartsWith("F") == true)
                    key.Value = $"F{value.Title.Replace(".", "")}-{{#year}}-{{#row}}";
                AutoMapper.InitFiche(fm, value, _main.Profile.Resources, _main.Catalog);
                if (string.IsNullOrWhiteSpace(fm.Name) || _main.Catalog.Fiches.Any(f => f.Description == fm.Name)) Name = value.Description ?? value.Title;
            }
            OnPropertyChanged();
            OnPropertyChanged(nameof(Display));
            OnPropertyChanged(nameof(KindLabel));
            RebuildFields();
        }
    }

    public string? TargetDescription => _target?.Description;

    public IEnumerable<SourceViewModel> SourceOptions => _main.Sources;

    public SourceViewModel? Source
    {
        get => _source;
        set
        {
            if (IsLocked) { OnPropertyChanged(); return; } // 🔒
            if (ReferenceEquals(_source, value)) return;
            if (value is null && _main.Sources.Contains(_source!)) return; // null transitoire (liste rechargée)
            if (_source != null) _source.Reloaded -= OnSourceReloaded;
            _source = value;
            Model.SourceId = value?.Definition.Id;
            if (_source != null) _source.Reloaded += OnSourceReloaded;
            _previewIndex = 0;
            OnPropertyChanged();
            RefreshColumns();
            AutoMapCommand.Refresh();
        }
    }

    /// <summary>Branche une source sur un élément qui n'en a pas (même verrouillé : ce n'est pas une modification du mapping).</summary>
    internal void AttachSource(SourceViewModel vm)
    {
        if (_source != null) return;
        _source = vm;
        Model.SourceId = vm.Definition.Id;
        _source.Reloaded += OnSourceReloaded;
        _previewIndex = 0;
        OnPropertyChanged(nameof(Source));
        RefreshColumns();
        AutoMapCommand.Refresh();
    }

    public IReadOnlyList<Option<ResourceScope>> ScopeOptions { get; } = new[]
    {
        new Option<ResourceScope>(ResourceScope.Fixed, "Fixed — one for the whole submission"),
        new Option<ResourceScope>(ResourceScope.PerRow, "Per row — one per source row")
    };

    public ResourceScope Scope
    {
        get => (Model as ResourceMapping)?.Scope ?? ResourceScope.Fixed;
        set
        {
            if (IsLocked) { OnPropertyChanged(); return; } // 🔒
            if (Model is not ResourceMapping rm || rm.Scope == value) return;
            rm.Scope = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(Display));
            OnPropertyChanged(nameof(ScopeHint));
            RefreshPreview();
        }
    }

    public string ScopeHint => Scope == ResourceScope.Fixed
        ? "Fixed values or cells (e.g. Settings!B2). Columns are not available."
        : "Read from each source row of the fiche that uses it; de-duplicated by key.";

    /// <summary>Fiche : ignorer les lignes dont cette colonne est vide.</summary>
    public string? RequiredColumn
    {
        get => (Model as FicheMapping)?.RequiredColumn ?? NoColumn;
        set
        {
            if (IsLocked) { OnPropertyChanged(); return; } // 🔒
            if (value is null || Model is not FicheMapping fm) return; // null = liste rechargée, pas un choix
            var v = value == NoColumn ? null : value;
            if (fm.RequiredColumn == v) return;
            fm.RequiredColumn = v;
            OnPropertyChanged();
            _main.MarkDirty();
        }
    }

    public bool Enabled
    {
        get => (Model as FicheMapping)?.Enabled ?? true;
        set { if (IsLocked) { OnPropertyChanged(); return; } if (Model is FicheMapping fm && fm.Enabled != value) { fm.Enabled = value; OnPropertyChanged(); } }
    }

    // ---------- Liste des zones ----------

    public string Search { get => _search; set { if (SetProperty(ref _search, value)) ApplyFilter(); } }
    public bool OnlyUsed { get => _onlyUsed; set { if (SetProperty(ref _onlyUsed, value)) ApplyFilter(); } }
    public bool ShowReadOnly { get => _showReadOnly; set { if (SetProperty(ref _showReadOnly, value)) ApplyFilter(); } }

    public int UsedCount => _allFields.Count(f => f.IsUsed);
    public string Summary
    {
        get
        {
            var missing = _allFields.Where(f => f.IsRequiredNow && !f.IsUsed).Select(f => f.Field.Path).ToList();
            var errors = _allFields.Count(f => f.HasPreviewError);
            return $"{UsedCount} of {_allFields.Count(f => !f.Field.ReadOnly)} zone(s) used" +
                   (missing.Count > 0 ? $" — missing required: {string.Join(", ", missing)}" : "") +
                   (errors > 0 ? $" — {errors} error(s) in the preview" : "");
        }
    }

    public bool HasMissingRequired => _allFields.Any(f => f.IsRequiredNow && !f.IsUsed);

    /// <summary>Une autre zone du groupe (ex. une zone de l'adresse « a ») est utilisée.</summary>
    internal bool GroupUsed(string? group, FieldViewModel except) =>
        group != null && _allFields.Any(f => !ReferenceEquals(f, except) && f.Field.Parent == group && f.IsUsed);

    private void RebuildFields()
    {
        _allFields = _target?.Fields.Select(f => new FieldViewModel(f, Model.Field(f.Path), this)).ToList() ?? new();
        ApplyFilter();
        RefreshPreview();
    }

    private void ApplyFilter()
    {
        var q = ValueConverter.Normalize(_search);
        VisibleFields.Clear();
        foreach (var f in _allFields)
        {
            if (f.Field.ReadOnly && !_showReadOnly && !f.IsUsed) continue;
            if (_onlyUsed && !f.IsUsed && !f.IsRequiredNow) continue;
            if (q.Length > 0 && !f.Field.Path.Contains(_search, StringComparison.OrdinalIgnoreCase) &&
                !ValueConverter.Normalize(f.Field.Title).Contains(q)) continue;
            VisibleFields.Add(f);
        }
    }

    // ---------- Colonnes, ressources, aperçu ----------

    private void OnSourceReloaded(object? sender, EventArgs e)
    {
        RefreshColumns();
        AutoMapCommand.Refresh();
    }

    private void RefreshColumns()
    {
        // Synchronisation sur place (pas de Clear) : les listes déroulantes gardent leur sélection
        var fresh = (_source?.Columns ?? Enumerable.Empty<string>()).ToList();
        Sync(Columns, fresh);
        Sync(ColumnsWithNone, fresh.Prepend(NoColumn).ToList());
        SyncChoices(ColumnChoices, fresh);
        SyncChoices(ColumnChoicesWithNone, fresh.Prepend(NoColumn).ToList());
        UpdateColumnSamples();
        // Colonnes enregistrées par leur en-tête (« Brut ») ou leur lettre (« C ») : on affiche le libellé actuel (« C · Brut »)
        if (_source?.Loaded is { } loaded)
        {
            foreach (var f in _allFields.Where(f => f.Mode == MappingMode.Column && f.Column != null))
            {
                if (!fresh.Contains(f.Column!) && loaded.LabelOf(f.Column!) is string label) f.Model.Column = label;
                f.Reload(); // la source a pu être chargée après l'affichage : les listes reprennent leur sélection
            }
            if (Model is FicheMapping fm && fm.RequiredColumn != null && !fresh.Contains(fm.RequiredColumn) && loaded.LabelOf(fm.RequiredColumn) is string rl)
                fm.RequiredColumn = rl;
        }
        OnPropertyChanged(nameof(RequiredColumn));
        OnPropertyChanged(nameof(PreviewRowLabel));
        RefreshPreview();
    }

    private static void SyncChoices(ObservableCollection<ColumnChoice> target, List<string> fresh)
    {
        for (var i = target.Count - 1; i >= 0; i--)
            if (!fresh.Contains(target[i].Name)) target.RemoveAt(i);
        for (var i = 0; i < fresh.Count; i++)
        {
            var at = -1;
            for (var j = 0; j < target.Count; j++) if (target[j].Name == fresh[i]) { at = j; break; }
            if (at < 0) target.Insert(i, new ColumnChoice(fresh[i]));
            else if (at != i) target.Move(at, i);
        }
    }

    private void UpdateColumnSamples()
    {
        var samples = ColumnSamples;
        foreach (var c in ColumnChoices.Concat(ColumnChoicesWithNone))
            c.Sample = samples.TryGetValue(c.Name, out var v) ? v : "";
    }

    private static void Sync(ObservableCollection<string> target, List<string> fresh)
    {
        for (var i = target.Count - 1; i >= 0; i--)
            if (!fresh.Contains(target[i])) target.RemoveAt(i);
        for (var i = 0; i < fresh.Count; i++)
        {
            var at = target.IndexOf(fresh[i]);
            if (at < 0) target.Insert(i, fresh[i]);
            else if (at != i) target.Move(at, i);
        }
    }

    public IEnumerable<Option<Guid?>> ResourceOptionsFor(TargetField f) =>
        _main.Catalog is null ? Enumerable.Empty<Option<Guid?>>()
        : _main.Profile.Resources.Where(r => AutoMapper.Matches(r, f, _main.Catalog))
              .Select(r => new Option<Guid?>(r.Id, r.Name));

    public void OnResourcesChanged()
    {
        foreach (var f in _allFields.Where(f => f.Field.IsReference)) f.RefreshResourceOptions();
        OnPropertyChanged(nameof(Display));
    }

    public int PreviewIndex
    {
        get => _previewIndex;
        set
        {
            var max = (_source?.Loaded?.DataRows.Count ?? 1) - 1;
            value = Math.Clamp(value, 0, Math.Max(0, max));
            if (SetProperty(ref _previewIndex, value)) { OnPropertyChanged(nameof(PreviewRowLabel)); OnPropertyChanged(nameof(PreviewRowText)); RefreshPreview(); }
            NextRowCommand.Refresh();
            PrevRowCommand.Refresh();
        }
    }

    /// <summary>
    /// N° de ligne du fichier (Excel ou CSV, comme affiché à gauche de la feuille) sur lequel baser l'aperçu.
    /// Une ligne hors données (en-tête, ligne ignorée) prend la ligne de données la plus proche qui suit.
    /// </summary>
    /// <summary>Texte cherché dans la source (toutes colonnes, sans casse) pour aller à la ligne d'aperçu qui le contient.</summary>
    public string PreviewFind
    {
        get => _previewFind;
        set { if (SetProperty(ref _previewFind, value ?? "")) { _findFrom = -1; FindNext(); } }
    }
    private string _previewFind = "";
    private int _findFrom = -1;
    private string _findStatus = "";
    public string FindStatus { get => _findStatus; private set => SetProperty(ref _findStatus, value); }
    public RelayCommand FindNextCommand => _findNextCmd ??= new RelayCommand(FindNext);
    private RelayCommand? _findNextCmd;

    /// <summary>Ligne de données suivante (en bouclant) dont une cellule contient le texte cherché.</summary>
    public void FindNext()
    {
        var l = _source?.Loaded;
        var q = _previewFind.Trim();
        if (l is null || q.Length == 0) { FindStatus = ""; return; }
        var n = l.DataRows.Count;
        var start = _findFrom < 0 ? _previewIndex : _previewIndex + 1;
        var hits = 0; int? first = null;
        for (var k = 0; k < n; k++)
        {
            var i = (start + k) % n;
            if (l.Columns.Any(c => l.Value(l.DataRows[i], c)?.Contains(q, StringComparison.OrdinalIgnoreCase) == true))
            { hits++; first ??= i; if (hits > 1) break; }
        }
        _findFrom = 0;
        if (first is null) { FindStatus = "not found"; return; }
        FindStatus = hits > 1 ? "Enter = next" : "only match";
        PreviewIndex = first.Value;
    }

    public string PreviewRowText
    {
        get
        {
            var l = _source?.Loaded;
            return l is null || l.DataRows.Count == 0 ? "" : LoadedSource.DisplayRow(l.DataRows[Math.Min(_previewIndex, l.DataRows.Count - 1)]).ToString();
        }
        set
        {
            var l = _source?.Loaded;
            if (l is null || l.DataRows.Count == 0 || !int.TryParse(value?.Trim(), out var wanted)) { OnPropertyChanged(); return; }
            var idx = 0;
            for (var i = 0; i < l.DataRows.Count; i++)
            {
                idx = i;
                if (LoadedSource.DisplayRow(l.DataRows[i]) >= wanted) break;
            }
            PreviewIndex = idx;
            OnPropertyChanged();
        }
    }

    public string PreviewRowLabel
    {
        get
        {
            if (IsResource && Scope == ResourceScope.Fixed) return "Preview: fixed values";
            var l = _source?.Loaded;
            if (l is null || l.DataRows.Count == 0) return "Preview: no rows";
            return $"({_previewIndex + 1}/{l.DataRows.Count})";
        }
    }

    internal RowContext PreviewContext()
    {
        var l = _source?.Loaded;
        // Ressource fixe : une colonne prend la valeur de la 1re ligne de données (comme à l'export)
        if (IsResource && Scope == ResourceScope.Fixed) return new RowContext(l, l is { DataRows.Count: > 0 } ? l.DataRows[0] : null, 1);
        if (l is null || l.DataRows.Count == 0) return new RowContext(l, null, 1);
        return new RowContext(l, l.DataRows[Math.Min(_previewIndex, l.DataRows.Count - 1)], _previewIndex + 1);
    }

    /// <summary>Valeur de chaque colonne sur la ligne d'aperçu : affichée à côté du nom dans les listes de colonnes.</summary>
    public IReadOnlyDictionary<string, string> ColumnSamples
    {
        get
        {
            var l = _source?.Loaded;
            var ctx = PreviewContext();
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (l is null || ctx.Row is not int row) return d;
            foreach (var c in l.Columns)
            {
                var v = l.Value(row, c);
                if (!string.IsNullOrEmpty(v)) d[c] = v.Length > 60 ? v[..60] + "…" : v;
            }
            return d;
        }
    }

    internal Generator? PreviewGenerator => _main.CreateGenerator();

    public void RefreshPreview()
    {
        var gen = PreviewGenerator;
        var ctx = PreviewContext();
        foreach (var f in _allFields) f.UpdatePreview(gen, ctx);
        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(UsedCount));
        OnPropertyChanged(nameof(HasMissingRequired));
        OnPropertyChanged(nameof(PreviewJson));
        OnPropertyChanged(nameof(PreviewRowLabel));
        OnPropertyChanged(nameof(ColumnSamples));
        UpdateColumnSamples();
    }

    /// <summary>JSON de la ligne d'aperçu (références affichées telles quelles).</summary>
    public string PreviewJson
    {
        get
        {
            var gen = PreviewGenerator;
            if (gen is null || _target is null) return "";
            var ctx = PreviewContext();
            var obj = new System.Text.Json.Nodes.JsonObject { ["$s"] = _target.S };
            foreach (var f in _allFields.Where(f => f.IsUsed))
            {
                if (!gen.ConditionHolds(f.Model, Model, ctx, out _)) continue;
                System.Text.Json.Nodes.JsonNode? node;
                if (f.Mode == MappingMode.Resource)
                    node = f.ResourceId is Guid id ? (_main.ResourceKeyPreview(id, ctx) ?? $"<{f.SelectedResourceName}>") : null;
                else if (f.Mode == MappingMode.Lookup)
                    node = gen.LookupEntry(f.Model, f.Field, ctx, out _) is { } entry
                        ? _main.DirectoryKeyPreview(entry) ?? $"<{entry.Name}>"
                        : null;
                else node = gen.Evaluate(f.Model, f.Field, ctx, _target.Kind, Model.Id).Node;
                if (node != null) SetPath(obj, f.Field.Path, node);
            }
            return obj.ToJsonString(Generator.PrettyJson);
        }
    }

    private static void SetPath(System.Text.Json.Nodes.JsonObject root, string path, System.Text.Json.Nodes.JsonNode value)
    {
        var parts = path.Split('.');
        var cur = root;
        foreach (var p0 in parts[..^1])
        {
            var p = p0.TrimEnd('[', ']');
            if (p0.EndsWith("[]"))
            {
                if (cur[p] is not System.Text.Json.Nodes.JsonArray a) cur[p] = a = new System.Text.Json.Nodes.JsonArray();
                if (a.Count == 0) a.Add(new System.Text.Json.Nodes.JsonObject());
                cur = (System.Text.Json.Nodes.JsonObject)a[0]!;
            }
            else
            {
                if (cur[p] is not System.Text.Json.Nodes.JsonObject o) cur[p] = o = new System.Text.Json.Nodes.JsonObject();
                cur = o;
            }
        }
        cur[parts[^1]] = value;
    }

    internal void OnFieldChanged(FieldViewModel f)
    {
        // Remplir une zone d'un groupe rend obligatoires les autres zones requises du groupe (point jaune)
        foreach (var g in _allFields.Where(x => x.Field.RequiredInParent && x.Field.Parent == f.Field.Parent)) g.NotifyRequired();
        var gen = PreviewGenerator; var ctx = PreviewContext();
        f.UpdatePreview(gen, ctx);
        // Les zones dont la condition cite celle-ci ([2032]) sont recalculées
        foreach (var o in _allFields.Where(o => o != f && o.HasCondition && o.Condition!.Contains(f.Field.Code))) o.UpdatePreview(gen, ctx);
        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(UsedCount));
        OnPropertyChanged(nameof(HasMissingRequired));
        OnPropertyChanged(nameof(PreviewJson));
        _main.MarkDirty();
        // La clé d'une ressource change l'aperçu des fiches qui la référencent
        if (IsResource && f.Field.IsKey) _main.RefreshFichePreviews();
    }

    private void AutoMap()
    {
        if (_target is null || _source?.Loaded is null) return;
        var n = AutoMapper.Apply(_target, _source.Loaded.Columns, Model);
        foreach (var f in _allFields) f.Reload();
        ApplyFilter();
        RefreshPreview();
        _main.Status = n == 0 ? "No obvious match found between the headers and the zones."
                              : $"{n} zone(s) linked to columns automatically: please check them.";
        _main.MarkDirty();
    }

    private void ClearAll()
    {
        if (!_main.Dialogs.Confirm($"Remove all mappings of \"{Name}\"?")) return;
        foreach (var f in _allFields.Where(f => !f.Field.IsKey)) f.Mode = MappingMode.None;
        ApplyFilter();
    }
}

// ===================== PreviewViewModel =====================

public sealed class LineViewModel
{
    public GeneratedLine Line { get; }
    public LineViewModel(GeneratedLine line) => Line = line;

    public int Index => Line.Index;
    public string Title => Line.Title;
    public string? Key => Line.Key;
    public string Origin => Line.Origin;
    public bool HasErrors => Line.HasErrors;
    public bool HasWarnings => !Line.HasErrors && Line.Warnings.Count > 0;
    public bool IsOk => !Line.HasErrors && Line.Warnings.Count == 0;
    public string Status => Line.HasErrors ? "✗" : Line.Warnings.Count > 0 ? "!" : "✓";
    /// <summary>Tri de la colonne d'état : 0 = OK, 1 = avertissement, 2 = erreur (décroissant = erreurs d'abord).</summary>
    public int Severity => Line.HasErrors ? 2 : Line.Warnings.Count > 0 ? 1 : 0;
    public string FirstMessage => Line.Errors.FirstOrDefault() ?? Line.Warnings.FirstOrDefault() ?? "";
    public IEnumerable<string> Messages => Line.Errors.Select(e => "✗ " + e).Concat(Line.Warnings.Select(w => "⚠ " + w));
    public string Pretty => Line.Pretty;
    public bool IsFiche => Line.Kind == LineKind.Fiche;
}

public sealed class PreviewViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private GenerationResult? _result;
    private LineViewModel? _selected;
    private string _filter = "All";
    private string _jsonl = "";

    public ObservableCollection<LineViewModel> Lines { get; } = new();
    public ObservableCollection<string> GlobalMessages { get; } = new();
    public IReadOnlyList<string> FilterOptions { get; } = new[] { "All", "Errors", "Warnings", "Fiches", "Resources" };

    public PreviewViewModel(MainViewModel main)
    {
        _main = main;
        CopyJsonlCommand = new RelayCommand(() => { if (_result != null) { _main.Dialogs.CopyToClipboard(_result.ToJsonl()); _main.Status = "JSON Lines copied to the clipboard."; } }, () => _result != null);
        CopyLineCommand = new RelayCommand(() => { if (_selected != null) _main.Dialogs.CopyToClipboard(_selected.Line.Compact); }, () => _selected != null);
    }

    public RelayCommand CopyJsonlCommand { get; }
    public RelayCommand CopyLineCommand { get; }

    // ---------- Retour d'erreurs du SPF : coller, analyser, aller à la ligne ----------

    private bool _spfOpen;
    public bool IsSpfErrorsOpen { get => _spfOpen; set => SetProperty(ref _spfOpen, value); }
    private string _spfText = "";
    /// <summary>Texte collé : JSON, JSON Lines ou simple texte du rapport du SPF.</summary>
    public string SpfErrorText { get => _spfText; set => SetProperty(ref _spfText, value ?? ""); }
    public ObservableCollection<SpfFinding> SpfFindings { get; } = new();
    private string _spfSummary = "";
    public string SpfSummary { get => _spfSummary; private set => SetProperty(ref _spfSummary, value); }
    private SpfFinding? _spfSelected;
    /// <summary>Choisir un problème sélectionne sa ligne dans la liste de la preview.</summary>
    public SpfFinding? SelectedSpfFinding
    {
        get => _spfSelected;
        set
        {
            if (!SetProperty(ref _spfSelected, value) || value?.Line is not { } line) return;
            if (Lines.All(l => l.Line != line)) { _filter = "All"; _search = ""; OnPropertyChanged(nameof(Filter)); OnPropertyChanged(nameof(Search)); Fill(); }
            Selected = Lines.FirstOrDefault(l => l.Line == line);
        }
    }

    public RelayCommand OpenSpfErrorsCommand => _openSpf ??= new RelayCommand(() => IsSpfErrorsOpen = true);
    private RelayCommand? _openSpf;
    public RelayCommand CloseSpfErrorsCommand => _closeSpf ??= new RelayCommand(() => IsSpfErrorsOpen = false);
    private RelayCommand? _closeSpf;
    public RelayCommand AnalyzeSpfErrorsCommand => _analyzeSpf ??= new RelayCommand(AnalyzeSpfErrors);
    private RelayCommand? _analyzeSpf;

    public void AnalyzeSpfErrors()
    {
        SpfFindings.Clear();
        var found = SpfErrorAnalyzer.Analyze(_spfText, _result, _main.Catalog);
        foreach (var f in found) SpfFindings.Add(f);
        var matched = found.Count(f => f.Matched);
        SpfSummary = found.Count == 0 ? "Nothing to analyse: paste the SPF error report (JSON or text)."
            : $"{found.Count} problem(s) · {matched} linked to a line of the last generation" +
              (_result is null ? " — click Generate first (same data) so the lines can be matched." : matched < found.Count ? " — the others: regenerate the same file (no limit, same filters) to link them." : ".");
    }

    public GenerationResult? Result => _result;
    public string Verdict => _result?.Verdict ?? "Click \"Generate\" to produce the file.";
    public bool IsOk => _result != null && !_result.HasStructuralErrors && _result.Lines.Count > 0;
    public bool IsKo => _result != null && !IsOk;
    public string Counts => _result is null ? "" :
        $"{_result.Lines.Count} line(s) · {_result.FicheCount} fiche(s) · {_result.Lines.Count - _result.FicheCount} resource(s) · " +
        $"{_result.ErrorLineCount} with errors · {_result.Lines.Count(l => !l.HasErrors && l.Warnings.Count > 0)} with warnings";

    public string Filter { get => _filter; set { if (SetProperty(ref _filter, value)) Fill(); } }

    private string _search = "";

    /// <summary>
    /// Recherche dans les lignes générées (nom, valeur, clé, code, origine, message…), sans tenir compte des majuscules
    /// ni des accents ; plusieurs mots = tous doivent être présents dans la ligne.
    /// </summary>
    public string Search { get => _search; set { if (SetProperty(ref _search, value ?? "")) Fill(); } }

    /// <summary>« 12 of 340 lines » quand un filtre ou une recherche est actif.</summary>
    public string ShownCount => _result is null ? "" : Lines.Count == _result.Lines.Count ? $"{Lines.Count} lines" : $"{Lines.Count} of {_result.Lines.Count} lines";

    public LineViewModel? Selected
    {
        get => _selected;
        set { if (SetProperty(ref _selected, value)) { OnPropertyChanged(nameof(SelectedJson)); OnPropertyChanged(nameof(SelectedMessages)); CopyLineCommand.Refresh(); } }
    }

    public string SelectedJson => _selected?.Pretty ?? "";
    public IEnumerable<string> SelectedMessages => _selected?.Messages ?? Enumerable.Empty<string>();

    /// <summary>Le fichier .jsonl tel qu'il sera exporté (tronqué pour l'affichage si énorme).</summary>
    public string Jsonl { get => _jsonl; private set => SetProperty(ref _jsonl, value); }

    /// <summary>Texte affiché dans l'onglet JSON Lines (tronqué si énorme) : calculable hors du fil de l'interface.</summary>
    public static string PreviewText(GenerationResult result)
    {
        var text = result.ToJsonl();
        const int max = 400_000;
        return text.Length > max ? text[..max] + $"\n… (preview truncated, {result.Lines.Count} lines in total — the export contains everything)" : text;
    }

    public void Show(GenerationResult result, string? previewText = null)
    {
        _result = result;
        GlobalMessages.Clear();
        foreach (var e in result.Errors) GlobalMessages.Add("✗ " + e);
        foreach (var w in result.Warnings) GlobalMessages.Add("⚠ " + w);
        Jsonl = previewText ?? PreviewText(result);
        Fill();
        OnPropertyChanged(nameof(Verdict));
        OnPropertyChanged(nameof(Counts));
        OnPropertyChanged(nameof(IsOk));
        OnPropertyChanged(nameof(IsKo));
        CopyJsonlCommand.Refresh();
    }

    private void Fill()
    {
        var keep = _selected?.Index;
        Lines.Clear();
        if (_result is null) return;
        IEnumerable<GeneratedLine> q = _result.Lines;
        q = _filter switch
        {
            "Errors" => q.Where(l => l.HasErrors),
            "Warnings" => q.Where(l => !l.HasErrors && l.Warnings.Count > 0),
            "Fiches" => q.Where(l => l.Kind == LineKind.Fiche),
            "Resources" => q.Where(l => l.Kind != LineKind.Fiche),
            _ => q
        };
        var words = ValueConverter.Normalize(_search).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length > 0)
            q = q.Where(l =>
            {
                var text = ValueConverter.Normalize($"{l.Index} {l.Title} {l.Key} {l.Origin} {l.Compact} {string.Join(" ", l.Errors)} {string.Join(" ", l.Warnings)}");
                return words.All(text.Contains);
            });
        foreach (var l in q) Lines.Add(new LineViewModel(l));
        OnPropertyChanged(nameof(ShownCount));
        Selected = Lines.FirstOrDefault(l => l.Index == keep) ?? Lines.FirstOrDefault(l => l.HasErrors) ?? Lines.FirstOrDefault();
    }
}

// ===================== MainViewModel =====================

public sealed class MainViewModel : ObservableObject, IBusyRunner
{
    private const string SourceFilter = "Data files (*.csv;*.txt;*.xlsx;*.xlsm)|*.csv;*.txt;*.xlsx;*.xlsm|All files (*.*)|*.*";

    private readonly AppSettings _settings = AppSettings.Load();
    private readonly SharedResources _shared = SharedResources.Load(Path.Combine(AppSettings.Folder, "shared-resources.json"));
    private SchemaCatalog? _catalog;
    private Profile _profile = new();
    private TargetSchema? _format;
    private bool _dirty;
    private bool _prefsOpen;
    private string _status = "";
    private int _tab;
    private SourceViewModel? _selectedSource;
    private MappingViewModel? _selectedResource;
    private MappingViewModel? _selectedFiche;

    public IDialogService Dialogs { get; }
    public ObservableCollection<SourceViewModel> Sources { get; } = new();
    public ObservableCollection<MappingViewModel> Resources { get; } = new();
    public ObservableCollection<MappingViewModel> Fiches { get; } = new();
    public PreviewViewModel Preview { get; }

    public MainViewModel(IDialogService dialogs)
    {
        Dialogs = dialogs;
        Preview = new PreviewViewModel(this);
        // Liste des déclarants (ressources Organisation) et source des fiches suivies à l'export
        Resources.CollectionChanged += (_, _) => RefreshDeclarants();
        Fiches.CollectionChanged += (_, _) => WatchExportSource();
        CountryTable.Current = CountryTable.Load();
        Countries = new CountriesViewModel(this);
        OpenCountriesCommand = new RelayCommand(() => Countries.IsOpen = true);

        LoadSchemasCommand = new RelayCommand(BrowseSchemas);
        OpenPreferencesCommand = new RelayCommand(() => IsPreferencesOpen = true);
        ClosePreferencesCommand = new RelayCommand(() => IsPreferencesOpen = false);
        ResetFormatCommand = new RelayCommand(ResetFormat, () => _format != null);
        AddSourceCommand = new RelayCommand(AddSource);
        RemoveSourceCommand = new RelayCommand(RemoveSource, () => _selectedSource != null);
        // Tout verrouillé 🔒 : pas d'ajout, de suppression, de déplacement ni de partage de ressources
        AddResourceCommand = new RelayCommand(p => AddResource(p as string), _ => _catalog != null && !AllLocked);
        RemoveResourceCommand = new RelayCommand(p => RemoveResource(p as MappingViewModel),
            p => (p as MappingViewModel ?? _selectedResource) is { IsLocked: false });
        ShareResourceCommand = new RelayCommand(ToggleShare, () => _selectedResource is { IsLocked: false });
        OpenSharedPickerCommand = new RelayCommand(() => IsSharedPickerOpen = true, () => _format != null && !AllLocked);
        AddSharedResourceCommand = new RelayCommand(p => AddShared(p as SharedResourceItem));
        DeleteSharedResourceCommand = new RelayCommand(p => DeleteShared(p as SharedResourceItem));
        GenerateCommand = AsyncCommand(() => GenerateAsync(), () => _format != null);
        ExportCommand = AsyncCommand(ExportAsync, () => _format != null);
        ValidateFileCommand = AsyncCommand(ValidateFileAsync, () => _catalog != null);
        CancelCommand = new RelayCommand(() => _cts?.Cancel(), () => _cts is { IsCancellationRequested: false });
        SaveCommand = new RelayCommand(() => SaveCurrent(force: true), () => _format != null);
    }

    public RelayCommand LoadSchemasCommand { get; }
    public RelayCommand OpenCountriesCommand { get; }
    /// <summary>Fenêtre « Country codes » : correspondances nom de pays → code INS.</summary>
    public CountriesViewModel Countries { get; }
    public RelayCommand OpenPreferencesCommand { get; }
    public RelayCommand ClosePreferencesCommand { get; }
    public RelayCommand ResetFormatCommand { get; }
    public RelayCommand AddSourceCommand { get; }
    public RelayCommand RemoveSourceCommand { get; }
    public RelayCommand AddResourceCommand { get; }
    public RelayCommand RemoveResourceCommand { get; }
    public RelayCommand ShareResourceCommand { get; }
    public RelayCommand OpenSharedPickerCommand { get; }
    public RelayCommand AddSharedResourceCommand { get; }
    public RelayCommand DeleteSharedResourceCommand { get; }
    public RelayCommand GenerateCommand { get; }
    public RelayCommand ExportCommand { get; }
    public RelayCommand ValidateFileCommand { get; }
    public RelayCommand SaveCommand { get; }
    public RelayCommand CancelCommand { get; }

    // ---------- Traitements longs : arrière-plan + barre de progression ----------

    private bool _busy;
    private string _busyTitle = "";
    private string _busyStep = "";
    private double _busyPercent;
    private CancellationTokenSource? _cts;
    private Task _queue = Task.CompletedTask;
    private Task _lastCommand = Task.CompletedTask;

    /// <summary>Un traitement long est en cours : l'interface affiche la progression et bloque les autres actions.</summary>
    public bool IsBusy
    {
        get => _busy;
        private set
        {
            if (!SetProperty(ref _busy, value)) return;
            OnPropertyChanged(nameof(IsIdle));
            OnPropertyChanged(nameof(IsModalBusy));
            OnPropertyChanged(nameof(IsBackgroundBusy));
            GenerateCommand.Refresh(); ExportCommand.Refresh(); ValidateFileCommand.Refresh(); CancelCommand.Refresh();
            Countries?.DetectCommand.Refresh();
        }
    }

    public bool IsIdle => !_busy;
    public string BusyTitle { get => _busyTitle; private set => SetProperty(ref _busyTitle, value); }
    public string BusyStep { get => _busyStep; private set => SetProperty(ref _busyStep, value); }

    /// <summary>Avancement 0–100.</summary>
    public double BusyPercent
    {
        get => _busyPercent;
        private set { if (SetProperty(ref _busyPercent, value)) OnPropertyChanged(nameof(BusyPercentLabel)); }
    }

    public string BusyPercentLabel => $"{_busyPercent:0} %";

    /// <summary>Suit une commande asynchrone d'un autre écran (pays) pour WhenIdle.</summary>
    public void TrackCommand(Task task) => _lastCommand = task;

    /// <summary>Terminé quand plus aucun traitement n'est en attente (tests, fermeture).</summary>
    public Task WhenIdle() => Task.WhenAll(_queue, _lastCommand);

    /// <summary>
    /// Traitements longs hors du fil de l'interface (défaut). Les tests, qui n'ont pas de fil d'interface,
    /// le désactivent pour que tout s'exécute dans l'ordre sur leur propre fil.
    /// </summary>
    public static bool BackgroundWork { get; set; } = true;

    private bool _busyModal = true;

    /// <summary>Traitement en cours qui bloque l'écran (génération, export…) : fenêtre de progression.</summary>
    public bool IsModalBusy => _busy && _busyModal;
    /// <summary>Traitement en cours qui laisse l'écran utilisable (chargement d'une source) : progression dans la barre d'état.</summary>
    public bool IsBackgroundBusy => _busy && !_busyModal;

    public async Task<T?> RunBusyAsync<T>(string title, Func<ProgressReporter, T> work, Action<T>? onDone = null, bool modal = true) where T : class
    {
        // Un seul traitement à la fois : on attend la fin du précédent
        var previous = _queue;
        var mine = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _queue = mine.Task;
        try { await previous; } catch { /* déjà signalé par son appelant */ }

        using var cts = new CancellationTokenSource();
        try
        {
            _cts = cts;
            BusyTitle = title;
            BusyStep = "";
            BusyPercent = 0;
            _busyModal = modal;
            IsBusy = true;
            var progress = new Progress<WorkProgress>(p =>
            {
                if (!ReferenceEquals(_cts, cts)) return; // remontée tardive d'un traitement terminé
                BusyPercent = Math.Round(p.Fraction * 100, 1);
                if (p.Step != null) BusyStep = p.Step;
            });
            var result = BackgroundWork
                ? await Task.Run(() => work(new ProgressReporter(progress, cts.Token)), cts.Token)
                : work(new ProgressReporter(progress, cts.Token));
            onDone?.Invoke(result);
            return result;
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            Status = $"{title}: cancelled.";
            return null;
        }
        finally
        {
            _cts = null;
            IsBusy = false;
            mine.SetResult();
        }
    }

    /// <summary>Commande asynchrone : désactivée pendant un traitement, erreurs inattendues affichées.</summary>
    private RelayCommand AsyncCommand(Func<Task> run, Func<bool> canExecute) =>
        new(() => _lastCommand = Guard(run), () => !_busy && canExecute());

    private async Task Guard(Func<Task> run)
    {
        try { await run(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException
                                         or System.Text.Json.JsonException or FormatException or KeyNotFoundException)
        {
            Dialogs.Error(ex.Message);
        }
    }

    // ---------- État ----------

    public SchemaCatalog? Catalog => _catalog;
    public Profile Profile => _profile;
    public bool HasCatalog => _catalog != null;
    public bool NoCatalog => _catalog is null;
    public string SchemasLabel => _catalog is null ? "No schemas loaded"
        : $"{_catalog.SourcePaths.Count} zip(s) · income year(s) {string.Join(", ", _catalog.Years)} · {_catalog.Fiches.Select(f => f.Title).Distinct().Count()} certificate types";

    /// <summary>Zips de schémas chargés (préférences).</summary>
    public ObservableCollection<string> SchemaFiles { get; } = new();

    // ---------- Année de revenus ----------

    private int? _year;

    public IReadOnlyList<int> YearOptions => _catalog?.Years ?? Array.Empty<int>();

    private string? _yearText;
    private string? _yearError;

    /// <summary>
    /// Année tapée dans la zone de texte. Appliquée quand elle a 4 chiffres et que les schémas de cette année
    /// sont chargés ; sinon un message l'explique et l'année en cours ne change pas.
    /// </summary>
    public string YearText
    {
        get => _yearText ?? _year?.ToString() ?? "";
        set
        {
            _yearText = (value ?? "").Trim();
            OnPropertyChanged();
            if (_yearText.Length < 4) { YearError = _yearText.Length == 0 ? null : "Type a 4-digit year"; return; }
            if (!int.TryParse(_yearText, out var y) || _yearText.Length != 4) { YearError = "Not a valid year"; return; }
            if (!YearOptions.Contains(y))
            {
                YearError = $"No SPF schemas for income year {y} — add its zip in ⚙ Preferences (available: {string.Join(", ", YearOptions)})";
                return;
            }
            YearError = null;
            _yearText = null;
            SelectedYear = y;
            OnPropertyChanged();
        }
    }

    /// <summary>Message affiché sous la zone « Income year » quand l'année tapée ne peut pas être utilisée.</summary>
    public string? YearError
    {
        get => _yearError;
        private set { if (SetProperty(ref _yearError, value)) OnPropertyChanged(nameof(HasYearError)); }
    }

    public bool HasYearError => _yearError != null;

    /// <summary>
    /// Année de revenus. En changeant d'année, la configuration du type de fiche (source, ressources, mapping)
    /// est conservée : seul le type « $s » passe à l'année choisie.
    /// </summary>
    public int? SelectedYear
    {
        get => _year;
        set
        {
            if (value is null || value == _year || _catalog is null) return;
            SaveCurrent();
            _year = value;
            _settings.IncomeYear = value;
            _settings.Save();
            OnPropertyChanged();
            OnPropertyChanged(nameof(YearText));
            RebuildFormats();
            if (_format != null)
            {
                var same = _catalog.FicheFor(_format.S, value.Value);
                if (same != null) SwitchFormat(same);
                else
                {
                    Status = $"{_format.Title} does not exist for income year {value}.";
                    _format = null;
                    _profile = new Profile(); Sources.Clear(); Resources.Clear(); Fiches.Clear();
                    OnPropertyChanged(nameof(SelectedFormat));
                }
            }
            OnFormatChanged();
        }
    }
    public string WindowTitle => $"Belcotax Studio{(_format is null ? "" : $" — {_format.Title}")}";
    public string Status { get => _status; set => SetProperty(ref _status, value); }

    public IReadOnlyList<string> LangOptions { get; } = new[] { "fr", "nl", "de" };

    public string Lang
    {
        get => _settings.Lang;
        set
        {
            if (_settings.Lang == value) return;
            SaveCurrent();
            _settings.Lang = value;
            _settings.Save();
            OnPropertyChanged();
            if (_catalog != null) LoadSchemas(_catalog.SourcePath, quiet: true); // libellés dans la nouvelle langue
        }
    }

    /// <summary>0 Source, 1 Ressources, 2 Mapping, 3 Aperçu (génère automatiquement).</summary>
    public int SelectedTab
    {
        get => _tab;
        set
        {
            if (!SetProperty(ref _tab, value)) return;
            SaveCurrent();
            if (value == 3 && _format != null) _lastCommand = Guard(() => GenerateAsync());
        }
    }

    public bool IsPreferencesOpen
    {
        get => _prefsOpen;
        set
        {
            if (!SetProperty(ref _prefsOpen, value)) return;
            if (value) { RefreshFormatUsage(); return; }
            OnPropertyChanged(nameof(FormatOptions));
            OnPropertyChanged(nameof(NoFormatHint));
        }
    }

    public SourceViewModel? SelectedSource
    {
        get => _selectedSource;
        set { if (SetProperty(ref _selectedSource, value)) RemoveSourceCommand.Refresh(); }
    }

    public MappingViewModel? SelectedResource
    {
        get => _selectedResource;
        set
        {
            if (!SetProperty(ref _selectedResource, value)) return;
            RemoveResourceCommand.Refresh();
            ShareResourceCommand.Refresh();
            OnPropertyChanged(nameof(ShareLabel));
            OnPropertyChanged(nameof(ShareTooltip));
            OnPropertyChanged(nameof(RemoveLabel));
            value?.RefreshPreview();
        }
    }

    /// <summary>Le mapping de la fiche du format sélectionné.</summary>
    public MappingViewModel? SelectedFiche
    {
        get => _selectedFiche;
        set { if (SetProperty(ref _selectedFiche, value)) { value?.OnResourcesChanged(); value?.RefreshPreview(); } }
    }

    public void MarkDirty() => _dirty = true;

    /// <summary>Taille et position de la fenêtre enregistrées à la dernière fermeture (null au premier lancement).</summary>
    public WindowBounds? SavedWindow => _settings.Window;

    public void SaveWindow(WindowBounds bounds)
    {
        _settings.Window = bounds;
        _settings.Save();
    }

    // ---------- Format d'attestation sélectionné (écran principal) ----------

    private string _formatFilter = "";

    /// <summary>Texte tapé dans la liste « Attestation » : filtre sur le numéro et la description.</summary>
    public string FormatFilter
    {
        get => _formatFilter;
        set { if (SetProperty(ref _formatFilter, value ?? "")) OnPropertyChanged(nameof(FormatOptions)); }
    }

    /// <summary>
    /// Formats cochés dans les préférences, filtrés par le texte tapé. Le format en cours reste toujours
    /// dans la liste (en dernier s'il ne correspond pas au filtre) pour que la sélection ne disparaisse pas.
    /// </summary>
    public IEnumerable<TargetSchema> FormatOptions
    {
        get
        {
            var q = ValueConverter.Normalize(_formatFilter);
            var list = (_catalog?.Fiches ?? Enumerable.Empty<TargetSchema>())
                .Where(f => (f.Year == null || f.Year == _year) && IsFormatVisible(f) && (q.Length == 0 || ValueConverter.Normalize(f.Title + " " + f.Description).Contains(q)
                                                     || f.Title.Contains(_formatFilter.Trim(), StringComparison.OrdinalIgnoreCase)))
                .ToList();
            var current = _format is null ? null : _catalog?.Find(_format.S);
            if (current != null && !list.Contains(current)) list.Add(current);
            return list;
        }
    }

    public TargetSchema? SelectedFormat
    {
        get => _format;
        set
        {
            if (value is null || value.S == _format?.S) return; // null = liste rechargée
            SwitchFormat(value);
        }
    }

    private void SwitchFormat(TargetSchema value)
    {
        SaveCurrent();
        _format = value;
        _settings.LastFormat = value.Title;
        _settings.Save();
        LoadFormatConfig(value);
        OnPropertyChanged(nameof(SelectedFormat));
        OnFormatChanged();
        SelectedTab = Sources.Count == 0 ? 0 : 2;
    }

    public bool HasFormat => _format != null;
    public bool ShowNoFormat => _catalog != null && _format is null;

    public string NoFormatHint => FormatOptions.Any()
        ? "Choose a certificate type from the list at the top of the screen."
        : "No certificate type is ticked: open ⚙ Preferences and tick the ones you use.";

    private void OnFormatChanged()
    {
        LockAllCommand.Refresh();
        NotifyLocks();
        OnPropertyChanged(nameof(RemoveLabel));
        OnPropertyChanged(nameof(ShareLabel));
        OpenSharedPickerCommand.Refresh();
        OnPropertyChanged(nameof(HasFormat));
        OnPropertyChanged(nameof(ShowNoFormat));
        OnPropertyChanged(nameof(WindowTitle));
        OnPropertyChanged(nameof(FormatOptions));
        OnPropertyChanged(nameof(NoFormatHint));
        ResetFormatCommand.Refresh();
        Countries?.DetectCommand.Refresh();
        GenerateCommand.Refresh();
        ExportCommand.Refresh();
        SaveCommand.Refresh();
    }

    /// <summary>Dossier des configurations : une par type de fiche, toutes années (Data\configs\281.10.json).</summary>
    public static string ConfigFolder => Path.Combine(AppSettings.Folder, "configs");

    /// <summary>Fichier de configuration d'un type de fiche (« 281.10 ») — ou d'un ancien « $s ».</summary>
    public static string ConfigPath(string titleOrS) => Path.Combine(ConfigFolder, Sanitize(titleOrS.Replace(':', '_')) + ".json");

    public static bool HasConfig(string title) => File.Exists(ConfigPath(title));

    private void LoadFormatConfig(TargetSchema format)
    {
        Profile? p = null;
        var path = ConfigPath(format.Title);
        if (!File.Exists(path) && File.Exists(ConfigPath(format.S))) path = ConfigPath(format.S); // configuration d'une version précédente
        if (File.Exists(path))
        {
            try { p = Profile.Load(path); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or System.Text.Json.JsonException)
            {
                Dialogs.Error($"The {format.Title} configuration is unreadable and will be recreated:\n{ex.Message}");
            }
        }
        if (p != null) _shared.Sync(p); // ressources partagées : définition commune la plus récente
        _profile = p ?? NewConfig(format);
        _profile.Name = format.Title;
        _profile.Lang = _settings.Lang;
        // Une configuration = un type de fiche : la fiche passe à l'année choisie (mêmes zones), les autres types sont retirés
        foreach (var f in _profile.Fiches.Where(f => TargetSchema.SameFicheType(f.S, format.S))) f.S = format.S;
        _profile.Fiches.RemoveAll(f => f.S != format.S);
        if (_profile.Fiches.Count == 0) AddFicheMapping(format);
        LoadProfileIntoView();
        _dirty = p is null; // une configuration neuve est enregistrée dès la première modification ou au changement d'écran
        Status = p is null
            ? $"{format.Title}: new configuration. 1) Add the source  2) Complete the resources  3) Do the mapping  4) Export."
            : $"{format.Title}: configuration loaded.";
    }

    private Profile NewConfig(TargetSchema format)
    {
        var p = AutoMapper.NewProfile(_catalog!);
        p.Name = format.Title;
        // Contact et organisations fixes déjà partagés (ex. le débiteur) : repris à la place des ressources vierges du même type
        foreach (var item in _shared.Items.Where(i => i.Scope == ResourceScope.Fixed))
        {
            var kind = Bow2.KindOf(item.S);
            var blank = p.Resources.FirstOrDefault(r => !r.Shared && r.Scope == ResourceScope.Fixed && Bow2.KindOf(r.S) == kind);
            if (blank is null && p.Resources.Any(r => r.Shared && Bow2.KindOf(r.S) == kind)) continue; // un seul par type
            if (_shared.CreateLocal(item.Id, null) is not { } local) continue;
            if (blank != null) p.Resources[p.Resources.IndexOf(blank)] = local;
        }
        return p;
    }

    private void AddFicheMapping(TargetSchema format)
    {
        var fm = new FicheMapping { Name = format.Description ?? format.Title, S = format.S, SourceId = _profile.Sources.FirstOrDefault()?.Id };
        AutoMapper.InitFiche(fm, format, _profile.Resources, _catalog!);
        _profile.Fiches.Add(fm);
    }

    /// <summary>Enregistrement automatique (changement d'écran, de format, export, fermeture).</summary>
    public void SaveCurrent(bool force = false)
    {
        // Toujours enregistré (fichier léger) : aucune modification ne peut être perdue, même hors du suivi « modifié »
        if (_format is null) return;
        try
        {
            Directory.CreateDirectory(ConfigFolder);
            _profile.SchemasPath = _catalog?.SourcePath;
            _profile.Save(ConfigPath(_format.Title));
            if (!_directoryOpen && _profile.Resources.Any(r => r.Shared)) { _shared.Update(_profile); _shared.Save(); }
            _dirty = false;
            if (force) Status = $"{_format.Title} configuration saved.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Status = $"Could not save: {ex.Message}";
        }
    }

    private void ResetFormat()
    {
        if (_format is null || !Dialogs.Confirm($"Erase the {_format.Title} configuration (source, resources and mapping) and start over?")) return;
        try { if (File.Exists(ConfigPath(_format.Title))) File.Delete(ConfigPath(_format.Title)); }
        catch (IOException) { }
        _profile = NewConfig(_format);
        AddFicheMapping(_format);
        LoadProfileIntoView();
        _dirty = true;
        SelectedTab = 0;
        Status = $"{_format.Title}: configuration reset.";
    }

    /// <summary>Appelé à la fermeture de la fenêtre : tout est enregistré automatiquement.</summary>
    public bool ConfirmClose()
    {
        if (_directoryOpen) IsDirectoryOpen = false; // enregistre l'annuaire avant le reste
        if (_rulesOpen) IsRulesOpen = false;
        if (_registryOpen) IsRegistryOpen = false;
        _cts?.Cancel(); // traitement en cours : on l'arrête (un export annulé ne laisse pas de fichier partiel)
        SaveCurrent();
        Countries.Save();
        return true;
    }

    /// <summary>
    /// Valeurs de pays de la source que la table « Country codes » ne reconnaît pas
    /// (zones pays du mapping en cours, toutes les lignes lues).
    /// </summary>
    public List<(string Value, CountryMatch? Match)> FindUnknownCountryValues(ProgressReporter? progress = null)
    {
        var unknown = new List<(string, CountryMatch?)>();
        var gen = CreateGenerator();
        if (gen is null || _catalog is null) return unknown;
        var seen = new HashSet<string>();
        foreach (var m in _profile.Resources.Cast<TargetMapping>().Concat(_profile.Fiches))
        {
            var ts = _catalog.Find(m.S);
            if (ts is null) continue;
            var src = Sources.FirstOrDefault(s => s.Definition.Id == m.SourceId)?.Loaded ?? Sources.FirstOrDefault()?.Loaded;
            var fixedRes = m is ResourceMapping { Scope: ResourceScope.Fixed };
            foreach (var f in ts.Fields.Where(ValueConverter.IsCountryField))
            {
                if (!m.Fields.TryGetValue(f.Path, out var fm) || !fm.IsUsed || fm.Mode == MappingMode.Resource) continue;
                var map = ValueConverter.ParseValueMap(fm.ValueMap);
                var rows = fixedRes || src is null ? new int?[] { null } : src.DataRows.Select(r => (int?)r).ToArray();
                var n = 0;
                progress?.Phase($"Reading the countries ({m.Name}, {f.Path})", 0, 1, rows.Length);
                foreach (var row in rows)
                {
                    progress?.Tick(n);
                    var raw = gen.EvaluateRaw(fm, new RowContext(src, row, ++n), out var err);
                    if (err != null || string.IsNullOrWhiteSpace(raw)) continue;
                    var v = ValueConverter.ApplyValueMap(raw.Trim(), map);
                    // À compléter : inconnues ; à confirmer : trouvées de façon approximative (nom contenu, faute de frappe)
                    var match = CountryTable.Current.Resolve(v);
                    if ((match is null || match.IsApproximate) && seen.Add(ValueConverter.Normalize(v))) unknown.Add((v, match));
                }
            }
        }
        return unknown;
    }

    // ---------- Démarrage ----------

    public void Start()
    {
        var saved = (_settings.SchemaPaths ?? (_settings.LastSchemas is string ls ? new List<string> { ls } : new List<string>()))
            .Select(AppFolders.FromStored)
            .Where(p => File.Exists(p) || Directory.Exists(p))
            // Zips des versions précédentes restés ailleurs (bureau…) : copiés une fois dans Data, lus depuis là
            .Select(p => File.Exists(p) && p.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ? ImportZip(p) : p)
            .ToList();
        // Zips nouvellement déposés dans le dossier Data : chargés automatiquement (une nouvelle année = déposer son zip).
        // Ceux déjà vus et retirés ou remplacés par l'utilisateur ne reviennent pas ; un fichier identique n'est pas chargé deux fois.
        var known = new HashSet<string>(_settings.KnownDataZips ?? new List<string>(), StringComparer.OrdinalIgnoreCase);
        foreach (var zip in DataZips())
            if (!known.Contains(Path.GetFileName(zip)) && !saved.Any(p => SamePath(p, zip) || SameContent(p, zip))) saved.Add(zip);
        if (saved.Count == 0)
            saved = new[] { Path.Combine(AppContext.BaseDirectory, "161-schemas-preproduction-bow.zip"), Path.Combine(AppContext.BaseDirectory, "schemas.zip") }
                .Where(File.Exists).Take(1).ToList();
        if (saved.Count > 0) LoadSchemas(saved, quiet: true);
        _settings.KnownDataZips = DataZips().Select(Path.GetFileName).ToList()!;
        _settings.Save();

        // Dernier format (titre « 281.10 », ou ancien « $s ») dans l'année sélectionnée
        var lastTitle = _settings.LastFormat is string last ? (_catalog?.Find(last)?.Title ?? last) : null;
        if (_catalog != null && lastTitle != null && _year is int y &&
            _catalog.Fiches.FirstOrDefault(f => f.Title == lastTitle && f.Year == y) is { } f && IsFormatVisible(f))
            SelectedFormat = f;
        else if (_catalog != null)
            Status = NoFormatHint;
        else
            Status = "Start by loading the SPF schema zip.";
    }

    // ---------- Schémas ----------

    /// <summary>Dossier des données (préférences, configurations, zips) : « Data » à côté du .exe.</summary>
    public string DataFolder => AppFolders.Data;

    public string DataFolderInfo => AppFolders.IsPortable
        ? $"{AppFolders.Data} — settings, configurations, country codes, shared resources and schema zips. Copy this folder to move everything to another PC."
        : $"{AppFolders.Data} — the folder next to BelcotaxStudio.exe is read-only (e.g. Program Files), so the user profile is used instead.";

    public RelayCommand OpenDataFolderCommand => _openData ??= new RelayCommand(() => Dialogs.OpenFolder(AppFolders.Data));
    private RelayCommand? _openData;

    private static IEnumerable<string> DataZips() =>
        Directory.Exists(AppFolders.Data)
            ? Directory.GetFiles(AppFolders.Data, "*.zip").OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            : Enumerable.Empty<string>();

    private static bool SameContent(string a, string b)
    {
        try
        {
            var (fa, fb) = (new FileInfo(a), new FileInfo(b));
            return fa.Exists && fb.Exists && fa.Length == fb.Length && File.ReadAllBytes(a).AsSpan().SequenceEqual(File.ReadAllBytes(b));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    private static bool SamePath(string a, string b) =>
        string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    /// <summary>
    /// Zip choisi ailleurs : copié dans le dossier Data, puis lu depuis là (l'application ne dépend plus de l'original).
    /// Retourne le chemin dans Data, ou l'original si la copie est impossible.
    /// </summary>
    private string ImportZip(string path)
    {
        if (AppFolders.IsInData(path)) return path;
        try
        {
            // Déjà présent dans Data (même contenu, même sous un autre nom) : on le réutilise
            if (DataZips().FirstOrDefault(z => SameContent(z, path)) is { } existing) return existing;
            var target = Path.Combine(AppFolders.Data, Path.GetFileName(path));
            if (File.Exists(target) && !File.ReadAllBytes(target).AsSpan().SequenceEqual(File.ReadAllBytes(path)))
                target = Path.Combine(AppFolders.Data, $"{Path.GetFileNameWithoutExtension(path)}-{DateTime.Now:yyyyMMdd-HHmmss}.zip");
            if (!File.Exists(target))
            {
                using var src = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var dst = new FileStream(target, FileMode.CreateNew, FileAccess.Write);
                src.CopyTo(dst);
            }
            return target;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Status = $"Could not copy the zip into {AppFolders.Data} ({ex.Message}): it is read from its current location.";
            return path;
        }
    }

    private void BrowseSchemas()
    {
        var path = Dialogs.OpenFile("Belcotax schema zip (SPF Finances)", "Belcotax schemas (*.zip)|*.zip");
        if (path != null) LoadSchemas(ImportZip(path), quiet: false);
    }

    /// <summary>Ajoute le zip d'une autre année de revenus (les zips déjà chargés sont conservés).</summary>
    public RelayCommand AddSchemasCommand => _addSchemas ??= new RelayCommand(() =>
    {
        var path = Dialogs.OpenFile("Add the schema zip of another income year", "Belcotax schemas (*.zip)|*.zip");
        if (path != null) LoadSchemas(SchemaFiles.Append(ImportZip(path)).Distinct().ToList(), quiet: false);
    });
    private RelayCommand? _addSchemas;

    public RelayCommand RemoveSchemasCommand => _removeSchemas ??= new RelayCommand(p =>
    {
        if (p is not string path || SchemaFiles.Count <= 1) { Dialogs.Info("At least one schema zip is needed."); return; }
        // Le fichier reste dans Data (déjà connu : il ne sera pas rechargé au démarrage)
        LoadSchemas(SchemaFiles.Where(x => x != path).ToList(), quiet: false);
    });
    private RelayCommand? _removeSchemas;

    /// <summary>Remplace les schémas par un seul zip.</summary>
    public bool LoadSchemas(string path, bool quiet) => LoadSchemas(new[] { path }, quiet);

    public bool LoadSchemas(IReadOnlyList<string> paths, bool quiet)
    {
        try
        {
            _catalog = SchemaCatalog.Load(paths, _settings.Lang);
            // Relatifs au dossier Data quand ils y sont : le dossier de l'application peut être déplacé
            _settings.SchemaPaths = paths.Select(AppFolders.ToStored).ToList();
            _settings.LastSchemas = _settings.SchemaPaths[0];
            // Zips de Data passés par l'application : connus, ils ne seront plus « nouveaux » au démarrage
            var known = _settings.KnownDataZips ??= new List<string>();
            foreach (var p in paths.Where(AppFolders.IsInData).Select(Path.GetFileName))
                if (p != null && !known.Contains(p, StringComparer.OrdinalIgnoreCase)) known.Add(p);
            _settings.Save();
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or System.Text.Json.JsonException or UnauthorizedAccessException)
        {
            if (!quiet) Dialogs.Error($"Could not load the schemas:\n{ex.Message}");
            return false;
        }
        SchemaFiles.Clear();
        foreach (var p in _catalog.SourcePaths) SchemaFiles.Add(p);
        // Année : celle choisie précédemment si elle existe encore, sinon la plus récente
        _year = _catalog.Years.Contains(_settings.IncomeYear ?? 0) ? _settings.IncomeYear : _catalog.Years.FirstOrDefault();
        if (_settings.IncomeYear != _year) { _settings.IncomeYear = _year; _settings.Save(); } // l'ajout d'un zip ne change pas l'année en cours
        OnPropertyChanged(nameof(YearOptions));
        OnPropertyChanged(nameof(SelectedYear));
        _yearText = null; YearError = null;
        OnPropertyChanged(nameof(YearText));
        // Les objets du catalogue changent (langue, nouvelle version) : on retrouve le format courant
        if (_format != null) _format = _catalog.Find(_format.S) ?? (_year is int yy ? _catalog.FicheFor(_format.S, yy) : null);
        if (_format != null) RebuildMappings();
        else { _profile = new Profile(); Sources.Clear(); Resources.Clear(); Fiches.Clear(); }
        OnPropertyChanged(nameof(Catalog));
        OnPropertyChanged(nameof(HasCatalog));
        OnPropertyChanged(nameof(NoCatalog));
        OnPropertyChanged(nameof(SchemasLabel));
        OnPropertyChanged(nameof(SelectedFormat));
        OnFormatChanged();
        AddResourceCommand.Refresh();
        ValidateFileCommand.Refresh();
        RebuildFormats();
        Status = $"Schemas loaded: income year(s) {string.Join(", ", _catalog.Years)}.";
        return true;
    }

    private static string Sanitize(string s) => string.Concat(s.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));

    private void LoadProfileIntoView()
    {
        OnPropertyChanged(nameof(ResourceOrder));
        Sources.Clear();
        foreach (var s in _profile.Sources) Sources.Add(new SourceViewModel(s, Dialogs, this));
        SelectedSource = Sources.FirstOrDefault();
        RebuildMappings();
        Preview.Show(new GenerationResult());
    }

    private void RebuildMappings()
    {
        var selRes = _selectedResource?.Model.Id;
        Resources.Clear();
        foreach (var r in _profile.Resources) Resources.Add(new MappingViewModel(r, this));
        Fiches.Clear();
        foreach (var f in _profile.Fiches) Fiches.Add(new MappingViewModel(f, this));
        SelectedResource = Resources.FirstOrDefault(r => r.Model.Id == selRes) ?? Resources.FirstOrDefault();
        SelectedFiche = Fiches.FirstOrDefault();
    }

    // ---------- Sources ----------

    private void AddSource()
    {
        var path = Dialogs.OpenFile("Add a source file (CSV or Excel)", SourceFilter);
        if (path is null) return;
        var def = new SourceDefinition
        {
            Name = Path.GetFileNameWithoutExtension(path),
            Path = path,
            Kind = SourceDefinition.KindFromPath(path)
        };
        _profile.Sources.Add(def);
        var vm = new SourceViewModel(def, Dialogs, this);
        Sources.Add(vm);
        SelectedSource = vm;

        // Première source : on la branche sur les ressources « par ligne » et la fiche
        foreach (var m in Resources.Concat(Fiches).Where(m => m.Source is null)) m.AttachSource(vm);
        MarkDirty();
        _lastCommand = ReportAdded(vm);
    }

    private async Task ReportAdded(SourceViewModel vm)
    {
        await vm.LoadTask;
        Status = vm.HasError ? vm.Error! : $"Source added: {vm.Info}. Check the header row (and the sheet for Excel).";
    }

    /// <summary>Même configuration, autre fichier (ex. l'année suivante) : les mappings sont conservés.</summary>
    private void RemoveSource()
    {
        if (_selectedSource is not { } s) return;
        var users = Resources.Concat(Fiches).Where(m => m.Source == s).Select(m => m.Name).ToList();
        if (!Dialogs.Confirm($"Remove the source \"{s.Name}\"?" + (users.Count > 0 ? $"\nIt is used by: {string.Join(", ", users)}" : ""))) return;
        _profile.Sources.Remove(s.Definition);
        Sources.Remove(s); // d'abord hors de la liste : le null qui suit est alors un vrai choix
        foreach (var m in Resources.Concat(Fiches).Where(m => m.Source == s)) m.Source = null;
        SelectedSource = Sources.FirstOrDefault();
        MarkDirty();
    }

    // ---------- Ressources ----------

    private void AddResource(string? kind)
    {
        if (AllLocked) { Dialogs.Info("Everything is locked 🔒: click Unlock all to add a resource."); return; }
        if (_catalog is null || _format is null) return;
        var k = kind switch { "contact" => LineKind.Contact, "organisation" => LineKind.Organisation, _ => LineKind.Person };
        var target = _catalog.Resources.First(r => r.Kind == k);
        var rm = new ResourceMapping
        {
            Name = k switch { LineKind.Contact => "Contact", LineKind.Organisation => "Organisation", _ => "Personnes" } + $" {_profile.Resources.Count + 1}",
            S = target.S,
            Scope = k == LineKind.Person ? ResourceScope.PerRow : ResourceScope.Fixed,
            SourceId = Sources.FirstOrDefault()?.Definition.Id
        };
        var key = rm.Field("k");
        key.Mode = rm.Scope == ResourceScope.PerRow ? MappingMode.Template : MappingMode.Constant;
        key.Value = rm.Scope == ResourceScope.PerRow ? $"R{_profile.Resources.Count + 1}-{{#row}}" : $"R{_profile.Resources.Count + 1}";
        _profile.Resources.Add(rm);
        var vm = new MappingViewModel(rm, this);
        Resources.Add(vm);
        SelectedResource = vm;
        OnResourcesRenamed();
        MarkDirty();
    }

    // ---------- Verrou général 🔒 : toutes les ressources et fiches du type de fiche ----------

    /// <summary>Tout est verrouillé (ressources et fiches) : rien n'est modifiable jusqu'au déverrouillage.</summary>
    public bool AllLocked => Resources.Count + Fiches.Count > 0 && Resources.Concat(Fiches).All(m => m.IsLocked);
    public bool NotAllLocked => !AllLocked;
    public string LockAllIcon => AllLocked ? "\uE72E" : "\uE785";
    public string LockAllLabel => AllLocked ? "Unlock all" : "Lock all";

    /// <summary>Verrouille tout (ou déverrouille tout si tout est déjà verrouillé) ; enregistré avec la configuration.</summary>
    public RelayCommand LockAllCommand => _lockAll ??= new RelayCommand(() =>
    {
        var lockIt = !AllLocked;
        foreach (var m in Resources.Concat(Fiches)) m.IsLocked = lockIt;
        NotifyLocks();
        SaveCurrent();
        Status = lockIt ? $"🔒 All resources and fiches of {_format?.Title} are locked until you unlock them." : "🔓 Unlocked: you can change the resources and fiches.";
    }, () => _format != null);
    private RelayCommand? _lockAll;

    internal void NotifyLocks()
    {
        foreach (var c in new[] { AddResourceCommand, RemoveResourceCommand, ShareResourceCommand, OpenSharedPickerCommand, MoveResourceUpCommand, MoveResourceDownCommand })
            c.Refresh();
        OnPropertyChanged(nameof(AllLocked));
        OnPropertyChanged(nameof(NotAllLocked));
        OnPropertyChanged(nameof(LockAllIcon));
        OnPropertyChanged(nameof(LockAllLabel));
    }

    // ---------- Ordre des ressources dans le fichier ----------

    public IReadOnlyList<Option<ResourceOrder>> ResourceOrderOptions { get; } = new[]
    {
        new Option<ResourceOrder>(ResourceOrder.ResourceList, "As in this list (▲▼)"),
        new Option<ResourceOrder>(ResourceOrder.ByType, "By type: contacts, organisations, persons"),
        new Option<ResourceOrder>(ResourceOrder.FirstUse, "In the order the fiches use them")
    };

    /// <summary>Ordre des ressources dans le fichier généré (enregistré avec la configuration du type de fiche).</summary>
    public ResourceOrder ResourceOrder
    {
        get => _profile.ResourceOrder;
        set
        {
            if (AllLocked) { OnPropertyChanged(); return; } // 🔒
            if (_profile.ResourceOrder == value) return;
            _profile.ResourceOrder = value;
            OnPropertyChanged();
            MarkDirty();
            if (_tab == 3 && _format != null) _lastCommand = Guard(() => GenerateAsync());
        }
    }

    public RelayCommand MoveResourceUpCommand => _resUp ??= new RelayCommand(p => MoveResource(p as MappingViewModel ?? _selectedResource, -1), _ => !AllLocked);
    public RelayCommand MoveResourceDownCommand => _resDown ??= new RelayCommand(p => MoveResource(p as MappingViewModel ?? _selectedResource, +1), _ => !AllLocked);
    private RelayCommand? _resUp, _resDown;

    /// <summary>Déplace une ressource dans la liste (et donc dans le fichier quand l'ordre suit la liste).</summary>
    public void MoveResource(MappingViewModel? vm, int delta)
    {
        if (vm?.Model is not ResourceMapping rm || AllLocked) return;
        var i = _profile.Resources.IndexOf(rm);
        var j = i + delta;
        if (i < 0 || j < 0 || j >= _profile.Resources.Count) return;
        _profile.Resources.RemoveAt(i);
        _profile.Resources.Insert(j, rm);
        var vi = Resources.IndexOf(vm);
        if (vi >= 0 && vi + delta >= 0 && vi + delta < Resources.Count) Resources.Move(vi, vi + delta);
        SelectedResource = vm;
        MarkDirty();
    }

    /// <summary>
    /// Corbeille : une ressource propre à ce type de fiche est supprimée ; une ressource partagée est seulement
    /// déliée de ce type (elle reste dans la bibliothèque et dans les autres types).
    /// </summary>
    private void RemoveResource(MappingViewModel? target = null)
    {
        if ((target ?? _selectedResource) is not { } r) return;
        if (r.IsLocked) { Dialogs.Info($"\"{r.Name}\" is locked 🔒: unlock it first to delete it."); return; }
        var used = _profile.Fiches.Any(f => f.Fields.Values.Any(x => x.Mode == MappingMode.Resource && x.ResourceId == r.Model.Id));
        var question = r.IsShared
            ? $"Unlink the shared resource \"{r.Name}\" from {_format?.Title}?\n\nIt stays in the shared library and in the other certificate types ({SharedUsage(r.Model.Id)})."
            : $"Delete the resource \"{r.Name}\"?\n\nIt is only used by {_format?.Title}: it will be lost.";
        if (!Dialogs.Confirm(question + (used ? "\nThe mapping zones that refer to it will be cleared." : ""))) return;
        foreach (var f in _profile.Fiches.SelectMany(f => f.Fields.Values).Where(x => x.Mode == MappingMode.Resource && x.ResourceId == r.Model.Id))
        { f.Mode = MappingMode.None; f.ResourceId = null; }
        _profile.Resources.Remove((ResourceMapping)r.Model);
        Resources.Remove(r);
        SelectedResource = Resources.FirstOrDefault();
        RebuildMappings();
        MarkDirty();
        Status = r.IsShared ? $"\"{r.Name}\" unlinked from {_format?.Title} (still in the shared library)." : $"\"{r.Name}\" deleted.";
    }

    /// <summary>Noms ou liste des ressources modifiés : met à jour les listes déroulantes du mapping.</summary>
    public void OnResourcesRenamed()
    {
        foreach (var f in Fiches) f.OnResourcesChanged();
    }

    public void RefreshFichePreviews() => _selectedFiche?.RefreshPreview();

    // ---------- Ressources partagées (bibliothèque commune à tous les types de fiche) ----------

    private bool _sharedPickerOpen;

    /// <summary>Ressources de la bibliothèque, pour « Add a resource › From the shared library ».</summary>
    public ObservableCollection<SharedResourceItem> SharedLibrary { get; } = new();

    public bool IsSharedPickerOpen
    {
        get => _sharedPickerOpen;
        set { if (SetProperty(ref _sharedPickerOpen, value) && value) RefreshSharedLibrary(); }
    }

    public bool HasSharedLibrary => _shared.Items.Count > 0;
    public bool NoSharedLibrary => !HasSharedLibrary;
    public string ShareLabel => _selectedResource?.IsShared == true
        ? $"Unlink (own copy for {_format?.Title})"
        : "🔗 Share with other certificate types";

    public string ShareTooltip => _selectedResource?.IsShared == true
        ? $"{_format?.Title} gets its own copy that you can change freely; the other certificate types keep the shared version."
        : "Saves this resource in the shared library: you can then add it to other certificate types (Add a resource › From the shared library), and a change made anywhere applies everywhere.";

    public string RemoveLabel => _selectedResource?.IsShared == true ? $"Unlink from {_format?.Title}" : "Delete";

    /// <summary>Types de fiche dont la configuration utilise la ressource partagée (ex. « 281.10, 281.50 »).</summary>
    public string SharedUsage(Guid id)
    {
        var titles = new SortedSet<string>(StringComparer.Ordinal);
        if (_format != null && _profile.Resources.Any(r => r.Id == id && r.Shared)) titles.Add(_format.Title);
        try
        {
            if (Directory.Exists(ConfigFolder))
                foreach (var file in Directory.GetFiles(ConfigFolder, "*.json"))
                {
                    var title = Path.GetFileNameWithoutExtension(file);
                    if (title == _format?.Title || titles.Contains(title)) continue;
                    try
                    {
                        if (Profile.Load(file).Resources.Any(r => r.Id == id && r.Shared)) titles.Add(title);
                    }
                    catch (Exception ex) when (ex is IOException or InvalidDataException or System.Text.Json.JsonException) { }
                }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return titles.Count == 0 ? "not used yet" : "used in " + string.Join(", ", titles);
    }

    private void RefreshSharedLibrary()
    {
        SharedLibrary.Clear();
        foreach (var item in _shared.Items.OrderBy(i => Bow2.KindOf(i.S)).ThenBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase))
            SharedLibrary.Add(new SharedResourceItem(item.Id, item.Name, KindName(item), SharedUsage(item.Id),
                                                     _profile.Resources.Any(r => r.Id == item.Id)));
        OnPropertyChanged(nameof(HasSharedLibrary));
        OnPropertyChanged(nameof(NoSharedLibrary));
    }

    private static string KindName(ResourceMapping r) => Bow2.KindOf(r.S) switch
    {
        LineKind.Contact => "Contact",
        LineKind.Organisation => "Organisation",
        _ => "People"
    } + (r.Scope == ResourceScope.PerRow ? " (per row)" : "");

    /// <summary>Partage la ressource sélectionnée, ou en fait une copie propre à ce type de fiche.</summary>
    private void ToggleShare()
    {
        if (_selectedResource is { IsLocked: true }) { Dialogs.Info($"\"{_selectedResource.Name}\" is locked 🔒: unlock it first."); return; }
        if (_selectedResource?.Model is not ResourceMapping rm) return;
        if (!rm.Shared)
        {
            if (string.IsNullOrWhiteSpace(rm.Name)) { Dialogs.Info("Give the resource a title first: it is how you will find it in the other certificate types."); return; }
            rm.Shared = true;
            _shared.Put(rm);
            SaveLibrary();
            Status = $"\"{rm.Name}\" is now shared: add it to other certificate types with \"Add a resource › From the shared library\".";
        }
        else
        {
            if (!Dialogs.Confirm($"Unlink \"{rm.Name}\" from the shared library in {_format?.Title}?\n\nThis certificate type gets its own copy, which you can change freely. " +
                                 "The shared version stays in the library for the other types.")) return;
            // Nouvel identifiant : la copie ne se confond plus avec la ressource partagée
            var old = rm.Id;
            rm.Id = Guid.NewGuid();
            rm.Shared = false;
            foreach (var f in _profile.Fiches.Concat<TargetMapping>(_profile.Resources).SelectMany(m => m.Fields.Values)
                         .Where(f => f.Mode == MappingMode.Resource && f.ResourceId == old))
                f.ResourceId = rm.Id;
            RebuildMappings();
            Status = $"\"{rm.Name}\" is now specific to {_format?.Title}.";
        }
        _selectedResource?.NotifyShared();
        OnPropertyChanged(nameof(ShareLabel));
        OnPropertyChanged(nameof(ShareTooltip));
        OnPropertyChanged(nameof(RemoveLabel));
        OnResourcesRenamed();
        MarkDirty();
        SaveCurrent();
    }

    private void AddShared(SharedResourceItem? item)
    {
        if (AllLocked) { Dialogs.Info("Everything is locked 🔒: click Unlock all to add a resource."); return; }
        if (item is null || _format is null) return;
        IsSharedPickerOpen = false;
        if (Resources.FirstOrDefault(r => r.Model.Id == item.Id) is { } existing) { SelectedResource = existing; return; }
        if (_shared.CreateLocal(item.Id, Sources.FirstOrDefault()?.Definition.Id) is not { } local) return;
        _profile.Resources.Add(local);
        var vm = new MappingViewModel(local, this);
        Resources.Add(vm);
        SelectedResource = vm;
        OnResourcesRenamed();
        MarkDirty();
        SaveCurrent();
        Status = $"\"{local.Name}\" added from the shared library: select it in the Mapping tab where a reference is needed.";
    }

    private void DeleteShared(SharedResourceItem? item)
    {
        if (item is null) return;
        if (!Dialogs.Confirm($"Delete \"{item.Title}\" from the shared library?\n\nCertificate types that use it keep their own copy ({item.UsedIn}).")) return;
        _shared.Remove(item.Id);
        SaveLibrary();
        foreach (var r in _profile.Resources.Where(r => r.Id == item.Id)) r.Shared = false;
        foreach (var r in Resources) r.NotifyShared();
        OnPropertyChanged(nameof(ShareLabel));
        RefreshSharedLibrary();
        SaveCurrent();
    }

    private void SaveLibrary()
    {
        try { _shared.Save(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Status = $"Could not save the shared resources: {ex.Message}"; }
    }

    // ---------- 🏢 Directory : sociétés, contacts et personnes (CRUD) ----------

    private bool _directoryOpen;
    private MappingViewModel? _selectedEntry;
    private string _directorySearch = "";

    /// <summary>Entrées de l'annuaire (= bibliothèque partagée), filtrées par la recherche.</summary>
    public ObservableCollection<MappingViewModel> DirectoryEntries { get; } = new();

    public bool IsDirectoryOpen
    {
        get => _directoryOpen;
        set
        {
            if (_directoryOpen == value) return;
            if (value)
            {
                if (_catalog is null) { Dialogs.Info("Load the SPF schemas first (⚙ Preferences)."); return; }
                SaveCurrent(); // les ressources partagées modifiées dans l'onglet Resources passent dans l'annuaire
                _directoryOpen = true;
                RefreshDirectory();
            }
            else
            {
                _directoryOpen = false;
                SaveLibrary();
                // Les types de fiche qui utilisent ces entrées reprennent les modifications
                if (_format != null && _profile.Resources.Any(r => r.Shared))
                {
                    _shared.Sync(_profile);
                    RebuildMappings();
                    SaveCurrent();
                }
                RefreshFichePreviews();
                SelectedEntry = null;
                DirectoryEntries.Clear();
            }
            OnPropertyChanged();
        }
    }

    public string DirectorySearch
    {
        get => _directorySearch;
        set { if (SetProperty(ref _directorySearch, value ?? "")) RefreshDirectory(); }
    }

    public MappingViewModel? SelectedEntry
    {
        get => _selectedEntry;
        set
        {
            if (!SetProperty(ref _selectedEntry, value)) return;
            OnPropertyChanged(nameof(HasSelectedEntry));
            OnPropertyChanged(nameof(NoSelectedEntry));
            DeleteEntryCommand.Refresh();
            DuplicateEntryCommand.Refresh();
            value?.RefreshPreview();
        }
    }

    public bool HasSelectedEntry => _selectedEntry != null;
    public bool NoSelectedEntry => _selectedEntry is null;
    public string DirectorySummary => $"{_shared.Items.Count} entr{(_shared.Items.Count == 1 ? "y" : "ies")} — " +
        "use them in a fiche with \"Directory (per row)\" on a reference zone (debtor, contact…), or add them to a certificate type with \"From the shared library\".";

    public RelayCommand OpenDirectoryCommand => _openDirectory ??= new RelayCommand(() => IsDirectoryOpen = true);
    public RelayCommand CloseDirectoryCommand => _closeDirectory ??= new RelayCommand(() => IsDirectoryOpen = false);
    public RelayCommand AddEntryCommand => _addEntry ??= new RelayCommand(p => AddEntry(p as string));
    public RelayCommand DuplicateEntryCommand => _duplicateEntry ??= new RelayCommand(DuplicateEntry, () => _selectedEntry != null);
    public RelayCommand DeleteEntryCommand => _deleteEntry ??= new RelayCommand(p => DeleteEntry(p as MappingViewModel ?? _selectedEntry), p => p is MappingViewModel || _selectedEntry != null);
    private RelayCommand? _openDirectory, _closeDirectory, _addEntry, _duplicateEntry, _deleteEntry;

    private void RefreshDirectory()
    {
        var keep = _selectedEntry?.Model.Id;
        var words = _directorySearch.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        DirectoryEntries.Clear();
        foreach (var e in _shared.Items
                     .OrderBy(e => _catalog?.Find(e.S)?.Kind switch { LineKind.Organisation => 0, LineKind.Contact => 1, _ => 2 })
                     .ThenBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            var text = $"{e.Name} {e.Codes} {string.Join(" ", e.Fields.Values.Select(f => f.Value))}";
            if (words.All(w => text.Contains(w, StringComparison.CurrentCultureIgnoreCase)))
                DirectoryEntries.Add(new MappingViewModel(e, this, isDirectoryEntry: true));
        }
        SelectedEntry = DirectoryEntries.FirstOrDefault(e => e.Model.Id == keep) ?? DirectoryEntries.FirstOrDefault();
        OnPropertyChanged(nameof(DirectorySummary));
    }

    private void AddEntry(string? kind)
    {
        if (_catalog is null) return;
        var k = kind switch { "contact" => LineKind.Contact, "person" => LineKind.Person, _ => LineKind.Organisation };
        var n = _shared.Items.Count(i => _catalog.Find(i.S)?.Kind == k) + 1;
        var entry = new ResourceMapping
        {
            Name = k switch { LineKind.Contact => "New contact", LineKind.Person => "New person", _ => "New company" } + $" {n}",
            S = _catalog.Resources.First(r => r.Kind == k).S,
            Scope = ResourceScope.Fixed,
            Shared = true
        };
        var key = entry.Field("k");
        key.Mode = MappingMode.Constant;
        key.Value = (k switch { LineKind.Contact => "CONTACT", LineKind.Person => "PERSON", _ => "ORG" }) + $"-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}";
        if (k != LineKind.Contact) { var c = entry.Field("a.l"); c.Mode = MappingMode.Constant; c.Value = "150"; } // Belgique
        _shared.Items.Add(entry);
        SaveLibrary();
        _directorySearch = "";
        OnPropertyChanged(nameof(DirectorySearch));
        RefreshDirectory();
        SelectedEntry = DirectoryEntries.FirstOrDefault(e => e.Model.Id == entry.Id);
        Status = $"\"{entry.Name}\" added to the Directory: fill in its title, codes and zones.";
    }

    private void DuplicateEntry()
    {
        if (_selectedEntry?.Model is not ResourceMapping src) return;
        var copy = System.Text.Json.JsonSerializer.Deserialize<ResourceMapping>(System.Text.Json.JsonSerializer.Serialize(src, Profile.JsonOptions), Profile.JsonOptions)!;
        copy.Id = Guid.NewGuid();
        copy.Name = src.Name + " (copy)";
        copy.Codes = null; // les codes doivent rester uniques
        if (copy.Fields.TryGetValue("k", out var k) && k.Mode == MappingMode.Constant) k.Value = $"{k.Value}-2";
        _shared.Items.Add(copy);
        SaveLibrary();
        RefreshDirectory();
        SelectedEntry = DirectoryEntries.FirstOrDefault(e => e.Model.Id == copy.Id);
        Status = $"\"{copy.Name}\" created: change its key, codes and data.";
    }

    private void DeleteEntry(MappingViewModel? vm)
    {
        if (vm?.Model is not ResourceMapping entry) return;
        if (vm.IsLocked) { Dialogs.Info($"\"{entry.Name}\" is locked 🔒: unlock it first to delete it."); return; }
        var usage = SharedUsage(entry.Id);
        if (!Dialogs.Confirm($"Delete \"{entry.Name}\" from the Directory?\n\n" +
                             "Fiches that find it with \"Directory (per row)\" will report its codes as unknown. " +
                             $"Certificate types that added it as a resource keep their own copy ({usage}).")) return;
        _shared.Remove(entry.Id);
        foreach (var r in _profile.Resources.Where(r => r.Id == entry.Id)) r.Shared = false;
        SaveLibrary();
        RefreshDirectory();
        Status = $"\"{entry.Name}\" deleted from the Directory.";
    }

    // ---------- 🗂 Registre des clés (d'une année à l'autre) ----------

    private KeyRegistry? _registry;
    private bool _registryOpen;
    private string _registrySearch = "";

    public KeyRegistry Registry => _registry ??= KeyRegistry.Load();

    /// <summary>Option : reprendre les clés du registre à la génération et y noter les personnes / organisations à l'export.</summary>
    public bool RegistryEnabled
    {
        get => _settings.RegistryEnabled;
        set
        {
            if (_settings.RegistryEnabled == value) return;
            _settings.RegistryEnabled = value;
            _settings.Save();
            OnPropertyChanged();
            if (_tab == 3 && _format != null) _lastCommand = Guard(() => GenerateAsync());
        }
    }

    public ObservableCollection<RegistryEntry> RegistryEntries { get; } = new();
    public string RegistrySummary => $"{Registry.Entries.Count} entr{(Registry.Entries.Count == 1 ? "y" : "ies")} " +
        $"({Registry.Entries.Count(e => e.Kind == "person")} persons, {Registry.Entries.Count(e => e.Kind == "organisation")} organisations)";

    public bool IsRegistryOpen
    {
        get => _registryOpen;
        set
        {
            if (_registryOpen == value) return;
            _registryOpen = value;
            if (value) RefreshRegistry();
            else
            {
                try { Registry.Save(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Status = $"Could not save the key registry: {ex.Message}"; }
                if (_tab == 3 && _format != null && RegistryEnabled) _lastCommand = Guard(() => GenerateAsync());
            }
            OnPropertyChanged();
        }
    }

    public string RegistrySearch
    {
        get => _registrySearch;
        set { if (SetProperty(ref _registrySearch, value ?? "")) RefreshRegistry(); }
    }

    // ---------- Aperçu du schéma (fichier de règles du SPF contenu dans le zip) ----------

    private bool _schemaViewOpen;
    public bool IsSchemaViewOpen { get => _schemaViewOpen; set => SetProperty(ref _schemaViewOpen, value); }
    public string SchemaViewTitle { get; private set; } = "";
    public string SchemaViewFile { get; private set; } = "";
    public string SchemaViewText { get; private set; } = "";
    private string? _schemaViewPath;

    /// <summary>Ouvre le schéma JSON de la fiche ou de la ressource (paramètre MappingViewModel ; à défaut, l'élément affiché).</summary>
    public RelayCommand ViewSchemaCommand => _viewSchema ??= new RelayCommand(p =>
    {
        var t = (p as MappingViewModel)?.Target ?? (p as TargetSchema) ?? _selectedResource?.Target ?? SelectedFormat;
        if (t is null) { Status = "Choose a certificate type first."; return; }
        SchemaViewTitle = t.DisplayName;
        _schemaViewPath = t.FilePath;
        SchemaViewFile = t.FilePath is null ? t.S : $"{Path.GetFileName(Path.GetDirectoryName(t.FilePath))}/{Path.GetFileName(t.FilePath)}  ·  {t.S}";
        SchemaViewText = t.Schema.ToJsonString(new System.Text.Json.JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        });
        OnPropertyChanged(nameof(SchemaViewTitle)); OnPropertyChanged(nameof(SchemaViewFile)); OnPropertyChanged(nameof(SchemaViewText));
        IsSchemaViewOpen = true;
    });
    private RelayCommand? _viewSchema;
    public RelayCommand CloseSchemaViewCommand => _closeSchemaView ??= new RelayCommand(() => IsSchemaViewOpen = false);
    private RelayCommand? _closeSchemaView;
    public RelayCommand CopySchemaCommand => _copySchema ??= new RelayCommand(() => { Dialogs.CopyToClipboard(SchemaViewText); Status = "Schema copied to the clipboard."; });
    private RelayCommand? _copySchema;
    public RelayCommand OpenSchemaFolderCommand => _openSchemaFolder ??= new RelayCommand(() =>
    { if (_schemaViewPath is not null && Path.GetDirectoryName(_schemaViewPath) is string d) Dialogs.OpenFolder(d); });
    private RelayCommand? _openSchemaFolder;

    public RelayCommand OpenRegistryCommand => _openRegistry ??= new RelayCommand(() => IsRegistryOpen = true);
    public RelayCommand CloseRegistryCommand => _closeRegistry ??= new RelayCommand(() => IsRegistryOpen = false);
    public RelayCommand DeleteRegistryEntryCommand => _deleteRegistry ??= new RelayCommand(p =>
    {
        if (p is not RegistryEntry e || !Dialogs.Confirm($"Remove \"{e.Display}\" ({e.Key}) from the key registry?\n\nNext time, it gets the key of the configuration again.")) return;
        Registry.Entries.Remove(e);
        RefreshRegistry();
    });
    private RelayCommand? _openRegistry, _closeRegistry, _deleteRegistry;

    private void RefreshRegistry()
    {
        var words = ValueConverter.Normalize(_registrySearch).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        RegistryEntries.Clear();
        foreach (var e in Registry.Entries.OrderBy(e => e.Kind).ThenBy(e => e.Display, StringComparer.CurrentCultureIgnoreCase))
        {
            var text = ValueConverter.Normalize($"{e.Key} {e.Display} {e.Ssin} {e.Cbe} {e.PostalCode} {e.FormatsLabel} {e.Years}");
            if (words.All(text.Contains)) RegistryEntries.Add(e);
        }
        OnPropertyChanged(nameof(RegistrySummary));
    }

    // ---------- Préférences : formats d'attestation ----------

    private string _formatSearch = "";
    private List<FormatViewModel> _allFormats = new();
    public ObservableCollection<FormatViewModel> Formats { get; } = new();

    /// <summary>Coché dans les préférences : par numéro de fiche (« 281.10 »), valable pour toutes les années.</summary>
    public bool IsFormatVisible(TargetSchema t) =>
        _settings.VisibleFiches is { } v && (v.Contains(t.Title) || v.Contains(t.S));

    public string FormatSearch
    {
        get => _formatSearch;
        set { if (SetProperty(ref _formatSearch, value)) FilterFormats(); }
    }

    public string FormatsSummary => _catalog is null ? "" :
        $"{_allFormats.Count(f => f.IsVisible)} of {_allFormats.Count} type(s) ticked";

    /// <summary>
    /// Case de l'en-tête « Utiliser » : true = tous les formats affichés cochés, false = aucun, null = mélange.
    /// La cocher / décocher s'applique aux formats affichés (la recherche en limite la portée).
    /// </summary>
    public bool? AllFormatsChecked
    {
        get
        {
            if (Formats.Count == 0) return false;
            var on = Formats.Count(f => f.IsVisible);
            return on == 0 ? false : on == Formats.Count ? true : null;
        }
        set => SetFormats(_ => value == true);
    }

    public RelayCommand CheckAllFormatsCommand => _checkAll ??= new RelayCommand(() => SetFormats(_ => true));
    public RelayCommand UncheckAllFormatsCommand => _uncheckAll ??= new RelayCommand(() => SetFormats(_ => false));
    public RelayCommand CheckUsedFormatsCommand => _checkUsed ??= new RelayCommand(() => SetFormats(f => f.IsConfigured));
    private RelayCommand? _checkAll, _uncheckAll, _checkUsed;

    private void RebuildFormats()
    {
        // Un format par numéro de fiche (dans l'année sélectionnée, sinon la plus récente)
        _allFormats = _catalog?.Fiches.GroupBy(f => f.Title)
            .Select(g => g.FirstOrDefault(f => f.Year == _year) ?? g.First())
            .Select(f => new FormatViewModel(f, this)).ToList() ?? new();
        RefreshFormatUsage();
        FilterFormats();
    }

    private void FilterFormats()
    {
        var q = ValueConverter.Normalize(_formatSearch);
        Formats.Clear();
        foreach (var f in _allFormats.Where(f => q.Length == 0 || ValueConverter.Normalize(f.Title + " " + f.Description).Contains(q)))
            Formats.Add(f);
        OnPropertyChanged(nameof(FormatsSummary));
        OnPropertyChanged(nameof(AllFormatsChecked));
    }

    /// <summary>Applique un choix sur les formats affichés (la recherche limite la portée des boutons).</summary>
    private void SetFormats(Func<FormatViewModel, bool> visible)
    {
        foreach (var f in Formats) f.SetVisible(visible(f));
        SaveVisibleFormats();
    }

    internal void SaveVisibleFormats()
    {
        var on = _allFormats.Where(f => f.IsVisible).Select(f => f.Title).ToList();
        _settings.VisibleFiches = on;
        _settings.Save();
        OnPropertyChanged(nameof(FormatsSummary));
        OnPropertyChanged(nameof(AllFormatsChecked));
        OnPropertyChanged(nameof(FormatOptions));
        OnPropertyChanged(nameof(NoFormatHint));
    }

    /// <summary>Indique, dans les préférences, les formats qui ont déjà une configuration.</summary>
    public void RefreshFormatUsage()
    {
        foreach (var f in _allFormats) f.IsConfigured = HasConfig(f.Title) || HasConfig(f.S) || (f.Title == _format?.Title && _dirty);
    }

    // ---------- Options d'export ----------

    // ---------- Anonymisation ----------

    // Un seul anonymiseur pour toute la session : mêmes valeurs fictives dans l'aperçu du mapping, l'onglet Aperçu et l'export
    private readonly Anonymizer _anonymizer = CreateAnonymizer();

    private static Anonymizer CreateAnonymizer()
    {
        var st = AnonymizationRules.LoadSettings();
        return new Anonymizer { Rules = st.Rules, Excluded = st.Excluded.ToHashSet() };
    }

    // ---------- Règles d'anonymisation (fenêtre « Rules… » : un onglet par ressource) ----------

    private bool _rulesOpen;
    private RuleGroupViewModel? _selectedRuleGroup;

    /// <summary>Onglets : « All resources », puis chaque ressource du type de fiche, puis les entrées de l'annuaire.</summary>
    public ObservableCollection<RuleGroupViewModel> RuleGroups { get; } = new();

    public RuleGroupViewModel? SelectedRuleGroup
    {
        get => _selectedRuleGroup;
        set => SetProperty(ref _selectedRuleGroup, value);
    }

    public IReadOnlyList<string> AnonTargets { get; } = new[] { "any", "person", "contact", "organisation", "fiche" };
    public IReadOnlyList<Option<AnonAction>> AnonActions { get; } = new[]
    {
        new Option<AnonAction>(AnonAction.Keep, "Keep (real value)"),
        new Option<AnonAction>(AnonAction.Fake, "Fake (valid)"),
        new Option<AnonAction>(AnonAction.Fixed, "Fixed value"),
        new Option<AnonAction>(AnonAction.RandomNumber, "Random number"),
        new Option<AnonAction>(AnonAction.RandomNear, "Random near value (± % or ± days)"),
        new Option<AnonAction>(AnonAction.RandomText, "Random text (pattern)"),
        new Option<AnonAction>(AnonAction.Remove, "Remove"),
        new Option<AnonAction>(AnonAction.SameAs, "Same as rule… (ID in Value)")
    };

    /// <summary>Prochain ID libre (R1, R2…) parmi toutes les règles de la fenêtre.</summary>
    internal string NextRuleId()
    {
        var max = RuleGroups.SelectMany(g => g.Rules)
            .Select(r => r.Id is { } id && id.Length > 1 && (id[0] is 'R' or 'r') && int.TryParse(id[1..], out var n) ? n : 0)
            .DefaultIfEmpty(0).Max();
        return $"R{max + 1}";
    }

    public bool IsRulesOpen
    {
        get => _rulesOpen;
        set
        {
            if (_rulesOpen == value) return;
            _rulesOpen = value;
            if (value) BuildRuleGroups(_anonymizer.Rules);
            else ApplyRules();
            OnPropertyChanged();
        }
    }

    public RelayCommand OpenRulesCommand => _openRules ??= new RelayCommand(() => IsRulesOpen = true);
    public RelayCommand CloseRulesCommand => _closeRules ??= new RelayCommand(() => IsRulesOpen = false);
    public RelayCommand ResetRulesCommand => _resetRules ??= new RelayCommand(() =>
    {
        if (!Dialogs.Confirm("Replace all your anonymization rules (every tab) with the default ones?")) return;
        BuildRuleGroups(AnonymizationRules.Defaults());
    });
    private RelayCommand? _openRules, _closeRules, _resetRules;

    private void BuildRuleGroups(IEnumerable<AnonRule> rules)
    {
        var list = rules.ToList();
        AnonymizationRules.EnsureIds(list);
        RuleGroups.Clear();
        RuleGroups.Add(new RuleGroupViewModel(null, "⚙ General rules (every resource)", "any",
                                              "Default rules for every resource, contact, organisation and fiche — used when the element has no rule of its own for a zone",
                                              list.Where(r => r.ResourceId is null), "Applied to everything below"));
        string KindOf(ResourceMapping r) => _catalog?.Find(r.S)?.Kind switch
        {
            LineKind.Person => "person", LineKind.Contact => "contact", LineKind.Organisation => "organisation", _ => "any"
        };
        foreach (var r in _profile.Resources)
            RuleGroups.Add(new RuleGroupViewModel(r.Id, r.Name, KindOf(r), $"Rules for \"{r.Name}\" only — tried before the general rules",
                                                  list.Where(x => x.ResourceId == r.Id), $"Resource · {KindOf(r)}", !_anonymizer.Excluded.Contains(r.Id)));
        foreach (var f in _profile.Fiches)
        {
            var code = _catalog?.Find(f.S)?.Title ?? _format?.Title ?? "fiche";
            RuleGroups.Add(new RuleGroupViewModel(f.Id, $"📄 Fiche {code}", "fiche", $"Rules for the zones of the fiche {code} (amounts…) — tried before the general rules",
                                                  list.Where(x => x.ResourceId == f.Id), "Fiche · amounts", !_anonymizer.Excluded.Contains(f.Id)));
        }
        foreach (var e in _shared.Items.Where(e => _profile.Resources.All(r => r.Id != e.Id)))
            RuleGroups.Add(new RuleGroupViewModel(e.Id, "🏢 " + e.Name, KindOf(e), $"Rules for the Directory entry \"{e.Name}\" only — tried before the general rules",
                                                  list.Where(x => x.ResourceId == e.Id), $"Directory · {KindOf(e)}", !_anonymizer.Excluded.Contains(e.Id)));
        // Règles d'une ressource d'un autre type de fiche : gardées dans un onglet à part
        foreach (var orphan in list.Where(x => x.ResourceId is Guid id && RuleGroups.All(g => g.ResourceId != id)).GroupBy(x => x.ResourceId))
            RuleGroups.Add(new RuleGroupViewModel(orphan.Key, orphan.First().ResourceName ?? "Other resource", "any",
                                                  "Resource of another certificate type: these rules apply there", orphan, "Other certificate type"));
        // Zones proposées : celles de l'élément (non calculées) ; pour les règles générales, toutes, sans doublon
        IReadOnlyList<Option<string>> ZonesOf(string s) => _catalog?.Find(s)?.Fields.Where(f => !f.ReadOnly)
            .Select(f => new Option<string>(f.Path, $"{f.Path} — {f.Title}")).ToList() ?? new List<Option<string>>();
        var bySchema = _profile.Resources.Concat<TargetMapping>(_profile.Fiches).Concat(_shared.Items)
            .GroupBy(m => m.Id).ToDictionary(g => g.Key, g => g.First().S);
        foreach (var g in RuleGroups)
            g.ZoneOptions = g.ResourceId is Guid id && bySchema.TryGetValue(id, out var s) ? ZonesOf(s)
                : bySchema.Values.Distinct().SelectMany(ZonesOf).GroupBy(o => o.Value).Select(x => x.First()).OrderBy(o => o.Value).ToList();
        // Règles générales : zones filtrées selon le type de ligne choisi (person → zones des personnes, fiche → codes de la fiche…)
        string KindOfSchema(string sch) => _catalog?.Find(sch)?.Kind switch
        {
            LineKind.Person => "person", LineKind.Contact => "contact", LineKind.Organisation => "organisation", LineKind.Fiche => "fiche", _ => "any"
        };
        var byKind = bySchema.Values.Distinct().GroupBy(KindOfSchema)
            .ToDictionary(k => k.Key, k => (IReadOnlyList<Option<string>>)k.SelectMany(ZonesOf).GroupBy(o => o.Value).Select(x => x.First()).OrderBy(o => o.Value).ToList());
        foreach (var g in RuleGroups.Where(g => g.ResourceId is null))
        {
            var all = g.ZoneOptions;
            g.ZoneLookup = t => t is null or "any" ? all : byKind.TryGetValue(t, out var z) ? z : Array.Empty<Option<string>>();
        }
        foreach (var g in RuleGroups) foreach (var r in g.Rules) r.ZoneLookup = g.ZoneLookup;
        foreach (var g in RuleGroups) g.NextId = NextRuleId;
        SelectedRuleGroup = RuleGroups.FirstOrDefault();
    }

    /// <summary>Toutes les règles, dans l'ordre d'évaluation : celles des ressources d'abord, puis les règles générales.</summary>
    public List<AnonRule> CollectRules()
    {
        var result = new List<AnonRule>();
        AnonymizationRules.EnsureIds(RuleGroups.SelectMany(g => g.Rules));
        foreach (var g in RuleGroups.Where(g => g.ResourceId != null))
            // Élément connu : le type de ligne n'a pas à être choisi (any = toutes les lignes de cet élément)
            foreach (var r in g.Rules) { r.Target = "any"; r.ResourceId = g.ResourceId; r.ResourceName = g.Title.Replace("🏢 ", "").Replace("📄 ", ""); result.Add(r); }
        foreach (var r in RuleGroups.Where(g => g.ResourceId is null).SelectMany(g => g.Rules)) { r.ResourceId = null; r.ResourceName = null; result.Add(r); }
        return result;
    }

    /// <summary>Enregistre les règles et rafraîchit les aperçus (et la Preview si l'anonymisation est active).</summary>
    public void ApplyRules()
    {
        _anonymizer.Rules = CollectRules();
        // Ressources dont l'anonymisation est désactivée (case de chaque élément) ; celles d'autres types de fiche sont gardées
        var shown = RuleGroups.Where(g => g.ResourceId != null).Select(g => g.ResourceId!.Value).ToHashSet();
        _anonymizer.Excluded = _anonymizer.Excluded.Where(id => !shown.Contains(id))
            .Concat(RuleGroups.Where(g => g.ResourceId != null && !g.IsAnonymized).Select(g => g.ResourceId!.Value)).ToHashSet();
        try { AnonymizationRules.Save(_anonymizer.Rules, _anonymizer.Excluded); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Status = $"Could not save the anonymization rules: {ex.Message}"; }
        if (!_anonymize) return;
        _selectedResource?.RefreshPreview();
        _selectedFiche?.RefreshPreview();
        if (_tab == 3 && _format != null) _lastCommand = Guard(() => GenerateAsync());
    }
    private bool _anonymize;

    /// <summary>
    /// Remplace les données personnelles (personnes, contacts) par des valeurs fictives valides dans les aperçus et l'export.
    /// Non retenu à la fermeture : chaque démarrage repart sur des données réelles.
    /// </summary>
    public bool Anonymize
    {
        get => _anonymize;
        set
        {
            if (!SetProperty(ref _anonymize, value)) return;
            _selectedResource?.RefreshPreview();
            _selectedFiche?.RefreshPreview();
            Status = value ? "Anonymization on: persons and contacts get fictitious data in the previews and the export."
                           : "Anonymization off: real data.";
            if (_tab == 3 && _format != null) _lastCommand = Guard(() => GenerateAsync());
        }
    }

    public bool ExportSeparateResources
    {
        get => _settings.ExportSeparateResources;
        set { if (_settings.ExportSeparateResources == value) return; _settings.ExportSeparateResources = value; _settings.Save(); OnPropertyChanged(); OnPropertyChanged(nameof(ExportPlan)); }
    }

    /// <summary>Texte : vide = pas de limite.</summary>
    public string ExportMaxFiches
    {
        get => _settings.ExportMaxFiches?.ToString() ?? "";
        set
        {
            int? v = int.TryParse(value?.Trim(), out var n) && n > 0 ? n : null;
            if (_settings.ExportMaxFiches != v) { _settings.ExportMaxFiches = v; _settings.Save(); }
            OnPropertyChanged();
            OnPropertyChanged(nameof(ExportPlan));
        }
    }

    /// <summary>Écarter de l'export les fiches en erreur (et celles qui dépendent d'une ressource en erreur).</summary>
    public bool ExportSkipInvalid
    {
        get => _settings.ExportSkipInvalid;
        set { if (_settings.ExportSkipInvalid == value) return; _settings.ExportSkipInvalid = value; _settings.Save(); OnPropertyChanged(); OnPropertyChanged(nameof(ExportPlan)); }
    }

    // ---------- Déclarant exporté (un seul déclarant par envoi au SPF) ----------

    public const string AllDeclarants = "";
    private string _exportDeclarant = AllDeclarants;
    public ObservableCollection<Option<string>> ExportDeclarantOptions { get; } = new();
    /// <summary>Clé du déclarant (zone « d ») dont on exporte les fiches ; vide = tous.</summary>
    public string ExportDeclarant
    {
        get => _exportDeclarant;
        set
        {
            if (!SetProperty(ref _exportDeclarant, value ?? AllDeclarants) || _refreshingDeclarants) return;
            OnPropertyChanged(nameof(ExportPlan));
            if (Preview.Result != null) GenerateCommand.Execute(null); // b remplacé : on régénère
        }
    }
    public bool HasSeveralDeclarants => ExportDeclarantOptions.Count > 2;

    /// <summary>
    /// Toutes les ressources Organisation de l'attestation (partagées ou non) ; vide = tous les déclarants.
    /// Une ressource « par ligne » compte pour toutes les clés qu'elle produit.
    /// </summary>
    private bool _refreshingDeclarants;

    private void RefreshDeclarants()
    {
        _refreshingDeclarants = true;
        try { RefreshDeclarantsCore(); } finally { _refreshingDeclarants = false; }
    }

    private void RefreshDeclarantsCore()
    {
        var orgs = Resources.Where(r => r.Kind == LineKind.Organisation).ToList();
        var used = Preview.Result?.Declarants() ?? new();
        var keep = _exportDeclarant;
        ExportDeclarantOptions.Clear();
        ExportDeclarantOptions.Add(new Option<string>(AllDeclarants, "As mapped (zone b of each fiche)"));
        foreach (var o in orgs)
        {
            ExportDeclarantOptions.Add(new Option<string>(o.Model.Id.ToString(), o.Name));
        }
        _exportDeclarant = ExportDeclarantOptions.Any(x => x.Value == keep) ? keep : AllDeclarants;
        OnPropertyChanged(nameof(ExportDeclarant));
        OnPropertyChanged(nameof(HasSeveralDeclarants));
        OnPropertyChanged(nameof(ExportPlan));
    }

    private MappingViewModel? DeclarantResource => Guid.TryParse(_exportDeclarant, out var id) ? Resources.FirstOrDefault(r => r.Model.Id == id) : null;

    private static GenerationResult ForDeclarant(GenerationResult r) => r; // l'organisation choisie remplace « b » dès la génération

    // ---------- Feuille Excel de la source des fiches (choisie depuis l'écran d'export) ----------

    /// <summary>Source des fiches de l'attestation (la première fiche) : sa feuille peut être changée à l'export.</summary>
    public SourceViewModel? ExportSource => Fiches.FirstOrDefault()?.Source;
    public bool ExportSourceIsExcel => ExportSource?.IsExcel == true && ExportSource.Sheets.Count > 1;

    private void OnExportSourceReloaded(object? sender, EventArgs e)
    {
        OnPropertyChanged(nameof(ExportSourceIsExcel));
        // Feuille changée depuis l'écran d'export : on régénère pour voir le résultat tout de suite
        if (_regenerateOnReload && Preview.Result != null) { _regenerateOnReload = false; GenerateCommand.Execute(null); }
    }
    private bool _regenerateOnReload;
    private SourceViewModel? _watchedExportSource;

    /// <summary>Feuille de la source des fiches ; la changer recharge la source puis régénère.</summary>
    public string? ExportSheet
    {
        get => ExportSource?.Sheet;
        set
        {
            if (ExportSource is not { } src || value is null || src.Sheet == value) return;
            _regenerateOnReload = true;
            src.Sheet = value;
            OnPropertyChanged();
        }
    }

    internal void WatchExportSource()
    {
        if (_watchedExportSource != null) _watchedExportSource.Reloaded -= OnExportSourceReloaded;
        _watchedExportSource = ExportSource;
        if (_watchedExportSource != null) _watchedExportSource.Reloaded += OnExportSourceReloaded;
        OnPropertyChanged(nameof(ExportSource));
        OnPropertyChanged(nameof(ExportSourceIsExcel));
        OnPropertyChanged(nameof(ExportSheet));
    }

    /// <summary>Exporter seulement les N premières fiches (texte vide = toutes).</summary>
    public string ExportFicheLimit
    {
        get => _settings.ExportFicheLimit?.ToString() ?? "";
        set
        {
            int? v = int.TryParse(value?.Trim(), out var n) && n > 0 ? n : null;
            if (_settings.ExportFicheLimit != v) { _settings.ExportFicheLimit = v; _settings.Save(); }
            OnPropertyChanged();
            OnPropertyChanged(nameof(ExportPlan));
        }
    }

    /// <summary>Ce que produira l'export avec les options actuelles (ex. « 3 files: resources + 2 × fiches »).</summary>
    public string ExportPlan
    {
        get
        {
            var r = Preview.Result;
            if (r is null || r.Lines.Count == 0) return "";
            r = ForDeclarant(r);
            var skippedInfo = "";
            if (_settings.ExportSkipInvalid)
            {
                r = r.OnlyValid(out var sk);
                if (sk.Count > 0) skippedInfo = $" — {sk.Count} fiche(s) with errors skipped";
            }
            if (_settings.ExportFicheLimit is int lim) r = r.Limit(lim);
            var parts = r.Split(ExportSeparateResources, _settings.ExportMaxFiches);
            var limited = _settings.ExportFicheLimit is int l2 && Preview.Result!.FicheCount > l2 ? $" — first {l2} of {Preview.Result.FicheCount} fiches" : "";
            limited += skippedInfo;
            return parts.Count == 1 ? $"Export: 1 file{limited}" : $"Export{limited}: {parts.Count} files ({string.Join(", ", parts.Select(p => $"{p.Suffix.TrimStart('-')}: {p.Lines.Count} lines"))})";
        }
    }

    // ---------- Génération ----------

    public Generator? CreateGenerator()
    {
        if (_catalog is null) return null;
        var loaded = Sources.Where(s => s.Loaded != null).ToDictionary(s => s.Definition.Id, s => s.Loaded!);
        return new Generator(_profile, _catalog, loaded) { IncomeYear = _format?.Year ?? _year, Anonymizer = _anonymize ? _anonymizer : null, Directory = _shared.Items };
    }

    /// <summary>Clé qu'aurait la ressource pour la ligne d'aperçu (affichée dans le JSON de la fiche).</summary>
    public JsonNode? ResourceKeyPreview(Guid id, RowContext ficheCtx)
    {
        var rm = _profile.Resources.FirstOrDefault(r => r.Id == id);
        var gen = CreateGenerator();
        var keyField = rm is null ? null : _catalog?.Find(rm.S)?.Fields.FirstOrDefault(f => f.IsKey);
        if (rm is null || gen is null || keyField is null || !rm.Fields.TryGetValue("k", out var km)) return null;
        var ctx = rm.Scope == ResourceScope.Fixed
            ? (Sources.FirstOrDefault(s => s.Definition.Id == rm.SourceId)?.Loaded is { } fl ? new RowContext(fl, fl.DataRows.Count > 0 ? fl.DataRows[0] : null, 1) : new RowContext(null, null, 1))
            : ficheCtx;
        return gen.Evaluate(km, keyField, ctx, _catalog?.Find(rm.S)?.Kind, rm.Id).Node;
    }

    /// <summary>Clé (k) d'une entrée de l'annuaire, telle qu'elle sera écrite (anonymisée si besoin).</summary>
    public JsonNode? DirectoryKeyPreview(ResourceMapping entry)
    {
        var gen = CreateGenerator();
        var keyField = _catalog?.Find(entry.S)?.Fields.FirstOrDefault(f => f.IsKey);
        if (gen is null || keyField is null || !entry.Fields.TryGetValue("k", out var km)) return null;
        return gen.Evaluate(km, keyField, new RowContext(null, null, 1), _catalog?.Find(entry.S)?.Kind, entry.Id).Node;
    }

    /// <summary>
    /// Génère et valide tout le fichier en arrière-plan (barre de progression, annulable).
    /// Attend d'abord la fin du chargement des sources. Retourne null si annulé.
    /// </summary>
    public async Task<GenerationResult?> GenerateAsync()
    {
        await WhenSourcesLoaded();
        var gen = CreateGenerator();
        if (gen is null || _format is null) return null;
        gen.BeneficiaryOverride = DeclarantResource?.Model.Id; // organisation choisie à l'export = bénéficiaire (b) de toutes les fiches
        var (useRegistry, registry) = (_settings.RegistryEnabled, Registry);
        var done = await RunBusyAsync("Generating the file", p =>
        {
            var result = gen.Generate(p);
            // Registre des clés : mêmes clés que les années précédentes pour les personnes et organisations reconnues
            if (useRegistry) registry.Apply(result);
            return new GeneratedPreview(result, PreviewViewModel.PreviewText(result));
        });
        if (done is null) return null;
        Preview.Show(done.Result, done.Text);
        Status = done.Result.Verdict;
        RefreshDeclarants();
        WatchExportSource();
        OnPropertyChanged(nameof(ExportPlan));
        return done.Result;
    }

    private sealed record GeneratedPreview(GenerationResult Result, string Text);

    private static string SafeFileName(string s)
    {
        var bad = Path.GetInvalidFileNameChars().Concat(new[] { ' ', '/', '\\' }).ToHashSet();
        var t = new string(s.Select(c => bad.Contains(c) ? '-' : c).ToArray()).Trim('-');
        return t.Length > 40 ? t[..40] : t;
    }

    private async Task WhenSourcesLoaded()
    {
        foreach (var s in Sources.ToList()) await s.LoadTask;
        await _queue;
    }

    /// <summary>Contrôle un .jsonl déjà produit (par ce programme ou un logiciel de paie).</summary>
    private async Task ValidateFileAsync()
    {
        if (_catalog is not { } catalog) return;
        var path = Dialogs.OpenFile("Validate a Belcotax file", "JSON Lines (*.jsonl)|*.jsonl|All files (*.*)|*.*");
        if (path is null) return;
        try
        {
            var done = await RunBusyAsync($"Validating {Path.GetFileName(path)}", p =>
            {
                var result = Generator.ValidateFile(path, catalog, p);
                return new GeneratedPreview(result, PreviewViewModel.PreviewText(result));
            });
            if (done is null) return;
            Preview.Show(done.Result, done.Text);
            if (_tab != 3) { _tab = 3; OnPropertyChanged(nameof(SelectedTab)); } // sans régénérer
            Status = $"{Path.GetFileName(path)} : {done.Result.Verdict}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Dialogs.Error($"Could not read the file:\n{ex.Message}");
        }
    }

    private async Task ExportAsync()
    {
        SaveCurrent();
        var result = await GenerateAsync();
        if (result is null || _format is null) return;
        if (result.Lines.Count == 0) { Dialogs.Error("Nothing to export: " + result.Verdict); return; }
        // Un seul déclarant par envoi
        var declarants = result.Declarants();
        if (declarants.Count > 1 &&
            !Dialogs.Confirm($"The fiches have {declarants.Count} different declarants ({string.Join(", ", declarants.Select(d => d.Name))}).\n\nThe SPF accepts only one declarant per submission.\n\nExport all of them in one file anyway?")) return;
        var declarantName = DeclarantResource?.Name;
        result = ForDeclarant(result);
        // Fiches en erreur écartées : le reste part, la liste des écartées va dans un rapport
        var skipped = new List<(GeneratedLine Fiche, string Reason)>();
        if (ExportSkipInvalid)
        {
            result = result.OnlyValid(out skipped);
            if (result.FicheCount == 0) { Dialogs.Error($"All {skipped.Count} fiche(s) have errors: nothing to export."); return; }
        }
        if (!ExportSkipInvalid && result.HasStructuralErrors && !Dialogs.Confirm($"{result.Verdict}\n\nExport anyway? The SPF will probably reject the file.")) return;
        if (result.Anonymized && !Dialogs.Confirm("Anonymization is on: persons and contacts contain fictitious data.\n\n" +
                                                  "This file is for tests or sharing only — do not send it to the SPF.\n\nExport the anonymized file?")) return;
        var path = Dialogs.SaveFile("Export the Belcotax file", "JSON Lines (*.jsonl)|*.jsonl",
                                    $"belcotax-{_format.Title}{(declarantName is { Length: > 0 } ? "-" + SafeFileName(declarantName) : "")}-{DateTime.Now:yyyyMMdd-HHmm}{(result.Anonymized ? "-anonymized" : "")}.jsonl");
        if (path is null) return;
        // Envoi de test : seulement les N premières fiches et leurs ressources
        if (_settings.ExportFicheLimit is int limit && result.FicheCount > limit) result = result.Limit(limit);
        try
        {
            var (separate, max) = (ExportSeparateResources, _settings.ExportMaxFiches);
            var files = await RunBusyAsync($"Writing {Path.GetFileName(path)}", p => result.Save(path, separate, max, p));
            if (files is null) { Status = "Export cancelled: no file was written."; return; }
            if (_settings.RegistryEnabled && !result.Anonymized)
            {
                var added = Registry.Register(result, _format.Year ?? _year ?? DateTime.Now.Year - 1, _format.Title);
                try { Registry.Save(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Status = $"Could not save the key registry: {ex.Message}"; }
                OnPropertyChanged(nameof(RegistrySummary));
                if (added > 0) Status += $" {added} new entr{(added == 1 ? "y" : "ies")} in the key registry.";
            }
            string? report = null;
            if (skipped.Count > 0)
            {
                report = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, Path.GetFileNameWithoutExtension(path) + "-skipped.txt");
                File.WriteAllLines(report, new[] { $"{skipped.Count} fiche(s) left out of {Path.GetFileName(path)} because of errors:", "" }
                    .Concat(skipped.Select(x => $"#{x.Fiche.Index}  {x.Fiche.Key}  ({x.Fiche.Origin})  →  {x.Reason}")), new System.Text.UTF8Encoding(true));
            }
            Status = files.Count == 1
                ? $"Exported: {files[0]} ({result.Lines.Count} lines, {result.FicheCount} fiches)."
                : $"Exported {files.Count} files to {Path.GetDirectoryName(files[0])} ({result.FicheCount} fiches).";
            Dialogs.Info((files.Count == 1 ? "File exported:\n" : $"{files.Count} files exported (send them in this order):\n") +
                         string.Join("\n", files.Select(Path.GetFileName)) + $"\n\nFolder: {Path.GetDirectoryName(files[0])}\n\n{result.Verdict}" +
                         (report != null ? $"\n\n{skipped.Count} fiche(s) with errors were left out — list: {Path.GetFileName(report)}" : ""));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Dialogs.Error($"Could not export:\n{ex.Message}");
        }
    }
}

// ===================== Règles d'anonymisation : un onglet par ressource =====================

/// <summary>Onglet de la fenêtre des règles : les règles d'une ressource (ou « All resources »).</summary>
public sealed class RuleGroupViewModel : ObservableObject
{
    public Guid? ResourceId { get; }
    public string Title { get; }
    public string Hint { get; }
    /// <summary>Type de ligne proposé pour une nouvelle règle (person, contact, organisation…).</summary>
    public string DefaultTarget { get; }
    public ObservableCollection<AnonRule> Rules { get; }

    private bool _isAnonymized;

    /// <summary>Fournit un ID unique (R1, R2…) à une nouvelle règle.</summary>
    public Func<string>? NextId { get; set; }

    /// <summary>Zones proposées dans la liste « Zone(s) » : code + libellé (la saisie libre reste possible : n.*, a.s; a.n…).</summary>
    public IReadOnlyList<Option<string>> ZoneOptions { get; set; } = Array.Empty<Option<string>>();
    /// <summary>Zones selon le type de ligne d'une règle (règles générales) ; null = ZoneOptions pour toutes.</summary>
    public Func<string, IReadOnlyList<Option<string>>>? ZoneLookup { get; set; }

    public RuleGroupViewModel(Guid? resourceId, string title, string defaultTarget, string hint, IEnumerable<AnonRule> rules,
                              string kindLabel = "", bool isAnonymized = true)
    {
        ResourceId = resourceId;
        KindLabel = kindLabel;
        _isAnonymized = isAnonymized;
        Title = title;
        DefaultTarget = defaultTarget;
        Hint = hint;
        Rules = new ObservableCollection<AnonRule>(rules);
        Rules.CollectionChanged += (_, _) => { OnPropertyChanged(nameof(Header)); OnPropertyChanged(nameof(StatusLabel)); };
        AddCommand = new RelayCommand(() => Rules.Insert(0, new AnonRule
        {
            Id = NextId?.Invoke(), Target = DefaultTarget, Zone = "", Action = ResourceId is null ? AnonAction.Fake : AnonAction.Keep,
            ZoneLookup = ZoneLookup
        }));
        DeleteCommand = new RelayCommand(p => { if (p is AnonRule r) Rules.Remove(r); });
        UpCommand = new RelayCommand(p => Move(p as AnonRule, -1));
        DownCommand = new RelayCommand(p => Move(p as AnonRule, +1));
    }

    /// <summary>Titre de l'élément avec le nombre de règles : « Debtor (2) ».</summary>
    public string Header => Rules.Count == 0 ? Title : $"{Title} ({Rules.Count})";

    /// <summary>« Resource · organisation », « Fiche · amounts »…</summary>
    public string KindLabel { get; }

    /// <summary>« All resources » n'a pas de case : ce sont les règles générales.</summary>
    public bool CanToggle => ResourceId != null;
    /// <summary>Règles générales : seule liste où le type de ligne (person, contact…) se choisit.</summary>
    public bool IsGeneral => ResourceId is null;

    /// <summary>Anonymiser cet élément ; décoché : ses vraies valeurs sont gardées (règles générales comprises).</summary>
    public bool IsAnonymized
    {
        get => _isAnonymized;
        set { if (SetProperty(ref _isAnonymized, value)) { OnPropertyChanged(nameof(StatusLabel)); OnPropertyChanged(nameof(IsOff)); } }
    }

    public bool IsOff => CanToggle && !_isAnonymized;

    /// <summary>Résumé sous le nom dans la liste.</summary>
    public string StatusLabel => !CanToggle ? $"{KindLabel} · {Rules.Count} rule(s)"
        : _isAnonymized ? $"{KindLabel} · {(Rules.Count == 0 ? "general rules" : $"{Rules.Count} own rule(s) + general")}"
        : $"{KindLabel} · not anonymized (real data)";

    public RelayCommand AddCommand { get; }
    public RelayCommand DeleteCommand { get; }
    public RelayCommand UpCommand { get; }
    public RelayCommand DownCommand { get; }

    private void Move(AnonRule? r, int delta)
    {
        if (r is null) return;
        var i = Rules.IndexOf(r);
        var j = i + delta;
        if (i >= 0 && j >= 0 && j < Rules.Count) Rules.Move(i, j);
    }
}

// ===================== Bibliothèque partagée =====================

/// <summary>Une ressource de la bibliothèque partagée, telle que proposée par « From the shared library ».</summary>
public sealed record SharedResourceItem(Guid Id, string Title, string Kind, string UsedIn, bool InThisFiche)
{
    public string Action => InThisFiche ? "Show" : "Add";
}

// ===================== FormatViewModel =====================

/// <summary>Un format d'attestation (281.xx) dans les préférences : coché = proposé dans l'écran principal.</summary>
public sealed class FormatViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private bool _visible;
    private bool _configured;

    public FormatViewModel(TargetSchema target, MainViewModel main)
    {
        Target = target;
        _main = main;
        _visible = main.IsFormatVisible(target);
    }

    public TargetSchema Target { get; }
    public string S => Target.S;
    public string Title => Target.Title;
    public string Description => Target.Description ?? "";
    public int ZoneCount => Target.Fields.Count(f => !f.ReadOnly && !f.IsKey && !f.IsReference);
    public string ZonesLabel => $"{ZoneCount} zones, {Target.Fields.Count(f => f.Required && !f.IsKey && !f.IsReference)} required";

    public bool IsVisible
    {
        get => _visible;
        set { if (SetVisible(value)) _main.SaveVisibleFormats(); }
    }

    internal bool SetVisible(bool value) => SetProperty(ref _visible, value, nameof(IsVisible));

    public bool IsConfigured
    {
        get => _configured;
        set { if (SetProperty(ref _configured, value)) OnPropertyChanged(nameof(ConfiguredLabel)); }
    }

    public string ConfiguredLabel => _configured ? "configured" : "";
}

// ===================== Country codes =====================

/// <summary>Une ligne de la table : valeur trouvée dans les fichiers → pays (code INS).</summary>
public sealed class CountryRowViewModel : ObservableObject
{
    private readonly CountriesViewModel _parent;
    private string _filter = "";

    public CountryRowViewModel(CountryMapping model, CountriesViewModel parent)
    {
        Model = model;
        _parent = parent;
    }

    public CountryMapping Model { get; }

    /// <summary>Pays proposé par le convertisseur intelligent (à confirmer), affiché tant que la ligne n'est pas modifiée.</summary>
    public string? Note { get => _note; set { if (SetProperty(ref _note, value)) OnPropertyChanged(nameof(HasNote)); } }
    public bool HasNote => _note != null;
    private string? _note;

    /// <summary>Confirme le pays suggéré.</summary>
    public RelayCommand ConfirmCommand => _confirm ??= new RelayCommand(() => { Note = null; _parent.OnChanged(); });
    private RelayCommand? _confirm;

    public string Value
    {
        get => Model.Value;
        set { if (Model.Value != value) { Model.Value = value ?? ""; OnPropertyChanged(); _parent.OnChanged(); } }
    }

    /// <summary>Code INS choisi dans la liste des pays (null = à compléter).</summary>
    public string? Code
    {
        get => Model.Code;
        set
        {
            if (value is null || Model.Code == value) return; // null = liste filtrée rechargée
            Model.Code = value;
            Note = null; // choix confirmé
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsMissing));
            OnPropertyChanged(nameof(Country));
            _parent.OnChanged();
        }
    }

    public Country? Country => CountryTable.ByCode(Model.Code);
    public bool IsMissing => Country is null;

    /// <summary>Texte tapé dans la liste des pays (style FilterComboBox).</summary>
    public string Filter
    {
        get => _filter;
        set { if (SetProperty(ref _filter, value ?? "")) OnPropertyChanged(nameof(Options)); }
    }

    public IEnumerable<Country> Options
    {
        get
        {
            var q = ValueConverter.Normalize(_filter);
            var list = CountryTable.Reference.Where(c => q.Length == 0 || ValueConverter.Normalize(c.Display).Contains(q)).ToList();
            if (Country is { } current && !list.Contains(current)) list.Add(current);
            return list;
        }
    }
}

/// <summary>Fenêtre « Country codes » : correspondances entre les noms de pays des fichiers et les codes INS.</summary>
public sealed class CountriesViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private bool _open;
    private string _search = "";
    private List<CountryRowViewModel> _all = new();

    public ObservableCollection<CountryRowViewModel> Rows { get; } = new();

    public CountriesViewModel(MainViewModel main)
    {
        _main = main;
        AddCommand = new RelayCommand(Add);
        DeleteCommand = new RelayCommand(p => Delete(p as CountryRowViewModel));
        ResetCommand = new RelayCommand(Reset);
        DetectCommand = new RelayCommand(() => _main.TrackCommand(DetectAsync()), () => _main.HasFormat && _main.IsIdle);
        CloseCommand = new RelayCommand(() => IsOpen = false);
        Rebuild();
    }

    public RelayCommand AddCommand { get; }
    public RelayCommand DeleteCommand { get; }
    public RelayCommand ResetCommand { get; }
    public RelayCommand DetectCommand { get; }
    public RelayCommand CloseCommand { get; }

    public bool IsOpen
    {
        get => _open;
        set
        {
            if (!SetProperty(ref _open, value)) return;
            DetectCommand.Refresh();
            if (value) return;
            Save();
            // Les aperçus et la validation tiennent compte des nouvelles correspondances
            _main.SelectedResource?.RefreshPreview();
            _main.RefreshFichePreviews();
        }
    }

    public string Search
    {
        get => _search;
        set { if (SetProperty(ref _search, value ?? "")) Filter(); }
    }

    public string Summary
    {
        get
        {
            var missing = _all.Count(r => r.IsMissing && !string.IsNullOrWhiteSpace(r.Value));
            return $"{_all.Count} mapping(s)" + (missing > 0 ? $" · {missing} without country" : "");
        }
    }

    internal void OnChanged()
    {
        CountryTable.Current.Invalidate();
        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(TryResult));
    }

    private void Rebuild()
    {
        _all = CountryTable.Current.Mappings.Select(m => new CountryRowViewModel(m, this)).ToList();
        Filter();
    }

    /// <summary>Lignes sans pays en premier (à compléter), puis ordre alphabétique.</summary>
    private void Filter()
    {
        var q = ValueConverter.Normalize(_search);
        Rows.Clear();
        foreach (var r in _all.Where(r => q.Length == 0 || ValueConverter.Normalize(r.Value + " " + r.Country?.Display).Contains(q))
                              .OrderBy(r => r.IsMissing ? 0 : r.HasNote ? 1 : 2).ThenBy(r => ValueConverter.Normalize(r.Value), StringComparer.Ordinal))
            Rows.Add(r);
        OnPropertyChanged(nameof(Summary));
    }

    /// <summary>Tester une valeur : ce que le convertisseur en fait.</summary>
    public string TryValue
    {
        get => _try;
        set { if (SetProperty(ref _try, value ?? "")) OnPropertyChanged(nameof(TryResult)); }
    }
    private string _try = "";

    public string TryResult
    {
        get
        {
            if (string.IsNullOrWhiteSpace(_try)) return "Type a value to see which country it gives.";
            var m = CountryTable.Current.Resolve(_try);
            return m is null
                ? "✗ not recognised: add a mapping with + Add"
                : $"→ {CountryTable.ByCode(m.Code)?.Display ?? m.Code}   ({m.Describe()})";
        }
    }

    private CountryRowViewModel Insert(string value, string? code = null)
    {
        var m = new CountryMapping { Value = value, Code = code };
        CountryTable.Current.Mappings.Insert(0, m);
        var row = new CountryRowViewModel(m, this);
        _all.Insert(0, row);
        return row;
    }

    private void Add()
    {
        Insert("");
        _search = "";
        OnPropertyChanged(nameof(Search));
        Filter();
        OnChanged();
    }

    private void Delete(CountryRowViewModel? row)
    {
        if (row is null) return;
        CountryTable.Current.Mappings.Remove(row.Model);
        _all.Remove(row);
        Rows.Remove(row);
        OnChanged();
    }

    private void Reset()
    {
        if (!_main.Dialogs.Confirm("Replace all country mappings with the default list? Your own additions will be lost.")) return;
        CountryTable.Current = CountryTable.CreateDefault();
        Rebuild();
        Save();
        _main.Status = "Country mappings reset to the default list.";
    }

    /// <summary>Ajoute en tête les valeurs de pays de la source qui ne sont pas encore reconnues.</summary>
    private async Task DetectAsync()
    {
        foreach (var s in _main.Sources.ToList()) await s.LoadTask;
        var found = await _main.RunBusyAsync("Detecting the countries of the source", p => _main.FindUnknownCountryValues(p));
        if (found is null) return;
        foreach (var (v, match) in found)
        {
            var row = Insert(v, match?.Code);
            if (match != null) row.Note = "suggested: " + match.Describe();
        }
        _search = "";
        OnPropertyChanged(nameof(Search));
        Filter();
        OnChanged();
        var toCheck = found.Count(f => f.Match != null);
        _main.Status = found.Count == 0
            ? "All country values of the source are recognised."
            : $"{found.Count} value(s) added at the top: {found.Count - toCheck} to complete, {toCheck} with a suggested country to check.";
    }

    public void Save()
    {
        try { CountryTable.Current.Save(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _main.Status = $"Could not save the country codes: {ex.Message}"; }
    }
}

/// <summary>Colonne de la source + sa valeur sur la ligne d'aperçu.</summary>
public sealed class ColumnChoice : ObservableObject
{
    public ColumnChoice(string name) => Name = name;
    public string Name { get; }
    /// <summary>« C · Brut » → « C » ; « Brut ».</summary>
    public string Letter => Name.Contains(LoadedSource.LabelSeparator) ? Name[..Name.IndexOf(LoadedSource.LabelSeparator, StringComparison.Ordinal)] : Name;
    public string Header => Name.Contains(LoadedSource.LabelSeparator) ? LoadedSource.HeaderOf(Name) : "";
    private string _sample = "";
    public string Sample { get => _sample; set => SetProperty(ref _sample, value); }
    public override string ToString() => Name;
}
