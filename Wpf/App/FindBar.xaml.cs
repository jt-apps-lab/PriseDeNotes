using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace PriseDeNotes.Wpf;

/// <summary>Rechercher et remplacer dans l'onglet affiché.</summary>
public partial class FindBar : Border
{
    private NoteEditor _editor = null!;
    private List<Match> _found = new();
    private TextMap? _searched;

    public FindBar()
    {
        InitializeComponent();
        Query.TextChanged += (_, _) => Refresh(select: true);
        foreach (var option in new[] { MatchCase, WholeWord, UseRegex }) option.Click += (_, _) => Refresh(select: true);
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Close();
            else if (e.Key == Key.Enter && With.IsKeyboardFocused) Replace();
            else if (e.Key == Key.Enter && Query.IsKeyboardFocused) Step(Keyboard.Modifiers != ModifierKeys.Shift);
            else return;
            e.Handled = true;
        };
    }

    public void Attach(NoteEditor editor) => _editor = editor;
    private SearchOptions Options => new(MatchCase.IsChecked == true, WholeWord.IsChecked == true, UseRegex.IsChecked == true);

    public void Open(bool replace)
    {
        var selected = _editor.Box.Selection.Text;
        if (selected.Length is > 0 and < 200 && !selected.Contains('\n')) Query.Text = selected;
        With.Visibility = ReplaceButtons.Visibility = replace ? Visibility.Visible : Visibility.Collapsed;
        Visibility = Visibility.Visible;
        Refresh(select: false);
        UpdateLayout();
        Query.Focus();
        Query.SelectAll();
    }

    public void Close()
    {
        Visibility = Visibility.Collapsed;
        _editor.ClearMatches();
        _editor.Box.Focus();
    }

    /// <summary>Relance la recherche, par exemple après une frappe ou un changement d'onglet.</summary>
    public void Refresh(bool select)
    {
        if (Visibility != Visibility.Visible) return;
        _searched = _editor.Map;
        try { _found = Search.Find(_searched.Text, Query.Text, Options); }
        catch (Exception e) when (e is ArgumentException or RegexMatchTimeoutException)
        {
            _found = new();
            Show(null);
            Count.Text = e is ArgumentException ? "Expression invalide" : "Trop complexe";
            return;
        }
        int start = _searched.OffsetOf(_editor.Box.Selection.Start);
        var match = Selected() ?? (select ? _found.FirstOrDefault(m => m.Index >= start) ?? _found.FirstOrDefault() : null);
        if (select && match is not null) _editor.Select(match);
        Show(match);
    }

    private Match? Selected()
    {
        int start = _searched!.OffsetOf(_editor.Box.Selection.Start), end = _searched.OffsetOf(_editor.Box.Selection.End);
        return _found.FirstOrDefault(m => m.Index == start && m.Index + m.Length == end);
    }

    private void Show(Match? current)
    {
        _editor.ShowMatches(_found, current);
        Count.Text = Query.Text.Length == 0 ? "" : _found.Count == 0 ? "Aucun résultat"
            : current is null ? $"{_found.Count} résultat{(_found.Count > 1 ? "s" : "")}" : $"{_found.IndexOf(current) + 1} sur {_found.Count}";
    }

    public void Step(bool forward)
    {
        if (Visibility != Visibility.Visible)
        {
            if (Query.Text.Length == 0) { Open(false); return; }
            Visibility = Visibility.Visible;
        }
        Refresh(select: false);
        if (_found.Count == 0) return;
        int start = _searched!.OffsetOf(_editor.Box.Selection.Start), end = _searched.OffsetOf(_editor.Box.Selection.End);
        var next = forward ? _found.FirstOrDefault(m => m.Index >= end) ?? _found[0]
            : _found.LastOrDefault(m => m.Index + m.Length <= start) ?? _found[^1];
        _editor.Select(next);
        Show(next);
    }

    /// <summary>Remplace le résultat sélectionné puis passe au suivant ; sans résultat sélectionné, va au premier.</summary>
    public void Replace()
    {
        Refresh(select: false);
        if (Count.Text.Length > 0 && Selected() is { } match)
        {
            _editor.ReplaceMatches(new[] { match }, m => Search.Replacement(m, With.Text, Options));
            // Reprend après le texte inséré, qui peut lui-même contenir le mot cherché.
            int after = match.Index + Search.Replacement(match, With.Text, Options).Length;
            var map = _editor.Map;
            if (after > 0 && after <= map.Text.Length) _editor.Box.CaretPosition = map.Range(after - 1, 1).End;
        }
        Step(forward: true);
    }

    public void ReplaceAll()
    {
        Refresh(select: false);
        int count = _editor.ReplaceMatches(_found, m => Search.Replacement(m, With.Text, Options));
        Refresh(select: false);
        if (Query.Text.Length > 0) Count.Text = $"{count} remplacé{(count > 1 ? "s" : "")}";
    }

    private void Previous_Click(object sender, RoutedEventArgs e) => Step(false);
    private void Next_Click(object sender, RoutedEventArgs e) => Step(true);
    private void Close_Click(object sender, RoutedEventArgs e) => Close();
    private void Replace_Click(object sender, RoutedEventArgs e) => Replace();
    private void ReplaceAll_Click(object sender, RoutedEventArgs e) => ReplaceAll();
}
