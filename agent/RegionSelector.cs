using System.Drawing.Drawing2D;

namespace TranslatorAgent;

/// <summary>
/// Full-screen "snipping" form over one monitor: shows a frozen, dimmed screenshot and lets the user drag a
/// rectangle. Result is in screen coordinates (physical pixels).
/// </summary>
internal sealed class RegionSelector : Form
{
    private readonly Bitmap _shot;
    private readonly Rectangle _monitor;
    private readonly string _hint;
    private Point _start;
    private Rectangle _sel;
    private bool _dragging;

    public Rectangle? Result { get; private set; }

    private RegionSelector(Rectangle monitor, Bitmap shot, string hint)
    {
        _monitor = monitor;
        _shot = shot;
        _hint = hint;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        Bounds = monitor;
        Cursor = Cursors.Cross;
        DoubleBuffered = true;
        KeyPreview = true;
        BackColor = Color.Black;
    }

    /// <summary>Shows the selector on the monitor that holds <paramref name="window"/>. Returns null if cancelled.</summary>
    public static Rectangle? Pick(IntPtr window, string hint)
    {
        var monitor = Screen.FromHandle(window).Bounds;
        using var shot = new Bitmap(monitor.Width, monitor.Height);
        using (var g = Graphics.FromImage(shot))
            g.CopyFromScreen(monitor.Location, Point.Empty, monitor.Size);
        using var form = new RegionSelector(monitor, shot, hint);
        form.Shown += (_, _) =>
        {
            form.Bounds = monitor; // undo any DPI rescale applied while the window was created
            form.Activate();
            Native.SetForegroundWindow(form.Handle);
        };
        form.ShowDialog();
        return form.Result;
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= Native.WS_EX_TOOLWINDOW;
            return cp;
        }
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        e.Cancel = true; // keep covering the monitor 1:1
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Escape) Close();
        base.OnKeyDown(e);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Right)
        {
            Close();
            return;
        }
        if (e.Button != MouseButtons.Left) return;
        _dragging = true;
        _start = e.Location;
        _sel = new Rectangle(e.Location, Size.Empty);
        Invalidate();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (!_dragging) return;
        var x = Math.Clamp(e.X, 0, ClientSize.Width);
        var y = Math.Clamp(e.Y, 0, ClientSize.Height);
        _sel = Rectangle.FromLTRB(Math.Min(_start.X, x), Math.Min(_start.Y, y),
                                  Math.Max(_start.X, x), Math.Max(_start.Y, y));
        Invalidate();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (!_dragging || e.Button != MouseButtons.Left) return;
        _dragging = false;
        if (_sel.Width >= 40 && _sel.Height >= 16)
        {
            Result = new Rectangle(_sel.X + _monitor.X, _sel.Y + _monitor.Y, _sel.Width, _sel.Height);
            Close();
        }
        else
        {
            _sel = Rectangle.Empty; // too small: treat as a stray click
            Invalidate();
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.DrawImageUnscaled(_shot, 0, 0);
        using (var dim = new SolidBrush(Color.FromArgb(140, 0, 0, 0)))
        using (var region = new Region(ClientRectangle))
        {
            if (_sel.Width > 0 && _sel.Height > 0) region.Exclude(_sel);
            g.FillRegion(dim, region);
        }
        if (_sel.Width > 0 && _sel.Height > 0)
        {
            using var pen = new Pen(Color.FromArgb(56, 189, 248), 2) { DashStyle = DashStyle.Solid };
            g.DrawRectangle(pen, _sel);
            DrawTag(g, $"{_sel.Width} × {_sel.Height}", new Point(_sel.X, Math.Max(0, _sel.Y - 26)));
        }
        DrawTag(g, _hint, new Point(24, 24));
    }

    private void DrawTag(Graphics g, string text, Point at)
    {
        using var font = new Font("Microsoft YaHei UI", 11f);
        var size = TextRenderer.MeasureText(text, font);
        var rect = new Rectangle(at, new Size(size.Width + 12, size.Height + 6));
        using var bg = new SolidBrush(Color.FromArgb(220, 20, 24, 32));
        g.FillRectangle(bg, rect);
        TextRenderer.DrawText(g, text, font, new Point(at.X + 6, at.Y + 3), Color.White);
    }
}
