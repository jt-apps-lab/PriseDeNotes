using System.Drawing.Imaging;

namespace PriseDeNotes.Tests;

public sealed class NoteImagesTests
{
    private static Bitmap MakeBitmap(int width, int height, Color fill)
    {
        var bmp = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.Clear(fill);
        if (width >= 4 && height >= 4)
        {
            using var brush = new SolidBrush(Color.FromArgb(255, Math.Min(255, fill.R + 40), fill.G, Math.Max(0, fill.B - 30)));
            g.FillRectangle(brush, width / 4, height / 4, width / 2, height / 2);
        }
        return bmp;
    }

    [Theory]
    [InlineData(1920, 1080, 240, 135, 480, 270)]
    [InlineData(600, 1200, 100, 200, 200, 400)]
    [InlineData(80, 60, 80, 60, 80, 60)]
    [InlineData(300, 200, 240, 160, 300, 200)]
    public void ComputeThumbLayout_respecte_les_proportions_et_ne_grossit_jamais(
        int origW, int origH, int expDispW, int expDispH, int expPixW, int expPixH)
    {
        var (dispW, dispH, pixW, pixH) = NoteImages.ComputeThumbLayout(origW, origH);

        Assert.Equal(expDispW, dispW);
        Assert.Equal(expDispH, dispH);
        Assert.Equal(expPixW, pixW);
        Assert.Equal(expPixH, pixH);
    }

    [Fact]
    public void CreateThumbnailAndRtf_et_TryExtractImageId_sont_coherents()
    {
        using var original = MakeBitmap(640, 360, Color.DarkSlateBlue);
        var (id, rtf) = NoteImages.CreateThumbnailAndRtf(original);

        Assert.Equal(32, id.Length);
        Assert.True(NoteImages.ContainsImages(rtf));
        Assert.Equal(id, NoteImages.TryExtractImageId(rtf));
    }

    [Fact]
    public void ExtractImageIds_trouve_plusieurs_images_distinctes_dans_un_rtf()
    {
        using var img1 = MakeBitmap(320, 180, Color.Crimson);
        using var img2 = MakeBitmap(320, 180, Color.SeaGreen);
        var (id1, rtf1) = NoteImages.CreateThumbnailAndRtf(img1);
        var (id2, rtf2) = NoteImages.CreateThumbnailAndRtf(img2);

        Assert.NotEqual(id1, id2);

        // Combine les deux blocs \pict dans un même document RTF.
        string body1 = rtf1[(rtf1.IndexOf(@"{\pict", StringComparison.Ordinal))..^1];
        string body2 = rtf2[(rtf2.IndexOf(@"{\pict", StringComparison.Ordinal))..^1];
        string combined = @"{\rtf1\ansi " + body1 + " texte " + body2 + "}";

        var ids = NoteImages.ExtractImageIds(combined);

        Assert.Equal(2, ids.Count);
        Assert.Contains(id1, ids);
        Assert.Contains(id2, ids);
    }
}
