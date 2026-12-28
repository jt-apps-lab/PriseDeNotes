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
}
