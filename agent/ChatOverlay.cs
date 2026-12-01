using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;

namespace TranslatorAgent;

/// <summary>
/// Click-through, always-on-top layered window next to the chat region that shows translated chat lines.
/// Drawn with UpdateLayeredWindow (per-pixel alpha). It never overlaps the region, otherwise OCR would read it.
/// All members must be called on the UI thread.
/// </summary>
internal sealed class ChatOverlay : Form
{
    private sealed record Entry(DateTime Time, string Original, string Text);

    private static readonly TimeSpan DimAfter = TimeSpan.FromSeconds(60);
    private const int MaxDisplayChars = 240;

    private readonly AgentHost _host;
    private readonly List<Entry> _entries = new();
    private readonly System.Windows.Forms.Timer _tick = new() { Interval = 1000 };
    private Rectangle _anchor;            // chat region in screen coordinates
    private bool _hostVisible;            // the game is in front
    private string? _status;
    private bool _statusIsError;
    private DateTime _statusUntil;
    private int _tickCount;

    public ChatOverlay(AgentHost host)
    {
        _host = host;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        Text = "TranslatorAgent 聊天翻译";
        _tick.Tick += (_, _) => OnTick();
        _tick.Start();
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.Style = Native.WS_POPUP;
            cp.ExStyle |= Native.WS_EX_LAYERED | Native.WS_EX_TRANSPARENT | Native.WS_EX_NOACTIVATE |
                          Native.WS_EX_TOOLWINDOW | Native.WS_EX_TOPMOST;
            return cp;
        }
    }

    // Never take focus, even if something tries to activate us.
    protected override void WndProc(ref Message m)
    {
        const int WM_MOUSEACTIVATE = 0x21, MA_NOACTIVATE = 3;
        if (m.Msg == WM_MOUSEACTIVATE)
        {
            m.Result = MA_NOACTIVATE;
            return;
        }
        base.WndProc(ref m);
    }

    public void SetAnchor(Rectangle region, bool gameInFront)
    {
        var changed = region != _anchor || gameInFront != _hostVisible;
        _anchor = region;
        _hostVisible = gameInFront;
        if (changed) Redraw();
    }

    public void HideForGame()
    {
        if (!_hostVisible) return;
        _hostVisible = false;
        Redraw();
    }

    public void AddLines(IEnumerable<(string Original, string Text)> lines)
    {
        var now = DateTime.Now;
        foreach (var (o, t) in lines)
            _entries.Add(new Entry(now, Translator.Truncate(o, MaxDisplayChars), Translator.Truncate(t, MaxDisplayChars)));
        var max = _host.Settings.Config.Chat.MaxLines;
        if (_entries.Count > max) _entries.RemoveRange(0, _entries.Count - max);
        Redraw();
    }

    public void ShowStatus(string text, bool isError = false, int seconds = 4)
    {
        _status = text;
        _statusIsError = isError;
        _statusUntil = DateTime.Now.AddSeconds(seconds);
        Redraw();
    }

    public void ClearLines()
    {
        _entries.Clear();
        Redraw();
    }

    private void OnTick()
    {
        var now = DateTime.Now;
        var seconds = _host.Settings.Config.Chat.DisplaySeconds;
        var removed = seconds > 0 && _entries.RemoveAll(e => (now - e.Time).TotalSeconds > seconds) > 0;
        // Older lines are drawn dimmer; redraw when one crosses that age.
        if (_entries.Any(e => Math.Abs((now - e.Time).TotalSeconds - DimAfter.TotalSeconds) < 1)) removed = true;
        if (_status != null && now > _statusUntil)
        {
            _status = null;
            removed = true;
        }
        if (removed) Redraw();
        // Games sometimes put themselves on top; re-assert every few seconds while visible.
        if (Visible && ++_tickCount % 3 == 0)
            Native.SetWindowPos(Handle, Native.HWND_TOPMOST, 0, 0, 0, 0,
                                Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
    }

    // ---- drawing ---------------------------------------------------------------------------------

    private void Redraw()
    {
        var chat = _host.Settings.Config.Chat;
        var enabled = _host.State.ChatEnabled;
        // While chat translation is on, keep a visible box (an idle hint when there is nothing yet), so it
        // never looks switched off just because the chat has been quiet.
        var hasContent = _entries.Count > 0 || _status != null || enabled;
        if (!_hostVisible || !hasContent || _anchor.Width <= 0)
        {
            if (Visible) Hide();
            return;
        }

        var scale = DeviceDpi / 96f;
        var screen = Screen.FromRectangle(_anchor).Bounds;
        var width = Math.Max(_anchor.Width, (int)(360 * scale));
        if (chat.OverlayPosition is "left" or "right") width = (int)Math.Min(Math.Max(_anchor.Width, 360 * scale), 520 * scale);
        var pad = (int)(8 * scale);
        var inner = width - pad * 2;

        using var font = new Font("Microsoft YaHei UI", chat.FontSize);
        using var small = new Font("Microsoft YaHei UI", Math.Max(6f, chat.FontSize * 0.78f));
        using var measure = Graphics.FromHwnd(IntPtr.Zero);
        measure.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        using var fmt = new StringFormat(StringFormatFlags.LineLimit);

        var blocks = new List<(string Text, Font Font, Color Color, int Height)>();
        void Add(string text, Font f, Color c)
        {
            var h = (int)Math.Ceiling(measure.MeasureString(text, f, inner, fmt).Height);
            blocks.Add((text, f, c, h));
        }
        var now = DateTime.Now;
        foreach (var e in _entries)
        {
            var old = now - e.Time > DimAfter;
            if (chat.ShowOriginal) Add(e.Original, small, old ? Color.FromArgb(130, 140, 150) : Color.FromArgb(170, 180, 190));
            Add(e.Text, font, old ? Color.FromArgb(175, 180, 188) : Color.White);
        }
        if (_status != null)
            Add(_status, small, _statusIsError ? Color.FromArgb(255, 140, 130) : Color.FromArgb(240, 200, 90));
        else if (_entries.Count == 0)
            Add($"聊天翻译中 · 等待新消息（{_host.Settings.ChatToggleHotkey.Display} 关闭）", small, Color.FromArgb(150, 160, 175));

        var gap = (int)(3 * scale);
        var height = pad * 2 + blocks.Sum(b => b.Height) + gap * Math.Max(0, blocks.Count - 1);
        var size = new Size(width, height);
        var location = PlaceNextTo(_anchor, size, screen, chat.OverlayPosition, (int)(6 * scale));
        if (chat.Debug) Log.Info($"overlay anchor={_anchor} screen={screen} dpi={DeviceDpi} at={location} size={size} blocks={blocks.Count}");

        using var bmp = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit; // ClearType can't draw on transparent pixels
            g.Clear(Color.Transparent);
            using (var bg = new SolidBrush(Color.FromArgb(chat.BackgroundAlpha, 12, 14, 18)))
            using (var path = Rounded(new Rectangle(0, 0, width - 1, height - 1), (int)(6 * scale)))
                g.FillPath(bg, path);
            var y = pad;
            foreach (var (text, f, color, h) in blocks)
            {
                using var shadow = new SolidBrush(Color.FromArgb(200, 0, 0, 0));
                using var brush = new SolidBrush(color);
                g.DrawString(text, f, shadow, new RectangleF(pad + 1, y + 1, inner, h), fmt);
                g.DrawString(text, f, brush, new RectangleF(pad, y, inner, h), fmt);
                y += h + gap;
            }
        }
        Apply(bmp, location);
    }

    /// <summary>Picks a spot next to the region that fits on the monitor and does not overlap the region.</summary>
    internal static Point PlaceNextTo(Rectangle region, Size size, Rectangle screen, string preferred, int gap)
    {
        string[] order = preferred switch
        {
            "below" => ["below", "above", "right", "left"],
            "left" => ["left", "right", "above", "below"],
            "right" => ["right", "left", "above", "below"],
            _ => ["above", "below", "right", "left"],
        };
        foreach (var side in order)
        {
            var p = side switch
            {
                "above" => new Point(region.Left, region.Top - gap - size.Height),
                "below" => new Point(region.Left, region.Bottom + gap),
                "right" => new Point(region.Right + gap, region.Bottom - size.Height),
                _ => new Point(region.Left - gap - size.Width, region.Bottom - size.Height),
            };
            // Slide along the edge to stay on screen, but never into the region.
            if (side is "above" or "below") p.X = Math.Clamp(p.X, screen.Left, Math.Max(screen.Left, screen.Right - size.Width));
            else p.Y = Math.Clamp(p.Y, screen.Top, Math.Max(screen.Top, screen.Bottom - size.Height));
            var r = new Rectangle(p, size);
            if (screen.Contains(r) && !r.IntersectsWith(region)) return p;
        }
        // Nothing fits (huge region): top-left corner of the screen, still outside the region if possible.
        return new Point(screen.Left, screen.Top);
    }

    private void Apply(Bitmap bmp, Point location)
    {
        var screenDc = Native.GetDC(IntPtr.Zero);
        var memDc = Native.CreateCompatibleDC(screenDc);
        var hBitmap = bmp.GetHbitmap(Color.FromArgb(0));
        var old = Native.SelectObject(memDc, hBitmap);
        try
        {
            var size = new Native.SIZE(bmp.Width, bmp.Height);
            var src = new Native.POINT(0, 0);
            var dst = new Native.POINT(location.X, location.Y);
            var blend = new Native.BLENDFUNCTION
            {
                BlendOp = Native.AC_SRC_OVER,
                SourceConstantAlpha = 255,
                AlphaFormat = Native.AC_SRC_ALPHA,
            };
            Native.UpdateLayeredWindow(Handle, screenDc, ref dst, ref size, memDc, ref src, 0, ref blend, Native.ULW_ALPHA);
        }
        finally
        {
            Native.SelectObject(memDc, old);
            Native.DeleteObject(hBitmap);
            Native.DeleteDC(memDc);
            Native.ReleaseDC(IntPtr.Zero, screenDc);
        }
        if (!Visible)
        {
            Show(); // ShowWithoutActivation => SW_SHOWNOACTIVATE
            Native.SetWindowPos(Handle, Native.HWND_TOPMOST, 0, 0, 0, 0,
                                Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
        }
    }

    private static GraphicsPath Rounded(Rectangle r, int radius)
    {
        var d = Math.Max(2, radius * 2);
        var p = new GraphicsPath();
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _tick.Dispose();
        base.Dispose(disposing);
    }
}
