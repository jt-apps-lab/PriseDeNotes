using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;

namespace PriseDeNotes.Wpf;

/// <summary>Adresse internet repérée dans le texte brut d'une note.</summary>
public sealed record Link(int Index, int Length, Uri Target);

public static class Links
{
    private static readonly Regex Address = new(@"(?<![\w@])(?:https?://|www\.)[^\s<>""«»“”\uFFFC]+",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public static List<Link> Find(string text)
    {
        var links = new List<Link>();
        foreach (Match m in Address.Matches(text))
        {
            var s = Trim(m.Value);
            var full = s.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? "https://" + s : s;
            // Seul le web s'ouvre d'un clic : jamais un fichier ni un programme.
            if (Uri.TryCreate(full, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" && uri.Host.Trim('.').Length > 0
                && !uri.Host.Equals("www.", StringComparison.OrdinalIgnoreCase))
                links.Add(new Link(m.Index, s.Length, uri));
        }
        return links;
    }

    /// <summary>La ponctuation de la phrase et une parenthèse fermante sans ouvrante ne font pas partie de l'adresse.</summary>
    private static string Trim(string s)
    {
        while (s.Length > 0)
        {
            char c = s[^1], open = c switch { ')' => '(', ']' => '[', '}' => '{', _ => '\0' };
            if (!(open != '\0' ? s.Count(x => x == c) > s.Count(x => x == open) : ".,;:!?'’…*".Contains(c))) break;
            s = s[..^1];
        }
        return s;
    }
}

/// <summary>
/// Montre les liens en bleu souligné sans rien changer à la note : la couleur est un effet de rendu,
/// le trait est dessiné par-dessus. Ni l'enregistrement ni l'historique d'annulation ne les voient.
/// </summary>
internal sealed class LinkLayer : FrameworkElement
{
    // Posé par un style et non directement sur le texte : une valeur directe entrerait dans l'historique d'annulation.
    private static readonly DependencyProperty EffectsProperty = DependencyProperty.RegisterAttached("Effects",
        typeof(TextEffectCollection), typeof(LinkLayer), new PropertyMetadata(null));

    private static readonly Brush OnDark = Frozen(Color.FromRgb(108, 182, 255)), OnLight = Frozen(Color.FromRgb(0, 90, 180));

    private sealed record Piece(Run Run, int Start, int Length);

    private readonly NoteEditor _owner;
    private readonly HashSet<Run> _colored = new();
    private TextMap? _map;
    private List<Link> _links = new();
    private bool _pending;

    public LinkLayer(NoteEditor owner) { _owner = owner; IsHitTestVisible = false; ClipToBounds = true; }

    private static Brush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    public static void Prepare(FlowDocument doc)
    {
        var style = new Style(typeof(Run));
        style.Setters.Add(new Setter(TextElement.TextEffectsProperty,
            new Binding { Path = new PropertyPath(EffectsProperty), RelativeSource = RelativeSource.Self }));
        doc.Resources[typeof(Run)] = style;
    }

    /// <summary>Le texte a changé : tout est recalculé une seule fois, avant le prochain affichage.</summary>
    public void Refresh()
    {
        if (_pending) return;
        _pending = true;
        Dispatcher.BeginInvoke(DispatcherPriority.DataBind, () => { _pending = false; Update(); });
    }

    public IReadOnlyList<Link> Current { get { Update(); return _links; } }

    private void Update()
    {
        var map = _owner.Map;
        if (map == _map) return;
        _map = map;
        _links = Links.Find(map.Text);
        var wanted = new Dictionary<Run, TextEffectCollection>();
        foreach (var piece in _links.SelectMany(Pieces))
        {
            if (!wanted.TryGetValue(piece.Run, out var effects)) wanted[piece.Run] = effects = new TextEffectCollection();
            // WPF compte les positions d'un effet depuis le début du document, et non du morceau qui le porte.
            int at = _owner.Box.Document.ContentStart.GetOffsetToPosition(piece.Run.ContentStart) + piece.Start;
            effects.Add(new TextEffect(null, BrushFor(piece.Run), null, at, piece.Length));
        }
        foreach (var run in _colored.Where(r => !wanted.ContainsKey(r)).ToList())
        {
            run.ClearValue(EffectsProperty);
            _colored.Remove(run);
        }
        foreach (var (run, effects) in wanted)
        {
            _colored.Add(run);
            if (run.GetValue(EffectsProperty) is TextEffectCollection now && Same(now, effects)) continue;
            effects.Freeze();
            run.SetValue(EffectsProperty, effects);
        }
        InvalidateVisual();
    }

    private static bool Same(TextEffectCollection a, TextEffectCollection b) => a.Count == b.Count && a.Zip(b).All(p =>
        p.First.PositionStart == p.Second.PositionStart && p.First.PositionCount == p.Second.PositionCount
        && p.First.Foreground == p.Second.Foreground);

    /// <summary>Le texte est déjà lisible sur son fond, papier ou surlignage : sa clarté dit quel bleu prendre.</summary>
    private static Brush BrushFor(Run run) =>
        run.Foreground is SolidColorBrush ink && DocumentCodec.IsLight(ink.Color) ? OnDark : OnLight;

    /// <summary>Un lien peut traverser plusieurs mises en forme, donc plusieurs morceaux de texte.</summary>
    private IEnumerable<Piece> Pieces(Link link)
    {
        var (start, end) = _map!.Ends(link.Index, link.Length);
        for (var p = start; p is not null && p.CompareTo(end) < 0; p = p.GetNextContextPosition(LogicalDirection.Forward))
        {
            if (p.GetPointerContext(LogicalDirection.Forward) != TextPointerContext.Text || p.Parent is not Run run) continue;
            int length = Math.Min(p.GetTextRunLength(LogicalDirection.Forward), p.GetOffsetToPosition(end));
            if (length > 0) yield return new Piece(run, run.ContentStart.GetOffsetToPosition(p), length);
        }
    }

    /// <summary>Un rectangle par ligne affichée : une longue adresse passe à la ligne.</summary>
    private static List<Rect> Rects(Piece piece)
    {
        var lines = new List<Rect>();
        for (int i = 0; i < piece.Length; i++)
        {
            var a = piece.Run.ContentStart.GetPositionAtOffset(piece.Start + i)?.GetCharacterRect(LogicalDirection.Forward) ?? Rect.Empty;
            var b = piece.Run.ContentStart.GetPositionAtOffset(piece.Start + i + 1)?.GetCharacterRect(LogicalDirection.Backward) ?? Rect.Empty;
            if (a.IsEmpty || b.IsEmpty || Math.Abs(a.Top - b.Top) > 1) continue;
            var r = new Rect(a.TopLeft, b.BottomRight);
            if (lines.Count > 0 && Math.Abs(lines[^1].Top - r.Top) < 1) lines[^1] = Rect.Union(lines[^1], r);
            else lines.Add(r);
        }
        return lines;
    }

    /// <summary>Lien dessiné sous ce point de la zone de texte.</summary>
    public Link? At(Point point)
    {
        if (Current.Count == 0 || _owner.PositionAt(point) is not { } at) return null;
        int offset = _map!.OffsetOf(at);
        return _links.FirstOrDefault(l => offset >= l.Index && offset <= l.Index + l.Length
            && Pieces(l).SelectMany(Rects).Any(r => r.Contains(point)));
    }

    public Link? AtCaret()
    {
        if (Current.Count == 0) return null;
        int offset = _map!.OffsetOf(_owner.Box.CaretPosition);
        return _links.FirstOrDefault(l => offset >= l.Index && offset <= l.Index + l.Length);
    }

    protected override void OnRender(DrawingContext dc) => _owner.Draw(() => Paint(dc));

    private void Paint(DrawingContext dc)
    {
        var box = _owner.Box;
        if (_links.Count == 0 || _map != _owner.Map) return;
        var top = box.GetPositionFromPoint(new Point(0, 0), true);
        var bottom = box.GetPositionFromPoint(new Point(box.ActualWidth, box.ActualHeight), true);
        if (top is null || bottom is null) return;
        int from = _map.OffsetOf(top), to = _map.OffsetOf(bottom);
        foreach (var piece in _links.SkipWhile(l => l.Index + l.Length < from).TakeWhile(l => l.Index <= to).SelectMany(Pieces))
        {
            var font = piece.Run.FontFamily;
            double descent = (font.LineSpacing - font.Baseline) * piece.Run.FontSize, thickness = Math.Max(1, piece.Run.FontSize / 16);
            foreach (var r in Rects(piece))
                dc.DrawRectangle(BrushFor(piece.Run), null, new Rect(r.Left, Math.Round(r.Bottom - descent + thickness), r.Width, thickness));
        }
    }
}
