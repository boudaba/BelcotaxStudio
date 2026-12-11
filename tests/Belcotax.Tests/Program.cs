// Tests de bout en bout, sans fenêtre : session complète dans l'interface (CSV), source Excel, validation de fichiers.
// Usage : dotnet run -- <161-schemas-preproduction-bow.zip> <dossier exemples>
using Belcotax.Core;
using System.Text.Json.Nodes;

var zip = Path.GetFullPath(args[0]); var examples = args[1];
// Dossier Data propre aux tests (sinon : « Data » à côté de l'exécutable des tests)
var dataDir = Directory.CreateTempSubdirectory("belcotax-data").FullName;
Environment.SetEnvironmentVariable("BELCOTAX_DATA", dataDir);
// Pas de fil d'interface ici : les chargements s'exécutent dans l'ordre (sauf dans la section « Progression et annulation »)
MainViewModel.BackgroundWork = false;
var csv = Path.Combine(examples, "paie-2026.csv");
var outDir = Directory.CreateTempSubdirectory("belcotax-tests").FullName;
Console.WriteLine("== Session dans l'interface (CSV) ==");
var dlg = new FakeDialogs();
var vm = new MainViewModel(dlg);
vm.Start();
Check(vm.LoadSchemas(zip, false), "schémas chargés");
Check(vm.ShowNoFormat && !vm.HasFormat, "aucune attestation choisie : écran d'invitation");
Check(!vm.FormatOptions.Any() && vm.Formats.All(f => !f.IsVisible), "premier lancement : aucun format coché, liste Attestation vide");
// Préférences : ne garder que 281.10 et 281.50
vm.IsPreferencesOpen = true;
vm.UncheckAllFormatsCommand.Execute(null);
Check(!vm.FormatOptions.Any() && vm.NoFormatHint.Contains("Preferences"), "rien de coché : liste Attestation vide, invitation à ouvrir les préférences");
vm.FormatSearch = "281.10"; vm.Formats.Single().IsVisible = true;
vm.FormatSearch = "281.50"; vm.Formats.Single().IsVisible = true;
vm.FormatSearch = "";
vm.IsPreferencesOpen = false;
Check(vm.FormatOptions.Select(f => f.Title).SequenceEqual(new[] { "281.10", "281.50" }), "liste Attestation = formats cochés : " + string.Join(", ", vm.FormatOptions.Select(f => f.Title)));
// Filtre de la liste « Attestation » (texte tapé dans le popup)
vm.IsPreferencesOpen = true; vm.CheckAllFormatsCommand.Execute(null); vm.IsPreferencesOpen = false;
vm.FormatFilter = "281.5";
Check(vm.FormatOptions.All(f => f.Title.StartsWith("281.5")) && vm.FormatOptions.Any(), "filtre « 281.5 » : " + string.Join(", ", vm.FormatOptions.Select(f => f.Title)));
vm.FormatFilter = "pension";
Check(vm.FormatOptions.Any() && vm.FormatOptions.All(f => (f.Description ?? "").Contains("ension", StringComparison.OrdinalIgnoreCase)), "filtre « pension » (sur la description) : " + string.Join(", ", vm.FormatOptions.Select(f => f.Title)));
vm.FormatFilter = "";
vm.IsPreferencesOpen = true; vm.UncheckAllFormatsCommand.Execute(null);
vm.FormatSearch = "281.10"; vm.Formats.Single().IsVisible = true;
vm.FormatSearch = "281.50"; vm.Formats.Single().IsVisible = true;
vm.FormatSearch = ""; vm.IsPreferencesOpen = false;
// Écran principal : choix de l'attestation
vm.WhenIdle().Wait(); // chargements de sources terminés (pas de fil d'interface dans les tests)
vm.SelectedFormat = vm.FormatOptions.First();
Check(vm.HasFormat && vm.WindowTitle.EndsWith("281.10") && vm.SelectedTab == 0, "281.10 choisi : nouvelle configuration, écran Source");
vm.FormatFilter = "281.50";
Check(vm.FormatOptions.Select(f => f.Title).SequenceEqual(new[] { "281.50", "281.10" }), "filtre : la sélection en cours (281.10) reste dans la liste, après les résultats");
vm.FormatFilter = "";
Check(vm.Fiches.Count == 1 && vm.SelectedFiche!.Target!.Title == "281.10", "le mapping porte sur la fiche 281.10");
Console.WriteLine($"Ressources par défaut : {string.Join(", ", vm.Resources.Select(r => r.Display))}");

dlg.NextOpen = csv;
vm.AddSourceCommand.Execute(null); vm.WhenIdle().Wait();
var src = vm.SelectedSource!;
Console.WriteLine($"Source : {src.Info} | aperçu {src.Preview!.Rows.Count} lignes, colonnes {string.Join(",", src.Preview.Columns.Cast<System.Data.DataColumn>().Take(4).Select(c => c.Caption))}…");
Check(vm.Resources.All(r => r.Source == src), "ressources branchées sur la source");

FieldViewModel F(MappingViewModel m, string path) { m.Search = ""; return m.VisibleFields.Concat(new FieldViewModel[0]).First(f => f.Path == path); }

// Contact
var contact = vm.Resources[0]; vm.SelectedResource = contact;
var e = F(contact, "e"); e.Mode = MappingMode.Constant; e.Value = "paie@exemple.be";
Console.WriteLine($"Contact aperçu e = {e.Preview}");
// Débiteur
var deb = vm.Resources[1];
var n = F(deb, "n.fr"); n.Mode = MappingMode.Constant; n.Value = "Exemple SRL";
var cb = F(deb, "i.cbein"); cb.Mode = MappingMode.Constant; cb.Value = "0403.123.486";
Console.WriteLine($"Débiteur cbein aperçu = {cb.Preview} ; summary = {deb.Summary}");
// Colonne sur ressource fixe → valeur de la 1re ligne de données
var bad = F(deb, "a.c"); bad.Mode = MappingMode.Column; bad.Column = "Localité";
Check(!bad.HasPreviewError && bad.Preview.Contains("Schaerbeek"), $"colonne sur ressource fixe : valeur de la 1re ligne ({bad.Preview})");
bad.Mode = MappingMode.None;
// Bénéficiaires : suggestion auto
var pers = vm.Resources[2]; vm.SelectedResource = pers;
pers.AutoMapCommand.Execute(null);
Console.WriteLine($"Status : {vm.Status}");
var k = F(pers, "k"); k.Value = "PERS-{Matricule}";
Console.WriteLine($"Personne aperçu ligne 1 : ssin={F(pers, "i.ssin").Preview} k={k.Preview}");
pers.NextRowCommand.Execute(null); pers.NextRowCommand.Execute(null);
Console.WriteLine($"{pers.PreviewRowLabel} : ssin={F(pers, "i.ssin").Preview}");
{
    var c0 = pers.ColumnSamples; pers.PreviewRowText = "2"; var c1 = pers.ColumnSamples; pers.PreviewRowText = "4"; var c2 = pers.ColumnSamples;
    Console.WriteLine("samples r2=" + string.Join(" | ", c1.Take(3)) + "  r4=" + string.Join(" | ", c2.Take(3)) + "  idx=" + pers.PreviewIndex);
    Check(c1.Count > 0 && !c1.SequenceEqual(c2), "Preview row : les valeurs des colonnes suivent la ligne choisie");
    pers.PreviewRowText = "2"; var s2 = pers.ColumnChoices[0].Sample; pers.PreviewRowText = "4";
    Check(pers.ColumnChoices.Count > 0 && s2 != pers.ColumnChoices[0].Sample && pers.ColumnChoices[0].Sample == c2[pers.ColumnChoices[0].Name],
          $"listes de colonnes : valeur de la ligne d'aperçu ({s2} → {pers.ColumnChoices[0].Sample})");
}
Console.WriteLine("JSON personne (aperçu) : " + pers.PreviewJson.Replace("\n", " ").Replace("  ", ""));

// Mapping de la fiche
var fiche = vm.SelectedFiche!;
Console.WriteLine($"Fiche : {fiche.Display} — {fiche.Summary}");
fiche.OnlyUsed = true; Console.WriteLine($"Zones visibles (utilisées/obligatoires) : {string.Join(", ", fiche.VisibleFields.Select(f => $"{f.Path}={f.Preview}"))}");
fiche.OnlyUsed = false;
fiche.Search = "rémun"; Console.WriteLine($"Recherche 'rémun' : {fiche.VisibleFields.Count} zones, ex. {string.Join(" | ", fiche.VisibleFields.Take(3).Select(f => f.Path + " " + f.Title))}");
fiche.Search = "";
void Col(string z, string c) { var f = F(fiche, z); f.Mode = MappingMode.Column; f.Column = c; }
Col("2060", "Brut"); Col("2086", "Transport public"); Col("2055", "Date entrée"); Col("2038", "Frontalier");
var fk = F(fiche, "k"); fk.Value = "F28110-{Matricule}";
fiche.RequiredColumn = "Matricule";
var ch = F(fiche, "2036"); ch.Mode = MappingMode.Constant;
Console.WriteLine($"2036 constante à choix : IsChoiceConstant={ch.IsChoiceConstant}, valeur par défaut={ch.Value}, aperçu={ch.Preview}");
ch.Mode = MappingMode.None;
Console.WriteLine($"Aperçu 2060 = {F(fiche, "2060").Preview} ; JSON fiche :\n{fiche.PreviewJson}");

// Robustesse : rechargement de la source et null envoyé par une liste déroulante
src.Reload(); vm.WhenIdle().Wait();
var f2060 = F(fiche, "2060");
Check(f2060.Column == "L · Brut", "colonne enregistrée « Brut » affichée avec sa lettre : " + f2060.Column);
f2060.Column = null;
Check(f2060.Column == "L · Brut", "mapping conservé après rechargement et null de ComboBox");
src.HeaderRow = 2; src.HeaderRow = 1; vm.WhenIdle().Wait();
Check(F(fiche, "2060").Column == "L · Brut" && fiche.Columns.Contains("L · Brut"), "mapping conservé après changement de ligne d'en-têtes");
fiche.RequiredColumn = null;
Check(fiche.RequiredColumn == "A · Matricule", "colonne « ignorer si vide » conservée (avec sa lettre)");

// Aperçu (onglet 3) + export
vm.SelectedTab = 3; vm.WhenIdle().Wait();
Console.WriteLine($"\nVerdict : {vm.Preview.Verdict}\n{vm.Preview.Counts}");
foreach (var l in vm.Preview.Lines) Console.WriteLine($"  {l.Status} {l.Index}. {l.Title} {l.Key} — {l.Origin} {l.FirstMessage}");
vm.Preview.Filter = "Errors";
Console.WriteLine($"Filtre erreurs : {vm.Preview.Lines.Count} ligne(s) ; sélection = {vm.Preview.Selected?.Index} ; messages = {string.Join(" / ", vm.Preview.SelectedMessages)}");
dlg.NextSave = Path.Combine(outDir, "export.jsonl");
vm.ExportCommand.Execute(null); vm.WhenIdle().Wait();
Console.WriteLine($"Export : {File.Exists(dlg.NextSave)} ({File.ReadAllLines(dlg.NextSave).Length} lignes) — {dlg.LastInfo?.Split('\n')[0]}");

// Un déclarant par envoi : choix du déclarant à l'export
{
    var r0 = vm.Preview.Result!;
    var fake = new GenerationResult();
    foreach (var l in r0.Lines) fake.Lines.Add(l);
    var org2 = new GeneratedLine { Json = JsonNode.Parse("""{"$s":"urn:r:d:o:1","k":"DEBTOR-2","n":{"fr":"Autre SA"}}""")!.AsObject(), Kind = LineKind.Organisation, Title = "Organisation" };
    var f2 = (JsonObject)r0.Lines.First(l => l.Kind == LineKind.Fiche).Json.DeepClone(); f2["d"] = "DEBTOR-2"; f2["k"] = "F-OTHER";
    fake.Lines.Insert(0, org2); fake.Lines.Add(new GeneratedLine { Json = f2, Kind = LineKind.Fiche, Title = "281.10" });
    var decl = fake.Declarants();
    var only2 = fake.OnlyDeclarant("DEBTOR-2");
    var only1 = fake.OnlyDeclarant(decl.First(d => d.Key != "DEBTOR-2").Key);
    Check(decl.Count == 2 && decl.Any(d => d.Name == "Autre SA" && d.Fiches == 1) && only2.FicheCount == 1 && only2.Lines.Contains(org2)
          && !only1.Lines.Contains(org2) && only1.FicheCount == r0.FicheCount,
          $"déclarants : {string.Join(" | ", decl.Select(d => $"{d.Name} ({d.Fiches})"))} ; export DEBTOR-2 = {only2.Lines.Count} lignes");
    vm.GenerateCommand.Execute(null); vm.WhenIdle().Wait();
    var orgCount = vm.Resources.Count(r => r.Kind == LineKind.Organisation);
    Check(vm.ExportDeclarantOptions.Count == orgCount + 1 && vm.ExportDeclarant == "" && vm.ExportPlan.StartsWith("Export"),
          $"liste des organisations à l'export = toutes les ressources Organisation ({orgCount}) : {string.Join(" | ", vm.ExportDeclarantOptions.Select(o => o.Label))}");
    var orgR = vm.Resources.First(r => r.Kind == LineKind.Organisation);
    // Deuxième organisation : choisie à l'export, elle remplace celle du mapping (d) → une seule organisation dans le fichier
    vm.AddResourceCommand.Execute("organisation"); var orgX = vm.Resources.Last(r => r.Kind == LineKind.Organisation);
    foreach (var f in orgX.AllFields.Where(f => f.Field.Required || f.Path is "k" or "n.fr")) { f.Mode = MappingMode.Constant; f.Value = f.Path switch { "k" => "ORG-2", "n.fr" => "Autre SA", "i.cbein" => "0403123486", "a.l" => "BE", _ => "1000" }; }
    vm.ExportDeclarant = orgX.Model.Id.ToString(); vm.WhenIdle().Wait();
    var rb = vm.Preview.Result!;
    var orgs = rb.Lines.Where(l => l.Kind == LineKind.Organisation).ToList();
    Check(orgs.Count == 1 && orgs[0].Key == "ORG-2" && rb.Lines.Where(l => l.Kind == LineKind.Fiche).All(f => f.Json["d"]?.ToString() == "ORG-2")
          && rb.Lines.Any(l => l.Kind == LineKind.Person),
          $"organisation choisie à l'export : remplace celle du mapping (d = ORG-2), une seule organisation dans le fichier ({orgs.Count}), bénéficiaires inchangés");
    vm.ExportDeclarant = ""; vm.WhenIdle().Wait();
    Check(vm.Preview.Result!.Lines.Where(l => l.Kind == LineKind.Fiche).All(f => f.Json["d"]?.ToString() == "DEBTOR-1"), "« As mapped » : d selon le mapping");
    vm.RemoveResourceCommand.Execute(orgX);
}

// Règle SPF 281.50 : 2065 = 0 si et seulement si 2031 = 1
{
    List<string> Run(string json) { var errs = new List<string>(); Bow2.CheckBusinessRules(new Line { No = 1, Json = JsonNode.Parse(json)!.AsObject() }, (_, m) => errs.Add(m)); return errs; }
    var okNeant = Run("""{"$s":"urn:f:d:2026:50:2","2060":100,"2031":"1","2065":0}""");
    var noPaid = Run("""{"$s":"urn:f:d:2026:50:2","2060":100,"2031":"1"}""");
    var zeroOnly = Run("""{"$s":"urn:f:d:2026:50:2","2060":100,"2065":0}""");
    var normal = Run("""{"$s":"urn:f:d:2026:50:2","2060":100,"2065":80}""");
    var other = Run("""{"$s":"urn:f:d:2026:10:2","2031":"1"}""");
    Check(okNeant.Count == 0 && noPaid.Count == 1 && zeroOnly.Count == 1 && normal.Count == 0 && other.Count == 0,
          $"281.50 : 2031 = 1 ⇔ 2065 = 0 ({noPaid.FirstOrDefault()})");
}

// Retour d'erreurs du SPF : JSON, JSON Lines, texte
{
    var pr = vm.Preview; var res = pr.Result!;
    var fl = res.Lines.First(l => l.Kind == LineKind.Fiche);
    var rl = res.Lines.First(l => l.Kind == LineKind.Person);
    pr.SpfErrorText = $$"""{"status":"rejected","errors":[{"key":"{{fl.Key}}","path":"/2060","message":"Required property missing"},{"line":{{rl.Index}},"field":"i.ssin","message":"Invalid format (modulo 97)"}]}""";
    pr.AnalyzeSpfErrors();
    var a0 = pr.SpfFindings.ElementAtOrDefault(0); var a1 = pr.SpfFindings.ElementAtOrDefault(1);
    Check(pr.SpfFindings.Count == 2 && a0!.Line == fl && a0.Zone == "2060" && a0.Advice.Contains("required") && a1!.Line == rl && a1.Zone == "i.ssin" && a1.Advice.Contains("modulo"),
          $"rapport SPF (JSON) : {pr.SpfSummary} | {a0?.Where} {a0?.ZoneLabel} → {a0?.Advice}");
    pr.SelectedSpfFinding = a1; Check(pr.Selected?.Line == rl, "rapport SPF : choisir un problème sélectionne sa ligne dans la preview");
    pr.SpfErrorText = $"{{\"lineNumber\": {fl.Index}, \"errors\": [\"zone 2060 must be a number\"]}}\n{{\"lineNumber\": {rl.Index}, \"errors\": [\"duplicate key\"]}}";
    pr.AnalyzeSpfErrors();
    Check(pr.SpfFindings.Count == 2 && pr.SpfFindings[0].Line == fl && pr.SpfFindings[1].Advice.Contains("Duplicate"), $"rapport SPF (JSON Lines) : {pr.SpfSummary}");
    pr.SpfErrorText = $"Ligne {fl.Index} : la zone 2060 est obligatoire\nErreur générale sans ligne";
    pr.AnalyzeSpfErrors();
    Check(pr.SpfFindings.Count == 2 && pr.SpfFindings[0].Line == fl && !pr.SpfFindings[1].Matched, $"rapport SPF (texte) : {pr.SpfSummary}");
    pr.Filter = "All"; pr.SpfErrorText = ""; pr.SpfFindings.Clear();
}

// Enregistrement automatique par format
var jsonl10 = vm.Preview.Result!.ToJsonl();
vm.WhenIdle().Wait(); // chargements de sources terminés (pas de fil d'interface dans les tests)
vm.SelectedFormat = vm.FormatOptions.Last(); // 281.50 : la configuration 281.10 est enregistrée au passage
Check(File.Exists(MainViewModel.ConfigPath("281.10")), "configuration 281.10 enregistrée automatiquement (281.10.json, toutes années)");
Check(vm.WindowTitle.EndsWith("281.50") && vm.Sources.Count == 0 && vm.SelectedTab == 0, "281.50 : configuration vierge, écran Source");
vm.WhenIdle().Wait(); // chargements de sources terminés (pas de fil d'interface dans les tests)
vm.SelectedFormat = vm.FormatOptions.First();
Check(vm.Sources.Count == 1 && vm.SelectedTab == 2, "retour sur 281.10 : source et mapping retrouvés, écran Mapping");
Check(vm.GenerateAsync().Result!.ToJsonl() == jsonl10, "281.10 rechargé → même JSON Lines");
vm.ConfirmClose();
var vm2 = new MainViewModel(dlg);
vm2.Start();
Check(vm2.SelectedFormat?.Title == "281.10" && vm2.GenerateAsync().Result!.ToJsonl() == jsonl10, "redémarrage : dernier format rouvert, même JSON Lines");
Console.WriteLine("\n== Regex dans les zones ==");
{
    var pz = vm.Resources.First(r => r.Kind == LineKind.Person);
    vm.SelectedResource = pz;
    var street = F(pz, "a.s");
    var before = street.Preview;
    street.RegexFind = @"^(Boulevard|Rue)\b";
    street.RegexReplace = "Bd";
    Check(street.HasRegex && street.Preview == before.Replace("Boulevard", "Bd").Replace("Rue", "Bd"), $"regex appliquée : {before} → {street.Preview}");
    street.RegexReplace = null;
    Check(!street.Preview.Contains("Boulevard") && !street.Preview.Contains("Rue"), $"remplacement vide = suppression : {street.Preview}");
    street.RegexFind = "(";
    Check(street.HasPreviewError && street.Preview.StartsWith("invalid regex"), "regex invalide signalée : " + street.Preview);
    street.RegexFind = @"\w";
    street.RegexReplace = "x";
    street.RegexOnlyWhenAnonymized = true;
    Check(street.Preview == before, "« only when anonymized » : pas appliquée sans anonymisation");
    vm.Anonymize = true;
    Check(street.Preview == "\"Anonymized street\"", "anonymisation : la rue est de toute façon remplacée → " + street.Preview);
    var city = F(pz, "a.c");
    city.RegexFind = @"\w";
    city.RegexReplace = "*";
    city.RegexOnlyWhenAnonymized = true;
    Check(city.Preview.Trim('"').All(c => c == '*' || c == ' ' || c == '-'), "regex « only when anonymized » active : ville masquée → " + city.Preview);
    vm.Anonymize = false;
    Check(!city.Preview.Contains('*'), "anonymisation coupée : ville réelle → " + city.Preview);
    // Retour à l'état initial
    city.RegexFind = null; city.RegexReplace = null; city.RegexOnlyWhenAnonymized = false;
    street.RegexFind = null; street.RegexReplace = null; street.RegexOnlyWhenAnonymized = false;
    Check(street.Preview == before && !street.HasRegex, "regex retirée : valeur d'origine");

    // Extract : ne garder que ce qui est trouvé
    street.RegexMode = RegexMode.Extract;
    street.RegexFind = @"\w+$";
    Check(street.Preview.Trim('"').Length > 0 && !street.Preview.Trim('"').Contains(' ') && before.TrimEnd('"').EndsWith(street.Preview.Trim('"')),
          "Extract (sans groupe) : dernier mot de la rue → " + street.Preview);
    street.RegexFind = @"^(\w+)\s+(\w+)";
    Check(!street.Preview.Contains(' '), "Extract : 1er groupe → " + street.Preview);
    street.RegexReplace = "$2-$1";
    Check(street.Preview.Contains('-'), "Extract + mise en forme $2-$1 → " + street.Preview);
    street.RegexFind = "introuvable"; street.RegexReplace = null;
    Check(street.Preview == "" || street.Preview.Contains("not used") || !street.HasPreviewError, "Extract sans correspondance : zone vide → « " + street.Preview + " »");
    street.RegexMode = RegexMode.Replace; street.RegexFind = null;
    Check(street.Preview == before, "retour en mode Replace sans regex : valeur d'origine");
}

Console.WriteLine("\n== Anonymisation ==");
{
    var real = vm.GenerateAsync().Result!;
    vm.Anonymize = true;
    var anon = vm.GenerateAsync().Result!;
    var again = vm.GenerateAsync().Result!;
    Check(anon.Anonymized && !real.Anonymized && anon.Warnings[0].StartsWith("Anonymized"), "fichier marqué anonymisé + avertissement");
    Check(anon.Lines.Count == real.Lines.Count && anon.ToJsonl() == again.ToJsonl(), "même nombre de lignes, résultat stable d'une génération à l'autre");
    var rp = real.Lines.Where(l => l.Kind == LineKind.Person).ToList();
    var ap = anon.Lines.Where(l => l.Kind == LineKind.Person).ToList();
    var realText = string.Join("\n", rp.Select(l => l.Compact));
    var anonText = string.Join("\n", ap.Select(l => l.Compact));
    foreach (var secret in new[] { "Martin", "Dubois", "Marie", "8507300", "Roi Albert", "Rue Haute" })
        Check(realText.Contains(secret) && !anonText.Contains(secret), $"« {secret} » absent du fichier anonymisé");
    var p0 = ap[0].Json;
    Check(System.Text.RegularExpressions.Regex.IsMatch(p0["ln"]![0]!.ToString(), "^[A-Z][a-z]{3,6}$") && p0["ln"]![0]!.ToString() != rp[0].Json["ln"]![0]!.ToString() && p0["a"]!["s"]!.ToString() == "Anonymized street" && p0["a"]!["b"] is null
          && p0["a"]!["p"]!.ToString() == rp[0].Json["a"]!["p"]!.ToString(), $"personne : {ap[0].Compact}");
    var ssin = p0["i"]?["ssin"]?.ToString() ?? "";
    var ssinOk = ssin.Length == 11 && 97 - long.Parse(ssin[..9]) % 97 == long.Parse(ssin[9..]);
    Check(ssinOk && ssin != rp[0].Json["i"]?["ssin"]?.ToString(), $"n° national fictif valide (modulo 97) : {ssin}");
    Check(anon.Lines.Where(l => l.HasErrors).Select(l => l.Index).SequenceEqual(real.Lines.Where(l => l.HasErrors).Select(l => l.Index)),
          $"mêmes lignes en erreur avec ou sans anonymisation ({real.Lines.Count(l => l.HasErrors)}) : l'aperçu anonymisé reste fidèle");
    var badReal = real.Lines.First(l => l.Errors.Any(e => e.StartsWith("i.ssin")));
    var badAnon = anon.Lines[badReal.Index - 1];
    Check(badAnon.Errors.Any(e => e.StartsWith("i.ssin")) && !badAnon.Compact.Contains(badReal.Json["i"]!["ssin"]!.ToString()),
          $"n° national invalide dans la source → fictif mais toujours signalé : {badAnon.Errors.First(e => e.StartsWith("i.ssin"))}");
    var keys = ap.Select(l => l.Key!).ToHashSet();
    var refs = anon.Lines.Where(l => l.Kind == LineKind.Fiche).Select(l => l.Json["b"]?.ToString()).Where(x => x != null).ToList();
    Check(keys.All(x => x.StartsWith("P-")) && refs.Count > 0 && refs.All(r => keys.Contains(r!)), $"clés des personnes anonymisées, fiches toujours liées ({refs.Count} références)");
    var rf = real.Lines.First(l => l.Kind == LineKind.Fiche).Json.DeepClone().AsObject();
    var af = anon.Lines.First(l => l.Kind == LineKind.Fiche).Json.DeepClone().AsObject();
    Check(af["c"]!.ToString().StartsWith("C-") && anon.Lines.Any(l => l.Kind == LineKind.Contact && l.Key == af["c"]!.ToString()), "contact anonymisé, fiche toujours liée");
    foreach (var x in new[] { "b", "c", "d" }) { rf.Remove(x); af.Remove(x); }
    Check(JsonNode.DeepEquals(rf, af), "fiches : montants et zones identiques (seules les références changent)");
    var ao = anon.Lines.First(l => l.Kind == LineKind.Organisation);
    var ro = real.Lines.First(l => l.Kind == LineKind.Organisation);
    string OrgName(GeneratedLine l) => (l.Json["n"] as JsonObject)?.Select(kv => kv.Value?.ToString()).FirstOrDefault() ?? "";
    Check(OrgName(ao).StartsWith("Company ") && OrgName(ao) != OrgName(ro) && ao.Key!.StartsWith("O-") && anon.Lines.First(l => l.Kind == LineKind.Fiche).Json["d"]!.ToString() == ao.Key,
          $"organisation anonymisée aussi ({OrgName(ro)} → {OrgName(ao)}), fiche toujours liée");
    {
        var orgR = vm.Resources.FirstOrDefault(r => r.Kind == LineKind.Organisation && r.Scope == ResourceScope.Fixed && r.Source != null);
        if (orgR != null)
        {
            var cf = orgR.VisibleFields.First(f => f.Path == "a.c");
            var oldMode = cf.Mode; var oldVal = cf.Value; var oldCol = cf.Column;
            cf.Mode = MappingMode.Column; cf.Column = orgR.Columns.Last();
            var expected = orgR.ColumnChoices.Last().Sample;
            Check(expected.Length > 0 && orgR.PreviewJson.Contains(expected), $"ressource fixe : colonne → valeur de la 1re ligne dans l'aperçu ({expected})");
            orgR.Scope = ResourceScope.PerRow;
            cf.Column = orgR.Columns[0]; var j1 = orgR.PreviewJson; var e1s = orgR.ColumnChoices[0].Sample;
            cf.Column = orgR.Columns[1]; var j2 = orgR.PreviewJson; var e2s = orgR.ColumnChoices[1].Sample;
            Check(j1 != j2 && j1.Contains(e1s) && j2.Contains(e2s), $"ressource par ligne : changer de colonne met l'aperçu à jour ({e1s} → {e2s})");
            orgR.Scope = ResourceScope.Fixed;
            cf.Mode = oldMode; if (oldCol != null) cf.Column = oldCol; cf.Value = oldVal;
        }
    }
    {
        vm.ViewSchemaCommand.Execute(vm.SelectedFiche);
        Check(vm.IsSchemaViewOpen && vm.SchemaViewText.Contains("\"$id\"") && vm.SchemaViewText.Contains("\n  ") && vm.SchemaViewFile.StartsWith("fiches/fiche_") && !vm.SchemaViewText.Contains("\\u00"),
              $"📄 Schema : fichier de règles de la fiche affiché ({vm.SchemaViewFile}, {vm.SchemaViewText.Length} caractères)");
        vm.CloseSchemaViewCommand.Execute(null);
        vm.ViewSchemaCommand.Execute(vm.Resources.First(r => r.Kind == LineKind.Person));
        Check(vm.SchemaViewFile.StartsWith("resources/resource_person"), "📄 Schema d'une ressource : " + vm.SchemaViewFile);
        vm.CloseSchemaViewCommand.Execute(null);
    }
    {
        var fr = vm.Resources.First(r => r.Kind == LineKind.Person && r.Source?.Loaded != null);
        var ld = fr.Source!.Loaded!;
        var target = ld.DataRows.Count - 1; var col = ld.Columns.First(c => !string.IsNullOrWhiteSpace(ld.Value(ld.DataRows[target], c)) && ld.Value(ld.DataRows[target], c)!.Length > 3);
        var needle = ld.Value(ld.DataRows[target], col)!.ToUpperInvariant();
        fr.PreviewIndex = 0; fr.PreviewFind = needle;
        Check(ld.Value(ld.DataRows[fr.PreviewIndex], col)!.Contains(needle, StringComparison.OrdinalIgnoreCase) && fr.FindStatus != "not found",
              $"🔍 Find in source « {needle} » → ligne {fr.PreviewRowText} ({fr.FindStatus})");
        fr.PreviewFind = "zzz-introuvable"; Check(fr.FindStatus == "not found", "🔍 valeur absente → not found");
        fr.PreviewFind = ""; fr.PreviewIndex = 0;
    }
    {
        // Condition d'activation : [zone] et {colonne}
        var fi = vm.SelectedFiche!;
        var zA = fi.AllFields.First(f => ValueConverter.IsZeroOne(f.Field) && !f.IsUsed);
        var zB = fi.AllFields.First(f => !f.IsUsed && f != zA && f.Field.Type == "string" && f.Field.Choices.Count == 0 && !f.Field.IsReference);
        zA.Mode = MappingMode.Constant; zA.Value = "1";
        zB.Mode = MappingMode.Constant; zB.Value = "ok"; zB.Condition = $"[{zA.Field.Code}] = 1";
        var on = fi.PreviewJson.Contains("\"ok\"") && !zB.IsConditionOff;
        zA.Value = "0";
        var off = !fi.PreviewJson.Contains("\"ok\"") && zB.IsConditionOff && zB.Preview.Contains("off");
        var ld = fi.Source!.Loaded!; var col = ld.Columns.First(c => !string.IsNullOrWhiteSpace(ld.Value(ld.DataRows[fi.PreviewIndex], c)));
        var cv = ld.Value(ld.DataRows[fi.PreviewIndex], col)!;
        zB.Condition = "{" + col + "} = " + cv.ToUpperInvariant() + "|zzz"; var colOn = !zB.IsConditionOff && fi.PreviewJson.Contains("\"ok\"");
        zB.Condition = "{" + col + "} empty or [" + zA.Field.Code + "] = 0"; var orOn = !zB.IsConditionOff;
        zB.Condition = "{" + col + "} not empty and [" + zA.Field.Code + "] = 1"; var andOff = zB.IsConditionOff;
        zA.Value = "1"; zB.Condition = $"[{zA.Field.Code}] * 2 + 3 = 5"; var calcOn = !zB.IsConditionOff;
        zB.Condition = $"[{zA.Field.Code}] * 2 + 3 > 5"; var calcOff = zB.IsConditionOff;
        Check(calcOn && calcOff, $"condition avec calcul : [{zA.Field.Code}] * 2 + 3 = 5 ({calcOn}), > 5 ({calcOff})");
        zB.Condition = "n'importe quoi ?"; var badSyn = zB.HasPreviewError;
        Check(on && off && colOn && orOn && andOff && badSyn,
              $"condition d'activation : [{zA.Field.Code}] = 1 ({on}/{off}), colonne ({colOn}), or ({orOn}), and ({andOff}), syntaxe ({badSyn})");
        var g = vm.CreateGenerator()!.Generate();
        zB.Condition = null; zB.Mode = MappingMode.None; zA.Mode = MappingMode.None;
    }
    var pv = vm.Resources.First(r => r.Kind == LineKind.Person);
    vm.SelectedResource = pv;
    Check(!pv.PreviewJson.Contains("Martin") && !F(pv, "ln").Preview.Contains("Martin") && F(pv, "ln").Preview.Contains(p0["ln"]![0]!.ToString()), "aperçu du mapping anonymisé aussi (nom fictif en lettres seules)");
    Check(ap[0].Compact.Contains(F(pv, "ln").Preview.Trim('[', ']')), "mêmes valeurs fictives dans l'aperçu du mapping et dans le fichier");
    vm.Anonymize = false;
    Check(vm.GenerateAsync().Result!.ToJsonl() == real.ToJsonl(), "décoché : données réelles");
}

Console.WriteLine("\n== Montants : arrondi au centime ==");
{
    Check(ValueConverter.ApplyTransform("25.3839392", TransformKind.Round2) == "25.38" && ValueConverter.ApplyTransform("25,3859", TransformKind.Round2) == "25.39"
          && ValueConverter.ApplyTransform("0,005", TransformKind.Round2) == "0.01" && ValueConverter.ApplyTransform("1.234,5", TransformKind.Round2) == "1234.50"
          && ValueConverter.ApplyTransform("abc", TransformKind.Round2) == "abc", "Round to 2 decimals : 25,3839392 → 25,38 ; 0,005 → 0,01 ; 1.234,5 → 1234,50");
    var roundFiche = vm.SelectedFiche!;
    var amount = roundFiche.VisibleFields.First(f => f.Field.Type == "number" && f.Field.MultipleOf == 0.01 && !f.Field.ReadOnly);
    var (oldMode, oldValue, oldT) = (amount.Mode, amount.Value, amount.Transform);
    amount.Mode = MappingMode.Constant;
    amount.Value = "25,3839392";
    var unrounded = vm.GenerateAsync().Result!;
    var err = unrounded.Lines.SelectMany(l => l.Errors).FirstOrDefault(e => e.Contains("more than 2 decimals"));
    Check(err != null, "sans arrondi : erreur claire → " + err);
    amount.Transform = TransformKind.Round2;
    Check(amount.Preview == "25.38", "avec « Round to 2 decimals » : " + amount.Preview);
    Check(!vm.GenerateAsync().Result!.Lines.SelectMany(l => l.Errors).Any(e => e.Contains("2 decimals")), "plus d'erreur de décimales");
    amount.Transform = oldT; amount.Mode = oldMode; amount.Value = oldValue;
}

Console.WriteLine("\n== Zones obligatoires dans un groupe (adresse) ==");
{
    vm.AddResourceCommand.Execute("organisation");
    var org = vm.SelectedResource!;
    var country = F(org, "a.l"); var street = F(org, "a.s");
    foreach (var f in org.VisibleFields.Where(f => f.Path.StartsWith("a."))) f.Mode = MappingMode.None;
    Check(country.Field.RequiredInParent && !country.Field.Required && country.RequiredMark == "", "adresse vide : pays non marqué");
    street.Mode = MappingMode.Constant; street.Value = "Rue Haute";
    Check(country.RequiredMark == "●" && org.Summary.Contains("a.l") && org.HasMissingRequired, "rue remplie : pays marqué obligatoire → " + org.Summary);
    country.Mode = MappingMode.Constant; country.Value = "150";
    Check(!org.Summary.Contains("missing required: a.l") && country.RequiredMark == "●", "pays rempli : plus manquant");
    vm.RemoveResourceCommand.Execute(org);
}

Console.WriteLine("\n== Règles d'anonymisation ==");
{
    vm.Anonymize = true;
    vm.IsRulesOpen = true;
    var all = vm.RuleGroups[0];
    Check(all.Title.StartsWith("⚙ General rules") && all.Rules.Count == AnonymizationRules.Defaults().Count && vm.RuleGroups.Skip(1).All(g => g.Rules.Count == 0),
          $"onglets : {string.Join(" | ", vm.RuleGroups.Select(g => g.Header))}");
    {
        var pr = all.Rules.First(r => r.Target == "person");
        var pz = pr.ZoneOptions.Select(o => o.Value).ToList();
        var fr = all.Rules.First(r => r.Target == "fiche");
        Check(pz.Contains("i.ssin") && !pz.Any(z => z.Length > 0 && char.IsDigit(z[0])) && fr.ZoneOptions.Any(o => o.Value == "2060") && !fr.ZoneOptions.Any(o => o.Value == "i.ssin"),
              $"règles générales : zones selon le type de ligne (person : {pz.Count} zones sans codes de fiche ; fiche : {fr.ZoneOptions.Count})");
        all.AddCommand.Execute(null); var nr = all.Rules[0]; nr.Target = "contact";
        Check(nr.ZoneOptions.Any(o => o.Value == "e") && !nr.ZoneOptions.Any(o => o.Value == "2060"), "nouvelle règle : la liste suit le type de ligne choisi");
        all.Rules.RemoveAt(0);
    }
    // Garder le vrai nom du débiteur, montants aléatoires, rue fixe
    all.Rules.Insert(0, new AnonRule { Target = "organisation", Zone = "n.*", Action = AnonAction.Keep });
    all.Rules.Insert(0, new AnonRule { Target = "fiche", Zone = "20*; 21*", Action = AnonAction.RandomNumber, Min = 100, Max = 200, Decimals = 2 });
    all.Rules.Insert(0, new AnonRule { Target = "person", Zone = "a.s", Action = AnonAction.Fixed, Value = "Rue du Test" });
    all.Rules.Insert(0, new AnonRule { Target = "person", Zone = "ln", Action = AnonAction.RandomText, Value = "NOM-@@##" });
    all.AddCommand.Execute(null);
    all.DeleteCommand.Execute(all.Rules[0]);
    all.DownCommand.Execute(all.Rules[0]); all.UpCommand.Execute(all.Rules[1]);
    vm.IsRulesOpen = false;
    Check(File.Exists(AnonymizationRules.FilePath), "règles enregistrées dans Data\\anonymization.json");
    var g = vm.GenerateAsync().Result!;
    var org = g.Lines.First(l => l.Kind == LineKind.Organisation);
    var per = g.Lines.First(l => l.Kind == LineKind.Person);
    var fi = g.Lines.First(l => l.Kind == LineKind.Fiche);
    Check(!org.Json["n"]!["fr"]!.ToString().StartsWith("Company"), "Keep : vrai nom de l'organisation gardé → " + org.Json["n"]!["fr"]);
    Check(per.Json["a"]!["s"]!.ToString() == "Rue du Test", "Fixed : rue = Rue du Test");
    var ln = per.Json["ln"]![0]!.ToString();
    Check(System.Text.RegularExpressions.Regex.IsMatch(ln, "^NOM-[A-Z]{2}[0-9]{2}$"), "Random text NOM-@@## → " + ln);
    var amounts = fi.Json.Where(kv => kv.Key.StartsWith("20") && kv.Value?.GetValueKind() == System.Text.Json.JsonValueKind.Number).Select(kv => (decimal)kv.Value!).ToList();
    Check(amounts.Count > 0 && amounts.All(a => a >= 100 && a <= 200 && a == Math.Round(a, 2)), "Random number 100–200 : " + string.Join(", ", amounts));
    Check(vm.GenerateAsync().Result!.ToJsonl() == g.ToJsonl(), "valeurs stables d'une génération à l'autre");
    // Montant proche de la source : ±10 %
    var anonTest = new Anonymizer { Rules = new() { new AnonRule { Target = "fiche", Zone = "2060", Action = AnonAction.RandomNear, Spread = 10, Decimals = 2 } } };
    var near = (decimal)anonTest.Field(LineKind.Fiche, "2060", JsonValue.Create(42850.00m))!;
    var other = (decimal)anonTest.Field(LineKind.Fiche, "2060", JsonValue.Create(1000m))!;
    Check(near >= 38565m && near <= 47135m && near != 42850m && near == Math.Round(near, 2) && other >= 900 && other <= 1100
          && (decimal)anonTest.Field(LineKind.Fiche, "2060", JsonValue.Create(42850.00m))! == near && anonTest.Field(LineKind.Fiche, "2061", JsonValue.Create(5m))!.ToString() == "5",
          $"Random near value ±10 % : 42850 → {near}, 1000 → {other} (stable, autres zones intactes)");
    {
        var anonDate = new Anonymizer { Rules = new() { new AnonRule { Target = "fiche", Zone = "2055", Action = AnonAction.RandomNear, Spread = 15 } } };
        var d0 = DateTime.Parse("2026-06-15"); var dOut = anonDate.Field(LineKind.Fiche, "2055", JsonValue.Create("2026-06-15"))!.ToString();
        var dd = DateTime.Parse(dOut);
        Check(dd != d0 && Math.Abs((dd - d0).TotalDays) <= 15 && dd.Year == 2026 && anonDate.Field(LineKind.Fiche, "2055", JsonValue.Create("2026-06-15"))!.ToString() == dOut,
              $"Random near sur une date : 2026-06-15 → {dOut} (±15 jours, stable)");
        var anonBd = new Anonymizer();
        var bdOut = anonBd.Field(LineKind.Person, "bd", JsonValue.Create("1985-07-30"))?.ToString() ?? "";
        var bdd = DateTime.Parse(bdOut);
        Check(bdOut != "1985-07-30" && bdd.Year == 1985 && Math.Abs((bdd - DateTime.Parse("1985-07-30")).TotalDays) <= 60,
              $"date de naissance (règles par défaut) : 1985-07-30 → {bdOut} (proche, même année)");
    }
    Check(per.Key!.StartsWith("P-") && fi.Json["b"]!.ToString() == g.Lines.First(l => l.Kind == LineKind.Person).Key, "clés et références toujours cohérentes");
    var again = new MainViewModel(dlg);
    again.IsRulesOpen = true;
    Check(again.RuleGroups[0].Rules.Count == AnonymizationRules.Defaults().Count + 4 && again.RuleGroups[0].Rules[0].Value == "NOM-@@##", "règles relues au redémarrage");
    again.ResetRulesCommand.Execute(null);
    again.IsRulesOpen = false;
    vm.IsRulesOpen = true; vm.ResetRulesCommand.Execute(null); vm.IsRulesOpen = false;

    // Règles regroupées par ressource : le débiteur garde son nom, les autres organisations restent anonymisées
    var debtorVm = vm.Resources.First(r => r.Kind == LineKind.Organisation);
    vm.IsRulesOpen = true;
    var debtorTab = vm.RuleGroups.Single(g => g.ResourceId == debtorVm.Model.Id);
    Check(vm.RuleGroups.Any(g => g.Title.StartsWith("📄 ")), "un onglet par ressource et par fiche : " + string.Join(" | ", vm.RuleGroups.Select(g => g.Header)));
    debtorTab.AddCommand.Execute(null);
    var own = debtorTab.Rules[0];
    Check(own.Target == "organisation" && own.Action == AnonAction.Keep && debtorTab.Header == $"{debtorVm.Name} (1)", $"onglet Debtor : nouvelle règle pré-remplie ({own.Target}, {own.Action}) → {debtorTab.Header}");
    own.Zone = "n.*";
    vm.IsRulesOpen = false;
    var gr = vm.GenerateAsync().Result!;
    var debtorLine = gr.Lines.First(l => l.Kind == LineKind.Organisation);
    Check(!((debtorLine.Json["n"] as JsonObject)?.First().Value?.ToString() ?? "").StartsWith("Company"), "règle de la ressource Debtor : nom gardé (avant les règles générales)");
    vm.IsRulesOpen = true;
    var anonOther = new Anonymizer { Rules = vm.CollectRules() };
    vm.IsRulesOpen = false;
    Check(anonOther.Field(LineKind.Organisation, "n.fr", JsonValue.Create("Client SA"), Guid.NewGuid())!.ToString().StartsWith("Company"), "autre organisation : toujours anonymisée");
    var reread = new MainViewModel(dlg);
    reread.IsRulesOpen = true;
    Check(reread.RuleGroups.Single(g => g.ResourceId == debtorVm.Model.Id).Rules.Count == 1, "règle de l'onglet Debtor relue au redémarrage");
    reread.IsRulesOpen = false;
    vm.IsRulesOpen = true; vm.ResetRulesCommand.Execute(null); vm.IsRulesOpen = false;

    // Case « anonymiser cet élément » : décochée, le débiteur garde ses vraies données (règles générales comprises)
    vm.IsRulesOpen = true;
    var dTab = vm.RuleGroups.Single(g => g.ResourceId == debtorVm.Model.Id);
    var ficheTab = vm.RuleGroups.Single(g => g.Title.StartsWith("📄 Fiche "));
    Check(dTab.ZoneOptions.Any(o => o.Value == "n.fr" && o.Label.StartsWith("n.fr — ")) && ficheTab.ZoneOptions.Any(o => o.Value == "2060")
          && vm.RuleGroups[0].ZoneOptions.Select(o => o.Value).Distinct().Count() == vm.RuleGroups[0].ZoneOptions.Count,
          $"liste des zones : Debtor {dTab.ZoneOptions.Count}, fiche {ficheTab.ZoneOptions.Count}, générales {vm.RuleGroups[0].ZoneOptions.Count} (ex. {ficheTab.ZoneOptions.First(o => o.Value == "2060").Label})");
    Check(dTab.CanToggle && dTab.IsAnonymized && !vm.RuleGroups[0].CanToggle && ficheTab.Title.Length < 25,
          $"case par élément ; fiche affichée par son code : « {ficheTab.Title} »");
    dTab.IsAnonymized = false;
    Check(dTab.StatusLabel.Contains("not anonymized"), "statut : " + dTab.StatusLabel);
    vm.IsRulesOpen = false;
    var gx = vm.GenerateAsync().Result!;
    var dl = gx.Lines.First(l => l.Kind == LineKind.Organisation);
    vm.Anonymize = false;
    var realDebtor = vm.GenerateAsync().Result!.Lines.First(l => l.Kind == LineKind.Organisation);
    vm.Anonymize = true;
    Check(dl.Compact == realDebtor.Compact && gx.Lines.First(l => l.Kind == LineKind.Person).Key!.StartsWith("P-"),
          "débiteur non anonymisé (identique au réel), personnes toujours anonymisées");
    Check(AnonymizationRules.LoadSettings().Excluded.Contains(debtorVm.Model.Id), "choix enregistré dans Data\\anonymization.json");

    // ID unique par règle + « Same as rule »
    vm.IsRulesOpen = true;
    var ids = vm.RuleGroups.SelectMany(g => g.Rules).Select(r => r.Id).ToList();
    Check(ids.All(i => i is { Length: > 1 } && i.StartsWith("R")) && ids.Distinct().Count() == ids.Count, "IDs uniques : " + string.Join(", ", ids));
    var gen0 = vm.RuleGroups[0];
    gen0.AddCommand.Execute(null);
    var srcRule = gen0.Rules[0];
    srcRule.Target = "person"; srcRule.Zone = "ln"; srcRule.Action = AnonAction.RandomText; srcRule.Value = "NOM-@@##";
    gen0.AddCommand.Execute(null);
    var copyRule = gen0.Rules[0];
    Check(copyRule.Id != srcRule.Id && !ids.Contains(copyRule.Id), $"nouvelles règles : {srcRule.Id}, {copyRule.Id}");
    copyRule.Target = "person"; copyRule.Zone = "fn"; copyRule.Action = AnonAction.SameAs; copyRule.Value = srcRule.Id;
    vm.IsRulesOpen = false;
    var gs = vm.GenerateAsync().Result!;
    var pl = gs.Lines.First(l => l.Kind == LineKind.Person);
    var lnv = pl.Json["ln"]![0]!.ToString(); var fnv = pl.Json["fn"]![0]!.ToString();
    Check(System.Text.RegularExpressions.Regex.IsMatch(fnv, "^NOM-[A-Z]{2}[0-9]{2}$"), $"Same as {srcRule.Id} : prénom = valeur de la règle ({fnv})");
    var t = new Anonymizer { Rules = new() { new AnonRule { Id = "R1", Target = "organisation", Zone = "n.fr", Action = AnonAction.RandomText, Value = "Company ####" },
                                             new AnonRule { Id = "R2", Target = "organisation", Zone = "n.nl", Action = AnonAction.SameAs, Value = "R1" } } };
    Check(t.Field(LineKind.Organisation, "n.fr", JsonValue.Create("ACME"))!.ToString() == t.Field(LineKind.Organisation, "n.nl", JsonValue.Create("ACME"))!.ToString(),
          "même valeur d'origine → même valeur fictive dans n.fr et n.nl (" + t.Field(LineKind.Organisation, "n.nl", JsonValue.Create("ACME")) + ")");
    Check(System.Text.RegularExpressions.Regex.IsMatch(t.Field(LineKind.Organisation, "n.fr", JsonValue.Create("ACME"))!.ToString(), "^Company [0-9]{4}$"),
          "motif « Company #### » : le texte est recopié tel quel");
    vm.IsRulesOpen = true; vm.ResetRulesCommand.Execute(null); vm.IsRulesOpen = false;
    vm.IsRulesOpen = true; vm.RuleGroups.Single(g => g.ResourceId == debtorVm.Model.Id).IsAnonymized = true; vm.IsRulesOpen = false;
    vm.Anonymize = false;
}

Console.WriteLine("\n== Ordre des ressources dans le fichier ==");
{
    string Kinds(GenerationResult r) => string.Join("", r.Lines.TakeWhile(l => l.Kind != LineKind.Fiche).Select(l => l.Kind switch { LineKind.Contact => 'C', LineKind.Organisation => 'O', LineKind.Person => 'P', _ => '?' }));
    Check(vm.ResourceOrder == ResourceOrder.ResourceList, "par défaut : ordre de la liste Resources");
    var before = vm.GenerateAsync().Result!;
    Check(before.Lines.SkipWhile(l => l.Kind != LineKind.Fiche).All(l => l.Kind == LineKind.Fiche), "ressources toujours avant les fiches");
    var names = vm.Resources.Select(r => r.Name).ToList();
    // Personnes en premier : ▲ deux fois
    var people = vm.Resources.First(r => r.Kind == LineKind.Person);
    vm.MoveResourceUpCommand.Execute(people); vm.MoveResourceUpCommand.Execute(people);
    Check(vm.Resources[0] == people && vm.Profile.Resources[0] == people.Model, "▲▲ : bénéficiaires en tête de liste");
    var moved = vm.GenerateAsync().Result!;
    Check(Kinds(moved).StartsWith("PPP") && Kinds(moved).EndsWith("CO"), "fichier dans l'ordre de la liste : " + Kinds(moved));
    var persons = moved.Lines.Where(l => l.Kind == LineKind.Person).Select(l => l.Origin).ToList();
    Check(persons.SequenceEqual(persons.OrderBy(o => int.Parse(System.Text.RegularExpressions.Regex.Match(o, @"\d+$").Value))), "lignes de la source dans l'ordre : " + string.Join(", ", persons));
    vm.ResourceOrder = ResourceOrder.ByType;
    Check(Kinds(vm.GenerateAsync().Result!).StartsWith("COP"), "par type : " + Kinds(vm.GenerateAsync().Result!));
    vm.ResourceOrder = ResourceOrder.FirstUse;
    Check(Kinds(vm.GenerateAsync().Result!).Length == Kinds(before).Length, "ordre d'utilisation : " + Kinds(vm.GenerateAsync().Result!));
    // Retour à l'ordre initial, enregistré
    vm.ResourceOrder = ResourceOrder.ResourceList;
    vm.MoveResourceDownCommand.Execute(people); vm.MoveResourceDownCommand.Execute(people);
    Check(vm.Resources.Select(r => r.Name).SequenceEqual(names), "▼▼ : ordre initial");
    vm.SaveCommand.Execute(null);
}

Console.WriteLine("\n== Export limité aux N premières fiches ==");
{
    var full = vm.GenerateAsync().Result!;
    var lim = full.Limit(1);
    var f1 = full.Lines.First(l => l.Kind == LineKind.Fiche);
    Check(lim.FicheCount == 1 && lim.Lines.Contains(f1) && lim.Lines.Where(l => l.Kind != LineKind.Fiche).All(r => StringValuesOf(f1).Contains(r.Key!))
          && lim.Lines.Count(l => l.Kind == LineKind.Person) == 1 && lim.Warnings.Last().Contains("first 1 of"),
          $"1 fiche : {lim.Lines.Count} lignes ({string.Join(", ", lim.Lines.Select(l => l.Kind))})");
    Check(full.Limit(0) == full && full.Limit(99) == full, "0 ou plus que le total : tout est exporté");
    vm.ExportFicheLimit = "2";
    Check(vm.ExportPlan.Contains("first 2 of"), "plan d'export : " + vm.ExportPlan);
    var limDir = Path.Combine(outDir, "limit"); Directory.CreateDirectory(limDir);
    dlg.NextSave = Path.Combine(limDir, "test.jsonl");
    vm.ExportCommand.Execute(null); vm.WhenIdle().Wait();
    var exported = File.ReadAllLines(Path.Combine(limDir, "test.jsonl"));
    Check(exported.Count(l => l.Contains("urn:f:d:")) == 2, $"fichier exporté : 2 fiches ({exported.Length} lignes)");
    vm.ExportFicheLimit = "";
    Check(vm.ExportFicheLimit == "" && !vm.ExportPlan.Contains("first"), "vide = toutes les fiches");
}
static HashSet<string> StringValuesOf(GeneratedLine l) => l.Json.Select(kv => kv.Value?.ToString() ?? "").ToHashSet();

Console.WriteLine("\n== Recherche dans la Preview ==");
{
    vm.SelectedTab = 3; vm.WhenIdle().Wait();
    var pv = vm.Preview;
    pv.Filter = "All";
    var total = pv.Lines.Count;
    pv.Search = "martin";
    Check(pv.Lines.Count >= 1 && pv.Lines.Count < total && pv.Lines.All(l => l.Line.Compact.Contains("Martin") || l.Line.Compact.Contains("martin")), $"« martin » : {pv.ShownCount}");
    pv.Search = "SCHAERBEEK";
    Check(pv.Lines.Count >= 1, "majuscules ignorées : " + pv.ShownCount);
    pv.Search = "schaerbéek";
    Check(pv.Lines.Count >= 1, "accents ignorés : " + pv.ShownCount);
    pv.Search = "martin 1030";
    Check(pv.Lines.Count >= 1 && pv.Lines.All(l => l.Line.Compact.Contains("1030")), "plusieurs mots (tous présents) : " + pv.ShownCount);
    pv.Search = "introuvable-xyz";
    Check(pv.Lines.Count == 0 && pv.ShownCount == $"0 of {total} lines", "rien trouvé : " + pv.ShownCount);
    pv.Search = "";
    Check(pv.Lines.Count == total && pv.ShownCount == $"{total} lines", "recherche vide : tout");
}

Console.WriteLine("\n== Verrou 🔒 sur une ressource ==");
{
    var res = vm.Resources.First(r => r.Kind == LineKind.Organisation);
    vm.SelectedResource = res;
    var nf = res.VisibleFields.First(f => f.Path == "a.c");
    var (oldMode, oldVal, oldName) = (nf.Mode, nf.Value, res.Name);
    Check(!res.IsLocked && res.IsEditable && res.LockIcon == "\uE785", "déverrouillée par défaut (cadenas ouvert)");
    res.ToggleLockCommand.Execute(null);
    Check(res.IsLocked && !res.IsEditable && !nf.IsEditable && res.LockIcon == "\uE72E" && !res.ClearCommand.CanExecute(null), "verrouillée : cadenas fermé, zones non modifiables");
    nf.Mode = MappingMode.Constant; nf.Value = "MODIFIÉ"; res.Name = "Autre nom"; res.Codes = "X";
    Check(nf.Mode == oldMode && nf.Value == oldVal && res.Name == oldName, "modifications ignorées tant que c'est verrouillé");
    var before = vm.Resources.Count;
    vm.RemoveResourceCommand.Execute(res);
    Check(vm.Resources.Count == before && dlg.LastInfo!.Contains("locked"), "suppression refusée : " + dlg.LastInfo);
    vm.SaveCommand.Execute(null);
    Check(File.ReadAllText(Path.Combine(AppSettings.Folder, "configs", "281.10.json")).Contains("\"Locked\": true"), "verrou enregistré avec la configuration");
    res.ToggleLockCommand.Execute(null);
    nf.Value = "test";
    Check(!res.IsLocked && nf.Value == "test", "déverrouillée : modifiable à nouveau");
    nf.Value = oldVal; nf.Mode = oldMode;
    vm.SaveCommand.Execute(null);

    // Tout verrouiller : ressources (Debtor compris) et fiche, jusqu'au déverrouillage, retenu au rechargement
    Check(!vm.AllLocked && vm.LockAllLabel == "Lock all", "bouton « Lock all »");
    vm.LockAllCommand.Execute(null);
    Check(vm.AllLocked && vm.Resources.All(r => r.IsLocked) && vm.Fiches.All(f => f.IsLocked) && vm.LockAllLabel == "Unlock all", "tout verrouillé : " + vm.Status);
    var fz = vm.SelectedFiche!.VisibleFields.First(f => f.IsUsed && f.Mode == MappingMode.Column);
    var (fm0, fc0) = (fz.Mode, fz.Column);
    fz.Mode = MappingMode.None; fz.Column = "X";
    var fiche0 = vm.SelectedFiche!;
    var req0 = fiche0.RequiredColumn; fiche0.RequiredColumn = fiche0.ColumnsWithNone.Last();
    Check(fz.Mode == fm0 && fz.Column == fc0 && fiche0.RequiredColumn == req0, "écran Mapping : zones et « Skip rows » non modifiables");
    vm.SelectedFormat = vm.FormatOptions.First(f => f.Title == "281.50"); vm.WhenIdle().Wait();
    vm.SelectedFormat = vm.FormatOptions.First(f => f.Title == "281.10"); vm.WhenIdle().Wait();
    Check(vm.AllLocked, "toujours verrouillé après changement de format (jusqu'au déverrouillage)");
    var n0 = vm.Resources.Count; var order0 = vm.Resources.Select(r => r.Name).ToList(); var ro0 = vm.ResourceOrder;
    Check(!vm.AddResourceCommand.CanExecute("person") && !vm.RemoveResourceCommand.CanExecute(vm.Resources[0]) && !vm.MoveResourceUpCommand.CanExecute(vm.Resources[1])
          && !vm.OpenSharedPickerCommand.CanExecute(null), "tout verrouillé : boutons d'ajout, suppression, ▲▼ et bibliothèque désactivés");
    vm.AddResourceCommand.Execute("person"); vm.MoveResource(vm.Resources[1], -1); vm.ResourceOrder = ResourceOrder.ByType;
    vm.SelectedResource = vm.Resources[0]; vm.ShareResourceCommand.Execute(null);
    Check(vm.Resources.Count == n0 && vm.Resources.Select(r => r.Name).SequenceEqual(order0) && vm.ResourceOrder == ro0 && !vm.Resources[0].IsShared,
          "ajout, déplacement, ordre et partage refusés");
    vm.LockAllCommand.Execute(null);
    Check(!vm.AllLocked && vm.Resources.All(r => !r.IsLocked) && vm.AddResourceCommand.CanExecute("person"), "Unlock all : tout est modifiable");
}

Console.WriteLine("\n== Export sans les fiches en erreur ==");
{
    var full = vm.GenerateAsync().Result!;
    var badFiches = full.Lines.Where(l => l.Kind == LineKind.Fiche && l.HasErrors).Count();
    var byRes = full.Lines.Where(l => l.Kind == LineKind.Fiche && !l.HasErrors).Count(f => full.Lines.Any(r => r.Kind != LineKind.Fiche && r.HasErrors && f.Json.Any(kv => kv.Value?.ToString() == r.Key)));
    var okResult = full.OnlyValid(out var sk);
    Check(sk.Count == badFiches + byRes && sk.Count > 0 && okResult.FicheCount == full.FicheCount - sk.Count && !okResult.Lines.Any(l => l.HasErrors),
          $"{full.FicheCount} fiches : {sk.Count} écartée(s) ({badFiches} en erreur, {byRes} par une ressource en erreur), {okResult.FicheCount} gardée(s), plus aucune ligne en erreur");
    Check(sk.All(x => x.Reason.Length > 0), "raison : " + sk[0].Reason);
    vm.ExportSkipInvalid = true;
    Check(vm.ExportPlan.Contains("with errors skipped"), "plan : " + vm.ExportPlan);
    var validDir = Path.Combine(outDir, "valid-only"); Directory.CreateDirectory(validDir);
    dlg.NextSave = Path.Combine(validDir, "envoi.jsonl");
    vm.ExportCommand.Execute(null); vm.WhenIdle().Wait();
    var lines = File.ReadAllLines(Path.Combine(validDir, "envoi.jsonl"));
    var report = Path.Combine(validDir, "envoi-skipped.txt");
    Check(lines.Count(l => l.Contains("urn:f:d:")) == okResult.FicheCount && File.Exists(report) && File.ReadAllLines(report).Length == sk.Count + 2,
          $"export : {okResult.FicheCount} fiche(s) ; rapport {Path.GetFileName(report)} ({sk.Count} écartée(s))");
    vm.ExportSkipInvalid = false;
}

Console.WriteLine("\n== 🗂 Registre des clés (d'une année à l'autre) ==");
{
    Check(!vm.RegistryEnabled, "désactivé par défaut");
    vm.RegistryEnabled = true;
    var regDir = Path.Combine(outDir, "registry"); Directory.CreateDirectory(regDir);
    dlg.NextSave = Path.Combine(regDir, "annee1.jsonl");
    vm.ExportCommand.Execute(null); vm.WhenIdle().Wait();
    var year1 = vm.GenerateAsync().Result!;
    var persons1 = year1.Lines.Where(l => l.Kind == LineKind.Person && !l.HasErrors).ToList();
    Check(vm.Registry.Entries.Count(e => e.Kind == "person") == persons1.Count && vm.Registry.Entries.Any(e => e.Kind == "organisation")
          && File.Exists(KeyRegistry.DefaultPath), $"export : {vm.RegistrySummary}");
    var martin = vm.Registry.Entries.First(e => e.LastName == "Martin");
    Check(martin.Ssin != null && martin.Formats.Contains("281.10") && martin.FirstYear > 2000, $"entrée : {martin.Display} · {martin.Key} · {martin.Identifier} · {martin.Years} · {martin.FormatsLabel}");

    // « Année suivante » : autre modèle de clé et plus de n° national → les clés du registre reviennent
    var pz = vm.Resources.First(r => r.Kind == LineKind.Person);
    vm.SelectedResource = pz;
    var key = F(pz, "k"); var ssin = F(pz, "i.ssin");
    var (keyMode, keyVal, ssinMode, ssinCol) = (key.Mode, key.Value, ssin.Mode, ssin.Column);
    key.Mode = MappingMode.Template; key.Value = "NOUVEAU-{#row}";
    ssin.Mode = MappingMode.None;
    var year2 = vm.GenerateAsync().Result!;
    var p2 = year2.Lines.Where(l => l.Kind == LineKind.Person).ToList();
    var m2 = p2.First(l => l.Json["ln"]![0]!.ToString() == "Martin");
    Check(m2.Key == martin.Key && m2.Warnings.Any(w => w.Contains("reused from the key registry")), $"sans n° national, reconnue par nom + prénom : {m2.Key}");
    var f2 = year2.Lines.First(l => l.Kind == LineKind.Fiche && l.Json["b"]!.ToString() == martin.Key);
    Check(f2 != null && !year2.Lines.Any(l => l.Kind == LineKind.Fiche && l.Json["b"]!.ToString().StartsWith("NOUVEAU-") && p2.All(p => p.Key != l.Json["b"]!.ToString())),
          "fiches reliées à la clé reprise");

    // Homonymes sans identifiant : clé non reprise, avertissement
    vm.Registry.Entries.Add(new RegistryEntry { Kind = "person", Key = "AUTRE-MARTIN", LastName = "Martin", FirstName = "Marie", PostalCode = "4000", FirstYear = 2020, LastYear = 2020 });
    var yPc = vm.GenerateAsync().Result!;
    Check(yPc.Lines.First(l => l.Kind == LineKind.Person && l.Json["ln"]![0]!.ToString() == "Martin").Key == martin.Key, "homonyme départagé par le code postal");
    vm.Registry.Entries.Last().PostalCode = "1030";
    var year3 = vm.GenerateAsync().Result!;
    var m3 = year3.Lines.First(l => l.Kind == LineKind.Person && l.Json["ln"]![0]!.ToString() == "Martin");
    Check(m3.Key!.StartsWith("NOUVEAU-") && m3.Warnings.Any(w => w.Contains("Key not reused")), "homonymes sans n° national : clé non reprise → " + m3.Warnings.First(w => w.Contains("not reused")));
    // Avec le n° national, plus d'ambiguïté
    ssin.Mode = ssinMode; ssin.Column = ssinCol;
    var year4 = vm.GenerateAsync().Result!;
    Check(year4.Lines.First(l => l.Kind == LineKind.Person && l.Json["ln"]![0]!.ToString() == "Martin").Key == martin.Key, "avec le n° national : la bonne entrée est trouvée");

    // Fenêtre : recherche, suppression
    vm.IsRegistryOpen = true;
    vm.RegistrySearch = "martin";
    Check(vm.RegistryEntries.Count == 2, "recherche « martin » : 2 entrées");
    vm.DeleteRegistryEntryCommand.Execute(vm.RegistryEntries.First(e => e.Key == "AUTRE-MARTIN"));
    vm.RegistrySearch = "";
    vm.IsRegistryOpen = false;
    Check(!KeyRegistry.Load().Entries.Any(e => e.Key == "AUTRE-MARTIN"), "suppression enregistrée");

    // Désactivé : les clés de la configuration
    vm.RegistryEnabled = false;
    Check(vm.GenerateAsync().Result!.Lines.Where(l => l.Kind == LineKind.Person).All(l => l.Key!.StartsWith("NOUVEAU-")), "désactivé : clés de la configuration");
    key.Mode = keyMode; key.Value = keyVal;
    vm.SaveCommand.Execute(null);
}

Console.WriteLine("\n== Ressources partagées entre types de fiche ==");
{
    var debtor = vm.Resources.First(r => r.Model.Name == "Debtor");
    debtor.Name = "Exemple SRL (débiteur)";
    vm.SelectedResource = debtor;
    Check(vm.ShareLabel == "🔗 Share with other certificate types" && vm.RemoveLabel == "Delete", $"boutons : « {vm.ShareLabel} », « {vm.RemoveLabel} »");
    vm.ShareResourceCommand.Execute(null);
    Check(debtor.IsShared && debtor.Display.StartsWith("🔗 Exemple SRL") && vm.ShareLabel == "Unlink (own copy for 281.10)"
          && File.Exists(Path.Combine(AppSettings.Folder, "shared-resources.json")), $"débiteur partagé : {debtor.Display}");
    Check(debtor.SharedInfo.Contains("281.10"), "bandeau : " + debtor.SharedInfo);
    var debtorId = debtor.Model.Id;

    // 281.50 (configuration existante) : ajout depuis la bibliothèque
    vm.WhenIdle().Wait(); // chargements de sources terminés (pas de fil d'interface dans les tests)
    vm.SelectedFormat = vm.FormatOptions.First(f => f.Title == "281.50");
    vm.IsSharedPickerOpen = true;
    var item = vm.SharedLibrary.Single(i => i.Id == debtorId);
    Check(item.Title == "Exemple SRL (débiteur)" && item.Kind == "Organisation" && item.Action == "Add", $"bibliothèque : {item.Title} · {item.Kind} · {item.UsedIn}");
    vm.AddSharedResourceCommand.Execute(item);
    var d50 = vm.SelectedResource!;
    Check(d50.Model.Id == debtorId && d50.IsShared && !vm.IsSharedPickerOpen, "ajoutée dans 281.50 (même ressource)");
    var nfr = d50.VisibleFields.First(f => f.Path == "n.fr");
    Check(nfr.Value == "Exemple SRL", "zones reprises : n.fr = " + nfr.Value);
    nfr.Value = "Exemple Nouveau Nom SRL";
    Check(d50.SharedInfo.Contains("281.10") && d50.SharedInfo.Contains("281.50"), "utilisée dans 281.10 et 281.50");

    // Retour sur 281.10 : la modification faite dans 281.50 est appliquée, la source propre est gardée
    vm.WhenIdle().Wait(); // chargements de sources terminés (pas de fil d'interface dans les tests)
    vm.SelectedFormat = vm.FormatOptions.First(f => f.Title == "281.10");
    var d10 = vm.Resources.First(r => r.Model.Id == debtorId);
    Check(d10.VisibleFields.First(f => f.Path == "n.fr").Value == "Exemple Nouveau Nom SRL", "281.10 : modification faite dans 281.50 reprise");
    Check(d10.Model.SourceId == vm.Sources[0].Definition.Id, "281.10 garde sa propre source");
    var g = vm.GenerateAsync().Result!;
    Check(g.Lines.Any(l => l.Json["n"]?["fr"]?.ToString() == "Exemple Nouveau Nom SRL"), "JSON généré avec le nom partagé");

    // Nouvelle configuration : le débiteur partagé remplace le débiteur vierge et la fiche y est liée
    vm.WhenIdle().Wait(); // chargements de sources terminés (pas de fil d'interface dans les tests)
    vm.SelectedFormat = vm.FormatOptions.First(f => f.Title == "281.50");
    vm.ResetFormatCommand.Execute(null);
    Check(vm.Resources.Any(r => r.Model.Id == debtorId) && !vm.Resources.Any(r => r.Model.Name == "Debtor")
          && vm.Profile.Fiches[0].Fields.Values.Any(f => f.Mode == MappingMode.Resource && f.ResourceId == debtorId),
          "nouvelle configuration : débiteur partagé repris et lié à la fiche");

    // Arrêter le partage dans 281.10 : copie propre, nouvel id, références de la fiche suivies
    vm.WhenIdle().Wait(); // chargements de sources terminés (pas de fil d'interface dans les tests)
    vm.SelectedFormat = vm.FormatOptions.First(f => f.Title == "281.10");
    vm.SelectedResource = vm.Resources.First(r => r.Model.Id == debtorId);
    vm.ShareResourceCommand.Execute(null);
    var own = vm.SelectedResource!;
    Check(!own.IsShared && own.Model.Id != debtorId
          && vm.Profile.Fiches[0].Fields.Values.Any(f => f.Mode == MappingMode.Resource && f.ResourceId == own.Model.Id)
          && vm.Profile.Fiches[0].Fields.Values.All(f => f.ResourceId != debtorId), "Stop sharing : copie propre à 281.10, fiche reliée à la copie");
    Check(vm.GenerateAsync().Result!.Lines.Count(l => l.Kind == LineKind.Organisation) == 1, "toujours un seul débiteur dans le fichier");

    // Suppression de la bibliothèque : 281.50 garde sa copie
    vm.IsSharedPickerOpen = true;
    vm.DeleteSharedResourceCommand.Execute(vm.SharedLibrary.Single(i => i.Id == debtorId));
    vm.IsSharedPickerOpen = false;
    Check(!vm.SharedLibrary.Any(), "bibliothèque vide");
    vm.WhenIdle().Wait(); // chargements de sources terminés (pas de fil d'interface dans les tests)
    vm.SelectedFormat = vm.FormatOptions.First(f => f.Title == "281.50");
    var kept = vm.Resources.FirstOrDefault(r => r.Model.Id == debtorId);
    Check(kept != null && !kept.IsShared, "281.50 garde le débiteur, devenu propre à ce type");
    vm.WhenIdle().Wait(); // chargements de sources terminés (pas de fil d'interface dans les tests)
    vm.SelectedFormat = vm.FormatOptions.First(f => f.Title == "281.10");
}
// ===== Excel : tableau en ligne 3, débiteur et contact lus dans la feuille « Paramètres » =====
Console.WriteLine("\n== 🏢 Directory : sociétés choisies ligne par ligne ==");
{
    vm.WhenIdle().Wait();
    Check(vm.SelectedFormat?.Title == "281.10", "format 281.10");
    vm.IsDirectoryOpen = true;
    Check(vm.IsDirectoryOpen && vm.DirectoryEntries.Count == 0, "annuaire ouvert, vide");

    MappingViewModel NewCompany(string name, string codes)
    {
        vm.AddEntryCommand.Execute("organisation");
        var created = vm.SelectedEntry!;
        created.Name = name;
        created.Codes = codes;
        var n = F(created, "n.fr");
        n.Mode = MappingMode.Constant;
        n.Value = name;
        return created;
    }
    var acme = NewCompany("ACME SA", "ACME; Schaerbeek");
    var beta = NewCompany("BETA SPRL", "BETA; Bruxelles");
    Check(vm.DirectoryEntries.Count == 2 && acme.IsDirectoryEntry && !acme.ShowResourceActions && acme.Display.Contains("ACME; Schaerbeek"),
          "deux sociétés créées : " + string.Join(" | ", vm.DirectoryEntries.Select(e => e.Display)));
    Check(F(acme, "n.fr").ModeOptions.Select(o => o.Value).SequenceEqual(new[] { MappingMode.None, MappingMode.Constant }),
          "entrée de l'annuaire : valeurs saisies uniquement (pas de colonne, pas de source)");
    Check(F(acme, "k").Value!.StartsWith("ORG-") && F(acme, "a.l").Value == "150", $"clé unique et pays Belgique par défaut ({F(acme, "k").Value})");

    // Dupliquer, chercher, supprimer
    vm.SelectedEntry = beta;
    vm.DuplicateEntryCommand.Execute(null);
    var copy = vm.SelectedEntry!;
    Check(vm.DirectoryEntries.Count == 3 && copy.Name == "BETA SPRL (copy)" && string.IsNullOrEmpty(copy.Codes) && F(copy, "k").Value != F(beta, "k").Value,
          "dupliquer : copie sans codes, autre clé");
    vm.DirectorySearch = "acme";
    Check(vm.DirectoryEntries.Select(e => e.Name).SequenceEqual(new[] { "ACME SA" }), "recherche « acme »");
    vm.DirectorySearch = "";
    vm.DeleteEntryCommand.Execute(vm.DirectoryEntries.First(e => e.Name == "BETA SPRL (copy)"));
    Check(vm.DirectoryEntries.Count == 2, "supprimer");
    vm.IsDirectoryOpen = false;
    Check(File.ReadAllText(Path.Combine(AppSettings.Folder, "shared-resources.json")).Contains("ACME; Schaerbeek"), "annuaire enregistré dans Data");

    // Fiche : débiteur choisi selon la colonne « Localité » de chaque ligne
    var dirFiche = vm.SelectedFiche!;
    var d = F(dirFiche, "d");
    var (oldMode, oldRes) = (d.Mode, d.ResourceId);
    Check(d.ModeOptions.Any(o => o.Value == MappingMode.Lookup && o.Label == "Directory (per row)"), "mode « Directory (per row) » proposé sur la zone débiteur");
    d.Mode = MappingMode.Lookup;
    d.Column = vm.Sources[0].Columns.First(c => c.EndsWith("Localité"));
    Check(d.IsColumnMode && d.Preview == "→ 🏢 ACME SA" && !d.HasPreviewError, "aperçu ligne 1 (Schaerbeek) : " + d.Preview);
    Check(dirFiche.PreviewJson.Contains(F(acme, "k").Value!), "aperçu JSON : clé de ACME dans « d »");

    var g = vm.GenerateAsync().Result!;
    var orgs = g.Lines.Where(l => l.Kind == LineKind.Organisation).ToList();
    var fiches = g.Lines.Where(l => l.Kind == LineKind.Fiche).ToList();
    Check(orgs.Count(o => o.Json["n"]?["fr"]?.ToString() == "ACME SA") == 1 && orgs.Count(o => o.Json["n"]?["fr"]?.ToString() == "BETA SPRL") == 1,
          "chaque société de l'annuaire produite une seule fois");
    Check(fiches[0].Json["d"]!.ToString() == F(acme, "k").Value && fiches[1].Json["d"]!.ToString() == F(beta, "k").Value,
          $"fiche 1 → ACME, fiche 2 → BETA ({fiches[0].Json["d"]}, {fiches[1].Json["d"]})");
    Check(fiches[2].Errors.Any(e => e.Contains("\"Antwerpen\" is not in the 🏢 Directory")), "code inconnu signalé : " + fiches[2].Errors.First(e => e.Contains("Directory")));

    // Code présent dans deux entrées : ambiguïté signalée
    vm.IsDirectoryOpen = true;
    vm.DirectoryEntries.First(e => e.Name == "BETA SPRL").Codes = "BETA; Bruxelles; Schaerbeek";
    vm.IsDirectoryOpen = false;
    Check(F(vm.SelectedFiche!, "d").Preview.Contains("matches several Directory entries"), "code en double : " + F(vm.SelectedFiche!, "d").Preview);

    // Retour à l'état initial
    d = F(vm.SelectedFiche!, "d");
    d.Mode = oldMode; d.ResourceId = oldRes;
    vm.IsDirectoryOpen = true;
    foreach (var entryVm in vm.DirectoryEntries.ToList()) vm.DeleteEntryCommand.Execute(entryVm);
    vm.IsDirectoryOpen = false;
    Check(vm.GenerateAsync().Result!.Lines.Count(l => l.Kind == LineKind.Organisation) == 1, "remis comme avant : un seul débiteur");
}

Console.WriteLine("\n== Source Excel ==");
{
    var cat = vm.Catalog!;
    var p = AutoMapper.NewProfile(cat);
    var def = new SourceDefinition { Path = Path.Combine(examples, "paie-2026.xlsx"), Kind = SourceKind.Excel, Sheet = "Salariés", HeaderRow = 3 };
    p.Sources.Add(def);
    var (contactR, debtorR, persR) = (p.Resources[0], p.Resources[1], p.Resources[2]);
    foreach (var r in p.Resources) r.SourceId = def.Id;
    void Set(TargetMapping m, string z, MappingMode mode, string v, TransformKind t = TransformKind.None)
    { var f = m.Field(z); f.Mode = mode; if (mode == MappingMode.Column) f.Column = v; else f.Value = v; f.Transform = t; }
    Set(contactR, "e", MappingMode.Cell, "Paramètres!B4");
    Set(debtorR, "n.fr", MappingMode.Cell, "Paramètres!B2");
    Set(debtorR, "i.cbein", MappingMode.Cell, "Paramètres!B3");
    var loaded = LoadedSource.Load(def);
    AutoMapper.Apply(cat.Find(persR.S)!, loaded.Columns, persR);
    Set(persR, "k", MappingMode.Template, "PERS-{Matricule}");
    Set(persR, "ln", MappingMode.Column, "Nom complet", TransformKind.FirstWord);
    Set(persR, "fn", MappingMode.Column, "Nom complet", TransformKind.AfterFirstWord);
    var f10 = cat.Fiches.First(f => f.Title == "281.10");
    var xf = new FicheMapping { Name = "Rémunérations", S = f10.S, SourceId = def.Id };
    AutoMapper.InitFiche(xf, f10, p.Resources, cat);
    AutoMapper.Apply(f10, loaded.Columns, xf);
    Set(xf, "2055", MappingMode.Column, "Date d'entrée");
    Set(xf, "2099", MappingMode.Column, "Avantages (codes)");
    p.Fiches.Add(xf);
    var res = new Generator(p, cat, new Dictionary<Guid, LoadedSource> { [def.Id] = loaded }).Generate();
    foreach (var l in res.Lines) Console.WriteLine($"  {(l.HasErrors ? "✗" : "✓")} {l.Compact}{string.Concat(l.Errors.Select(e => " | " + e))}");
    Check(!res.HasStructuralErrors && res.FicheCount == 2, "Excel : 2 fiches valides (cellules fixes, dates Excel, nom séparé, codes 2099)");
    Check(res.Lines.Any(l => l.Compact.Contains("\"2055\":\"2026-03-01\"")) && res.Lines.Any(l => l.Compact.Contains("\"cbein\":\"0403123486\"")), "Excel : date et BCE convertis");
}

// ===== Colonnes par lettre et plage de lignes =====
Console.WriteLine("\n== Colonnes par lettre, première / dernière ligne ==");
{
    var cat = vm.Catalog!;
    // Excel lu sans en-têtes : colonnes A, B, C… ; données de la ligne 4 à la ligne 5
    var def = new SourceDefinition { Path = Path.Combine(examples, "paie-2026.xlsx"), Kind = SourceKind.Excel, Sheet = "Salariés", HeaderRow = 0, FirstDataRow = 4 };
    var lsrc = LoadedSource.Load(def);
    Check(lsrc.Columns.Take(3).SequenceEqual(new[] { "A", "B", "C" }) && lsrc.DataRows.Count == 2, $"sans en-têtes : colonnes {string.Join(",", lsrc.Columns.Take(3))}…, {lsrc.DataRows.Count} lignes lues à partir de la ligne 4");
    Check(lsrc.Value(lsrc.DataRows[0], "C") == "85073003328" && lsrc.Value(lsrc.DataRows[1], "C") == "90051512323",
          $"colonne C lue ligne par ligne : C4={lsrc.Value(lsrc.DataRows[0], "C")}, C5={lsrc.Value(lsrc.DataRows[1], "C")}");
    def.LastDataRow = 4;
    lsrc = LoadedSource.Load(def);
    Check(lsrc.DataRows.Count == 1 && LoadedSource.DisplayRow(lsrc.DataRows[0]) == 4, "dernière ligne = 4 : une seule ligne lue");
    // Avec en-têtes en ligne 3 : libellés « lettre · en-tête », lecture par lettre, en-tête ou libellé
    var def2 = new SourceDefinition { Path = Path.Combine(examples, "paie-2026.xlsx"), Kind = SourceKind.Excel, Sheet = "Salariés", HeaderRow = 3 };
    var src2 = LoadedSource.Load(def2);
    var r = src2.DataRows[0];
    Check(src2.Columns[0] == "A · Matricule" && src2.Value(r, "A") == "1001" && src2.Value(r, "Matricule") == "1001" && src2.Value(r, "A · Matricule") == "1001",
          "colonne A trouvée par lettre, par en-tête et par libellé");
    // Fiche complète avec des colonnes données par lettre, à partir de la ligne 4
    var p = AutoMapper.NewProfile(cat);
    p.Sources.Add(def2);
    foreach (var res in p.Resources) res.SourceId = def2.Id;
    p.Resources[0].Field("e").Mode = MappingMode.Constant; p.Resources[0].Field("e").Value = "paie@exemple.be";
    p.Resources[1].Field("n.fr").Mode = MappingMode.Constant; p.Resources[1].Field("n.fr").Value = "Exemple SRL";
    var lpers = p.Resources[2];
    void L(TargetMapping m, string z, string letter, TransformKind t = TransformKind.None) { var f = m.Field(z); f.Mode = MappingMode.Column; f.Column = letter; f.Transform = t; }
    lpers.Field("k").Value = "PERS-{A}";
    L(lpers, "i.ssin", "C"); L(lpers, "ln", "B", TransformKind.FirstWord); L(lpers, "fn", "B", TransformKind.AfterFirstWord);
    var f10 = cat.Fiches.First(f => f.Title == "281.10");
    var fiche2 = new FicheMapping { S = f10.S, SourceId = def2.Id };
    AutoMapper.InitFiche(fiche2, f10, p.Resources, cat);
    fiche2.Field("k").Value = "F-{A*}";                                    // modèle avec cellule de la ligne en cours
    L(fiche2, "2060", "I");
    fiche2.Field("2086").Mode = MappingMode.Cell; fiche2.Field("2086").Value = "J*";  // syntaxe C* : J4, J5…
    p.Fiches.Add(fiche2);
    var gen = new Generator(p, cat, new Dictionary<Guid, LoadedSource> { [def2.Id] = src2 }).Generate();
    foreach (var l in gen.Lines.Where(l => l.Kind == LineKind.Fiche || l.Kind == LineKind.Person)) Console.WriteLine($"    {l.Origin}: {l.Compact}");
    Check(gen.Lines.Any(l => l.Compact.Contains("\"k\":\"F-1001\"") && l.Compact.Contains("\"2060\":42850")) &&
          gen.Lines.Any(l => l.Compact.Contains("\"k\":\"PERS-1002\"") && l.Compact.Contains("\"ssin\":\"90051512323\"")),
          "fiches et bénéficiaires construits ligne par ligne depuis les colonnes A, B, C, I et la cellule J*");
    Check(gen.Lines.Any(l => l.Compact.Contains("\"k\":\"F-1001\"") && l.Compact.Contains("\"2086\":540")), "J* lu sur la bonne ligne (J4 = 540)");
    // C* sur une ressource fixe : message clair
    p.Resources[1].Field("n.fr").Mode = MappingMode.Cell; p.Resources[1].Field("n.fr").Value = "B*";
    var gen2 = new Generator(p, cat, new Dictionary<Guid, LoadedSource> { [def2.Id] = src2 }).Generate();
    var debtorLine = gen2.Lines.First(l => l.Kind == LineKind.Organisation);
    Check(!debtorLine.Errors.Any(e => e.Contains("row")) && debtorLine.Json["n"]?["fr"]?.ToString() == src2.Value(src2.DataRows[0], "B"),
          "B* sur une ressource fixe : 1re ligne de données → " + debtorLine.Json["n"]?["fr"]);
    // C* vers une autre feuille, même numéro de ligne
    var ctx = new RowContext(src2, src2.DataRows[0], 1);
    var probe = new Generator(p, cat, new Dictionary<Guid, LoadedSource> { [def2.Id] = src2 });
    var other = probe.EvaluateRaw(new FieldMapping { Mode = MappingMode.Cell, Value = "Paramètres!B*" }, ctx, out var e1);
    {
        var emptyCol = src2.Columns.FirstOrDefault(c => string.IsNullOrWhiteSpace(src2.Value(src2.DataRows[0], c)));
        var fullCol = src2.Columns.First(c => !string.IsNullOrWhiteSpace(src2.Value(src2.DataRows[0], c)));
        var t1 = emptyCol is null ? null : probe.EvaluateRaw(new FieldMapping { Mode = MappingMode.Template, Value = "BE{" + emptyCol + "}" }, ctx, out _);
        var t2 = probe.EvaluateRaw(new FieldMapping { Mode = MappingMode.Template, Value = "BE{" + fullCol + "}" }, ctx, out _);
        Check(emptyCol is not null && t1 is null && t2 == "BE" + src2.Value(src2.DataRows[0], fullCol), $"modèle BE{{…}} : colonne vide → rien (pas « BE ») ; remplie → {t2}");
    }
    Check(other == "paie@exemple-srl.be" && e1 is null, "Paramètres!B* sur la ligne 4 → Paramètres!B4 = " + other);
}

// ===== Codes pays =====
Console.WriteLine("\n== Codes pays ==");
{
    var t = CountryTable.Current;
    Check(CountryTable.Reference.Count > 200 && t.Mappings.Count > 500, $"liste de référence : {CountryTable.Reference.Count} pays, {t.Mappings.Count} correspondances par défaut");
    var probes = new[] { ("Belgique", "150"), ("belgie", "150"), ("BE", "150"), ("Pays-Bas", "129"), ("Nederland", "129"), ("NL", "129"), ("Marokko", "354"),
                         ("MAROC", "354"), ("Allemagne", "103"), ("Deutschland", "103"), ("Royaume-Uni", "112"), ("UK", "112"), ("Luxembourg", "113"), ("150", "150") };
    var badProbes = probes.Where(p => t.Lookup(p.Item1) != p.Item2).Select(p => $"{p.Item1}→{t.Lookup(p.Item1) ?? "?"}").ToList();
    Check(badProbes.Count == 0, "recherches : " + (badProbes.Count == 0 ? string.Join(", ", probes.Select(p => $"{p.Item1}→{p.Item2}")) : "ERREURS " + string.Join(", ", badProbes)));
    // Convertisseur intelligent : valeurs absentes de la table
    var smart = new[] {
        ("Belgium", "150"), ("BEL", "150"), ("Kingdom of Belgium", "150"), ("Royaume de Belgique", "150"), ("Belgique (Royaume de)", "150"),
        ("Bruxelles, Belgique", "150"), ("Belgiun", "150"), ("Nederlnd", "129"), ("Germany", "103"), ("DEU", "103"), ("Morocco", "354"),
        ("Republic of Poland", "122"), ("Grand-Duché de Luxembourg", "113"), ("Federal Republic of Germany", "103"), ("United States", "402"),
        ("Côte d'Ivoire", "309"), ("Cote d Ivoire", "309"), ("Ivory Coast", "309"), ("Irlannde", "116"), ("Austria", "105"), ("Australia", "611") };
    var smartBad = smart.Where(p => t.Lookup(p.Item1) != p.Item2).Select(p => $"{p.Item1}→{t.Lookup(p.Item1) ?? "?"}").ToList();
    foreach (var p in smart) Console.WriteLine($"    {p.Item1,-28} → {t.Lookup(p.Item1) ?? "?",-4} ({t.Resolve(p.Item1)?.Kind})");
    Check(smartBad.Count == 0, "convertisseur intelligent : " + (smartBad.Count == 0 ? "tous reconnus" : "à revoir : " + string.Join(", ", smartBad)));
    Check(t.Lookup("Atlantide") is null && t.Lookup("XYZ") is null && t.Lookup("Bruxelles") is null && t.Lookup("N/A") is null, "valeurs sans pays : non reconnues (pas de faux positif)");
    Check(t.Resolve("Belgiun")!.IsApproximate && !t.Resolve("Belgium")!.IsApproximate, "faute de frappe signalée comme approximative, nom exact non");
    var addrL = vm.Catalog!.Resources.First(r => r.Kind == LineKind.Person).Fields.First(f => f.Path == "a.l");
    var yn = vm.Catalog!.Fiches.SelectMany(fi => fi.Fields).First(f => f.Choices.Count == 2 && f.Choices.Any(c => c.Value == "0") && f.Choices.Any(c => c.Value == "1"));
    Check(ValueConverter.Convert("Y", yn).Node?.ToString() == "1" && ValueConverter.Convert("n", yn).Node?.ToString() == "0" && ValueConverter.Convert("N", yn).Node?.ToString() == "0",
          $"zone {yn.Path} (0/1) : Y → 1, N → 0");
    Check(ValueConverter.Convert("", yn).Node?.ToString() == "0" && ValueConverter.Convert("", addrL).Node is null, "zone 0/1 vide → 0 ; autre zone vide → rien");
    {
        var g0 = vm.CreateGenerator()!; var ld0 = vm.Sources.First(s0 => s0.Loaded != null).Loaded!; var ctx0 = new RowContext(ld0, ld0.DataRows[0], 1);
        var e01 = g0.Evaluate(new FieldMapping { Mode = MappingMode.Cell, Value = "Z999" }, yn, ctx0);
        var eAd = g0.Evaluate(new FieldMapping { Mode = MappingMode.Cell, Value = "Z999" }, addrL, ctx0);
        Check(e01.Node?.ToString() == "0" && e01.Error is null && eAd.Node is null, $"cellule vide reliée à une zone 0/1 → 0 dans l'aperçu ({e01.Node?.ToString() ?? e01.Error ?? "rien"})");
    }
    var yn2 = vm.Catalog!.Fiches.SelectMany(fi => fi.Fields).FirstOrDefault(f => f.Type is "integer" or "number" && f.Minimum == 0 && f.Maximum == 1);
    Check(yn2 is null || (ValueConverter.Convert("Y", yn2).Node?.ToString() == "1" && ValueConverter.Convert("N", yn2).Node?.ToString() == "0"),
          $"zone numérique 0/1 {yn2?.Path} : Y → 1, N → 0");
    {
        var cbeF = vm.Catalog!.Find("urn:r:d:o:1")?.Fields.FirstOrDefault(f => f.Code == "cbein") ?? vm.Catalog!.Fiches.SelectMany(fi => fi.Fields).First(f => f.Code == "cbein");
        var forms = new[] { "BE0403123486", "BE 0403.123.486", "be403123486", "0403.123.486", "403123486" };
        var outs = forms.Select(x => ValueConverter.Convert(x, cbeF)).ToList();
        Check(outs.All(o => o.Error is null && o.Node?.ToString() == "0403123486"), "BCE / TVA : " + string.Join(", ", forms.Zip(outs, (x, o) => $"{x} → {o.Node?.ToString() ?? o.Error}")));
    }
    var (okNode, _) = ValueConverter.Convert("Pays-Bas", addrL);
    var (_, unkErr) = ValueConverter.Convert("Atlantide", addrL);
    Check(okNode?.ToString() == "129" && unkErr!.Contains("Country codes"), $"conversion a.l : Pays-Bas → {okNode} ; Atlantide → {unkErr}");
    var code2092 = vm.Catalog!.Fiches.First(f => f.Title == "281.10").Fields.First(f => f.Path == "4020[].2092");
    Check(!ValueConverter.IsCountryField(code2092), "zone 2092 (même format) non traitée comme un pays");

    // Détection depuis la source : un bénéficiaire dont le pays n'est pas reconnu
    vm.WhenIdle().Wait(); // chargements de sources terminés (pas de fil d'interface dans les tests)
    vm.SelectedFormat = vm.Catalog.Fiches.First(f => f.Title == "281.10");
    var persRes = vm.Resources.First(r => r.Model is ResourceMapping { Scope: ResourceScope.PerRow });
    var al = persRes.Model.Field("a.l"); var (oldMode, oldVal) = (al.Mode, al.Value);
    al.Mode = MappingMode.Constant; al.Value = "Atlantide";
    vm.Countries.IsOpen = true;
    vm.Countries.DetectCommand.Execute(null); vm.WhenIdle().Wait();
    var row = vm.Countries.Rows.First();
    Check(row.Value == "Atlantide" && row.IsMissing, $"détection : « {row.Value} » ajoutée en tête, sans pays ({vm.Countries.Summary})");
    row.Filter = "pays-b";
    Check(row.Options.Any(c => c.Code == "129"), "liste filtrable des pays : « pays-b » → " + string.Join(", ", row.Options.Select(c => c.Display)));
    vm.Countries.TryValue = "Kingdom of the Netherlands";
    Check(vm.Countries.TryResult.Contains("129"), "zone Try : " + vm.Countries.TryResult);
    row.Code = "129";
    Check(CountryTable.Current.Lookup("atlantide") == "129" && !row.IsMissing, "pays choisi : Atlantide → 129 immédiatement pris en compte");
    vm.Countries.IsOpen = false;
    Check(CountryTable.Load().Lookup("Atlantide") == "129", "correspondance enregistrée dans countries.json");
    vm.Countries.Search = "atlant";
    Check(vm.Countries.Rows.Count == 1, "recherche dans la table");
    vm.Countries.DeleteCommand.Execute(vm.Countries.Rows[0]);
    vm.Countries.Search = "";
    Check(CountryTable.Current.Lookup("Atlantide") is null, "suppression d'une correspondance");
    // Détection : valeur approximative proposée avec son pays, à confirmer
    al.Value = "Belgiun";
    vm.Countries.DetectCommand.Execute(null); vm.WhenIdle().Wait();
    var sug = vm.Countries.Rows.First();
    Check(sug.Value == "Belgiun" && sug.Code == "150" && sug.HasNote, $"détection : « Belgiun » proposée avec 150 — {sug.Note}");
    sug.ConfirmCommand.Execute(null);
    Check(!sug.HasNote && CountryTable.Current.Resolve("Belgiun")!.Kind == CountryMatchKind.Table, "suggestion confirmée : entre dans la table");
    vm.Countries.DeleteCommand.Execute(sug);
    al.Mode = oldMode; al.Value = oldVal;
}

// ===== Validation de fichiers .jsonl existants =====
Console.WriteLine("\n== Validation de fichiers ==");
{
    var ok = Generator.ValidateFile(Path.Combine(examples, "belcotax-2026-multi-clients.jsonl"), vm.Catalog!);
    Console.WriteLine($"  multi-clients : {ok.Verdict}");
    Check(!ok.HasStructuralErrors && ok.FicheCount == 8, "fichier multi-clients valide (3 clients, 8 fiches)");
    var badFile = Path.Combine(outDir, "erreurs.jsonl");
    File.WriteAllLines(badFile, new[]
    {
        File.ReadLines(Path.Combine(examples, "belcotax-2026-multi-clients.jsonl")).First(),
        "{\"$s\":\"urn:f:d:2026:10:2\",\"k\":\"X\",\"d\":\"INCONNU\",\"b\":\"CONT-FIDU\",\"c\":\"CONT-FIDU\",\"2060\":-5}",
        "{pas du json",
        "{\"$s\":\"urn:f:d:2025:10:2\",\"k\":\"Y\"}"
    });
    var ko = Generator.ValidateFile(badFile, vm.Catalog!);
    foreach (var l in ko.Lines) Console.WriteLine($"  {l.Index}. {string.Join(" | ", l.Errors.Concat(l.Warnings))}");
    Check(ko.Lines[1].Errors.Any(e => e.Contains("minimum")) && ko.Lines[1].Errors.Any(e => e.Contains("contact")), "montant négatif et bénéficiaire = contact détectés");
    Check(ko.Lines[2].HasErrors && ko.Lines[3].HasErrors, "JSON cassé et type de fiche inconnu détectés");
}
// ===== Préférences : formats d'attestation =====
Console.WriteLine("\n== Préférences ==");
{
    vm.IsPreferencesOpen = true;
    Check(vm.Formats.Count == vm.Catalog!.Fiches.Count && vm.FormatsSummary.StartsWith("2 of"), $"{vm.Formats.Count} formats listés : {vm.FormatsSummary}");
    Check(vm.Formats.Where(f => f.IsConfigured).Select(f => f.Title).OrderBy(t => t).SequenceEqual(new[] { "281.10", "281.50" }), "281.10 et 281.50 marqués « configuré »");
    vm.FormatSearch = "281.10"; vm.Formats.Single().IsVisible = false; vm.FormatSearch = "";
    vm.IsPreferencesOpen = false;
    Check(vm.FormatOptions.Select(f => f.Title).SequenceEqual(new[] { "281.50", "281.10" }), "281.10 décoché mais ouvert : reste dans la liste tant qu'il est sélectionné");
    vm.WhenIdle().Wait(); // chargements de sources terminés (pas de fil d'interface dans les tests)
    vm.SelectedFormat = vm.FormatOptions.First(f => f.Title == "281.50");
    Check(vm.FormatOptions.Select(f => f.Title).SequenceEqual(new[] { "281.50" }), "après changement : seul 281.50 est proposé : " + string.Join(", ", vm.FormatOptions.Select(f => f.Title)) + " / format=" + vm.SelectedFormat?.Title);
    dlg.ConfirmAnswer = true;
    vm.ResetFormatCommand.Execute(null);
    Check(vm.Sources.Count == 0 && vm.SelectedTab == 0, "réinitialiser : configuration 281.50 repartie de zéro");
    var vm3 = new MainViewModel(dlg); vm3.Start();
    Check(vm3.FormatsSummary.StartsWith("1 of") && vm3.SelectedFormat?.Title == "281.50", "préférences et dernier format mémorisés : " + vm3.FormatsSummary);
    Check(vm.AllFormatsChecked == null, "case d'en-tête : état intermédiaire (1 format coché sur 36)");
    vm.FormatSearch = "281.1";
    vm.AllFormatsChecked = true;
    vm.FormatSearch = "";
    Check(vm.Formats.Where(f => f.IsVisible).All(f => f.Title.StartsWith("281.1") || f.Title == "281.50"), "case d'en-tête avec recherche : seuls les formats affichés sont cochés");
    vm.AllFormatsChecked = true;
    Check(vm.Formats.All(f => f.IsVisible) && vm.AllFormatsChecked == true && vm.FormatOptions.Count() == vm.Catalog.Fiches.Count, "case d'en-tête cochée : 36 formats proposés");
    vm.AllFormatsChecked = false;
    Check(vm.Formats.All(f => !f.IsVisible) && vm.AllFormatsChecked == false, "case d'en-tête décochée : aucun format");
}
// ===== Année de revenus =====
Console.WriteLine("\n== Année de revenus ==");
{
    var y2027 = "/tmp/schemas-2027-test.zip";
    if (File.Exists(y2027))
    {
        Check(vm.YearOptions.SequenceEqual(new[] { 2026 }) && vm.SelectedYear == 2026 && vm.YearText == "2026", "un seul zip : année 2026");
        vm.WhenIdle().Wait(); // chargements de sources terminés (pas de fil d'interface dans les tests)
        vm.YearText = "20";
        vm.WhenIdle().Wait(); // chargements de sources terminés (pas de fil d'interface dans les tests)
        Check(vm.SelectedYear == 2026 && vm.HasYearError, "saisie partielle « 20 » : année inchangée — " + vm.YearError);
        vm.WhenIdle().Wait(); // chargements de sources terminés (pas de fil d'interface dans les tests)
        vm.YearText = "2027";
        vm.WhenIdle().Wait(); // chargements de sources terminés (pas de fil d'interface dans les tests)
        Check(vm.SelectedYear == 2026 && vm.YearError!.Contains("No SPF schemas for income year 2027"), "2027 sans zip : refusé — " + vm.YearError);
        vm.WhenIdle().Wait(); // chargements de sources terminés (pas de fil d'interface dans les tests)
        vm.YearText = "2026";
        vm.WhenIdle().Wait(); // chargements de sources terminés (pas de fil d'interface dans les tests)
        Check(vm.SelectedYear == 2026 && !vm.HasYearError, "2026 retapé : message effacé");
        vm.LoadSchemas(new[] { zip, y2027 }, quiet: false);
        Check(vm.YearOptions.SequenceEqual(new[] { 2027, 2026 }) && vm.SelectedYear == 2026, $"deux zips : années {string.Join(", ", vm.YearOptions)}, sélection conservée ({vm.SelectedYear}) — {vm.SchemasLabel}");
        vm.IsPreferencesOpen = true; vm.CheckAllFormatsCommand.Execute(null); vm.IsPreferencesOpen = false;
        Check(vm.Formats.Count == 36, "préférences : 36 types (un par numéro de fiche, pas un par année)");
        vm.WhenIdle().Wait(); // chargements de sources terminés (pas de fil d'interface dans les tests)
        vm.SelectedFormat = vm.FormatOptions.First(f => f.Title == "281.10");
        var before = vm.GenerateAsync().Result!;
        var srcCount = vm.Sources.Count;
        Check(before.Lines.Where(l => l.Kind == LineKind.Fiche).All(l => l.Json["$s"]!.ToString() == "urn:f:d:2026:10:2"), "2026 : fiches en urn:f:d:2026:10:2");
        vm.WhenIdle().Wait(); // chargements de sources terminés (pas de fil d'interface dans les tests)
        vm.YearText = "2027"; // saisie dans la zone de texte
        var after = vm.GenerateAsync().Result!;
        Check(vm.SelectedFormat?.S == "urn:f:d:2027:10:2" && vm.Sources.Count == srcCount && vm.SelectedFiche!.Model.Fields.Count(f => f.Value.IsUsed) > 5,
              "passage en 2027 : même configuration (source, mapping), type urn:f:d:2027:10:2");
        Check(after.Lines.Where(l => l.Kind == LineKind.Fiche).All(l => l.Json["$s"]!.ToString() == "urn:f:d:2027:10:2") && after.FicheCount == before.FicheCount,
              $"2027 : {after.FicheCount} fiches générées en urn:f:d:2027:10:2");
        Check(!vm.FormatOptions.Any(f => f.Title == "281.50") && vm.FormatOptions.All(f => f.Year == 2027), "liste Attestation 2027 : sans la 281.50 (absente de ce zip)");
        // {#year} = année de revenus dans les modèles de clé
        var keyField = vm.SelectedFiche!.Model.Field("k"); var oldKey = keyField.Value;
        keyField.Mode = MappingMode.Template; keyField.Value = "F-{#year}-{#row}";
        Check(vm.GenerateAsync().Result!.Lines.First(l => l.Kind == LineKind.Fiche).Key!.StartsWith("F-2027-"), "{#year} = 2027 dans la clé");
        keyField.Value = oldKey;
        // Type absent de l'année choisie
        vm.WhenIdle().Wait(); // chargements de sources terminés (pas de fil d'interface dans les tests)
        vm.SelectedYear = 2026;
        vm.WhenIdle().Wait(); // chargements de sources terminés (pas de fil d'interface dans les tests)
        vm.SelectedFormat = vm.FormatOptions.First(f => f.Title == "281.50");
        vm.WhenIdle().Wait(); // chargements de sources terminés (pas de fil d'interface dans les tests)
        vm.SelectedYear = 2027;
        Check(vm.SelectedFormat is null && vm.Status.Contains("does not exist"), "281.50 en 2027 : " + vm.Status);
        vm.WhenIdle().Wait(); // chargements de sources terminés (pas de fil d'interface dans les tests)
        vm.SelectedYear = 2026;
        var vmY = new MainViewModel(dlg); vmY.Start();
        Check(vmY.YearOptions.Count == 2 && vmY.SelectedYear == 2026, "redémarrage : les deux zips et l'année 2026 sont rechargés");
        // Nouvelle fiche : la clé par défaut contient l'année
        var f10 = vm.Catalog!.Fiches.First(f => f.Title == "281.10" && f.Year == 2026);
        var fm = new FicheMapping { S = f10.S };
        AutoMapper.InitFiche(fm, f10, vm.Profile.Resources, vm.Catalog);
        Check(fm.Fields["k"].Value == "F28110-{#year}-{#row}", "clé par défaut d'une nouvelle fiche : " + fm.Fields["k"].Value);
        vm.LoadSchemas(zip, quiet: false);
    }
    else Console.WriteLine("  (zip 2027 de test absent : section ignorée)");
}

// ===== Découpage de l'export =====
Console.WriteLine("\n== Découpage de l'export ==");
{
    var multi = Generator.ValidateFile(Path.Combine(examples, "belcotax-2026-multi-clients.jsonl"), vm.Catalog!);
    string Desc(List<(string Suffix, List<GeneratedLine> Lines)> parts) => string.Join(" | ", parts.Select(p => $"{(p.Suffix == "" ? "(un fichier)" : p.Suffix)}: {p.Lines.Count(l => l.Kind != LineKind.Fiche)} res. + {p.Lines.Count(l => l.Kind == LineKind.Fiche)} fiches"));
    var p0 = multi.Split(false, null);
    Check(p0.Count == 1 && p0[0].Lines.Count == multi.Lines.Count, "sans option : " + Desc(p0));
    var p1 = multi.Split(true, null);
    Check(p1.Count == 2 && p1[0].Lines.All(l => l.Kind != LineKind.Fiche) && p1[1].Lines.All(l => l.Kind == LineKind.Fiche), "ressources séparées : " + Desc(p1));
    var p2 = multi.Split(false, 3);
    Check(p2.Count == 3 && p2.Sum(p => p.Lines.Count(l => l.Kind == LineKind.Fiche)) == 8, "3 fiches max : " + Desc(p2));
    var p3 = multi.Split(true, 3);
    Check(p3.Count == 4 && p3[0].Suffix == "-1-resources", "séparées + 3 max : " + Desc(p3));
    // Chaque partie (sans séparation) doit être complète : aucune référence manquante
    var outBase = Path.Combine(outDir, "envoi.jsonl");
    var files = multi.Save(outBase, false, 3);
    Check(files.Count == 3 && files.All(File.Exists) && Path.GetFileName(files[0]) == "envoi-part1.jsonl", "fichiers : " + string.Join(", ", files.Select(Path.GetFileName)));
    var incomplete = files.Select(f => Generator.ValidateFile(f, vm.Catalog!)).Where(r => r.HasStructuralErrors || r.Lines.Any(l => l.Warnings.Any(w => w.Contains("not in this file")))).Count();
    Check(incomplete == 0, "chaque partie est valide et complète (débiteur, contact et bénéficiaires présents)");
    var sep = multi.Save(Path.Combine(outDir, "sep.jsonl"), true, null);
    Check(sep.Select(Path.GetFileName).SequenceEqual(new[] { "sep-1-resources.jsonl", "sep-2-fiches.jsonl" }), "noms avec séparation : " + string.Join(", ", sep.Select(Path.GetFileName)));
    Check(!File.ReadAllBytes(files[0]).Take(3).SequenceEqual(new byte[] { 0xEF, 0xBB, 0xBF }), "UTF-8 sans BOM");
}

// ===== Une personne = un individu =====
Console.WriteLine("\n== Personne = un seul individu ==");
{
    JsonObject P(string fn, string ln) => new() { ["fn"] = new JsonArray(fn.Split('|').Select(x => (JsonNode)JsonValue.Create(x)!).ToArray()), ["ln"] = new JsonArray(ln.Split('|').Select(x => (JsonNode)JsonValue.Create(x)!).ToArray()) };
    Check(Generator.TwoPeopleWarning(P("Jean & Marie", "Dupont")) != null, "« Jean & Marie » signalé");
    Check(Generator.TwoPeopleWarning(P("Jan", "Peeters en Janssens")) != null, "« Peeters en Janssens » signalé");
    Check(Generator.TwoPeopleWarning(P("Luc", "Dubois / Martin")) != null, "« Dubois / Martin » signalé");
    Check(Generator.TwoPeopleWarning(P("Jean|Marie", "García|López")) is null && Generator.TwoPeopleWarning(P("Anne", "Van den Berg")) is null
          && Generator.TwoPeopleWarning(P("Jean-Marie", "De Smet")) is null, "noms composés normaux non signalés (Jean Marie García López, Van den Berg, De Smet)");
    var couple = Path.Combine(outDir, "couple.jsonl");
    File.WriteAllText(couple, "{\"$s\":\"urn:r:d:p:1\",\"k\":\"P1\",\"fn\":[\"Jean & Marie\"],\"ln\":[\"Dupont\"]}\n");
    var cr = Generator.ValidateFile(couple, vm.Catalog!);
    Check(cr.Lines[0].Warnings.Any(w => w.Contains("two people")), "avertissement à la validation : " + cr.Lines[0].Warnings.FirstOrDefault());
}
Console.WriteLine("\n== Progression et annulation (traitements en arrière-plan) ==");
MainViewModel.BackgroundWork = true;
{
    // Gros CSV : progression régulière, croissante, jusqu'à 100 %
    var big = Path.Combine(outDir, "big.csv");
    File.WriteAllLines(big, new[] { "Matricule;Nom;Brut" }.Concat(Enumerable.Range(1, 20000).Select(i => $"{i};Nom {i};{i * 10},50")));
    var seen = new SyncProgress();
    var bigSrc = LoadedSource.Load(new SourceDefinition { Path = big, Kind = SourceKind.Csv, HeaderRow = 1 }, new ProgressReporter(seen));
    Check(bigSrc.DataRows.Count == 20000, "gros CSV lu : 20 000 lignes");
    Check(seen.Items.Count is > 20 and < 1000 && seen.Items.Zip(seen.Items.Skip(1)).All(x => x.Second.Fraction >= x.First.Fraction - 1e-9)
          && seen.Items[^1].Fraction > 0.99, $"progression du CSV : {seen.Items.Count} remontées, croissante, finit à {seen.Items[^1].Fraction:P0}");

    // Excel : étapes successives
    var xl = new SyncProgress();
    LoadedSource.Load(new SourceDefinition { Path = Path.Combine(examples, "paie-2026.xlsx"), Kind = SourceKind.Excel, Sheet = "Salariés", HeaderRow = 3 }, new ProgressReporter(xl));
    var steps = xl.Items.Select(i => i.Step).Distinct().ToList();
    Check(steps.Any(st => st!.StartsWith("Reading sheet")) && steps.Any(st => st!.StartsWith("Reading the cells")) && xl.Items[^1].Fraction > 0.99
          && xl.Items.Zip(xl.Items.Skip(1)).All(x => x.Second.Fraction >= x.First.Fraction - 1e-9),
          "progression Excel par étapes : " + string.Join(" → ", steps));

    // Annulation pendant la lecture
    using (var cts = new CancellationTokenSource())
    {
        var stopper = new SyncProgress(p => { if (p.Fraction > 0.3) cts.Cancel(); });
        var cancelled = false;
        try { LoadedSource.Load(new SourceDefinition { Path = big, Kind = SourceKind.Csv, HeaderRow = 1 }, new ProgressReporter(stopper, cts.Token)); }
        catch (OperationCanceledException) { cancelled = true; }
        Check(cancelled && stopper.Items[^1].Fraction < 0.5, $"lecture annulée vers {stopper.Items[^1].Fraction:P0}");
    }

    // Génération annulée
    using (var cts = new CancellationTokenSource())
    {
        cts.Cancel();
        var thrown = false;
        try { vm.CreateGenerator()!.Generate(new ProgressReporter(null, cts.Token)); } catch (OperationCanceledException) { thrown = true; }
        Check(thrown, "génération annulée");
    }

    // Export annulé : aucun fichier partiel ne reste
    var multi = Generator.ValidateFile(Path.Combine(examples, "belcotax-2026-multi-clients.jsonl"), vm.Catalog!);
    var target = Path.Combine(outDir, "cancel", "envoi.jsonl");
    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
    using (var cts = new CancellationTokenSource())
    {
        var stopper = new SyncProgress(p => { if (p.Fraction > 0.5) cts.Cancel(); });
        var thrown = false;
        try { multi.Save(target, true, 1, new ProgressReporter(stopper, cts.Token)); } catch (OperationCanceledException) { thrown = true; }
        Check(thrown && Directory.GetFiles(Path.GetDirectoryName(target)!).Length == 0, "export annulé : aucun fichier partiel laissé");
    }
    var full = new SyncProgress();
    var written = multi.Save(target, true, 1, new ProgressReporter(full));
    Check(written.Count > 1 && full.Items[^1].Fraction > 0.99 && written.All(File.Exists), $"export complet avec progression : {written.Count} fichiers");

    // Écran : indicateur occupé, pourcentage, bouton Annuler
    var run = vm.RunBusyAsync<string>("Long job", p => { p.Phase("Working", 0, 1, 100_000); for (var i = 0; ; i++) { Thread.Sleep(1); p.Tick(i * 200); } });
    Thread.Sleep(300);
    Check(vm.IsBusy && !vm.IsIdle && vm.BusyTitle == "Long job" && vm.BusyStep == "Working" && vm.BusyPercent > 0 && vm.CancelCommand.CanExecute(null)
          && !vm.GenerateCommand.CanExecute(null) && !vm.ExportCommand.CanExecute(null),
          $"occupé : « {vm.BusyTitle} — {vm.BusyStep} » {vm.BusyPercentLabel}, Annuler actif, Generate/Export désactivés");
    vm.CancelCommand.Execute(null);
    Check(run.Result is null && !vm.IsBusy && vm.Status.Contains("cancelled") && vm.IsIdle && !vm.CancelCommand.CanExecute(null),
          $"annulé : « {vm.Status} », écran de nouveau disponible");

    // Chargement de source : non bloquant (barre d'état), la génération / l'export restent bloquants
    var bg = vm.RunBusyAsync<string>("Loading big.csv", p => { Thread.Sleep(300); return "ok"; }, modal: false);
    Thread.Sleep(100);
    Check(vm.IsBackgroundBusy && !vm.IsModalBusy && vm.BusyTitle == "Loading big.csv", "chargement d'une source : progression dans la barre d'état, écran utilisable");
    bg.Wait();
    Check(!vm.IsBackgroundBusy && !vm.IsBusy, "fin du chargement");
    // Traitements à la file : le second attend la fin du premier
    var order = new List<int>();
    var t1 = vm.RunBusyAsync<string>("A", _ => { Thread.Sleep(150); lock (order) order.Add(1); return "a"; });
    var t2 = vm.RunBusyAsync<string>("B", _ => { lock (order) order.Add(2); return "b"; });
    Task.WaitAll(t1, t2);
    Check(order.SequenceEqual(new[] { 1, 2 }) && t1.Result == "a" && t2.Result == "b", "deux traitements : exécutés l'un après l'autre");
}
MainViewModel.BackgroundWork = false;

Console.WriteLine("\n== Source Excel : la feuille choisie reste sélectionnée au rechargement ==");
{
    var sdef = new SourceDefinition { Path = Path.Combine(examples, "paie-2026.xlsx"), Kind = SourceKind.Excel, HeaderRow = 3 };
    var sv = new SourceViewModel(sdef, dlg);
    Check(sv.Sheet == sv.Sheets[0], $"nouvelle source : première feuille par défaut ({sv.Sheet})");
    // Comme la liste déroulante WPF : null quand la liste se vide, premier élément quand elle se remplit
    sv.Sheets.CollectionChanged += (_, ev) =>
    {
        if (ev.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Reset) sv.Sheet = null;
        else if (ev.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Add && sv.Sheets.Count == 1) sv.Sheet = sv.Sheets[0];
    };
    var other = sv.Sheets.First(x => x != sv.Sheets[0]);
    sv.Sheet = other;
    Check(sv.Sheet == other && sdef.Sheet == other, $"feuille « {other} » choisie");
    sv.Reload();
    Check(sv.Sheet == other && sdef.Sheet == other && sv.Sheets.Count >= 2, $"Reload : « {sv.Sheet} » toujours sélectionnée");
    sv.HeaderRow = 1;
    Check(sv.Sheet == other, "changement de ligne d'en-têtes : feuille conservée");
}
Console.WriteLine("\n== Source ouverte dans Excel : lecture seule partagée ==");
{
    var opened = Path.Combine(outDir, "ouvert-dans-excel.xlsx");
    File.Copy(Path.Combine(examples, "paie-2026.xlsx"), opened, true);
    var before = File.ReadAllBytes(opened);
    // Comme Excel : fichier ouvert en lecture/écriture, les autres programmes peuvent seulement lire
    using (var excel = new FileStream(opened, FileMode.Open, FileAccess.ReadWrite, FileShare.Read))
    {
        var openedSrc = LoadedSource.Load(new SourceDefinition { Path = opened, Kind = SourceKind.Excel, Sheet = "Salariés", HeaderRow = 3 });
        Check(openedSrc.DataRows.Count > 0, $"classeur ouvert ailleurs : lu ({openedSrc.DataRows.Count} lignes)");
    }
    Check(File.ReadAllBytes(opened).SequenceEqual(before), "fichier source jamais modifié par l'application");
}

Console.WriteLine("\n== Dossier Data ==");
{
    Check(AppFolders.Data == dataDir && AppSettings.Folder == dataDir && File.Exists(Path.Combine(dataDir, "settings.json"))
          && Directory.Exists(Path.Combine(dataDir, "configs")) && File.Exists(Path.Combine(dataDir, "shared-resources.json")),
          "préférences, configurations et ressources partagées enregistrées dans Data");
    Check(CountryTable.FilePath == Path.Combine(dataDir, "countries.json"), "codes pays dans Data");
    vm.OpenDataFolderCommand.Execute(null);
    Check(dlg.OpenedFolder == dataDir && vm.DataFolderInfo.StartsWith(dataDir), "« Open folder » ouvre le dossier Data");

    // Chemins relatifs : le dossier de l'application peut être déplacé
    Check(AppFolders.ToStored(Path.Combine(dataDir, "x.zip")) == "x.zip" && AppFolders.FromStored("x.zip") == Path.Combine(dataDir, "x.zip")
          && AppFolders.ToStored(zip) == zip, "chemins dans Data enregistrés en relatif, les autres en absolu");

    // Migration depuis l'ancien emplacement (%AppData%\BelcotaxStudio)
    var legacy = Path.Combine(outDir, "legacy");
    Directory.CreateDirectory(Path.Combine(legacy, "configs"));
    File.WriteAllText(Path.Combine(legacy, "settings.json"), "{}");
    File.WriteAllText(Path.Combine(legacy, "configs", "281.10.json"), "{}");
    var newData = Path.Combine(outDir, "newdata");
    Check(AppFolders.Migrate(legacy, newData) && File.Exists(Path.Combine(newData, "settings.json")) && File.Exists(Path.Combine(newData, "configs", "281.10.json"))
          && File.Exists(Path.Combine(legacy, "settings.json")), "migration : anciens fichiers copiés dans Data (l'ancien dossier reste intact)");
    Check(!AppFolders.Migrate(legacy, newData), "migration faite une seule fois");

    // Zip choisi ailleurs : copié dans Data et lu depuis là ; chemin enregistré en relatif
    var outside = Path.Combine(outDir, "elsewhere", "schemas-spf.zip");
    Directory.CreateDirectory(Path.GetDirectoryName(outside)!);
    File.Copy(zip, outside, true);
    dlg.NextOpen = outside;
    vm.LoadSchemasCommand.Execute(null);
    var inData = vm.SchemaFiles.Single();
    var settingsJson = File.ReadAllText(Path.Combine(dataDir, "settings.json"));
    Check(AppFolders.IsInData(inData) && settingsJson.Contains($"\"{Path.GetFileName(inData)}\"") && !settingsJson.Contains("elsewhere"),
          $"zip choisi ailleurs : chargé depuis Data ({Path.GetFileName(inData)}), enregistré en relatif");
    Check(Directory.GetFiles(dataDir, "*.zip").Count(z => File.ReadAllBytes(z).SequenceEqual(File.ReadAllBytes(outside))) == 1,
          "même contenu déjà présent dans Data : pas de deuxième copie");
    File.Delete(outside);

    // Redémarrage : le zip de Data est chargé (même si l'original a disparu), sans doublon
    var restarted = new MainViewModel(dlg);
    restarted.Start();
    Check(restarted.SchemaFiles.SequenceEqual(new[] { inData }) && restarted.HasCatalog, "redémarrage : schémas lus dans Data, une seule fois");

    // Une nouvelle année = déposer son zip dans Data
    var another = Path.Combine(dataDir, "annee-suivante.zip");
    File.Copy(zip, another, true);
    using (var z = System.IO.Compression.ZipFile.Open(another, System.IO.Compression.ZipArchiveMode.Update))
        using (var w = new StreamWriter(z.CreateEntry("lisez-moi.txt").Open())) w.Write("autre version"); // contenu différent
    var third = new MainViewModel(dlg);
    third.Start();
    Check(third.SchemaFiles.Count == 2 && third.SchemaFiles.Contains(another), "zip déposé dans Data : chargé au démarrage");

    // Retirer un zip : il reste dans Data mais n'est plus chargé (déjà connu)
    third.RemoveSchemasCommand.Execute(another);
    var fourth = new MainViewModel(dlg);
    fourth.Start();
    Check(File.Exists(another) && fourth.SchemaFiles.SequenceEqual(new[] { inData }), "zip retiré : gardé dans Data mais plus chargé au démarrage");

    // « Replace all » : les autres zips de Data ne reviennent pas
    dlg.NextOpen = another;
    fourth.LoadSchemasCommand.Execute(null);
    var fifth = new MainViewModel(dlg);
    fifth.Start();
    Check(fifth.SchemaFiles.SequenceEqual(new[] { another }), "« Replace all » respecté au redémarrage");
    fifth.LoadSchemas(inData, false);
}

Console.WriteLine("\n== En-têtes avec retours à la ligne ==");
{
    var csvNl = Path.Combine(outDir, "entetes-multilignes.csv");
    File.WriteAllText(csvNl, "Matricule;\"Montant\nbrut\";\"Nom  du\r\n client\"\n1;100;ACME\n", new System.Text.UTF8Encoding(false));
    var srcNl = LoadedSource.Load(new SourceDefinition { Path = csvNl, Kind = SourceKind.Csv, HeaderRow = 1 });
    Check(srcNl.Columns.SequenceEqual(new[] { "A · Matricule", "B · Montant brut", "C · Nom du client" }), "en-têtes sur une ligne : " + string.Join(" | ", srcNl.Columns));
    Check(srcNl.Value(srcNl.DataRows[0], "Montant\nbrut") == "100" && srcNl.Value(srcNl.DataRows[0], "B · Montant brut") == "100" && srcNl.Value(srcNl.DataRows[0], "Nom du client") == "ACME",
          "colonne retrouvée avec l'ancien nom (retour à la ligne), le nouveau libellé et l'en-tête");
}

Console.WriteLine("\n== Fenêtre : taille et position retenues ==");
{
    vm.SaveWindow(new WindowBounds(120, 80, 1280, 760, true));
    var reopened = new MainViewModel(dlg);
    Check(reopened.SavedWindow == new WindowBounds(120, 80, 1280, 760, true), $"rouverte avec {reopened.SavedWindow}");
}
Console.WriteLine("\nTous les tests sont passés.");

static void Check(bool ok, string what) { Console.WriteLine((ok ? "  ✓ " : "  ✗ ÉCHEC : ") + what); if (!ok) Environment.Exit(1); }

class FakeDialogs : IDialogService
{
    public string? NextOpen, NextSave, LastInfo; public bool ConfirmAnswer = true;
    public string? OpenFile(string t, string f) { var r = NextOpen; NextOpen = null; return r; }
    public string? SaveFile(string t, string f, string d) => NextSave;
    public void Error(string m) => Console.WriteLine("[ERREUR] " + m);
    public void Info(string m) => LastInfo = m;
    public bool Confirm(string m) { Console.WriteLine($"[CONFIRM → {ConfirmAnswer}] {m.Split('\n')[0]}"); return ConfirmAnswer; }
    public void CopyToClipboard(string t) { }
    public string? OpenedFolder;
    public void OpenFolder(string path) => OpenedFolder = path;
}

class SyncProgress : IProgress<WorkProgress>
{
    private readonly Action<WorkProgress>? _on;
    public List<WorkProgress> Items { get; } = new();
    public SyncProgress(Action<WorkProgress>? on = null) => _on = on;
    public void Report(WorkProgress value) { Items.Add(value); _on?.Invoke(value); }
}
