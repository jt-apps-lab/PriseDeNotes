using System.Windows;
using System.Windows.Media;

namespace PriseDeNotes.Wpf;

/// <param name="Chips">La liste affiche chaque note sur un papier à sa couleur.</param>
/// <param name="DefaultPaper">Papier des notes sans couleur choisie ; null = fond de la fenêtre.</param>
/// <param name="Colors">Dans l'ordre de <see cref="Themes.Keys"/>.</param>
public sealed record Theme(string Name, bool Dark, bool Chips, string? DefaultPaper, string[] Colors);

/// <summary>Papier nommé : la note retient le nom, chaque thème en montre la version claire ou foncée.</summary>
public sealed record Paper(string Name, string Label, string Light, string LightChip, string Dark, string DarkChip);

public static class Themes
{
    public static readonly string[] Keys =
    {
        "Window", "Surface", "Surface2", "Hover", "Selected", "Accent", "Text", "TextDim", "Line", "Thumb", "ThumbHover", "Ring",
    };

    public static readonly Theme[] All =
    {
        new("Graphite", true, false, null, new[]
            { "#1E1E1E", "#252526", "#2D2D30", "#3A3C41", "#37506B", "#569CD6", "#E2E2E2", "#A0A0A0", "#3E3E42", "#55585E", "#787C84", "#569CD6" }),
        new("Encre", true, false, null, new[]
            { "#0F1720", "#17212D", "#1D2936", "#243444", "#1F4468", "#4FA3FF", "#DCE6F0", "#8A9BAD", "#2B3A4A", "#3F5266", "#5E7690", "#4FA3FF" }),
        new("Post-it clair", false, true, "jaune", new[]
            { "#FFFFFF", "#F6F6F4", "#FFFFFF", "#E8E8E3", "#FFD65C", "#8A6200", "#222222", "#666662", "#D3D3CD", "#B9B9B3", "#8E8E88", "#222222" }),
        new("Post-it sombre", true, true, "jaune", new[]
            { "#232326", "#1A1A1C", "#2B2A26", "#3A3830", "#5A4A17", "#FFC93C", "#F0EBD8", "#A59F8A", "#3D3A2E", "#57533F", "#7D775C", "#FFC93C" }),
    };

    public static readonly Paper[] Papers =
    {
        new("rouge", "Rouge", "#FDECEA", "#F8C9C4", "#421F1F", "#5A2626"),
        new("orange", "Orange", "#FFF0E0", "#FFDDB8", "#422D19", "#553618"),
        new("jaune", "Jaune", "#FFF9DC", "#FFF0A8", "#3A3218", "#4A3F17"),
        new("citron", "Citron", "#F7FBDD", "#E6F2A2", "#2C3416", "#3C4718"),
        new("vert", "Vert", "#EDF8EC", "#CFEBD0", "#1F3525", "#22402B"),
        new("turquoise", "Turquoise", "#E6F6F5", "#C2E8E5", "#1A3636", "#1C4343"),
        new("bleu", "Bleu", "#EAF4FC", "#CDE4F7", "#1D3143", "#1F3A52"),
        new("indigo", "Indigo", "#ECEEFC", "#CFD5F7", "#232A4A", "#2C3663"),
        new("violet", "Violet", "#F3EDFA", "#E0D2F3", "#342645", "#3F2C57"),
        new("rose", "Rose", "#FDEEF3", "#F9D3DE", "#3F232E", "#4E2836"),
        new("brun", "Brun", "#F5EEE8", "#E3D3C5", "#362A22", "#4A392D"),
        new("gris", "Gris", "#F4F4F2", "#E2E2DE", "#303034", "#3A3A3E"),
    };

    public static Theme Current { get; private set; } = All[0];
    public static event Action? Changed;

    public static void Apply(string? name)
    {
        Current = All.FirstOrDefault(t => t.Name == name) ?? All[0];
        foreach (var (key, hex) in Keys.Zip(Current.Colors)) Application.Current.Resources[key] = Brush(Parse(hex));
        // Dans la liste, un papier de couleur garde sa teinte : seul son contour marque la sélection.
        Application.Current.Resources["NoteSelected"] = Current.Chips ? Brushes.Transparent : Application.Current.Resources["Selected"];
        Application.Current.Resources["NoteHover"] = Current.Chips ? Brush(Color.FromArgb(28, 128, 128, 128)) : Application.Current.Resources["Hover"];
        Changed?.Invoke();
    }

    private static Color Parse(string hex) => DocumentCodec.ParseColor(hex, Colors.Gray);

    private static SolidColorBrush Brush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    /// <summary>Fond de la feuille. <paramref name="back"/> : nom d'un papier, « #RRVVBB », ou null pour suivre le thème.</summary>
    public static Color PaperOf(string? back) => Resolve(back, chip: false);

    /// <summary>Fond de la note dans la liste : plus soutenu que la feuille, ou transparent hors des thèmes Post-it.</summary>
    public static Color ChipOf(string? back) => Current.Chips ? Resolve(back, chip: true) : Colors.Transparent;

    private static Color Resolve(string? back, bool chip)
    {
        var window = Parse(Current.Colors[0]);
        back ??= Current.DefaultPaper;
        if (back is null) return window;
        if (Papers.FirstOrDefault(p => p.Name == back) is not { } paper) return DocumentCodec.ParseColor(back, window);
        return Parse(Current.Dark ? (chip ? paper.DarkChip : paper.Dark) : (chip ? paper.LightChip : paper.Light));
    }

    /// <summary>Met à jour la couleur de la note dans la liste.</summary>
    public static void Paint(Note note)
    {
        note.Chip = Brush(ChipOf(note.BackColor));
        note.ChipInk = Current.Chips ? Brush(DocumentCodec.InkFor(ChipOf(note.BackColor))) : (Brush)Application.Current.Resources["Text"];
    }
}
