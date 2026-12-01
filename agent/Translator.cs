using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace TranslatorAgent;

public sealed record TranslateResult(string Formal, string Casual, string? BackFormal, string? BackCasual);

/// <param name="Warning">Non-fatal problem, e.g. back-translation failed but the translation itself is fine.</param>
public sealed record TranslateOutcome(TranslateResult? Result, string? Error, string? Warning, bool Cached, long ElapsedMs);

/// <summary>
/// Calls an OpenAI-compatible chat endpoint. Step 1 translates (formal + casual). Step 2 (optional)
/// back-translates both into Chinese in a separate call that never sees the source text, so the
/// back-translation reflects what the translation actually says instead of echoing the original.
/// </summary>
public sealed partial class Translator : IDisposable
{
    private static readonly string[] TranslateFields = ["formal", "casual"];
    private static readonly string[] BackFields = ["a", "b"];

    private readonly Settings _settings;
    private readonly HttpClient _http;
    private readonly LruCache<string, TranslateResult> _cache;

    public Translator(Settings settings)
    {
        _settings = settings;
        var llm = settings.Config.Llm;
        var handler = new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            AutomaticDecompression = DecompressionMethods.All,
        };
        switch (llm.Proxy.Trim())
        {
            case "":
                handler.UseProxy = false; // direct: never route 127.0.0.1 through Clash etc.
                break;
            case "system":
                handler.UseProxy = true;
                break;
            default:
                handler.UseProxy = true;
                handler.Proxy = new WebProxy(llm.Proxy.Trim());
                break;
        }
        _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(llm.TimeoutSeconds) };
        _cache = new LruCache<string, TranslateResult>(settings.Config.CacheSize);
    }

    public void Dispose() => _http.Dispose();

    public async Task<TranslateOutcome> TranslateAsync(string text, LanguageOption lang, IReadOnlyList<string> history,
                                                       CancellationToken ct)
    {
        var cfg = _settings.Config;
        var sw = Stopwatch.StartNew();
        var historyKey = history.Count == 0 ? "" : string.Join('\u0002', history);
        var key = string.Join('\u0001', text, lang.Code, cfg.Llm.Model, _settings.PromptHash, cfg.BackTranslation, historyKey);
        if (_cache.TryGet(key, out var hit))
            return new TranslateOutcome(hit, null, null, true, sw.ElapsedMilliseconds);

        // Step 1: translate.
        var system = Fill(_settings.PromptTemplate, lang);
        var (t, err) = await AskJsonAsync(system, BuildUserMessage(text, history), TranslateFields, ct);
        if (t == null)
            return new TranslateOutcome(null, err, null, false, sw.ElapsedMilliseconds);
        var formal = NonEmpty(t["formal"], t["casual"]);
        var casual = NonEmpty(t["casual"], t["formal"]);
        if (formal.Length == 0)
            return new TranslateOutcome(null, "模型返回的 formal 和 casual 都是空的", null, false, sw.ElapsedMilliseconds);

        if (!_settings.BackEnabled)
        {
            var r = new TranslateResult(formal, casual, null, null);
            _cache.Set(key, r);
            return new TranslateOutcome(r, null, null, false, sw.ElapsedMilliseconds);
        }

        // Step 2: back-translate both versions without showing the model the Chinese source.
        var backInput = new JsonObject { ["a"] = formal, ["b"] = casual }.ToJsonString(Json.Relaxed);
        var (b, backErr) = await AskJsonAsync(Fill(_settings.BackPromptTemplate, lang), backInput, BackFields, ct);
        if (b == null)
        {
            // The translation is still usable; don't cache so the back-translation is retried next time.
            return new TranslateOutcome(new TranslateResult(formal, casual, "", ""), null, $"回译失败：{backErr}",
                                        false, sw.ElapsedMilliseconds);
        }
        var result = new TranslateResult(formal, casual, b["a"], b["b"]);
        _cache.Set(key, result);
        return new TranslateOutcome(result, null, null, false, sw.ElapsedMilliseconds);
    }

    /// <summary>Tiny request so the model is resident before the first real keystroke.</summary>
    public async Task WarmupAsync()
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var body = BaseBody("你是翻译引擎。", "你好", maxTokens: 1);
            using var req = BuildRequest(body);
            using var resp = await _http.SendAsync(req);
            Log.Info($"预热 {_settings.Config.Llm.Model}：HTTP {(int)resp.StatusCode}，{sw.ElapsedMilliseconds} ms");
        }
        catch (Exception ex)
        {
            Log.Warn($"预热失败（{sw.ElapsedMilliseconds} ms）：{ex.Message}");
        }
    }

    // ---- prompt -------------------------------------------------------------------------------

    private static string Fill(string template, LanguageOption lang) => template.Replace("{target_lang}", lang.PromptName);

    internal static string BuildUserMessage(string text, IReadOnlyList<string> history)
    {
        if (history.Count == 0) return text;
        var sb = new StringBuilder();
        sb.Append("history（之前发出的译文，只用来保持语气一致，不要翻译）：\n");
        foreach (var h in history) sb.Append("- ").Append(h).Append('\n');
        sb.Append("\n要翻译的中文：\n").Append(text);
        return sb.ToString();
    }

    private static string NonEmpty(string a, string b) => a.Length > 0 ? a : b;

    // ---- HTTP -----------------------------------------------------------------------------------

    /// <summary>One chat call that must return a JSON object with the given string fields. Retries once on bad JSON.</summary>
    private async Task<(Dictionary<string, string>? Fields, string? Error)> AskJsonAsync(
        string system, string user, string[] fields, CancellationToken ct)
    {
        var props = new JsonObject();
        foreach (var f in fields) props[f] = new JsonObject { ["type"] = "string" };
        string? parseError = null;
        for (var attempt = 1; attempt <= 2; attempt++)
        {
            var (content, error) = await ChatAsync(system, user, props, _settings.Config.Llm.MaxTokens, ct);
            if (content == null) return (null, error);
            var parsed = ParseFields(content, fields, out parseError);
            if (parsed != null) return (parsed, null);
            var sample = AgentHost.ShouldLogText(_settings)
                ? $"；输出前 200 字：{Truncate(content, 200)}"
                : $"；输出长度 {content.Length}";
            Log.Warn($"第 {attempt} 次解析失败：{parseError}{sample}");
        }
        return (null, $"模型输出无法解析：{parseError}");
    }

    /// <summary>Short, actionable reason for an LLM HTTP error (OpenAI-compatible status codes).</summary>
    private static string DescribeHttpError(int status, LlmOptions llm) => status switch
    {
        401 => $"API key 无效（检查环境变量 {llm.ApiKeyEnv}）",
        402 => "账户余额不足，请到模型平台充值",
        403 => "没有权限使用这个模型（HTTP 403）",
        404 => $"模型或地址不对：{llm.Model} @ {llm.BaseUrl}",
        408 => "模型服务超时（HTTP 408）",
        422 or 400 => $"请求被模型服务拒绝（HTTP {status}，详情见 agent.log）",
        429 => "请求太频繁或额度用完（HTTP 429），稍后再试",
        >= 500 => $"模型服务暂时出错（HTTP {status}），稍后再试",
        _ => $"模型服务返回 HTTP {status}（详情见 agent.log）",
    };

    /// <summary>One HTTP round trip. Returns the message content, or an error description.</summary>
    private async Task<(string? Content, string? Error)> ChatAsync(string system, string user, JsonObject schemaProps,
                                                                   int maxTokens, CancellationToken ct)
    {
        var llm = _settings.Config.Llm;
        try
        {
            var body = BaseBody(system, user, maxTokens);
            AddResponseFormat(body, schemaProps);
            using var req = BuildRequest(body);
            using var resp = await _http.SendAsync(req, ct);
            var raw = await resp.Content.ReadAsStringAsync(ct);
            if (!resp.IsSuccessStatusCode)
            {
                // the full body goes to the log; the IME shows a short reason
                Log.Warn($"LLM 返回 HTTP {(int)resp.StatusCode}：{Truncate(raw, 500)}");
                return (null, DescribeHttpError((int)resp.StatusCode, llm));
            }
            var content = ExtractContent(raw);
            if (content == null)
            {
                if (AgentHost.ShouldLogText(_settings))
                    Log.Warn($"LLM 响应格式异常：{Truncate(raw, 300)}");
                else
                    Log.Warn($"LLM 响应格式异常（长度 {raw.Length}）");
                throw new FormatException("响应缺少 choices[0].message.content");
            }
            return (content, null);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return (null, $"LLM 超时（{llm.TimeoutSeconds} 秒）");
        }
        catch (HttpRequestException ex)
        {
            return (null, $"连接 LLM 失败：{ex.Message}");
        }
        catch (FormatException ex)
        {
            return (null, $"LLM 响应格式不对：{ex.Message}");
        }
        catch (InvalidOperationException ex)
        {
            return (null, $"LLM 地址配置有误：{ex.Message}");
        }
        catch (MissingApiKeyException ex)
        {
            return (null, ex.Message);
        }
    }

    // ---- incoming chat lines (chat overlay) ------------------------------------------------------

    /// <summary>
    /// Translates OCR'd chat lines into targetName (e.g. 简体中文) in one call. Cached per line, so repeated
    /// lines cost nothing. On a count mismatch the unmatched lines come back as null.
    /// </summary>
    public async Task<(string?[] Lines, int Cached, string? Error)> TranslateLinesAsync(
        IReadOnlyList<string> lines, string targetName, CancellationToken ct)
    {
        var cfg = _settings.Config;
        var result = new string?[lines.Count];
        var missing = new List<int>();
        for (var i = 0; i < lines.Count; i++)
        {
            if (_cache.TryGet(LineKey(lines[i], targetName), out var hit)) result[i] = hit.Casual;
            else missing.Add(i);
        }
        var cached = lines.Count - missing.Count;
        if (missing.Count == 0) return (result, cached, null);

        var system = _settings.IncomingPromptTemplate.Replace("{target_lang}", targetName);
        var input = new JsonObject
        {
            ["lines"] = new JsonArray(missing.Select(i => (JsonNode)JsonValue.Create(lines[i])!).ToArray()),
        }.ToJsonString(Json.Relaxed);
        var props = new JsonObject { ["t"] = new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string" } } };
        var maxTokens = ComputeBatchMaxTokens(cfg.Llm.MaxTokens, missing.Count);

        string? error = null;
        for (var attempt = 1; attempt <= 2; attempt++)
        {
            var (content, err) = await ChatAsync(system, input, props, maxTokens, ct);
            if (content == null) return (result, cached, err);
            var t = ParseLines(content, out error);
            if (t == null)
            {
                var sample = AgentHost.ShouldLogText(_settings)
                    ? $"；输出前 200 字：{Truncate(content, 200)}"
                    : $"；输出长度 {content.Length}";
                Log.Warn($"聊天翻译第 {attempt} 次解析失败：{error}{sample}");
                continue;
            }
            if (t.Count != missing.Count)
                Log.Warn($"聊天翻译行数不一致：发出 {missing.Count} 行，收到 {t.Count} 行");
            for (var k = 0; k < missing.Count && k < t.Count; k++)
            {
                var i = missing[k];
                if (t[k].Length == 0) continue;
                result[i] = t[k];
                // Only cache when counts line up; otherwise lines may be misaligned.
                if (t.Count == missing.Count)
                    _cache.Set(LineKey(lines[i], targetName), new TranslateResult(t[k], t[k], null, null));
            }
            return (result, cached, null);
        }
        return (result, cached, $"模型输出无法解析：{error}");
    }

    internal static int ComputeBatchMaxTokens(int configuredMaxTokens, int missingCount)
    {
        const int cap = 4000;
        var floor = Math.Clamp(configuredMaxTokens, 64, cap);
        return Math.Clamp(150 + 120 * missingCount, floor, cap);
    }

    private string LineKey(string line, string target) =>
        string.Join('\u0001', "in", line, target, _settings.Config.Llm.Model, _settings.IncomingPromptHash);

    internal static List<string>? ParseLines(string content, out string? error)
    {
        using var doc = ParseJsonObject(content, out error);
        if (doc == null) return null;
        if (!doc.RootElement.TryGetProperty("t", out var arr) || arr.ValueKind != JsonValueKind.Array)
        {
            error = "缺少数组字段 t";
            return null;
        }
        return arr.EnumerateArray()
                  .Select(e => e.ValueKind == JsonValueKind.String ? e.GetString()?.Trim() ?? "" : "")
                  .ToList();
    }

    private sealed class MissingApiKeyException(string message) : Exception(message);

    private JsonObject BaseBody(string system, string user, int maxTokens)
    {
        var llm = _settings.Config.Llm;
        var body = new JsonObject
        {
            ["model"] = llm.Model,
            ["messages"] = new JsonArray(
                new JsonObject { ["role"] = "system", ["content"] = system },
                new JsonObject { ["role"] = "user", ["content"] = user }),
            ["temperature"] = llm.Temperature,
            ["max_tokens"] = maxTokens,
            ["stream"] = false,
        };
        if (llm.ExtraBody != null)
            foreach (var kv in llm.ExtraBody)
                body[kv.Key] = kv.Value?.DeepClone();
        return body;
    }

    private void AddResponseFormat(JsonObject body, JsonObject props)
    {
        switch (_settings.Config.Llm.ResponseFormat)
        {
            case "json_schema":
                var fields = props.Select(kv => kv.Key).ToArray();
                body["response_format"] = new JsonObject
                {
                    ["type"] = "json_schema",
                    ["json_schema"] = new JsonObject
                    {
                        ["name"] = "result",
                        ["strict"] = true,
                        ["schema"] = new JsonObject
                        {
                            ["type"] = "object",
                            ["properties"] = props.DeepClone(), // props is reused on retry; a node can have one parent
                            ["required"] = new JsonArray(fields.Select(f => (JsonNode)JsonValue.Create(f)!).ToArray()),
                            ["additionalProperties"] = false,
                        },
                    },
                };
                break;
            case "json_object":
                body["response_format"] = new JsonObject { ["type"] = "json_object" };
                break;
        }
    }

    private HttpRequestMessage BuildRequest(JsonObject body)
    {
        var llm = _settings.Config.Llm;
        var req = new HttpRequestMessage(HttpMethod.Post, llm.BaseUrl.TrimEnd('/') + "/chat/completions")
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        if (!string.IsNullOrWhiteSpace(llm.ApiKeyEnv))
        {
            var key = Environment.GetEnvironmentVariable(llm.ApiKeyEnv.Trim());
            if (string.IsNullOrEmpty(key))
            {
                req.Dispose();
                throw new MissingApiKeyException($"环境变量 {llm.ApiKeyEnv} 没有设置（api_key_env）");
            }
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        }
        return req;
    }

    private static string? ExtractContent(string raw)
    {
        try
        {
            using var doc = JsonDocument.Parse(raw);
            var msg = doc.RootElement.GetProperty("choices")[0].GetProperty("message");
            return msg.TryGetProperty("content", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() ?? "" : "";
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or IndexOutOfRangeException or InvalidOperationException)
        {
            return null;
        }
    }

    // ---- parsing --------------------------------------------------------------------------------

    [GeneratedRegex("<think>.*?</think>", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex ThinkBlock();

    [GeneratedRegex("<think>.*$", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex UnclosedThinkBlock();

    /// <summary>Extracts and parses the first valid JSON object after stripping think blocks.</summary>
    private static JsonDocument? ParseJsonObject(string content, out string? error)
    {
        error = null;
        var s = UnclosedThinkBlock().Replace(ThinkBlock().Replace(content, ""), "");
        int a = s.IndexOf('{'), b = s.LastIndexOf('}');
        if (a < 0 || b <= a)
        {
            error = "输出里没有 JSON 对象";
            return null;
        }
        try
        {
            return JsonDocument.Parse(s[a..(b + 1)]);
        }
        catch (JsonException firstEx)
        {
            // Fallback: scan balanced top-level {...} blocks (handles prose containing stray braces).
            var depth = 0;
            var inString = false;
            var escape = false;
            var start = -1;
            for (var i = 0; i < s.Length; i++)
            {
                var ch = s[i];
                if (inString)
                {
                    if (escape) escape = false;
                    else if (ch == '\\') escape = true;
                    else if (ch == '"') inString = false;
                    continue;
                }
                if (ch == '"') { inString = true; continue; }
                if (ch == '{')
                {
                    if (depth == 0) start = i;
                    depth++;
                }
                else if (ch == '}' && depth > 0)
                {
                    depth--;
                    if (depth == 0 && start >= 0)
                    {
                        try { return JsonDocument.Parse(s[start..(i + 1)]); }
                        catch (JsonException) { /* keep looking */ }
                        start = -1;
                    }
                }
            }
            error = $"JSON 解析失败：{firstEx.Message}";
            return null;
        }
    }

    /// <summary>Finds the JSON object in the model output (ignoring think blocks / code fences) and reads string fields.</summary>
    internal static Dictionary<string, string>? ParseFields(string content, string[] fields, out string? error)
    {
        using var doc = ParseJsonObject(content, out error);
        if (doc == null) return null;
        var root = doc.RootElement;
        var result = new Dictionary<string, string>();
        foreach (var f in fields)
            result[f] = root.TryGetProperty(f, out var v) && v.ValueKind == JsonValueKind.String
                ? v.GetString()?.Trim() ?? ""
                : "";
        if (result.Values.All(v => v.Length == 0))
        {
            error = "所有字段都是空的";
            return null;
        }
        return result;
    }

    internal static string Truncate(string s, int n) => s.Length <= n ? s : s[..n] + "…";
}

internal static class Json
{
    public static readonly JsonSerializerOptions Relaxed = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };
}

/// <summary>Small thread-safe LRU cache.</summary>
public sealed class LruCache<TKey, TValue> where TKey : notnull
{
    private readonly int _capacity;
    private readonly Dictionary<TKey, LinkedListNode<(TKey Key, TValue Value)>> _map = new();
    private readonly LinkedList<(TKey Key, TValue Value)> _order = new();
    private readonly object _lock = new();

    public LruCache(int capacity) => _capacity = capacity;

    public bool TryGet(TKey key, out TValue value)
    {
        lock (_lock)
        {
            if (_map.TryGetValue(key, out var node))
            {
                _order.Remove(node);
                _order.AddFirst(node);
                value = node.Value.Value;
                return true;
            }
        }
        value = default!;
        return false;
    }

    public void Set(TKey key, TValue value)
    {
        if (_capacity <= 0) return;
        lock (_lock)
        {
            if (_map.TryGetValue(key, out var existing))
            {
                _order.Remove(existing);
                _map.Remove(key);
            }
            _map[key] = _order.AddFirst((key, value));
            while (_map.Count > _capacity)
            {
                var last = _order.Last!;
                _order.RemoveLast();
                _map.Remove(last.Value.Key);
            }
        }
    }
}
