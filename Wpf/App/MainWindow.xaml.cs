using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace PriseDeNotes.Wpf;

public partial class MainWindow : Window
{
    private const ModifierKeys Ctrl = ModifierKeys.Control, Shift = ModifierKeys.Shift, Alt = ModifierKeys.Alt;

    /// <param name="InEditor">Raccourci actif seulement quand le curseur est dans la note.</param>
    private sealed record Command(string Label, Action Run, Key Key = Key.None, ModifierKeys Mods = ModifierKeys.None,
        string? Keys = null, bool InEditor = false, Func<bool>? Checked = null);

    private readonly NoteStore _store;
    private readonly Settings _settings;
    private readonly List<Note> _all;
    private readonly ObservableCollection<Note> _shown = new();
    private readonly ObservableCollection<NoteTab> _tabs = new();
    private readonly List<Command> _commands = new();
    private readonly HashSet<Note> _unsaved = new();
    private readonly DispatcherTimer _autosave = new() { Interval = TimeSpan.FromSeconds(1) };
    private Note _note = null!;
    private NoteTab _tab = null!;
    private bool _dirty, _syncing;
    private string? _saveError;

    internal Note CurrentNote => _note;
    internal NoteTab CurrentTab => _tab;

    public MainWindow(NoteStore store)
    {
        _store = store;
        _settings = store.LoadSettings();
        Themes.Apply(_settings.Theme);
        InitializeComponent();
        Ui.TitleBar(this);

        var order = _settings.Order.Select((id, i) => (id, i)).DistinctBy(x => x.id).ToDictionary(x => x.id, x => x.i);
        _all = store.LoadAll().OrderBy(n => order.GetValueOrDefault(n.Id, -1)).ThenByDescending(n => n.ModifiedAt).ToList();
        if (_all.Count == 0) _all.Add(Note.Create());

        BuildMenu();
        BuildTools();
        Wire();
        ApplySettings();
        NoteList.ItemsSource = _shown;
        TabList.ItemsSource = _tabs;
        FillList();
        Open(_all.FirstOrDefault(n => n.Id == _settings.LastNote) ?? _all[0]);
        if (store.Unreadable > 0) Say($"⚠ {store.Unreadable} note(s) illisible(s), laissée(s) en place");
        Loaded += (_, _) => Editor.Box.Focus();
    }

    // ───────────── Commandes ─────────────

    private void BuildMenu()
    {
        var box = Editor.Box;
        void Menu(string title, params Command?[] items)
        {
            var menu = new MenuItem { Header = title };
            foreach (var c in items)
            {
                if (c is null) { menu.Items.Add(new Separator()); continue; }
                _commands.Add(c);
                var item = new MenuItem { Header = c.Label, InputGestureText = c.Keys ?? "", Tag = c };
                item.Click += (_, _) => c.Run();
                menu.Items.Add(item);
            }
            menu.SubmenuOpened += (_, _) =>
            {
                foreach (var item in menu.Items.OfType<MenuItem>())
                    if (item.Tag is Command { Checked: { } on }) item.IsChecked = on();
            };
            MainMenu.Items.Add(menu);
        }

        Menu("_Fichier",
            new("Nouvelle note", NewNote, Key.N, Ctrl, "Ctrl+N"),
            new("Nouvel onglet", NewTab, Key.T, Ctrl, "Ctrl+T"),
            new("Ouvrir un fichier texte…", OpenFile, Key.O, Ctrl, "Ctrl+O"), null,
            new("Enregistrer", () => { if (Commit()) Say("Enregistrée"); }, Key.S, Ctrl, "Ctrl+S"),
            new("Exporter l'onglet…", Export, Key.S, Ctrl | Shift, "Ctrl+Maj+S"),
            new("Imprimer…", Print, Key.P, Ctrl, "Ctrl+P"), null,
            new("Voir toutes les notes, archiver…", ShowAll, Key.O, Ctrl | Shift, "Ctrl+Maj+O"),
            new("Renommer la note", () => _note.Renaming = true, Key.F2, Keys: "F2"),
            new("Supprimer la note", () => Delete(_note)), null,
            new("Quitter", Close, Keys: "Alt+F4"));
        Menu("_Édition",
            new("Annuler", () => box.Undo(), Key.Z, Ctrl, "Ctrl+Z", true),
            new("Rétablir", () => box.Redo(), Key.Y, Ctrl, "Ctrl+Y", true), null,
            new("Couper", box.Cut, Key.X, Ctrl, "Ctrl+X", true),
            new("Copier", box.Copy, Key.C, Ctrl, "Ctrl+C", true),
            new("Coller", Editor.Paste, Key.V, Ctrl, "Ctrl+V", true),
            new("Coller sans mise en forme", Editor.PastePlain, Key.V, Ctrl | Shift, "Ctrl+Maj+V", true),
            new("Tout sélectionner", box.SelectAll, Key.A, Ctrl, "Ctrl+A", true), null,
            new("Rechercher…", () => Find.Open(false), Key.F, Ctrl, "Ctrl+F"),
            new("Remplacer…", () => Find.Open(true), Key.R, Ctrl, "Ctrl+R / Ctrl+H"),
            new("Résultat suivant", () => Find.Step(true), Key.F3, Keys: "F3"),
            new("Résultat précédent", () => Find.Step(false), Key.F3, Shift, "Maj+F3"),
            new("Rechercher dans toutes les notes", () => { Filter.Focus(); Filter.SelectAll(); }, Key.F, Ctrl | Shift, "Ctrl+Maj+F"),
            new("Aller à la ligne…", GoToLine, Key.G, Ctrl, "Ctrl+G"), null,
            new("Insérer la date et l'heure", () => Editor.InsertText(DateTime.Now.ToString("g")), Key.F5, Keys: "F5", InEditor: true),
            new("Insérer une image…", InsertImage));
        _commands.Add(new("", () => Find.Open(true), Key.H, Ctrl));
        _commands.Add(new("", () => box.Redo(), Key.Z, Ctrl | Shift, InEditor: true));
        _commands.Add(new("", Editor.Paste, Key.Insert, Shift, InEditor: true));
        Menu("_Lignes",
            new("Dupliquer", Editor.DuplicateLines, Key.D, Ctrl, "Ctrl+D", true),
            new("Supprimer", Editor.DeleteLines, Key.K, Ctrl | Shift, "Ctrl+Maj+K", true),
            new("Monter", () => Editor.MoveLines(true), Key.Up, Alt, "Alt+↑", true),
            new("Descendre", () => Editor.MoveLines(false), Key.Down, Alt, "Alt+↓", true), null,
            new("Trier de A à Z", Editor.SortLines),
            new("Supprimer les espaces en fin de ligne", Editor.TrimTrailing), null,
            new("MAJUSCULES", () => Editor.ChangeCase(s => s.ToUpper(CultureInfo.CurrentCulture)), Key.U, Ctrl | Shift, "Ctrl+Maj+U", true),
            new("minuscules", () => Editor.ChangeCase(s => s.ToLower(CultureInfo.CurrentCulture))),
            new("Initiales En Majuscule", () => Editor.ChangeCase(s => CultureInfo.CurrentCulture.TextInfo.ToTitleCase(s.ToLower(CultureInfo.CurrentCulture)))));
        Menu("F_ormat",
            new("Gras", () => Execute(EditingCommands.ToggleBold), Key.B, Ctrl, "Ctrl+B", true),
            new("Italique", () => Execute(EditingCommands.ToggleItalic), Key.I, Ctrl, "Ctrl+I", true),
            new("Souligné", () => Decorate(TextDecorationLocation.Underline), Key.U, Ctrl, "Ctrl+U", true),
            new("Barré", () => Decorate(TextDecorationLocation.Strikethrough), Key.X, Ctrl | Shift, "Ctrl+Maj+X", true),
            new("Effacer la mise en forme", () => { Editor.ClearFormatting(); SyncTools(); }, Key.Space, Ctrl, "Ctrl+Espace", true), null,
            new("Aligner à gauche", () => Execute(EditingCommands.AlignLeft), Key.L, Ctrl, "Ctrl+L", true),
            new("Centrer", () => Execute(EditingCommands.AlignCenter), Key.E, Ctrl, "Ctrl+E", true),
            new("Aligner à droite", () => Execute(EditingCommands.AlignRight), Key.R, Ctrl | Shift, "Ctrl+Maj+R", true),
            new("Justifier", () => Execute(EditingCommands.AlignJustify), Key.J, Ctrl, "Ctrl+J", true), null,
            new("Liste à puces", () => Execute(EditingCommands.ToggleBullets), Key.L, Ctrl | Shift, "Ctrl+Maj+L", true),
            new("Liste numérotée", () => Execute(EditingCommands.ToggleNumbering), Key.N, Ctrl | Shift, "Ctrl+Maj+N", true));
        Menu("_Affichage",
            new("Numéros de ligne", () => { _settings.LineNumbers ^= true; ApplySettings(); }, Checked: () => _settings.LineNumbers),
            new("Retour automatique à la ligne", () => { _settings.WordWrap ^= true; ApplySettings(); }, Key.Z, Alt, "Alt+Z", Checked: () => _settings.WordWrap),
            new("Correcteur orthographique", () => { _settings.SpellCheck ^= true; ApplySettings(); }, Key.F7, Keys: "F7", Checked: () => _settings.SpellCheck), null,
            new("Zoom avant", () => Zoom(0.1), Key.Add, Ctrl, "Ctrl++"),
            new("Zoom arrière", () => Zoom(-0.1), Key.Subtract, Ctrl, "Ctrl+-"),
            new("Zoom à 100 %", () => Zoom(null), Key.D0, Ctrl, "Ctrl+0"), null,
            new("Onglet suivant", () => CycleTab(1), Key.Tab, Ctrl, "Ctrl+Tab"),
            new("Onglet précédent", () => CycleTab(-1), Key.Tab, Ctrl | Shift, "Ctrl+Maj+Tab"), null,
            new("Confirmer avant de supprimer", () => _settings.ConfirmDelete ^= true, Checked: () => _settings.ConfirmDelete));
        var themes = new MenuItem { Header = "Thème" };
        foreach (var theme in Themes.All)
        {
            var item = new MenuItem { Header = theme.Name };
            item.Click += (_, _) => SetTheme(theme.Name);
            themes.Items.Add(item);
        }
        themes.SubmenuOpened += (_, _) =>
        {
            foreach (MenuItem item in themes.Items) item.IsChecked = (string)item.Header == Themes.Current.Name;
        };
        ((MenuItem)MainMenu.Items[^1]!).Items.Insert(0, themes);
        ((MenuItem)MainMenu.Items[^1]!).Items.Insert(1, new Separator());
        _commands.Add(new("", () => Zoom(0.1), Key.OemPlus, Ctrl));
        _commands.Add(new("", () => Zoom(-0.1), Key.OemMinus, Ctrl));
        _commands.Add(new("", () => Zoom(-0.1), Key.D6, Ctrl));   // touche « - » d'un clavier AZERTY
        _commands.Add(new("", () => Zoom(null), Key.NumPad0, Ctrl));
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Handled) return;
        e.Handled = Shortcut(e.Key == Key.System ? e.SystemKey : e.Key, Keyboard.Modifiers, Editor.Box.IsKeyboardFocusWithin);
    }

    /// <summary>Exécute le raccourci ; true si la touche ne doit pas aller plus loin.</summary>
    internal bool Shortcut(Key key, ModifierKeys mods, bool inEditor)
    {
        if (key == Key.Escape && Find.Visibility == Visibility.Visible && inEditor)
        {
            Find.Close();
            return true;
        }
        var command = _commands.FirstOrDefault(c => c.Key != Key.None && c.Key == key && c.Mods == mods);
        if (command is not null && (!command.InEditor || inEditor))
        {
            command.Run();
            return true;
        }
        // Raccourcis de RichTextBox sans équivalent dans nos menus (exposant, retraits…) : la note ne saurait pas les enregistrer.
        return command is null && inEditor && (mods == Ctrl || mods == (Ctrl | Shift))
            && (key is (>= Key.A and <= Key.Z) or (>= Key.D0 and <= Key.D9) or Key.OemPlus or Key.OemOpenBrackets or Key.OemCloseBrackets);
    }

    private void Execute(RoutedUICommand command)
    {
        command.Execute(null, Editor.Box);
        SyncTools();
    }

    private void Decorate(TextDecorationLocation where) { Editor.ToggleDecoration(where); SyncTools(); }

    // ───────────── Barre d'outils ─────────────

    private void BuildTools()
    {
        FontBox.ItemsSource = Fonts.SystemFontFamilies.Select(f => f.Source).OrderBy(s => s, StringComparer.CurrentCultureIgnoreCase).ToList();
        SizeBox.ItemsSource = new[] { 9d, 10, 11, 12, 14, 16, 18, 20, 24, 28, 36, 48 }.Select(Points).ToList();
        FontBox.DropDownClosed += (_, _) => ApplyFont();
        FontBox.SelectionChanged += (_, _) => { if (!FontBox.IsDropDownOpen) ApplyFont(); };
        SizeBox.DropDownClosed += (_, _) => { ApplySize(); Editor.Box.Focus(); };
        SizeBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) { ApplySize(); Editor.Box.Focus(); e.Handled = true; } };

        BoldButton.Click += (_, _) => Execute(EditingCommands.ToggleBold);
        ItalicButton.Click += (_, _) => Execute(EditingCommands.ToggleItalic);
        UnderlineButton.Click += (_, _) => Decorate(TextDecorationLocation.Underline);
        StrikeButton.Click += (_, _) => Decorate(TextDecorationLocation.Strikethrough);
        LeftButton.Click += (_, _) => Execute(EditingCommands.AlignLeft);
        CenterButton.Click += (_, _) => Execute(EditingCommands.AlignCenter);
        RightButton.Click += (_, _) => Execute(EditingCommands.AlignRight);
        BulletButton.Click += (_, _) => Execute(EditingCommands.ToggleBullets);
        NumberButton.Click += (_, _) => Execute(EditingCommands.ToggleNumbering);
        InkButton.Click += (_, _) => PickColor(InkButton, Palette.Ink(DocumentCodec.IsLight(Themes.PaperOf(_note.BackColor))),
            Chosen(TextElement.ForegroundProperty), c => Editor.SetInk(ToColor(c)));
        HighlightButton.Click += (_, _) => PickColor(HighlightButton, Palette.Highlight(),
            Chosen(TextElement.BackgroundProperty), c => Editor.SetHighlight(ToColor(c)));
        BackButton.Click += (_, _) => PickColor(BackButton, Palette.Paper(), _note.BackColor, SetBackground);
    }

    private void PickColor(UIElement under, Palette palette, string? current, Action<string?> pick) =>
        new ColorPopup(under, palette, _settings, current, value =>
        {
            pick(value);
            SaveSettings();
            Editor.Box.Focus();
        }).IsOpen = true;

    /// <summary>Couleur de la sélection, pour marquer sa case dans la palette.</summary>
    private string? Chosen(DependencyProperty property) =>
        Editor.Box.Selection.GetPropertyValue(property) is SolidColorBrush { Color: { A: > 0 } c } ? DocumentCodec.Hex(c) : null;

    private static Color? ToColor(string? hex) => hex is null ? null : DocumentCodec.ParseColor(hex, Colors.Gray);

    // L'interface parle en points, WPF en 1/96 de pouce.
    private static string Points(double points) => points.ToString("0.#", CultureInfo.CurrentCulture);

    private void ApplyFont()
    {
        if (_syncing || FontBox.SelectedItem is not string family) return;
        Editor.SetFont(family);
        Editor.Box.Focus();
    }

    private void ApplySize()
    {
        if (_syncing) return;
        var text = (SizeBox.SelectedItem as string is { } s && !SizeBox.IsKeyboardFocusWithin ? s : SizeBox.Text).Replace(',', '.');
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var points) && points is >= 4 and <= 200)
            Editor.SetSize(points * 96 / 72);
        SyncTools();
    }

    private void SyncTools()
    {
        _syncing = true;
        try
        {
            var s = Editor.Box.Selection;
            BoldButton.IsChecked = s.GetPropertyValue(TextElement.FontWeightProperty) is FontWeight w && w.ToOpenTypeWeight() >= 600;
            ItalicButton.IsChecked = s.GetPropertyValue(TextElement.FontStyleProperty) is FontStyle i && i != FontStyles.Normal;
            UnderlineButton.IsChecked = Editor.IsDecorated(TextDecorationLocation.Underline);
            StrikeButton.IsChecked = Editor.IsDecorated(TextDecorationLocation.Strikethrough);
            var align = s.GetPropertyValue(Block.TextAlignmentProperty);
            LeftButton.IsChecked = align is TextAlignment.Left;
            CenterButton.IsChecked = align is TextAlignment.Center;
            RightButton.IsChecked = align is TextAlignment.Right;
            FontBox.SelectedItem = (s.GetPropertyValue(TextElement.FontFamilyProperty) as FontFamily)?.Source;
            var size = s.GetPropertyValue(TextElement.FontSizeProperty) is double px ? Points(px * 72 / 96) : "";
            SizeBox.SelectedItem = SizeBox.Items.Contains(size) ? size : null;
            SizeBox.Text = size;
        }
        finally { _syncing = false; }
    }

    // ───────────── Événements ─────────────

    private void Wire()
    {
        Find.Attach(Editor);
        NewButton.Click += (_, _) => NewNote();
        NewTabButton.Click += (_, _) => NewTab();
        Filter.TextChanged += (_, _) => FillList();
        Filter.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { Filter.Clear(); Editor.Box.Focus(); e.Handled = true; }
            else if (e.Key is Key.Enter or Key.Down && _shown.Count > 0) { Open(_shown[0]); if (e.Key == Key.Enter) Editor.Box.Focus(); e.Handled = true; }
        };
        NoteList.SelectionChanged += (_, _) => { if (!_syncing && NoteList.SelectedItem is Note n) Open(n); };
        TabList.SelectionChanged += (_, _) => { if (!_syncing && TabList.SelectedItem is NoteTab t) Open(t); };
        TabList.MouseDoubleClick += (_, e) => { if (Ui.Ancestor<ListBoxItem>(e.OriginalSource)?.DataContext is NoteTab t) t.Renaming = true; };
        TabList.ContextMenuOpening += TabMenu;
        TabList.ContextMenu = new ContextMenu();
        NoteList.ToolTipOpening += (_, e) =>
        {
            if (Ui.Ancestor<ListBoxItem>(e.OriginalSource)?.DataContext is Note n) NoteList.ToolTip = Describe(n);
        };
        NoteList.ToolTip = "";
        Ui.Reorder<Note>(NoteList, () => Filter.Text.Length == 0, (item, over) => Reorder(() =>
        {
            int to = _all.IndexOf(over);
            _shown.Move(_shown.IndexOf(item), _shown.IndexOf(over));
            _all.Remove(item);
            _all.Insert(to, item);
        }), SaveSettings);
        Ui.Reorder<NoteTab>(TabList, () => true, (item, over) => Reorder(() =>
        {
            int to = _note.Tabs.IndexOf(over);
            if (to < 0 || !_note.Tabs.Remove(item)) return;
            _note.Tabs.Insert(to, item);
            _tabs.Move(_tabs.IndexOf(item), to);
        }), MarkDirty);

        Editor.Edited += () => { MarkDirty(); Find.Refresh(select: false); };
        Editor.Failed += Say;
        Editor.ImageOpened += OpenImage;
        Editor.LinkOpened += OpenLink;
        Editor.Box.SelectionChanged += (_, _) => { SyncTools(); ShowPosition(); };
        Editor.Box.ContextMenu = new ContextMenu();
        Editor.Box.ContextMenuOpening += EditorMenu;
        Editor.PreviewMouseWheel += (_, e) =>
        {
            if (Keyboard.Modifiers != Ctrl) return;
            Zoom(e.Delta > 0 ? 0.1 : -0.1);
            e.Handled = true;
        };
        _autosave.Tick += (_, _) => Commit();
        Closing += (_, e) =>
        {
            if (!Commit() && MessageBox.Show(this, "Des modifications n'ont pas pu être enregistrées :\n" + _saveError
                    + "\n\nQuitter quand même et les perdre ?", Title, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No)
                != MessageBoxResult.Yes) { e.Cancel = true; return; }
            SaveSettings();
        };
    }

    private void Reorder(Action move)
    {
        _syncing = true;
        try { move(); }
        finally { _syncing = false; }
    }

    private static string Describe(Note n)
    {
        var text = string.Join("\n", n.Tabs.Select(t => t.Text));
        return $"{n.Title}\nCréée le {n.CreatedAt:g}\nModifiée le {n.ModifiedAt:g}\n{n.Tabs.Count} onglet(s) · {Note.CountWords(text)} mots · {text.Length} caractères";
    }

    // ───────────── Notes ─────────────

    private void FillList()
    {
        _syncing = true;
        try
        {
            var query = Filter.Text.Trim();
            if (query.Length > 0 && _note is not null && _dirty) Editor.StoreTo(_tab);
            _shown.Clear();
            foreach (var n in _all.Where(n => query.Length == 0 || n.Matches(query))) { Themes.Paint(n); _shown.Add(n); }
            NoteList.SelectedItem = _note;
        }
        finally { _syncing = false; }
    }

    internal void Open(Note note)
    {
        if (_note == note) return;
        if (_note is not null) Commit();
        _note = note;
        _syncing = true;
        try
        {
            _tabs.Clear();
            foreach (var t in note.Tabs) _tabs.Add(t);
            NoteList.SelectedItem = note;
            NoteList.ScrollIntoView(note);
        }
        finally { _syncing = false; }
        ShowTab(note.ActiveTab);
    }

    private void Open(NoteTab tab)
    {
        if (tab == _tab) return;
        Commit();
        ShowTab(tab);
        MarkUnsaved(_note);   // l'onglet affiché est mémorisé, sans changer la date de la note
    }

    private void ShowTab(NoteTab tab)
    {
        _tab = tab;
        _note.ActiveTabId = tab.Id;
        _syncing = true;
        TabList.SelectedItem = tab;
        _syncing = false;
        Paper.Background = new SolidColorBrush(Themes.PaperOf(_note.BackColor));
        Editor.Load(_store, _note, tab);
        Find.Refresh(select: false);
        SyncTools();
        ShowPosition();
        Title = _note.Title + " — Prise de notes";
    }

    internal void NewNote()
    {
        Commit();
        var note = Note.Create();
        _all.Insert(0, note);
        Filter.Clear();
        FillList();
        Open(note);
        Editor.Box.Focus();
    }

    internal void NewTab()
    {
        Commit();
        var tab = new NoteTab { Title = _note.NextTabTitle() };
        _note.Tabs.Add(tab);
        _tabs.Add(tab);
        ShowTab(tab);
        MarkDirty();
        Editor.Box.Focus();
    }

    private void CycleTab(int step) => Open(_tabs[(_tabs.IndexOf(_tab) + step + _tabs.Count) % _tabs.Count]);

    private void DeleteTab(NoteTab tab)
    {
        if (_note.Tabs.Count < 2) return;
        if (tab == _tab) Editor.StoreTo(tab);
        if (tab.Text.Trim().Length > 0 && _settings.ConfirmDelete && MessageBox.Show(this,
                $"Supprimer l'onglet « {tab.Title} » et son contenu ?\nCette suppression est définitive.", Title,
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        int index = _note.Tabs.IndexOf(tab);
        _note.Tabs.Remove(tab);
        _syncing = true;
        _tabs.Remove(tab);
        _syncing = false;
        if (tab == _tab) ShowTab(_note.Tabs[Math.Min(index, _note.Tabs.Count - 1)]);
        MarkDirty();
    }

    private void Delete(Note note)
    {
        if (_settings.ConfirmDelete && MessageBox.Show(this, $"Envoyer « {note.Title} » à la corbeille ?", Title,
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        try { _store.Delete(note); }
        catch (Exception e) when (NoteStore.IsIo(e) || e is OperationCanceledException) { Say("⚠ Note non supprimée : " + e.Message); return; }
        _unsaved.Remove(note);
        int index = _all.IndexOf(note);
        _all.Remove(note);
        if (_all.Count == 0) _all.Add(Note.Create());
        if (note == _note)
        {
            _dirty = false;
            _note = null!;
            FillList();
            Open(_all[Math.Min(index, _all.Count - 1)]);
        }
        else FillList();
        Say("Note envoyée à la corbeille");
    }

    internal void SetTheme(string name)
    {
        // Avant de changer : le texte sans couleur choisie se reconnaît à l'encre du thème quitté.
        if (_dirty) Commit(); else Editor.StoreTo(_tab);
        Themes.Apply(name);
        _settings.Theme = Themes.Current.Name;
        foreach (var n in _all) Themes.Paint(n);
        ShowTab(_tab);
        SaveSettings();
        Editor.Box.Focus();
    }

    internal void SetBackground(string? back)
    {
        Editor.StoreTo(_tab);
        _note.BackColor = back;
        Themes.Paint(_note);
        ShowTab(_tab);   // recharge : la couleur de texte par défaut suit le fond
        MarkDirty();
        Editor.Box.Focus();
    }

    // ───────────── Enregistrement ─────────────

    private void MarkDirty()
    {
        _dirty = true;
        _autosave.Stop();
        _autosave.Start();
        ShowPosition();
    }

    private void MarkUnsaved(Note note) { _unsaved.Add(note); _autosave.Stop(); _autosave.Start(); }

    /// <summary>Enregistre tout ce qui est en attente. En cas d'échec, la note reste en mémoire et sera réessayée.</summary>
    internal bool Commit()
    {
        _autosave.Stop();
        if (_dirty)
        {
            Editor.StoreTo(_tab);
            if (_note.AutoTitle) _note.Title = Note.TitleFrom(_note.Tabs[0].Text);
            _note.ModifiedAt = DateTime.Now;
            Title = _note.Title + " — Prise de notes";
            _dirty = false;
            _unsaved.Add(_note);
        }
        foreach (var note in _unsaved.ToList())
            try { _store.Save(note); _unsaved.Remove(note); }
            catch (Exception e) when (NoteStore.IsIo(e))
            {
                _saveError = e.Message;
                Say("⚠ Enregistrement impossible, nouvel essai dans un instant : " + e.Message);
                _autosave.Start();
                return false;
            }
        if (_saveError is not null) { _saveError = null; Say("Enregistrée"); }
        ShowPosition();
        return true;
    }

    private void SaveSettings()
    {
        var bounds = WindowState == WindowState.Normal ? new Rect(Left, Top, ActualWidth, ActualHeight) : RestoreBounds;
        if (!bounds.IsEmpty && bounds.Width > 0)
            (_settings.Left, _settings.Top, _settings.Width, _settings.Height) = (bounds.Left, bounds.Top, bounds.Width, bounds.Height);
        _settings.Maximized = WindowState == WindowState.Maximized;
        _settings.SidebarWidth = Side.ActualWidth;
        _settings.LastNote = _note.Id;
        _settings.Order = _all.Select(n => n.Id).ToList();
        try { _store.SaveSettings(_settings); }
        catch (Exception e) when (NoteStore.IsIo(e)) { Say("⚠ Réglages non enregistrés : " + e.Message); }
    }

    private bool _placed;
    private void ApplySettings()
    {
        Editor.LineNumbers = _settings.LineNumbers;
        Editor.WordWrap = _settings.WordWrap;
        Editor.Box.SpellCheck.IsEnabled = _settings.SpellCheck;
        Editor.Zoom = _settings.Zoom;
        if (_placed) return;
        _placed = true;
        Width = Math.Max(MinWidth, _settings.Width);
        Height = Math.Max(MinHeight, _settings.Height);
        Side.Width = new GridLength(Math.Clamp(_settings.SidebarWidth, Side.MinWidth, Side.MaxWidth));
        var screen = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
            SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        // Position ignorée si l'écran où se trouvait la fenêtre n'est plus branché.
        if (_settings is { Left: { } x, Top: { } y } && screen.Contains(new Point(x + 60, y + 15))) (Left, Top) = (x, y);
        else WindowStartupLocation = WindowStartupLocation.CenterScreen;
        if (_settings.Maximized) WindowState = WindowState.Maximized;
    }

    private void Zoom(double? step)
    {
        Editor.Zoom = step is null ? 1 : Editor.Zoom + step.Value;
        _settings.Zoom = Editor.Zoom;
        ShowPosition();
    }

    // ───────────── Barre d'état ─────────────

    private void Say(string message) => Status.Text = $"{DateTime.Now:HH:mm}  {message}";

    private void ShowPosition()
    {
        if (_note is null) return;
        var (line, column) = Editor.Caret;
        var text = Editor.Map.Text;
        int selected = Editor.Box.Selection.IsEmpty ? 0 : Editor.Box.Selection.Text.Length;
        Position.Text = $"Ligne {line}, col. {column}" + (selected > 0 ? $"  ·  {selected} sélectionnés" : "")
            + $"  ·  {Note.CountWords(text)} mots  ·  {text.Length} caractères  ·  {Editor.Zoom:P0}  ·  "
            + (_dirty || _unsaved.Count > 0 ? "modifiée" : "enregistrée");
    }

    // ───────────── Fichiers ─────────────

    private void OpenFile()
    {
        var dialog = new OpenFileDialog { Filter = "Textes|*.txt;*.md;*.log;*.csv;*.json;*.xml;*.ini;*.rtf|Tous les fichiers|*.*" };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var bytes = File.ReadAllBytes(dialog.FileName);
            string text;
            // UTF-8, ou à défaut l'encodage des vieux fichiers Windows.
            try { using var reader = new StreamReader(new MemoryStream(bytes), new UTF8Encoding(false, true), true); text = reader.ReadToEnd(); }
            catch (DecoderFallbackException) { text = Encoding.Latin1.GetString(bytes); }
            NewNote();
            _note.Title = Path.GetFileNameWithoutExtension(dialog.FileName);
            _note.AutoTitle = false;
            _tab.Blocks = Path.GetExtension(dialog.FileName).Equals(".rtf", StringComparison.OrdinalIgnoreCase)
                ? Editor.FromRtf(text)
                : text.ReplaceLineEndings("\n").Split('\n').Select(l => new BlockModel { Inlines = new() { new InlineModel { Text = l } } }).ToList();
            ShowTab(_tab);
            MarkDirty();
        }
        catch (Exception e) when (NoteStore.IsIo(e) || e is ArgumentException) { MessageBox.Show(this, "Fichier illisible :\n" + e.Message, Title); }
    }

    /// <summary>Copie de l'onglet en noir sur blanc, pour le papier et les autres logiciels.</summary>
    private FlowDocument Printable()
    {
        Editor.StoreTo(_tab);
        return DocumentCodec.ToDocument(_tab.Blocks, Colors.Black, id => NoteStore.IsImageId(id) ? _store.ImagePath(_note, id) : null);
    }

    private void Export()
    {
        var name = string.Concat($"{_note.Title} - {_tab.Title}".Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
        var dialog = new SaveFileDialog { Filter = "Texte|*.txt|Texte enrichi|*.rtf", FileName = name };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            if (dialog.FilterIndex == 1) File.WriteAllText(dialog.FileName, new TextMap(Editor.Box.Document, columns: true).Text.Replace("\uFFFC", "[image]").ReplaceLineEndings());
            else
            {
                using var stream = File.Create(dialog.FileName);
                DocumentCodec.SaveRtf(Printable(), stream);
            }
            Say("Exportée : " + dialog.FileName);
        }
        catch (Exception e) when (NoteStore.IsIo(e)) { MessageBox.Show(this, "Export impossible :\n" + e.Message, Title); }
    }

    private void Print()
    {
        var dialog = new PrintDialog();
        if (dialog.ShowDialog() != true) return;
        var doc = Printable();
        doc.PageWidth = dialog.PrintableAreaWidth;
        doc.PageHeight = dialog.PrintableAreaHeight;
        doc.ColumnWidth = double.PositiveInfinity;
        doc.PagePadding = new Thickness(56);
        dialog.PrintDocument(((IDocumentPaginatorSource)doc).DocumentPaginator, _note.Title);
    }

    private void InsertImage()
    {
        var dialog = new OpenFileDialog { Filter = "Images|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff", Multiselect = true };
        if (dialog.ShowDialog(this) == true) Editor.InsertImageFiles(dialog.FileNames);
    }

    private void GoToLine()
    {
        var answer = Ui.Ask(this, "Aller à la ligne", $"Numéro de ligne (1 à {Editor.Paragraphs.Count}) :", Editor.Caret.Line.ToString());
        if (int.TryParse(answer, out var line)) Editor.GoToLine(line);
    }

    private void ShowAll()
    {
        Commit();
        var window = new Overview(this, _store, _all);
        window.ShowDialog();
        if (window.Restored.Count > 0) { _all.InsertRange(0, window.Restored); FillList(); }
        if (window.Chosen is { } note) { Filter.Clear(); Open(note); }
        Editor.Box.Focus();
    }

    private void OpenImage(NoteImage image)
    {
        if (image.Path is { } path && File.Exists(path)) new ImageViewer(this, NoteImage.Read(path)).ShowDialog();
    }

    private void OpenLink(Uri link)
    {
        try { Process.Start(new ProcessStartInfo(link.AbsoluteUri) { UseShellExecute = true })?.Dispose(); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { Say("Lien impossible à ouvrir : " + e.Message); }
    }

    private void CopyLink(string address)
    {
        try { Clipboard.SetText(address); }
        catch (System.Runtime.InteropServices.ExternalException) { Say("Presse-papiers indisponible"); }
    }

    // ───────────── Menus contextuels ─────────────

    private static MenuItem Item(string label, Action run, bool enabled = true, string keys = "")
    {
        var item = new MenuItem { Header = label, IsEnabled = enabled, InputGestureText = keys };
        item.Click += (_, _) => run();
        return item;
    }

    private void EditorMenu(object sender, ContextMenuEventArgs e)
    {
        var menu = Editor.Box.ContextMenu!.Items;
        menu.Clear();
        if (Ui.Ancestor<NoteImage>(e.OriginalSource) is { Path: { } path } image)
        {
            bool exists = File.Exists(path);
            menu.Add(Item("Agrandir", () => OpenImage(image), exists));
            menu.Add(Item("Copier l'image", () => ImageViewer.Copy(NoteImage.Read(path)), exists));
            menu.Add(Item("Enregistrer sous…", () => ImageViewer.Save(this, NoteImage.Read(path)), exists));
            menu.Add(new Separator());
            menu.Add(Item("Supprimer l'image", () => Editor.RemoveImage(image)));
            return;
        }
        var box = Editor.Box;
        if ((e.CursorLeft >= 0 ? Editor.LinkAt(Mouse.GetPosition(box)) : Editor.LinkAtCaret()) is { } link)
        {
            menu.Add(Item("Ouvrir le lien", () => OpenLink(link.Target)));
            menu.Add(Item("Copier l'adresse du lien", () => CopyLink(link.Target.OriginalString)));
            menu.Add(new Separator());
        }
        // Clic droit : le mot visé est celui sous la souris ; au clavier, celui du curseur.
        var at = e.CursorLeft >= 0 ? Editor.PositionAt(new Point(e.CursorLeft, e.CursorTop)) : box.CaretPosition;
        if (_settings.SpellCheck && at is not null && box.GetSpellingError(at) is { } error)
        {
            foreach (var word in error.Suggestions.Take(6)) menu.Add(Item(word, () => error.Correct(word)));
            if (!error.Suggestions.Any()) menu.Add(Item("Aucune suggestion", () => { }, false));
            menu.Add(Item("Ignorer ce mot", error.IgnoreAll));
            menu.Add(new Separator());
        }
        if (Editor.TableAt(at) is { } table)
        {
            menu.Add(Item("Supprimer le tableau", () => Editor.RemoveTable(table)));
            menu.Add(new Separator());
        }
        bool any = !box.Selection.IsEmpty;
        menu.Add(Item("Annuler", () => box.Undo(), box.CanUndo, "Ctrl+Z"));
        menu.Add(Item("Rétablir", () => box.Redo(), box.CanRedo, "Ctrl+Y"));
        menu.Add(new Separator());
        menu.Add(Item("Couper", box.Cut, any, "Ctrl+X"));
        menu.Add(Item("Copier", box.Copy, any, "Ctrl+C"));
        menu.Add(Item("Coller", Editor.Paste, true, "Ctrl+V"));
        menu.Add(Item("Coller sans mise en forme", Editor.PastePlain, true, "Ctrl+Maj+V"));
        menu.Add(new Separator());
        menu.Add(Item("Tout sélectionner", box.SelectAll, true, "Ctrl+A"));
        menu.Add(Item("Rechercher…", () => Find.Open(false), true, "Ctrl+F"));
        menu.Add(Item("Remplacer…", () => Find.Open(true), true, "Ctrl+R"));
    }

    private void TabMenu(object sender, ContextMenuEventArgs e)
    {
        var menu = TabList.ContextMenu!.Items;
        menu.Clear();
        menu.Add(Item("Nouvel onglet", NewTab, true, "Ctrl+T"));
        if (Ui.Ancestor<ListBoxItem>(e.OriginalSource)?.DataContext is not NoteTab tab) return;
        menu.Add(new Separator());
        // Après la fermeture du menu, qui reprendrait sinon le focus au champ de saisie.
        menu.Add(Item("Renommer", () => Dispatcher.BeginInvoke(DispatcherPriority.Input, () => tab.Renaming = true)));
        menu.Add(Item("Supprimer l'onglet", () => DeleteTab(tab), _note.Tabs.Count > 1));
    }

    // ───────────── Renommage en place (notes et onglets) ─────────────

    private void RenameNote_Click(object sender, RoutedEventArgs e) => ((Note)((FrameworkElement)sender).DataContext).Renaming = true;
    private void DeleteNote_Click(object sender, RoutedEventArgs e) => Delete((Note)((FrameworkElement)sender).DataContext);

    private void Rename_Shown(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is not true || sender is not TextBox box) return;
        box.Text = box.DataContext switch { Note n => n.Title, NoteTab t => t.Title, _ => "" };
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () => { box.Focus(); box.SelectAll(); });
    }

    private void Rename_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Escape)) return;
        e.Handled = true;
        EndRename((TextBox)sender, apply: e.Key == Key.Enter);
        Editor.Box.Focus();
    }

    private void Rename_LostFocus(object sender, KeyboardFocusChangedEventArgs e) => EndRename((TextBox)sender, apply: true);

    private void EndRename(TextBox box, bool apply)
    {
        var title = box.Text.Trim();
        switch (box.DataContext)
        {
            case Note { Renaming: true } n:
                n.Renaming = false;
                if (!apply || title == n.Title) return;
                // Un titre vidé redevient automatique.
                n.AutoTitle = title.Length == 0;
                n.Title = n.AutoTitle ? Note.TitleFrom(n.Tabs[0].Text) : title;
                MarkUnsaved(n);
                if (n == _note) Title = n.Title + " — Prise de notes";
                break;
            case NoteTab { Renaming: true } t:
                t.Renaming = false;
                if (!apply || title.Length == 0 || title == t.Title) return;
                t.Title = title;
                MarkUnsaved(_note);
                break;
        }
    }
}
