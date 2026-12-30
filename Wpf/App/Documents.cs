using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PriseDeNotes.Wpf;

/// <summary>Une image de note : affichée en miniature, l'original reste dans le fichier.</summary>
public sealed class NoteImage : FrameworkElement
{
    public const double MaxW = 240, MaxH = 200;
    public static readonly DependencyProperty PathProperty = DependencyProperty.Register(nameof(Path), typeof(string),
        typeof(NoteImage), new FrameworkPropertyMetadata(null,
            FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender,
            (d, _) => ((NoteImage)d).Load()));
    private static readonly Pen Border = Frozen(new Pen(new SolidColorBrush(Color.FromRgb(80, 80, 80)), 1));

    private BitmapSource? _thumb;
    private Size _size = new(120, 40);

    public string? Path { get => (string?)GetValue(PathProperty); set => SetValue(PathProperty, value); }
    public string Id => System.IO.Path.GetFileNameWithoutExtension(Path ?? "");

    private static T Frozen<T>(T value) where T : Freezable { value.Freeze(); return value; }

    private void Load()
    {
        _thumb = null;
        _size = new Size(120, 40);
        try
        {
            if (!File.Exists(Path)) return;
            int w, h;
            using (var stream = File.OpenRead(Path))
            {
                var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0];
                (w, h) = (frame.PixelWidth, frame.PixelHeight);
            }
            double scale = Math.Min(1, Math.Min(MaxW / w, MaxH / h));
            _size = new Size(Math.Max(1, w * scale), Math.Max(1, h * scale));
            _thumb = Read(Path, Math.Min(w, (int)Math.Ceiling(_size.Width * 2)));
        }
        catch (Exception e) when (NoteStore.IsIo(e) || e is NotSupportedException or FormatException) { }
    }

    /// <summary>Charge une image sans garder le fichier ouvert.</summary>
    public static BitmapSource Read(string path, int decodeWidth = 0)
    {
        using var stream = File.OpenRead(path);
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.DecodePixelWidth = decodeWidth;
        image.StreamSource = stream;
        image.EndInit();
        image.Freeze();
        return image;
    }

    protected override Size MeasureOverride(Size available) => _size;

    protected override void OnRender(DrawingContext dc)
    {
        var bounds = new Rect(_size);
        if (_thumb is not null) dc.DrawImage(_thumb, bounds);
        else
        {
            dc.DrawRectangle(Brushes.Transparent, null, bounds);
            dc.DrawText(new FormattedText("Image introuvable", System.Globalization.CultureInfo.CurrentCulture,
                FlowDirection.LeftToRight, new Typeface("Segoe UI"), 12, Brushes.Gray,
                VisualTreeHelper.GetDpi(this).PixelsPerDip), new Point(8, 12));
        }
        dc.DrawRectangle(null, Border, bounds);
    }
}

/// <summary>Passage entre le modèle enregistré et le FlowDocument affiché.</summary>
public static class DocumentCodec
{
    public const string DefaultFont = "Segoe UI";
    public const double DefaultSize = 11 * 96 / 72.0;   // 11 points

    public static Color ParseColor(string? hex, Color fallback)
    {
        try { return hex is null ? fallback : (Color)ColorConverter.ConvertFromString(hex); }
        catch (FormatException) { return fallback; }
    }

    public static string Hex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    public static bool IsLight(Color c) => 0.299 * c.R + 0.587 * c.G + 0.114 * c.B > 140;

    /// <summary>Couleur de texte par défaut lisible sur ce fond.</summary>
    public static Color InkFor(Color back) => IsLight(back) ? Color.FromRgb(26, 26, 26) : Color.FromRgb(226, 226, 226);

    // ───────────── Modèle → document ─────────────

    public static FlowDocument ToDocument(IEnumerable<BlockModel> blocks, Color ink, Func<string, string?> imagePath)
    {
        var doc = new FlowDocument
        {
            FontFamily = new FontFamily(DefaultFont), FontSize = DefaultSize,
            Foreground = new SolidColorBrush(ink), PagePadding = new Thickness(8, 6, 8, 6),
            TextAlignment = TextAlignment.Left,
        };
        var paragraph = new Style(typeof(Paragraph));
        paragraph.Setters.Add(new Setter(Block.MarginProperty, new Thickness(0)));
        doc.Resources.Add(typeof(Paragraph), paragraph);
        var list = new Style(typeof(List));
        list.Setters.Add(new Setter(Block.MarginProperty, new Thickness(0)));
        list.Setters.Add(new Setter(Block.PaddingProperty, new Thickness(28, 0, 0, 0)));
        doc.Resources.Add(typeof(List), list);
        foreach (var b in blocks) doc.Blocks.Add(ToBlock(b, imagePath));
        // Sans ligne après lui, on ne pourrait plus écrire sous un tableau.
        if (doc.Blocks.LastBlock is null or Table) doc.Blocks.Add(new Paragraph());
        return doc;
    }

    public static Block ToBlock(BlockModel model, Func<string, string?> imagePath)
    {
        if (model.Type is "ul" or "ol")
        {
            var list = new List { MarkerStyle = model.Type == "ol" ? TextMarkerStyle.Decimal : TextMarkerStyle.Disc };
            foreach (var blocks in model.Items ?? new())
            {
                var item = new ListItem();
                foreach (var b in blocks) item.Blocks.Add(ToBlock(b, imagePath));
                if (item.Blocks.Count == 0) item.Blocks.Add(new Paragraph());
                list.ListItems.Add(item);
            }
            if (list.ListItems.Count == 0) list.ListItems.Add(new ListItem(new Paragraph()));
            return list;
        }
        if (model.Type == "table") return ToTable(model, imagePath);
        var p = new Paragraph();
        if (Enum.TryParse<TextAlignment>(model.Align, out var align)) p.TextAlignment = align;
        foreach (var i in model.Inlines ?? new())
            if (ToInline(i, imagePath) is { } inline) p.Inlines.Add(inline);
        return p;
    }

    // Un gris moyen se voit sur tous les papiers, clairs ou sombres.
    private static readonly Brush TableLine = Brushes.Gray;

    private static Table ToTable(BlockModel model, Func<string, string?> imagePath)
    {
        var rows = (model.Rows ?? new()).Where(r => r.Count > 0).ToList();
        if (rows.Count == 0) rows.Add(new() { new CellModel() });
        var table = new Table
        {
            CellSpacing = 0, Margin = new Thickness(0, 4, 0, 4), BorderBrush = TableLine, BorderThickness = new Thickness(1, 1, 0, 0),
        };
        var guess = ColumnWeights(rows);
        var widths = model.Columns is { } kept && kept.Count == guess.Count && kept.All(w => w is > 0 and < 100000) ? kept : guess;
        // WPF prend ces largeurs pour des pourcentages : au-delà de 100, les dernières colonnes seraient écrasées.
        double total = widths.Sum();
        if (total is < 95 or > 100.01) widths = widths.Select(w => Math.Max(1, Math.Floor(1000 * w / total) / 10)).ToList();
        foreach (var w in widths) table.Columns.Add(new TableColumn { Width = new GridLength(w, GridUnitType.Star) });
        var group = new TableRowGroup();
        for (int i = 0; i < rows.Count; i++) group.Rows.Add(ToRow(rows[i], imagePath, rows.Count - i));
        table.RowGroups.Add(group);
        return table;
    }

    public static TableRow ToRow(IEnumerable<CellModel> cells, Func<string, string?> imagePath, int rowsLeft = 1)
    {
        var row = new TableRow();
        foreach (var c in cells)
        {
            var cell = new TableCell { Padding = new Thickness(8, 4, 8, 4), BorderBrush = TableLine, BorderThickness = new Thickness(0, 0, 1, 1) };
            if (c.ColSpan > 1) cell.ColumnSpan = Math.Min(c.ColSpan, 100);
            if (c.RowSpan > 1 && rowsLeft > 1) cell.RowSpan = Math.Min(c.RowSpan, rowsLeft);
            foreach (var b in c.Blocks) cell.Blocks.Add(ToBlock(b, imagePath));
            if (cell.Blocks.Count == 0) cell.Blocks.Add(new Paragraph());
            row.Cells.Add(cell);
        }
        return row;
    }

    /// <summary>Largeurs tirées du contenu : le mot le plus long doit tenir, et une colonne très remplie ne doit pas écraser les autres.</summary>
    private static List<double> ColumnWeights(List<List<CellModel>> rows)
    {
        var weights = new List<double>();
        var taken = new List<int>();   // lignes encore occupées, colonne par colonne, par une cellule fusionnée
        foreach (var row in rows)
        {
            int column = 0;
            void Grow(int count) { while (taken.Count < count) { taken.Add(0); weights.Add(4); } }
            var next = new List<(int Column, int Rows)>();
            foreach (var cell in row)
            {
                while (column < taken.Count && taken[column] > 0) column++;
                int span = Math.Clamp(cell.ColSpan, 1, 100);
                Grow(column + span);
                if (span == 1)
                {
                    foreach (var p in cell.Blocks.SelectMany(b => b.Paragraphs()))
                    {
                        var text = string.Concat((p.Inlines ?? new()).Select(i => i.Text ?? (i.Image is null ? "" : new string('x', 30))));
                        double all = text.Length <= 30 ? text.Length : Math.Sqrt(text.Length * 30.0);
                        int word = Math.Min(40, text.Split((char[]?)null).Max(w => w.Length));
                        weights[column] = Math.Max(weights[column], Math.Round(Math.Max(all, word) + 3, 1));
                    }
                }
                for (int i = 0; i < span; i++) next.Add((column + i, Math.Clamp(cell.RowSpan, 1, 100)));
                column += span;
            }
            foreach (var (c, count) in next) taken[c] = Math.Max(taken[c], count);
            for (int i = 0; i < taken.Count; i++) if (taken[i] > 0) taken[i]--;
        }
        return weights;
    }

    public static Inline? ToInline(InlineModel i, Func<string, string?> imagePath)
    {
        if (i.Break) return new LineBreak();
        if (i.Image is not null)
            return imagePath(i.Image) is { } path ? new InlineUIContainer(new NoteImage { Path = path }) : null;
        var run = new Run(i.Text ?? "");
        if (i.Bold) run.FontWeight = FontWeights.Bold;
        if (i.Italic) run.FontStyle = FontStyles.Italic;
        if (i.Underline || i.Strike) run.TextDecorations = Decorations(i.Underline, i.Strike);
        if (i.Font is { Length: > 0 }) run.FontFamily = new FontFamily(i.Font);
        if (i.Size is > 0 and < 1000) run.FontSize = i.Size.Value;
        if (i.Back is not null)
        {
            // Sans couleur choisie, le texte surligné suit son surlignage et non le thème : il reste lisible partout.
            var back = ParseColor(i.Back, Colors.Transparent);
            run.Background = new SolidColorBrush(back);
            run.Foreground = new SolidColorBrush(InkFor(back));
        }
        if (i.Color is not null) run.Foreground = new SolidColorBrush(ParseColor(i.Color, Colors.Gray));
        return run;
    }

    public static TextDecorationCollection Decorations(bool underline, bool strike)
    {
        var all = new TextDecorationCollection();
        if (underline) all.Add(TextDecorations.Underline);
        if (strike) all.Add(TextDecorations.Strikethrough);
        return all;
    }

    public static bool Has(object? decorations, TextDecorationLocation where) =>
        decorations is TextDecorationCollection c && c.Any(d => d.Location == where);

    /// <summary>Écrit le document en RTF. Le convertisseur ne connaît que les Image standard : on y remplace les nôtres.</summary>
    public static void SaveRtf(FlowDocument doc, Stream stream)
    {
        var pictures = new List<InlineUIContainer>();
        for (var p = doc.ContentStart; p is not null; p = p.GetNextContextPosition(LogicalDirection.Forward))
            if (p.GetAdjacentElement(LogicalDirection.Forward) is NoteImage && p.Parent is InlineUIContainer c) pictures.Add(c);
        foreach (var c in pictures)
        {
            var image = (NoteImage)c.Child;
            if (!File.Exists(image.Path)) continue;
            var source = NoteImage.Read(image.Path);
            c.Child = new Image { Source = source, Width = source.PixelWidth, Height = source.PixelHeight };
        }
        // Le convertisseur RTF ne comprend pas les largeurs relatives.
        foreach (var table in doc.Blocks.OfType<Table>())
        {
            double total = table.Columns.Sum(c => c.Width.Value);
            foreach (var c in table.Columns) c.Width = new GridLength(620 * c.Width.Value / total);
        }
        new TextRange(doc.ContentStart, doc.ContentEnd).Save(stream, DataFormats.Rtf);
    }

    // ───────────── Document → modèle ─────────────

    /// <param name="importImage">Enregistre une image étrangère (collage RTF) et renvoie son identifiant.</param>
    public static List<BlockModel> FromDocument(FlowDocument doc, Color ink, Func<BitmapSource, string?>? importImage = null) =>
        new Reader(ink, importImage).Blocks(doc.Blocks);

    public static BlockModel FromBlock(Block block, Color ink) => new Reader(ink, null).Block(block).First();

    public static List<CellModel> FromRow(TableRow row, Color ink) => new Reader(ink, null).Row(row);

    private sealed class Reader
    {
        private bool _inTable;
        private readonly Color _ink;
        private readonly Func<BitmapSource, string?>? _import;
        public Reader(Color ink, Func<BitmapSource, string?>? import) { _ink = ink; _import = import; }

        public List<BlockModel> Blocks(IEnumerable<Block> blocks) => blocks.SelectMany(Block).ToList();

        public IEnumerable<BlockModel> Block(Block block)
        {
            switch (block)
            {
                case Paragraph p:
                    var inlines = new List<InlineModel>();
                    foreach (var i in p.Inlines) Inline(i, false, false, null, inlines);
                    return new[] { new BlockModel
                    {
                        Align = p.TextAlignment == TextAlignment.Left ? null : p.TextAlignment.ToString(),
                        Inlines = inlines.Count == 0 ? null : inlines,
                    } };
                case List l:
                    bool ordered = l.MarkerStyle is TextMarkerStyle.Decimal or TextMarkerStyle.LowerLatin
                        or TextMarkerStyle.UpperLatin or TextMarkerStyle.LowerRoman or TextMarkerStyle.UpperRoman;
                    return new[] { new BlockModel
                    {
                        Type = ordered ? "ol" : "ul",
                        Items = l.ListItems.Select(i => Blocks(i.Blocks)).ToList(),
                    } };
                case Section s: return Blocks(s.Blocks);
                case Table t when !_inTable:
                    var rows = t.RowGroups.SelectMany(g => g.Rows).Select(Row).Where(r => r.Count > 0).ToList();
                    if (rows.Count == 0) return Array.Empty<BlockModel>();
                    // Relatives à l'origine, ou en pixels si l'utilisateur a tiré un bord de colonne.
                    var widths = t.Columns.Select(c => c.Width.IsAuto ? 0 : Math.Round(c.Width.Value, 1)).ToList();
                    return new[] { new BlockModel { Type = "table", Rows = rows, Columns = widths.Count > 0 && widths.All(w => w > 0) ? widths : null } };
                case Table t: return t.RowGroups.SelectMany(g => g.Rows).SelectMany(r => r.Cells).SelectMany(c => Blocks(c.Blocks));
                case BlockUIContainer { Child: { } child } when Picture(child) is { } image:
                    return new[] { new BlockModel { Inlines = new() { image } } };
                default: return Array.Empty<BlockModel>();
            }
        }

        public List<CellModel> Row(TableRow row)
        {
            _inTable = true;
            try
            {
                return row.Cells.Select(c => new CellModel
                {
                    Blocks = Blocks(c.Blocks), ColSpan = c.ColumnSpan > 1 ? c.ColumnSpan : 0, RowSpan = c.RowSpan > 1 ? c.RowSpan : 0,
                }).ToList();
            }
            finally { _inTable = false; }
        }

        private InlineModel? Picture(UIElement? child)
        {
            var id = child switch
            {
                NoteImage n => n.Id,
                Image { Source: BitmapSource source } => _import?.Invoke(source),
                _ => null,
            };
            return NoteStore.IsImageId(id) ? new InlineModel { Image = id } : null;
        }

        private void Inline(Inline inline, bool underline, bool strike, Color? back, List<InlineModel> into)
        {
            // Soulignement et surlignage ne s'héritent pas en WPF : on les cumule en descendant.
            underline |= inline is Underline || Has(inline.TextDecorations, TextDecorationLocation.Underline);
            strike |= Has(inline.TextDecorations, TextDecorationLocation.Strikethrough);
            if (inline.Background is SolidColorBrush { Color.A: > 0 } b) back = b.Color;
            switch (inline)
            {
                case Span span:
                    foreach (var child in span.Inlines) Inline(child, underline, strike, back, into);
                    break;
                case LineBreak: into.Add(new InlineModel { Break = true }); break;
                case InlineUIContainer c when Picture(c.Child) is { } image: into.Add(image); break;
                case Run { Text.Length: > 0 } run:
                    var ink = (run.Foreground as SolidColorBrush)?.Color ?? _ink;
                    var model = new InlineModel
                    {
                        Text = run.Text,
                        Bold = run.FontWeight.ToOpenTypeWeight() >= 600,
                        Italic = run.FontStyle != FontStyles.Normal,
                        Underline = underline, Strike = strike,
                        Font = run.FontFamily.Source == DefaultFont ? null : run.FontFamily.Source,
                        Size = Math.Abs(run.FontSize - DefaultSize) < 0.01 ? null : Math.Round(run.FontSize, 2),
                        Color = ink == _ink ? null : Hex(ink),
                        Back = back is null ? null : Hex(back.Value),
                    };
                    if (into.Count > 0 && into[^1] is { Text: not null } last && last with { Text = null } == model with { Text = null })
                        into[^1] = last with { Text = last.Text + model.Text };
                    else into.Add(model);
                    break;
            }
        }
    }
}

/// <summary>
/// Texte brut d'un document et correspondance entre une position dans ce texte et un TextPointer.
/// Chaque fin de paragraphe et saut de ligne vaut « \n », chaque image « \uFFFC ».
/// </summary>
public sealed class TextMap
{
    private readonly List<(int Offset, int Length, TextPointer Start)> _segments = new();
    public string Text { get; }

    /// <param name="columns">Sépare les cellules d'une même ligne de tableau par une tabulation, pour l'export en texte.</param>
    public TextMap(FlowDocument doc, bool columns = false)
    {
        var text = new System.Text.StringBuilder();
        void Add(string s, TextPointer at) { _segments.Add((text.Length, s.Length, at)); text.Append(s); }
        for (var p = doc.ContentStart; p is not null; p = p.GetNextContextPosition(LogicalDirection.Forward))
            switch (p.GetPointerContext(LogicalDirection.Forward))
            {
                case TextPointerContext.Text: Add(p.GetTextInRun(LogicalDirection.Forward), p); break;
                case TextPointerContext.EmbeddedElement: Add("\uFFFC", p); break;
                case TextPointerContext.ElementStart when p.GetAdjacentElement(LogicalDirection.Forward) is LineBreak: Add("\n", p); break;
                case TextPointerContext.ElementEnd when p.Parent is Paragraph end:
                    Add(columns && end.Parent is TableCell { Parent: TableRow row } cell && end.NextBlock is null && row.Cells[^1] != cell ? "\t" : "\n", p);
                    break;
            }
        // Le dernier paragraphe n'est pas suivi d'un saut de ligne.
        if (text.Length > 0 && text[^1] == '\n') { text.Length--; _segments.RemoveAt(_segments.Count - 1); }
        Text = text.ToString();
    }

    private int SegmentAt(int offset)
    {
        int low = 0, high = _segments.Count - 1;
        while (low < high)
        {
            int mid = (low + high + 1) / 2;
            if (_segments[mid].Offset <= offset) low = mid; else high = mid - 1;
        }
        return low;
    }

    /// <summary>Plage couvrant les caractères [start, start + length[ ; length doit être positif.</summary>
    public TextRange Range(int start, int length)
    {
        var (from, to) = Ends(start, length);
        return new TextRange(from, to);
    }

    /// <summary>Les deux bouts, dans leur morceau de texte et insensibles à ce qui est inséré à leur place.</summary>
    public (TextPointer Start, TextPointer End) Ends(int start, int length)
    {
        var a = _segments[SegmentAt(start)];
        var b = _segments[SegmentAt(start + length - 1)];
        int end = start + length - b.Offset;
        // Un saut de ligne se termine au début de la ligne suivante.
        var last = Text[start + length - 1] == '\n' ? b.Start.GetNextInsertionPosition(LogicalDirection.Forward)
            : end == b.Length && b.Start.GetPointerContext(LogicalDirection.Forward) != TextPointerContext.Text
            ? b.Start.GetNextContextPosition(LogicalDirection.Forward) : b.Start.GetPositionAtOffset(end, LogicalDirection.Backward);
        return (a.Start.GetPositionAtOffset(start - a.Offset, LogicalDirection.Backward) ?? a.Start, last ?? b.Start);
    }

    public int OffsetOf(TextPointer pointer)
    {
        int low = 0, high = _segments.Count;
        while (low < high)
        {
            int mid = (low + high) / 2;
            if (_segments[mid].Start.CompareTo(pointer) <= 0) low = mid + 1; else high = mid;
        }
        if (low == 0) return 0;
        var s = _segments[low - 1];
        return s.Offset + Math.Clamp(s.Start.GetOffsetToPosition(pointer), 0, s.Length);
    }
}
