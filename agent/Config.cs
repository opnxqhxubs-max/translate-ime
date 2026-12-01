using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace TranslatorAgent;

public sealed class LlmOptions
{
    public string BaseUrl { get; set; } = "http://127.0.0.1:11434/v1";
    public string Model { get; set; } = "qwen3:4b-instruct-2507-q4_K_M";
    public string ApiKeyEnv { get; set; } = "";
    public string Proxy { get; set; } = "";
    public int TimeoutSeconds { get; set; } = 30;
    public double Temperature { get; set; } = 0.3;
    public int MaxTokens { get; set; } = 600;
    public string ResponseFormat { get; set; } = "json_schema";
    public JsonObject? ExtraBody { get; set; }
}

public sealed class LanguageOption
{
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public string PromptName { get; set; } = "";
}

public sealed class AppOptions
{
    public string? Target { get; set; }
    public string? Style { get; set; }
    // Game mode (per game exe); null = use the "game" section.
    public string? SendMode { get; set; }
    public bool? AutoEnter { get; set; }
    public int? CharIntervalMs { get; set; }
    // Chat overlay: OCR language for this game, e.g. "en-US"; null = chat.ocr_language.
    public string? OcrLanguage { get; set; }
}

public sealed class GameOptions
{
    public string Hotkey { get; set; } = "Control+Alt+g";
    /// <summary>Key inside the popup that cycles the target language of the game.</summary>
    public string LangCycleKey { get; set; } = "Control+Alt+l";
    /// <summary>"unicode" (SendInput KEYEVENTF_UNICODE) or "paste" (clipboard + Ctrl+V).</summary>
    public string SendMode { get; set; } = "unicode";
    /// <summary>Too fast garbles XAML text boxes: new Notepad breaks at ~15ms per char, works at 30ms.</summary>
    public int CharIntervalMs { get; set; } = 30;
    public bool AutoEnter { get; set; }
    public int FocusDelayMs { get; set; } = 80;
    public int DebounceMs { get; set; } = 400;
    /// <summary>Input language activated while the popup is open; "" = leave it alone.</summary>
    public string ImeLanguage { get; set; } = "zh-CN";
}

public sealed class ChatOptions
{
    public string SelectHotkey { get; set; } = "Control+Alt+r";
    public string ToggleHotkey { get; set; } = "Control+Alt+c";
    public int IntervalMs { get; set; } = 800;
    public string OcrLanguage { get; set; } = "en-US";
    /// <summary>Upscale factor before OCR; small game fonts read much better at 2x.</summary>
    public double OcrScale { get; set; } = 2;
    /// <summary>Fills {target_lang} in incoming_prompt.md.</summary>
    public string TargetName { get; set; } = "简体中文";
    public bool SkipChinese { get; set; } = true;
    public int MaxLines { get; set; } = 6;
    /// <summary>0 = keep lines until newer ones push them out (older than a minute are drawn dimmer).</summary>
    public int DisplaySeconds { get; set; }
    public float FontSize { get; set; } = 12;
    public bool ShowOriginal { get; set; }
    /// <summary>above / below / left / right of the chat region. Never overlaps the region.</summary>
    public string OverlayPosition { get; set; } = "above";
    public int BackgroundAlpha { get; set; } = 170;
    /// <summary>Log every OCR result and save the last capture as chat-capture.png in the config folder.</summary>
    public bool Debug { get; set; }
}

public sealed class AgentConfig
{
    public int Port { get; set; } = 18765;
    public LlmOptions Llm { get; set; } = new();
    /// <summary>"separate": second LLM call that never sees the Chinese source; "off": no back-translation.</summary>
    public string BackTranslation { get; set; } = "separate";
    public bool Warmup { get; set; } = true;
    public int CacheSize { get; set; } = 500;
    public bool LogText { get; set; }
    public string DefaultTarget { get; set; } = "en";
    public string DefaultStyle { get; set; } = "casual";
    public List<LanguageOption> Languages { get; set; } = new();
    public Dictionary<string, AppOptions> Apps { get; set; } = new();
    public GameOptions Game { get; set; } = new();
    public ChatOptions Chat { get; set; } = new();
}

/// <summary>Immutable snapshot of everything loaded from disk. Swapped atomically on reload.</summary>
public sealed class Settings
{
    public required AgentConfig Config { get; init; }
    public required string PromptTemplate { get; init; }
    public required string BackPromptTemplate { get; init; }
    public required string IncomingPromptTemplate { get; init; }
    /// <summary>Hash of both prompts; part of the cache key so editing a prompt invalidates old results.</summary>
    public required string PromptHash { get; init; }
    public required string IncomingPromptHash { get; init; }
    public required HotkeySpec GameHotkey { get; init; }
    public required HotkeySpec LangCycleKey { get; init; }
    public required HotkeySpec ChatSelectHotkey { get; init; }
    public required HotkeySpec ChatToggleHotkey { get; init; }

    public bool BackEnabled => Config.BackTranslation == "separate";

    public LanguageOption FindLanguage(string codeOrName)
    {
        foreach (var l in Config.Languages)
            if (string.Equals(l.Code, codeOrName, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(l.Name, codeOrName, StringComparison.OrdinalIgnoreCase))
                return l;
        // Unknown code: use it verbatim, so "繁体中文" or "Thai" still works.
        return new LanguageOption { Code = codeOrName, Name = codeOrName, PromptName = codeOrName };
    }

    public AppOptions? AppOptionsFor(string app) =>
        Config.Apps.TryGetValue(app, out var o) ? o : null;

    public string StyleFor(string app)
    {
        var s = AppOptionsFor(app)?.Style ?? Config.DefaultStyle;
        return s is "formal" or "casual" ? s : "casual";
    }

    public string SendModeFor(string app) => AppOptionsFor(app)?.SendMode ?? Config.Game.SendMode;
    public bool AutoEnterFor(string app) => AppOptionsFor(app)?.AutoEnter ?? Config.Game.AutoEnter;
    public int CharIntervalFor(string app) => AppOptionsFor(app)?.CharIntervalMs ?? Config.Game.CharIntervalMs;
    public string OcrLanguageFor(string app) => AppOptionsFor(app)?.OcrLanguage ?? Config.Chat.OcrLanguage;
}

public static class Paths
{
    public static string Dir { get; } = ResolveDir();
    public static string ConfigFile => Path.Combine(Dir, "config.json");
    public static string PromptFile => Path.Combine(Dir, "prompt.md");
    public static string BackPromptFile => Path.Combine(Dir, "back_prompt.md");
    public static string IncomingPromptFile => Path.Combine(Dir, "incoming_prompt.md");
    public static string StateFile => Path.Combine(Dir, "state.json");
    public static string LogFile => Path.Combine(Dir, "agent.log");

    // Portable mode if config.json sits next to the exe; otherwise %APPDATA%\TranslatorAgent.
    private static string ResolveDir()
    {
        var exeDir = AppContext.BaseDirectory;
        if (File.Exists(Path.Combine(exeDir, "config.json")))
            return exeDir;
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TranslatorAgent");
        Directory.CreateDirectory(dir);
        return dir;
    }
}

public static class ConfigLoader
{
    public static readonly JsonSerializerOptions FileJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static Settings Load()
    {
        EnsureDefault(Paths.ConfigFile, "default-config.json");
        EnsureDefault(Paths.PromptFile, "default-prompt.md");
        EnsureDefault(Paths.BackPromptFile, "default-back-prompt.md");
        EnsureDefault(Paths.IncomingPromptFile, "default-incoming-prompt.md");

        var cfg = JsonSerializer.Deserialize<AgentConfig>(File.ReadAllText(Paths.ConfigFile, Encoding.UTF8), FileJson)
                  ?? throw new InvalidDataException("config.json 为空");
        Normalize(cfg);

        var prompt = ReadPrompt(Paths.PromptFile);
        if (!prompt.Contains("{target_lang}"))
            throw new InvalidDataException("prompt.md 里必须包含 {target_lang} 占位符");
        var backPrompt = ReadPrompt(Paths.BackPromptFile);
        var incoming = ReadPrompt(Paths.IncomingPromptFile);

        return new Settings
        {
            Config = cfg,
            PromptTemplate = prompt,
            BackPromptTemplate = backPrompt,
            IncomingPromptTemplate = incoming,
            PromptHash = Hash(prompt + "\0" + backPrompt),
            IncomingPromptHash = Hash(incoming),
            GameHotkey = ParseKey("game.hotkey", cfg.Game.Hotkey),
            LangCycleKey = ParseKey("game.lang_cycle_key", cfg.Game.LangCycleKey),
            ChatSelectHotkey = ParseKey("chat.select_hotkey", cfg.Chat.SelectHotkey),
            ChatToggleHotkey = ParseKey("chat.toggle_hotkey", cfg.Chat.ToggleHotkey),
        };
    }

    private static string Hash(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s)))[..16];

    private static HotkeySpec ParseKey(string name, string value) =>
        HotkeySpec.TryParse(value, out var spec, out var error)
            ? spec
            : throw new InvalidDataException($"{name} 无效（{value}）：{error}");

    private static string ReadPrompt(string path) =>
        File.ReadAllText(path, Encoding.UTF8).Replace("\r\n", "\n").Trim();

    private static void Normalize(AgentConfig cfg)
    {
        if (cfg.Port is < 1 or > 65535) throw new InvalidDataException($"port 无效：{cfg.Port}");
        if (cfg.Languages.Count == 0)
            throw new InvalidDataException("languages 不能为空");
        foreach (var l in cfg.Languages)
        {
            if (string.IsNullOrWhiteSpace(l.Code)) throw new InvalidDataException("languages 里有一项缺少 code");
            if (string.IsNullOrWhiteSpace(l.Name)) l.Name = l.Code;
            if (string.IsNullOrWhiteSpace(l.PromptName)) l.PromptName = l.Name;
        }
        cfg.Apps = new Dictionary<string, AppOptions>(
            cfg.Apps.Select(kv => KeyValuePair.Create(kv.Key.Trim().ToLowerInvariant(), kv.Value)),
            StringComparer.OrdinalIgnoreCase);
        cfg.CacheSize = Math.Clamp(cfg.CacheSize, 0, 100_000);
        cfg.Llm.TimeoutSeconds = Math.Clamp(cfg.Llm.TimeoutSeconds, 1, 600);
        cfg.Llm.ResponseFormat = cfg.Llm.ResponseFormat.Trim().ToLowerInvariant();
        if (cfg.Llm.ResponseFormat is not ("json_schema" or "json_object" or "none"))
            throw new InvalidDataException($"llm.response_format 只能是 json_schema / json_object / none，现在是 {cfg.Llm.ResponseFormat}");
        cfg.BackTranslation = cfg.BackTranslation.Trim().ToLowerInvariant();
        if (cfg.BackTranslation is not ("separate" or "off"))
            throw new InvalidDataException($"back_translation 只能是 separate / off，现在是 {cfg.BackTranslation}");

        var g = cfg.Game;
        CheckSendMode("game.send_mode", g.SendMode = g.SendMode.Trim().ToLowerInvariant());
        foreach (var (app, o) in cfg.Apps)
            if (o.SendMode != null) CheckSendMode($"apps.{app}.send_mode", o.SendMode = o.SendMode.Trim().ToLowerInvariant());
        g.CharIntervalMs = Math.Clamp(g.CharIntervalMs, 0, 200);
        g.FocusDelayMs = Math.Clamp(g.FocusDelayMs, 0, 2000);
        g.DebounceMs = Math.Clamp(g.DebounceMs, 0, 5000);

        var c = cfg.Chat;
        c.IntervalMs = Math.Clamp(c.IntervalMs, 200, 10_000);
        c.OcrScale = Math.Clamp(c.OcrScale, 1, 4);
        c.MaxLines = Math.Clamp(c.MaxLines, 1, 30);
        c.DisplaySeconds = c.DisplaySeconds <= 0 ? 0 : Math.Clamp(c.DisplaySeconds, 3, 3600);
        c.FontSize = Math.Clamp(c.FontSize, 6, 48);
        c.BackgroundAlpha = Math.Clamp(c.BackgroundAlpha, 0, 255);
        c.OverlayPosition = c.OverlayPosition.Trim().ToLowerInvariant();
        if (c.OverlayPosition is not ("above" or "below" or "left" or "right"))
            throw new InvalidDataException($"chat.overlay_position 只能是 above / below / left / right，现在是 {c.OverlayPosition}");
    }

    private static void CheckSendMode(string name, string value)
    {
        if (value is not ("unicode" or "paste"))
            throw new InvalidDataException($"{name} 只能是 unicode / paste，现在是 {value}");
    }

    private static void EnsureDefault(string path, string resource)
    {
        if (File.Exists(path)) return;
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(resource)
                      ?? throw new InvalidOperationException($"missing embedded resource {resource}");
        using var f = File.Create(path);
        s.CopyTo(f);
        Log.Info($"已生成默认文件 {path}");
    }
}

/// <summary>Chat region of a game, relative to the top-left of the game window's client area (physical pixels).</summary>
public sealed class ChatRegion
{
    public int X { get; set; }
    public int Y { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
}

/// <summary>
/// Machine-written state: per-app target language (from /lang/cycle, key "*" = global default),
/// per-app style the user last chose, chat regions per game exe, and whether the chat overlay is on.
/// </summary>
public sealed class StateStore
{
    private readonly object _lock = new();
    private Dictionary<string, string> _targets = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, ChatRegion> _regions = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, string> _styles = new(StringComparer.OrdinalIgnoreCase);
    private bool _chatEnabled;

    private sealed class StateFile
    {
        public Dictionary<string, string> Targets { get; set; } = new();
        /// <summary>Style last chosen per app ("formal" / "casual"), remembered from what the user sent.</summary>
        public Dictionary<string, string> Styles { get; set; } = new();
        public Dictionary<string, ChatRegion> ChatRegions { get; set; } = new();
        public bool ChatEnabled { get; set; }
    }

    public void Load()
    {
        lock (_lock)
        {
            _targets = new(StringComparer.OrdinalIgnoreCase);
            _regions = new(StringComparer.OrdinalIgnoreCase);
            _styles = new(StringComparer.OrdinalIgnoreCase);
            _chatEnabled = false;
            if (!File.Exists(Paths.StateFile)) return;
            try
            {
                var s = JsonSerializer.Deserialize<StateFile>(File.ReadAllText(Paths.StateFile, Encoding.UTF8), ConfigLoader.FileJson);
                if (s == null) return;
                foreach (var kv in s.Targets ?? new()) _targets[kv.Key] = kv.Value;
                foreach (var kv in s.Styles ?? new())
                    if (kv.Value is "formal" or "casual") _styles[kv.Key] = kv.Value;
                foreach (var kv in s.ChatRegions ?? new())
                    if (kv.Value is { Width: > 0, Height: > 0 }) _regions[kv.Key] = kv.Value;
                _chatEnabled = s.ChatEnabled;
            }
            catch (Exception ex)
            {
                Log.Warn($"state.json 读取失败，忽略：{ex.Message}");
            }
        }
    }

    public string? GetTarget(string app)
    {
        lock (_lock) return _targets.TryGetValue(app, out var t) ? t : null;
    }

    public void SetTarget(string app, string code)
    {
        lock (_lock)
        {
            _targets[app] = code;
            Save();
        }
    }

    public string? GetStyle(string app)
    {
        lock (_lock) return _styles.TryGetValue(app, out var s) ? s : null;
    }

    public void SetStyle(string app, string style)
    {
        lock (_lock)
        {
            if (_styles.TryGetValue(app, out var old) && old == style) return;
            _styles[app] = style;
            Save();
        }
    }

    public ChatRegion? GetChatRegion(string app)
    {
        lock (_lock) return _regions.TryGetValue(app, out var r) ? r : null;
    }

    public void SetChatRegion(string app, ChatRegion region)
    {
        lock (_lock)
        {
            _regions[app] = region;
            Save();
        }
    }

    public bool ChatEnabled
    {
        get { lock (_lock) return _chatEnabled; }
        set
        {
            lock (_lock)
            {
                if (_chatEnabled == value) return;
                _chatEnabled = value;
                Save();
            }
        }
    }

    // Caller holds _lock.
    private void Save()
    {
        try
        {
            var file = new StateFile
            {
                Targets = new(_targets), Styles = new(_styles), ChatRegions = new(_regions), ChatEnabled = _chatEnabled,
            };
            var tmp = Paths.StateFile + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(file, ConfigLoader.FileJson), Encoding.UTF8);
            File.Move(tmp, Paths.StateFile, overwrite: true);
        }
        catch (Exception ex)
        {
            Log.Warn($"state.json 写入失败：{ex.Message}");
        }
    }
}
