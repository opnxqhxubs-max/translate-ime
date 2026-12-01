namespace TranslatorAgent;

/// <summary>A key combination such as "Control+Alt+g".</summary>
public readonly record struct HotkeySpec(uint Modifiers, Keys Key, string Text)
{
    public static bool TryParse(string? text, out HotkeySpec spec, out string error)
    {
        spec = default;
        error = "";
        if (string.IsNullOrWhiteSpace(text))
        {
            error = "不能为空";
            return false;
        }
        uint mods = 0;
        Keys key = Keys.None;
        foreach (var raw in text.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            switch (raw.ToLowerInvariant())
            {
                case "control" or "ctrl": mods |= Native.MOD_CONTROL; continue;
                case "alt": mods |= Native.MOD_ALT; continue;
                case "shift": mods |= Native.MOD_SHIFT; continue;
                case "win" or "super": mods |= Native.MOD_WIN; continue;
            }
            if (key != Keys.None)
            {
                error = "只能有一个非修饰键";
                return false;
            }
            key = ParseKey(raw);
            if (key == Keys.None)
            {
                error = $"不认识的按键「{raw}」";
                return false;
            }
        }
        if (key == Keys.None)
        {
            error = "缺少非修饰键";
            return false;
        }
        spec = new HotkeySpec(mods, key, text.Trim());
        return true;
    }

    private static Keys ParseKey(string s)
    {
        if (s.Length == 1)
        {
            var c = char.ToUpperInvariant(s[0]);
            if (c is >= 'A' and <= 'Z') return (Keys)c;
            if (c is >= '0' and <= '9') return Keys.D0 + (c - '0');
            if (c == '`') return Keys.Oemtilde;
        }
        if (s.Equals("grave", StringComparison.OrdinalIgnoreCase)) return Keys.Oemtilde;
        return Enum.TryParse<Keys>(s, ignoreCase: true, out var k) && k != Keys.None ? k : Keys.None;
    }

    /// <summary>The same combination as WinForms keyData (key code | Control | Alt | Shift).</summary>
    public Keys AsKeyData =>
        Key
        | ((Modifiers & Native.MOD_CONTROL) != 0 ? Keys.Control : 0)
        | ((Modifiers & Native.MOD_ALT) != 0 ? Keys.Alt : 0)
        | ((Modifiers & Native.MOD_SHIFT) != 0 ? Keys.Shift : 0);

    /// <summary>Short display form like "Ctrl+Alt+G".</summary>
    public string Display
    {
        get
        {
            var parts = new List<string>();
            if ((Modifiers & Native.MOD_CONTROL) != 0) parts.Add("Ctrl");
            if ((Modifiers & Native.MOD_ALT) != 0) parts.Add("Alt");
            if ((Modifiers & Native.MOD_SHIFT) != 0) parts.Add("Shift");
            if ((Modifiers & Native.MOD_WIN) != 0) parts.Add("Win");
            parts.Add(Key is >= Keys.D0 and <= Keys.D9 ? ((char)('0' + (Key - Keys.D0))).ToString() : Key.ToString());
            return string.Join('+', parts);
        }
    }
}

/// <summary>Hidden message-only window that owns the global hotkeys (RegisterHotKey only, no hooks).</summary>
internal sealed class HotkeyWindow : NativeWindow, IDisposable
{
    private readonly Dictionary<int, Action> _actions = new();
    private int _nextId = 1;

    public HotkeyWindow()
    {
        CreateHandle(new CreateParams { Parent = new IntPtr(-3) }); // HWND_MESSAGE
    }

    /// <summary>Returns an error message, or null on success.</summary>
    public string? Register(HotkeySpec spec, Action action)
    {
        var id = _nextId++;
        if (!Native.RegisterHotKey(Handle, id, spec.Modifiers | Native.MOD_NOREPEAT, (uint)spec.Key))
        {
            var err = System.Runtime.InteropServices.Marshal.GetLastPInvokeError();
            return $"热键 {spec.Display} 注册失败（错误 {err}，可能被其他程序占用），可以在 config.json 里改";
        }
        _actions[id] = action;
        return null;
    }

    public void UnregisterAll()
    {
        foreach (var id in _actions.Keys) Native.UnregisterHotKey(Handle, id);
        _actions.Clear();
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == Native.WM_HOTKEY && _actions.TryGetValue((int)m.WParam, out var action))
        {
            try { action(); }
            catch (Exception ex) { Log.Error($"热键处理出错：{ex}"); }
            return;
        }
        base.WndProc(ref m);
    }

    public void Dispose()
    {
        UnregisterAll();
        DestroyHandle();
    }
}
