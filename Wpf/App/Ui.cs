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
    /// <summary>Barre de titre sombre. Seul appel natif de l'application : WPF n'a pas d'équivalent en .NET 8.</summary>
    public static void DarkTitleBar(Window window) => window.SourceInitialized += (_, _) =>
    {
        int on = 1;
        _ = DwmSetWindowAttribute(new WindowInteropHelper(window).Handle, 20, ref on, sizeof(int));
    };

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

    private static readonly string[] Inks =
    {
        "#E2E2E2", "#A0A0A0", "#1A1A1A", "#F28B82", "#FBBC04", "#FFF475", "#CCFF90",
        "#81C995", "#A7FFEB", "#78D9EC", "#8AB4F8", "#C58AF9", "#FF8BCB", "#D7AEFB",
    };
    private static readonly string[] Backs =
    {
        "#1E1E1E", "#2B2B2B", "#3B2323", "#3B3320", "#26361F", "#1F3636", "#1F2D3D",
        "#2F2540", "#3A2233", "#FFFFFF", "#FFF9DB", "#E8F5E9", "#E3F2FD", "#FCE4EC",
    };

    /// <summary>Palette de couleurs sous un bouton. <paramref name="pick"/> reçoit null pour « couleur par défaut ».</summary>
    public static void PickColor(UIElement under, bool background, Action<Color?> pick)
    {
        var popup = new Popup { PlacementTarget = under, StaysOpen = false, AllowsTransparency = true };
        void Choose(Color? c) { popup.IsOpen = false; pick(c); }
        var grid = new UniformGrid { Columns = 7 };
        foreach (var hex in background ? Backs : Inks)
        {
            var color = DocumentCodec.ParseColor(hex, Colors.Gray);
            var swatch = new Button
            {
                Background = new SolidColorBrush(color), Width = 28, Height = 28, Margin = new Thickness(2), ToolTip = hex,
                BorderBrush = (Brush)Application.Current.Resources["Line"],
            };
            System.Windows.Automation.AutomationProperties.SetName(swatch, "Couleur " + hex);
            swatch.Click += (_, _) => Choose(color);
            grid.Children.Add(swatch);
        }
        var none = new Button { Content = "Par défaut" };
        none.Click += (_, _) => Choose(null);
        var custom = new TextBox { Tag = "#RRVVBB", Width = 100, Margin = new Thickness(6, 0, 0, 0) };
        custom.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            var hex = custom.Text.Trim().TrimStart('#');
            if (hex.Length == 6 && hex.All(Uri.IsHexDigit)) Choose(DocumentCodec.ParseColor("#" + hex, Colors.Gray));
        };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2, 6, 2, 2) };
        row.Children.Add(none);
        row.Children.Add(custom);
        var panel = new StackPanel();
        panel.Children.Add(grid);
        panel.Children.Add(row);
        popup.Child = new Border
        {
            Background = (Brush)Application.Current.Resources["Surface2"], BorderBrush = (Brush)Application.Current.Resources["Line"],
            BorderThickness = new Thickness(1), Padding = new Thickness(6), Child = panel,
        };
        popup.IsOpen = true;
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
        DarkTitleBar(window);
        ok.Click += (_, _) => window.DialogResult = true;
        window.Loaded += (_, _) => { box.Focus(); box.SelectAll(); };
        return window.ShowDialog() == true ? box.Text : null;
    }
}
