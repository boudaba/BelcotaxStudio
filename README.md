# Belcotax Studio

Application Windows (WPF, thème sombre) qui transforme des fichiers **CSV** ou **Excel** en fichier **JSON Lines** pour **Belcotax-on-web 2.0**. Toute la configuration se fait dans l'interface et s'enregistre dans un profil réutilisable.

Tout repose sur le zip des schémas du SPF (`161-schemas-preproduction-bow.zip`). Les 36 fiches 281.xx, les libellés des zones, les codes permis et les contrôles viennent de là : aucune fiche n'est codée en dur.

## Démarrer

Prérequis : Windows 10/11 et le SDK .NET 8 (ou Visual Studio 2022).

```powershell
# Optionnel : déposez le zip du SPF dans src\Belcotax.Studio\ : il est copié dans le dossier Data de l'exécutable et chargé automatiquement
dotnet run --project src\Belcotax.Studio -c Release
```

Pour une version à distribuer, sans installation de .NET sur le poste :

```powershell
dotnet publish src\Belcotax.Studio -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -o publish
```

Aucune dépendance NuGet : la lecture d'Excel (.xlsx), du CSV et la validation sont intégrées.

## Utilisation

1. **⚙ Préférences** (en haut à droite) :
   - cochez les **formats d'attestation** que vous utilisez (281.10, 281.50…) : aucun n'est coché au premier lancement ;
   - c'est aussi là que se changent le zip des schémas du SPF et la langue des libellés.
2. **Income year** (en haut) : l'année de revenus. Les années disponibles sont celles des zips de schémas chargés dans les Préférences (« + Add another year… » : un zip par année). En changeant d'année, la configuration du type de fiche (source, ressources, mapping) est conservée ; seul le type `$s` passe à l'année choisie (`urn:f:d:2027:10:2`). Dans les modèles, `{#year}` vaut l'année de revenus : les clés de fiches par défaut l'incluent (`F28110-{#year}-{#row}`), car le SPF refuse de mettre à jour une fiche existante avec une autre année.
3. **Attestation** (en haut) : choisissez le format parmi ceux cochés. Dans la liste ouverte, tapez « 281.5 » ou « pension » pour la filtrer. Entrée prend le premier résultat, ↓ descend dans la liste et Échap la ferme. Chaque format a sa propre configuration, **enregistrée automatiquement** à chaque changement d'écran ou de format et à la fermeture. Au démarrage, le dernier format utilisé est rouvert.
4. **Source** : le fichier CSV ou Excel, la **ligne d'en-têtes** (0 = pas d'en-têtes), la **première ligne de données** (« First data row », par ex. 5) et, si besoin, la **dernière** (pour s'arrêter avant une ligne de totaux). Chaque ligne lue produit une fiche et son bénéficiaire.
   - Pour un Excel : la feuille et la ligne d'en-têtes.
   - Pour un CSV : le séparateur et l'encodage sont détectés.
5. **Ressources** : le contact et le débiteur (fixes), et les bénéficiaires (une personne par ligne). **✨ Suggérer** relie les colonnes évidentes.
6. **Mapping** : pour chaque zone de la fiche, d'où vient la valeur. Les colonnes sont affichées avec leur lettre (`C · Brut`) ; une colonne lit la cellule de la ligne en cours (C5, C6, C7…). Syntaxe **`C*`** en mode *Cell* : colonne C, ligne en cours (aussi `Feuil2!C*` pour la même ligne d'une autre feuille, et `{C*}` dans un modèle). `B4` reste une cellule fixe.
   - Colonne **⚡ Only if…** : condition d'activation de la zone — elle n'est produite que si la condition est vraie. `[2032] = 1` (valeur produite pour la zone 2032), `{H} = Y` ou `{Statut} = Y|O|1` (valeur de la source), opérateurs `= != > < >= <= contains`, `not contains`, `starts with`, `empty`, `not empty`, combinés avec `and` / `or`. Calculs possibles à gauche : `[2060] + [2061] + [2062] + [2063] + [2065] = 0`, `{Brut} * 2 > 0` (une zone vide compte pour 0). Vide = toujours. Dans l'aperçu, une zone désactivée affiche « ⏸ off ».
   - Bouton **SPF errors…** (Preview & export) : coller le rapport d'erreurs de Belcotax-on-web (JSON, JSON Lines ou texte). Chaque problème est rattaché à la ligne du dernier fichier généré (clé `k` ou n° de ligne), à la zone et à la ligne de la source, avec ce qu'il faut corriger ; cliquer un problème sélectionne la ligne dans la liste.
   - Bouton **📄 Schema** : affiche le fichier de règles du SPF (schéma JSON contenu dans le zip) de la fiche ou de la ressource ouverte — zones, types, valeurs permises, zones obligatoires ; *Copy* et *Open folder*.
   - Les choix possibles : colonne, valeur fixe, cellule (`Paramètres!B2`), modèle (`F-{Matricule}`) ou ressource (`d`, `b`, `c`…).
   - L'aperçu et le JSON se mettent à jour en direct.
7. **Aperçu & export** : les lignes validées avec les schémas du SPF, puis **Exporter** (Ctrl+E). Le fichier est en UTF-8 sans BOM. Le bouton « Valider un .jsonl… » contrôle un fichier existant.
   - **Gros envois** (le SPF annonce une taille maximale par envoi) : l'option « Resources and fiches in separate files » produit `…-1-resources.jsonl` puis `…-2-fiches.jsonl`. « Max fiches per file » découpe les fiches en plusieurs fichiers (`…-part1.jsonl`, `…-part2.jsonl`…) ; sans séparation, chaque partie reprend les personnes, le débiteur et le contact dont ses fiches ont besoin et peut être envoyée seule. Le nombre de fichiers prévu s'affiche avant l'export.
   - **Une personne = un individu** : une personne dont le nom contient « & », « + », « / », « et », « en » ou « and » (par ex. « Jean & Marie Dupont ») est signalée, car le SPF n'accepte pas les couples dans une seule entité.

**🌍 Country codes** (en haut) : Belcotax attend un code pays INS à 3 chiffres (150 = Belgique). La table relie les valeurs de vos fichiers (nom, code ISO…) à un pays ; elle est pré-remplie depuis la liste officielle des codes pays (Sécurité sociale, annexe 5, version 2026/2), avec les noms français, les codes ISO et les noms néerlandais / anglais des pays courants. Un **convertisseur intelligent** reconnaît aussi les valeurs absentes de la table. Il essaie dans l'ordre : vos correspondances, puis le code INS et les noms connus (français, anglais, nom local, ISO à 2 et 3 lettres : `Belgium`, `BEL`…), puis la valeur nettoyée (`Kingdom of Belgium`, `Royaume de Belgique`), puis un nom de pays contenu dans la valeur (`Bruxelles, Belgique`), et enfin une faute de frappe légère (`Belgiun`). Les deux dernières étapes ne répondent que si un seul pays correspond clairement. La zone **Try** montre le résultat d'une valeur. **Detect from source** ajoute en tête les valeurs inconnues, à compléter, et les valeurs trouvées de façon approximative, avec leur pays suggéré à confirmer (✓ OK). La table est enregistrée dans `Data\countries.json`.

**Recherche dans la Preview** : la zone 🔍 à côté du filtre n'affiche que les lignes qui contiennent le texte tapé (nom, valeur, montant, clé, code, origine, message). Majuscules et accents sont ignorés. Avec plusieurs mots, tous doivent se trouver dans la ligne. Le compteur indique, par exemple, « 3 of 340 lines ».

**Écarter les fiches en erreur** (option d'export « Skip fiches with errors ») : les fiches en erreur ne sont pas exportées, ni celles dont le bénéficiaire, le débiteur ou le contact est en erreur (n° BCE ou n° national absent ou invalide, montant illisible…). Les ressources qui ne servent plus sont retirées aussi. Le reste est exporté normalement, et la liste des fiches écartées, avec leur ligne d'origine et la raison, est écrite dans `<fichier>-skipped.txt` à côté de l'export.

**Envoi de test** (onglet Preview & export, « Export only the first N fiches ») : seules les N premières fiches sont exportées, avec le contact, le débiteur et les bénéficiaires qu'elles utilisent. Laissez vide pour tout exporter. Cette option se combine avec le découpage (« Max fiches per file ») et elle est retenue entre deux sessions.

**Règles d'anonymisation et types de fiche** : les règles sont enregistrées une seule fois (`Data\anonymization.json`). Les règles générales valent pour tous les types de fiche. Les règles d'une ressource partagée ou d'une entrée de l'annuaire valent pour tous les types qui l'utilisent. Celles d'une ressource propre à un type, ou d'une fiche, ne valent que pour ce type.

**Anonymisation** (onglet Preview & export, case **🕶 Anonymize** à côté de Generate) : remplace les données par des valeurs fictives dans l'aperçu du mapping, la Preview et l'export. Le bouton **Rules…** définit les règles. Elles sont appliquées de haut en bas, et la première règle active qui correspond à une zone gagne. La fenêtre montre **à gauche** les règles générales (« ⚙ General rules », pour tout ce qui n'a pas de règle propre), puis chaque ressource, chaque fiche (📄 Fiche 281.xx, pour les montants) et chaque entrée de l'annuaire (🏢). La **case** de chaque élément active ou non son anonymisation : décochée, l'élément garde ses vraies données, même face aux règles générales. **À droite** apparaissent les règles de l'élément choisi, avec + Add a rule, ▲▼ et la corbeille. Pour une zone, les règles propres à l'élément passent avant les règles générales. Chaque règle a un type de ligne (any, person, contact, organisation, fiche), une ou plusieurs zones (`;` pour séparer, `*` comme joker : `n.*`, `a.*`, `20*`) et une action :
- **Keep** : garder la valeur réelle ;
- **Fake (valid)** : valeur fictive acceptée par le SPF (n° national ou BCE au bon modulo 97, e-mail, téléphone, noms, rue…) ;
- **Fixed value** : la même valeur partout ;
- **Random number** : entre Min et Max, avec le nombre de décimales choisi ;
- **Random near value** : la vraie valeur ± le pourcentage choisi (colonne « ± % », 10 par défaut), par exemple pour garder des montants réalistes. Sur une **date**, le nombre est en **jours** (30 par défaut) : la date est décalée de ± ce nombre de jours, dans la même année ;
- **Random text** : selon un motif, où `#` est un chiffre, `@` une lettre et `?` une lettre ou un chiffre ; tout le reste est recopié (ex. `Company ####`, `ID-@@##` ; `\#` pour un vrai `#`). Sans motif : `Anon@@@@`, des lettres seules, utilisable pour un nom. Les noms de famille fictifs par défaut sont aussi en lettres seules (ex. « Lomaret »), sans chiffre ni tiret ;
- **Remove** : zone retirée du fichier.
- **Same as rule…** : la valeur anonymisée produite par une autre règle, dont on indique l'**ID** dans *Value* (chaque règle a un ID unique, `R1`, `R2`…). Avec la même valeur d'origine, les deux zones reçoivent exactement la même valeur fictive (ex. `n.nl` = même nom fictif que `n.fr`).

Par défaut, les personnes, les contacts et les organisations (nom `n.*`, n° BCE, rue, numéro, boîte) sont anonymisés, et les montants des fiches gardés. Une même valeur d'origine donne toujours le même résultat pendant la session. Les clés `k` restent uniques et les références (`b`, `d`, `c`) ne sont jamais modifiées : les fiches restent liées. Un identifiant invalide dans la source reste invalide, pour que l'aperçu montre les mêmes erreurs. Les règles sont enregistrées dans `Data\anonymization.json`. À l'export, le nom de fichier proposé finit par `-anonymized` et une confirmation est demandée. Un fichier anonymisé ne doit jamais être envoyé au SPF. La case est décochée à chaque démarrage.

**Regex** (colonne *Regex (find ➜ replace)* du mapping) : une expression régulière appliquée à la valeur après la transformation et avant les correspondances. Elle a deux modes :
- **Replace** : remplace ce qui est trouvé. `$1`, `$2`… reprennent les groupes, et un remplacement vide supprime ce qui est trouvé (ex. `\D` → ne garder que les chiffres).
- **Extract** : ne garde **que** ce qui est trouvé, c'est-à-dire la première correspondance, ou son premier groupe `( )` s'il y en a un. Le champ de remplacement, facultatif, met en forme le résultat (ex. `$2-$1`). Si rien n'est trouvé, la zone reste vide et n'est pas envoyée. Exemples : `BE\s*(\d{4}\.?\d{3}\.?\d{3})` extrait un n° BCE d'un texte, et `(\d{4})$` garde les 4 derniers chiffres.

Cochez *Only when anonymized* pour que la regex ne s'applique qu'avec l'anonymisation.

**🏢 Directory** (en haut) : l'annuaire de vos sociétés, contacts et personnes, géré dans une fenêtre dédiée. On peut y ajouter une entrée (+ Company, + Contact, + Person), la modifier, la dupliquer, la supprimer (corbeille) et chercher. Chaque entrée a un **titre**, des **codes** séparés par « ; » (par ex. `ACME; 0123456789`) et ses zones, en valeurs fixes : nom, n° BCE, adresse, clé… Une clé unique est proposée et la Belgique est mise par défaut. Dans le mapping d'une fiche, une zone de référence (débiteur `d`, contact `c`, bénéficiaire…) peut utiliser le mode **Directory (per row)** : on choisit la colonne de la source qui contient le code, et **chaque ligne pointe vers l'entrée correspondante**. La valeur de la colonne, après transformation et regex éventuelles, est comparée aux codes, puis au titre, puis au n° BCE ou national ; majuscules et espaces sont ignorés, et seules les entrées du bon type sont candidates. Chaque entrée utilisée est écrite une seule fois dans le fichier. Un code inconnu ou présent dans plusieurs entrées est signalé sur la fiche. L'annuaire est la bibliothèque partagée : une entrée peut aussi être ajoutée telle quelle à un type de fiche avec « From the shared library » (voir ci-dessous). Il est enregistré dans `Data\shared-resources.json`.

**Ordre des ressources** (onglet Resources, liste « Order in the generated file ») : les ressources sont toujours écrites avant les fiches. Trois ordres sont possibles :
- **As in this list** (par défaut) : l'ordre de la liste, réglable avec ▲▼ ; pour une ressource par ligne, l'ordre des lignes de la source ;
- **By type** : contacts, puis organisations, puis personnes ;
- **In the order the fiches use them**.

Le choix est enregistré avec la configuration du type de fiche.

**Verrou 🔒** (en haut d'une ressource, d'une fiche ou d'une entrée de l'annuaire) : **Lock** rend l'élément non modifiable, ce qui évite de le changer par inadvertance. Le titre, les codes, les zones, la suggestion automatique, « Clear all » et la suppression sont alors bloqués. Un cadenas s'affiche dans les listes, et **Unlock** le rend à nouveau modifiable. Le verrou est enregistré avec la configuration. Le bouton **Lock all / Unlock all** de la barre du haut verrouille ou déverrouille d'un coup toutes les ressources (Debtor compris) et les fiches du type de fiche : elles restent verrouillées, même après un redémarrage, jusqu'à ce que vous les déverrouilliez.

**🗂 Key registry** (en haut, option à activer) : retient d'une année à l'autre les clés des personnes et organisations déclarées, dans `Data\registry.json`. À chaque export, chaque personne et organisation envoyée y est notée avec sa clé, son n° national ou BCE, son nom, son prénom, sa date de naissance, son code postal, les années et les types de fiche. À la génération suivante, une personne ou une société retrouvée reçoit la **même clé**, et les fiches suivent. La recherche se fait dans cet ordre :
1. le n° national ;
2. le n° BCE ;
3. le nom + prénom + date de naissance ;
4. le nom + prénom (ou le nom de l'organisation) quand il n'y a qu'une correspondance, ou quand le code postal les départage.

Si deux entrées ne peuvent pas être distinguées (homonymes sans n° national), la clé n'est pas reprise et un avertissement l'indique. La fenêtre permet de chercher, de trier, de corriger une clé et de supprimer une entrée. Rien n'est noté pour un export anonymisé ni pour une ligne en erreur.

**Ressources partagées** (onglet Resources) : donnez un **Title** à une ressource (par ex. « Exemple SRL (débiteur) ») puis cliquez **🔗 Share with other certificate types** (en haut de la ressource). Elle est enregistrée dans la bibliothèque commune (`Data\shared-resources.json`). Dans un autre type de fiche, **Add a resource › From the shared library…** liste les ressources partagées, avec les types qui les utilisent, et les ajoute. Une ressource partagée reste liée : une modification faite dans un type s'applique à tous. Chaque type garde sa propre source. Une nouvelle configuration reprend automatiquement le contact et les organisations fixes déjà partagés. **Unlink** fait une copie propre au type en cours. **Remove from 281.xx** retire la ressource de ce type seulement. ✕ dans la liste retire la ressource de la bibliothèque, et les types qui l'utilisaient en gardent une copie.

**Gros fichiers** : le chargement d'une source, la génération (onglet Aperçu), l'export, la validation d'un .jsonl et « Detect from source » tournent en arrière-plan. Au-delà de 0,3 seconde, une fenêtre affiche l'étape en cours, une barre de progression et un bouton **Cancel**. Un export annulé ne laisse aucun fichier partiel. Fermer l'application pendant un traitement l'annule proprement. L'aperçu du mapping ligne par ligne reste instantané.

L'année suivante : choisissez le format, puis dans **Source**, faites « Changer de fichier » et exportez. **Réinitialiser** (à côté du format) efface sa configuration.

Les configurations sont dans `Data\configs` (un fichier par type de fiche, par ex. `281.10.json`, valable pour toutes les années) : vous pouvez les sauvegarder ou les copier sur un autre poste.

**Dossier `Data`** (à côté de `BelcotaxStudio.exe`) : tout ce que l'application enregistre s'y trouve — préférences (`settings.json`, y compris la taille de la fenêtre), configurations (`configs\`), codes pays, ressources partagées et zips des schémas du SPF. L'application est donc portable : copiez le dossier de l'application, tout suit. Préférences › **Open folder** l'ouvre dans l'explorateur.
- **Zips** : un zip déposé dans `Data` est chargé automatiquement au démarrage suivant (une nouvelle année de revenus = déposer son zip). Un zip choisi ailleurs avec « + Add another year… » ou « Replace all… » est copié dans `Data`, puis lu depuis là ; un fichier identique n'est jamais copié ni chargé deux fois. Un zip retiré avec ✕ reste dans le dossier mais n'est plus chargé.
- **Premier lancement** : les préférences et configurations des versions précédentes (`%AppData%\BelcotaxStudio`) sont copiées une fois dans `Data` ; l'ancien dossier n'est pas modifié.
- **Dossier en lecture seule** (par ex. application installée dans `Program Files`) : l'application utilise `%AppData%\BelcotaxStudio` à la place, comme l'indique Préférences.
- En développement, `Data` est dans `src\Belcotax.Studio\bin\<config>\net8.0-windows\` (ignoré par git).

## Conversions automatiques (selon le type de la zone)

| Source | Résultat |
|---|---|
| `42.850,00 €`, `1 234,5`, `1234.56` | `42850.00` |
| `31/12/2026`, `31-12-26`, date Excel | `"2026-12-31"` |
| `Oui` / `Non` (codes 1/0), `1` pour `01`, libellé exact du code | code permis |
| `85.07.30-033.28` (NISS), `BE 0403.123.486` (BCE) | chiffres seuls |
| `02 123 45 67`, `0032…` | `+3221234567` |
| `Belgique`, `BE`, `België`, `Pays-Bas`, `NL`… | code pays INS (`150`, `129`…), via la table **Country codes** |
| `F, J` pour une zone liste (ex. 2099) | `["F","J"]` |

Si ça ne suffit pas, utilisez les colonnes **Transformation** et **Correspondances**. Les transformations : MAJUSCULES, chiffres seuls, 1er mot / après le 1er mot pour séparer « MARTIN Marie »… Les correspondances s'écrivent par exemple `Temps plein=1; *=0`, ou pour une date `dd/MM/yy`.

Un pays inconnu est signalé (« add it in Country codes ») : ajoutez la valeur dans la table, une fois pour toutes.

## Structure

> Le code est volontairement regroupé dans peu de fichiers. Pour le répartir en fichiers plus petits sans changer le comportement, suivez [SPLIT_INSTRUCTIONS.md](SPLIT_INSTRUCTIONS.md) (à donner tel quel à une IA ou à un développeur).

```
src/Belcotax.Core/            bibliothèque .NET 8, sans WPF (testable partout)
    Schemas.cs                schémas du SPF : chargement, validation, règles Belcotax, catalogue des zones
    Sources.cs                lecteurs CSV et Excel (.xlsx)
    Mapping.cs                profil, conversions, suggestions automatiques, génération et validation du JSON Lines
    ViewModels.cs             logique de l'interface (MVVM)
src/Belcotax.Studio/          application WPF
    App.xaml(.cs)             démarrage, dialogues Windows
    MainWindow.xaml(.cs)      la fenêtre et ses 4 écrans
    Themes/Dark.xaml          thème sombre
tests/Belcotax.Tests/         tests de bout en bout, sans fenêtre (Program.cs)
exemples/                     paie-2026.csv, paie-2026.xlsx, belcotax-2026-multi-clients.jsonl
```

Le bouton **« Valider un .jsonl… »** (écran Aperçu) contrôle un fichier déjà produit, par ce programme ou par un logiciel de paie.

```powershell
dotnet run --project tests\Belcotax.Tests -- src\Belcotax.Studio\161-schemas-preproduction-bow.zip exemples
```

## Limites de cette V1

- Excel : `.xlsx` / `.xlsm` uniquement (un `.xls` doit être réenregistré en `.xlsx`). Pour les formules, c'est la dernière valeur calculée par Excel qui est lue.
- Une zone « tableau d'objets » (par ex. 4020, autres codes) ne reçoit qu'un seul élément.
- Les règles métier du SPF absentes des schémas ne sont pas vérifiées. Le test final reste l'environnement de test de Belcotax-on-web.
- Les schémas sont ceux de **préproduction** : remplacez le zip quand le SPF publie la version définitive.
