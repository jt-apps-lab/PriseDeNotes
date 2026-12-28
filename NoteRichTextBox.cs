using System.Runtime.InteropServices;

namespace PriseDeNotes;

/// <summary>
/// RichTextBox enrichi pour détecter les clics gauche/droit sur les miniatures intégrées
/// (sans poignées de redimensionnement) et intercepter le collage d'images.
/// </summary>
internal sealed class NoteRichTextBox : RichTextBox
{
    private const uint WmSetRedraw = 0x000B;
    private const int WmSetCursor = 0x0020;
    private const int WmContextMenu = 0x007B;
    private const int WmMouseMove = 0x0200;
    private const int WmLButtonDown = 0x0201;
    private const int WmLButtonUp = 0x0202;
    private const int WmLButtonDblClk = 0x0203;
    private const int WmRButtonDown = 0x0204;
    private const int WmRButtonUp = 0x0205;
    private const int WmPaste = 0x0302;
    private const int HtClient = 1;

    private RichEditLineMetrics? _metrics;

    private int _pressedImageIndex = -1;
    private Point _pressedPoint;
    private int _rightImageIndex = -1;
    private bool _suppressNextContextMenu;

    public event Action<int>? ImageLeftClicked;
    public event Action<int, Point>? ImageRightClicked;

    /// <summary>Appelé sur WM_PASTE : retourne true si le collage a été traité (image).</summary>
    public Func<bool>? PasteRequested { get; set; }

    /// <summary>Vrai pendant une lecture interne du RTF d'un caractère unique (évite de réagir à SelectionChanged).</summary>
    public bool IsInspectingSelection { get; private set; }

    /// <summary>Index de l'image sous <paramref name="clientPoint"/>, ou -1 si aucune.</summary>
    public int HitTestImage(Point clientPoint)
    {
        if (!IsHandleCreated || TextLength == 0) return -1;

        int idx = GetCharIndexFromPosition(clientPoint);
        int length = TextLength;

        // Sur la moitié droite d'une image, GetCharIndexFromPosition renvoie souvent le caractère suivant.
        int[] candidates = { idx, idx - 1, idx + 1 };
        foreach (int candidate in candidates)
        {
            if (candidate < 0 || candidate >= length) continue;
            if (TryGetObjectBounds(candidate, out var bounds) && bounds.Contains(clientPoint))
                return candidate;
        }
        return -1;
    }

    /// <summary>Retourne le rectangle client de l'objet incorporé à <paramref name="charIndex"/>, si c'en est un.</summary>
    public bool TryGetObjectBounds(int charIndex, out Rectangle bounds)
    {
        bounds = Rectangle.Empty;
        if (!IsHandleCreated || charIndex < 0 || charIndex >= TextLength) return false;
        _metrics ??= RichEditLineMetrics.Create(Handle);
        return _metrics?.TryGetObjectBounds(charIndex, out bounds) == true;
    }

    /// <summary>Lit le RTF d'un seul caractère sans perturber la sélection ni l'affichage.</summary>
    public string GetSingleCharRtf(int charIndex)
    {
        if (!IsHandleCreated || charIndex < 0 || charIndex >= TextLength) return "";

        int savedStart = SelectionStart;
        int savedLength = SelectionLength;
        IsInspectingSelection = true;
        SendMessage(Handle, WmSetRedraw, 0, 0);
        try
        {
            Select(charIndex, 1);
            return SelectedRtf ?? "";
        }
        finally
        {
            Select(savedStart, savedLength);
            SendMessage(Handle, WmSetRedraw, 1, 0);
            IsInspectingSelection = false;
        }
    }

    public void DeleteCharAt(int charIndex)
    {
        if (charIndex < 0 || charIndex >= TextLength) return;
        Select(charIndex, 1);
        SelectedText = "";
    }

    protected override void WndProc(ref Message m)
    {
        switch (m.Msg)
        {
            case WmSetCursor:
                if ((m.LParam.ToInt64() & 0xFFFF) == HtClient && HitTestImage(PointToClient(Cursor.Position)) >= 0)
                {
                    Cursor.Current = Cursors.Hand;
                    m.Result = (IntPtr)1;
                    return;
                }
                break;

            case WmLButtonDown:
            {
                var pt = PointFromLParam(m.LParam);
                int idx = HitTestImage(pt);
                if (idx >= 0)
                {
                    if (!Focused) Focus();
                    _pressedImageIndex = idx;
                    _pressedPoint = pt;
                    Capture = true;
                    return;
                }
                _pressedImageIndex = -1;
                break;
            }

            case WmMouseMove:
                if (_pressedImageIndex >= 0)
                {
                    var pt = PointFromLParam(m.LParam);
                    int dx = SystemInformation.DragSize.Width / 2;
                    int dy = SystemInformation.DragSize.Height / 2;
                    if (Math.Abs(pt.X - _pressedPoint.X) > dx || Math.Abs(pt.Y - _pressedPoint.Y) > dy)
                    {
                        _pressedImageIndex = -1;
                        Capture = false;
                    }
                    return;
                }
                break;

            case WmLButtonUp:
                if (_pressedImageIndex >= 0)
                {
                    var pt = PointFromLParam(m.LParam);
                    int idx = _pressedImageIndex;
                    _pressedImageIndex = -1;
                    Capture = false;
                    if (HitTestImage(pt) == idx)
                        ImageLeftClicked?.Invoke(idx);
                    return;
                }
                break;

            case WmLButtonDblClk:
                if (HitTestImage(PointFromLParam(m.LParam)) >= 0)
                    return;
                break;

            case WmRButtonDown:
            {
                var pt = PointFromLParam(m.LParam);
                int idx = HitTestImage(pt);
                if (idx >= 0)
                {
                    _rightImageIndex = idx;
                    _suppressNextContextMenu = true;
                    if (!Focused) Focus();
                    return;
                }
                _rightImageIndex = -1;
                _suppressNextContextMenu = false;
                break;
            }

            case WmRButtonUp:
                if (_rightImageIndex >= 0)
                {
                    var pt = PointFromLParam(m.LParam);
                    int idx = _rightImageIndex;
                    _rightImageIndex = -1;
                    if (HitTestImage(pt) == idx)
                        ImageRightClicked?.Invoke(idx, PointToScreen(pt));
                    return;
                }
                break;

            case WmContextMenu:
                if (_suppressNextContextMenu)
                {
                    _suppressNextContextMenu = false;
                    return;
                }
                if (m.LParam != (IntPtr)(-1))
                {
                    var screenPt = PointFromLParam(m.LParam);
                    int idx = HitTestImage(PointToClient(screenPt));
                    if (idx >= 0)
                    {
                        ImageRightClicked?.Invoke(idx, screenPt);
                        return;
                    }
                }
                break;

            case WmPaste:
                if (PasteRequested?.Invoke() == true)
                    return;
                break;
        }

        base.WndProc(ref m);
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        _metrics?.Dispose();
        _metrics = null;
        base.OnHandleDestroyed(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _metrics?.Dispose();
            _metrics = null;
        }
        base.Dispose(disposing);
    }

    private static Point PointFromLParam(IntPtr lParam)
    {
        long v = lParam.ToInt64();
        return new Point((short)(v & 0xFFFF), (short)((v >> 16) & 0xFFFF));
    }

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern nint SendMessage(nint window, uint message, nint wParam, nint lParam);
}
