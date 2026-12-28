using System.Collections.Concurrent;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace PriseDeNotes;

/// <summary>
/// Miniatures RTF et empreintes de contenu pour les captures collées dans une note.
/// RichEdit conserve exactement les pixels RGB d'un <c>\pngblip</c> mais supprime ses métadonnées :
/// l'identifiant d'image est donc calculé à partir des pixels RGB de la miniature.
/// </summary>
internal static class NoteImages
{
    public const int MaxThumbWidth = 240;
    public const int MaxThumbHeight = 200;

    private static readonly byte[] PngSignature = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
    private static readonly Color ThumbBackground = ColorExt.ToColor(Theme.DefaultNoteBack, Color.FromArgb(30, 30, 30));
    private static readonly Color ThumbBorder = Color.FromArgb(255, 80, 80, 80);
    private static readonly string[] SupportedExtensions = { ".png", ".jpg", ".jpeg", ".bmp", ".gif" };
    private static readonly ConcurrentDictionary<string, string> PngHashToImageId = new(StringComparer.Ordinal);

    /// <summary>Calcule la taille logique affichée (96 DPI) et la taille en pixels HiDPI (jusqu'à 2×) sans agrandir.</summary>
    public static (int displayW, int displayH, int pixelW, int pixelH) ComputeThumbLayout(int origW, int origH)
    {
        if (origW <= 0 || origH <= 0) return (1, 1, 1, 1);

        double scale = Math.Min(1.0, Math.Min((double)MaxThumbWidth / origW, (double)MaxThumbHeight / origH));
        int displayW = Math.Max(1, (int)Math.Round(origW * scale));
        int displayH = Math.Max(1, (int)Math.Round(origH * scale));

        double hiScale = Math.Min(1.0, Math.Min((double)(MaxThumbWidth * 2) / origW, (double)(MaxThumbHeight * 2) / origH));
        int pixelW = Math.Max(1, (int)Math.Round(origW * hiScale));
        int pixelH = Math.Max(1, (int)Math.Round(origH * hiScale));

        return (displayW, displayH, pixelW, pixelH);
    }

    /// <summary>Construit une miniature PNG haute densité et le bloc RTF correspondant, avec son identifiant unique.</summary>
    public static (string imageId, string rtf) CreateThumbnailAndRtf(Image original)
    {
        var (displayW, displayH, pixelW, pixelH) = ComputeThumbLayout(original.Width, original.Height);

        using var thumb = new Bitmap(pixelW, pixelH, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(thumb))
        {
            g.Clear(ThumbBackground);
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.SmoothingMode = SmoothingMode.HighQuality;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.CompositingQuality = CompositingQuality.HighQuality;

            using var attrs = new ImageAttributes();
            attrs.SetWrapMode(WrapMode.TileFlipXY);
            g.DrawImage(original, new Rectangle(0, 0, pixelW, pixelH), 0, 0, original.Width, original.Height, GraphicsUnit.Pixel, attrs);

            int thickness = Math.Max(1, (int)Math.Round((double)pixelW / displayW));
            using var pen = new Pen(ThumbBorder, thickness) { Alignment = PenAlignment.Inset };
            g.DrawRectangle(pen, 0, 0, pixelW - 1, pixelH - 1);
        }

        string imageId = ComputeFingerprint(thumb);

        byte[] pngBytes;
        using (var ms = new MemoryStream())
        {
            thumb.Save(ms, ImageFormat.Png);
            pngBytes = ms.ToArray();
        }

        PngHashToImageId[ComputeSha256Hex(pngBytes)] = imageId;

        int picw = (int)Math.Round(pixelW * 2540.0 / 96.0);
        int pich = (int)Math.Round(pixelH * 2540.0 / 96.0);
        int goalW = displayW * 15;
        int goalH = displayH * 15;

        string hex = Convert.ToHexString(pngBytes).ToLowerInvariant();
        string rtf = @"{\rtf1\ansi{\pict\pngblip\picw" + picw + @"\pich" + pich
            + @"\picwgoal" + goalW + @"\pichgoal" + goalH + " " + hex + "}}";

        return (imageId, rtf);
    }

    /// <summary>Empreinte SHA-256 tronquée (32 car. hexa) sur les dimensions et pixels BGR (indépendante de l'alpha et du stride).</summary>
    public static string ComputeFingerprint(Bitmap bmp)
    {
        if (bmp.PixelFormat == PixelFormat.Format32bppArgb)
            return ComputeFingerprint32(bmp);

        using var clone = new Bitmap(bmp.Width, bmp.Height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(clone))
        {
            g.CompositingMode = CompositingMode.SourceCopy;
            g.DrawImage(bmp, 0, 0, bmp.Width, bmp.Height);
        }
        return ComputeFingerprint32(clone);
    }

    private static string ComputeFingerprint32(Bitmap bmp)
    {
        int width = bmp.Width;
        int height = bmp.Height;
        var rect = new Rectangle(0, 0, width, height);
        BitmapData data = bmp.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            Span<byte> dims = stackalloc byte[8];
            BitConverter.TryWriteBytes(dims[..4], width);
            BitConverter.TryWriteBytes(dims[4..], height);
            hasher.AppendData(dims);

            byte[] rowSrc = new byte[width * 4];
            byte[] rowRgb = new byte[width * 3];
            for (int y = 0; y < height; y++)
            {
                IntPtr rowPtr = IntPtr.Add(data.Scan0, y * data.Stride);
                Marshal.Copy(rowPtr, rowSrc, 0, rowSrc.Length);
                for (int x = 0, s = 0, d = 0; x < width; x++, s += 4, d += 3)
                {
                    rowRgb[d] = rowSrc[s];         // B
                    rowRgb[d + 1] = rowSrc[s + 1]; // G
                    rowRgb[d + 2] = rowSrc[s + 2]; // R
                }
                hasher.AppendData(rowRgb);
            }

            Span<byte> hash = stackalloc byte[32];
            hasher.GetHashAndReset(hash);
            return Convert.ToHexString(hash[..16]).ToLowerInvariant();
        }
        finally
        {
            bmp.UnlockBits(data);
        }
    }

    /// <summary>Vérifie rapidement si un texte RTF contient au moins une image PNG intégrée.</summary>
    public static bool ContainsImages(string? rtf) =>
        !string.IsNullOrEmpty(rtf)
        && rtf.Contains(@"\pict", StringComparison.Ordinal)
        && rtf.Contains(@"\pngblip", StringComparison.Ordinal);

    /// <summary>Extrait les octets du premier <c>\pngblip</c> trouvé dans le RTF.</summary>
    public static byte[]? TryExtractFirstPngBytes(string? rtf)
    {
        var all = ExtractAllPngBytes(rtf, stopAfterFirst: true);
        return all.Count > 0 ? all[0] : null;
    }

    /// <summary>Extrait les octets de tous les <c>\pngblip</c> présents dans le RTF.</summary>
    public static List<byte[]> ExtractAllPngBytes(string? rtf) => ExtractAllPngBytes(rtf, stopAfterFirst: false);

    private static List<byte[]> ExtractAllPngBytes(string? rtf, bool stopAfterFirst)
    {
        var results = new List<byte[]>();
        if (!ContainsImages(rtf)) return results;

        string s = rtf!;
        int pos = 0;
        while (pos < s.Length)
        {
            int pict = s.IndexOf(@"\pict", pos, StringComparison.Ordinal);
            if (pict < 0) break;

            // Vérifie que "\pict" est bien un mot de contrôle complet (pas "\picprop", "\pictw", etc.).
            int after = pict + 5;
            if (after < s.Length && char.IsAsciiLetter(s[after]))
            {
                pos = after;
                continue;
            }

            // Remonte à l'accolade ouvrante du groupe \pict.
            int groupStart = pict - 1;
            while (groupStart >= 0 && char.IsWhiteSpace(s[groupStart])) groupStart--;
            if (groupStart < 0 || s[groupStart] != '{')
            {
                pos = after;
                continue;
            }

            bool isPng = false;
            int depth = 1;
            int i = after;
            var hex = new StringBuilder();

            while (i < s.Length && depth > 0)
            {
                char c = s[i];
                if (c == '{')
                {
                    depth++;
                    i++;
                }
                else if (c == '}')
                {
                    depth--;
                    i++;
                }
                else if (c == '\\')
                {
                    i++;
                    if (i < s.Length && char.IsAsciiLetter(s[i]))
                    {
                        int wordStart = i;
                        while (i < s.Length && char.IsAsciiLetter(s[i])) i++;
                        if (depth == 1 && i - wordStart == 7 && string.Compare(s, wordStart, "pngblip", 0, 7, StringComparison.Ordinal) == 0)
                            isPng = true;

                        // Saute l'argument numérique optionnel et l'espace délimiteur.
                        if (i < s.Length && s[i] == '-') i++;
                        while (i < s.Length && char.IsAsciiDigit(s[i])) i++;
                        if (i < s.Length && s[i] == ' ') i++;
                    }
                    else if (i < s.Length)
                    {
                        i++;
                    }
                }
                else
                {
                    if (depth == 1 && isPng && IsHexDigit(c))
                        hex.Append(c);
                    i++;
                }
            }

            pos = i;
            if (!isPng || hex.Length < 16 || (hex.Length & 1) != 0) continue;

            byte[] bytes = ConvertHexToBytes(hex);
            if (HasPngSignature(bytes))
            {
                results.Add(bytes);
                if (stopAfterFirst) break;
            }
        }

        return results;
    }

    /// <summary>Retourne l'identifiant d'image du premier <c>\pngblip</c> trouvé dans le RTF.</summary>
    public static string? TryExtractImageId(string? rtf)
    {
        var bytes = TryExtractFirstPngBytes(rtf);
        return bytes is null ? null : ImageIdFromPngBytes(bytes);
    }

    /// <summary>Retourne tous les identifiants d'images référencés dans le RTF.</summary>
    public static HashSet<string> ExtractImageIds(string? rtf)
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var bytes in ExtractAllPngBytes(rtf))
        {
            var id = ImageIdFromPngBytes(bytes);
            if (id is not null) ids.Add(id);
        }
        return ids;
    }

    /// <summary>Décode la miniature PNG intégrée au RTF (repli si le fichier original manque).</summary>
    public static Bitmap? TryExtractThumbnailBitmap(string? rtf)
    {
        var bytes = TryExtractFirstPngBytes(rtf);
        if (bytes is null) return null;
        return DecodeBitmapUnlocked(bytes);
    }

    /// <summary>Charge une image depuis le disque sans verrouiller le fichier.</summary>
    public static Bitmap? LoadImageUnlocked(string path)
    {
        try
        {
            byte[] bytes = File.ReadAllBytes(path);
            return DecodeBitmapUnlocked(bytes);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>Enregistre une image au format PNG de façon atomique via un fichier temporaire.</summary>
    public static void SavePngAtomic(Image image, string path)
    {
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        string temp = path + ".tmp";
        using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            image.Save(stream, ImageFormat.Png);
            stream.Flush(flushToDisk: true);
        }

        try
        {
            if (File.Exists(path)) File.Replace(temp, path, null, ignoreMetadataErrors: true);
            else File.Move(temp, path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            File.Move(temp, path, overwrite: true);
        }
    }

    public static bool IsSupportedImageFile(string path)
    {
        string ext = Path.GetExtension(path);
        return SupportedExtensions.Any(e => string.Equals(e, ext, StringComparison.OrdinalIgnoreCase));
    }

    private static string? ImageIdFromPngBytes(byte[] pngBytes)
    {
        string pngHash = ComputeSha256Hex(pngBytes);
        if (PngHashToImageId.TryGetValue(pngHash, out var cached)) return cached;

        using var bmp = DecodeBitmapUnlocked(pngBytes);
        if (bmp is null) return null;

        string id = ComputeFingerprint(bmp);
        PngHashToImageId[pngHash] = id;
        return id;
    }

    private static Bitmap? DecodeBitmapUnlocked(byte[] bytes)
    {
        try
        {
            using var ms = new MemoryStream(bytes);
            using var loaded = new Bitmap(ms);
            return new Bitmap(loaded);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private static string ComputeSha256Hex(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    private static bool HasPngSignature(byte[] bytes)
    {
        if (bytes.Length < PngSignature.Length) return false;
        for (int i = 0; i < PngSignature.Length; i++)
            if (bytes[i] != PngSignature[i]) return false;
        return true;
    }

    private static bool IsHexDigit(char c) =>
        (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');

    private static byte[] ConvertHexToBytes(StringBuilder hex)
    {
        int len = hex.Length / 2;
        byte[] bytes = new byte[len];
        for (int i = 0; i < len; i++)
            bytes[i] = (byte)((HexValue(hex[i * 2]) << 4) | HexValue(hex[i * 2 + 1]));
        return bytes;
    }

    private static int HexValue(char c) => c switch
    {
        >= '0' and <= '9' => c - '0',
        >= 'a' and <= 'f' => c - 'a' + 10,
        >= 'A' and <= 'F' => c - 'A' + 10,
        _ => 0,
    };
}
