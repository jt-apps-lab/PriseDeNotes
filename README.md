# Prise de notes

Petite application de prise de notes pour Windows, avec mise en forme riche, **onglets par note**, images et thèmes.
Aucune base de données : chaque note est un dossier contenant un fichier JSON lisible et ses images.

## Télécharger

[**Télécharger PriseDeNotes**](https://github.com/jt-apps-lab/PriseDeNotes/releases/latest)
— dernière version pour Windows 64 bits : télécharge le `.zip`, décompresse-le dans un dossier, puis lance `PriseDeNotes.exe`.
Il n'y a rien d'autre à installer : .NET est inclus dans l'exécutable.

> **Tu viens de la version 1 ?** La version 2 a son propre format et son propre dossier : elle ne lit ni ne modifie
> les notes de la version 1, et ne restaure pas ses archives. Les anciennes notes restent accessibles avec la
> [version 1.0.0](https://github.com/jt-apps-lab/PriseDeNotes/releases/tag/v1.0.0).

## Fonctionnalités

- **Notes** — liste à gauche, à réordonner par glisser-déposer, avec filtre sur toutes les notes.
  Le titre reprend le début du texte tant qu'on ne l'a pas modifié à la main. Enregistrement automatique.
- **Onglets par note** — chaque onglet a son propre texte ; clic droit pour renommer ou supprimer.
- **Mise en forme** — police, taille, gras, italique, souligné, barré, couleur du texte, surlignage, alignement,
  listes à puces et numérotées.
- **Collage depuis le web ou Word** — titres (depuis le web), gras, italique, souligné, barré, listes et tableaux sont conservés.
  Les couleurs et polices d'origine ne le sont pas, pour rester lisible sur tous les thèmes, et les images d'une page web
  ne sont pas téléchargées. Le Markdown (`**gras**`, `| a | b |`…), que donne souvent le bouton « Copier » des assistants,
  est mis en forme lui aussi. `Ctrl+Maj+V` colle le texte seul.
- **Tableaux** — les cellules se modifient directement ; `Tab` passe à la suivante, et dupliquer, supprimer ou déplacer
  les lignes agit sur la rangée. Un clic droit permet de supprimer le tableau.
- **Liens internet** — les adresses `https://…`, `http://…` et `www.…` s'affichent en bleu souligné ;
  un clic les ouvre dans le navigateur, un clic droit permet de les copier.
- **Rechercher et remplacer** — casse, mot entier, expression régulière, résultats surlignés.
- **Lignes** — dupliquer, supprimer, déplacer, trier, décaler, changer la casse.
- **Images et captures d'écran** — `Ctrl+V` insère l'image en miniature ; l'original est conservé.
  Un clic droit propose de l'agrandir, la copier, l'enregistrer ou la supprimer.
- **Fichiers** — ouverture de fichiers texte et RTF, export en txt ou rtf, impression.
- **Toutes les notes** (`Ctrl+Maj+O`) — vue en cartes, avec recherche, tri, archivage en `.zip` et restauration.
  Une note restaurée n'écrase jamais une note existante.
- **Confort** — correcteur orthographique, zoom, retour automatique à la ligne.

## Thèmes et couleurs

Quatre thèmes dans **Affichage → Thème** : Graphite, Encre, Post-it clair et Post-it sombre.

Les palettes de fond, de texte et de surlignage sont modifiables : un clic sur une case ouvre le sélecteur de couleur,
un double-clic applique directement la couleur, et **Rétablir** remet celle d'origine. Une couleur de fond d'origine
s'adapte au thème ; une couleur personnalisée (`#RRVVBB`) reste la même partout.

## Raccourcis

| Touche | Action |
| --- | --- |
| `Ctrl+N` · `Ctrl+T` · `F2` | nouvelle note · nouvel onglet · renommer la note |
| `Ctrl+Tab` · `Ctrl+Maj+Tab` | onglet suivant · précédent |
| `Ctrl+S` | enregistrer |
| `Ctrl+F` · `Ctrl+R` ou `Ctrl+H` | rechercher · remplacer |
| `F3` · `Maj+F3` | résultat suivant · précédent |
| `Ctrl+Maj+F` · `Ctrl+G` | chercher dans toutes les notes · aller à la ligne |
| `Ctrl+Z` · `Ctrl+Y` | annuler · rétablir |
| `Ctrl+B` · `Ctrl+I` · `Ctrl+U` · `Ctrl+Maj+X` | gras · italique · souligné · barré |
| `Ctrl+Espace` · `Ctrl+Maj+V` | effacer la mise en forme · coller sans mise en forme |
| `Ctrl+Maj+L` · `Ctrl+Maj+N` | liste à puces · numérotée |
| `Ctrl+D` · `Ctrl+Maj+K` · `Alt+↑` / `Alt+↓` | dupliquer · supprimer · déplacer les lignes |
| `Tab` · `Maj+Tab` | décaler les lignes sélectionnées |
| `Ctrl+O` · `Ctrl+Maj+S` · `Ctrl+P` | ouvrir un texte · exporter · imprimer |
| `Ctrl+Maj+O` | voir toutes les notes, archiver, restaurer |
| `Ctrl+molette` · `Ctrl+0` | zoom · retour à 100 % |
| `F5` · `F7` · `Alt+Z` | date et heure · correcteur · retour à la ligne |

## Où sont les notes

Dans `%APPDATA%\PriseDeNotes2\` :

- `notes\<id>\` — un dossier par note : `note.json` (texte et mise en forme lisibles) et ses images PNG.
- `reglages.json` — thème, palettes, ordre des notes et autres réglages.
- `erreurs.log` — erreurs inattendues, s'il y en a eu.

Une note supprimée part avec ses images dans la corbeille de Windows. Chaque enregistrement passe par un fichier
temporaire remplacé d'un coup : une coupure pendant l'écriture laisse la version précédente intacte.

L'option `--data <dossier>` fait travailler l'application sur un autre dossier de notes, par exemple sur une clé USB.

## Compilation

Le code de la version 2 est dans [`Wpf`](Wpf). Il faut le SDK **.NET 8**, sous Windows.

```
dotnet run --project Wpf/App                      # lancer
dotnet run --project Wpf/App -- --data <dossier>  # avec un autre dossier de notes
dotnet test Wpf/Tests                             # tests
```

L'exécutable distribué, avec .NET inclus :

```
dotnet publish Wpf/App -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -o publish
```

Il s'appelle `PriseDeNotes.Wpf.exe` ; il est renommé `PriseDeNotes.exe` dans le `.zip` publié.

## Version 1 (Windows Forms)

Le code de la version 1 est à la racine du dépôt et ses tests dans `PriseDeNotes.Tests`. Ses notes sont dans
`%APPDATA%\PriseDeNotes\`. Sa documentation complète est dans
[l'ancien README](https://github.com/jt-apps-lab/PriseDeNotes/blob/d24885f/README.md).

```
dotnet run --project PriseDeNotes.csproj
dotnet test PriseDeNotes.Tests
```
