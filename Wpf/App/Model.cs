using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;
using System.Windows.Media;

namespace PriseDeNotes.Wpf;

public abstract class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}

/// <summary>Un morceau de ligne : du texte avec sa mise en forme, une image, ou un saut de ligne simple.</summary>
public sealed record InlineModel
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Text { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Image { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool Break { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool Bold { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool Italic { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool Underline { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool Strike { get; init; }
    // null = valeur par défaut de la note.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Font { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public double? Size { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Color { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Back { get; init; }
}

/// <summary>Une cellule de tableau. Un tableau n'en contient jamais un autre.</summary>
public sealed class CellModel
{
    public List<BlockModel> Blocks { get; set; } = new();
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public int ColSpan { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public int RowSpan { get; set; }
}

/// <summary>Un paragraphe (« p »), une liste (« ul », « ol ») dont chaque élément contient des blocs, ou un tableau (« table »).</summary>
public sealed class BlockModel
{
    public string Type { get; set; } = "p";
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Align { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public List<InlineModel>? Inlines { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public List<List<BlockModel>>? Items { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public List<List<CellModel>>? Rows { get; set; }
    /// <summary>Largeurs relatives des colonnes ; null pour les déduire du contenu.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public List<double>? Columns { get; set; }

    /// <summary>Les paragraphes du bloc, listes et tableaux compris.</summary>
    public IEnumerable<BlockModel> Paragraphs() => Type switch
    {
        "p" => new[] { this },
        "table" => (Rows ?? new()).SelectMany(r => r).SelectMany(c => c.Blocks).SelectMany(b => b.Paragraphs()),
        _ => (Items ?? new()).SelectMany(i => i).SelectMany(b => b.Paragraphs()),
    };
}

public sealed class NoteTab : Observable
{
    private string _title = "Onglet 1";
    private bool _renaming;

    public Guid Id { get; set; } = Guid.NewGuid();
    public string Title { get => _title; set => Set(ref _title, value); }
    /// <summary>Texte brut : recherche, titre automatique et compteurs.</summary>
    public string Text { get; set; } = "";
    public List<BlockModel> Blocks { get; set; } = new();

    [JsonIgnore] public bool Renaming { get => _renaming; set => Set(ref _renaming, value); }

    public IEnumerable<string> ImageIds() => Blocks.SelectMany(b => b.Paragraphs())
        .SelectMany(p => p.Inlines ?? new()).Where(i => i.Image is not null).Select(i => i.Image!);
}

public sealed class Note : Observable
{
    private string _title = "Nouvelle note";
    private string? _back;
    private Brush? _chip, _chipInk;
    private bool _renaming;
    private DateTime _modified = DateTime.Now;

    public Guid Id { get; set; } = Guid.NewGuid();
    public string Title { get => _title; set => Set(ref _title, value); }
    /// <summary>Titre tiré de la première ligne tant qu'il n'a pas été saisi à la main.</summary>
    public bool AutoTitle { get; set; } = true;
    /// <summary>Nom d'un papier (« jaune »), « #RRVVBB », ou null pour suivre le thème.</summary>
    public string? BackColor { get => _back; set => Set(ref _back, value); }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public DateTime ModifiedAt { get => _modified; set => Set(ref _modified, value); }
    public Guid ActiveTabId { get; set; }
    public List<NoteTab> Tabs { get; set; } = new();

    [JsonIgnore] public bool Renaming { get => _renaming; set => Set(ref _renaming, value); }
    [JsonIgnore] public Brush? Chip { get => _chip; set => Set(ref _chip, value); }
    [JsonIgnore] public Brush? ChipInk { get => _chipInk; set => Set(ref _chipInk, value); }
    [JsonIgnore] public NoteTab ActiveTab => Tabs.FirstOrDefault(t => t.Id == ActiveTabId) ?? Tabs[0];
    [JsonIgnore] public string Preview => string.Join("\n", Tabs.Select(t => t.Text.Trim('\n', ' ', '\uFFFC')))
        is var s && s.Length > 400 ? s[..400] + "…" : s;

    public static Note Create()
    {
        var note = new Note();
        note.Normalize();
        return note;
    }

    /// <summary>Remet d'aplomb un fichier édité à la main : champs absents, onglets sans identifiant ou en double.</summary>
    public void Normalize()
    {
        if (Id == Guid.Empty) Id = Guid.NewGuid();
        if (string.IsNullOrWhiteSpace(Title)) Title = "Sans titre";
        // Les premières notes de la version 2 enregistraient le fond d'origine même sans choix de l'utilisateur.
        if (string.IsNullOrWhiteSpace(BackColor) || BackColor == "#1E1E1E") BackColor = null;
        Tabs ??= new();
        Tabs.RemoveAll(t => t is null);
        if (Tabs.Count == 0) Tabs.Add(new NoteTab());
        var seen = new HashSet<Guid>();
        foreach (var tab in Tabs)
        {
            if (tab.Id == Guid.Empty || !seen.Add(tab.Id)) { tab.Id = Guid.NewGuid(); seen.Add(tab.Id); }
            if (string.IsNullOrWhiteSpace(tab.Title)) tab.Title = NextTabTitle();
            tab.Text ??= "";
            tab.Blocks = Clean(tab.Blocks);
        }
        ActiveTabId = ActiveTab.Id;
    }

    private static List<BlockModel> Clean(List<BlockModel>? blocks)
    {
        var kept = (blocks ?? new()).Where(b => b is not null).ToList();
        foreach (var b in kept)
        {
            b.Inlines?.RemoveAll(i => i is null);
            if (b.Items is not null) b.Items = b.Items.Where(i => i is not null).Select(Clean).ToList();
            if (b.Rows is null) continue;
            b.Rows.RemoveAll(r => r is null);
            foreach (var row in b.Rows)
            {
                row.RemoveAll(c => c is null);
                foreach (var cell in row) cell.Blocks = Clean(cell.Blocks);
            }
        }
        return kept;
    }

    public string NextTabTitle()
    {
        int n = 1;
        while (Tabs.Any(t => string.Equals(t.Title, $"Onglet {n}", StringComparison.OrdinalIgnoreCase))) n++;
        return $"Onglet {n}";
    }

    public bool Matches(string query) => Title.Contains(query, StringComparison.CurrentCultureIgnoreCase)
        || Tabs.Any(t => t.Title.Contains(query, StringComparison.CurrentCultureIgnoreCase)
                      || t.Text.Contains(query, StringComparison.CurrentCultureIgnoreCase));

    public static string TitleFrom(string text)
    {
        var line = text.Replace("\uFFFC", " ").Split('\n').FirstOrDefault(l => !string.IsNullOrWhiteSpace(l)) ?? "";
        var words = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var title = string.Join(" ", words.Take(5));
        return title.Length == 0 ? "Nouvelle note" : title.Length > 60 ? title[..60] : title;
    }

    public static int CountWords(string text) =>
        text.Replace("\uFFFC", " ").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
}

public sealed class Settings
{
    public double Width { get; set; } = 1180;
    public double Height { get; set; } = 740;
    public double? Left { get; set; }
    public double? Top { get; set; }
    public bool Maximized { get; set; }
    public double SidebarWidth { get; set; } = 270;
    public bool ConfirmDelete { get; set; } = true;
    public bool LineNumbers { get; set; } = true;
    public bool WordWrap { get; set; } = true;
    public bool SpellCheck { get; set; }
    public double Zoom { get; set; } = 1;
    public string Theme { get; set; } = "Graphite";
    /// <summary>Préréglages de couleur modifiés : palette, puis case d'origine, puis « #RRVVBB ».</summary>
    public Dictionary<string, Dictionary<string, string>> Presets { get; set; } = new();
    public Guid LastNote { get; set; }
    public List<Guid> Order { get; set; } = new();
}
