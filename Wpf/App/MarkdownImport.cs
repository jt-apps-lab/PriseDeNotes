using System.Text;
using System.Text.RegularExpressions;

namespace PriseDeNotes.Wpf;

/// <summary>
/// Le bouton « Copier » de beaucoup d'assistants ne donne que du Markdown (« **gras** », « | a | b | »).
/// Il est traduit en HTML, puis suit le même chemin qu'une page web.
/// </summary>
public static class MarkdownImport
{
    private const int MaxDepth = 8;

    private static readonly Regex Rule = new(@"^\s*\|?\s*:?-+:?\s*(\|\s*:?-+:?\s*)*\|?\s*$", RegexOptions.Compiled);
    private static readonly Regex Heading = new(@"^ {0,3}(#{1,6})\s+(.+?)\s*#*\s*$", RegexOptions.Compiled);
    private static readonly Regex Item = new(@"^(\s*)([-*+]|\d{1,9}[.)])\s+(.*)$", RegexOptions.Compiled);
    private static readonly Regex Line = new(@"^ {0,3}([-*_])(\s*\1){2,}\s*$", RegexOptions.Compiled);
    private static readonly Regex Fence = new(@"^\s*(```+|~~~+)", RegexOptions.Compiled);
    private static readonly Regex Bold = new(@"(?<![\w*])\*\*(?=[^\s*])[^\n]*?(?<=[^\s*])\*\*(?![\w*])", RegexOptions.Compiled);
    // Du code ou un fichier de configuration : « # » y est un commentaire, et le texte doit rester tel quel.
    private static readonly Regex Code = new(@"^\s*[\w.-]+:(\s|$)|[;{}]\s*$|^\s*(import|from|def|class|function|using|echo|export|sudo)\s",
        RegexOptions.Compiled | RegexOptions.Multiline);

    /// <summary>Volontairement prudent : une simple liste à tirets ou un « # » isolé reste du texte.</summary>
    public static bool Looks(string text)
    {
        var lines = Lines(text);
        for (int i = 0; i + 1 < lines.Count; i++) if (IsTable(lines, i)) return true;
        if (Bold.IsMatch(text)) return true;
        return lines.Any(l => Heading.Match(l) is { Success: true } h && h.Groups[1].Length > 1) && !Code.IsMatch(text);
    }

    public static List<BlockModel> Parse(string text) => HtmlImport.Parse(ToHtml(text));

    internal static string ToHtml(string text)
    {
        var html = new StringBuilder();
        Blocks(Lines(text.Replace("\uE000", "").Replace("\uE001", "")), html, 0);
        return html.ToString();
    }

    private static List<string> Lines(string text) => text.ReplaceLineEndings("\n").Split('\n').Select(l => l.Replace("\t", "    ")).ToList();

    private static bool IsTable(List<string> lines, int i) =>
        i + 1 < lines.Count && lines[i].Contains('|') && lines[i + 1].Contains('|') && Rule.IsMatch(lines[i + 1])
        && Cells(lines[i]).Count == Cells(lines[i + 1]).Count;

    private static List<string> Cells(string line)
    {
        line = line.Trim();
        if (line.StartsWith('|')) line = line[1..];
        if (line.EndsWith('|') && !line.EndsWith("\\|")) line = line[..^1];
        return Regex.Split(line, @"(?<!\\)\|").Select(c => c.Trim().Replace("\\|", "|")).ToList();
    }

    private static int Indent(string line) => line.Length - line.TrimStart(' ').Length;

    private static void Blocks(List<string> lines, StringBuilder html, int depth)
    {
        var paragraph = new List<string>();
        void End()
        {
            if (paragraph.Count > 0) html.Append("<p>").Append(string.Join("<br>", paragraph.Select(l => Inline(l.Trim())))).Append("</p>");
            paragraph.Clear();
        }

        for (int i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            if (line.Trim().Length == 0) { End(); continue; }
            if (Fence.Match(line) is { Success: true } fence)
            {
                End();
                int start = i + 1, indent = Indent(line);
                for (i++; i < lines.Count && !lines[i].TrimStart().StartsWith(fence.Groups[1].Value); i++) { }
                var code = lines.Skip(start).Take(i - start).Select(l => l[Math.Min(indent, Indent(l))..]);
                html.Append("<pre>").Append(Escape(string.Join("\n", code))).Append("</pre>");
            }
            else if (Heading.Match(line) is { Success: true } h)
            {
                End();
                int level = h.Groups[1].Length;
                html.Append($"<h{level}>").Append(Inline(h.Groups[2].Value)).Append($"</h{level}>");
            }
            else if (IsTable(lines, i))
            {
                End();
                i = Table(lines, i, html);
            }
            else if (Line.IsMatch(line)) { End(); html.Append("<hr>"); }
            else if (depth < MaxDepth && line.TrimStart().StartsWith('>'))
            {
                End();
                var inner = new List<string>();
                for (; i < lines.Count && lines[i].TrimStart().StartsWith('>'); i++) inner.Add(Regex.Replace(lines[i], @"^\s*> ?", ""));
                i--;
                html.Append("<blockquote>");
                Blocks(inner, html, depth + 1);
                html.Append("</blockquote>");
            }
            // Une note numérote toujours à partir de 1 : une liste qui commence plus loin garde ses numéros en texte.
            else if (depth < MaxDepth && Item.Match(line) is { Success: true } item
                     && (!char.IsDigit(item.Groups[2].Value[0]) || item.Groups[2].Value.TrimEnd('.', ')') == "1"))
            {
                End();
                i = Items(lines, i, html, depth);
            }
            else paragraph.Add(line);
        }
        End();
    }

    /// <summary>Écrit le tableau commençant à cette ligne et renvoie le rang de sa dernière ligne.</summary>
    private static int Table(List<string> lines, int i, StringBuilder html)
    {
        var aligns = Cells(lines[i + 1]).Select(c => c.EndsWith(':') ? c.StartsWith(':') ? " align=center" : " align=right" : "").ToList();
        void Row(List<string> cells, string tag)
        {
            html.Append("<tr>");
            for (int c = 0; c < aligns.Count; c++)
                html.Append($"<{tag}{aligns[c]}>").Append(c < cells.Count ? Inline(cells[c]) : "").Append($"</{tag}>");
            html.Append("</tr>");
        }
        html.Append("<table>");
        Row(Cells(lines[i]), "th");
        for (i += 2; i < lines.Count && lines[i].Contains('|'); i++) Row(Cells(lines[i]), "td");
        html.Append("</table>");
        return i - 1;
    }

    /// <summary>Écrit la liste commençant à cette ligne et renvoie le rang de sa dernière ligne.</summary>
    private static int Items(List<string> lines, int i, StringBuilder html, int depth)
    {
        var first = Item.Match(lines[i]);
        int margin = first.Groups[1].Length;
        bool ordered = char.IsDigit(first.Groups[2].Value[0]);
        html.Append(ordered ? "<ol>" : "<ul>");
        while (i < lines.Count && Item.Match(lines[i]) is { Success: true } m && Math.Abs(m.Groups[1].Length - margin) < 2
               && char.IsDigit(m.Groups[2].Value[0]) == ordered && !Line.IsMatch(lines[i]))
        {
            var task = Regex.Match(m.Groups[3].Value, @"^\[([ xX])\]\s+");
            var inner = new List<string> { m.Groups[3].Value[task.Length..] };
            int blank = 0;
            for (i++; i < lines.Count; i++)
            {
                if (lines[i].Trim().Length == 0) { blank++; continue; }
                // Ce qui est décalé appartient à l'élément ; une ligne non décalée le prolonge seulement si elle le suit aussitôt.
                bool inside = Indent(lines[i]) >= margin + 2;
                if (!inside && (blank > 0 || Item.IsMatch(lines[i]) || Heading.IsMatch(lines[i]) || Fence.IsMatch(lines[i])
                                || Line.IsMatch(lines[i]) || IsTable(lines, i) || lines[i].TrimStart().StartsWith('>'))) break;
                inner.AddRange(Enumerable.Repeat("", blank));
                blank = 0;
                inner.Add(inside ? lines[i][Math.Min(Indent(lines[i]), m.Groups[3].Index)..] : lines[i]);
            }
            html.Append("<li>");
            if (task.Success) html.Append(task.Groups[1].Value == " " ? "☐ " : "☑ ").Append(Inline(inner[0])).Append("<div></div>");
            Blocks(task.Success ? inner.Skip(1).ToList() : inner, html, depth + 1);
            html.Append("</li>");
        }
        html.Append(ordered ? "</ol>" : "</ul>");
        // Les lignes vides déjà passées séparent la liste de la suite.
        return i - 1;
    }

    private static string Escape(string text) => text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");

    private static string Inline(string text)
    {
        // Le code et les caractères échappés sont mis de côté : rien n'y est de la mise en forme.
        var kept = new List<string>();
        string Keep(string html) { kept.Add(html); return $"\uE000{kept.Count - 1}\uE001"; }
        text = Regex.Replace(text, @"(?<!`)(`+)(?!`)(.+?)(?<!`)\1(?!`)", m => Keep("<code>" + Escape(m.Groups[2].Value.Trim()) + "</code>"));
        text = Regex.Replace(text, @"\\([\\`*_{}\[\]()#+\-.!|~<>])", m => Keep(Escape(m.Groups[1].Value)));
        text = Regex.Replace(text, @"<br\s*/?>", _ => Keep("<br>"), RegexOptions.IgnoreCase);
        // Une note n'a pas de lien caché derrière un texte : l'adresse reste visible, donc cliquable.
        text = Regex.Replace(text, @"!?\[([^\[\]]*)\]\(<?([^\s()<>]+)>?(?:\s+""[^""]*"")?\)", m =>
            m.Groups[1].Value.Length == 0 || m.Groups[1].Value == m.Groups[2].Value ? Keep(Escape(m.Groups[2].Value))
                : m.Groups[1].Value + " (" + Keep(Escape(m.Groups[2].Value)) + ")");
        text = Regex.Replace(text, @"(?:https?://|www\.)[^\s*<>\uE000]+", m => Keep(Escape(m.Value)));
        text = Escape(text);
        text = Regex.Replace(text, @"\*\*\*(?=\S)(.+?)(?<=\S)\*\*\*", "<b><i>$1</i></b>");
        text = Regex.Replace(text, @"\*\*(?=\S)(.+?)(?<=\S)\*\*", "<b>$1</b>");
        text = Regex.Replace(text, @"(?<!\w)__(?=\S)(.+?)(?<=\S)__(?!\w)", "<b>$1</b>");
        text = Regex.Replace(text, @"(?<![\w*])\*(?=[^\s*])([^*]+?)(?<=\S)\*(?![\w*])", "<i>$1</i>");
        text = Regex.Replace(text, @"(?<![\w_])_(?=[^\s_])([^_]+?)(?<=\S)_(?![\w_])", "<i>$1</i>");
        text = Regex.Replace(text, @"~~(?=\S)(.+?)(?<=\S)~~", "<s>$1</s>");
        // À rebours : un morceau gardé peut en contenir un plus ancien.
        for (int i = kept.Count - 1; i >= 0; i--) text = text.Replace($"\uE000{i}\uE001", kept[i]);
        return text;
    }
}
