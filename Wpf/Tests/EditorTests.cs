using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using PriseDeNotes.Wpf;

namespace PriseDeNotes.Wpf.Tests;

public class EditorTests
{
    private static readonly SearchOptions Plain = new(false, false, false);

    [Fact]
    public void Le_document_garde_toute_la_mise_en_forme() => Sta.Run(() =>
    {
        var blocks = new[]
        {
            new BlockModel { Align = "Center", Inlines = new()
            {
                new InlineModel { Text = "a", Bold = true, Underline = true, Strike = true },
                new InlineModel { Text = "b", Italic = true, Font = "Consolas", Size = 24, Color = "#FF0000", Back = "#00FF00" },
                new InlineModel { Break = true }, new InlineModel { Text = "c" },
            } },
            new BlockModel { Type = "ol", Items = new()
            {
                new() { EditorCase.Line(new InlineModel { Text = "un" }),
                    new BlockModel { Type = "ul", Items = new() { new() { EditorCase.Line(new InlineModel { Text = "sous" }) } } } },
            } },
        };
        using var c = new EditorCase(blocks);
        Assert.Equal(System.Text.Json.JsonSerializer.Serialize(blocks), System.Text.Json.JsonSerializer.Serialize(c.Blocks));
        Assert.Equal("ab\nc\nun\nsous", c.Text);
    });

    [Fact]
    public void Tout_remplacer_garde_la_mise_en_forme_et_s_annule_en_une_fois() => Sta.Run(() =>
    {
        using var c = new EditorCase(new[]
        {
            EditorCase.Line(new InlineModel { Text = "un chat, " }, new InlineModel { Text = "chat", Bold = true }),
            EditorCase.Line(new InlineModel { Text = "chat" }),
        });
        int n = c.Editor.ReplaceMatches(Search.Find(c.Text, "chat", Plain), _ => "chaton");
        Assert.Equal(3, n);
        Assert.Equal("un chaton, chaton\nchaton", c.Text);
        Assert.Contains(c.Blocks[0].Inlines!, i => i is { Text: "chaton", Bold: true });
        c.Editor.Box.Undo();
        Assert.Equal("un chat, chat\nchat", c.Text);
    });

    [Fact]
    public void Remplacer_a_cheval_sur_deux_mises_en_forme() => Sta.Run(() =>
    {
        using var c = new EditorCase(new[] { EditorCase.Line(new InlineModel { Text = "abc" }, new InlineModel { Text = "def", Bold = true }) });
        c.Editor.ReplaceMatches(Search.Find(c.Text, "cd", Plain), _ => "-");
        Assert.Equal("ab-ef", c.Text);
    });

    [Fact]
    public void Remplacer_des_resultats_colles() => Sta.Run(() =>
    {
        using var c = new EditorCase("aaaa\naa".Split('\n'));
        c.Editor.ReplaceMatches(Search.Find(c.Text, "aa", Plain), _ => "xyz");
        Assert.Equal("xyzxyz\nxyz", c.Text);
        c.Editor.ReplaceMatches(Search.Find(c.Text, "z\n", new(false, false, true)), _ => "-");
        Assert.Equal("xyzxy-xyz", c.Text);
    });

    [Fact]
    public void Remplacer_ne_supprime_jamais_une_image() => Sta.Run(() =>
    {
        using var c = new EditorCase("ab");
        c.Editor.InsertImage(TempStore.Picture());
        c.Editor.ReplaceMatches(Search.Find(c.Text, ".+", new(false, false, true)), _ => "");
        Assert.Contains('\uFFFC', c.Text);
    });

    [Fact]
    public void Une_image_supprimee_revient_avec_annuler() => Sta.Run(() =>
    {
        using var c = new EditorCase("avant");
        c.Editor.InsertImage(TempStore.Picture());
        var id = Assert.Single(c.Blocks.SelectMany(b => b.Inlines ?? new()), i => i.Image is not null).Image;
        c.Select(c.Text.IndexOf('\uFFFC'), 1);
        c.Editor.Box.Selection.Text = "";
        Assert.DoesNotContain('\uFFFC', c.Text);
        c.Editor.Box.Undo();
        Assert.Contains(c.Blocks.SelectMany(b => b.Inlines ?? new()), i => i.Image == id);
    });

    [Fact]
    public void Lignes_dupliquer_deplacer_supprimer_annuler() => Sta.Run(() =>
    {
        using var c = new EditorCase("a", "b", "c");
        c.Select(2, 1);
        c.Editor.DuplicateLines();
        Assert.Equal("a\nb\nb\nc", c.Text);
        c.Editor.Box.Undo();
        Assert.Equal("a\nb\nc", c.Text);
        c.Select(2, 1);
        c.Editor.MoveLines(up: true);
        Assert.Equal("b\na\nc", c.Text);
        c.Editor.MoveLines(up: false);
        c.Editor.MoveLines(up: false);
        c.Editor.MoveLines(up: false);
        Assert.Equal("a\nc\nb", c.Text);
        c.Editor.DeleteLines();
        Assert.Equal("a\nc", c.Text);
        c.Editor.Box.SelectAll();
        c.Editor.DeleteLines();
        Assert.Equal("", c.Text);
        c.Editor.InsertText("x");
        Assert.Equal("x", c.Text);
    });

    [Fact]
    public void Trier_nettoyer_changer_la_casse() => Sta.Run(() =>
    {
        using var c = new EditorCase("poire  ", "Été", "abricot\t");
        c.Editor.TrimTrailing();
        c.Editor.SortLines();
        Assert.Equal("abricot\nÉté\npoire", c.Text);
        c.Select(0, 7);
        c.Editor.ChangeCase(s => s.ToUpper());
        Assert.Equal("ABRICOT\nÉté\npoire", c.Text);
    });

    [Fact]
    public void Souligner_ne_retire_pas_le_barre() => Sta.Run(() =>
    {
        using var c = new EditorCase(new[] { EditorCase.Line(new InlineModel { Text = "abc", Strike = true }, new InlineModel { Text = "def" }) });
        c.Select(1, 4);
        c.Editor.ToggleDecoration(TextDecorationLocation.Underline);
        Assert.Equal(new[] { ("a", false, true), ("bc", true, true), ("de", true, false), ("f", false, false) },
            c.Blocks[0].Inlines!.Select(i => (i.Text!, i.Underline, i.Strike)));
    });

    [Fact]
    public void Inserer_plusieurs_lignes_au_milieu_d_un_texte() => Sta.Run(() =>
    {
        using var c = new EditorCase("début fin");
        c.Editor.Box.CaretPosition = c.Editor.Map.Range(5, 1).Start;
        c.Editor.Insert(new[]
        {
            EditorCase.Line(new InlineModel { Text = "1", Bold = true }),
            EditorCase.Line(new InlineModel { Text = "2" }),
        });
        Assert.Equal("début1\n2 fin", c.Text);
        Assert.Contains(c.Blocks[0].Inlines!, i => i is { Text: "1", Bold: true });
        c.Editor.Box.Undo();
        Assert.Equal("début fin", c.Text);
    });

    [Fact]
    public void Rtf_externe_garde_les_styles_mais_pas_les_couleurs() => Sta.Run(() =>
    {
        using var c = new EditorCase("");
        var blocks = c.Editor.FromRtf(@"{\rtf1\ansi{\colortbl;\red0\green0\blue0;}\cf1\fs40 noir \b gras\b0\par suite}");
        var runs = blocks.SelectMany(b => b.Inlines ?? new()).ToList();
        Assert.All(runs, r => Assert.True(r.Color is null && r.Size is null));
        Assert.Contains(runs, r => r.Text!.Contains("gras") && r.Bold);
    });

    [Fact]
    public void Position_du_curseur_et_aller_a_la_ligne() => Sta.Run(() =>
    {
        using var c = new EditorCase("abc", "def", "ghi");
        c.Editor.GoToLine(3);
        Assert.Equal((3, 1), c.Editor.Caret);
        c.Editor.GoToLine(999);
        Assert.Equal(3, c.Editor.Caret.Line);
        c.Editor.Box.CaretPosition = c.Editor.Map.Range(4, 2).End;
        Assert.Equal((2, 3), c.Editor.Caret);
    });

    [Theory]
    [InlineData("#1E1E1E", 226)]
    [InlineData("#FFFFFF", 26)]
    public void Le_texte_reste_lisible_sur_le_fond(string back, byte red) => Assert.Equal(red, DocumentCodec.InkFor(DocumentCodec.ParseColor(back, Colors.Red)).R);

    [Fact]
    public void Copie_partielle_avec_image() => Sta.Run(() =>
    {
        using var c = new EditorCase("abcdef", "ghi");
        c.Editor.Box.CaretPosition = c.Editor.Map.Range(2, 1).End;
        c.Editor.InsertImage(TempStore.Picture());
        c.Select(1, 8);
        var copy = c.Editor.SelectionModel();
        Assert.Equal(new[] { "bc", null, "def" }, copy[0].Inlines!.Select(i => i.Text));
        Assert.Equal("g", Assert.Single(copy[1].Inlines!).Text);
    });

    [Fact]
    public void Export_rtf_puis_import_garde_texte_et_image() => Sta.Run(() =>
    {
        using var c = new EditorCase("texte");
        c.Editor.InsertImage(TempStore.Picture());
        var doc = DocumentCodec.ToDocument(c.Blocks, Colors.Black, id => c.Temp.Store.ImagePath(c.Note, id));
        using var stream = new MemoryStream();
        DocumentCodec.SaveRtf(doc, stream);
        var back = c.Editor.FromRtf(System.Text.Encoding.UTF8.GetString(stream.ToArray())).SelectMany(b => b.Inlines ?? new()).ToList();
        Assert.Contains(back, i => i.Text == "texte");
        Assert.Contains(back, i => i.Image is not null);
    });
}
