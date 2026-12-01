using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace TranslatorAgent;

internal static class Program
{
    [STAThread]
    private static int Main()
    {
        using var mutex = new Mutex(true, @"Local\TranslatorAgent.SingleInstance", out var created);
        if (!created)
        {
            // started by the logon task while already running: stay quiet
            if (Environment.GetCommandLineArgs().Contains(AutoStart.Argument)) return 0;
            MessageBox.Show("TranslatorAgent 已经在运行了（看任务栏托盘）。", "TranslatorAgent",
                            MessageBoxButtons.OK, MessageBoxIcon.Information);
            return 1;
        }

        ApplicationConfiguration.Initialize();

        AgentHost host;
        try
        {
            host = new AgentHost();
            host.StartAsync().GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            Log.Error($"启动失败：{ex}");
            MessageBox.Show($"启动失败：{ex.Message}\n\n配置目录：{Paths.Dir}", "TranslatorAgent",
                            MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 2;
        }

        AutoStart.Refresh();
        Application.Run(new TrayContext(host));
        host.DisposeAsync().AsTask().GetAwaiter().GetResult();
        Log.Info("已退出");
        return 0;
    }
}

/// <summary>
/// "开机自动启动": a per-user Task Scheduler task with a logon trigger (needs no admin rights).
/// The HKCU\...\Run value used at first was skipped by Explorer at logon on this machine for no
/// logged reason, so an existing Run value is migrated to the task and removed.
/// </summary>
internal static class AutoStart
{
    public const string Argument = "--autostart";
    private const string TaskName = "TranslatorAgent";
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private static string Exe => Environment.ProcessPath ?? "";
    private static string User => $@"{Environment.UserDomainName}\{Environment.UserName}";

    private static dynamic Folder()
    {
        dynamic service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service")!)!;
        service.Connect();
        return service.GetFolder(@"\");
    }

    /// <summary>Path the task starts, or null when there is no task.</summary>
    private static string? TaskPath()
    {
        try
        {
            dynamic task = Folder().GetTask(TaskName);
            if (!(bool)task.Enabled) return null;
            dynamic actions = task.Definition.Actions;
            return (int)actions.Count > 0 ? (string)actions.Item(1).Path : null; // 1-based
        }
        catch
        {
            return null; // no such task
        }
    }

    public static bool IsEnabled => TaskPath() != null;

    public static void Set(bool on)
    {
        var folder = Folder();
        if (!on)
        {
            try { folder.DeleteTask(TaskName, 0); } catch { /* not there */ }
            return;
        }
        dynamic service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service")!)!;
        service.Connect();
        dynamic def = service.NewTask(0);
        def.RegistrationInfo.Description = "translate-ime：登录时启动 TranslatorAgent";
        def.Principal.UserId = User;
        def.Principal.LogonType = 3;            // TASK_LOGON_INTERACTIVE_TOKEN
        def.Principal.RunLevel = 0;             // TASK_RUNLEVEL_LUA (not elevated)
        def.Settings.DisallowStartIfOnBatteries = false;
        def.Settings.StopIfGoingOnBatteries = false;
        def.Settings.ExecutionTimeLimit = "PT0S"; // run forever
        def.Settings.StartWhenAvailable = true;
        dynamic trigger = def.Triggers.Create(9); // TASK_TRIGGER_LOGON
        trigger.UserId = User;
        dynamic action = def.Actions.Create(0);   // TASK_ACTION_EXEC
        action.Path = Exe;
        action.Arguments = Argument;
        folder.RegisterTaskDefinition(TaskName, def, 6 /* CREATE_OR_UPDATE */, null, null, 3);
    }

    /// <summary>Moves an old Run value to the task, and re-points the task if the exe moved.</summary>
    public static void Refresh()
    {
        try
        {
            using (var run = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKey, writable: true))
            {
                if (run?.GetValue(TaskName) is string)
                {
                    Set(true);
                    run.DeleteValue(TaskName, throwOnMissingValue: false);
                    Log.Info("开机自动启动：已从注册表 Run 项改成计划任务");
                    return;
                }
            }
            var path = TaskPath();
            // Only auto-repoint when the registered exe no longer exists (i.e. it was actually moved);
            // running a temporary/debug build should not silently hijack an existing autostart entry.
            if (path != null && !string.Equals(path, Exe, StringComparison.OrdinalIgnoreCase) && !File.Exists(path))
                Set(true);
        }
        catch (Exception ex)
        {
            Log.Warn($"检查开机自动启动失败：{ex.Message}");
        }
    }
}

internal sealed class TrayContext : ApplicationContext
{
    private readonly AgentHost _host;
    private readonly NotifyIcon _icon;
    private readonly ToolStripMenuItem _modelItem;
    private readonly ToolStripMenuItem _gameItem;
    private readonly ToolStripMenuItem _chatItem;
    private readonly ToolStripMenuItem _regionItem;
    private readonly ToolStripMenuItem _autoStartItem;
    private readonly ToolStripMenuItem _logTextItem;
    private readonly HotkeyWindow _hotkeys = new();
    private readonly GamePopup _popup;
    private readonly ChatOverlay _overlay;
    private readonly ChatWatcher _watcher;
    private volatile bool _popupVisible;

    public TrayContext(AgentHost host)
    {
        _host = host;
        var menu = new ContextMenuStrip();
        menu.Items.Add(new ToolStripMenuItem($"TranslatorAgent {AgentHost.Version} · 127.0.0.1:{host.BoundPort}") { Enabled = false });
        _modelItem = new ToolStripMenuItem { Enabled = false };
        menu.Items.Add(_modelItem);
        menu.Items.Add(new ToolStripSeparator());
        _gameItem = new ToolStripMenuItem { Enabled = false };
        menu.Items.Add(_gameItem);
        _chatItem = new ToolStripMenuItem("", null, (_, _) => ToggleChat());
        menu.Items.Add(_chatItem);
        _regionItem = new ToolStripMenuItem { Enabled = false };
        menu.Items.Add(_regionItem);
        menu.Items.Add(new ToolStripSeparator());
        _autoStartItem = new ToolStripMenuItem("开机自动启动", null, (_, _) => ToggleAutoStart());
        menu.Items.Add(_autoStartItem);
        _logTextItem = new ToolStripMenuItem("日志里记录原文和译文（调试用）", null, (_, _) => ToggleLogText());
        menu.Items.Add(_logTextItem);
        menu.Items.Add("打开配置文件夹", null, (_, _) => Open(Paths.Dir));
        menu.Items.Add("重新加载配置", null, (_, _) => ReloadConfig());
        menu.Items.Add("打开日志", null, (_, _) => Open(Paths.LogFile));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("退出", null, (_, _) => ExitThread());

        _icon = new NotifyIcon
        {
            Icon = MakeIcon(),
            ContextMenuStrip = menu,
            Visible = true,
        };
        _icon.DoubleClick += (_, _) => Open(Paths.Dir);

        _popup = new GamePopup(host, Notify);
        _popup.VisibleChanged += (_, _) => _popupVisible = _popup.Visible;
        _overlay = new ChatOverlay(host);
        _ = _overlay.Handle; // create on the UI thread so the watcher can BeginInvoke into it
        _watcher = new ChatWatcher(host, _overlay, () => _popupVisible);

        host.Reloaded += RegisterHotkeys;
        RegisterHotkeys();
        RefreshLabels();
    }

    private void Notify(string title, string text, ToolTipIcon icon) => _icon.ShowBalloonTip(4000, title, text, icon);

    private void RegisterHotkeys()
    {
        var s = _host.Settings;
        _hotkeys.UnregisterAll();
        var errors = new[]
        {
            _hotkeys.Register(s.GameHotkey, () => _popup.OpenFor(Native.GetForegroundWindow())),
            _hotkeys.Register(s.ChatSelectHotkey, SelectRegion),
            _hotkeys.Register(s.ChatToggleHotkey, ToggleChat),
        }.Where(e => e != null).ToList();
        foreach (var e in errors) Log.Warn(e!);
        if (errors.Count > 0) Notify("热键冲突", string.Join("\n", errors), ToolTipIcon.Warning);
        RefreshLabels();
    }

    private void RefreshLabels()
    {
        var s = _host.Settings;
        var model = s.Config.Llm.Model;
        _modelItem.Text = $"模型：{model}";
        _gameItem.Text = $"游戏输入：在游戏里按 {s.GameHotkey.Display}";
        _chatItem.Text = $"聊天翻译（{s.ChatToggleHotkey.Display}）";
        _chatItem.Checked = _host.State.ChatEnabled;
        _regionItem.Text = $"框选聊天区域：在游戏里按 {s.ChatSelectHotkey.Display}";
        _autoStartItem.Checked = AutoStart.IsEnabled;
        _logTextItem.Checked = AgentHost.ShouldLogText(s);
        var tip = $"翻译服务 · 端口 {_host.BoundPort} · {model}";
        _icon.Text = tip.Length > 127 ? tip[..127] : tip;
    }

    // ---- chat overlay ------------------------------------------------------------------------------

    private void SelectRegion()
    {
        if (_popupVisible) return;
        var fg = Native.GetForegroundWindow();
        var app = fg == IntPtr.Zero || WindowInfo.IsOwnWindow(fg) ? null : WindowInfo.ExeName(fg);
        if (app == null)
        {
            Notify("框选聊天区域", $"先切到游戏窗口，再按 {_host.Settings.ChatSelectHotkey.Display}。", ToolTipIcon.Info);
            return;
        }
        _overlay.HideForGame();
        var picked = RegionSelector.Pick(fg, $"框住 {app} 的聊天区域，松开鼠标完成　·　Esc / 右键取消");
        if (Native.IsWindow(fg)) Native.SetForegroundWindow(fg);
        if (picked is not { } rect) return;

        var origin = WindowInfo.ClientOrigin(fg);
        _host.State.SetChatRegion(app, new ChatRegion
        {
            X = rect.X - origin.X,
            Y = rect.Y - origin.Y,
            Width = rect.Width,
            Height = rect.Height,
        });
        Log.Info($"chat region app={app} rect={rect} client_origin={origin}");
        _watcher.Reset();
        _overlay.ClearLines();
        _host.State.ChatEnabled = true;
        RefreshLabels();
        _overlay.SetAnchor(rect, gameInFront: true);
        _overlay.ShowStatus($"已保存 {app} 的聊天区域，聊天翻译已开启（{_host.Settings.ChatToggleHotkey.Display} 关闭）");
    }

    private void ToggleChat()
    {
        var on = !_host.State.ChatEnabled;
        _host.State.ChatEnabled = on;
        _watcher.Reset();
        _overlay.ClearLines();
        RefreshLabels();
        Log.Info($"chat overlay {(on ? "on" : "off")}");

        var fg = Native.GetForegroundWindow();
        var app = fg == IntPtr.Zero || WindowInfo.IsOwnWindow(fg) ? null : WindowInfo.ExeName(fg);
        var hasRegion = app != null && _host.State.GetChatRegion(app) != null;
        if (on && !hasRegion)
            Notify("聊天翻译已开启", $"当前窗口还没有框选聊天区域：在游戏里按 {_host.Settings.ChatSelectHotkey.Display}。", ToolTipIcon.Info);
        else if (hasRegion)
            _overlay.ShowStatus(on ? "聊天翻译已开启" : "聊天翻译已关闭", seconds: 2);
        else
            Notify("TranslatorAgent", on ? "聊天翻译已开启" : "聊天翻译已关闭", ToolTipIcon.Info);
    }

    private void ToggleAutoStart()
    {
        try
        {
            AutoStart.Set(!AutoStart.IsEnabled);
            Log.Info($"开机自动启动：{(AutoStart.IsEnabled ? "开" : "关")}");
        }
        catch (Exception ex)
        {
            Notify("开机自动启动", $"设置失败：{ex.Message}", ToolTipIcon.Error);
        }
        RefreshLabels();
    }

    private void ToggleLogText()
    {
        // only for this run; the saved default is log_text in config.json
        AgentHost.LogTextOverride = !AgentHost.ShouldLogText(_host.Settings);
        Log.Info($"日志记录原文：{(AgentHost.ShouldLogText(_host.Settings) ? "开（本次运行）" : "关")}");
        RefreshLabels();
    }

    private void ReloadConfig()
    {
        try
        {
            var note = _host.Reload();
            RefreshLabels();
            Notify("TranslatorAgent", note ?? "配置已重新加载。", ToolTipIcon.Info);
        }
        catch (Exception ex)
        {
            Log.Error($"重新加载配置失败：{ex.Message}");
            Notify("配置有错误，仍在使用旧配置", ex.Message, ToolTipIcon.Error);
        }
    }

    private static void Open(string path)
    {
        try
        {
            if (!File.Exists(path) && !Directory.Exists(path)) File.WriteAllText(path, "");
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Warn($"打开 {path} 失败：{ex.Message}");
        }
    }

    protected override void ExitThreadCore()
    {
        _watcher.Dispose();
        _hotkeys.Dispose();
        _popup.Dispose();
        _overlay.Dispose();
        _icon.Visible = false;
        _icon.Dispose();
        base.ExitThreadCore();
    }

    private static Icon MakeIcon()
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.Clear(Color.Transparent);
            using var bg = new SolidBrush(Color.FromArgb(37, 99, 235));
            using var path = RoundedRect(new Rectangle(0, 0, 31, 31), 7);
            g.FillPath(bg, path);
            using var font = new Font("Microsoft YaHei UI", 18, FontStyle.Bold, GraphicsUnit.Pixel);
            using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            g.DrawString("译", font, Brushes.White, new RectangleF(0, 1, 32, 32), sf);
        }
        var hIcon = bmp.GetHicon();
        try
        {
            using var tmp = Icon.FromHandle(hIcon);
            return (Icon)tmp.Clone();
        }
        finally
        {
            Native.DestroyIcon(hIcon);
        }
    }

    private static GraphicsPath RoundedRect(Rectangle r, int radius)
    {
        var d = radius * 2;
        var p = new GraphicsPath();
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }
}
