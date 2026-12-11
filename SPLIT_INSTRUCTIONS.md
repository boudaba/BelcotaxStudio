# Instructions : découper le code en fichiers

> **À l'attention de l'IA (ou du développeur) qui fait le découpage.**
> Le code de Belcotax Studio a volontairement été regroupé dans très peu de fichiers, à la demande du propriétaire du projet.
> Il faut maintenant le répartir en fichiers de taille raisonnable, rangés de façon logique, **sans changer le comportement**.
> Il s'agit uniquement d'un **déplacement de code**. Ce n'est pas une réécriture.

---

## 1. Règles impératives

1. **Aucun changement de comportement.** Pas de correction de bug, pas de renommage de variable, pas d'« amélioration » au passage. Si vous voyez un problème, notez-le à la fin du travail, ne le corrigez pas.
2. **Ne renommez aucun membre public** (classes, propriétés, commandes, méthodes).
   - Le XAML se lie aux propriétés **par leur nom, sous forme de texte** (`{Binding ShareLabel}`). Un renommage ne provoque **aucune erreur de compilation**, mais l'écran cesse de fonctionner.
   - Les réglages et les configurations sont enregistrés en JSON **avec les noms des propriétés** : `AppSettings`, `Profile`, `FieldMapping`, `ResourceMapping`, `SharedResources`, `CountryMapping`. Un renommage rendrait illisibles les fichiers des utilisateurs, dans le dossier `Data` à côté du .exe (ou `%AppData%\BelcotaxStudio\`, voir `AppFolders`).
3. **Gardez l'espace de noms unique `Belcotax.Core`** pour tout le projet Core, et `Belcotax.Studio` pour le projet WPF. Les dossiers servent seulement à ranger les fichiers.
   - Ne créez pas de sous-espaces de noms (`Belcotax.Core.Schemas`…) : cela obligerait à toucher tous les `using` et tous les `xmlns` du XAML, et le Visual Studio de l'utilisateur proposera peut-être de les ajouter : refusez.
4. **Le projet Core ne doit jamais dépendre de WPF.** Il cible `net8.0` (pas `net8.0-windows`) et doit continuer à compiler et à se tester sous Linux. Rien de `System.Windows` ne doit y entrer.
5. **Aucune nouvelle dépendance NuGet.** Le projet n'en a volontairement aucune.
6. **Conservez tous les commentaires**, en français, à côté du code qu'ils expliquent. L'interface reste en anglais.
7. **Un fichier par type public** en règle générale. Les petits types très liés peuvent partager un fichier : un `enum` avec la classe qui l'utilise, un `record` de 1 à 3 lignes.
8. **Visez 100 à 400 lignes par fichier.** Au-delà de 500, découpez avec une classe `partial` (voir `MainViewModel`).
9. **Travaillez par étapes**, un commit par étape (section 5). Après **chaque** étape, compilez et lancez les tests.

---

## 2. Comment vérifier que rien n'est cassé

### Tests (Linux, macOS ou Windows)

```bash
dotnet build tests/Belcotax.Tests
dotnet tests/Belcotax.Tests/bin/Debug/net8.0/Belcotax.Tests.dll src/Belcotax.Studio/161-schemas-preproduction-bow.zip exemples
```

- La dernière ligne doit être **`Tous les tests sont passés.`** et le code de sortie doit valoir 0.
- Comptez les vérifications réussies : `… | grep -c "  ✓"`. Le nombre ne doit **jamais diminuer** par rapport à celui d'avant le découpage, qui était de **299** au moment d'écrire ces lignes.
- Les tests écrivent leurs réglages dans un dossier `Data` temporaire, créé à chaque exécution (variable d'environnement `BELCOTAX_DATA`, posée au début de `Program.cs`) : chaque lancement part d'un état vierge.
- Les lignes `✗` *sans* le mot `ÉCHEC` sont normales : ce sont des erreurs volontaires présentes dans les données d'exemple.

### Interface WPF (Windows uniquement)

Ouvrez `BelcotaxStudio.sln` dans Visual Studio, compilez puis lancez, et vérifiez au minimum :

- **Démarrage**
  - la fenêtre s'ouvre à sa taille précédente ;
  - le thème sombre est complet : boutons, listes déroulantes, grilles, barres de défilement, onglets.
- **Liste « Certificate »** : elle se filtre quand on tape dans la liste déroulante.
- **Onglet Source** :
  - ajout d'un CSV et d'un Excel ;
  - changement de feuille ;
  - Reload (la feuille choisie reste sélectionnée).
- **Onglet Resources** :
  - les boutons « + People / Organisation / Contact » ;
  - « From the shared library… » (fenêtre surgissante) ;
  - la corbeille ;
  - « 🔗 Share… ».
- **Onglet Mapping** :
  - modifier une zone : l'aperçu se met à jour ;
  - la colonne Regex ;
  - le redimensionnement des colonnes.
- **Onglet Preview & export** :
  - Generate, puis la barre de progression et Cancel sur un gros fichier ;
  - la case Anonymize ;
  - Export.
- **Fenêtres superposées** : ⚙ Preferences, 🌍 Country codes.
- **Fermeture** : fermer pendant un traitement, puis rouvrir.

---

## 3. Arborescence cible

### 3.1 `src/Belcotax.Core` (≈ 5 900 lignes aujourd'hui, en 4 fichiers)

```
src/Belcotax.Core/
├─ Infrastructure/
│  ├─ ObservableObject.cs            ← ObservableObject
│  ├─ RelayCommand.cs                ← RelayCommand
│  ├─ Option.cs                      ← Option<T>
│  ├─ IDialogService.cs              ← IDialogService
│  ├─ IBusyRunner.cs                 ← IBusyRunner
│  ├─ Progress.cs                    ← WorkProgress, ProgressReporter, ProgressStream (internal)
│  └─ NaturalComparer.cs             ← NaturalComparer
├─ Settings/
│  ├─ AppSettings.cs                 ← AppSettings, WindowBounds
│  └─ AppFolders.cs                  ← AppFolders (dossier Data, migration, chemins relatifs)
├─ Schemas/
│  ├─ SchemaStore.cs                 ← SchemaStore, ValidationError
│  ├─ SchemaValidator.cs             ← SchemaValidator
│  ├─ SchemaCatalog.cs               ← SchemaCatalog
│  ├─ TargetSchema.cs                ← TargetSchema, TargetField, Choice
│  └─ Bow2.cs                        ← Bow2, LineKind, Line, Link
├─ Sources/
│  ├─ CellGrid.cs                    ← CellGrid, CellAddress
│  ├─ CsvReader.cs                   ← CsvReader
│  ├─ XlsxWorkbook.cs                ← XlsxWorkbook
│  ├─ SourceDefinition.cs            ← SourceDefinition, SourceKind
│  └─ LoadedSource.cs                ← LoadedSource
├─ Mapping/
│  ├─ MappingEnums.cs                ← MappingMode, TransformKind, ResourceScope
│  ├─ FieldMapping.cs                ← FieldMapping
│  ├─ TargetMapping.cs               ← TargetMapping, ResourceMapping, FicheMapping
│  ├─ Profile.cs                     ← Profile
│  ├─ SharedResources.cs             ← SharedResources
│  ├─ ValueConverter.cs              ← ValueConverter
│  └─ AutoMapper.cs                  ← AutoMapper
├─ Generation/
│  ├─ GeneratedLine.cs               ← GeneratedLine
│  ├─ GenerationResult.cs            ← GenerationResult (Split, Save, ToJsonl, Verdict…)
│  ├─ RowContext.cs                  ← RowContext
│  ├─ Generator.cs                   ← Generator : constructeur, Generate, BuildLine, résolution des ressources
│  ├─ Generator.Evaluate.cs          ← Generator (partial) : EvaluateRaw, Evaluate, ReadCell, ApplyTemplate, ApplyRegex
│  ├─ Generator.Validation.cs        ← Generator (partial) : Validate, ValidateFile, TwoPeopleWarning
│  └─ Anonymizer.cs                  ← Anonymizer
├─ Countries/
│  ├─ Country.cs                     ← Country, CountryMatchKind, CountryMatch, CountryMapping
│  ├─ CountryTable.cs                ← CountryTable : chargement, Resolve, Lookup, Save
│  └─ CountryTable.Reference.cs      ← CountryTable (partial) : la table officielle des 227 pays + les alias
└─ ViewModels/
   ├─ SourceViewModel.cs
   ├─ FieldViewModel.cs
   ├─ MappingViewModel.cs
   ├─ PreviewViewModel.cs            ← PreviewViewModel, LineViewModel
   ├─ FormatViewModel.cs
   ├─ SharedResourceItem.cs
   ├─ CountriesViewModel.cs          ← CountriesViewModel, CountryRowViewModel
   └─ Main/                          ← MainViewModel découpé en « partial » (voir 3.2)
```

Les types `Generator` et `CountryTable` font plus de 400 lignes. Utilisez `public sealed partial class …` comme indiqué ci-dessus. Seule la déclaration change (ajout de `partial`). Les champs privés restent dans le fichier principal.

### 3.2 `MainViewModel` (≈ 1 140 lignes) → classe `partial`

Le code est déjà organisé en sections `// ---------- … ----------`. Faites **un fichier par section** et déclarez la classe `public sealed partial class MainViewModel` dans chacun :

| Fichier | Section(s) actuelle(s) |
|---|---|
| `MainViewModel.cs` | champs, constructeur (avec la création de toutes les commandes), déclarations des commandes, « État », « Démarrage » |
| `MainViewModel.Busy.cs` | « Traitements longs : arrière-plan + barre de progression » (`RunBusyAsync`, `AsyncCommand`, `Guard`, `WhenIdle`) |
| `MainViewModel.Year.cs` | « Année de revenus » |
| `MainViewModel.Format.cs` | « Format d'attestation sélectionné » (`SwitchFormat`, `LoadFormatConfig`, `SaveCurrent`, `NewConfig`, `ConfigPath`) |
| `MainViewModel.Schemas.cs` | « Schémas » |
| `MainViewModel.Sources.cs` | « Sources » |
| `MainViewModel.Resources.cs` | « Ressources » |
| `MainViewModel.SharedResources.cs` | « Ressources partagées » |
| `MainViewModel.Directory.cs` | « 🏢 Directory : sociétés, contacts et personnes (CRUD) » |
| `MainViewModel.Preferences.cs` | « Préférences : formats d'attestation » |
| `MainViewModel.Export.cs` | « Options d'export », « Anonymisation », « Génération » (`GenerateAsync`, `ExportAsync`, `ValidateFileAsync`, `CreateGenerator`) |

- Le constructeur reste dans `MainViewModel.cs`.
- Si un champ privé ne sert qu'à une seule section, vous pouvez le déplacer dans le fichier de cette section. En cas de doute, laissez-le dans `MainViewModel.cs`.
- L'ordre d'initialisation des champs qui ont un initialiseur (`_settings`, `_shared`, `_anonymizer`…) doit rester **avant** le constructeur. En C#, il n'y a pas de garantie d'ordre entre fichiers `partial` : un initialiseur ne doit donc pas dépendre d'un champ déclaré dans un autre fichier. Aujourd'hui, `_shared` utilise `AppSettings.Folder`, qui est statique : pas de problème.

`MappingViewModel` (≈ 410 lignes) et `FieldViewModel` (≈ 285 lignes) peuvent rester entiers.

### 3.3 `src/Belcotax.Studio` (WPF)

```
src/Belcotax.Studio/
├─ App.xaml / App.xaml.cs            ← App uniquement
├─ Services/
│  └─ WpfDialogService.cs            ← sorti de App.xaml.cs
├─ Behaviors/
│  └─ FilterComboBox.cs              ← le filtre de la liste déroulante (voir ci-dessous)
├─ MainWindow.xaml / .xaml.cs        ← cadre seulement : barre du haut, navigation, barre d'état, superpositions
├─ Views/
│  ├─ SourcesView.xaml               ← onglet 1 « Source »
│  ├─ ResourcesView.xaml             ← onglet 2 « Resources » (+ la fenêtre surgissante de la bibliothèque partagée)
│  ├─ MappingView.xaml               ← onglet 3 « Mapping »
│  ├─ PreviewView.xaml               ← onglet 4 « Preview & export »
│  ├─ Templates/
│  │  └─ MappingTemplate.xaml        ← ResourceDictionary : le DataTemplate « MappingTemplate » (réutilisé par les onglets 2 et 3)
│  └─ Overlays/
│     ├─ WelcomeOverlay.xaml         ← « Aucun schéma : écran d'accueil »
│     ├─ NoFormatOverlay.xaml        ← « Aucune attestation choisie »
│     ├─ PreferencesOverlay.xaml
│     ├─ DirectoryOverlay.xaml       ← 🏢 Directory (liste + éditeur, réutilise MappingTemplate)
│     ├─ CountriesOverlay.xaml
│     └─ BusyOverlay.xaml            ← progression + Annuler
└─ Themes/
   ├─ Dark.xaml                      ← ne contient plus que les MergedDictionaries, dans l'ordre ci-dessous
   ├─ Palette.xaml                   ← couleurs, pinceaux, convertisseurs (BoolToVis), polices (MonoFont)
   ├─ Text.xaml                      ← styles de texte (H1, H2, Label, Dim…) et Card
   ├─ Buttons.xaml                   ← Button, AccentButton, GhostButton, MenuButton, BinButton
   ├─ Inputs.xaml                    ← TextBox, CodeBox, ComboBox, FilterComboBox, ComboBoxItem, CheckBox
   ├─ Lists.xaml                     ← ListBox, DataGrid (+ en-têtes, HeaderGripper), ToolTip
   ├─ ScrollBars.xaml
   ├─ Tabs.xaml                      ← NavTabControl/NavTabItem, FlatTabControl
   └─ Misc.xaml                      ← ProgressBar, GridSplitter
```

Points délicats côté WPF :

- **Les vues sont des `UserControl`** sans `DataContext` propre : elles héritent du `MainViewModel` de la fenêtre. Les liaisons `RelativeSource={RelativeSource AncestorType=Window}` continuent de fonctionner, car la vue est dans la fenêtre. Laissez-les telles quelles.
- **Ordre des dictionnaires de thème.** Un style qui utilise `BasedOn="{StaticResource …}"` ou une `StaticResource` doit être chargé **après** le dictionnaire qui la définit. Chargez `Palette.xaml` en premier, puis `Text.xaml`, `Buttons.xaml`, `Inputs.xaml`, `Lists.xaml`, `ScrollBars.xaml`, `Tabs.xaml` et `Misc.xaml`. Dans le doute, chaque sous-dictionnaire peut fusionner `Palette.xaml` lui-même.
- **`MappingTemplate`** est aujourd'hui dans `Window.Resources`. Déplacez-le dans `Views/Templates/MappingTemplate.xaml` et fusionnez-le dans `App.xaml`, pour que les vues `ResourcesView` et `MappingView` le trouvent.
- **Les gestionnaires d'événements du code-behind** ne peuvent pas rester dans `MainWindow.xaml.cs` si le XAML qui les appelle part dans un `UserControl` :
  - `OnFilterComboOpened`, `OnFilterComboClosed` et `OnFilterBoxKeyDown` servent à la liste « Certificate » (barre du haut) **et** aux listes de la fenêtre Country codes. Transformez-les en **comportement attaché** réutilisable dans `Behaviors/FilterComboBox.cs` : une propriété attachée `FilterComboBox.IsEnabled="True"` qui branche les trois événements. Le comportement doit rester identique (focus sur la zone de filtre à l'ouverture, Entrée / Bas / Échap).
  - `OnAutoGeneratingColumn` (grille de l'onglet Source) part dans `SourcesView.xaml.cs`.
  - Restent dans `MainWindow.xaml.cs` : restauration et enregistrement de la taille de la fenêtre, `OnClosing` (annulation d'un traitement en cours), barre de titre sombre.
- Les `x:Name` utilisés par des liaisons `ElementName` (par exemple `SharedButton` pour la fenêtre surgissante de la bibliothèque) doivent rester dans **la même vue** que l'élément qui y fait référence.
- **Raccourcis clavier** (`Window.InputBindings` : Ctrl+S, F5, Ctrl+E) : ils restent dans `MainWindow.xaml`.

### 3.4 `tests/Belcotax.Tests`

`Program.cs` est un scénario **dont les étapes dépendent les unes des autres** : `vm`, `dlg`, `outDir` et l'état des configurations passent d'une section à l'autre. **L'ordre d'exécution ne doit pas changer.** Gardez aussi `MainViewModel.BackgroundWork = false` au début (pas de fil d'interface dans les tests) et sa réactivation limitée à la section « Progression et annulation ».

```
tests/Belcotax.Tests/
├─ Program.cs                ← lit les arguments, crée le contexte, appelle les scénarios dans l'ordre actuel
├─ TestContext.cs            ← ce qui est partagé : Zip, Examples, Csv, OutDir, Dlg, Vm, + Check() et F()
├─ FakeDialogs.cs
├─ SyncProgress.cs
└─ Scenarios/
   ├─ SessionCsvTests.cs           ← « Session dans l'interface (CSV) »
   ├─ RegexTests.cs
   ├─ AnonymizationTests.cs
   ├─ SharedResourcesTests.cs
   ├─ ExcelSourceTests.cs          ← « Source Excel » + « la feuille choisie reste sélectionnée »
   ├─ ColumnLettersTests.cs
   ├─ CountryCodesTests.cs
   ├─ FileValidationTests.cs
   ├─ PreferencesTests.cs
   ├─ IncomeYearTests.cs
   ├─ ExportSplitTests.cs
   ├─ PersonIsOneIndividualTests.cs
   ├─ ProgressCancellationTests.cs
   └─ WindowBoundsTests.cs
```

Chaque scénario devient `static class XxxTests { public static void Run(TestContext t) { … } }`.

- Les variables locales qui passent d'une section à une autre (par exemple un résultat de génération réutilisé plus loin) deviennent des propriétés de `TestContext`.
- Avant de les déplacer, cherchez les noms utilisés dans plusieurs sections.

---

## 4. Méthode recommandée

- **Déplacez par blocs entiers**, en copiant-collant exactement le texte, puis supprimez-le de l'ancien fichier. Ne retapez rien.
- Chaque nouveau fichier `.cs` du Core reprend les `using` de son fichier d'origine. Retirez ensuite ceux qui sont inutiles, avec l'avertissement `IDE0005` ou à la main. Les `ImplicitUsings` sont actifs.
- **Aucun fichier `.csproj` à modifier** : les projets SDK incluent automatiquement tous les `.cs` et `.xaml` des sous-dossiers.
- Une seule exception : si vous déplacez `161-schemas-preproduction-bow.zip`, mettez à jour la règle de copie dans `Belcotax.Studio.csproj`. **Le plus simple est de ne pas le déplacer.**
- Pour le XAML, chaque `UserControl` doit déclarer les mêmes `xmlns` que `MainWindow.xaml`. Vérifiez les ressources locales (`Window.Resources`) qu'une vue utilise.

---

## 5. Étapes et commits

Faites un commit par étape. Les tests doivent passer, avec le même nombre de ✓, après chacune.

1. `Infrastructure/`, `Settings/` et `Sources/` (types simples, peu de dépendances).
2. `Schemas/`.
3. `Mapping/`, `Countries/` (avec les `partial` de `CountryTable`) et `Generation/` (avec les `partial` de `Generator`).
4. `ViewModels/` sauf `MainViewModel`.
5. `MainViewModel` en `partial` (tableau 3.2).
6. Les tests (`tests/Belcotax.Tests`).
7. WPF, partie thème : découpage de `Dark.xaml`. Compilez et lancez sous Windows.
8. WPF, partie écrans : `WpfDialogService`, comportement `FilterComboBox`, `MappingTemplate`, puis une vue à la fois. Compilez et lancez sous Windows après chaque vue.
9. Mettez à jour la section « Structure » du `README.md` : une ligne par dossier. Supprimez ensuite **ce fichier** (`SPLIT_INSTRUCTIONS.md`), ou indiquez en tête qu'il a été appliqué.

Message de commit suggéré : `Découpage : <étape> (déplacement de code, aucun changement de comportement)`.

---

## 6. À rendre à la fin

- La liste des fichiers créés, avec leur nombre de lignes. Aucun fichier `.cs` ne doit dépasser ~500 lignes, sauf justification.
- Le nombre de ✓ des tests, avant et après (il doit être identique).
- La confirmation que l'application WPF compile et que la vérification de la section 2 a été faite, ou la liste de ce qui n'a pas pu être vérifié.
- Les problèmes remarqués mais **non corrigés** (voir la règle 1).
