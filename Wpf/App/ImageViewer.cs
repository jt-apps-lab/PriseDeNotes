using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace PriseDeNotes.Wpf;

/// <summary>Image en taille réelle : molette pour zoomer, glisser pour déplacer, Échap pour fermer.</summary>
public sealed class ImageViewer : Window
{
    private readonly Image _image;
    private readonly ScrollViewer _scroll;
    private readonly ScaleTransform _scale = new(1, 1);
    private Point _grab;

    public ImageViewer(Window owner, BitmapSource source)
    {
        Owner = owner;
        Title = $"Image — {source.PixelWidth} × {source.PixelHeight}";
        Background = owner.Background;
        Foreground = owner.Foreground;
        FontFamily = owner.FontFamily;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Width = Math.Clamp(source.PixelWidth + 60, 480, SystemParameters.WorkArea.Width * 0.9);
        Height = Math.Clamp(source.PixelHeight + 110, 360, SystemParameters.WorkArea.Height * 0.9);
        Ui.DarkTitleBar(this);

        _image = new Image { Source = source, Width = source.PixelWidth, Height = source.PixelHeight, LayoutTransform = _scale };
        _scroll = new ScrollViewer
        {
            Content = _image, Cursor = Cursors.SizeAll, Focusable = false,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8, 6, 8, 6) };
        void Add(string text, Action action)
        {
            var b = new Button { Content = text };
            b.Click += (_, _) => action();
            bar.Children.Add(b);
        }
        Add("Ajuster", Fit);
        Add("100 %", () => Scale(1));
        Add("Copier", () => Copy(source));
        Add("Enregistrer sous…", () => Save(this, source));
        var dock = new DockPanel();
        DockPanel.SetDock(bar, Dock.Top);
        dock.Children.Add(bar);
        dock.Children.Add(_scroll);
        Content = dock;

        Loaded += (_, _) => { if (_image.Width > _scroll.ActualWidth || _image.Height > _scroll.ActualHeight) Fit(); };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        _scroll.PreviewMouseWheel += (_, e) => { Scale(_scale.ScaleX * (e.Delta > 0 ? 1.15 : 1 / 1.15)); e.Handled = true; };
        _image.MouseLeftButtonDown += (_, e) => { _grab = e.GetPosition(_scroll); _image.CaptureMouse(); };
        _image.MouseLeftButtonUp += (_, _) => _image.ReleaseMouseCapture();
        _image.MouseMove += (_, e) =>
        {
            if (!_image.IsMouseCaptured) return;
            var at = e.GetPosition(_scroll);
            _scroll.ScrollToHorizontalOffset(_scroll.HorizontalOffset - (at.X - _grab.X));
            _scroll.ScrollToVerticalOffset(_scroll.VerticalOffset - (at.Y - _grab.Y));
            _grab = at;
        };
    }

    private void Scale(double value) => _scale.ScaleX = _scale.ScaleY = Math.Clamp(value, 0.05, 10);
    private void Fit() => Scale(Math.Min((_scroll.ActualWidth - 4) / _image.Width, (_scroll.ActualHeight - 4) / _image.Height));

    public static void Copy(BitmapSource image)
    {
        try { Clipboard.SetImage(image); }
        catch (System.Runtime.InteropServices.ExternalException) { MessageBox.Show("Presse-papiers indisponible.", "Prise de notes"); }
    }

    public static void Save(Window owner, BitmapSource image)
    {
        var dialog = new SaveFileDialog { Filter = "Image PNG|*.png", FileName = $"image-{DateTime.Now:yyyy-MM-dd HH'h'mm}.png" };
        if (dialog.ShowDialog(owner) != true) return;
        try
        {
            using var stream = File.Create(dialog.FileName);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));
            encoder.Save(stream);
        }
        catch (Exception e) when (NoteStore.IsIo(e)) { MessageBox.Show(owner, "Image non enregistrée :\n" + e.Message, "Prise de notes"); }
    }
}
