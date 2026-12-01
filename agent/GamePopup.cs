using System.Globalization;

namespace TranslatorAgent;

/// <summary>
/// Game mode input box (SPEC §5): pops up over the game, the user types Chinese with a normal IME,
/// Enter sends the translation into the game window via SendInput / paste.
/// </summary>
internal sealed class GamePopup : Form
{
    private static readonly Color Bg = Color.FromArgb(30, 34, 42);
    private static readonly Color Highlight = Color.FromArgb(47, 64, 96);
    private static readonly Color TextMain = Color.FromArgb(240, 240, 240);
    private static readonly Color TextDim = Color.FromArgb(150, 160, 175);
    private static readonly Color TextWarn = Color.FromArgb(227, 179, 65);
    private static readonly Color TextError = Color.FromArgb(255, 123, 114);
    private const string FontName = "Microsoft YaHei UI";
    private const int MaxHistoryPerApp = 3;

    private readonly AgentHost _host;
    private readonly Action<string, string, ToolTipIcon> _notify;
    private readonly Label _header;
    private readonly TextBox _input;
    private readonly (Panel Panel, Label Main, Label Back)[] _options = new (Panel, Label, Label)[3];
    private readonly Label _status;
    private readonly System.Windows.Forms.Timer _debounce = new();
    private readonly Dictionary<string, List<string>> _history = new();

    private IntPtr _target;
    private string _app = "*";
    private int _selected = 1; // 0 formal, 1 casual, 2 original
    private TranslateResponse? _result;
    private string? _resultText;
    private Task<TranslateResponse>? _pending;
    private string? _pendingText;
    private CancellationTokenSource? _cts;
    private bool _busy;
    private bool _hiding;
    private string _persistentWarning = "";
    private InputLanguage? _previousLanguage;

    public GamePopup(AgentHost host, Action<string, string, ToolTipIcon> notify)
    {
        _host = host;
        _notify = notify;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        BackColor = Bg;
        KeyPreview = true;
        Text = "TranslatorAgent 游戏输入";

        _header = MakeLabel(9f, TextDim);
        _input = new TextBox
        {
            BorderStyle = BorderStyle.FixedSingle,
            BackColor = Color.FromArgb(22, 25, 31),
            ForeColor = TextMain,
            Font = new Font(FontName, 13f),
        };
        _input.TextChanged += (_, _) => OnTextChanged();
        Controls.Add(_header);
        Controls.Add(_input);
        for (var i = 0; i < 3; i++)
        {
            var panel = new Panel { BackColor = Bg };
            var main = MakeLabel(12f, TextMain);
            var back = MakeLabel(9.5f, TextDim);
            panel.Controls.Add(main);
            panel.Controls.Add(back);
            Controls.Add(panel);
            _options[i] = (panel, main, back);
        }
        _status = MakeLabel(9f, TextDim);
        Controls.Add(_status);

        _debounce.Tick += (_, _) =>
        {
            _debounce.Stop();
            var text = _input.Text.Trim();
            if (text.Length > 0 && text != _resultText) _ = StartTranslate(text);
        };
        Deactivate += (_, _) =>
        {
            // Clicking elsewhere / alt-tab closes the box without touching the game window.
            if (Visible && !_hiding && !_busy) Close(restoreFocus: false);
        };
    }

    private Label MakeLabel(float size, Color color)
    {
        return new Label { AutoSize = false, ForeColor = color, BackColor = Color.Transparent, Font = new Font(FontName, size) };
    }

    protected override bool ShowWithoutActivation => false;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= Native.WS_EX_TOOLWINDOW; // keep it out of Alt+Tab
            return cp;
        }
    }

    // ---- open / close ----------------------------------------------------------------------------

    /// <summary>Called from the global hotkey. Remembers the game window and shows the box on its monitor.</summary>
    public void OpenFor(IntPtr target)
    {
        if (Visible)
        {
            Activate();
            return;
        }
        if (target == IntPtr.Zero || WindowInfo.IsOwnWindow(target))
        {
            _notify("游戏输入", "先切到游戏窗口（打开聊天框），再按热键。", ToolTipIcon.Info);
            return;
        }
        _target = target;
        _app = WindowInfo.ExeName(target) ?? "*";
        _persistentWarning = WindowInfo.IsBlockedByUipi(target)
            ? "这个游戏以管理员身份运行，译文发不进去：请右键用「以管理员身份运行」启动 TranslatorAgent。"
            : "";
        if (_persistentWarning.Length > 0) Log.Warn($"game popup: {_app} 被 UIPI 拦截（游戏是管理员权限）");

        CancelTranslation();
        _result = null;
        _resultText = null;
        _pending = null;
        _pendingText = null;
        _busy = false;
        _selected = _host.StyleFor(_app) == "formal" ? 0 : 1;
        _input.Text = "";
        _debounce.Interval = Math.Max(1, _host.Settings.Config.Game.DebounceMs);

        UpdateHeader();
        Render();
        _hiding = false;
        Show();
        Activate();
        Native.SetForegroundWindow(Handle);
        _input.Focus();
        SwitchInputLanguage();
        Log.Info($"game popup open app={_app}");
    }

    private void Close(bool restoreFocus)
    {
        CancelTranslation();
        _debounce.Stop();
        HideBox();
        if (restoreFocus && Native.IsWindow(_target)) Native.SetForegroundWindow(_target);
    }

    private void CancelTranslation()
    {
        var old = _cts;
        _cts = null;
        if (old == null) return;
        try { old.Cancel(); }
        catch (ObjectDisposedException) { }
        old.Dispose();
    }

    private void HideBox()
    {
        _hiding = true;
        RestoreInputLanguage();
        Hide();
        _hiding = false;
    }

    private void SwitchInputLanguage()
    {
        var tag = _host.Settings.Config.Game.ImeLanguage;
        if (string.IsNullOrWhiteSpace(tag)) return;
        try
        {
            var lang = InputLanguage.FromCulture(new CultureInfo(tag));
            if (lang == null) return;
            _previousLanguage = InputLanguage.CurrentInputLanguage;
            InputLanguage.CurrentInputLanguage = lang;
        }
        catch (Exception ex)
        {
            Log.Warn($"切换输入语言 {tag} 失败：{ex.Message}");
        }
    }

    // Put the previous layout back before the game gets focus again, so the IME never follows us into the game.
    private void RestoreInputLanguage()
    {
        if (_previousLanguage == null) return;
        try { InputLanguage.CurrentInputLanguage = _previousLanguage; }
        catch (Exception ex) { Log.Warn($"恢复输入语言失败：{ex.Message}"); }
        _previousLanguage = null;
    }

    // ---- keys ------------------------------------------------------------------------------------

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        // While the IME is composing, keys arrive as Keys.ProcessKey, so Enter here is always "our" Enter.
        switch (keyData)
        {
            case Keys.Enter:
                _ = SubmitAsync(original: false);
                return true;
            case Keys.Shift | Keys.Enter:
                _ = SubmitAsync(original: true);
                return true;
            case Keys.Escape:
                Close(restoreFocus: true);
                return true;
            case Keys.Tab:
                _selected = (_selected + 1) % 3;
                Render();
                return true;
            case Keys.Shift | Keys.Tab:
                _selected = (_selected + 2) % 3;
                Render();
                return true;
        }
        if (keyData == _host.Settings.LangCycleKey.AsKeyData)
        {
            var next = _host.CycleLanguage(_app);
            _result = null;
            _resultText = null;
            _pendingText = null;
            UpdateHeader();
            SetStatus($"已切换到 {next.Name}", TextDim);
            var text = _input.Text.Trim();
            if (text.Length > 0) _ = StartTranslate(text);
            else Render();
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    private void OnTextChanged()
    {
        _debounce.Stop();
        var text = _input.Text.Trim();
        if (text.Length == 0)
        {
            CancelTranslation();
            _result = null;
            _resultText = null;
            _pendingText = null;
            Render();
            return;
        }
        _debounce.Start();
    }

    // ---- translation -----------------------------------------------------------------------------

    private Task<TranslateResponse> StartTranslate(string text)
    {
        if (_pending != null && _pendingText == text && !_pending.IsFaulted && !_pending.IsCanceled) return _pending;
        CancelTranslation();
        _cts = new CancellationTokenSource();
        _pendingText = text;
        _pending = _host.TranslateAsync(text, _app, null, HistoryFor(_app), _cts.Token);
        SetStatus("翻译中…", TextDim);
        _ = ShowWhenDone(_pending, text);
        return _pending;
    }

    private async Task ShowWhenDone(Task<TranslateResponse> task, string text)
    {
        try
        {
            var r = await task;
            if (text != _input.Text.Trim()) return; // user kept typing
            _result = r;
            _resultText = text;
            Render();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Log.Error($"game popup 翻译出错：{ex}");
        }
    }

    private async Task SubmitAsync(bool original)
    {
        if (_busy) return;
        var text = _input.Text.Trim();
        if (text.Length == 0)
        {
            Close(restoreFocus: true);
            return;
        }
        string toSend;
        var sendOriginal = original || _selected == 2;
        if (sendOriginal)
        {
            toSend = text;
        }
        else
        {
            var r = _result != null && _resultText == text ? _result : null;
            if (r == null)
            {
                _busy = true;
                _debounce.Stop();
                SetStatus("翻译中…好了会自动发送（Esc 取消）", TextDim);
                try
                {
                    r = await StartTranslate(text);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                finally
                {
                    _busy = false;
                }
                if (!Visible || text != _input.Text.Trim()) return;
                _result = r;
                _resultText = text;
                Render();
            }
            if (r.Error != null)
            {
                SetStatus($"翻译失败：{r.Error}　Shift+Enter 可以发送中文原文", TextError);
                return;
            }
            toSend = _selected == 0 ? r.Formal ?? "" : r.Casual ?? "";
            if (toSend.Length == 0) return;
            _host.RememberStyle(_app, _selected == 0 ? "formal" : "casual");
        }
        toSend = InputSender.SanitizeSingleLine(toSend);
        if (toSend.Length == 0) return;
        await SendToGameAsync(toSend, remember: !sendOriginal);
    }

    private async Task SendToGameAsync(string text, bool remember)
    {
        var settings = _host.Settings;
        var target = _target;
        var app = _app;
        _busy = true;
        try
        {
            HideBox();
            if (!Native.IsWindow(target))
            {
                _notify("游戏输入", "游戏窗口已经关闭了。", ToolTipIcon.Warning);
                return;
            }
            await InputSender.WaitModifiersReleasedAsync();
            Native.SetForegroundWindow(target);
            await Task.Delay(settings.Config.Game.FocusDelayMs);
            if (Native.GetForegroundWindow() != target)
            {
                Native.SetForegroundWindow(target);
                await Task.Delay(150);
            }
            if (Native.GetForegroundWindow() != target)
            {
                InputSender.SetClipboardText(text, excludeFromHistory: false);
                Log.Warn($"game send: 没能切回 {app}，已复制到剪贴板");
                _notify("没能切回游戏窗口", "要发送的内容已经复制到剪贴板，可以手动粘贴。", ToolTipIcon.Warning);
                return;
            }

            var mode = settings.SendModeFor(app);
            if (mode == "paste") await InputSender.PasteAsync(text);
            else await InputSender.SendUnicodeAsync(text, settings.CharIntervalFor(app));
            var autoEnter = settings.AutoEnterFor(app);
            if (autoEnter)
            {
                await Task.Delay(40);
                InputSender.SendEnter();
            }
            if (remember) AddHistory(app, text);
            Log.Info($"game send app={app} mode={mode} len={text.Length} auto_enter={autoEnter}");
        }
        catch (Exception ex)
        {
            Log.Error($"game send 失败：{ex}");
            _notify("发送失败", ex.Message, ToolTipIcon.Error);
        }
        finally
        {
            _busy = false;
        }
    }

    private List<string> HistoryFor(string app) => _history.TryGetValue(app, out var h) ? new List<string>(h) : [];

    private void AddHistory(string app, string text)
    {
        if (!_history.TryGetValue(app, out var h)) _history[app] = h = new List<string>();
        h.Add(text);
        if (h.Count > MaxHistoryPerApp) h.RemoveAt(0);
    }

    // ---- drawing ---------------------------------------------------------------------------------

    private void UpdateHeader()
    {
        var lang = _host.TargetFor(_app);
        var s = _host.Settings;
        _header.Text = $"→ {lang.Name}　·　{_app}　·　Enter 发送　Shift+Enter 发原文　Tab 切换　{s.LangCycleKey.Display} 换语言　Esc 取消";
    }

    private void SetStatus(string text, Color color)
    {
        _status.Text = text;
        _status.ForeColor = color;
        Relayout();
    }

    private void Render()
    {
        var text = _input.Text.Trim();
        var r = _result != null && _resultText == text ? _result : null;
        Set(0, r?.Formal, r?.BackFormal, "正式");
        Set(1, r?.Casual, r?.BackCasual, "口语");
        Set(2, text.Length > 0 ? text : null, null, "原文");
        for (var i = 0; i < 3; i++) _options[i].Panel.BackColor = i == _selected ? Highlight : Bg;

        if (_persistentWarning.Length > 0) { _status.Text = _persistentWarning; _status.ForeColor = TextWarn; }
        else if (r?.Error != null) { _status.Text = $"翻译失败：{r.Error}"; _status.ForeColor = TextError; }
        else if (r?.Warning != null) { _status.Text = r.Warning; _status.ForeColor = TextWarn; }
        else if (r != null) { _status.Text = r.Cached ? "缓存" : $"{r.ElapsedMs} ms"; _status.ForeColor = TextDim; }
        else if (text.Length == 0) { _status.Text = "输入中文…"; _status.ForeColor = TextDim; }
        Relayout();
    }

    private void Set(int i, string? main, string? back, string tag)
    {
        _options[i].Main.Text = $"{tag}　{main ?? "…"}";
        _options[i].Back.Text = string.IsNullOrEmpty(back) ? "" : $"↳ {back}";
    }

    private void Relayout()
    {
        if (_target == IntPtr.Zero) return;
        var scale = DeviceDpi / 96f;
        var screen = Screen.FromHandle(_target).Bounds;
        var width = (int)Math.Min(780 * scale, screen.Width * 0.7);
        var pad = (int)(12 * scale);
        var inner = width - pad * 2;
        var y = pad;

        y = Place(_header, pad, y, inner) + (int)(6 * scale);
        _input.SetBounds(pad, y, inner, _input.PreferredHeight);
        y += _input.Height + (int)(8 * scale);
        foreach (var (panel, main, back) in _options)
        {
            var py = (int)(4 * scale);
            py = Place(main, (int)(8 * scale), py, inner - (int)(16 * scale));
            if (back.Text.Length > 0) py = Place(back, (int)(8 * scale), py, inner - (int)(16 * scale));
            else back.SetBounds(0, 0, 0, 0);
            panel.SetBounds(pad, y, inner, py + (int)(4 * scale));
            y += panel.Height + (int)(2 * scale);
        }
        y = Place(_status, pad, y + (int)(4 * scale), inner) + pad;

        ClientSize = new Size(width, y);
        Location = new Point(screen.Left + (screen.Width - width) / 2,
                             screen.Bottom - y - (int)(screen.Height * 0.15));
    }

    private static int Place(Label label, int x, int y, int width)
    {
        if (label.Text.Length == 0)
        {
            label.SetBounds(x, y, width, 0);
            return y;
        }
        var size = TextRenderer.MeasureText(label.Text, label.Font, new Size(width, int.MaxValue),
                                            TextFormatFlags.WordBreak | TextFormatFlags.NoPadding);
        label.SetBounds(x, y, width, size.Height + 2);
        return y + size.Height + 2;
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        Relayout();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _debounce.Dispose();
            _cts?.Dispose();
        }
        base.Dispose(disposing);
    }
}
