using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using PriseDeNotes.Wpf;

namespace PriseDeNotes.Wpf.Tests;

public class TableTests
{
    private const string Page = "Version:0.9\r\nStartHTML:0000000105\r\n<html><body>\r\n<!--StartFragment-->"
        + "<p style=\"color: rgb(1,2,3)\">visite du marché</p><hr><h3 style=\"font-weight: 600\">2. Fruits goûtés</h3>"
        + "<table><thead><tr><th>Fruit</th><th>Description</th><th>Avis / ce qu'on en retient</th></tr></thead><tbody>"
        + "<tr><td><strong>Pomme</strong> (aussi appelée « reinette »)</td><td>Ronde et rouge, peau qui se\n détache en rubans, chair blanche « comme la neige »</td>"
        + "<td>Récoltée dans le verger. <strong>Ce n'est pas la plus sucrée</strong>&nbsp;: c'est un <strong>fruit de garde qui tient tout l'hiver</strong>. Elle se cuit bien. Voir www.exemple.fr/verger pour la suite</td></tr>"
        + "<tr><td><strong>Poire</strong></td><td>Longue et verte</td><td>Une chair très <em>fondante</em></td></tr>"
        + "</tbody></table><ul><li>un<ul><li>sous</li></ul></li><li>deux</li></ul><!--EndFragment--></body></html>";

    private static BlockModel Table(params string[] rows) => new()
    {
        Type = "table",
        Rows = rows.Select(r => r.Split('|').Select(t => new CellModel { Blocks = new() { EditorCase.Line(new InlineModel { Text = t }) } }).ToList()).ToList(),
    };

    private static string Of(IEnumerable<BlockModel> blocks) =>
        string.Join("\n", blocks.SelectMany(b => b.Paragraphs()).Select(p => string.Concat((p.Inlines ?? new()).Select(i => i.Text))));

    private static List<BlockModel> Parse(string html) => HtmlImport.Parse(html);

    private static void Paste(EditorCase c, string? html, string text)
    {
        var data = new DataObject();
        if (html is not null) data.SetData(DataFormats.Html, html);
        data.SetData(DataFormats.UnicodeText, text);
        // Le même chemin que Ctrl+V, sans toucher au presse-papiers de la machine.
        var e = new DataObjectPastingEventArgs(data, false, DataFormats.UnicodeText);
        c.Editor.Box.RaiseEvent(e);
        if (!e.CommandCancelled) c.Editor.InsertText((string)data.GetData(e.FormatToApply));
    }

    private static TableRow Row(EditorCase c, int n) => c.Editor.Box.Document.Blocks.OfType<Table>().Single().RowGroups[0].Rows[n];

    [Fact]
    public void Une_page_web_garde_titres_tableau_et_listes()
    {
        var blocks = Parse(Page);
        Assert.Equal(new[] { "p", "p", "p", "table", "p", "ul" }, blocks.Select(b => b.Type));
        Assert.True(blocks[2].Inlines![0] is { Bold: true, Size: > 15, Color: null });
        var rows = blocks[3].Rows!;
        Assert.Equal(new[] { 3, 3, 3 }, rows.Select(r => r.Count));
        Assert.True(rows[0][0].Blocks[0].Inlines![0].Bold);
        Assert.Equal(new[] { ("Pomme", true), (" (aussi appelée « reinette »)", false) }, rows[1][0].Blocks[0].Inlines!.Select(i => (i.Text!, i.Bold)));
        Assert.Contains("peau qui se détache", Of(rows[1][1].Blocks));
        Assert.Equal("ul", blocks[5].Items![0][1].Type);
    }

    [Theory]
    [InlineData("<p>a</p><p>b</p>", "a\n\nb")]
    [InlineData("<p style='margin:0'>a</p><p style='margin:0'>b</p>", "a\nb")]
    [InlineData("<div>a<br>b</div><div><br></div><div>c</div>", "a\nb\n\nc")]
    [InlineData("a <b> b</b>\n c", "a b c")]
    [InlineData("<div style='white-space: pre'><div>if x:</div><div>    y  z</div></div>", "if x:\n    y  z")]
    [InlineData("<pre>a\n  b</pre>", "a\n  b")]
    [InlineData("<script>alert('<p>')</script><style>p{}</style>1 &lt; 2 &amp; <!-- non -->oui", "1 < 2 & oui")]
    [InlineData("<span style='display:none'>caché</span>vu <img src='http://x/y.png'>", "vu")]
    [InlineData("<ul><li>a<li>b</ul>", "a\nb")]
    [InlineData("<ul><li><input type=checkbox checked>fait</li></ul>", "☑ fait")]
    [InlineData("<table><tr><td><table><tr><td>x<td>y</table></td><td>z</td></tr></table>", "x\ny\n\nz")]
    [InlineData("5 < 6 et a<b sans fin", "5 < 6 et a<b sans fin")]
    [InlineData("<img src='x'>", "")]
    [InlineData("", "")]
    public void Html_en_texte(string html, string expected) => Assert.Equal(expected, Of(Parse(html)));

    [Fact]
    public void Html_styles_css_et_fragment_de_tableau()
    {
        // Google Docs enveloppe tout dans un <b> qui n'est pas gras.
        var runs = Parse("<b style='font-weight:normal'>n<span style='font-weight:700;font-style:italic;text-decoration:underline'>g</span></b>")[0].Inlines!;
        Assert.False(runs[0].Bold);
        Assert.True(runs[1] is { Bold: true, Italic: true, Underline: true });
        Assert.Equal("table", Parse("<tr><td>a</td><td>b</td></tr>")[0].Type);
        Assert.Equal(2, Parse("<table><tr><td colspan=2>a</td></tr><tr><td>b</td><td>c</td></tr></table>")[0].Rows![0][0].ColSpan);
    }

    [Fact]
    public void Html_tres_imbrique_ne_fait_pas_tomber_l_application() => Sta.Run(() =>
    {
        using var c = new EditorCase("");
        Paste(c, string.Concat(Enumerable.Repeat("<div><ul><li>", 5000)) + "fond", "fond");
        c.Editor.StoreTo(c.Note.Tabs[0]);
        c.Temp.Store.Save(c.Note);
        Assert.Contains("fond", c.Text);
        Assert.Contains("fond", Of(Assert.Single(new NoteStore(c.Temp.Root, recycle: false).LoadAll()).Tabs[0].Blocks));
    });

    [Fact]
    public void Coller_enregistrer_recharger_annuler_retablir() => Sta.Run(() =>
    {
        using var c = new EditorCase("avant", "", "après");
        c.Editor.GoToLine(2);
        Paste(c, Page, "texte");
        Assert.StartsWith("avant\nvisite", c.Text);
        Assert.EndsWith("deux\naprès", c.Text);
        var json = System.Text.Json.JsonSerializer.Serialize(c.Blocks);
        Assert.InRange(c.Blocks.Single(b => b.Type == "table").Columns!.Sum(), 95, 100.01);
        c.Editor.Box.Undo();
        Assert.Equal("avant\n\naprès", c.Text);
        c.Editor.Box.Redo();
        Assert.Equal(json, System.Text.Json.JsonSerializer.Serialize(c.Blocks));
        c.Temp.Store.Save(c.Note);
        var back = Assert.Single(new NoteStore(c.Temp.Root, recycle: false).LoadAll());
        Assert.Equal(json, System.Text.Json.JsonSerializer.Serialize(back.Tabs[0].Blocks));
        c.Editor.Load(c.Temp.Store, back, back.Tabs[0]);
        c.Editor.StoreTo(back.Tabs[0]);
        Assert.Equal(json, System.Text.Json.JsonSerializer.Serialize(back.Tabs[0].Blocks));
    });

    [Fact]
    public void Coller_au_milieu_d_une_ligne_et_dans_une_cellule() => Sta.Run(() =>
    {
        using var c = new EditorCase("début fin");
        c.Editor.Box.CaretPosition = c.Editor.Map.Range(5, 1).Start;
        c.Editor.Insert(new[] { Table("a|b") });
        Assert.Equal("début\na\nb\n fin", c.Text);
        c.Select(6, 1);
        c.Editor.Insert(new[] { Table("1|2", "3|4") });
        Assert.Equal("début\n1\t2\n3\t4\nb\n fin", c.Text);
        Assert.Single(c.Blocks, b => b.Type == "table");
    });

    private static readonly string Marked = "visite du marché.\r\n\r\n---\r\n\r\n## 2. Fruits goûtés\r\n\r\n| Fruit | Description | Avis / ce qu'on en retient |\r\n|---|:---:|---|\r\n"
        + "| **Pomme** (aussi « reinette ») | Très *ronde* | **Ce n'est pas la plus sucrée** : c'est un `a|b` |\r\n".Replace("a|b", "a\\|b")
        + "| Les « rouges » | 3+ sortes<br>en panier |\r\n\r\n1. un\r\n   - sous **gras**\r\n\r\n2. deux\r\n\r\nfin";

    [Fact]
    public void Markdown_du_bouton_copier() => Sta.Run(() =>
    {
        using var c = new EditorCase("");
        Paste(c, null, Marked);
        Assert.Equal("visite du marché.\n\n2. Fruits goûtés\nFruit\nDescription\nAvis / ce qu'on en retient\nPomme (aussi « reinette »)\nTrès ronde\n"
            + "Ce n'est pas la plus sucrée : c'est un a|b\nLes « rouges »\n3+ sortes\nen panier\n\n\nun\nsous gras\ndeux\n\nfin", c.Text);
        var table = c.Blocks.Single(b => b.Type == "table");
        Assert.True(table.Rows![1][0].Blocks[0].Inlines![0] is { Text: "Pomme", Bold: true });
        Assert.Equal("Center", table.Rows[1][1].Blocks[0].Align);
        Assert.Equal(2, c.Blocks.Single(b => b.Type == "ol").Items!.Count);
        c.Editor.Box.Undo();
        Assert.Equal("", c.Text);
    });

    [Theory]
    [InlineData("**a** et __b__, 2 * 3 * 4, nom_de_fichier", "a et b, 2 * 3 * 4, nom_de_fichier")]
    [InlineData("voir [le site](https://x.fr/a_b_c) **ici**", "voir le site (https://x.fr/a_b_c) ici")]
    [InlineData("## T\n```py\nif a < b:\n    **x**\n```", "T\nif a < b:\n    **x**")]
    [InlineData("- [x] fait\n- [ ] à **faire**", "☑ fait\n☐ à faire")]
    [InlineData("**a**\n\n3. trois", "a\n\n3. trois")]
    [InlineData("> cité **ici**\n> suite", "cité ici\nsuite")]
    [InlineData("ligne 1\nligne \\*2\\* `*c*`", "ligne 1\nligne *2* *c*")]
    public void Markdown_en_texte(string text, string expected) => Assert.Equal(expected, Of(MarkdownImport.Parse(text)));

    [Theory]
    [InlineData("- pain\n- lait")]
    [InlineData("# commentaire\n- a\n- b")]
    [InlineData("## section\nserveur: x\n- a")]
    [InlineData("a = 2**3 ** b; f(**k, **l)")]
    [InlineData("/** doc **/")]
    [InlineData("a | b\nc | d")]
    [InlineData("")]
    public void Un_texte_ordinaire_n_est_pas_du_markdown(string text) => Assert.False(MarkdownImport.Looks(text));

    [Fact]
    public void Une_adresse_copiee_seule_reste_une_adresse() => Sta.Run(() =>
    {
        using var c = new EditorCase("");
        Paste(c, "<a href='https://exemple.fr/a'>Titre de la page</a>", "https://exemple.fr/a");
        Assert.Equal("https://exemple.fr/a", c.Text);
    });

    [Fact]
    public void Lignes_d_un_tableau() => Sta.Run(() =>
    {
        using var c = new EditorCase(new[] { Table("a|b", "c|d") });
        Assert.Equal("a\nb\nc\nd\n", c.Text);
        c.Select(2, 1);
        c.Editor.DuplicateLines();
        Assert.Equal("a\nb\na\nb\nc\nd\n", c.Text);
        c.Editor.Box.Undo();
        c.Select(2, 1);
        c.Editor.MoveLines(up: false);
        Assert.Equal("c\nd\na\nb\n", c.Text);
        c.Editor.MoveLines(up: false);
        c.Editor.MoveLines(up: true);
        Assert.Equal("a\nb\nc\nd\n", c.Text);
        c.Editor.DeleteLines();
        Assert.Equal("c\nd\n", c.Text);
        c.Editor.DeleteLines();
        Assert.Equal("", c.Text);
        c.Editor.InsertText("x");
        Assert.Equal("x", c.Text);
    });

    [Fact]
    public void Tableau_dans_une_selection_plus_large_et_suppression() => Sta.Run(() =>
    {
        using var c = new EditorCase(new[] { EditorCase.Line(new InlineModel { Text = "x" }), Table("a|b"), EditorCase.Line(new InlineModel { Text = "y" }) });
        c.Editor.Box.SelectAll();
        c.Editor.DuplicateLines();
        Assert.Equal("x\na\nb\ny\nx\na\nb\ny", c.Text);
        c.Editor.Box.Undo();
        c.Editor.RemoveTable(c.Editor.Box.Document.Blocks.OfType<Table>().Single());
        Assert.Equal("x\ny", c.Text);
        c.Editor.Box.Undo();
        Assert.Equal(2, Row(c, 0).Cells.Count);
        c.Select(6, 1);
        c.Editor.MoveLines(up: true);
        Assert.Equal("x\ny\na\nb\n", c.Text);
    });

    [Fact]
    public void Copier_un_tableau_ou_une_partie() => Sta.Run(() =>
    {
        using var c = new EditorCase(new[] { EditorCase.Line(new InlineModel { Text = "x" }), Table("a|b|c", "d|e|f"), EditorCase.Line(new InlineModel { Text = "y" }) });
        c.Editor.Box.SelectAll();
        Assert.Equal(new[] { "p", "table", "p" }, c.Editor.SelectionModel().Select(b => b.Type));
        var box = c.Editor.Box;
        box.Selection.Select(Row(c, 0).Cells[1].Blocks.FirstBlock.ContentStart, Row(c, 1).Cells[2].Blocks.FirstBlock.ContentEnd);
        var part = Assert.Single(c.Editor.SelectionModel());
        Assert.Equal("b\nc\ne\nf", Of(new[] { part }));
        c.Editor.ToggleDecoration(TextDecorationLocation.Underline);
        Assert.Equal("bcef", string.Concat(c.Blocks.SelectMany(b => b.Paragraphs()).SelectMany(p => p.Inlines ?? new()).Where(i => i.Underline).Select(i => i.Text)));
        c.Select(2, 1);
        Assert.Equal("p", Assert.Single(c.Editor.SelectionModel()).Type);
    });

    [Fact]
    public void Remplacer_ne_vide_pas_les_cellules() => Sta.Run(() =>
    {
        using var c = new EditorCase(new[] { Table("chat  |b", "c|chat") });
        c.Editor.ReplaceMatches(Search.Find(c.Text, "\\n", new(false, false, true)), _ => "-");
        Assert.Equal("chat  \nb\nc\nchat\n", c.Text);
        c.Editor.TrimTrailing();
        c.Editor.ReplaceMatches(Search.Find(c.Text, "chat", new(false, false, false)), _ => "chien");
        Assert.Equal("chien\nb\nc\nchien\n", c.Text);
        Assert.Equal("chien\tb\nc\tchien\n", new TextMap(c.Editor.Box.Document, columns: true).Text);
    });

    [Fact]
    public void Les_images_des_cellules_sont_connues_de_la_note() => Sta.Run(() =>
    {
        using var c = new EditorCase(new[] { Table("a|b") });
        c.Select(0, 1);
        c.Editor.InsertImage(TempStore.Picture());
        c.Editor.StoreTo(c.Note.Tabs[0]);
        Assert.Single(c.Note.Tabs[0].ImageIds());
    });

    [Fact]
    public void Export_rtf_puis_import_garde_le_tableau() => Sta.Run(() =>
    {
        using var c = new EditorCase("");
        var doc = DocumentCodec.ToDocument(new[] { Table("nom|une description bien plus longue que le nom", "c|d") }, Colors.Black, _ => null);
        using var stream = new MemoryStream();
        DocumentCodec.SaveRtf(doc, stream);
        var table = c.Editor.FromRtf(System.Text.Encoding.UTF8.GetString(stream.ToArray())).Single(b => b.Type == "table");
        Assert.Equal(new[] { 2, 2 }, table.Rows!.Select(r => r.Count));
        Assert.Equal("nom\nune description bien plus longue que le nom\nc\nd", Of(new[] { table }));
    });

    [Fact]
    public void Tableau_abime_dans_le_fichier() => Sta.Run(() =>
    {
        using var c = new EditorCase(new[]
        {
            new BlockModel { Type = "table" },
            new BlockModel { Type = "table", Columns = new() { -1 }, Rows = new() { new(), new() { new CellModel { RowSpan = 99, ColSpan = 999999 }, new CellModel() } } },
        });
        Sta.Pump();
        Assert.Equal(3, c.Blocks.Count);
    });

    [Fact]
    public void Tab_passe_de_cellule_en_cellule_puis_sort_du_tableau() => Sta.Run(() =>
    {
        using var c = new EditorCase(new[] { Table("a|b", "c|d") });
        void Tab() => c.Editor.Box.RaiseEvent(new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,
            PresentationSource.FromVisual(c.Editor.Box)!, 0, System.Windows.Input.Key.Tab) { RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyDownEvent });
        c.Editor.GoToLine(1);
        foreach (var line in new[] { 2, 3, 4, 5 })
        {
            Tab();
            Assert.Equal((line, 1), c.Editor.Caret);
        }
        Assert.Null(c.Editor.TableAt(c.Editor.Box.CaretPosition));
        Assert.Equal("a\nb\nc\nd\n", c.Text);
    });
}
