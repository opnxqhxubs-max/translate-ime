using System.Net;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace TranslatorAgent;

public sealed record TranslateRequest(string? Text, string? TargetLang, string? App, List<string>? History);

public sealed record CycleRequest(string? App);

public sealed record StyleRequest(string? App, string? Style);

public sealed record TranslateResponse(
    string? Formal, string? Casual, string? BackFormal, string? BackCasual,
    string TargetLang, string Style, bool Cached, long ElapsedMs, string? Error, string? Warning,
    string? TargetName = null);

/// <summary>Owns the loaded settings, the translator and the local HTTP server.</summary>
public sealed class AgentHost : IAsyncDisposable
{
    public const string Version = "0.4.0";
    private const int MaxTextLength = 2000;
    private const int MaxHistory = 3;
    private const int MaxHistoryItemLength = 300;

    private volatile Settings _settings;
    private volatile Translator _translator;
    private readonly StateStore _state = new();
    private WebApplication? _web;

    public AgentHost()
    {
        _settings = ConfigLoader.Load();
        _state.Load();
        _translator = new Translator(_settings);
    }

    public Settings Settings => _settings;
    public Translator Translator => _translator;
    public StateStore State => _state;
    public int BoundPort { get; private set; }

    /// <summary>Raised on the calling thread after a successful Reload().</summary>
    public event Action? Reloaded;

    /// <summary>Re-reads config.json, prompt.md and state.json. Returns a note when a restart is needed.</summary>
    public string? Reload()
    {
        var next = ConfigLoader.Load(); // throws on invalid config; old settings stay active
        var old = _translator;
        _settings = next;
        _state.Load();
        _translator = new Translator(next);
        // Requests already in flight keep using the old instance; let them finish before disposing.
        _ = Task.Delay(TimeSpan.FromSeconds(next.Config.Llm.TimeoutSeconds * 2 + 5)).ContinueWith(_ => old.Dispose());
        Log.Info($"配置已重新加载：model={next.Config.Llm.Model} base_url={next.Config.Llm.BaseUrl}");
        if (next.Config.Warmup) _ = _translator.WarmupAsync();
        Reloaded?.Invoke();
        return next.Config.Port != BoundPort ? $"端口改成了 {next.Config.Port}，重启程序后才会生效。" : null;
    }

    public async Task StartAsync()
    {
        var port = _settings.Config.Port;
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
        {
            Args = [],
            ContentRootPath = AppContext.BaseDirectory,
        });
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(o => o.Listen(IPAddress.Loopback, port));
        builder.Services.ConfigureHttpJsonOptions(o =>
        {
            o.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower;
            o.SerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
            o.SerializerOptions.Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping;
        });

        var web = builder.Build();
        web.MapGet("/health", Health);
        web.MapPost("/translate", Translate);
        web.MapPost("/lang/cycle", Cycle);
        web.MapPost("/style", StyleEndpoint);

        await web.StartAsync();
        _web = web;
        BoundPort = port;
        Log.Info($"TranslatorAgent {Version} 已启动：http://127.0.0.1:{port}  配置目录：{Paths.Dir}");
        if (_settings.Config.Warmup) _ = _translator.WarmupAsync();
    }

    public async ValueTask DisposeAsync()
    {
        if (_web != null)
        {
            await _web.StopAsync();
            await _web.DisposeAsync();
        }
        _translator.Dispose();
    }

    // ---- endpoints ------------------------------------------------------------------------------

    private IResult Health()
    {
        var c = _settings.Config;
        return Results.Json(new { ok = true, version = Version, model = c.Llm.Model, base_url = c.Llm.BaseUrl, port = BoundPort });
    }

    private async Task<IResult> Translate(TranslateRequest? req, HttpContext http)
    {
        if (req == null || string.IsNullOrWhiteSpace(req.Text))
            return Results.Json(new { error = "text 不能为空" }, statusCode: 400);
        var text = req.Text.Trim();
        if (text.Length > MaxTextLength)
            return Results.Json(new { error = $"text 太长（最多 {MaxTextLength} 字）" }, statusCode: 400);

        try
        {
            return Results.Json(await TranslateAsync(text, req.App, req.TargetLang, req.History ?? [], http.RequestAborted));
        }
        catch (OperationCanceledException) when (http.RequestAborted.IsCancellationRequested)
        {
            Log.Info($"translate 被客户端取消 app={NormalizeApp(req.App)}");
            return Results.Empty;
        }
    }

    private IResult Cycle(CycleRequest? req)
    {
        var next = CycleLanguage(req?.App);
        return Results.Json(new { target_lang = next.Code, name = next.Name });
    }

    // ---- shared by the HTTP endpoints and game mode ----------------------------------------------

    /// <summary>Translate for an app (target language resolved per app unless given). Never throws except on cancel.</summary>
    public async Task<TranslateResponse> TranslateAsync(string text, string? app, string? targetLang,
                                                        IReadOnlyList<string> history, CancellationToken ct)
    {
        var settings = _settings;
        var translator = _translator;
        app = NormalizeApp(app);
        var lang = settings.FindLanguage(string.IsNullOrWhiteSpace(targetLang) ? ResolveTarget(settings, app) : targetLang.Trim());
        var style = StyleFor(app);
        var hist = history
            .Where(h => !string.IsNullOrWhiteSpace(h))
            .TakeLast(MaxHistory)
            .Select(h => Translator.Truncate(h.Trim(), MaxHistoryItemLength))
            .ToList();

        var o = await translator.TranslateAsync(text, lang, hist, ct);

        var what = ShouldLogText(settings)
            ? $" text=\"{text}\" => \"{o.Result?.Formal}\" / \"{o.Result?.Casual}\""
            : $" len={text.Length}";
        if (o.Error != null)
            Log.Warn($"translate 失败 app={app} lang={lang.Code} {o.ElapsedMs}ms{what} error={o.Error}");
        else
            Log.Info($"translate app={app} lang={lang.Code} cached={o.Cached} {o.ElapsedMs}ms{what}" +
                     (o.Warning != null ? $" warning={o.Warning}" : ""));

        var r = o.Result;
        return new TranslateResponse(r?.Formal, r?.Casual, r?.BackFormal, r?.BackCasual,
                                     lang.Code, style, o.Cached, o.ElapsedMs, o.Error, o.Warning, lang.Name);
    }

    /// <summary>Moves the app to the next language in the list and remembers it in state.json.</summary>
    public LanguageOption CycleLanguage(string? app)
    {
        var settings = _settings;
        app = NormalizeApp(app);
        var current = ResolveTarget(settings, app);
        var langs = settings.Config.Languages;
        var idx = langs.FindIndex(l => string.Equals(l.Code, current, StringComparison.OrdinalIgnoreCase));
        var next = langs[(idx + 1) % langs.Count]; // idx == -1 (unknown) -> first language
        _state.SetTarget(app, next.Code);
        Log.Info($"lang/cycle app={app} {current} -> {next.Code}");
        return next;
    }

    public LanguageOption TargetFor(string? app) => _settings.FindLanguage(ResolveTarget(_settings, NormalizeApp(app)));

    /// <summary>Default style for an app: what the user last sent there (state.json), else config.</summary>
    public string StyleFor(string? app)
    {
        var a = NormalizeApp(app);
        return _state.GetStyle(a) ?? _settings.StyleFor(a);
    }

    /// <summary>Remembers the style the user actually sent in an app (IME commit or game popup).</summary>
    public void RememberStyle(string? app, string style)
    {
        if (style is not ("formal" or "casual")) return;
        var a = NormalizeApp(app);
        if (_state.GetStyle(a) == style) return;
        _state.SetStyle(a, style);
        Log.Info($"style app={a} -> {style}");
    }

    private IResult StyleEndpoint(StyleRequest? req)
    {
        if (req?.Style is not ("formal" or "casual"))
            return Results.Json(new { error = "style 只能是 formal 或 casual" }, statusCode: 400);
        RememberStyle(req.App, req.Style);
        return Results.Json(new { style = req.Style });
    }

    /// <summary>Tray toggle "记录原文" (not saved); null = config.json log_text.</summary>
    public static volatile object? LogTextOverride;

    public static bool ShouldLogText(Settings s) => LogTextOverride is bool b ? b : s.Config.LogText;

    // ---- helpers --------------------------------------------------------------------------------

    /// <summary>"" or missing app means the global default, stored under "*".</summary>
    private static string NormalizeApp(string? app) =>
        string.IsNullOrWhiteSpace(app) ? "*" : app.Trim().ToLowerInvariant();

    /// <summary>state[app] -> config.apps[app].target -> state["*"] -> default_target.</summary>
    private string ResolveTarget(Settings s, string app) =>
        _state.GetTarget(app)
        ?? s.AppOptionsFor(app)?.Target
        ?? (app == "*" ? null : _state.GetTarget("*"))
        ?? s.Config.DefaultTarget;
}
