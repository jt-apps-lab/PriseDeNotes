using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using PriseDeNotes.Wpf;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace PriseDeNotes.Wpf.Tests;

/// <summary>Un seul fil d'interface pour tous les tests : WPF n'accepte qu'une Application par processus.</summary>
internal static class Sta
{
    private static readonly Dispatcher Ui = Start();

    private static Dispatcher Start()
    {
        var ready = new TaskCompletionSource<Dispatcher>();
        var thread = new Thread(() =>
        {
            // Surtout pas « new App() » : WPF lancerait son démarrage, donc la vraie fenêtre sur les vraies notes.
            var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
            app.Resources.MergedDictionaries.Add(new System.Windows.ResourceDictionary
                { Source = new Uri("/PriseDeNotes.Wpf;component/Theme.xaml", UriKind.Relative) });
            Themes.Apply("Graphite");
            ready.SetResult(Dispatcher.CurrentDispatcher);
            Dispatcher.Run();
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return ready.Task.Result;
    }

    public static void Run(Action test) => Ui.Invoke(test);

    /// <summary>Laisse passer la mise en page et les messages en attente.</summary>
    public static void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
}

internal sealed class TempStore : IDisposable
{
    public string Root { get; } = Path.Combine(Path.GetTempPath(), "PdnWpf-" + Guid.NewGuid().ToString("N"));
    public NoteStore Store { get; }
    public TempStore() => Store = new NoteStore(Root, recycle: false);
    public void Dispose() { try { Directory.Delete(Root, true); } catch (IOException) { } }

    public static BitmapSource Picture(int w = 40, int h = 30, byte shade = 200)
    {
        var pixels = Enumerable.Repeat(shade, w * h * 4).ToArray();
        return BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr32, null, pixels, w * 4);
    }
}

/// <summary>Éditeur chargé avec des lignes de texte, dans une vraie fenêtre : RichTextBox n'a d'historique qu'affiché.</summary>
internal sealed class EditorCase : IDisposable
{
    public TempStore Temp { get; } = new();
    public Note Note { get; } = Note.Create();
    public NoteEditor Editor { get; } = new();

    private readonly System.Windows.Window _window;

    public EditorCase(params string[] lines) : this(lines.Select(l => Line(new InlineModel { Text = l })).ToArray()) { }
    public EditorCase(BlockModel[] blocks)
    {
        Note.Tabs[0].Blocks = blocks.ToList();
        _window = new System.Windows.Window { Content = Editor, Width = 500, Height = 300, ShowActivated = false, ShowInTaskbar = false };
        _window.Show();
        Editor.Load(Temp.Store, Note, Note.Tabs[0]);
    }

    public static BlockModel Line(params InlineModel[] inlines) => new() { Inlines = inlines.ToList() };
    public string Text => new TextMap(Editor.Box.Document).Text;
    public List<BlockModel> Blocks { get { Editor.StoreTo(Note.Tabs[0]); return Note.Tabs[0].Blocks; } }
    public void Select(int start, int length)
    {
        var r = Editor.Map.Range(start, length);
        Editor.Box.Selection.Select(r.Start, r.End);
    }
    public void Dispose() { Sta.Pump(); _window.Close(); Temp.Dispose(); }
}
