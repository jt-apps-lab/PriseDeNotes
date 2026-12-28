using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace PriseDeNotes.Wpf;

/// <summary>Sélecteur libre : un carré (saturation, luminosité) et une bande de teintes, à la souris.</summary>
public sealed class ColorPicker : StackPanel
{
    private readonly Area _square, _strip;
    private double _h, _s, _v;

    /// <summary>L'utilisateur a changé la couleur à la souris.</summary>
    public event Action? Picked;

    public ColorPicker()
    {
        Orientation = Orientation.Horizontal;
        _square = new Area(168, 120, DrawSquare, (x, y) => (_s, _v) = (x, 1 - y));
        _strip = new Area(18, 120, DrawStrip, (_, y) => _h = Math.Min(359.99, y * 360)) { Margin = new Thickness(8, 0, 0, 0) };
        foreach (var area in new[] { _square, _strip })
        {
            area.Moved += () => { Redraw(); Picked?.Invoke(); };
            Children.Add(area);
        }
    }

    public Color Color
    {
        get => FromHsv(_h, _s, _v);
        set
        {
            var (h, s, v) = ToHsv(value);
            // Un gris n'a pas de teinte : on garde celle affichée.
            if (s > 0) _h = h;
            (_s, _v) = (s, v);
            Redraw();
        }
    }

    private void Redraw() { _square.InvalidateVisual(); _strip.InvalidateVisual(); }

    private void DrawSquare(DrawingContext dc, Rect r)
    {
        dc.DrawRectangle(new SolidColorBrush(FromHsv(_h, 1, 1)), null, r);
        dc.DrawRectangle(new LinearGradientBrush(Colors.White, Color.FromArgb(0, 255, 255, 255), 0), null, r);
        dc.DrawRectangle(new LinearGradientBrush(Color.FromArgb(0, 0, 0, 0), Colors.Black, 90), null, r);
        var at = new Point(r.Width * _s, r.Height * (1 - _v));
        dc.DrawEllipse(null, new Pen(Brushes.Black, 3), at, 5, 5);
        dc.DrawEllipse(null, new Pen(Brushes.White, 1.5), at, 5, 5);
    }

    private void DrawStrip(DrawingContext dc, Rect r)
    {
        var hues = new GradientStopCollection(Enumerable.Range(0, 7).Select(i => new GradientStop(FromHsv(i * 60 % 360, 1, 1), i / 6.0)));
        dc.DrawRectangle(new LinearGradientBrush(hues, 90), null, r);
        double y = r.Height * _h / 360;
        dc.DrawRectangle(null, new Pen(Brushes.Black, 3), new Rect(0, y - 2, r.Width, 4));
        dc.DrawRectangle(null, new Pen(Brushes.White, 1.5), new Rect(0, y - 2, r.Width, 4));
    }

    public static Color FromHsv(double h, double s, double v)
    {
        byte Channel(double n)
        {
            double k = (n + h / 60) % 6;
            return (byte)Math.Round(255 * (v - v * s * Math.Max(0, Math.Min(Math.Min(k, 4 - k), 1))));
        }
        return Color.FromRgb(Channel(5), Channel(3), Channel(1));
    }

    public static (double H, double S, double V) ToHsv(Color c)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), range = max - Math.Min(r, Math.Min(g, b));
        double h = range == 0 ? 0 : max == r ? (g - b) / range : max == g ? 2 + (b - r) / range : 4 + (r - g) / range;
        return ((h * 60 + 360) % 360, max == 0 ? 0 : range / max, max);
    }

    /// <summary>Surface où l'on clique ou glisse ; les positions vont de 0 à 1.</summary>
    private sealed class Area : FrameworkElement
    {
        private readonly Action<DrawingContext, Rect> _draw;
        private readonly Action<double, double> _set;
        public event Action? Moved;

        public Area(double width, double height, Action<DrawingContext, Rect> draw, Action<double, double> set)
        {
            (Width, Height, _draw, _set) = (width, height, draw, set);
            Cursor = Cursors.Cross;
        }

        protected override void OnRender(DrawingContext dc) => _draw(dc, new Rect(0, 0, ActualWidth, ActualHeight));
        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e) { CaptureMouse(); Follow(e); e.Handled = true; }
        protected override void OnMouseMove(MouseEventArgs e) { if (IsMouseCaptured) Follow(e); }
        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) { ReleaseMouseCapture(); e.Handled = true; }

        private void Follow(MouseEventArgs e)
        {
            var at = e.GetPosition(this);
            _set(Math.Clamp(at.X / ActualWidth, 0, 1), Math.Clamp(at.Y / ActualHeight, 0, 1));
            Moved?.Invoke();
        }
    }
}
