namespace Shuka.Core;

/// <summary>
/// Process-wide mutable translation state: the cross-chapter rate-limit/circuit-breaker flags,
/// the BYOK provider configuration and the cached Bing session. Previously this state lived in
/// static fields on <see cref="Translator"/>; it now lives on an injectable object so tests can
/// exercise it in isolation, while <see cref="Shared"/> keeps the original "every Translator
/// instance shares one state" behaviour.
/// </summary>
internal sealed class TranslationState
{
    /// <summary>The single instance every <see cref="Translator"/> uses unless a caller injects
    /// its own. This preserves the previous static (app-wide) behaviour.</summary>
    internal static readonly TranslationState Shared = new();

    // ── Adaptive Concurrency ──────────────────────────────────────────────────
    // Standard mode: 3 concurrent requests with 200ms delay.
    // Throttled mode (rate-limited / error recovery): 1 request at a time with 1500ms delay.
    internal readonly SemaphoreSlim _standardSem = new(3, 3);
    internal readonly SemaphoreSlim _throttledSem = new(1, 1);

    // ── Cross-chapter rate-limit & Circuit Breaker tracking ───────────────────
    internal bool _googleRateLimited;
    internal DateTime _googleRateLimitReset = DateTime.MinValue;
    internal readonly object _rateLimitLock = new();
    internal bool _isProbingGoogle = false;

    // The unofficial gtx endpoint blocks an IP for an unpredictable window (minutes up to
    // ~24h), so a fixed 20-min retry both wastes probes and can keep refreshing the block.
    // Each consecutive failure doubles the cooldown from the base up to the ceiling; a
    // confirmed successful probe resets the ladder back to the base.
    internal static readonly TimeSpan GoogleBackoffBase = TimeSpan.FromMinutes(20);
    internal static readonly TimeSpan GoogleBackoffMax = TimeSpan.FromHours(24);
    internal int _googleBackoffStep;

    // ── Bing / MyMemory circuit breakers ──────────────────────────────────────
    // Without these, a cooling-down Google sends every chunk into the same failing
    // free endpoint, wasting time and deepening the rate limit on that endpoint.
    internal bool _bingRateLimited;
    internal DateTime _bingRateLimitReset = DateTime.MinValue;
    internal bool _yandexRateLimited;
    internal DateTime _yandexRateLimitReset = DateTime.MinValue;
    internal bool _myMemoryExhausted;
    internal DateTime _myMemoryQuotaReset = DateTime.MinValue;

    // ── BYOK provider configuration ───────────────────────────────────────────
    // Set at app start and whenever the user edits their keys in Settings. Shared so
    // every Translator instance (downloads, browsing, previews) shares one config.
    internal TranslationEngine _engine = TranslationEngine.Auto;
    internal readonly Dictionary<TranslationEngine, string> _keys = new();
    internal string? _azureRegion;

    // Order in which Auto prefers a keyed provider that has a key.
    private readonly TranslationEngine[] AutoOrder =
        [TranslationEngine.DeepL, TranslationEngine.Azure, TranslationEngine.OpenAI,
         TranslationEngine.Claude, TranslationEngine.Gemini];

    // A key the server rejects (401/403) is disabled for the rest of the session so we
    // don't re-send a known-bad key on every chunk.
    internal readonly HashSet<TranslationEngine> _rejected = new();

    // Keyed providers rate-limit by request rate, not just character quota (DeepL and
    // friends return HTTP 429 when you send too many requests in a short window). After a
    // 429 we pause that provider for a short window — chunks fall back to the free engines
    // meanwhile — then let the next chunk probe it again.
    internal readonly Dictionary<TranslationEngine, DateTime> _providerCooldownUntil = new();
    internal const int ProviderCooldownSeconds = 60;

    // ── Bing session caching ──────────────────────────────────────────────────
    internal sealed record BingSession(string Ig, string Iid, string Key, string Token, DateTime Expiry);
    internal BingSession? _bingSession;
    internal readonly object _bingSessionLock = new();
    internal readonly SemaphoreSlim _bingAuthLock = new(1, 1);

    internal readonly Dictionary<TranslationEngine, string> _models = new();

    /// <summary>
    /// True while Google is in cooldown <em>or</em> the cooldown timer has just expired but the
    /// single-probe recovery has not yet confirmed success. Staying true through the probe window
    /// is what prevents the whole pipeline from snapping back to full concurrency (3 requests /
    /// 200ms) at the exact moment the timer runs out — which would hammer the fallback endpoints
    /// before we even know Google is usable again. Cleared only by a successful probe.
    /// </summary>
    internal bool IsGoogleRateLimited
    {
        get
        {
            lock (_rateLimitLock)
            {
                return _googleRateLimited;
            }
        }
    }

    /// <summary>Arms the Google cooldown and returns the interval applied. Called with no
    /// duration it escalates the backoff ladder (20m → 40m → … capped at 24h); pass an explicit
    /// duration to fix the interval (used by tests).</summary>
    internal TimeSpan MarkGoogleRateLimited(TimeSpan? duration = null)
    {
        lock (_rateLimitLock)
        {
            _googleRateLimited = true;
            TimeSpan applied = duration ?? NextGoogleBackoff();
            _googleRateLimitReset = DateTime.UtcNow + applied;
            _isProbingGoogle = false;
            if (duration == null) _googleBackoffStep++;
            return applied;
        }
    }

    /// <summary>The cooldown a failure right now would arm, without advancing the ladder.</summary>
    private TimeSpan NextGoogleBackoff()
    {
        double minutes = GoogleBackoffBase.TotalMinutes * Math.Pow(2, _googleBackoffStep);
        return TimeSpan.FromMinutes(Math.Min(minutes, GoogleBackoffMax.TotalMinutes));
    }

    internal void ClearGoogleRateLimit()
    {
        lock (_rateLimitLock)
        {
            _googleRateLimited = false;
            _googleRateLimitReset = DateTime.MinValue;
            _isProbingGoogle = false;
            _googleBackoffStep = 0;
        }
    }

    // ── Fallback-provider breakers ────────────────────────────────────────────
    // Independent cooldowns so that, once Google is out, every chunk stops being
    // funnelled into the same free fallback and deepening its rate limit.

    internal bool IsBingRateLimited
    {
        get { lock (_rateLimitLock) return _bingRateLimited && DateTime.UtcNow < _bingRateLimitReset; }
    }

    internal void MarkBingRateLimited(TimeSpan? duration = null)
    {
        lock (_rateLimitLock)
        {
            _bingRateLimited = true;
            _bingRateLimitReset = DateTime.UtcNow + (duration ?? TimeSpan.FromMinutes(10));
        }
    }

    internal void ClearBingRateLimit()
    {
        lock (_rateLimitLock)
        {
            _bingRateLimited = false;
            _bingRateLimitReset = DateTime.MinValue;
        }
    }

    internal bool IsYandexRateLimited
    {
        get { lock (_rateLimitLock) return _yandexRateLimited && DateTime.UtcNow < _yandexRateLimitReset; }
    }

    internal void MarkYandexRateLimited(TimeSpan? duration = null)
    {
        lock (_rateLimitLock)
        {
            _yandexRateLimited = true;
            _yandexRateLimitReset = DateTime.UtcNow + (duration ?? TimeSpan.FromMinutes(10));
        }
    }

    internal void ClearYandexRateLimit()
    {
        lock (_rateLimitLock)
        {
            _yandexRateLimited = false;
            _yandexRateLimitReset = DateTime.MinValue;
        }
    }

    internal bool IsMyMemoryExhausted
    {
        get { lock (_rateLimitLock) return _myMemoryExhausted && DateTime.UtcNow < _myMemoryQuotaReset; }
    }

    /// <summary>Marks MyMemory's quota as exhausted. Defaults to cooling down until the next UTC midnight.</summary>
    internal void MarkMyMemoryExhausted(TimeSpan? duration = null)
    {
        lock (_rateLimitLock)
        {
            _myMemoryExhausted = true;
            TimeSpan d = duration ?? (DateTime.UtcNow.Date.AddDays(1) - DateTime.UtcNow);
            _myMemoryQuotaReset = DateTime.UtcNow + d;
        }
    }

    internal void ClearMyMemoryExhausted()
    {
        lock (_rateLimitLock)
        {
            _myMemoryExhausted = false;
            _myMemoryQuotaReset = DateTime.MinValue;
        }
    }

    // ── BYOK configuration API ────────────────────────────────────────────────
    // The platform layer (Android Settings) calls this at startup and on every key change.

    internal void ConfigureProviders(TranslationEngine engine,
        IReadOnlyDictionary<TranslationEngine, string> keys, string? azureRegion)
    {
        lock (_rateLimitLock)
        {
            _engine = engine;

            _keys.Clear();
            foreach (var kv in keys)
            {
                if (!string.IsNullOrWhiteSpace(kv.Value))
                    _keys[kv.Key] = kv.Value.Trim();
            }

            _azureRegion = Translator.NullIfBlank(azureRegion);

            // A changed key deserves a fresh attempt.
            _rejected.Clear();
            _providerCooldownUntil.Clear();
        }
    }

    /// <summary>True when the given provider has a key configured, has not been rejected, and
    /// is not currently cooling down after a rate limit.</summary>
    private bool IsReady(TranslationEngine provider)
        => _keys.ContainsKey(provider) && !_rejected.Contains(provider) && !IsProviderCoolingDown(provider);

    /// <summary>True while a provider is paused after a 429; chunks use the free engines until
    /// the cooldown elapses, at which point the provider is probed again automatically.</summary>
    private bool IsProviderCoolingDown(TranslationEngine provider)
    {
        lock (_rateLimitLock)
            return _providerCooldownUntil.TryGetValue(provider, out var until) && DateTime.UtcNow < until;
    }

    internal void MarkProviderRateLimited(TranslationEngine provider)
    {
        lock (_rateLimitLock)
            _providerCooldownUntil[provider] = DateTime.UtcNow.AddSeconds(ProviderCooldownSeconds);
    }

    /// <summary>The keyed provider that will actually be tried first, after resolving the
    /// requested engine against the keys that are present and still valid.</summary>
    internal TranslationEngine ActiveEngine
    {
        get
        {
            lock (_rateLimitLock)
            {
                if (_engine == TranslationEngine.Free) return TranslationEngine.Free;

                if (_engine == TranslationEngine.Auto)
                {
                    foreach (var p in AutoOrder)
                        if (IsReady(p)) return p;
                    return TranslationEngine.Free;
                }

                return IsReady(_engine) ? _engine : TranslationEngine.Free;
            }
        }
    }

    /// <summary>Reads a configured key for a provider (callers must have checked IsReady).</summary>
    internal string GetKey(TranslationEngine provider)
    {
        lock (_rateLimitLock) return _keys[provider];
    }

    /// <summary>Overrides the model used for each LLM provider. Blank values keep the default.</summary>
    internal void ConfigureModels(IReadOnlyDictionary<TranslationEngine, string> models)
    {
        lock (_rateLimitLock)
        {
            _models.Clear();
            foreach (var kv in models)
            {
                if (!string.IsNullOrWhiteSpace(kv.Value))
                    _models[kv.Key] = kv.Value.Trim();
            }
        }
    }

    internal string ModelFor(TranslationEngine provider)
    {
        lock (_rateLimitLock)
        {
            if (_models.TryGetValue(provider, out var m) && !string.IsNullOrWhiteSpace(m))
                return m;
        }
        return provider switch
        {
            TranslationEngine.Claude => Translator.DefaultClaudeModel,
            TranslationEngine.Gemini => Translator.DefaultGeminiModel,
            _                        => Translator.DefaultOpenAiModel
        };
    }
}
