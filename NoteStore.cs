using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace PriseDeNotes;

/// <summary>Persistance : une note = un fichier JSON dans %APPDATA%\PriseDeNotes\notes.</summary>
public sealed class NoteStore
{
    /// <summary>Taille maximale d'un fichier de note lu dans une archive (protège d'un zip piégé).</summary>
    private const long MaxImportEntryBytes = 64L * 1024 * 1024;

    public string Folder { get; }
    public string ImagesFolder { get; }
    public string UiFile { get; }
    internal bool PermanentDeleteForTests { get; set; }

    private static readonly char[] InvalidFileNameChars = Path.GetInvalidFileNameChars();

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public NoteStore(string? root = null)
    {
        var baseDir = root
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PriseDeNotes");
        Folder = Path.Combine(baseDir, "notes");
        ImagesFolder = Path.Combine(baseDir, "images");
        UiFile = Path.Combine(baseDir, "ui.json");
        System.IO.Directory.CreateDirectory(Folder);
        // Avant toute lecture : ui.json comme les notes doivent déjà être dans leur dernière version.
        // (Program ne crée le NoteStore qu'une fois sûr d'être la seule instance.)
        RecoverTempFiles();
    }

    public string PathFor(Guid id) => Path.Combine(Folder, id.ToString("N") + ".json");

    /// <summary>Vérifie qu'un nom de sous-dossier image est un segment simple sans traversée de chemin.</summary>
    internal static bool IsSafeFolderName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        if (name.Contains("..", StringComparison.Ordinal)
            || name.Contains('/', StringComparison.Ordinal)
            || name.Contains('\\', StringComparison.Ordinal))
            return false;
        if (name.IndexOfAny(InvalidFileNameChars) >= 0) return false;
        return string.Equals(Path.GetFileName(name), name, StringComparison.Ordinal)
            && name.TrimEnd(' ', '.').Length > 0;
    }

    /// <summary>Nom de dossier lisible pour les images d'une note : 10 caractères du titre + horodatage de création.</summary>
    internal static string BuildImageFolderName(Note note)
    {
        var kept = new string(note.Title.Where(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '_').ToArray());
        var collapsed = string.Join(" ", kept.Split(' ', StringSplitOptions.RemoveEmptyEntries)).Trim();
        if (collapsed.Length > 10) collapsed = collapsed[..10];
        var prefix = collapsed.TrimEnd(' ', '.');
        if (prefix.Length == 0) prefix = "note";
        return $"{prefix}_{note.CreatedAt.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)}";
    }

    public string? ImageFolderFor(Note note) =>
        IsSafeFolderName(note.ImageFolder) ? Path.Combine(ImagesFolder, note.ImageFolder!) : null;

    /// <summary>Retourne le dossier d'images de la note en lui attribuant un nom unique s'il n'en a pas encore.</summary>
    public string EnsureImageFolder(Note note)
    {
        if (IsSafeFolderName(note.ImageFolder))
            return Path.Combine(ImagesFolder, note.ImageFolder!);

        string baseName = BuildImageFolderName(note);
        string candidate = baseName;
        for (int n = 2; Directory.Exists(Path.Combine(ImagesFolder, candidate)); n++)
            candidate = $"{baseName}_{n}";

        note.ImageFolder = candidate;
        return Path.Combine(ImagesFolder, candidate);
    }

    public string? ImagePathFor(Note note, string imageId)
    {
        var folder = ImageFolderFor(note);
        return folder is null ? null : Path.Combine(folder, imageId + ".png");
    }

    public void SaveImage(Note note, string imageId, Image original)
    {
        var folder = EnsureImageFolder(note);
        NoteImages.SavePngAtomic(original, Path.Combine(folder, imageId + ".png"));
    }

    /// <summary>
    /// Cherche l'image originale dans le dossier de la note ; si elle provient d'un copier-coller
    /// depuis une autre note, la recopie atomiquement dans le dossier de la note courante.
    /// </summary>
    public string? FindImagePath(Note note, string imageId)
    {
        var ownPath = ImagePathFor(note, imageId);
        if (ownPath is not null && File.Exists(ownPath)) return ownPath;

        if (!Directory.Exists(ImagesFolder)) return null;
        string fileName = imageId + ".png";
        foreach (var dir in Directory.EnumerateDirectories(ImagesFolder))
        {
            string candidate = Path.Combine(dir, fileName);
            if (!File.Exists(candidate)) continue;

            try
            {
                string destDir = EnsureImageFolder(note);
                Directory.CreateDirectory(destDir);
                string destPath = Path.Combine(destDir, fileName);
                string temp = destPath + ".tmp";
                File.Copy(candidate, temp, overwrite: true);
                File.Move(temp, destPath, overwrite: true);
                return destPath;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return candidate;
            }
        }
        return null;
    }

    public int CountImages(Note note)
    {
        var folder = ImageFolderFor(note);
        if (folder is null || !Directory.Exists(folder)) return 0;
        try { return Directory.EnumerateFiles(folder, "*.png").Count(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return 0; }
    }

    public IEnumerable<string> ListImageFiles(Note note)
    {
        var folder = ImageFolderFor(note);
        if (folder is null || !Directory.Exists(folder)) return Enumerable.Empty<string>();
        try { return Directory.EnumerateFiles(folder, "*.png").ToList(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Enumerable.Empty<string>(); }
    }

    /// <summary>Supprime les images du dossier de la note qui ne sont plus référencées par aucun onglet.</summary>
    public void PruneUnusedImages(Note note)
    {
        var folder = ImageFolderFor(note);
        if (folder is null || !Directory.Exists(folder)) return;

        var referenced = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var tab in note.Tabs)
            referenced.UnionWith(NoteImages.ExtractImageIds(tab.RichText));

        try
        {
            foreach (var file in Directory.EnumerateFiles(folder, "*.png").ToList())
            {
                string id = Path.GetFileNameWithoutExtension(file);
                if (referenced.Contains(id)) continue;
                try { File.Delete(file); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }

            if (!Directory.EnumerateFileSystemEntries(folder).Any())
            {
                Directory.Delete(folder);
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static string Serialize(Note note) => JsonSerializer.Serialize(note, JsonOpts);

    public List<Note> LoadAll()
    {
        var list = new List<Note>();
        int failed = 0;
        foreach (var file in Directory.EnumerateFiles(Folder, "*.json"))
        {
            Note? n;
            bool repaired;
            try { n = ReadNote(File.ReadAllText(file), out repaired); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { n = null; repaired = false; }
            if (n is null)
            {
                // fichier corrompu : on l'ignore, on ne le supprime jamais
                failed++;
                continue;
            }
            // Réparation écrite sans changer la date de la note.
            if (repaired)
            {
                try { WriteAtomic(file, Serialize(n)); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            list.Add(n);
        }
        LastLoadFailures = failed;
        return list;
    }

    /// <summary>
    /// Traite les « .tmp » laissés par un plantage pendant un enregistrement (voir WriteAtomic) :
    /// un temporaire complet et lisible est la version la plus récente, il remplace le fichier ;
    /// un temporaire tronqué (plantage pendant son écriture) est effacé, l'original étant intact.
    /// </summary>
    private void RecoverTempFiles()
    {
        var temps = Directory.EnumerateFiles(Folder, "*.json.tmp").ToList();
        if (File.Exists(UiFile + ".tmp")) temps.Add(UiFile + ".tmp");
        foreach (var temp in temps)
        {
            var target = temp[..^".tmp".Length];
            try
            {
                string text = File.ReadAllText(temp);
                bool isUi = temp == UiFile + ".tmp";
                bool complete = isUi ? IsValidUi(text) : ReadNote(text, out _) is not null;
                if (complete) File.Move(temp, target, overwrite: true);
                else File.Delete(temp);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        if (Directory.Exists(ImagesFolder))
        {
            try
            {
                foreach (var tmpImg in Directory.EnumerateFiles(ImagesFolder, "*.png.tmp", SearchOption.AllDirectories))
                {
                    try { File.Delete(tmpImg); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static bool IsValidUi(string json)
    {
        try { return JsonSerializer.Deserialize<UiState>(json, JsonOpts) is not null; }
        catch (JsonException) { return false; }
    }

    /// <summary>Nombre de fichiers de note illisibles au dernier chargement (averti dans la barre d'état).</summary>
    public int LastLoadFailures { get; private set; }

    /// <param name="touch">false : enregistrer sans changer la date de modification (simple affichage d'un onglet).</param>
    public void Save(Note note, bool touch = true)
    {
        if (touch) note.ModifiedAt = DateTime.Now;
        WriteAtomic(PathFor(note.Id), Serialize(note));
    }

    /// <summary>
    /// Écrit d'abord un fichier temporaire vidé sur le disque, puis le substitue à l'original :
    /// un plantage ou une coupure de courant laisse l'ancienne version intacte, jamais un fichier tronqué.
    /// Le temporaire finit en « .tmp » : le chargement (« *.json ») ne le lit pas.
    /// </summary>
    internal static void WriteAtomic(string path, string text)
    {
        var temp = path + ".tmp";
        using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        using (var writer = new StreamWriter(stream, new UTF8Encoding(true)))
        {
            writer.Write(text);
            writer.Flush();
            stream.Flush(flushToDisk: true);
        }
        try
        {
            if (File.Exists(path)) File.Replace(temp, path, null, ignoreMetadataErrors: true);
            else File.Move(temp, path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            // Certains volumes (réseau, synchronisés) refusent File.Replace : déplacement avec écrasement.
            File.Move(temp, path, overwrite: true);
        }
    }

    /// <summary>Envoie le fichier de la note et son dossier d'images à la corbeille de Windows : une suppression se rattrape.</summary>
    public void Delete(Note note)
    {
        var path = PathFor(note.Id);
        if (File.Exists(path))
        {
            if (PermanentDeleteForTests) File.Delete(path);
            else Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(path,
                Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
        }

        var imageDir = ImageFolderFor(note);
        if (imageDir is not null && Directory.Exists(imageDir))
        {
            if (PermanentDeleteForTests) Directory.Delete(imageDir, recursive: true);
            else Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(imageDir,
                Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
        }
    }

    /// <summary>
    /// Le JSON d'une note, tiré de la note en mémoire : c'est la version la plus récente,
    /// même quand son dernier enregistrement sur disque a échoué.
    /// </summary>
    public static string JsonFor(Note note) => Serialize(note);

    /// <summary>Relit un JSON de note (mêmes règles que le chargement), sans rien écrire. Null si illisible.</summary>
    public static Note? ParseNote(string json) => ReadNote(json, out _);

    /// <summary>
    /// Lecture unique d'une note, pour le chargement comme pour l'import : migration d'avant les onglets,
    /// titre automatique d'avant ce réglage, titres vides, onglets manquants ou en double.
    /// <paramref name="repaired"/> indique qu'une correction mérite d'être réécrite sur disque.
    /// </summary>
    private static Note? ReadNote(string json, out bool repaired)
    {
        repaired = false;
        try
        {
            using var document = JsonDocument.Parse(json);
            var n = document.RootElement.Deserialize<Note>(JsonOpts);
            if (n is null) return null;
            if (n.Id == Guid.Empty) { n.Id = Guid.NewGuid(); repaired = true; }

            n.EnsureTabs();
            if (n.MigrateLegacy()) repaired = true;

            if (!document.RootElement.TryGetProperty("autoTitle", out _) && n.Title == "Nouvelle note")
            {
                n.AutoTitle = true;
                n.Title = Note.TitleFromContent(n.Content);
                repaired = true;
            }
            if (string.IsNullOrWhiteSpace(n.Title)) { n.Title = "Sans titre"; repaired = true; }
            if (n.ImageFolder is not null && !IsSafeFolderName(n.ImageFolder)) { n.ImageFolder = null; repaired = true; }
            foreach (var tab in n.Tabs)
                if (string.IsNullOrWhiteSpace(tab.Title)) { tab.Title = n.NextTabTitle(); repaired = true; }
            return n;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or NotSupportedException
                                  or ArgumentException or FormatException)
        {
            // contenu illisible : l'appelant compte l'élément ignoré
            return null;
        }
    }

    /// <summary>
    /// Import depuis des fichiers : un zip créé par « Archiver », ou des .json de note à l'unité.
    /// Une note identique à une note déjà présente (titre, onglets, textes) n'est pas réimportée.
    /// </summary>
    public ImportResult Import(IEnumerable<string> paths, IEnumerable<Note> existing)
    {
        var result = new ImportResult();
        var known = new HashSet<string>(existing.Select(Signature));
        foreach (var path in paths)
        {
            try
            {
                var extension = Path.GetExtension(path).ToLowerInvariant();
                if (extension == ".zip")
                {
                    using var archive = ZipFile.OpenRead(path);
                    var imageEntries = new Dictionary<string, List<ZipArchiveEntry>>(StringComparer.OrdinalIgnoreCase);
                    var recognizedImages = new HashSet<ZipArchiveEntry>();
                    foreach (var entry in archive.Entries)
                    {
                        if (entry.Name.Length == 0 || entry.Length > MaxImportEntryBytes) continue;
                        if (TryParseArchiveImageEntry(entry, out string folderName))
                        {
                            if (!imageEntries.TryGetValue(folderName, out var list))
                            {
                                list = new List<ZipArchiveEntry>();
                                imageEntries[folderName] = list;
                            }
                            list.Add(entry);
                            recognizedImages.Add(entry);
                        }
                    }

                    foreach (var entry in archive.Entries)
                    {
                        if (entry.Name.Length == 0) continue;                       // dossier dans l'archive
                        if (recognizedImages.Contains(entry)) continue;              // image liée à une note
                        if (!entry.Name.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
                            || entry.Length > MaxImportEntryBytes) { result.Skipped++; continue; }
                        using var stream = entry.Open();
                        using var reader = new StreamReader(stream);
                        AddImported(result, known, reader.ReadToEnd(), imageEntries);
                    }
                }
                else if (extension == ".json") AddImported(result, known, File.ReadAllText(path), null);
                else result.Skipped++;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException)
            {
                result.Skipped++;
            }
        }
        return result;
    }

    private static bool TryParseArchiveImageEntry(ZipArchiveEntry entry, out string folderName)
    {
        folderName = "";
        var normalized = entry.FullName.Replace('\\', '/');
        var parts = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 3) return false;
        if (!string.Equals(parts[0], "images", StringComparison.OrdinalIgnoreCase)) return false;
        if (!IsSafeFolderName(parts[1])) return false;
        string fileName = parts[2];
        if (!string.Equals(Path.GetFileName(fileName), fileName, StringComparison.Ordinal)
            || !fileName.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
            return false;
        folderName = parts[1];
        return true;
    }

    /// <summary>
    /// Ajoute une note importée sous un identifiant neuf : une restauration n'écrase jamais une note existante.
    /// Ses dates de création et de modification sont conservées.
    /// </summary>
    private void AddImported(
        ImportResult result,
        HashSet<string> known,
        string json,
        Dictionary<string, List<ZipArchiveEntry>>? archiveImages)
    {
        var note = ParseNote(json);
        if (note is null) { result.Skipped++; return; }
        if (!known.Add(Signature(note))) { result.Duplicates++; return; }

        string? origFolder = note.ImageFolder;
        note.ImageFolder = null;
        note.Id = Guid.NewGuid();

        List<ZipArchiveEntry>? entries = null;
        string? targetDir = null;
        if (archiveImages is not null && origFolder is not null
            && archiveImages.TryGetValue(origFolder, out entries) && entries.Count > 0)
        {
            targetDir = EnsureImageFolder(note);
        }

        try
        {
            Save(note, touch: false);
            if (targetDir is not null && entries is not null)
            {
                Directory.CreateDirectory(targetDir);
                foreach (var entry in entries)
                {
                    string safeName = Path.GetFileName(entry.Name);
                    if (string.IsNullOrEmpty(safeName) || !safeName.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                        continue;
                    string destPath = Path.Combine(targetDir, safeName);
                    string temp = destPath + ".tmp";
                    using (var src = entry.Open())
                    using (var dst = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
                    {
                        src.CopyTo(dst);
                        dst.Flush(flushToDisk: true);
                    }
                    File.Move(temp, destPath, overwrite: true);
                }
            }
            result.Notes.Add(note);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            result.Skipped++;
        }
    }

    /// <summary>Empreinte du contenu d'une note : titre, puis titre, texte et texte enrichi de chaque onglet.</summary>
    private static string Signature(Note note)
    {
        var sb = new StringBuilder(note.Title);
        foreach (var tab in note.Tabs)
            sb.Append('\u0001').Append(tab.Title).Append('\u0002').Append(tab.Content).Append('\u0003').Append(tab.RichText);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())));
    }

    public UiState? LoadUi()
    {
        try { return File.Exists(UiFile) ? JsonSerializer.Deserialize<UiState>(File.ReadAllText(UiFile), JsonOpts) : null; }
        catch { return null; }
    }

    /// <summary>Enregistre la fenêtre, les réglages et l'ordre des notes. false si l'écriture a échoué.</summary>
    public bool SaveUi(UiState ui)
    {
        try
        {
            WriteAtomic(UiFile, JsonSerializer.Serialize(ui, JsonOpts));
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}

/// <summary>Ce qu'un import a rapporté : les notes créées, les doublons écartés, les éléments illisibles.</summary>
public sealed class ImportResult
{
    public List<Note> Notes { get; } = new();
    public int Skipped { get; set; }
    public int Duplicates { get; set; }
}

public sealed class UiState
{
    public int Width { get; set; } = 1180;
    public int Height { get; set; } = 720;
    /// <summary>Position de la fenêtre ; null tant qu'elle n'a jamais été enregistrée (peut être négative sur un écran à gauche).</summary>
    public int? Left { get; set; }
    public int? Top { get; set; }
    public bool Maximized { get; set; }
    public int Splitter { get; set; } = 300;
    public bool ConfirmBeforeDelete { get; set; } = true;
    public bool ShowLineNumbers { get; set; }
    public bool WordWrap { get; set; } = true;
    public List<Guid> NoteOrder { get; set; } = new();
}
