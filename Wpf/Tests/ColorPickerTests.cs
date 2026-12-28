using System.Windows.Controls;
using System.Windows.Media;
using PriseDeNotes.Wpf;

namespace PriseDeNotes.Wpf.Tests;

public class ColorPickerTests
{
    [Theory]
    [InlineData("#FF0000")]
    [InlineData("#00FF00")]
    [InlineData("#0000FF")]
    [InlineData("#301E26")]
    [InlineData("#FFC93C")]
    [InlineData("#808080")]
    [InlineData("#000000")]
    [InlineData("#FFFFFF")]
    public void Une_couleur_traverse_le_selecteur_sans_changer(string hex) => Sta.Run(() =>
        Assert.Equal(hex, DocumentCodec.Hex(new ColorPicker { Color = DocumentCodec.ParseColor(hex, Colors.Gray) }.Color)));

    private static void WithPopup(Settings settings, string? current, Action<ColorPopup, List<string?>> test) => Sta.Run(() =>
    {
        Themes.Apply("Encre");
        var under = new Button();
        var window = new System.Windows.Window { Content = under, Width = 300, Height = 200, ShowActivated = false };
        window.Show();
        var picked = new List<string?>();
        var popup = new ColorPopup(under, Palette.Paper(), settings, current, picked.Add) { IsOpen = true };
        Sta.Pump();
        try { test(popup, picked); }
        finally { popup.IsOpen = false; window.Close(); Themes.Apply("Graphite"); }
    });

    private static void Click(Button b) => b.RaiseEvent(new System.Windows.RoutedEventArgs(Button.ClickEvent));

    [Fact]
    public void Une_case_se_regle_en_direct_et_ne_vaut_qu_une_fois_appliquee()
    {
        var settings = new Settings();
        WithPopup(settings, null, (popup, picked) =>
        {
            Assert.False(popup.Editing);
            Assert.Equal(12, Enumerable.Range(0, Themes.Papers.Length).Select(popup.FaceOf).Distinct().Count());
            var (first, second) = (popup.FaceOf(0), popup.FaceOf(1));
            popup.Select(1);
            Assert.True(popup.Editing);
            Assert.Equal(DocumentCodec.Hex(second), popup.Code.Text);
            popup.Code.Text = "#12";
            Assert.False(popup.Apply.IsEnabled);
            popup.Code.Text = "12ab9f";
            Assert.Equal("#12AB9F", DocumentCodec.Hex(popup.FaceOf(1)));
            Assert.Equal(first, popup.FaceOf(0));
            Assert.Empty(settings.Presets);
            // Passer à une autre case sans appliquer abandonne l'essai.
            popup.Select(0);
            Assert.Equal(second, popup.FaceOf(1));
            popup.Select(1);
            popup.Code.Text = "#12AB9F";
            if (Environment.GetEnvironmentVariable("SHOTS") is { } folder) Shoot(popup, folder);
            Click(popup.Apply);
            Assert.Equal(new[] { "#12AB9F" }, picked);
            Assert.False(popup.IsOpen);
        });
        Assert.Equal("#12AB9F", settings.Presets["fond-sombre"]["orange"]);

        // Réouverture : le préréglage est retenu, « Rétablir » puis « Appliquer » rend la case au thème.
        WithPopup(settings, "#12AB9F", (popup, picked) =>
        {
            Assert.Equal("#12AB9F", DocumentCodec.Hex(popup.FaceOf(1)));
            popup.Select(1);
            Click(popup.Reset);
            Click(popup.Apply);
            Assert.Equal(new[] { "orange" }, picked);
        });
        Assert.Empty(settings.Presets["fond-sombre"]);
    }

    [Fact]
    public void Les_prereglages_survivent_a_l_enregistrement()
    {
        using var t = new TempStore();
        t.Store.SaveSettings(new Settings { Presets = { ["surlignage"] = new() { ["#FFF475"] = "#ABCDEF" } } });
        Assert.Equal("#ABCDEF", t.Store.LoadSettings().Presets["surlignage"]["#FFF475"]);
    }

    private static void Shoot(ColorPopup popup, string folder)
    {
        Sta.Pump();
        var v = (System.Windows.FrameworkElement)popup.Child;
        var b = new System.Windows.Media.Imaging.RenderTargetBitmap((int)v.ActualWidth * 2, (int)v.ActualHeight * 2, 192, 192, PixelFormats.Pbgra32);
        b.Render(v);
        var e = new System.Windows.Media.Imaging.PngBitmapEncoder();
        e.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(b));
        using var s = File.Create(Path.Combine(folder, "couleur.png"));
        e.Save(s);
    }
}
