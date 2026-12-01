using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using System.Text.RegularExpressions;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace TranslatorAgent;

/// <summary>
/// Chat overlay pipeline (SPEC §5.1): while a game with a saved chat region is in front, screenshot the region
/// (BitBlt of the screen, never the game's own DC), OCR it with Windows.Media.Ocr, find lines not seen before,
/// translate them into Chinese and hand them to the overlay.
/// </summary>
internal sealed partial class ChatWatcher : IDisposable
{
    // OCR noise vs. a genuinely different message ("rush A" / "rush B") can't be told apart on short lines,
    // so only long lines get fuzzy matching, and only for a few differing characters.
    private const double SameLineThreshold = 0.85;
    private const int FuzzyMinLength = 16;      // shorter normalized lines must match exactly
    private const int RecentFrameCount = 4;     // ~3 s of history for the frame diff at 800 ms
    private const int LongLineLength = 20;      // lines this long are not shown twice within LongLineMemory
    private static readonly TimeSpan LongLineMemory = TimeSpan.FromMinutes(2);
    private const int MaxBatch = 12;

    private readonly AgentHost _host;
    private readonly ChatOverlay _overlay;
    private readonly Func<bool> _popupOpen;
    private readonly CancellationTokenSource _stop = new();
    private readonly Dictionary<string, OcrEngine> _engines = new(StringComparer.OrdinalIgnoreCase);
    private List<string> _prevRawKeys = new();             // keys of the previous OCR frame (stability check)
    private bool _hasUnconfirmed;                          // last frame had lines waiting for a second sighting
    private readonly Queue<List<string>> _recentFrames = new(); // confirmed keys of the last few frames
    private readonly Dictionary<string, DateTime> _shownLong = new(); // long lines already shown, by key
    private List<string> _lastLines = new();              // last OCR result (reused while the screen is unchanged)
    private readonly List<string> _queue = new();         // lines waiting for translation
    private readonly object _queueLock = new();
    private CancellationTokenSource? _batchCts;
    private long _generation;
    private bool _translating;
    private IntPtr _lastWindow;
    private string? _lastApp;
    private ulong _lastHash;
    private bool _blackWarned;
    private string? _lastOcrError;

    public ChatWatcher(AgentHost host, ChatOverlay overlay, Func<bool> popupOpen)
    {
        _host = host;
        _overlay = overlay;
        _popupOpen = popupOpen;
        _host.Reloaded += OnConfigReloaded;
        _ = Task.Run(LoopAsync);
    }

    private void OnConfigReloaded()
    {
        lock (_queueLock)
        {
            _engines.Clear();
            _lastOcrError = null;
        }
    }

    public void Dispose()
    {
        _host.Reloaded -= OnConfigReloaded;
        CancellationTokenSource? batchCts;
        lock (_queueLock)
        {
            _generation++;
            batchCts = _batchCts;
            _batchCts = null;
        }
        if (batchCts != null)
        {
            try { batchCts.Cancel(); } catch (ObjectDisposedException) { }
            batchCts.Dispose();
        }
        _stop.Cancel();
    }

    /// <summary>Forget everything seen so far (after enabling or re-selecting the region).</summary>
    public void Reset()
    {
        CancellationTokenSource? batchCts;
        lock (_queueLock)
        {
            _generation++;
            _queue.Clear();
            _prevRawKeys = new();
            _hasUnconfirmed = false;
            _recentFrames.Clear();
            _shownLong.Clear();
            _lastLines = new();
            _lastHash = 0;
            _blackWarned = false;
            _lastOcrError = null;
            batchCts = _batchCts;
            _batchCts = null;
        }
        if (batchCts != null)
        {
            try { batchCts.Cancel(); } catch (ObjectDisposedException) { }
            batchCts.Dispose();
        }
    }

    private async Task LoopAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                await TickAsync();
            }
            catch (Exception ex)
            {
                Log.Error($"聊天翻译循环出错：{ex}");
            }
            try { await Task.Delay(_host.Settings.Config.Chat.IntervalMs, _stop.Token); }
            catch (OperationCanceledException) { return; }
        }
    }

    private async Task TickAsync()
    {
        // Off: do nothing; the overlay hides itself once its last message expires.
        if (!_host.State.ChatEnabled) return;
        if (_popupOpen()) return; // the user is typing over the game; keep the overlay as it is

        var fg = Native.GetForegroundWindow();
        if (fg == IntPtr.Zero || WindowInfo.IsOwnWindow(fg)) return;
        string? app;
        long gen;
        lock (_queueLock)
        {
            gen = _generation;
            if (fg != _lastWindow)
            {
                _lastWindow = fg;
                _lastApp = WindowInfo.ExeName(fg);
                _lastHash = 0;
            }
            app = _lastApp;
        }
        var region = app == null ? null : _host.State.GetChatRegion(app);
        if (region == null || Native.IsIconic(fg))
        {
            Ui(() => _overlay.HideForGame());
            return;
        }

        var origin = WindowInfo.ClientOrigin(fg);
        var rect = new Rectangle(origin.X + region.X, origin.Y + region.Y, region.Width, region.Height);
        Ui(() => _overlay.SetAnchor(rect, gameInFront: true));

        using var shot = Capture(rect);
        var (hash, black) = Fingerprint(shot);
        if (black)
        {
            bool warn;
            lock (_queueLock)
            {
                warn = !_blackWarned;
                _blackWarned = true;
            }
            if (warn)
            {
                Log.Warn($"聊天区域截图是黑的 app={app}");
                Ui(() => _overlay.ShowStatus("截到的是黑屏：游戏可能是独占全屏，请改成无边框窗口模式。", isError: true, seconds: 8));
            }
            return;
        }
        List<string> lines;
        bool reuseLast;
        lock (_queueLock)
        {
            if (gen != _generation) return;
            reuseLast = hash == _lastHash;
            if (reuseLast)
            {
                if (!_hasUnconfirmed) return;
                lines = new List<string>(_lastLines);
            }
            else
            {
                _lastHash = hash;
                lines = [];
            }
        }
        if (!reuseLast)
        {
            var engine = EngineFor(_host.Settings.OcrLanguageFor(app!));
            if (engine == null) return;
            lines = await RecognizeAsync(engine, shot, _host.Settings.Config.Chat.OcrScale);
            lock (_queueLock)
            {
                if (gen != _generation) return;
                _lastLines = lines;
            }
            if (_host.Settings.Config.Chat.Debug)
            {
                try { shot.Save(Path.Combine(Paths.Dir, "chat-capture.png"), ImageFormat.Png); } catch { /* best effort */ }
                Log.Info($"chat ocr rect={rect} lines={lines.Count}: " + string.Join(" | ", lines.Select(l => $"\"{l}\"")));
            }
        }
        var fresh = PickNewLines(lines, gen);
        if (fresh.Count == 0) return;
        lock (_queueLock)
        {
            if (gen != _generation) return;
            _queue.AddRange(fresh);
        }
        _ = PumpAsync();
    }

    // ---- capture & OCR ---------------------------------------------------------------------------

    private static Bitmap Capture(Rectangle rect)
    {
        var bmp = new Bitmap(rect.Width, rect.Height, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.CopyFromScreen(rect.Location, Point.Empty, rect.Size, CopyPixelOperation.SourceCopy);
        return bmp;
    }

    /// <summary>Cheap hash of a pixel sample, plus whether the whole image is (near) black.</summary>
    private static unsafe (ulong Hash, bool Black) Fingerprint(Bitmap bmp)
    {
        var data = bmp.LockBits(new Rectangle(Point.Empty, bmp.Size), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            ulong h = 14695981039346656037UL;
            var maxLuma = 0;
            var p = (byte*)data.Scan0;
            for (var y = 0; y < bmp.Height; y += 2)
            {
                var row = (uint*)(p + y * data.Stride);
                for (var x = 0; x < bmp.Width; x += 2)
                {
                    var px = row[x];
                    // Drop the low bits so faint background shimmer behind a transparent chat box doesn't count.
                    h = (h ^ (px & 0xF0F0F0)) * 1099511628211UL;
                    var luma = (int)(((px >> 16) & 0xFF) + ((px >> 8) & 0xFF) + (px & 0xFF));
                    if (luma > maxLuma) maxLuma = luma;
                }
            }
            return (h, maxLuma < 24);
        }
        finally
        {
            bmp.UnlockBits(data);
        }
    }

    private OcrEngine? EngineFor(string tag)
    {
        lock (_queueLock)
        {
            if (_engines.TryGetValue(tag, out var cached)) return cached;
        }
        OcrEngine? engine = null;
        try
        {
            engine = OcrEngine.TryCreateFromLanguage(new Windows.Globalization.Language(tag));
        }
        catch (Exception ex)
        {
            Log.Warn($"创建 OCR 引擎 {tag} 失败：{ex.Message}");
        }
        if (engine != null)
        {
            lock (_queueLock) _engines[tag] = engine;
            return engine;
        }
        var installed = string.Join(", ", OcrEngine.AvailableRecognizerLanguages.Select(l => l.LanguageTag));
        var msg = $"没有安装 {tag} 的 OCR 语言包（已安装：{installed}）。可以在 config.json 的 chat.ocr_language 里改，或者安装对应语言。";
        bool shouldNotify;
        lock (_queueLock)
        {
            shouldNotify = msg != _lastOcrError;
            _lastOcrError = msg;
        }
        if (shouldNotify)
        {
            Log.Warn(msg);
            Ui(() => _overlay.ShowStatus(msg, isError: true, seconds: 10));
        }
        return null;
    }

    private static async Task<List<string>> RecognizeAsync(OcrEngine engine, Bitmap shot, double scale)
    {
        using var big = Upscale(shot, scale);
        var data = big.LockBits(new Rectangle(Point.Empty, big.Size), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        byte[] bytes;
        try
        {
            bytes = new byte[data.Stride * big.Height];
            System.Runtime.InteropServices.Marshal.Copy(data.Scan0, bytes, 0, bytes.Length);
        }
        finally
        {
            big.UnlockBits(data);
        }
        using var sb = SoftwareBitmap.CreateCopyFromBuffer(bytes.AsBuffer(), BitmapPixelFormat.Bgra8, big.Width, big.Height,
                                                           BitmapAlphaMode.Ignore);
        var result = await engine.RecognizeAsync(sb);
        var words = result.Lines.SelectMany(l => l.Words)
                          .Select(w => new OcrBox(w.Text, w.BoundingRect.X, w.BoundingRect.Y, w.BoundingRect.Width, w.BoundingRect.Height))
                          .ToList();
        return GroupIntoRows(words);
    }

    internal readonly record struct OcrBox(string Text, double X, double Y, double W, double H);

    /// <summary>
    /// Rebuilds visual rows from word boxes. Windows OCR sometimes reads neatly aligned chat ("[Team] Name: msg"
    /// on every line) as a table and returns one "line" per column; grouping words by vertical position
    /// gives back the real chat lines.
    /// </summary>
    internal static List<string> GroupIntoRows(List<OcrBox> words)
    {
        if (words.Count == 0) return [];
        var heights = words.Select(w => w.H).Order().ToList();
        var tolerance = heights[heights.Count / 2] * 0.5;
        var rows = new List<(double Cy, List<OcrBox> Words)>();
        foreach (var w in words.OrderBy(w => w.Y + w.H / 2))
        {
            var cy = w.Y + w.H / 2;
            if (rows.Count > 0 && Math.Abs(cy - rows[^1].Cy) <= tolerance)
            {
                var row = rows[^1];
                row.Words.Add(w);
                rows[^1] = (row.Words.Average(x => x.Y + x.H / 2), row.Words);
            }
            else
            {
                rows.Add((cy, new List<OcrBox> { w }));
            }
        }
        return rows.Select(r => CleanLine(string.Join(' ', r.Words.OrderBy(w => w.X).Select(w => w.Text))))
                   .Where(t => t.Length > 0)
                   .ToList();
    }

    internal static Size ComputeUpscaleSize(Size src, double scale, int maxDim)
    {
        var maxSide = Math.Max(src.Width, src.Height);
        var effectiveScale = maxSide > 0 && maxDim > 0 ? Math.Min(scale, (double)maxDim / maxSide) : scale;
        effectiveScale = Math.Max(0.1, effectiveScale);
        var w = Math.Clamp((int)Math.Round(src.Width * effectiveScale), 1, maxDim);
        var h = Math.Clamp((int)Math.Round(src.Height * effectiveScale), 1, maxDim);
        return new Size(w, h);
    }

    private static Bitmap Upscale(Bitmap src, double scale)
    {
        var maxDim = (int)Math.Min(int.MaxValue, OcrEngine.MaxImageDimension);
        var sz = ComputeUpscaleSize(src.Size, scale, maxDim > 0 ? maxDim : 4096);
        var dst = new Bitmap(sz.Width, sz.Height, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(dst);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.DrawImage(src, new Rectangle(0, 0, sz.Width, sz.Height));
        return dst;
    }

    // Windows OCR puts spaces between CJK characters; glue them back together.
    [GeneratedRegex(@"(?<=[぀-ヿ㐀-鿿가-힯])\s+(?=[぀-ヿ㐀-鿿가-힯])")]
    private static partial Regex CjkGap();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    internal static string CleanLine(string s) => Spaces().Replace(CjkGap().Replace(s, ""), " ").Trim();

    // ---- new-line detection ----------------------------------------------------------------------

    /// <summary>
    /// Finds the chat lines that just appeared:
    /// 1. Stability: a line counts only once it is in two consecutive OCR frames, so text that is fading in,
    ///    half covered or misread for one frame never reaches the translator.
    /// 2. Frame diff: compare with the confirmed lines of the last few frames, counting duplicates, so a
    ///    repeated "gg" is new again, and a line that scrolled up is not.
    /// 3. A long line already shown in the last couple of minutes is not shown again (old chat that faded
    ///    out and comes back, scrolling back through history).
    /// </summary>
    private List<string> PickNewLines(List<string> lines, long gen)
    {
        var fresh = new List<string>();
        var skipChinese = _host.Settings.Config.Chat.SkipChinese;
        var now = DateTime.Now;
        lock (_queueLock)
        {
            if (gen != _generation) return fresh;
            var cur = lines.Select(l => (Line: l, Key: Normalize(l))).Where(x => x.Key.Length >= 2).ToList();
            var prevRaw = _prevRawKeys;
            _prevRawKeys = cur.Select(x => x.Key).ToList();
            var confirmed = cur.Where(x => prevRaw.Any(p => Similar(p, x.Key))).ToList();
            _hasUnconfirmed = confirmed.Count < cur.Count;

            // Bottom-up: chat grows downward, so for a line that occurs more often than before, the extra
            // occurrences are the lowest ones.
            var budgets = new List<(string Key, int Left)>();
            var isNew = new bool[confirmed.Count];
            for (var i = confirmed.Count - 1; i >= 0; i--)
            {
                var key = confirmed[i].Key;
                var g = budgets.FindIndex(b => Similar(b.Key, key));
                if (g < 0)
                {
                    var nowCount = confirmed.Count(c => Similar(c.Key, key));
                    var before = _recentFrames.Count == 0 ? 0 : _recentFrames.Max(f => f.Count(k => Similar(k, key)));
                    budgets.Add((key, nowCount - before));
                    g = budgets.Count - 1;
                }
                if (budgets[g].Left > 0)
                {
                    isNew[i] = true;
                    budgets[g] = (budgets[g].Key, budgets[g].Left - 1);
                }
            }

            foreach (var k in _shownLong.Where(kv => now - kv.Value > LongLineMemory).Select(kv => kv.Key).ToList())
                _shownLong.Remove(k);
            for (var i = 0; i < confirmed.Count; i++)
            {
                if (!isNew[i]) continue;
                var (line, key) = confirmed[i];
                if (key.Length >= LongLineLength)
                {
                    if (_shownLong.Keys.Any(k => Similar(k, key))) continue;
                    _shownLong[key] = now;
                }
                if (skipChinese && IsMostlyChinese(line)) continue;
                fresh.Add(line);
            }

            _recentFrames.Enqueue(confirmed.Select(x => x.Key).ToList());
            while (_recentFrames.Count > RecentFrameCount) _recentFrames.Dequeue();
        }
        return fresh;
    }

    internal static string Normalize(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var ch in s)
            if (char.IsLetterOrDigit(ch)) sb.Append(char.ToLowerInvariant(ch));
        return sb.Length > 160 ? sb.ToString(0, 160) : sb.ToString();
    }

    internal static bool IsMostlyChinese(string s)
    {
        int cjk = 0, letters = 0;
        foreach (var ch in s)
        {
            if (!char.IsLetter(ch)) continue;
            letters++;
            if (ch is >= '㐀' and <= '鿿') cjk++;
        }
        return letters > 0 && cjk * 2 >= letters;
    }

    /// <summary>
    /// Same line if identical; for longer lines also when edit-distance similarity ≥ 0.8 (OCR noise between
    /// frames). Short lines must match exactly and differing numbers always mean different lines, so
    /// "test1" / "test2" or "B 2" / "B 3" stay apart.
    /// </summary>
    internal static bool Similar(string a, string b)
    {
        if (a == b) return true;
        int la = a.Length, lb = b.Length;
        var longer = Math.Max(la, lb);
        if (longer < FuzzyMinLength) return false;
        if (!Digits(a).SequenceEqual(Digits(b))) return false;
        if (Math.Min(la, lb) < longer * SameLineThreshold) return false; // length alone rules it out
        var maxDist = (int)Math.Floor(longer * (1 - SameLineThreshold));
        return Levenshtein(a, b, maxDist) <= maxDist;
    }

    private static IEnumerable<char> Digits(string s) => s.Where(char.IsAsciiDigit);

    private static int Levenshtein(string a, string b, int limit)
    {
        var prev = new int[b.Length + 1];
        var cur = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++) prev[j] = j;
        for (var i = 1; i <= a.Length; i++)
        {
            cur[0] = i;
            var rowMin = cur[0];
            for (var j = 1; j <= b.Length; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                cur[j] = Math.Min(Math.Min(cur[j - 1] + 1, prev[j] + 1), prev[j - 1] + cost);
                if (cur[j] < rowMin) rowMin = cur[j];
            }
            if (rowMin > limit) return rowMin; // can only grow from here
            (prev, cur) = (cur, prev);
        }
        return prev[b.Length];
    }

    // ---- translation -----------------------------------------------------------------------------

    /// <summary>At most one request in flight; lines that show up meanwhile go out together in the next one.</summary>
    private async Task PumpAsync()
    {
        while (true)
        {
            List<string> batch;
            long gen;
            string? app;
            CancellationTokenSource batchCts;
            lock (_queueLock)
            {
                if (_translating || _queue.Count == 0 || !_host.State.ChatEnabled) return;
                _translating = true;
                gen = _generation;
                app = _lastApp;
                batch = _queue.Take(MaxBatch).ToList();
                _queue.RemoveRange(0, batch.Count);
                batchCts = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                _batchCts = batchCts;
            }
            try
            {
                await TranslateBatchAsync(batch, gen, app, batchCts.Token);
            }
            catch (OperationCanceledException)
            {
                // reset or shutdown cancelled the in-flight batch
            }
            catch (Exception ex)
            {
                Log.Error($"聊天翻译出错：{ex}");
            }
            finally
            {
                bool shouldDispose = false;
                lock (_queueLock)
                {
                    if (ReferenceEquals(_batchCts, batchCts))
                    {
                        _batchCts = null;
                        shouldDispose = true;
                    }
                    _translating = false;
                }
                if (shouldDispose) batchCts.Dispose();
            }
        }
    }

    private async Task TranslateBatchAsync(List<string> batch, long gen, string? app, CancellationToken ct)
    {
        var settings = _host.Settings;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var (lines, cached, error) = await _host.Translator.TranslateLinesAsync(batch, settings.Config.Chat.TargetName, ct);
        lock (_queueLock)
        {
            if (gen != _generation || !_host.State.ChatEnabled) return;
        }
        var what = AgentHost.ShouldLogText(settings)
            ? " " + string.Join(" | ", batch.Select((b, i) => $"\"{b}\" => \"{lines[i]}\""))
            : "";
        if (error != null)
        {
            Log.Warn($"chat translate 失败 app={app} lines={batch.Count} {sw.ElapsedMilliseconds}ms error={error}{what}");
            Ui(() => _overlay.ShowStatus($"翻译失败：{error}", isError: true, seconds: 6));
        }
        else
        {
            Log.Info($"chat translate app={app} lines={batch.Count} cached={cached} {sw.ElapsedMilliseconds}ms{what}");
        }
        var shown = batch.Select((b, i) => (Original: b, Text: lines[i]))
                         .Where(x => !string.IsNullOrWhiteSpace(x.Text))
                         .Select(x => (x.Original, x.Text!))
                         .ToList();
        if (shown.Count > 0) Ui(() => _overlay.AddLines(shown));
    }

    private void Ui(Action action)
    {
        if (_overlay.IsDisposed || !_overlay.IsHandleCreated) return;
        try { _overlay.BeginInvoke(action); }
        catch (InvalidOperationException) { /* shutting down */ }
    }
}
