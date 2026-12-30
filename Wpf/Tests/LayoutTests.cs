using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using PriseDeNotes.Wpf;

namespace PriseDeNotes.Wpf.Tests;

public class LayoutTests
{
    /// <summary>WPF redessine parfois les numéros, les liens et les résultats avant d'avoir placé le texte.</summary>
    [Fact]
    public void Dessiner_avant_que_le_texte_soit_place() => Sta.Run(() =>
    {
        using var c = new EditorCase("un");
        Sta.Pump();
        var box = c.Editor.Box;
        var errors = new List<string>();
        void Try(string what, Action action)
        {
            box.Document = new FlowDocument(new Paragraph(new Run("deux www.exemple.fr")));
            c.Editor.LinkAtCaret();
            c.Editor.ShowMatches(Search.Find(c.Editor.Map.Text, "deux", new(false, false, false)), null);
            Assert.Throws<InvalidOperationException>(() => box.GetPositionFromPoint(new Point(12, 2), true));
            try { action(); }
            catch (InvalidOperationException) { errors.Add(what); }
            Sta.Pump();
            Assert.NotNull(box.GetPositionFromPoint(new Point(12, 2), true));
        }
        foreach (var layer in c.Editor.Children.OfType<FrameworkElement>().Where(l => l != box))
            Try(layer.GetType().Name, () =>
            {
                var slot = LayoutInformation.GetLayoutSlot(layer);
                layer.InvalidateVisual();
                layer.Measure(slot.Size);
                layer.Arrange(slot);
            });
        Try("souris", () => c.Editor.LinkAt(new Point(20, 10)));
        Assert.Empty(errors);
    });
}
