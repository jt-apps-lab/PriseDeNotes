using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PriseDeNotes.Wpf;

namespace PriseDeNotes.Wpf.Tests;

public class WindowTests
{
    private static void Open(Action<MainWindow, TempStore> test) => Sta.Run(() =>
    {
        using var t = new TempStore();
        var w = new MainWindow(t.Store) { ShowActivated = false };
        w.Show();
        Sta.Pump();
        try { test(w, t); }
        finally { w.Close(); }
    });

    private static T Named<T>(MainWindow w, string name) => (T)w.FindName(name);

    [Fact]
    public void Saisie_onglets_et_reouverture() => Open((w, t) =>
    {
        var editor = Named<NoteEditor>(w, "Editor");
        editor.InsertText("Liste de courses");
        w.NewTab();
        editor.InsertText("second");
        Assert.True(w.Commit());
        var note = Assert.Single(t.Store.LoadAll());
        Assert.Equal("Liste de courses", note.Title);
        Assert.Equal(new[] { "Liste de courses", "second" }, note.Tabs.Select(x => x.Text));
        Assert.Equal("Onglet 2", note.ActiveTab.Title);
    });

    [Fact]
    public void Changer_de_note_ne_melange_pas_les_textes() => Open((w, t) =>
    {
        var editor = Named<NoteEditor>(w, "Editor");
        var first = w.CurrentNote;
        editor.InsertText("première");
        w.NewNote();
        editor.InsertText("deuxième");
        w.Open(first);
        Assert.Equal("première", editor.Map.Text);
        Assert.Equal(new[] { "deuxième", "première" }, t.Store.LoadAll().Select(n => n.Tabs[0].Text).Order());
    });

    [Fact]
    public void Un_echec_d_enregistrement_est_rattrape() => Open((w, t) =>
    {
        var editor = Named<NoteEditor>(w, "Editor");
        editor.InsertText("un");
        Assert.True(w.Commit());
        var file = Path.Combine(t.Store.FolderOf(w.CurrentNote), "note.json");
        using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            editor.InsertText(" deux");
            Assert.False(w.Commit());
        }
        Assert.True(w.Commit());
        Assert.Equal("un deux", t.Store.LoadAll()[0].Tabs[0].Text);
    });

    [Fact]
    public void Barre_de_recherche_et_remplacement_un_par_un() => Open((w, _) =>
    {
        var editor = Named<NoteEditor>(w, "Editor");
        editor.InsertText("aa b aa b aa");
        editor.Box.CaretPosition = editor.Box.Document.ContentStart;
        var bar = Named<FindBar>(w, "Find");
        bar.Open(replace: true);
        ((TextBox)bar.FindName("Query")).Text = "aa";
        ((TextBox)bar.FindName("With")).Text = "aaa";
        var count = (TextBlock)bar.FindName("Count");
        Assert.Equal("1 sur 3", count.Text);
        bar.Replace();
        Assert.Equal("aaa b aa b aa", editor.Map.Text);
        Assert.Equal("aa", editor.Box.Selection.Text);
        bar.Replace();
        Assert.Equal("aaa b aaa b aa", editor.Map.Text);
        bar.Step(forward: false);
        bar.ReplaceAll();
        Assert.StartsWith("aaa", editor.Map.Text);
        Sta.Pump();
        bar.Close();
        Assert.Equal(Visibility.Collapsed, bar.Visibility);
    });

    [Fact]
    public void Raccourcis_classiques() => Open((w, _) =>
    {
        const ModifierKeys ctrl = ModifierKeys.Control, shift = ModifierKeys.Shift;
        var editor = Named<NoteEditor>(w, "Editor");
        var bar = Named<FindBar>(w, "Find");
        var with = (TextBox)bar.FindName("With");
        editor.InsertText("mot");
        Assert.True(w.Shortcut(Key.F, ctrl, true));
        Assert.Equal((Visibility.Visible, Visibility.Collapsed), (bar.Visibility, with.Visibility));
        Assert.True(w.Shortcut(Key.Escape, ModifierKeys.None, true));
        Assert.Equal(Visibility.Collapsed, bar.Visibility);
        foreach (var key in new[] { Key.R, Key.H })
        {
            Assert.True(w.Shortcut(key, ctrl, true));
            Assert.Equal((Visibility.Visible, Visibility.Visible), (bar.Visibility, with.Visibility));
            bar.Close();
        }
        w.Shortcut(Key.D, ctrl, true);
        Assert.Equal("mot\nmot", editor.Map.Text);
        w.Shortcut(Key.Z, ctrl, true);
        Assert.Equal("mot", editor.Map.Text);
        w.Shortcut(Key.Z, ctrl | shift, true);
        Assert.Equal("mot\nmot", editor.Map.Text);
        // Hors de l'éditeur (champ de recherche), Ctrl+Z et Ctrl+D restent au champ.
        Assert.False(w.Shortcut(Key.Z, ctrl, false));
        Assert.False(w.Shortcut(Key.A, ModifierKeys.None, true));
    });

    [Fact]
    public void Changer_de_theme_garde_le_texte_et_suit_les_papiers() => Open((w, t) =>
    {
        var editor = Named<NoteEditor>(w, "Editor");
        editor.InsertText("bonjour");
        w.SetBackground("vert");
        foreach (var theme in Themes.All)
        {
            w.SetTheme(theme.Name);
            Assert.Equal("bonjour", editor.Map.Text);
            Assert.True(w.Commit());
            var note = Assert.Single(t.Store.LoadAll());
            // Ni l'encre ni le papier du thème ne se figent dans la note.
            Assert.Null(Assert.Single(note.Tabs[0].Blocks[0].Inlines!).Color);
            Assert.Equal("vert", note.BackColor);
            Assert.Equal(theme.Name, t.Store.LoadSettings().Theme);
            Assert.Equal(theme.Dark, !DocumentCodec.IsLight(Themes.PaperOf("vert")));
        }
        w.SetTheme("inconnu");
        Assert.Equal("Graphite", Themes.Current.Name);
    });

    [Fact]
    public void Un_texte_surligne_reste_lisible_dans_tous_les_themes() => Open((w, _) =>
    {
        var editor = Named<NoteEditor>(w, "Editor");
        editor.InsertText("surligné");
        editor.Box.SelectAll();
        editor.SetHighlight(System.Windows.Media.Colors.Yellow);
        foreach (var theme in Themes.All.Concat(Themes.All.Reverse()))
        {
            w.SetTheme(theme.Name);
            var run = editor.Paragraphs[0].Inlines.OfType<System.Windows.Documents.Run>().First(r => r.Text.Length > 0);
            Assert.False(DocumentCodec.IsLight(((System.Windows.Media.SolidColorBrush)run.Foreground).Color), theme.Name);
        }
        w.SetTheme("Graphite");
    });

    [Fact]
    public void Contrastes_suffisants_dans_chaque_theme() => Sta.Run(() =>
    {
        static double Light(System.Windows.Media.Color c)
        {
            static double F(byte v) { var x = v / 255.0; return x <= 0.03928 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4); }
            return 0.2126 * F(c.R) + 0.7152 * F(c.G) + 0.0722 * F(c.B);
        }
        static double Ratio(System.Windows.Media.Color a, System.Windows.Media.Color b)
        {
            var (x, y) = (Light(a), Light(b));
            return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
        }
        foreach (var theme in Themes.All)
        {
            Themes.Apply(theme.Name);
            var c = Themes.Keys.Zip(theme.Colors).ToDictionary(p => p.First, p => DocumentCodec.ParseColor(p.Second, default));
            foreach (var (ink, back) in new[] { ("Text", "Surface"), ("Text", "Surface2"), ("Text", "Selected"), ("Text", "Hover"), ("TextDim", "Surface"), ("TextDim", "Surface2") })
                Assert.True(Ratio(c[ink], c[back]) >= 4.5, $"{theme.Name} : {ink} sur {back} = {Ratio(c[ink], c[back]):0.0}");
            foreach (var paper in Themes.Papers.Select(p => p.Name).Append(null))
                foreach (var back in new[] { Themes.PaperOf(paper), theme.Chips ? Themes.ChipOf(paper) : Themes.PaperOf(paper) })
                    Assert.True(Ratio(DocumentCodec.InkFor(back), back) >= 7, $"{theme.Name} : papier {paper}");
        }
        Themes.Apply("Graphite");
    });
}
