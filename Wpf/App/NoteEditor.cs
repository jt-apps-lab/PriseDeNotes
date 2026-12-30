using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace PriseDeNotes.Wpf;

/// <summary>Zone de texte riche, numéros de ligne, surlignage des résultats et commandes d'édition.</summary>
public sealed class NoteEditor : Grid
{
    private const string FragmentFormat = "PriseDeNotes.Fragment";
    private sealed record Fragment(Guid Note, List<BlockModel> Blocks);

    private readonly Gutter _gutter;
    private readonly MatchLayer _matches;
    private readonly LinkLayer _links;
    private Link? _pressed;
    private readonly ScaleTransform _scale = new(1, 1);
    private NoteStore? _store;
    private Note? _note;
    private Color _ink = DocumentCodec.InkFor(Colors.Black);
    private bool _loading, _wrap = true;
    private TextMap? _map;
    private List<Paragraph>? _paragraphs;
    private Dictionary<Paragraph, int>? _lineOf;

    public RichTextBox Box { get; } = new()
    {
        AcceptsTab = true, BorderThickness = new Thickness(0), Background = Brushes.Transparent,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        IsInactiveSelectionHighlightEnabled = true, SelectionBrush = new SolidColorBrush(Color.FromRgb(38, 120, 200)),
        SelectionOpacity = 0.45, AllowDrop = true, FocusVisualStyle = null,
    };

    /// <summary>Le contenu a été modifié par l'utilisateur.</summary>
    public event Action? Edited;
    public event Action<NoteImage>? ImageOpened;
    public event Action<Uri>? LinkOpened;
    public event Action<string>? Failed;

    public NoteEditor()
    {
        LayoutTransform = _scale;
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        ColumnDefinitions.Add(new ColumnDefinition());
        ClipToBounds = true;
        _gutter = new Gutter(this);
        _matches = new MatchLayer(this) { IsHitTestVisible = false, ClipToBounds = true };
        SetColumn(Box, 1);
        SetColumn(_matches, 1);
        _links = new LinkLayer(this);
        SetColumn(_links, 1);
        Children.Add(_gutter);
        Children.Add(Box);
        Children.Add(_links);
        Children.Add(_matches);

        Box.Language = System.Windows.Markup.XmlLanguage.GetLanguage("fr-FR");
        System.Windows.Automation.AutomationProperties.SetName(Box, "Contenu de la note");
        Box.TextChanged += (_, _) =>
        {
            Invalidate();
            if (!_loading) Edited?.Invoke();
        };
        Box.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, _) => Redraw()));
        Box.SizeChanged += (_, _) => { UpdatePageWidth(); Redraw(); };
        Box.SelectionChanged += (_, _) => _gutter.InvalidateVisual();
        Box.PreviewKeyDown += OnKey;
        Box.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (e.OriginalSource is NoteImage image && Box.Selection.Text.Length == 0) ImageOpened?.Invoke(image);
            else if (_pressed is { } link && Box.Selection.IsEmpty && _links.At(e.GetPosition(Box)) == link) LinkOpened?.Invoke(link.Target);
            _pressed = null;
        };
        // Avec une touche enfoncée (Maj pour étendre la sélection…), le clic garde son rôle d'édition.
        Box.PreviewMouseLeftButtonDown += (_, e) =>
            _pressed = e.ClickCount == 1 && Keyboard.Modifiers is ModifierKeys.None or ModifierKeys.Control ? _links.At(e.GetPosition(Box)) : null;
        // La zone de texte impose son curseur : on passe après elle.
        Box.AddHandler(Mouse.QueryCursorEvent, new QueryCursorEventHandler((_, e) =>
        {
            if (e.LeftButton == MouseButtonState.Pressed || _links.At(e.GetPosition(Box)) is null) return;
            e.Cursor = Cursors.Hand;
            e.Handled = true;
        }), true);
        Box.PreviewDragOver += (_, e) =>
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
        };
        Box.PreviewDrop += (_, e) =>
        {
            if (e.Data.GetData(DataFormats.FileDrop) is not string[] files) return;
            e.Handled = true;
            if (PositionAt(e.GetPosition(Box)) is { } at) Box.CaretPosition = at;
            InsertImageFiles(files);
        };
        DataObject.AddCopyingHandler(Box, OnCopying);
        DataObject.AddPastingHandler(Box, OnPasting);
    }

    // ───────────── Contenu ─────────────

    public void Load(NoteStore store, Note note, NoteTab tab)
    {
        _loading = true;
        try
        {
            _store = store;
            _note = note;
            _ink = DocumentCodec.InkFor(Themes.PaperOf(note.BackColor));
            Box.CaretBrush = new SolidColorBrush(_ink);
            var doc = DocumentCodec.ToDocument(tab.Blocks, _ink, PathOf);
            LinkLayer.Prepare(doc);
            Box.Document = doc;
            Box.CaretPosition = Box.Document.ContentStart;
            _matches.Clear();
            Invalidate();
            Box.ScrollToHome();
        }
        finally { _loading = false; }
    }

    public void StoreTo(NoteTab tab)
    {
        tab.Blocks = DocumentCodec.FromDocument(Box.Document, _ink);
        tab.Text = Map.Text;
    }

    private string? PathOf(string id) =>
        _store is not null && _note is not null && NoteStore.IsImageId(id) ? _store.ImagePath(_note, id) : null;

    public TextMap Map => _map ??= new TextMap(Box.Document);

    public Link? LinkAt(Point point) => _links.At(point);
    public Link? LinkAtCaret() => _links.AtCaret();

    private void Invalidate()
    {
        _map = null;
        _paragraphs = null;
        _lineOf = null;
        _links.Refresh();
        UpdatePageWidth();
        Redraw();
    }

    // Après la mise en page : les coordonnées des lignes ne sont justes qu'à ce moment.
    private void Redraw() => Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
    {
        _gutter.InvalidateMeasure();
        _gutter.InvalidateVisual();
        _matches.InvalidateVisual();
        _links.InvalidateVisual();
    });

    private bool _retry;

    /// <summary>
    /// Dessine une couche. WPF le demande parfois avant d'avoir placé le texte, et refuse alors d'en donner
    /// les positions : la couche est redessinée dès qu'il a fini.
    /// </summary>
    internal void Draw(Action draw)
    {
        if (Box.ActualHeight <= 0) return;
        try { draw(); }
        catch (InvalidOperationException)
        {
            if (_retry) return;
            _retry = true;
            // Priorité basse : la mise en page passe d'abord.
            Dispatcher.BeginInvoke(DispatcherPriority.Background, () => { _retry = false; Redraw(); });
        }
    }

    /// <summary>Position du texte sous ce point, ou null si le texte n'est pas encore placé.</summary>
    internal TextPointer? PositionAt(Point point)
    {
        try { return Box.GetPositionFromPoint(point, true); }
        catch (InvalidOperationException) { return null; }
    }

    // ───────────── Affichage ─────────────

    public bool LineNumbers
    {
        get => _gutter.Visibility == Visibility.Visible;
        set => _gutter.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
    }

    public bool WordWrap
    {
        get => _wrap;
        set
        {
            _wrap = value;
            Box.HorizontalScrollBarVisibility = value ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
            UpdatePageWidth();
            Redraw();
        }
    }

    public double Zoom
    {
        get => _scale.ScaleX;
        set { _scale.ScaleX = _scale.ScaleY = Math.Clamp(Math.Round(value, 2), 0.5, 4); Redraw(); }
    }

    private void UpdatePageWidth()
    {
        if (_wrap) { Box.Document.PageWidth = double.NaN; return; }
        // FlowDocument n'a pas de mode « sans retour » : la page prend la largeur de la plus longue ligne.
        double widest = 0;
        // Les cellules d'un tableau gardent leur retour à la ligne : le tableau se partage la largeur de la page.
        foreach (var p in Paragraphs.Where(p => Up<Table>(p) is null))
        {
            double width = 0;
            foreach (var i in p.Inlines) width += WidthOf(i);
            widest = Math.Max(widest, width);
        }
        Box.Document.PageWidth = Math.Max(Math.Max(100, Box.ActualWidth - 20), widest + 80);
    }

    private static double WidthOf(Inline inline) => inline switch
    {
        Span s => s.Inlines.Sum(WidthOf),
        InlineUIContainer => NoteImage.MaxW,
        Run r => new FormattedText(r.Text.Replace("\t", "        "), CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface(r.FontFamily, r.FontStyle, r.FontWeight, r.FontStretch), r.FontSize, Brushes.Black, 1)
            .WidthIncludingTrailingWhitespace,
        _ => 0,
    };

    // ───────────── Lignes ─────────────

    public IReadOnlyList<Paragraph> Paragraphs => _paragraphs ??= Walk(Box.Document.Blocks).ToList();

    private static IEnumerable<Paragraph> Walk(IEnumerable<Block> blocks)
    {
        foreach (var b in blocks)
            if (b is Paragraph p) yield return p;
            else if (b is List l) foreach (var x in l.ListItems.SelectMany(i => Walk(i.Blocks))) yield return x;
            else if (b is Section s) foreach (var x in Walk(s.Blocks)) yield return x;
            else if (b is Table t)
                foreach (var x in t.RowGroups.SelectMany(g => g.Rows).SelectMany(r => r.Cells).SelectMany(c => Walk(c.Blocks))) yield return x;
    }

    /// <summary>L'élément de ce type qui contient celui-ci, ou lui-même.</summary>
    private static T? Up<T>(DependencyObject? element) where T : TextElement
    {
        while (element is TextElement and not T) element = ((TextElement)element).Parent;
        return element as T;
    }

    internal int LineOf(Paragraph? p)
    {
        _lineOf ??= Paragraphs.Select((x, i) => (x, i)).ToDictionary(t => t.x, t => t.i);
        return p is not null && _lineOf.TryGetValue(p, out var line) ? line : 0;
    }

    public (int Line, int Column) Caret
    {
        get
        {
            var caret = Box.CaretPosition;
            if (caret.Paragraph is not { } p) return (1, 1);
            return (LineOf(p) + 1, new TextRange(p.ContentStart, caret).Text.Length + 1);
        }
    }

    public void GoToLine(int line)
    {
        var p = Paragraphs[Math.Clamp(line, 1, Paragraphs.Count) - 1];
        Box.CaretPosition = p.ContentStart;
        Reveal(p.ContentStart);
        Box.Focus();
    }

    private void Reveal(TextPointer at)
    {
        Box.UpdateLayout();
        var r = at.GetCharacterRect(LogicalDirection.Forward);
        if (r.IsEmpty) return;
        if (r.Top < 0 || r.Bottom > Box.ViewportHeight)
            Box.ScrollToVerticalOffset(Box.VerticalOffset + r.Top - Box.ViewportHeight / 3);
        if (!_wrap && (r.Left < 0 || r.Right > Box.ViewportWidth))
            Box.ScrollToHorizontalOffset(Box.HorizontalOffset + r.Left - Box.ViewportWidth / 3);
    }

    /// <summary>Paragraphes touchés par la sélection. Une sélection finissant en début de ligne n'inclut pas cette ligne.</summary>
    private List<Paragraph> SelectedParagraphs()
    {
        // « Tout sélectionner » place ses bouts hors des paragraphes : on les ramène à une position de texte.
        int first = LineOf(Box.Selection.Start.GetInsertionPosition(LogicalDirection.Forward).Paragraph);
        int last = LineOf(Box.Selection.End.GetInsertionPosition(LogicalDirection.Backward).Paragraph);
        if (last > first && Box.Selection.End.CompareTo(Paragraphs[last].ContentStart) <= 0) last--;
        return Paragraphs.Skip(first).Take(last - first + 1).ToList();
    }

    /// <summary>Une seule étape d'annulation pour toute l'opération.</summary>
    private void Edit(Action action)
    {
        Box.BeginChange();
        try { action(); }
        finally { Box.EndChange(); }
    }

    /// <summary>Dans un tableau, une « ligne » est une rangée entière. Null si la sélection n'est pas dans un seul tableau.</summary>
    private List<TableRow>? SelectedRows()
    {
        var lines = SelectedParagraphs();
        return Up<Table>(lines[0]) is { } table && lines.All(l => Up<Table>(l) == table)
            ? lines.Select(l => Up<TableRow>(l)!).Distinct().ToList() : null;
    }

    /// <summary>Les lignes sélectionnées ; un tableau pris dans une sélection plus large compte en entier.</summary>
    private List<Block> SelectedBlocks() => SelectedParagraphs().Select(p => (Block?)Up<Table>(p) ?? p).Distinct().ToList();

    private static List<TableRow> AllRows(TableRow row) => Up<Table>(row)!.RowGroups.SelectMany(g => g.Rows).ToList();

    private static void InsertRow(TableRow beside, TableRow row, bool after)
    {
        var rows = ((TableRowGroup)beside.Parent).Rows;
        rows.Insert(rows.IndexOf(beside) + (after ? 1 : 0), row);
    }

    private TableRow Copy(TableRow row) => DocumentCodec.ToRow(DocumentCodec.FromRow(row, _ink), PathOf);

    /// <summary>Sans ligne après lui, on ne pourrait plus écrire sous un tableau.</summary>
    private void KeepLastLine()
    {
        if (Box.Document.Blocks.LastBlock is null or Table) Box.Document.Blocks.Add(new Paragraph());
    }

    public void DuplicateLines() => Edit(() =>
    {
        if (SelectedRows() is { } rows)
        {
            var last = rows[^1];
            foreach (var row in rows)
            {
                var copy = Copy(row);
                InsertRow(last, copy, after: true);
                last = copy;
            }
            return;
        }
        var lines = SelectedBlocks();
        Block after = lines[^1];
        foreach (var p in lines)
        {
            var copy = DocumentCodec.ToBlock(DocumentCodec.FromBlock(p, _ink), PathOf);
            after.SiblingBlocks.InsertAfter(after, copy);
            after = copy;
        }
    });

    public void DeleteLines() => Edit(() =>
    {
        int index = LineOf(SelectedParagraphs()[0]);
        if (SelectedRows() is { } rows)
        {
            var table = Up<Table>(rows[0])!;
            index = LineOf(Walk(rows[0].Cells[0].Blocks).FirstOrDefault());
            foreach (var row in rows) ((TableRowGroup)row.Parent).Rows.Remove(row);
            if (table.RowGroups.All(g => g.Rows.Count == 0)) Remove(table);
        }
        else foreach (var p in SelectedBlocks()) Remove(p);
        KeepLastLine();
        _paragraphs = null;
        _lineOf = null;
        Box.CaretPosition = Paragraphs[Math.Min(index, Paragraphs.Count - 1)].ContentStart;
    });

    private static void Remove(Block block)
    {
        var parent = block.Parent;
        block.SiblingBlocks.Remove(block);
        // Un élément de liste vide, puis une liste vide, disparaissent avec leur dernière ligne.
        if (parent is ListItem { Blocks.Count: 0 } item && item.List is { } list)
        {
            list.ListItems.Remove(item);
            if (list.ListItems.Count == 0) Remove(list);
        }
    }

    /// <summary>Déplace les lignes sélectionnées en faisant passer la ligne voisine de l'autre côté.</summary>
    public void MoveLines(bool up)
    {
        if (SelectedRows() is { } rows)
        {
            var all = AllRows(rows[0]);
            int at = up ? all.IndexOf(rows[0]) - 1 : all.IndexOf(rows[^1]) + 1;
            if (at < 0 || at >= all.Count) return;
            Edit(() =>
            {
                InsertRow(up ? rows[^1] : rows[0], Copy(all[at]), after: up);
                ((TableRowGroup)all[at].Parent).Rows.Remove(all[at]);
            });
            Reveal(Box.CaretPosition);
            return;
        }
        var lines = SelectedBlocks();
        var neighbour = up ? lines[0].PreviousBlock : lines[^1].NextBlock;
        if (neighbour is null || lines.Any(l => l.SiblingBlocks != lines[0].SiblingBlocks && l.Parent != lines[0].Parent)) return;
        Edit(() =>
        {
            var copy = DocumentCodec.ToBlock(DocumentCodec.FromBlock(neighbour, _ink), PathOf);
            if (up) lines[^1].SiblingBlocks.InsertAfter(lines[^1], copy);
            else lines[0].SiblingBlocks.InsertBefore(lines[0], copy);
            neighbour.SiblingBlocks.Remove(neighbour);
            KeepLastLine();
        });
        Reveal(Box.CaretPosition);
    }

    public void SortLines() => Edit(() =>
    {
        var lines = SelectedParagraphs();
        if (lines.Count < 2) lines = Paragraphs.ToList();
        if (lines.Any(l => l.Parent != lines[0].Parent)) return;
        var sorted = lines.Select(l => DocumentCodec.FromBlock(l, _ink))
            .OrderBy(b => string.Concat((b.Inlines ?? new()).Select(i => i.Text)), StringComparer.CurrentCultureIgnoreCase)
            .Select(b => DocumentCodec.ToBlock(b, PathOf)).ToList();
        foreach (var b in sorted) lines[0].SiblingBlocks.InsertBefore(lines[0], b);
        foreach (var l in lines) l.SiblingBlocks.Remove(l);
        Box.Selection.Select(sorted[0].ContentStart, sorted[^1].ContentEnd);
    });

    public void TrimTrailing() => ReplaceMatches(Search.Find(Map.Text, @"[ \t]+$", new(false, false, true)), _ => "");

    public void ChangeCase(Func<string, string> change)
    {
        if (Box.Selection.IsEmpty) return;
        // Morceau par morceau, pour garder la mise en forme de chacun.
        int from = Map.OffsetOf(Box.Selection.Start), after = Map.Text.Length - Map.OffsetOf(Box.Selection.End);
        var parts = Chunks();
        parts.Reverse();
        Edit(() => { foreach (var (start, end) in parts) Overwrite(start, end, change(new TextRange(start, end).Text)); });
        int length = Map.Text.Length - after - from;
        if (length <= 0) return;
        var changed = Map.Range(from, length);
        Box.Selection.Select(changed.Start, changed.End);
    }

    private void Indent(bool outward) => Edit(() =>
    {
        foreach (var p in SelectedParagraphs())
        {
            if (!outward) { p.ContentStart.GetInsertionPosition(LogicalDirection.Forward).InsertTextInRun("\t"); continue; }
            var start = p.ContentStart.GetInsertionPosition(LogicalDirection.Forward);
            var text = start.GetTextInRun(LogicalDirection.Forward);
            int count = text.StartsWith('\t') ? 1 : text.TakeWhile(c => c == ' ').Take(4).Count();
            if (count > 0) start.DeleteTextInRun(count);
        }
    });

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Tab || Keyboard.Modifiers is not (ModifierKeys.None or ModifierKeys.Shift)) return;
        bool outward = Keyboard.Modifiers == ModifierKeys.Shift;
        if (Box.Selection.Start.Paragraph?.Parent is ListItem)
            (outward ? EditingCommands.DecreaseIndentation : EditingCommands.IncreaseIndentation).Execute(null, Box);
        else if (Up<TableCell>(Box.Selection.Start.Paragraph) is { } cell) GoToCell(cell, outward ? -1 : 1);
        else if (outward || SelectedParagraphs().Count > 1) Indent(outward);
        else InsertText("\t");
        e.Handled = true;
    }

    /// <summary>Tab et Maj+Tab passent d'une cellule à l'autre ; après la dernière, on sort du tableau.</summary>
    private void GoToCell(TableCell cell, int step)
    {
        var table = Up<Table>(cell)!;
        var cells = table.RowGroups.SelectMany(g => g.Rows).SelectMany(r => r.Cells).ToList();
        int next = cells.IndexOf(cell) + step;
        if (next < 0) return;
        var target = next < cells.Count ? cells[next].ContentStart : table.ElementEnd;
        Box.CaretPosition = target.GetInsertionPosition(LogicalDirection.Forward);
        Reveal(Box.CaretPosition);
    }

    public Table? TableAt(TextPointer? at) => Up<Table>(at?.Paragraph);

    public void RemoveTable(Table table) => Edit(() =>
    {
        Remove(table);
        KeepLastLine();
    });

    public void InsertText(string text) => Edit(() =>
    {
        Box.Selection.Text = text;
        Box.CaretPosition = Box.Selection.End;
    });

    // ───────────── Mise en forme ─────────────

    /// <summary>Morceaux de texte de la sélection, chacun d'une mise en forme uniforme.</summary>
    private List<(TextPointer Start, TextPointer End)> Chunks()
    {
        var chunks = new List<(TextPointer, TextPointer)>();
        var end = Box.Selection.End;
        for (var p = Box.Selection.Start; p is not null && p.CompareTo(end) < 0; p = p.GetNextContextPosition(LogicalDirection.Forward))
        {
            if (p.GetPointerContext(LogicalDirection.Forward) != TextPointerContext.Text) continue;
            // Une sélection de colonnes saute des cellules entre son début et sa fin.
            if (!Box.Selection.Contains(p)) continue;
            int length = Math.Min(p.GetTextRunLength(LogicalDirection.Forward), p.GetOffsetToPosition(end));
            chunks.Add((p.GetPositionAtOffset(0, LogicalDirection.Backward)!, p.GetPositionAtOffset(length, LogicalDirection.Backward)!));
        }
        return chunks;
    }

    public void ToggleDecoration(TextDecorationLocation where)
    {
        void Apply(TextRange r, bool on)
        {
            var now = r.GetPropertyValue(Inline.TextDecorationsProperty);
            bool under = where == TextDecorationLocation.Underline ? on : DocumentCodec.Has(now, TextDecorationLocation.Underline);
            bool strike = where == TextDecorationLocation.Strikethrough ? on : DocumentCodec.Has(now, TextDecorationLocation.Strikethrough);
            r.ApplyPropertyValue(Inline.TextDecorationsProperty, DocumentCodec.Decorations(under, strike));
        }
        if (Box.Selection.IsEmpty) { Apply(Box.Selection, !IsDecorated(where)); return; }
        var chunks = Chunks().Select(c => new TextRange(c.Start, c.End)).ToList();
        bool all = chunks.All(c => DocumentCodec.Has(c.GetPropertyValue(Inline.TextDecorationsProperty), where));
        Edit(() => { foreach (var c in chunks) Apply(c, !all); });
    }

    public bool IsDecorated(TextDecorationLocation where) =>
        DocumentCodec.Has(Box.Selection.GetPropertyValue(Inline.TextDecorationsProperty), where);

    public void SetFont(string family) => Box.Selection.ApplyPropertyValue(TextElement.FontFamilyProperty, new FontFamily(family));
    public void SetSize(double size) => Box.Selection.ApplyPropertyValue(TextElement.FontSizeProperty, size);
    public void SetInk(Color? c) => Box.Selection.ApplyPropertyValue(TextElement.ForegroundProperty, new SolidColorBrush(c ?? _ink));

    /// <summary>Surligne, avec une couleur de texte lisible sur le surlignage quel que soit le thème.</summary>
    public void SetHighlight(Color? c) => Edit(() =>
    {
        Box.Selection.ApplyPropertyValue(TextElement.BackgroundProperty, c is null ? Brushes.Transparent : new SolidColorBrush(c.Value));
        SetInk(c is null ? null : DocumentCodec.InkFor(c.Value));
    });

    public void ClearFormatting() => Edit(() =>
    {
        var s = Box.Selection;
        s.ApplyPropertyValue(TextElement.FontWeightProperty, FontWeights.Normal);
        s.ApplyPropertyValue(TextElement.FontStyleProperty, FontStyles.Normal);
        s.ApplyPropertyValue(Inline.TextDecorationsProperty, new TextDecorationCollection());
        SetFont(DocumentCodec.DefaultFont);
        SetSize(DocumentCodec.DefaultSize);
        SetInk(null);
        SetHighlight(null);
    });

    // ───────────── Recherche ─────────────

    public void ShowMatches(IReadOnlyList<Match> matches, Match? current) => _matches.Show(Map, matches, current);
    public void ClearMatches() => _matches.Clear();

    public void Select(Match match)
    {
        var range = Map.Range(match.Index, match.Length);
        Box.Selection.Select(range.Start, range.End);
        Reveal(range.Start);
    }

    /// <summary>
    /// Remplace en partant de la fin, pour que les positions restantes restent justes. Les images sont préservées,
    /// et un résultat à cheval sur plusieurs cellules est ignoré : le remplacer viderait ces cellules.
    /// </summary>
    public int ReplaceMatches(IReadOnlyList<Match> matches, Func<Match, string> replacement)
    {
        var map = Map;
        var work = matches.Where(m => !m.Value.Contains('\uFFFC'))
            .Select(m => (Ends: map.Ends(m.Index, m.Length), Text: replacement(m)))
            .Where(w => Up<TableCell>(w.Ends.Start.Paragraph) == Up<TableCell>(w.Ends.End.Paragraph)
                        && Up<Table>(w.Ends.Start.Paragraph) == Up<Table>(w.Ends.End.Paragraph)).Reverse().ToList();
        if (work.Count > 0) Edit(() => { foreach (var (ends, text) in work) Overwrite(ends.Start, ends.End, text); });
        return work.Count;
    }

    /// <summary>
    /// Remplace un texte en gardant la mise en forme de son début : le nouveau texte est d'abord inséré
    /// dans le même morceau. TextRange.Text effacerait ce morceau, donc son style, avant d'insérer.
    /// </summary>
    private static void Overwrite(TextPointer start, TextPointer end, string text)
    {
        if (text.Length == 0 || text.Contains('\n') || start.Parent is not Run) { new TextRange(start, end).Text = text; return; }
        start.InsertTextInRun(text);
        new TextRange(start.GetPositionAtOffset(text.Length)!, end).Text = "";
    }

    // ───────────── Presse-papiers et images ─────────────

    private void OnCopying(object sender, DataObjectCopyingEventArgs e)
    {
        if (_note is null || _store is null) return;
        var blocks = SelectionModel();
        e.DataObject.SetData(FragmentFormat, JsonSerializer.Serialize(new Fragment(_note.Id, blocks)));
        // Une image seule se colle aussi dans les autres applications.
        if (blocks is [{ Inlines: [{ Image: { } id }] }] && PathOf(id) is { } path && File.Exists(path))
            e.DataObject.SetData(DataFormats.Bitmap, NoteImage.Read(path), true);
    }

    /// <summary>La sélection sous forme de modèle : le document entier, réduit à ce qui est sélectionné.</summary>
    internal List<BlockModel> SelectionModel()
    {
        var s = Box.Selection;
        var result = new List<BlockModel>();
        Table? done = null;
        foreach (var p in Paragraphs)
        {
            if (Up<Table>(p) is { } table)
            {
                if (table == done) continue;
                // Dès qu'une cellule entière est prise, on copie un tableau ; sinon, seulement du texte.
                if (SelectedCells(table) is { Count: > 0 } rows)
                {
                    done = table;
                    result.Add(new BlockModel { Type = "table", Rows = rows });
                    continue;
                }
            }
            if (p.ContentEnd.CompareTo(s.Start) < 0 || p.ContentStart.CompareTo(s.End) > 0) continue;
            var whole = DocumentCodec.FromBlock(p, _ink);
            int from = Position(p, s.Start), to = Position(p, s.End), at = 0;
            var kept = new List<InlineModel>();
            foreach (var i in whole.Inlines ?? new())
            {
                int length = i.Text?.Length ?? 1;
                int a = Math.Max(from, at), b = Math.Min(to, at + length);
                if (a < b) kept.Add(i.Text is null ? i : i with { Text = i.Text[(a - at)..(b - at)] });
                at += length;
            }
            result.Add(new BlockModel { Align = whole.Align, Inlines = kept });
        }
        return result;
    }

    private List<List<CellModel>> SelectedCells(Table table)
    {
        var s = Box.Selection;
        var result = new List<List<CellModel>>();
        var only = Up<TableCell>(s.Start.Paragraph);
        if (only is not null && only == Up<TableCell>(s.End.Paragraph)) return result;
        foreach (var row in table.RowGroups.SelectMany(g => g.Rows))
        {
            var taken = row.Cells.Select(c => s.Contains(c.ContentStart.GetInsertionPosition(LogicalDirection.Forward))
                && s.Contains(c.ContentEnd.GetInsertionPosition(LogicalDirection.Backward))).ToList();
            if (taken.Contains(true)) result.Add(DocumentCodec.FromRow(row, _ink).Where((_, i) => taken[i]).ToList());
        }
        return result;
    }

    /// <summary>Rang du pointeur dans le paragraphe, en caractères ; une image ou un saut de ligne compte pour un.</summary>
    private static int Position(Paragraph p, TextPointer pointer)
    {
        if (pointer.CompareTo(p.ContentStart) <= 0) return 0;
        int count = 0;
        for (var at = p.ContentStart; at is not null && at.CompareTo(p.ContentEnd) < 0 && at.CompareTo(pointer) < 0;
             at = at.GetNextContextPosition(LogicalDirection.Forward))
            switch (at.GetPointerContext(LogicalDirection.Forward))
            {
                case TextPointerContext.Text:
                    count += Math.Min(at.GetTextRunLength(LogicalDirection.Forward), at.GetOffsetToPosition(pointer));
                    break;
                case TextPointerContext.EmbeddedElement: count++; break;
                case TextPointerContext.ElementStart when at.GetAdjacentElement(LogicalDirection.Forward) is LineBreak: count++; break;
            }
        return count;
    }

    private void OnPasting(object sender, DataObjectPastingEventArgs e)
    {
        if (_note is null || _store is null) return;
        var data = e.SourceDataObject;
        try
        {
            if (data.GetDataPresent(FragmentFormat) && data.GetData(FragmentFormat) is string json
                && JsonSerializer.Deserialize<Fragment>(json) is { Blocks: not null } fragment)
            {
                e.CancelCommand();
                foreach (var id in fragment.Blocks.SelectMany(b => b.Paragraphs()).SelectMany(p => p.Inlines ?? new())
                             .Where(i => i.Image is not null).Select(i => i.Image!).Distinct())
                    _store.AdoptImage(_note, fragment.Note, id);
                Insert(fragment.Blocks);
            }
            else if (data.GetDataPresent(DataFormats.FileDrop) && data.GetData(DataFormats.FileDrop) is string[] files)
            {
                e.CancelCommand();
                InsertImageFiles(files);
            }
            else if (data.GetDataPresent(DataFormats.Rtf) && data.GetData(DataFormats.Rtf) is string rtf)
            {
                e.CancelCommand();
                Insert(FromRtf(rtf));
            }
            else if (data.GetDataPresent(DataFormats.Html) && data.GetData(DataFormats.Html) is string html
                     && data.GetData(DataFormats.UnicodeText) is string text && !IsAddress(text)
                     && HtmlImport.Parse(html) is { Count: > 0 } blocks)
            {
                e.CancelCommand();
                Insert(blocks);
            }
            else if (data.GetDataPresent(DataFormats.UnicodeText) && !data.GetDataPresent(DataFormats.Html)
                     && data.GetData(DataFormats.UnicodeText) is string marked && MarkdownImport.Looks(marked)
                     && MarkdownImport.Parse(marked) is { Count: > 0 } converted)
            {
                e.CancelCommand();
                Insert(converted);
            }
            else if (data.GetDataPresent(DataFormats.UnicodeText)) e.FormatToApply = DataFormats.UnicodeText;
            else if (data.GetDataPresent(DataFormats.Bitmap) && data.GetData(DataFormats.Bitmap, true) is BitmapSource image)
            {
                e.CancelCommand();
                InsertImage(image);
            }
        }
        catch (Exception x) when (NoteStore.IsIo(x) || x is JsonException or ArgumentException or NotSupportedException
                                      or System.Runtime.InteropServices.ExternalException)
        {
            e.CancelCommand();
            Failed?.Invoke("Collage impossible : " + x.Message);
        }
    }

    /// <summary>Une adresse copiée seule : certains navigateurs y joignent un HTML qui ne montre que le titre de la page.</summary>
    private static bool IsAddress(string text) => Links.Find(text.Trim()) is [{ Index: 0 } link] && link.Length == text.Trim().Length;

    /// <summary>
    /// Texte d'une autre application : gras, italique, souligné, barré, listes, tableaux et images sont gardés ;
    /// polices, tailles et couleurs non, car un texte noir serait illisible sur fond sombre.
    /// </summary>
    internal List<BlockModel> FromRtf(string rtf)
    {
        var doc = new FlowDocument();
        using (var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(rtf)))
            new TextRange(doc.ContentStart, doc.ContentEnd).Load(stream, DataFormats.Rtf);
        var blocks = DocumentCodec.FromDocument(doc, _ink, image => _store!.AddImage(_note!, image));
        foreach (var p in blocks.SelectMany(b => b.Paragraphs()))
            p.Inlines = p.Inlines?.Select(i => i with { Font = null, Size = null, Color = null, Back = null }).ToList();
        return blocks;
    }

    public void PastePlain()
    {
        try { if (Clipboard.ContainsText()) InsertText(Clipboard.GetText()); }
        catch (System.Runtime.InteropServices.ExternalException) { Failed?.Invoke("Presse-papiers indisponible"); }
    }

    /// <summary>
    /// Colle : une image seule du presse-papiers (capture d'écran) n'est pas proposée par RichTextBox
    /// à son gestionnaire de collage dans tous les cas, on la traite donc ici.
    /// </summary>
    public void Paste()
    {
        try
        {
            if (!Clipboard.ContainsData(FragmentFormat) && !Clipboard.ContainsText())
            {
                if (Clipboard.ContainsFileDropList())
                {
                    InsertImageFiles(Clipboard.GetFileDropList().Cast<string>().ToArray());
                    return;
                }
                if (Clipboard.ContainsImage() && Clipboard.GetImage() is { } image)
                {
                    InsertImage(image);
                    return;
                }
            }
            Box.Paste();
        }
        catch (System.Runtime.InteropServices.ExternalException) { Failed?.Invoke("Presse-papiers indisponible"); }
    }

    public void InsertImageFiles(IEnumerable<string> files)
    {
        foreach (var file in files)
            try { InsertImage(NoteImage.Read(file)); }
            catch (Exception e) when (NoteStore.IsIo(e) || e is NotSupportedException or FormatException)
            {
                Failed?.Invoke("Image illisible : " + Path.GetFileName(file));
            }
    }

    public void InsertImage(BitmapSource image)
    {
        if (_store is null || _note is null) return;
        try { Insert(new[] { new BlockModel { Inlines = new() { new InlineModel { Image = _store.AddImage(_note, image) } } } }); }
        catch (Exception e) when (NoteStore.IsIo(e)) { Failed?.Invoke("Image non enregistrée : " + e.Message); }
    }

    /// <summary>
    /// Insère des blocs à la place de la sélection. Dans une liste ou une cellule, les listes deviennent
    /// des lignes à puce simples et les tableaux des lignes séparées par des tabulations.
    /// </summary>
    internal void Insert(IEnumerable<BlockModel> blocks) => Edit(() =>
    {
        if (!Box.Selection.IsEmpty) Box.Selection.Text = "";
        var at = Box.CaretPosition.GetInsertionPosition(LogicalDirection.Forward);
        bool first = true, untouched = true;
        Paragraph? rest = null;
        bool nested = at.Paragraph?.Parent is ListItem or TableCell;
        foreach (var p in nested ? Flatten(blocks) : blocks)
        {
            if (p.Type != "p")
            {
                // La ligne du curseur est coupée en deux, et le bloc se place entre les deux moitiés.
                rest = at.InsertParagraphBreak().Paragraph!;
                var head = rest.PreviousBlock;
                rest.SiblingBlocks.InsertBefore(rest, DocumentCodec.ToBlock(p, PathOf));
                // Une ligne vide est remplacée, sauf si elle est la seule place pour écrire au-dessus d'un tableau.
                if (untouched && head is Paragraph && IsBlank(head) && (p.Type != "table" || head.PreviousBlock is not (null or Table))) Remove(head);
                at = rest.ContentStart.GetInsertionPosition(LogicalDirection.Forward);
                first = true;
                untouched = false;
                continue;
            }
            untouched = false;
            rest = null;
            if (!first) at = at.InsertParagraphBreak();
            if (p.Align is not null && at.Paragraph is { } target && Enum.TryParse<TextAlignment>(p.Align, out var align)
                && (!first || target.Inlines.Count == 0)) target.TextAlignment = align;
            first = false;
            foreach (var i in p.Inlines ?? new())
                switch (DocumentCodec.ToInline(i, PathOf))
                {
                    case Run model:
                        var run = new Run(model.Text, at);
                        // Valeurs explicites : sinon le texte prendrait la mise en forme du point d'insertion.
                        run.FontWeight = model.FontWeight;
                        run.FontStyle = model.FontStyle;
                        run.TextDecorations = model.TextDecorations;
                        run.FontFamily = new FontFamily(i.Font ?? DocumentCodec.DefaultFont);
                        run.FontSize = i.Size ?? DocumentCodec.DefaultSize;
                        run.Foreground = i.Color is null && i.Back is null ? new SolidColorBrush(_ink) : model.Foreground;
                        run.Background = model.Background;
                        at = run.ElementEnd;
                        break;
                    case InlineUIContainer { Child: NoteImage image } c:
                        c.Child = null;
                        at = new InlineUIContainer(image, at).ElementEnd;
                        break;
                    case LineBreak: at = new LineBreak(at).ElementEnd; break;
                }
        }
        if (rest?.NextBlock is Paragraph below && IsBlank(rest))
        {
            Remove(rest);
            at = below.ContentStart;
        }
        Box.CaretPosition = at.GetInsertionPosition(rest is null ? LogicalDirection.Backward : LogicalDirection.Forward);
    });

    private static bool IsBlank(Block block) => new TextRange(block.ContentStart, block.ContentEnd).IsEmpty;

    private static IEnumerable<BlockModel> Flatten(IEnumerable<BlockModel> blocks)
    {
        foreach (var b in blocks)
        {
            if (b.Type == "p") { yield return b; continue; }
            if (b.Type == "table")
            {
                foreach (var row in b.Rows ?? new())
                    yield return new BlockModel
                    {
                        Inlines = row.SelectMany((c, i) => Flatten(c.Blocks).SelectMany((p, k) =>
                            (p.Inlines ?? new()).Prepend(new InlineModel { Text = k > 0 ? " " : i > 0 ? "\t" : "" }))).Where(i => i.Text != "").ToList(),
                    };
                continue;
            }
            int n = 0;
            foreach (var item in b.Items ?? new())
            {
                n++;
                bool lead = true;
                foreach (var p in Flatten(item))
                {
                    var bullet = new InlineModel { Text = !lead ? "\t" : b.Type == "ol" ? $"{n}. " : "• " };
                    lead = false;
                    yield return new BlockModel { Align = p.Align, Inlines = (p.Inlines ?? new()).Prepend(bullet).ToList() };
                }
            }
        }
    }

    public void RemoveImage(NoteImage image)
    {
        if (image.Parent is InlineUIContainer { SiblingInlines: { } siblings } c) Edit(() => siblings.Remove(c));
    }

    // ───────────── Dessin ─────────────

    /// <summary>Première ligne visible, trouvée depuis le haut de la zone plutôt qu'en parcourant le document.</summary>
    private int FirstVisible() => LineOf(Box.GetPositionFromPoint(new Point(12, 2), true)?.Paragraph);

    private sealed class Gutter : FrameworkElement
    {
        private readonly NoteEditor _owner;
        public Gutter(NoteEditor owner) { _owner = owner; ClipToBounds = true; }

        private FormattedText Number(int n, Brush brush) => new(n.ToString(CultureInfo.InvariantCulture),
            CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 12, brush,
            VisualTreeHelper.GetDpi(this).PixelsPerDip);

        protected override Size MeasureOverride(Size available) =>
            new(Number(Math.Max(100, _owner.Paragraphs.Count), Brushes.Gray).Width + 18, 0);

        protected override void OnRender(DrawingContext dc) => _owner.Draw(() => Paint(dc));

        private void Paint(DrawingContext dc)
        {
            var lines = _owner.Paragraphs;
            // Tirés de la couleur du texte : lisibles sur tous les papiers.
            var lit = new SolidColorBrush(_owner._ink);
            var dim = new SolidColorBrush(Color.FromArgb(135, _owner._ink.R, _owner._ink.G, _owner._ink.B));
            int current = _owner.LineOf(_owner.Box.CaretPosition.Paragraph);
            for (int i = _owner.FirstVisible(); i < lines.Count; i++)
            {
                // Les cellules d'une rangée sont côte à côte : seule la première porte des numéros.
                if (Up<TableCell>(lines[i]) is { Parent: TableRow row } cell && row.Cells[0] != cell) continue;
                var r = lines[i].ContentStart.GetCharacterRect(LogicalDirection.Forward);
                if (r.IsEmpty) continue;
                if (r.Top > ActualHeight) break;
                var number = Number(i + 1, i == current ? lit : dim);
                dc.DrawText(number, new Point(ActualWidth - 8 - number.Width, r.Bottom - number.Height - 1));
            }
        }
    }

    /// <summary>Cadres dessinés par-dessus le texte : surligner n'altère ni la note ni l'historique d'annulation.</summary>
    private sealed class MatchLayer : FrameworkElement
    {
        private readonly NoteEditor _owner;
        private TextMap? _map;
        private IReadOnlyList<Match> _found = Array.Empty<Match>();
        private Match? _current;
        public MatchLayer(NoteEditor owner) => _owner = owner;

        public void Show(TextMap map, IReadOnlyList<Match> found, Match? current)
        {
            (_map, _found, _current) = (map, found, current);
            InvalidateVisual();
        }

        public void Clear() { _map = null; _found = Array.Empty<Match>(); InvalidateVisual(); }

        protected override void OnRender(DrawingContext dc) => _owner.Draw(() => Paint(dc));

        private void Paint(DrawingContext dc)
        {
            var box = _owner.Box;
            // Le texte a changé depuis la recherche : les positions ne valent plus rien.
            if (_map is null || _map != _owner._map) return;
            var top = box.GetPositionFromPoint(new Point(0, 0), true);
            var bottom = box.GetPositionFromPoint(new Point(box.ActualWidth, box.ActualHeight), true);
            if (top is null || bottom is null) return;
            bool light = !DocumentCodec.IsLight(_owner._ink);
            var all = new SolidColorBrush(light ? Color.FromArgb(110, 255, 180, 0) : Color.FromArgb(70, 230, 180, 60));
            var one = new SolidColorBrush(light ? Color.FromArgb(150, 255, 120, 0) : Color.FromArgb(120, 255, 140, 40));
            int from = _map.OffsetOf(top), to = _map.OffsetOf(bottom);
            foreach (var m in _found.SkipWhile(m => m.Index + m.Length < from).TakeWhile(m => m.Index <= to))
            {
                var range = _map.Range(m.Index, m.Length);
                var a = range.Start.GetCharacterRect(LogicalDirection.Forward);
                var b = range.End.GetCharacterRect(LogicalDirection.Backward);
                if (a.IsEmpty || b.IsEmpty) continue;
                var brush = m == _current ? one : all;
                if (Math.Abs(a.Top - b.Top) < a.Height / 2)
                    dc.DrawRectangle(brush, null, new Rect(new Point(a.Left, Math.Min(a.Top, b.Top)), new Point(Math.Max(b.Right, a.Left), Math.Max(a.Bottom, b.Bottom))));
                else if (Up<Table>(range.Start.Paragraph) is not null || Up<Table>(range.End.Paragraph) is not null)
                    foreach (var r in Rects(range)) dc.DrawRectangle(brush, null, r);
                else
                {
                    dc.DrawRectangle(brush, null, new Rect(a.Left, a.Top, Math.Max(0, box.ViewportWidth - a.Left), a.Height));
                    dc.DrawRectangle(brush, null, new Rect(8, b.Top, Math.Max(0, b.Right - 8), b.Height));
                }
            }
        }

        /// <summary>Un rectangle par ligne affichée : dans un tableau, une ligne s'arrête au bord de sa cellule.</summary>
        private static List<Rect> Rects(TextRange range)
        {
            var lines = new List<Rect>();
            for (var p = range.Start; p is not null && p.CompareTo(range.End) < 0; p = p.GetNextInsertionPosition(LogicalDirection.Forward))
            {
                if (p.GetNextInsertionPosition(LogicalDirection.Forward) is not { } next) break;
                var a = p.GetCharacterRect(LogicalDirection.Forward);
                var b = next.GetCharacterRect(LogicalDirection.Backward);
                if (a.IsEmpty || b.IsEmpty || Math.Abs(a.Top - b.Top) > 1 || b.Right < a.Left || p.Paragraph != next.Paragraph) continue;
                var r = new Rect(a.TopLeft, b.BottomRight);
                if (lines.Count > 0 && Math.Abs(lines[^1].Top - r.Top) < 1 && Math.Abs(lines[^1].Right - r.Left) < 2) lines[^1] = Rect.Union(lines[^1], r);
                else lines.Add(r);
            }
            return lines;
        }
    }
}
