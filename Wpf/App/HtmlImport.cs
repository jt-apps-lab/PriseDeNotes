using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;

namespace PriseDeNotes.Wpf;

/// <summary>
/// Texte copié depuis une page web : titres, gras, italique, souligné, barré, listes et tableaux sont gardés.
/// Comme pour le RTF, les couleurs et les polices de la page ne le sont pas. Rien n'est téléchargé : les images sont ignorées.
/// </summary>
public static class HtmlImport
{
    // Au-delà, l'éditeur deviendrait inutilisable : mieux vaut le texte brut.
    private const int MaxCells = 5000;
    // Bornes contre un HTML démesurément imbriqué : pile d'appels, et profondeur admise par le JSON des notes.
    private const int MaxDepth = 200, MaxLists = 8;

    private sealed class Node
    {
        public string Tag = "";
        public string Text = "";
        public Dictionary<string, string> Attributes = new();
        public List<Node> Children = new();

        public string this[string attribute] => Attributes.GetValueOrDefault(attribute, "");
        public IEnumerable<Node> Descendants() => Children.SelectMany(c => c.Descendants().Prepend(c));
    }

    private sealed record Look(InlineModel Inline, bool Pre = false, string? Align = null, int Lists = 0);

    private static readonly Regex Tags = new(
        @"<!--.*?-->|<[!?][^>]*>|<(?<end>/?)(?<name>[a-zA-Z][^\s/>]*)(?<attributes>(?>(?:""[^""]*""|'[^']*'|[^'"">])*))>",
        RegexOptions.Singleline | RegexOptions.Compiled);
    private static readonly Regex Attribute = new(@"(?<name>[^\s=/>""']+)(?:\s*=\s*(?:""(?<v>[^""]*)""|'(?<v>[^']*)'|(?<v>[^\s>]+)))?",
        RegexOptions.Compiled);
    private static readonly Regex Spaces = new(@"[ \t\r\n\f]+", RegexOptions.Compiled);

    private static HashSet<string> Set(string names) => new(names.Split(' '));
    private static readonly HashSet<string> Void = Set("area base br col embed hr img input link meta source track wbr");
    private static readonly HashSet<string> Raw = Set("script style title textarea noscript template svg");
    private static readonly HashSet<string> BlockTags = Set("address article aside blockquote body caption center dd details dialog div dl dt "
        + "fieldset figcaption figure footer form h1 h2 h3 h4 h5 h6 header hr html li main nav ol p pre section summary table tbody td tfoot th thead tr ul");
    // Les éléments qu'une page sépare du reste par un espace vertical.
    private static readonly HashSet<string> Spaced = Set("blockquote dl h1 h2 h3 h4 h5 h6 hr ol p pre table ul");

    /// <summary>Les blocs du HTML du presse-papiers, ou une liste vide s'il n'y a rien à en tirer.</summary>
    public static List<BlockModel> Parse(string clipboard)
    {
        var root = Tree(Fragment(clipboard));
        if (root.Descendants().Count(n => n.Tag is "td" or "th") > MaxCells) return new();
        var writer = new Writer();
        writer.Children(root, new Look(new InlineModel()));
        var blocks = writer.Finish();
        return blocks.SelectMany(b => b.Paragraphs()).Any(p => p.Inlines is not null) ? blocks : new();
    }

    /// <summary>La partie copiée, sans l'en-tête du format « HTML Format » de Windows.</summary>
    private static string Fragment(string html)
    {
        const string open = "<!--StartFragment-->", close = "<!--EndFragment-->";
        int start = html.IndexOf(open, StringComparison.OrdinalIgnoreCase), end = html.LastIndexOf(close, StringComparison.OrdinalIgnoreCase);
        if (start >= 0) html = end > start ? html[(start + open.Length)..end] : html[(start + open.Length)..];
        else if (html.StartsWith("Version:", StringComparison.OrdinalIgnoreCase)) html = html[Math.Max(0, html.IndexOf('<'))..];
        html = html.TrimEnd('\0');
        // Certaines applications laissent la balise du tableau en dehors de la partie copiée.
        return Regex.IsMatch(html, @"\A\s*<(?:col|colgroup|thead|tbody|tr|td|th)\b", RegexOptions.IgnoreCase) ? "<table>" + html + "</table>" : html;
    }

    // ───────────── HTML → arbre ─────────────

    private static Node Tree(string html)
    {
        var root = new Node();
        var open = new List<Node> { root };
        int at = 0;

        // Ferme l'élément ouvert le plus proche parmi « names », sans sortir de « within ».
        void Close(string[] names, string[] within)
        {
            for (int i = open.Count - 1; i > 0; i--)
            {
                if (names.Contains(open[i].Tag)) { open.RemoveRange(i, open.Count - i); return; }
                if (within.Contains(open[i].Tag)) return;
            }
        }

        void Text(string text)
        {
            if (text.Length > 0) open[^1].Children.Add(new Node { Text = WebUtility.HtmlDecode(text) });
        }

        while (at < html.Length && Tags.Match(html, at) is { Success: true } m)
        {
            Text(html[at..m.Index]);
            at = m.Index + m.Length;
            var name = m.Groups["name"].Value.ToLowerInvariant();
            if (name.Length == 0) continue;
            if (m.Groups["end"].Length > 0)
            {
                Close(new[] { name }, name is "table" ? Array.Empty<string>()
                    : name is "td" or "th" or "tr" or "tbody" or "thead" or "tfoot" ? new[] { "table" } : new[] { "td", "th", "table" });
                continue;
            }
            if (Raw.Contains(name))
            {
                int end = html.IndexOf("</" + name, at, StringComparison.OrdinalIgnoreCase);
                if (end >= 0) at = end;
                continue;
            }
            // Les fermetures que le HTML permet d'omettre.
            if (BlockTags.Contains(name)) Close(new[] { "p" }, new[] { "td", "th", "table", "li", "div", "blockquote" });
            if (name == "li") Close(new[] { "li" }, new[] { "ul", "ol", "td", "th", "table" });
            else if (name is "dt" or "dd") Close(new[] { "dt", "dd" }, new[] { "dl", "td", "th", "table" });
            else if (name is "td" or "th") Close(new[] { "td", "th" }, new[] { "tr", "table" });
            else if (name == "tr") Close(new[] { "tr" }, new[] { "table" });
            else if (name is "tbody" or "thead" or "tfoot") Close(new[] { "tbody", "thead", "tfoot" }, new[] { "table" });

            var node = new Node { Tag = name };
            foreach (Match a in Attribute.Matches(m.Groups["attributes"].Value))
                node.Attributes.TryAdd(a.Groups["name"].Value.ToLowerInvariant(), WebUtility.HtmlDecode(a.Groups["v"].Value));
            open[^1].Children.Add(node);
            if (!Void.Contains(name) && open.Count < MaxDepth) open.Add(node);
        }
        if (at < html.Length) Text(html[at..]);
        return root;
    }

    // ───────────── Styles ─────────────

    private static Dictionary<string, string> Css(Node node)
    {
        var css = new Dictionary<string, string>();
        foreach (var part in node["style"].Split(';'))
            if (part.IndexOf(':') is > 0 and var colon)
                css[part[..colon].Trim().ToLowerInvariant()] = part[(colon + 1)..].Replace("!important", "").Trim().ToLowerInvariant();
        return css;
    }

    private static Look Styled(Node node, Dictionary<string, string> css, Look look)
    {
        var i = look.Inline;
        i = node.Tag switch
        {
            "b" or "strong" or "th" => i with { Bold = true },
            "i" or "em" or "cite" or "var" or "dfn" => i with { Italic = true },
            "u" or "ins" => i with { Underline = true },
            "s" or "strike" or "del" => i with { Strike = true },
            "code" or "pre" or "kbd" or "samp" or "tt" => i with { Font = "Consolas" },
            "h1" => i with { Bold = true, Size = Math.Round(DocumentCodec.DefaultSize * 1.6, 2) },
            "h2" => i with { Bold = true, Size = Math.Round(DocumentCodec.DefaultSize * 1.35, 2) },
            "h3" => i with { Bold = true, Size = Math.Round(DocumentCodec.DefaultSize * 1.2, 2) },
            "h4" or "h5" or "h6" => i with { Bold = true },
            _ => i,
        };
        if (css.TryGetValue("font-weight", out var weight))
            if (int.TryParse(weight, out int w)) i = i with { Bold = w >= 600 };
            else if (weight is "bold" or "bolder") i = i with { Bold = true };
            else if (weight is "normal" or "lighter") i = i with { Bold = false };
        if (css.TryGetValue("font-style", out var slant) && slant is "italic" or "oblique" or "normal") i = i with { Italic = slant != "normal" };
        var line = css.GetValueOrDefault("text-decoration", "") + " " + css.GetValueOrDefault("text-decoration-line", "");
        if (line.Contains("underline")) i = i with { Underline = true };
        if (line.Contains("line-through")) i = i with { Strike = true };

        bool pre = look.Pre || node.Tag == "pre";
        if (css.TryGetValue("white-space", out var space)) pre = space.StartsWith("pre") || space.StartsWith("break-spaces");
        if (css.TryGetValue("white-space-collapse", out var collapse)) pre = collapse.StartsWith("preserve") || collapse == "break-spaces";

        var align = (css.GetValueOrDefault("text-align") ?? (BlockTags.Contains(node.Tag) ? node["align"].ToLowerInvariant() : "")) switch
        {
            "center" or "-webkit-center" => "Center",
            "right" or "end" => "Right",
            "justify" => "Justify",
            "left" or "start" => null,
            _ => node.Tag == "center" ? "Center" : look.Align,
        };
        return look with { Inline = i, Pre = pre, Align = align };
    }

    // ───────────── Arbre → blocs ─────────────

    private sealed class Writer
    {
        private readonly List<BlockModel> _blocks = new();
        private readonly List<InlineModel> _line = new();
        private string? _align;
        private bool _gap, _title;

        public List<BlockModel> Finish() { EndLine(false); return _blocks; }

        public void Children(Node node, Look look) { foreach (var child in node.Children) Write(child, look); }

        private void Add(BlockModel block)
        {
            // Une ligne vide tient lieu d'espace entre deux paragraphes, jamais au début ni à la fin.
            if (_gap && _blocks.Count > 0 && _blocks[^1] is not { Type: "p", Inlines: null }) _blocks.Add(new BlockModel());
            _gap = _title = false;
            _blocks.Add(block);
        }

        private void EndLine(bool evenEmpty)
        {
            if (_line.Count > 0 && _line[^1] is { Font: not "Consolas" } last) _line[^1] = last with { Text = last.Text!.TrimEnd(' ') };
            _line.RemoveAll(i => i.Text!.Length == 0);
            bool blank = _line.All(i => i.Text!.All(c => c is ' ' or '\u00A0'));
            if (!blank || evenEmpty || _line.Count > 0)
                Add(new BlockModel { Align = blank ? null : _align, Inlines = blank ? null : _line.ToList() });
            _line.Clear();
        }

        private void Text(string text, Look look)
        {
            if (look.Pre)
            {
                var lines = text.Replace('\u00A0', ' ').ReplaceLineEndings("\n").Split('\n');
                for (int n = 0; n < lines.Length; n++)
                {
                    if (n > 0) EndLine(true);
                    Append(lines[n], look);
                }
                return;
            }
            text = Spaces.Replace(text, " ");
            if (_line.Count == 0 || _line[^1].Text!.EndsWith(' ')) text = text.TrimStart(' ');
            Append(text, look);
        }

        private void Append(string text, Look look)
        {
            if (text.Length == 0) return;
            if (_line.Count == 0) _align = look.Align;
            if (_line.Count > 0 && _line[^1] with { Text = null } == look.Inline) _line[^1] = _line[^1] with { Text = _line[^1].Text + text };
            else _line.Add(look.Inline with { Text = text });
        }

        private void Write(Node node, Look look)
        {
            if (node.Tag.Length == 0) { Text(node.Text, look); return; }
            var css = Css(node);
            if (css.GetValueOrDefault("display") == "none") return;
            look = Styled(node, css, look);
            switch (node.Tag)
            {
                case "br":
                    if (node["class"] != "Apple-interchange-newline") EndLine(true);
                    return;
                case "input":
                    if (node["type"].Equals("checkbox", StringComparison.OrdinalIgnoreCase))
                        Append(node.Attributes.ContainsKey("checked") ? "☑ " : "☐ ", look);
                    return;
                case "span" when node["class"] == "Apple-converted-space":
                    Text(" ", look);
                    return;
            }
            if (!BlockTags.Contains(node.Tag)) { Children(node, look); return; }

            bool spaced = look.Lists == 0 && Spaced.Contains(node.Tag) && !Tight(css);
            EndLine(false);
            _gap |= spaced && !_title;
            if (node.Tag is "ul" or "ol" && look.Lists < MaxLists) List(node, look);
            else if (node.Tag == "table" && IsData(node)) Table(node, look);
            else Children(node, look);
            EndLine(false);
            // Un titre reste collé à ce qu'il annonce.
            if (node.Tag is ['h', >= '1' and <= '6']) _title = true; else _gap |= spaced;
        }

        private static bool Tight(Dictionary<string, string> css) =>
            (css.GetValueOrDefault("margin-bottom") ?? css.GetValueOrDefault("margin")) is { } margin && Regex.IsMatch(margin, @"\A0(?:px|pt|em|rem)?(?:\s|\z)");

        private static List<BlockModel> Content(Node node, Look look)
        {
            var inner = new Writer();
            inner.Children(node, look);
            return inner.Finish();
        }

        private void List(Node node, Look look)
        {
            look = look with { Lists = look.Lists + 1 };
            var items = new List<List<BlockModel>>();
            foreach (var child in node.Children)
            {
                bool item = child.Tag == "li";
                var holder = new Node { Children = { child } };
                var blocks = item ? Content(child, Styled(child, Css(child), look)) : Content(holder, look);
                if (blocks.Count == 0) continue;
                // Une sous-liste posée directement dans la liste appartient à l'élément qui la précède.
                if (item || items.Count == 0) items.Add(blocks); else items[^1].AddRange(blocks);
            }
            if (items.Count > 0) Add(new BlockModel { Type = node.Tag, Items = items });
        }

        /// <summary>Un tableau d'une seule cellule, ou qui en contient d'autres, ne sert qu'à la disposition de la page.</summary>
        private static bool IsData(Node table)
        {
            if (table["role"] is "presentation" or "none") return false;
            var inside = table.Descendants().ToList();
            return inside.All(n => n.Tag != "table") && inside.Count(n => n.Tag is "td" or "th") > 1;
        }

        private void Table(Node table, Look look)
        {
            var rows = new List<List<CellModel>>();
            void Read(Node parent, Look inherited)
            {
                foreach (var child in parent.Children)
                {
                    var css = Css(child);
                    if (css.GetValueOrDefault("display") == "none") continue;
                    var own = Styled(child, css, inherited);
                    if (child.Tag == "caption") { Children(child, own); EndLine(false); }
                    else if (child.Tag is "td" or "th")
                    {
                        if (parent.Tag != "tr" && (rows.Count == 0 || parent.Children.IndexOf(child) == 0)) rows.Add(new());
                        rows[^1].Add(new CellModel { Blocks = Content(child, own), ColSpan = Span(child["colspan"]), RowSpan = Span(child["rowspan"]) });
                    }
                    else if (child.Tag == "tr")
                    {
                        rows.Add(new());
                        Read(child, own);
                        if (rows[^1].Count == 0) rows.RemoveAt(rows.Count - 1);
                    }
                    else if (child.Tag.Length > 0) Read(child, own);
                }
            }
            Read(table, look);
            if (rows.Count > 0) Add(new BlockModel { Type = "table", Rows = rows });
        }

        private static int Span(string value) =>
            int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) ? Math.Clamp(n, 1, 100) : 1;
    }
}
