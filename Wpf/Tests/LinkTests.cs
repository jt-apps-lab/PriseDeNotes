using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PriseDeNotes.Wpf;

namespace PriseDeNotes.Wpf.Tests;

public class LinkTests
{
    [Theory]
    [InlineData("voir https://a.fr/x?y=1#z.", "https://a.fr/x?y=1#z", "https://a.fr/x?y=1#z")]
    [InlineData("(www.a.fr)", "www.a.fr", "https://www.a.fr/")]
    [InlineData("https://fr.wikipedia.org/wiki/A_(b)", "https://fr.wikipedia.org/wiki/A_(b)", "https://fr.wikipedia.org/wiki/A_(b)")]
    [InlineData("«http://a.fr»", "http://a.fr", "http://a.fr/")]
    public void Trouve_l_adresse_sans_la_ponctuation(string text, string shown, string target)
    {
        var link = Assert.Single(Links.Find(text));
        Assert.Equal((shown, target), (text.Substring(link.Index, link.Length), link.Target.AbsoluteUri));
    }

    [Theory]
    [InlineData("https://")]
    [InlineData("www.")]
    [InlineData("file:///C:/x.exe")]
    [InlineData("awww.fr et texte")]
    public void Ignore_ce_qui_n_est_pas_un_lien(string text) => Assert.Empty(Links.Find(text));

    /// <summary>Caractères dont les lettres mêmes, sans compter le trait de soulignement, sont bleues.</summary>
    private static string Blue(EditorCase c)
    {
        Sta.Pump();
        var editor = c.Editor;
        int w = (int)editor.ActualWidth, h = (int)editor.ActualHeight;
        var bitmap = new RenderTargetBitmap(w * 2, h * 2, 192, 192, PixelFormats.Pbgra32);
        bitmap.Render(editor);
        var px = new byte[w * h * 16];
        bitmap.CopyPixels(px, w * 8, 0);
        var origin = editor.Box.TranslatePoint(new Point(), editor);
        var found = new System.Text.StringBuilder();
        for (int i = 0; i < c.Text.Length; i++)
        {
            if (char.IsWhiteSpace(c.Text[i])) continue;
            var range = editor.Map.Range(i, 1);
            var a = range.Start.GetCharacterRect(LogicalDirection.Forward);
            var b = range.End.GetCharacterRect(LogicalDirection.Backward);
            bool blue = false;
            for (int y = (int)((a.Top + origin.Y) * 2); y < (a.Top + origin.Y + a.Height * 0.75) * 2; y++)
                for (int x = (int)((a.Left + origin.X) * 2) + 1; x < (b.Left + origin.X) * 2 - 1; x++)
                    blue |= px[(y * w * 2 + x) * 4] - px[(y * w * 2 + x) * 4 + 2] > 90;
            if (blue) found.Append(c.Text[i]);
        }
        return found.ToString();
    }

    [Fact]
    public void Seul_le_lien_est_bleu_sans_changer_la_note_ni_l_historique() => Sta.Run(() =>
    {
        using var c = new EditorCase("Github", "", "mmm http://amh.nu mmm www.hum.nu mm");
        var editor = c.Editor;
        int edits = 0;
        editor.Edited += () => edits++;
        const string both = "http//amhnuwwwhumnu";
        string Letters() => Blue(c).Replace(":", "").Replace(".", "");
        Assert.Equal(both, Letters());
        Assert.Equal((0, false), (edits, editor.Box.CanUndo));
        Assert.True(Assert.Single(c.Blocks[2].Inlines!) is { Underline: false, Color: null });

        // Le bleu suit le texte ajouté plus haut, et l'annulation reste en une étape.
        editor.Box.CaretPosition = editor.Map.Range(0, 1).Start;
        editor.InsertText("encore ");
        Assert.Equal(both, Letters());
        editor.Box.Undo();
        Assert.Equal(both, Letters());
        Assert.Equal((false, true), (editor.Box.CanUndo, editor.Box.CanRedo));

        c.Select(c.Text.IndexOf("http"), 13);
        editor.InsertText("rien");
        Assert.Equal("wwwhumnu", Letters());
        editor.Box.Undo();
        Assert.Equal(both, Letters());
    });

    [Fact]
    public void Le_lien_se_trouve_sous_la_souris_meme_sur_plusieurs_lignes() => Sta.Run(() =>
    {
        var url = "https://a.fr/" + new string('m', 90);
        using var c = new EditorCase(new[] { EditorCase.Line(new InlineModel { Text = url[..20] }, new InlineModel { Text = url[20..], Bold = true }), EditorCase.Line(new InlineModel { Text = "texte" }) });
        Sta.Pump();
        Point Middle(int i)
        {
            var r = c.Editor.Map.Range(i, 1);
            var a = r.Start.GetCharacterRect(LogicalDirection.Forward);
            return new Point(a.Left + 3, a.Top + a.Height / 2);
        }
        Assert.True(Middle(url.Length - 1).Y > Middle(0).Y + 5);
        Assert.Equal(url, c.Editor.LinkAt(Middle(2))?.Target.OriginalString);
        Assert.Equal(url, c.Editor.LinkAt(Middle(url.Length - 1))?.Target.OriginalString);
        Assert.Null(c.Editor.LinkAt(Middle(url.Length + 2)));
        Assert.Null(c.Editor.LinkAt(new Point(Middle(url.Length - 1).X + 60, Middle(url.Length - 1).Y)));
    });
}
