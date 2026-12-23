using System.Text;
using LLama;
using LLama.Common;
using LLama.Sampling;
using Shuka.Core;

namespace Shuka;

/// <summary>
/// 100% offline in-process translator using a Qwen GGUF model via LLamaSharp.
/// The selected model (see <see cref="LocalModelCatalog"/>) is downloaded once to
/// %LocalAppData%\Shuka\models\ and runs on CPU. Used as a guaranteed fallback when all
/// Google endpoints are rate-limited.
/// </summary>
internal sealed class LocalLlamaTranslator : IDisposable
{
    public static readonly string ModelDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Shuka", "models");

    // Max chars per chunk sent to the model — keeps context window well inside 2048 tokens
    private const int ChunkSize = 400;

    /// <summary>The model preset this instance runs. Defaults to the smallest model so
    /// legacy call sites (<c>new LocalLlamaTranslator()</c>) keep working unchanged.</summary>
    public LocalModelPreset Preset { get; }

    /// <summary>Absolute path of the GGUF file for <see cref="Preset"/>.</summary>
    public string ModelPath => Path.Combine(ModelDir, Preset.FileName);

    private LLamaWeights? _weights;
    private LLamaContext? _context;
    private bool _loaded;
    private readonly SemaphoreSlim _loadLock = new(1, 1);
    private readonly SemaphoreSlim _inferLock = new(1, 1);
    private int _disposeState;
    private bool IsDisposed => Volatile.Read(ref _disposeState) != 0;

    public LocalLlamaTranslator(LocalModelPreset? preset = null)
    {
        Preset = preset ?? LocalModelCatalog.Default;
    }

    // ── Model presence ────────────────────────────────────────────────────────

    public bool IsModelDownloaded()
    {
        if (!File.Exists(ModelPath)) return false;
        try { return new FileInfo(ModelPath).Length >= Preset.MinBytes; }
        catch { return false; }
    }

    // ── Download ──────────────────────────────────────────────────────────────

    public async Task DownloadModelAsync(Action<string> progress, CancellationToken ct)
    {
        Directory.CreateDirectory(ModelDir);
        string tmp = ModelPath + ".tmp";
        if (File.Exists(tmp)) File.Delete(tmp);

        // No whole-request deadline: a large model (~2 GB) on a slow link can legitimately take
        // far longer than the HttpClient default (100 s). Instead we abort only when the transfer
        // *stalls* — no bytes for this long — so a dead connection still fails promptly while a
        // slow-but-alive one is allowed to finish.
        TimeSpan connectTimeout = TimeSpan.FromSeconds(60);
        TimeSpan stallTimeout   = TimeSpan.FromSeconds(60);

        try
        {
            progress("Connecting to HuggingFace...");
            using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(connectTimeout);

            HttpResponseMessage resp;
            try
            {
                resp = await http.GetAsync(Preset.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new TimeoutException("Timed out while connecting to HuggingFace. Check your connection and try again.");
            }

            using (resp)
            {
                if (!resp.IsSuccessStatusCode)
                    throw new Exception($"Download failed: HTTP {(int)resp.StatusCode} {resp.ReasonPhrase}");

                long? total = resp.Content.Headers.ContentLength;
                await using (var src = await resp.Content.ReadAsStreamAsync(ct))
                await using (var dst = File.Create(tmp))
                {
                    byte[] buf = new byte[128 * 1024];
                    long received = 0;
                    int read;
                    long lastReportTicks = 0;
                    while (true)
                    {
                        // Re-arm the stall watchdog before every read: it fires only if this
                        // single read makes no progress for stallTimeout.
                        timeoutCts.CancelAfter(stallTimeout);
                        try
                        {
                            read = await src.ReadAsync(buf, timeoutCts.Token);
                        }
                        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                        {
                            throw new TimeoutException(
                                $"Download stalled — no data received for {stallTimeout.TotalSeconds:0}s. Check your connection and try again.");
                        }

                        if (read <= 0) break;

                        await dst.WriteAsync(buf.AsMemory(0, read), ct);
                        received += read;
                        long nowTicks = Environment.TickCount64;
                        if (nowTicks - lastReportTicks >= 300)
                        {
                            lastReportTicks = nowTicks;
                            string size = $"{received / 1024 / 1024}MB";
                            string pct  = total > 0 ? $" / {total.Value / 1024 / 1024}MB ({received * 100 / total.Value}%)" : "";
                            progress($"Downloading {Preset.DisplayName}: {size}{pct}");
                        }
                    }
                }
            }

            progress("Verifying model integrity...");
            string actualHash = await DownloadIntegrity.ComputeSha256Async(tmp, ct);
            if (!DownloadIntegrity.MatchesSha256(actualHash, Preset.Sha256))
            {
                throw new InvalidDataException(
                    "Downloaded model failed SHA-256 verification and was discarded " +
                    "(possible corruption or tampering). Please try again.");
            }

            if (File.Exists(ModelPath)) File.Delete(ModelPath);
            File.Move(tmp, ModelPath);
            progress($"✓ {Preset.DisplayName} downloaded.");
        }
        catch
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            throw;
        }
    }

    // ── Lazy model load ───────────────────────────────────────────────────────

    private async Task EnsureLoadedAsync(CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        if (Volatile.Read(ref _loaded)) return;

        await _loadLock.WaitAsync(ct);
        try
        {
            ObjectDisposedException.ThrowIf(IsDisposed, this);
            if (Volatile.Read(ref _loaded)) return; // double-check after lock
            if (!IsModelDownloaded())
                throw new InvalidOperationException(
                    $"Local AI model '{Preset.DisplayName}' not downloaded. " +
                    "Open Settings → Translation Engine → 'Use Local AI' to download it.");

            var mp = new ModelParams(ModelPath)
            {
                ContextSize   = 2048,
                GpuLayerCount = 0, // CPU-only — works on every Windows machine
            };
            // Loading the GGUF and creating the context are long, synchronous native calls.
            // Run them on the thread pool so they never block the async translation/download
            // pipeline (UI freezes / thread starvation).
            var weights = await Task.Run(() => LLamaWeights.LoadFromFile(mp), ct).ConfigureAwait(false);
            LLamaContext context;
            try
            {
                context = await Task.Run(() => weights.CreateContext(mp), ct).ConfigureAwait(false);
            }
            catch
            {
                weights.Dispose();
                throw;
            }

            _weights = weights;
            _context = context;
            Volatile.Write(ref _loaded, true);
        }
        finally { _loadLock.Release(); }
    }

    // ── Public translate entry point ──────────────────────────────────────────

    public async Task<string> Translate(string text, Action<string>? log = null, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        if (string.IsNullOrWhiteSpace(text)) return text;
        await EnsureLoadedAsync(ct);

        var chunks = Translator.BuildChunks(text, ChunkSize);
        var results = new string[chunks.Count];

        for (int i = 0; i < chunks.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            if (chunks.Count > 1)
                log?.Invoke($"[Local AI] Segment {i + 1}/{chunks.Count}...");
            results[i] = await TranslateChunkAsync(chunks[i], ct);
        }

        return string.Join("\n", results);
    }

    // ── Inference ─────────────────────────────────────────────────────────────

    /// <summary>
    /// Translates a chunk. When the chunk contains multiple lines (paragraphs),
    /// each line is translated individually and re-joined with <c>\n</c> so that
    /// the paragraph structure survives — small models tend to merge all lines
    /// into one continuous block otherwise, producing a single wall of text in the EPUB.
    /// </summary>
    private async Task<string> TranslateChunkAsync(string chunk, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(chunk)) return chunk;

        // Multi-line chunk: translate line-by-line to guarantee \n is preserved.
        var lines = chunk.Split('\n');
        if (lines.Length > 1)
        {
            var translated = new string[lines.Length];
            for (int i = 0; i < lines.Length; i++)
            {
                ct.ThrowIfCancellationRequested();
                translated[i] = string.IsNullOrWhiteSpace(lines[i])
                    ? lines[i]
                    : await TranslateSingleLineAsync(lines[i], ct);
            }
            return string.Join("\n", translated);
        }

        return await TranslateSingleLineAsync(chunk, ct);
    }

    /// <summary>Runs a single LLaMA inference call for one paragraph / line.</summary>
    private async Task<string> TranslateSingleLineAsync(string text, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(text)) return text;

        string prompt = LocalModelCatalog.BuildPrompt(Preset, text);

        var sb = new StringBuilder();
        await _inferLock.WaitAsync(ct);
        try
        {
            ObjectDisposedException.ThrowIf(IsDisposed, this);
            var executor = new InteractiveExecutor(_context!);
            // ISamplingPipeline owns a native sampler chain that must be released; dispose it
            // once inference for this line completes (the executor is not disposable in
            // LLamaSharp 0.30.0 and holds no native state of its own).
            using var sampling = new DefaultSamplingPipeline { Temperature = 0.2f };
            var inferParams = new InferenceParams
            {
                SamplingPipeline = sampling,
                MaxTokens        = 512,
                AntiPrompts      = new[] { "<|im_end|>", "<|im_start|>", "<|endoftext|>" }
            };

            await foreach (string token in executor.InferAsync(prompt, inferParams, ct))
                sb.Append(token);
        }
        finally
        {
            _inferLock.Release();
        }

        string result = sb.ToString().Trim();

        // If model returned empty or repeated the source, keep original
        return string.IsNullOrWhiteSpace(result) ? text : result;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposeState, 1) != 0) return;
        Volatile.Write(ref _loaded, false);

        // Wait for any in-flight model load / inference to finish before freeing the
        // native weights and context they are actively using. Disposing them mid-inference
        // (e.g. when settings change during a download) would throw ObjectDisposedException
        // or crash inside the native LLama backend.
        _loadLock.Wait();
        _inferLock.Wait();
        try
        {
            _context?.Dispose();
            _weights?.Dispose();
            _context = null;
            _weights = null;
        }
        finally
        {
            _inferLock.Release();
            _loadLock.Release();
        }

        _inferLock.Dispose();
        _loadLock.Dispose();
    }
}
