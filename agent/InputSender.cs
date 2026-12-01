namespace TranslatorAgent;

/// <summary>Types text into the foreground window. Game mode only; the IME never uses this.</summary>
internal static class InputSender
{
    private const ushort ScanEnter = 0x1C, ScanLeftCtrl = 0x1D, ScanV = 0x2F;
    private const int VK_SHIFT = 0x10, VK_CONTROL = 0x11, VK_MENU = 0x12, VK_LWIN = 0x5B, VK_RWIN = 0x5C;

    /// <summary>Waits (up to timeoutMs) until the user has let go of Shift/Ctrl/Alt/Win, so they don't mix into our input.</summary>
    public static async Task WaitModifiersReleasedAsync(int timeoutMs = 600)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < deadline)
        {
            if (!IsDown(VK_SHIFT) && !IsDown(VK_CONTROL) && !IsDown(VK_MENU) && !IsDown(VK_LWIN) && !IsDown(VK_RWIN))
                return;
            await Task.Delay(15);
        }
    }

    private static bool IsDown(int vk) => (Native.GetAsyncKeyState(vk) & 0x8000) != 0;

    /// <summary>Each UTF-16 code unit as a KEYEVENTF_UNICODE down/up pair (surrogate pairs send both halves).</summary>
    public static async Task SendUnicodeAsync(string text, int intervalMs)
    {
        if (intervalMs <= 0)
        {
            var all = new List<Native.INPUT>(text.Length * 2);
            foreach (var ch in text) AddUnicode(all, ch);
            Send(all);
            return;
        }
        for (var i = 0; i < text.Length; i++)
        {
            var batch = new List<Native.INPUT>(4);
            AddUnicode(batch, text[i]);
            if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length) AddUnicode(batch, text[++i]);
            Send(batch);
            await Task.Delay(intervalMs);
        }
    }

    public static void SendEnter()
    {
        var list = new List<Native.INPUT>(2);
        AddScan(list, ScanEnter, up: false);
        AddScan(list, ScanEnter, up: true);
        Send(list);
    }

    /// <summary>Strips newlines and control characters so game chat never splits or triggers unintended commands.</summary>
    public static string SanitizeSingleLine(string text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var sb = new System.Text.StringBuilder(text.Length);
        var prevSpace = false;
        foreach (var ch in text)
        {
            if (ch is '\r' or '\n' or '\t' || char.IsControl(ch))
            {
                if (!prevSpace && sb.Length > 0)
                {
                    sb.Append(' ');
                    prevSpace = true;
                }
                continue;
            }
            sb.Append(ch);
            prevSpace = ch == ' ';
        }
        return sb.ToString().Trim();
    }

    /// <summary>Clipboard backup → set text (excluded from Windows Clipboard History) → Ctrl+V → restore after 300ms.</summary>
    public static async Task PasteAsync(string text)
    {
        var backup = BackupClipboard();
        SetClipboardText(text, excludeFromHistory: true);
        var list = new List<Native.INPUT>(4);
        AddScan(list, ScanLeftCtrl, up: false);
        AddScan(list, ScanV, up: false);
        AddScan(list, ScanV, up: true);
        AddScan(list, ScanLeftCtrl, up: true);
        Send(list);
        await Task.Delay(300);
        try
        {
            if (backup != null) Clipboard.SetDataObject(backup, copy: true, retryTimes: 5, retryDelay: 30);
            else Clipboard.Clear();
        }
        catch (Exception ex)
        {
            Log.Warn($"恢复剪贴板失败：{ex.Message}");
        }
    }

    public static void SetClipboardText(string text, bool excludeFromHistory)
    {
        var data = new DataObject();
        data.SetData(DataFormats.UnicodeText, true, text);
        if (excludeFromHistory)
        {
            // Standard Windows Clipboard History / Cloud Clipboard exclusion markers (4-byte DWORD 0).
            data.SetData("ExcludeClipboardContentFromMonitorProcessing", new MemoryStream(BitConverter.GetBytes(0)));
            data.SetData("CanIncludeInClipboardHistory", new MemoryStream(BitConverter.GetBytes(0)));
            data.SetData("CanUploadToCloudClipboard", new MemoryStream(BitConverter.GetBytes(0)));
        }
        Clipboard.SetDataObject(data, copy: true, retryTimes: 5, retryDelay: 30);
    }

    private static DataObject? BackupClipboard()
    {
        try
        {
            var current = Clipboard.GetDataObject();
            if (current == null) return null;
            var copy = new DataObject();
            var any = false;
            foreach (var format in current.GetFormats(autoConvert: false))
            {
                try
                {
                    var data = current.GetData(format, autoConvert: false);
                    if (data == null) continue;
                    copy.SetData(format, autoConvert: false, data);
                    any = true;
                }
                catch
                {
                    // Some formats (metafiles, private formats) can't be copied; skip them.
                }
            }
            return any ? copy : null;
        }
        catch (Exception ex)
        {
            Log.Warn($"备份剪贴板失败：{ex.Message}");
            return null;
        }
    }

    private static void AddUnicode(List<Native.INPUT> list, char ch)
    {
        list.Add(Key(0, ch, Native.KEYEVENTF_UNICODE));
        list.Add(Key(0, ch, Native.KEYEVENTF_UNICODE | Native.KEYEVENTF_KEYUP));
    }

    // Scan codes rather than virtual keys: games that read DirectInput/raw input only see scan codes.
    private static void AddScan(List<Native.INPUT> list, ushort scan, bool up) =>
        list.Add(Key(0, scan, Native.KEYEVENTF_SCANCODE | (up ? Native.KEYEVENTF_KEYUP : 0)));

    private static Native.INPUT Key(ushort vk, ushort scan, uint flags) => new()
    {
        Type = Native.INPUT_KEYBOARD,
        U = new Native.InputUnion { Ki = new Native.KEYBDINPUT { Vk = vk, Scan = scan, Flags = flags } },
    };

    private static void Send(List<Native.INPUT> inputs)
    {
        if (inputs.Count == 0) return;
        var sent = Native.SendInput((uint)inputs.Count, inputs.ToArray(), Native.InputSize);
        if (sent != inputs.Count)
            Log.Warn($"SendInput 只发出了 {sent}/{inputs.Count} 个事件（错误 {System.Runtime.InteropServices.Marshal.GetLastPInvokeError()}）");
    }
}
