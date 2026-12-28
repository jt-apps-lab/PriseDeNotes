using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace PriseDeNotes;

/// <summary>
/// Visionneuse sombre pour afficher une capture en taille réelle, avec zoom molette,
/// déplacement à la souris, copie et enregistrement.
/// </summary>
internal sealed class ImageViewerForm : Form
{
    private const float MinZoom = 0.25f;
    private const float MaxZoom = 4.0f;

    private readonly Bitmap _image;
    private readonly string _suggestedFileName;
    private readonly ImageCanvas _canvas;
    private readonly Label _lblInfo = new() { AutoSize = true, ForeColor = Theme.TextDim };
    private readonly Label _lblFeedback = new() { AutoSize = true, ForeColor = Theme.Text };
    private readonly System.Windows.Forms.Timer _feedbackTimer = new() { Interval = 2500 };

    private bool _fitMode = true;
    private float _zoom = 1f;
    private PointF _panOffset = PointF.Empty;
    private bool _dragging;
    private Point _dragStart;
    private PointF _dragPanStart;

    private int S(int pixels) => (int)Math.Round(pixels * DeviceDpi / 96f);

    public ImageViewerForm(Bitmap image, string? suggestedFileName = null)
    {
        _image = image;
        _suggestedFileName = string.IsNullOrWhiteSpace(suggestedFileName) ? "capture.png" : suggestedFileName!;

        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(DeviceDpi, DeviceDpi);
        Text = "Aperçu de l'image";
        Font = new Font("Segoe UI", 9.5f);
        BackColor = Theme.Window;
        ForeColor = Theme.Text;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        MinimizeBox = false;
        MinimumSize = new Size(S(420), S(320));

        _canvas = new ImageCanvas
        {
            Dock = DockStyle.Fill,
            BackColor = Theme.Window,
        };
        _canvas.Paint += Canvas_Paint;
        _canvas.MouseWheel += Canvas_MouseWheel;
        _canvas.MouseDown += Canvas_MouseDown;
        _canvas.MouseMove += Canvas_MouseMove;
        _canvas.MouseUp += Canvas_MouseUp;
        _canvas.DoubleClick += (_, _) => ToggleFitAndActual();
        _canvas.Resize += (_, _) => { ClampPan(); _canvas.Invalidate(); UpdateInfo(); };

        var bar = new Panel
        {
            Dock = DockStyle.Bottom,
            Height = S(46),
            BackColor = Theme.Surface,
            Padding = new Padding(S(10), S(7), S(10), S(7)),
        };
        bar.Paint += (_, e) =>
        {
            using var pen = new Pen(Theme.Border);
            e.Graphics.DrawLine(pen, 0, 0, bar.Width, 0);
        };

        var leftFlow = new FlowLayoutPanel
        {
            Dock = DockStyle.Left,
            AutoSize = true,
            WrapContents = false,
            Margin = Padding.Empty,
        };
        var btnFit = MakeButton("Ajuster", (_, _) => SetFitMode());
        var btnActual = MakeButton("100 %", (_, _) => SetZoom(1f));
        _lblInfo.Margin = new Padding(S(10), S(6), 0, 0);
        _lblFeedback.Margin = new Padding(S(14), S(6), 0, 0);
        leftFlow.Controls.AddRange(new Control[] { btnFit, btnActual, _lblInfo, _lblFeedback });

        var rightFlow = new FlowLayoutPanel
        {
            Dock = DockStyle.Right,
            AutoSize = true,
            WrapContents = false,
            Margin = Padding.Empty,
        };
        var btnCopy = MakeButton("Copier", (_, _) => CopyImage());
        var btnSave = MakeButton("Enregistrer sous…", (_, _) => SaveImage());
        var btnClose = MakeButton("Fermer", (_, _) => Close());
        rightFlow.Controls.AddRange(new Control[] { btnCopy, btnSave, btnClose });

        bar.Controls.Add(leftFlow);
        bar.Controls.Add(rightFlow);

        Controls.Add(_canvas);
        Controls.Add(bar);

        _feedbackTimer.Tick += (_, _) => { _feedbackTimer.Stop(); _lblFeedback.Text = ""; };

        var area = Screen.FromPoint(Cursor.Position).WorkingArea;
        int maxW = (int)(area.Width * 0.85);
        int maxH = (int)(area.Height * 0.85);
        int desiredW = Math.Clamp(_image.Width + S(48), MinimumSize.Width, Math.Max(MinimumSize.Width, maxW));
        int desiredH = Math.Clamp(_image.Height + bar.Height + S(64), MinimumSize.Height, Math.Max(MinimumSize.Height, maxH));
        Size = new Size(desiredW, desiredH);

        Shown += (_, _) => { SetFitMode(); _canvas.Focus(); };
    }

    private Button MakeButton(string text, EventHandler onClick)
    {
        var btn = new Button
        {
            Text = text,
            AutoSize = true,
            UseMnemonic = false,
            FlatStyle = FlatStyle.Flat,
            BackColor = Theme.Surface2,
            ForeColor = Theme.Text,
            Padding = new Padding(S(8), S(2), S(8), S(2)),
            Margin = new Padding(0, 0, S(6), 0),
            MinimumSize = new Size(0, S(30)),
            MaximumSize = new Size(0, S(30)),
            Cursor = Cursors.Hand,
            TabStop = false,
        };
        btn.FlatAppearance.BorderColor = Theme.Border;
        btn.FlatAppearance.MouseOverBackColor = Theme.Selection;
        btn.FlatAppearance.MouseDownBackColor = Theme.Accent;
        btn.Click += onClick;
        return btn;
    }

    private float ComputeFitZoom()
    {
        int availW = Math.Max(1, _canvas.ClientSize.Width - S(24));
        int availH = Math.Max(1, _canvas.ClientSize.Height - S(24));
        return Math.Min(1f, Math.Min((float)availW / _image.Width, (float)availH / _image.Height));
    }

    private float EffectiveZoom() => _fitMode ? ComputeFitZoom() : _zoom;

    private void SetFitMode()
    {
        _fitMode = true;
        _zoom = ComputeFitZoom();
        _panOffset = PointF.Empty;
        UpdateInfo();
        UpdateCursor();
        _canvas.Invalidate();
    }

    private void SetZoom(float newZoom, Point? anchor = null)
    {
        float oldZoom = EffectiveZoom();
        float clamped = Math.Clamp(newZoom, MinZoom, MaxZoom);
        _fitMode = false;

        if (anchor is Point pt)
        {
            float cx = _canvas.ClientSize.Width / 2f;
            float cy = _canvas.ClientSize.Height / 2f;
            float relX = (pt.X - cx - _panOffset.X) / Math.Max(0.001f, oldZoom);
            float relY = (pt.Y - cy - _panOffset.Y) / Math.Max(0.001f, oldZoom);
            _panOffset = new PointF(pt.X - cx - relX * clamped, pt.Y - cy - relY * clamped);
        }

        _zoom = clamped;
        ClampPan();
        UpdateInfo();
        UpdateCursor();
        _canvas.Invalidate();
    }

    private void ToggleFitAndActual()
    {
        if (_fitMode) SetZoom(1f);
        else SetFitMode();
    }

    private void ClampPan()
    {
        float z = EffectiveZoom();
        float drawnW = _image.Width * z;
        float drawnH = _image.Height * z;
        float maxPanX = Math.Max(0f, (drawnW - _canvas.ClientSize.Width) / 2f + S(16));
        float maxPanY = Math.Max(0f, (drawnH - _canvas.ClientSize.Height) / 2f + S(16));
        _panOffset = new PointF(
            drawnW <= _canvas.ClientSize.Width ? 0f : Math.Clamp(_panOffset.X, -maxPanX, maxPanX),
            drawnH <= _canvas.ClientSize.Height ? 0f : Math.Clamp(_panOffset.Y, -maxPanY, maxPanY));
    }

    private bool CanPan()
    {
        float z = EffectiveZoom();
        return _image.Width * z > _canvas.ClientSize.Width || _image.Height * z > _canvas.ClientSize.Height;
    }

    private void UpdateCursor()
    {
        if (_dragging) _canvas.Cursor = Cursors.SizeAll;
        else _canvas.Cursor = CanPan() ? Cursors.Hand : Cursors.Default;
    }

    private void UpdateInfo()
    {
        int pct = (int)Math.Round(EffectiveZoom() * 100f);
        _lblInfo.Text = $"{pct} %  ·  {_image.Width} × {_image.Height}";
    }

    private void ShowFeedback(string message)
    {
        _lblFeedback.Text = message;
        _feedbackTimer.Stop();
        _feedbackTimer.Start();
    }

    private void CopyImage()
    {
        try
        {
            Clipboard.SetImage(_image);
            ShowFeedback("Copiée dans le presse-papiers");
        }
        catch (ExternalException)
        {
            ShowFeedback("Presse-papiers indisponible");
        }
    }

    private void SaveImage()
    {
        using var dialog = new SaveFileDialog
        {
            Title = "Enregistrer l'image",
            Filter = "Image PNG (*.png)|*.png",
            DefaultExt = "png",
            FileName = _suggestedFileName,
            AddToRecent = false,
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            NoteImages.SavePngAtomic(_image, dialog.FileName);
            ShowFeedback("Image enregistrée");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, "Impossible d'enregistrer l'image :\n" + e.Message,
                "Enregistrer l'image", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void Canvas_Paint(object? sender, PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Theme.Window);
        float z = EffectiveZoom();
        float drawnW = _image.Width * z;
        float drawnH = _image.Height * z;
        float x = (_canvas.ClientSize.Width - drawnW) / 2f + _panOffset.X;
        float y = (_canvas.ClientSize.Height - drawnH) / 2f + _panOffset.Y;

        g.InterpolationMode = z > 2f ? InterpolationMode.NearestNeighbor : InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.DrawImage(_image, new RectangleF(x, y, drawnW, drawnH));

        using var border = new Pen(Theme.Border);
        g.DrawRectangle(border, x, y, drawnW, drawnH);
    }

    private void Canvas_MouseWheel(object? sender, MouseEventArgs e)
    {
        float factor = e.Delta > 0 ? 1.2f : 1f / 1.2f;
        SetZoom(EffectiveZoom() * factor, e.Location);
    }

    private void Canvas_MouseDown(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left || !CanPan()) return;
        _dragging = true;
        _dragStart = e.Location;
        _dragPanStart = _panOffset;
        _canvas.Capture = true;
        UpdateCursor();
    }

    private void Canvas_MouseMove(object? sender, MouseEventArgs e)
    {
        if (!_dragging) return;
        _panOffset = new PointF(
            _dragPanStart.X + (e.X - _dragStart.X),
            _dragPanStart.Y + (e.Y - _dragStart.Y));
        ClampPan();
        _canvas.Invalidate();
    }

    private void Canvas_MouseUp(object? sender, MouseEventArgs e)
    {
        if (!_dragging) return;
        _dragging = false;
        _canvas.Capture = false;
        UpdateCursor();
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        switch (keyData)
        {
            case Keys.Escape: Close(); return true;
            case Keys.Control | Keys.C: CopyImage(); return true;
            case Keys.Control | Keys.S: SaveImage(); return true;
            case Keys.Control | Keys.D0:
            case Keys.Control | Keys.NumPad0: SetFitMode(); return true;
            default: return base.ProcessCmdKey(ref msg, keyData);
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Theme.ApplyDarkTitleBar(Handle);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _feedbackTimer.Dispose();
            _image.Dispose();
        }
        base.Dispose(disposing);
    }

    private sealed class ImageCanvas : Panel
    {
        public ImageCanvas()
        {
            DoubleBuffered = true;
            ResizeRedraw = true;
            TabStop = true;
        }
    }
}
