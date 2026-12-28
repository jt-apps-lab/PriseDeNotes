using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace PriseDeNotes.Wpf;

internal static class Ui
{
    /// <summary>Barre de titre claire ou sombre selon le thème. Seul appel natif : WPF n'a pas d'équivalent en .NET 8.</summary>
    public static void TitleBar(Window window)
    {
        void Paint()
        {
            var handle = new WindowInteropHelper(window).Handle;
            int dark = Themes.Current.Dark ? 1 : 0;
            if (handle != IntPtr.Zero) _ = DwmSetWindowAttribute(handle, 20, ref dark, sizeof(int));
        }
        window.SourceInitialized += (_, _) => Paint();
        Themes.Changed += Paint;
        window.Closed += (_, _) => Themes.Changed -= Paint;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    public static T? Ancestor<T>(object? from) where T : DependencyObject
    {
        for (var d = from as DependencyObject; d is not null;
             d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            if (d is T found) return found;
        return null;
    }

    /// <summary>Réordonne une liste à la souris : l'élément suit le pointeur pendant le glissement.</summary>
    public static void Reorder<T>(ListBox list, Func<bool> allowed, Action<T, T> moveOver, Action dropped) where T : class
    {
        Point origin = default;
        T? pressed = null;
        list.PreviewMouseLeftButtonDown += (_, e) =>
        {
            origin = e.GetPosition(list);
            pressed = Ancestor<ButtonBase>(e.OriginalSource) is null && Ancestor<TextBox>(e.OriginalSource) is null
                ? Ancestor<ListBoxItem>(e.OriginalSource)?.DataContext as T : null;
        };
        list.PreviewMouseMove += (_, e) =>
        {
            if (pressed is null || e.LeftButton != MouseButtonState.Pressed || !allowed()) return;
            var move = e.GetPosition(list) - origin;
            if (Math.Abs(move.X) < SystemParameters.MinimumHorizontalDragDistance * 2
                && Math.Abs(move.Y) < SystemParameters.MinimumVerticalDragDistance * 2) return;
            var item = pressed;
            pressed = null;
            DragDrop.DoDragDrop(list, new DataObject(typeof(T), item), DragDropEffects.Move);
            dropped();
        };
        list.AllowDrop = true;
        list.DragOver += (_, e) =>
        {
            e.Handled = true;
            if (e.Data.GetData(typeof(T)) is not T item) { e.Effects = DragDropEffects.None; return; }
            e.Effects = DragDropEffects.Move;
            if (Ancestor<ListBoxItem>(e.OriginalSource)?.DataContext is T over && over != item) moveOver(item, over);
        };
    }

    /// <summary>Petite question à une ligne. Null si annulée.</summary>
    public static string? Ask(Window owner, string title, string label, string value = "")
    {
        var box = new TextBox { Text = value, Margin = new Thickness(0, 8, 0, 12) };
        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 80, BorderBrush = (Brush)Application.Current.Resources["Accent"] };
        var cancel = new Button { Content = "Annuler", IsCancel = true, MinWidth = 80 };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        var panel = new StackPanel { Margin = new Thickness(16), Width = 280 };
        panel.Children.Add(new TextBlock { Text = label });
        panel.Children.Add(box);
        panel.Children.Add(buttons);
        var window = new Window
        {
            Title = title, Owner = owner, Content = panel, SizeToContent = SizeToContent.WidthAndHeight, ShowInTaskbar = false,
            ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = owner.Background, Foreground = owner.Foreground, FontFamily = owner.FontFamily, FontSize = owner.FontSize,
        };
        TitleBar(window);
        ok.Click += (_, _) => window.DialogResult = true;
        window.Loaded += (_, _) => { box.Focus(); box.SelectAll(); };
        return window.ShowDialog() == true ? box.Text : null;
    }
}
