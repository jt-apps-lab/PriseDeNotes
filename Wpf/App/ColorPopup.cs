using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace PriseDeNotes.Wpf;

/// <param name="Value">Ce que l'on enregistre tant que la case garde sa couleur d'origine : nom de papier ou « #RRVVBB ».</param>
public sealed record Preset(string Value, string Label, Color Color);

/// <summary>Une palette de préréglages. Les couleurs modifiées sont gardées dans les réglages, sous sa clé.</summary>
public sealed record Palette(string Key, IReadOnlyList<Preset> Presets)
{
    private static readonly string[] Bright =
    {
        "#E2E2E2", "#A0A0A0", "#F28B82", "#FFB074", "#FFF475", "#CCFF90", "#81C995",
        "#A7FFEB", "#78D9EC", "#8AB4F8", "#C58AF9", "#FF8BCB",
    };
    private static readonly string[] Deep =
    {
        "#1A1A1A", "#5F6368", "#B3261E", "#9A5B00", "#7A6A00", "#2E7D32", "#00695C",
        "#00708A", "#1565C0", "#6A1B9A", "#AD1457", "#5D4037",
    };

    private static Palette Of(string key, string[] colors) =>
        new(key, colors.Select(h => new Preset(h, h, DocumentCodec.ParseColor(h, Colors.Gray))).ToList());

    /// <summary>Couleurs vives sur papier foncé, profondes sur papier clair.</summary>
    public static Palette Ink(bool lightPaper) => lightPaper ? Of("texte-clair", Deep) : Of("texte-sombre", Bright);
    public static Palette Highlight() => Of("surlignage", Bright);

    /// <summary>Papiers du thème. Clairs et foncés se règlent séparément.</summary>
    public static Palette Paper() => new(Themes.Current.Dark ? "fond-sombre" : "fond-clair",
        Themes.Papers.Select(p => new Preset(p.Name, p.Label, Themes.PaperOf(p.Name))).ToList());
}

/// <summary>
/// Palette sous un bouton. Cliquer une case ouvre le sélecteur pour elle seule ; « Appliquer » enregistre
/// sa couleur et la choisit. Fermer sans appliquer ne change rien. Double-clic : appliquer directement.
/// </summary>
public sealed class ColorPopup : Popup
{
    private readonly Palette _palette;
    private readonly Settings _settings;
    private readonly Action<string?> _pick;
    private readonly List<(Button Button, Border Face)> _swatches = new();
    private readonly StackPanel _editor = new() { Visibility = Visibility.Collapsed };
    private readonly ColorPicker _picker = new() { Margin = new Thickness(2, 8, 2, 0) };
    private int _selected = -1;
    private bool _syncing;

    internal TextBox Code { get; } = new() { Width = 84, Margin = new Thickness(2, 0, 4, 0), Tag = "#RRVVBB" };
    internal Button Apply { get; } = new() { Content = "Appliquer" };
    internal Button Reset { get; } = new() { Content = "Rétablir", ToolTip = "Remettre la couleur d'origine de cette case" };
    internal bool Editing => _editor.Visibility == Visibility.Visible;

    /// <param name="current">Valeur en place, pour marquer la case correspondante.</param>
    /// <param name="pick">Reçoit la valeur choisie, ou null pour « Par défaut ».</param>
    public ColorPopup(UIElement under, Palette palette, Settings settings, string? current, Action<string?> pick)
    {
        (_palette, _settings, _pick) = (palette, settings, pick);
        (PlacementTarget, StaysOpen, AllowsTransparency) = (under, false, true);

        var grid = new UniformGrid { Columns = 6 };
        for (int i = 0; i < palette.Presets.Count; i++)
        {
            int index = i;
            var face = new Border { Width = 24, Height = 24, CornerRadius = new CornerRadius(3), BorderThickness = new Thickness(1) };
            face.SetResourceReference(Border.BorderBrushProperty, "ThumbHover");
            var button = new Button
            {
                Content = face, Width = 34, Height = 34, Padding = new Thickness(0), BorderThickness = new Thickness(2),
                ToolTip = palette.Presets[i].Label + "\nClic : régler · double-clic : appliquer",
            };
            AutomationProperties.SetName(button, "Préréglage " + palette.Presets[i].Label);
            button.Click += (_, _) => Select(index);
            button.MouseDoubleClick += (_, e) => { if (e.ChangedButton == MouseButton.Left) { Select(index); Validate(); } };
            _swatches.Add((button, face));
            grid.Children.Add(button);
            if (current is not null && current == ValueOf(i, Saved(i))) Mark(i);
        }
        Restore();

        var none = new Button { Content = "Par défaut" };
        none.Click += (_, _) => { IsOpen = false; _pick(null); };

        AutomationProperties.SetName(Code, "Code de la couleur");
        Apply.SetResourceReference(Control.BorderBrushProperty, "Accent");
        _picker.Picked += () => Show(_picker.Color, fromCode: false);
        Code.TextChanged += (_, _) =>
        {
            var typed = Typed();
            Apply.IsEnabled = typed is not null;
            if (typed is not null && !_syncing) Show(typed.Value, fromCode: true);
        };
        Code.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; Validate(); } };
        Apply.Click += (_, _) => Validate();
        Reset.Click += (_, _) => Show(_palette.Presets[_selected].Color, fromCode: false);
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { IsOpen = false; e.Handled = true; } };

        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 2) };
        row.Children.Add(Code);
        row.Children.Add(Reset);
        row.Children.Add(Apply);
        _editor.Children.Add(_picker);
        _editor.Children.Add(row);
        var panel = new StackPanel();
        panel.Children.Add(grid);
        panel.Children.Add(none);
        panel.Children.Add(_editor);
        var frame = new Border { BorderThickness = new Thickness(1), Padding = new Thickness(6), Child = panel };
        frame.SetResourceReference(Border.BackgroundProperty, "Surface2");
        frame.SetResourceReference(Border.BorderBrushProperty, "Line");
        Child = frame;
    }

    internal Color FaceOf(int index) => ((SolidColorBrush)_swatches[index].Face.Background).Color;

    private Color Saved(int index)
    {
        var preset = _palette.Presets[index];
        return _settings.Presets.TryGetValue(_palette.Key, out var mine) && mine is not null && mine.TryGetValue(preset.Value, out var hex)
            ? DocumentCodec.ParseColor(hex, preset.Color) : preset.Color;
    }

    /// <summary>Une case d'origine garde sa valeur, qui suit le thème ; une case modifiée vaut sa couleur exacte.</summary>
    private string ValueOf(int index, Color color) =>
        color == _palette.Presets[index].Color ? _palette.Presets[index].Value : DocumentCodec.Hex(color);

    private void Restore()
    {
        for (int i = 0; i < _swatches.Count; i++) _swatches[i].Face.Background = new SolidColorBrush(Saved(i));
    }

    private void Mark(int index)
    {
        foreach (var (button, _) in _swatches) button.BorderBrush = Brushes.Transparent;
        _swatches[index].Button.SetResourceReference(Control.BorderBrushProperty, "Text");
    }

    internal void Select(int index)
    {
        if (index != _selected) Restore();   // l'essai non appliqué sur une autre case est abandonné
        bool same = index == _selected;
        _selected = index;
        Mark(index);
        _editor.Visibility = Visibility.Visible;
        if (!same) Show(Saved(index), fromCode: false);
    }

    private void Show(Color color, bool fromCode)
    {
        _swatches[_selected].Face.Background = new SolidColorBrush(color);
        if (_picker.Color != color) _picker.Color = color;
        if (fromCode) return;
        _syncing = true;
        Code.Text = DocumentCodec.Hex(color);
        _syncing = false;
    }

    private Color? Typed()
    {
        var digits = Code.Text.Trim().TrimStart('#');
        return digits.Length == 6 && digits.All(Uri.IsHexDigit) ? DocumentCodec.ParseColor("#" + digits, Colors.Gray) : null;
    }

    private void Validate()
    {
        if (_selected < 0 || Typed() is not { } color) return;
        var preset = _palette.Presets[_selected];
        if (!_settings.Presets.TryGetValue(_palette.Key, out var mine) || mine is null) _settings.Presets[_palette.Key] = mine = new();
        if (color == preset.Color) mine.Remove(preset.Value);
        else mine[preset.Value] = DocumentCodec.Hex(color);
        IsOpen = false;
        _pick(ValueOf(_selected, color));
    }
}
