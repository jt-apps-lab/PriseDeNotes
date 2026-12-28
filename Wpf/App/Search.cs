using System.Text.RegularExpressions;

namespace PriseDeNotes.Wpf;

public readonly record struct SearchOptions(bool MatchCase, bool WholeWord, bool Regex);

/// <summary>Recherche dans le texte brut : indépendante de l'affichage.</summary>
public static class Search
{
    /// <exception cref="ArgumentException">Expression régulière invalide.</exception>
    /// <exception cref="RegexMatchTimeoutException">Expression trop coûteuse.</exception>
    public static List<Match> Find(string text, string query, SearchOptions options)
    {
        if (query.Length == 0) return new();
        var pattern = options.Regex ? query : Regex.Escape(query);
        if (options.WholeWord) pattern = $@"(?<!\w)(?:{pattern})(?!\w)";
        var flags = RegexOptions.Multiline | RegexOptions.CultureInvariant;
        if (!options.MatchCase) flags |= RegexOptions.IgnoreCase;
        return new Regex(pattern, flags, TimeSpan.FromSeconds(2)).Matches(text).Where(m => m.Length > 0).ToList();
    }

    /// <summary>Texte de remplacement : littéral, ou avec $1, \n et \t en mode expression régulière.</summary>
    public static string Replacement(Match match, string replacement, SearchOptions options) =>
        options.Regex ? match.Result(replacement.Replace("\\n", "\n").Replace("\\t", "\t")) : replacement;
}
