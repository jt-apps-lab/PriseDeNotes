using PriseDeNotes.Wpf;

namespace PriseDeNotes.Wpf.Tests;

public class SearchTests
{
    [Theory]
    [InlineData("Été été étés", "été", false, false, false, 3)]
    [InlineData("Été été étés", "été", true, false, false, 2)]
    [InlineData("Été été étés", "été", false, true, false, 2)]
    [InlineData("a.b axb", "a.b", false, false, false, 1)]
    [InlineData("a.b axb", "a.b", false, false, true, 2)]
    [InlineData("un\ndeux", "^d", false, false, true, 1)]
    [InlineData("abc", "x*", false, false, true, 0)]
    [InlineData("abc", "", false, false, false, 0)]
    public void Options(string text, string query, bool c, bool w, bool r, int expected) =>
        Assert.Equal(expected, Search.Find(text, query, new(c, w, r)).Count);

    [Fact]
    public void Expression_invalide() => Assert.ThrowsAny<ArgumentException>(() => Search.Find("a", "(", new(false, false, true)));

    [Fact]
    public void Le_dollar_est_litteral_hors_expression_reguliere()
    {
        var plain = new SearchOptions(false, false, false);
        Assert.Equal("$1", Search.Replacement(Search.Find("ab", "a", plain)[0], "$1", plain));
        var regex = new SearchOptions(false, false, true);
        Assert.Equal("b-a", Search.Replacement(Search.Find("ab", "(a)(b)", regex)[0], "$2-$1", regex));
    }
}
