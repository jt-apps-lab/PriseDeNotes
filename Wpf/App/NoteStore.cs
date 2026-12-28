using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Media.Imaging;
using Microsoft.VisualBasic.FileIO;

namespace PriseDeNotes.Wpf;

/// <summary>Une note = un dossier : notes\&lt;id&gt;\note.json et ses images PNG, nommées par leur empreinte.</summary>
public sealed class NoteStore
{
    private const long MaxEntryBytes = 128L * 1024 * 1024;
    private static readonly Regex ImageName = new("^[0-9a-f]{64}$", RegexOptions.CultureInvariant);
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly string _notes;
    private readonly string _settings;
    private readonly bool _recycle;

    public string Root { get; }
    /// <summary>Dossiers de note illisibles au dernier chargement : laissés tels quels, jamais supprimés.</summary>
    public int Unreadable { get; private set; }

    public NoteStore(string root, bool recycle = true)
    {
        Root = root;
        _recycle = recycle;
        _notes = Path.Combine(root, "notes");
        _settings = Path.Combine(root, "reglages.json");
        Directory.CreateDirectory(_notes);
    }

    public string FolderOf(Note note) => Path.Combine(_notes, note.Id.ToString("N"));
    public static bool IsImageId(string? id) => id is not null && ImageName.IsMatch(id);
    public string ImagePath(Note note, string id) =>
        IsImageId(id) ? Path.Combine(FolderOf(note), id + ".png") : throw new ArgumentException("Identifiant d'image invalide.");

    public List<Note> LoadAll()
    {
        var notes = new List<Note>();
        Unreadable = 0;
        foreach (var folder in Directory.EnumerateDirectories(_notes))
        {
            var file = Path.Combine(folder, "note.json");
            Recover(file);
            var note = File.Exists(file) ? Read<Note>(file) : null;
            if (note is null)
            {
                if (Directory.EnumerateFileSystemEntries(folder).Any()) Unreadable++;
                continue;
            }
            // Le nom du dossier fait foi : deux dossiers ne peuvent pas désigner la même note.
            if (!Guid.TryParse(Path.GetFileName(folder), out var id)) { Unreadable++; continue; }
            note.Id = id;
            note.Normalize();
            Prune(note, folder);
            notes.Add(note);
        }
        return notes;
    }

    /// <summary>Un .tmp complet, resté après un plantage, est la version la plus récente ; tronqué, il est effacé.</summary>
    private static void Recover(string file)
    {
        var temp = file + ".tmp";
        if (!File.Exists(temp)) return;
        try
        {
            if (Read<Note>(temp) is not null) File.Move(temp, file, overwrite: true);
            else File.Delete(temp);
        }
        catch (Exception e) when (IsIo(e)) { }
    }

    /// <summary>
    /// Efface les images que plus aucun onglet n'utilise. Seulement au démarrage : pendant la session,
    /// « Annuler » ou un collage peut encore en avoir besoin.
    /// </summary>
    private static void Prune(Note note, string folder)
    {
        var used = note.Tabs.SelectMany(t => t.ImageIds()).ToHashSet();
        try
        {
            foreach (var png in Directory.GetFiles(folder, "*.png"))
            {
                var id = Path.GetFileNameWithoutExtension(png);
                if (IsImageId(id) && !used.Contains(id)) File.Delete(png);
            }
        }
        catch (Exception e) when (IsIo(e)) { }
    }

    public void Save(Note note)
    {
        Directory.CreateDirectory(FolderOf(note));
        WriteAtomic(Path.Combine(FolderOf(note), "note.json"), JsonSerializer.SerializeToUtf8Bytes(note, Json));
    }

    public string AddImage(Note note, BitmapSource image)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var memory = new MemoryStream();
        encoder.Save(memory);
        var bytes = memory.ToArray();
        var id = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        Directory.CreateDirectory(FolderOf(note));
        var path = ImagePath(note, id);
        if (!File.Exists(path)) WriteAtomic(path, bytes);
        return id;
    }

    /// <summary>Copie dans la note une image venue d'une autre note.</summary>
    public bool AdoptImage(Note note, Guid from, string id)
    {
        if (!IsImageId(id)) return false;
        var target = ImagePath(note, id);
        if (File.Exists(target)) return true;
        var source = Path.Combine(_notes, from.ToString("N"), id + ".png");
        if (!File.Exists(source)) return false;
        Directory.CreateDirectory(FolderOf(note));
        File.Copy(source, target);
        return true;
    }

    /// <summary>Envoie la note et ses images à la corbeille de Windows.</summary>
    public void Delete(Note note)
    {
        var folder = FolderOf(note);
        if (!Directory.Exists(folder)) return;
        if (_recycle) FileSystem.DeleteDirectory(folder, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
        else Directory.Delete(folder, recursive: true);
    }

    public Settings LoadSettings()
    {
        var settings = (File.Exists(_settings) ? Read<Settings>(_settings) : null) ?? new Settings();
        settings.Order ??= new();
        settings.Presets ??= new();
        return settings;
    }
    public void SaveSettings(Settings s) => WriteAtomic(_settings, JsonSerializer.SerializeToUtf8Bytes(s, Json));

    // ───────────── Archives ─────────────

    public void Archive(IEnumerable<Note> notes, string zipPath)
    {
        var temp = zipPath + ".tmp";
        using (var zip = new ZipArchive(File.Create(temp), ZipArchiveMode.Create))
            foreach (var note in notes)
            {
                var prefix = note.Id.ToString("N") + "/";
                using (var stream = zip.CreateEntry(prefix + "note.json").Open()) JsonSerializer.Serialize(stream, note, Json);
                foreach (var id in note.Tabs.SelectMany(t => t.ImageIds()).Where(IsImageId).Distinct())
                    if (File.Exists(ImagePath(note, id)))
                        zip.CreateEntryFromFile(ImagePath(note, id), prefix + id + ".png");
            }
        File.Move(temp, zipPath, overwrite: true);
    }

    /// <summary>Les notes restaurées prennent un identifiant neuf : aucune note existante n'est écrasée.</summary>
    public (List<Note> Notes, int Skipped) Restore(string zipPath)
    {
        var restored = new List<Note>();
        int skipped = 0;
        using var zip = ZipFile.OpenRead(zipPath);
        foreach (var entry in zip.Entries.Where(e => e.Name == "note.json"))
        {
            if (entry.Length > MaxEntryBytes) { skipped++; continue; }
            Note? note;
            try
            {
                using var stream = entry.Open();
                note = JsonSerializer.Deserialize<Note>(stream, Json);
            }
            catch (JsonException) { note = null; }
            if (note is null) { skipped++; continue; }

            note.Id = Guid.NewGuid();
            note.Normalize();
            Directory.CreateDirectory(FolderOf(note));
            var prefix = entry.FullName[..^entry.Name.Length];
            foreach (var id in note.Tabs.SelectMany(t => t.ImageIds()).Where(IsImageId).Distinct())
            {
                var image = zip.GetEntry(prefix + id + ".png");
                if (image is not null && image.Length <= MaxEntryBytes) image.ExtractToFile(ImagePath(note, id));
            }
            Save(note);
            restored.Add(note);
        }
        return (restored, skipped);
    }

    // ───────────── Fichiers ─────────────

    public static bool IsIo(Exception e) => e is IOException or UnauthorizedAccessException;

    private static T? Read<T>(string file) where T : class
    {
        try { return JsonSerializer.Deserialize<T>(File.ReadAllBytes(file), Json); }
        catch (Exception e) when (IsIo(e) || e is JsonException or NotSupportedException) { return null; }
    }

    /// <summary>Temporaire vidé sur le disque puis substitué : une coupure laisse l'ancienne version intacte.</summary>
    public static void WriteAtomic(string path, byte[] bytes)
    {
        var temp = path + ".tmp";
        using (var stream = File.Create(temp))
        {
            stream.Write(bytes);
            stream.Flush(flushToDisk: true);
        }
        File.Move(temp, path, overwrite: true);
    }
}
