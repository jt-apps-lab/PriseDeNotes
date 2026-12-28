using PriseDeNotes.Wpf;

namespace PriseDeNotes.Wpf.Tests;

public class StoreTests
{
    [Fact]
    public void Une_note_enregistree_se_relit_a_l_identique() => Sta.Run(() =>
    {
        using var t = new TempStore();
        var note = Note.Create();
        var image = t.Store.AddImage(note, TempStore.Picture());
        note.Title = "Été";
        note.Tabs[0].Text = "gras\n\uFFFC";
        note.Tabs[0].Blocks = new()
        {
            EditorCase.Line(new InlineModel { Text = "gras", Bold = true, Color = "#FF0000", Size = 20 }),
            EditorCase.Line(new InlineModel { Image = image }),
        };
        t.Store.Save(note);

        var read = Assert.Single(t.Store.LoadAll());
        Assert.Equal((note.Id, "Été", "gras\n\uFFFC"), (read.Id, read.Title, read.Tabs[0].Text));
        Assert.Equal(note.Tabs[0].Blocks[0].Inlines, read.Tabs[0].Blocks[0].Inlines);
        Assert.True(File.Exists(t.Store.ImagePath(read, image)));
    });

    [Fact]
    public void Une_image_inutilisee_est_effacee_au_chargement_seulement() => Sta.Run(() =>
    {
        using var t = new TempStore();
        var note = Note.Create();
        var id = t.Store.AddImage(note, TempStore.Picture());
        t.Store.Save(note);
        Assert.True(File.Exists(t.Store.ImagePath(note, id)));
        t.Store.LoadAll();
        Assert.False(File.Exists(t.Store.ImagePath(note, id)));
    });

    [Fact]
    public void Un_fichier_illisible_est_signale_et_conserve()
    {
        using var t = new TempStore();
        var note = Note.Create();
        t.Store.Save(note);
        var file = Path.Combine(t.Store.FolderOf(note), "note.json");
        File.WriteAllText(file, "{ cassé");
        Assert.Empty(t.Store.LoadAll());
        Assert.Equal(1, t.Store.Unreadable);
        Assert.True(File.Exists(file));
    }

    [Theory]
    [InlineData(true, "récente")]
    [InlineData(false, "ancienne")]
    public void Un_tmp_complet_est_repris_un_tmp_tronque_est_ignore(bool complete, string expected)
    {
        using var t = new TempStore();
        var note = Note.Create();
        note.Title = "récente";
        t.Store.Save(note);
        var file = Path.Combine(t.Store.FolderOf(note), "note.json");
        var recent = File.ReadAllText(file);
        note.Title = "ancienne";
        t.Store.Save(note);
        File.WriteAllText(file + ".tmp", complete ? recent : recent[..40]);
        Assert.Equal(expected, Assert.Single(t.Store.LoadAll()).Title);
        Assert.False(File.Exists(file + ".tmp"));
    }

    [Fact]
    public void Un_json_incomplet_est_remis_d_aplomb()
    {
        using var t = new TempStore();
        var folder = Path.Combine(t.Root, "notes", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "note.json"),
            """{ "title": " ", "backColor": null, "tabs": [ null, { "title": "", "text": null, "blocks": null } ] }""");
        var note = Assert.Single(t.Store.LoadAll());
        Assert.Equal("Sans titre", note.Title);
        Assert.Equal("Onglet 1", Assert.Single(note.Tabs).Title);
    }

    [Fact]
    public void Archive_puis_restauration_avec_les_images_sans_ecraser() => Sta.Run(() =>
    {
        using var t = new TempStore();
        var note = Note.Create();
        var id = t.Store.AddImage(note, TempStore.Picture());
        note.Title = "Avec image";
        note.Tabs[0].Blocks = new() { EditorCase.Line(new InlineModel { Image = id }) };
        t.Store.Save(note);
        var zip = Path.Combine(t.Root, "a.zip");
        t.Store.Archive(new[] { note }, zip);

        var (notes, skipped) = t.Store.Restore(zip);
        var copy = Assert.Single(notes);
        Assert.Equal(0, skipped);
        Assert.NotEqual(note.Id, copy.Id);
        Assert.True(File.Exists(t.Store.ImagePath(copy, id)));
        Assert.Equal(2, t.Store.LoadAll().Count);
    });

    [Theory]
    [InlineData("..\\..\\secret")]
    [InlineData("abc")]
    public void Un_identifiant_d_image_douteux_est_refuse(string id)
    {
        using var t = new TempStore();
        Assert.Throws<ArgumentException>(() => t.Store.ImagePath(Note.Create(), id));
    }

    [Fact]
    public void Un_reglage_desactive_le_reste()
    {
        using var t = new TempStore();
        t.Store.SaveSettings(new Settings { WordWrap = false, ConfirmDelete = false });
        var s = t.Store.LoadSettings();
        Assert.False(s.WordWrap);
        Assert.False(s.ConfirmDelete);
    }

    [Theory]
    [InlineData("\n  \n un deux trois quatre cinq six", "un deux trois quatre cinq")]
    [InlineData("\uFFFC\n", "Nouvelle note")]
    public void Titre_automatique(string text, string expected) => Assert.Equal(expected, Note.TitleFrom(text));

    [Fact]
    public void L_ancien_fond_par_defaut_suit_desormais_le_theme()
    {
        using var t = new TempStore();
        var note = Note.Create();
        note.BackColor = "#1E1E1E";
        t.Store.Save(note);
        Assert.Null(Assert.Single(t.Store.LoadAll()).BackColor);
    }
}
