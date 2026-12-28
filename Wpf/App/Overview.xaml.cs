using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace PriseDeNotes.Wpf;

/// <summary>Toutes les notes en cartes ; archive et restauration.</summary>
public partial class Overview : Window
{
    public sealed record Card(Note Note, Brush Back, Brush Ink);

    private readonly NoteStore _store;
    private readonly List<Note> _notes;
    public Note? Chosen { get; private set; }
    public List<Note> Restored { get; } = new();

    public Overview(Window owner, NoteStore store, IEnumerable<Note> notes)
    {
        _store = store;
        _notes = notes.ToList();
        InitializeComponent();
        Owner = owner;
        Ui.DarkTitleBar(this);
        Loaded += (_, _) => Filter.Focus();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Close();
            else if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control) { Filter.Focus(); Filter.SelectAll(); }
            else if (e.Key == Key.Enter && Cards.IsKeyboardFocusWithin) Open();
            else return;
            e.Handled = true;
        };
        Fill();
    }

    private void Fill()
    {
        if (Cards is null || _notes is null) return;
        var shown = _notes.Where(n => Filter.Text.Length == 0 || n.Matches(Filter.Text));
        shown = Sort.SelectedIndex switch
        {
            1 => shown.OrderByDescending(n => n.ModifiedAt),
            2 => shown.OrderBy(n => n.Title, StringComparer.CurrentCultureIgnoreCase),
            _ => shown,
        };
        Cards.ItemsSource = shown.Select(n => new Card(n,
            new SolidColorBrush(DocumentCodec.ParseColor(n.BackColor, Color.FromRgb(30, 30, 30))),
            new SolidColorBrush(DocumentCodec.InkFor(n.BackColor)))).ToList();
        Hint.Text = Cards.Items.Count == 0 ? "Aucune note trouvée."
            : $"{Cards.Items.Count} note(s) · double-clic pour ouvrir · Ctrl+clic ou Maj+clic pour en sélectionner plusieurs";
    }

    private List<Note> Selection => Cards.SelectedItems.Cast<Card>().Select(c => c.Note).ToList();
    private void Open() { if (Cards.SelectedItem is Card c) { Chosen = c.Note; Close(); } }

    private void Filter_Changed(object sender, TextChangedEventArgs e) => Fill();
    private void Sort_Changed(object sender, SelectionChangedEventArgs e) => Fill();
    private void Cards_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (Ui.Ancestor<ListBoxItem>(e.OriginalSource) is not null) Open();
    }

    private void Cards_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        int n = Cards.SelectedItems.Count;
        ArchiveSelected.IsEnabled = n > 0;
        ArchiveSelected.Content = n > 0 ? $"Archiver la sélection ({n})" : "Archiver la sélection";
    }

    private void ArchiveSelected_Click(object sender, RoutedEventArgs e) => Archive(Selection);
    private void ArchiveAll_Click(object sender, RoutedEventArgs e) => Archive(_notes);

    private void Archive(List<Note> notes)
    {
        var dialog = new SaveFileDialog { Filter = "Archive|*.zip", FileName = $"notes-{DateTime.Now:yyyy-MM-dd HH'h'mm}.zip" };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            _store.Archive(notes, dialog.FileName);
            Hint.Text = $"{notes.Count} note(s) archivée(s) dans {dialog.FileName}";
        }
        catch (Exception x) when (NoteStore.IsIo(x)) { MessageBox.Show(this, "Archive non créée :\n" + x.Message, Title); }
    }

    private void Restore_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "Archive|*.zip" };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var (notes, skipped) = _store.Restore(dialog.FileName);
            Restored.AddRange(notes);
            _notes.InsertRange(0, notes);
            Fill();
            Hint.Text = $"{notes.Count} note(s) restaurée(s)" + (skipped > 0 ? $", {skipped} illisible(s)" : "");
        }
        catch (Exception x) when (NoteStore.IsIo(x) || x is InvalidDataException)
        {
            MessageBox.Show(this, "Archive illisible :\n" + x.Message, Title);
        }
    }
}
