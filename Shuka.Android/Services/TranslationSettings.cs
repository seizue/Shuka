using System.Collections.Concurrent;
using Shuka.Core;

namespace Shuka.Android.Services;

/// <summary>
/// Persists the optional "bring your own key" translation providers and pushes them into
/// <see cref="Translator"/>, so every download / browsing preview shares the same engine.
/// When no key is configured the free scrapers (Google / Bing / MyMemory) are used as before.
///
/// API keys are secrets, so they are stored in <see cref="SecureStorage"/> (Android
/// EncryptedSharedPreferences, backed by the Keystore) instead of the plaintext
/// Preferences store. SecureStorage is asynchronous, so keys are held in an in-memory
/// cache that <see cref="LoadKeysAsync"/> fills once at startup. The engine choice, Azure
/// region and model overrides are not secret and stay in Preferences.
/// </summary>
public static class TranslationSettings
{
    private const string KeyEngine = "translation_engine";
    private const string KeyRegion = "translation_azure_region";
    private const string KeyPrefix = "translation_key_";
    private const string ModelPrefix = "translation_model_";

    /// <summary>The providers a user can supply their own API key for.</summary>
    public static readonly TranslationEngine[] KeyedProviders =
    [
        TranslationEngine.DeepL,
        TranslationEngine.Azure,
        TranslationEngine.OpenAI,
        TranslationEngine.Claude,
        TranslationEngine.Gemini
    ];

    /// <summary>The providers whose model name can be overridden.</summary>
    public static readonly TranslationEngine[] LlmProviders =
    [
        TranslationEngine.OpenAI,
        TranslationEngine.Claude,
        TranslationEngine.Gemini
    ];

    // Decrypted API keys, mirrored in memory because SecureStorage only offers async access.
    // Accessed concurrently by worker threads (GetKey) and the load/save paths.
    private static readonly ConcurrentDictionary<TranslationEngine, string> CachedKeys = new();
    private static Task? _loadTask;

    public static TranslationEngine Engine
    {
        get => Enum.TryParse<TranslationEngine>(
                   Preferences.Default.Get(KeyEngine, nameof(TranslationEngine.Auto)), out var e)
               ? e : TranslationEngine.Auto;
        set => Preferences.Default.Set(KeyEngine, value.ToString());
    }

    public static string AzureRegion
    {
        get => Preferences.Default.Get(KeyRegion, "");
        set => Preferences.Default.Set(KeyRegion, value ?? "");
    }

    /// <summary>Reads the API key for a provider from the in-memory cache (empty string when
    /// unset). Call <see cref="LoadKeysAsync"/> once at startup to populate the cache.</summary>
    public static string GetKey(TranslationEngine provider)
        => CachedKeys.TryGetValue(provider, out var key) ? key : "";

    /// <summary>Reads the stored model override for a provider (empty string when unset).</summary>
    public static string GetModel(TranslationEngine provider)
        => Preferences.Default.Get(ModelPrefix + provider, "");

    private static void SetModel(TranslationEngine provider, string value)
        => Preferences.Default.Set(ModelPrefix + provider, value ?? "");

    /// <summary>Loads the encrypted API keys into memory (migrating any keys that older
    /// builds left in plaintext), then applies the settings to the shared
    /// <see cref="Translator"/>. Safe to call more than once — the work runs a single time.</summary>
    public static Task LoadKeysAsync()
    {
        var existing = Volatile.Read(ref _loadTask);
        if (existing != null) return existing;

        // Claim the load slot atomically so concurrent callers cannot start a second
        // load task that would race to overwrite the cache. The loser gets the task
        // published by the winner.
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (Interlocked.CompareExchange(ref _loadTask, tcs.Task, null) != null)
            return _loadTask!;

        _ = Task.Run(() => RunLoadAsync(tcs));
        return tcs.Task;
    }

    private static async Task RunLoadAsync(TaskCompletionSource tcs)
    {
        try
        {
            await LoadKeysCoreAsync();
            tcs.SetResult();
        }
        catch (Exception ex)
        {
            tcs.SetException(ex);
        }
    }

    private static async Task LoadKeysCoreAsync()
    {
        foreach (var provider in KeyedProviders)
        {
            string storageKey = KeyPrefix + provider;

            string key = "";
            try { key = await SecureStorage.Default.GetAsync(storageKey) ?? ""; }
            catch { /* secure storage unavailable — fall back to empty */ }

            // One-time migration: move keys the old build wrote to the plaintext store.
            if (string.IsNullOrEmpty(key))
            {
                string legacy = Preferences.Default.Get(storageKey, "");
                if (!string.IsNullOrWhiteSpace(legacy))
                {
                    key = legacy;
                    try { await SecureStorage.Default.SetAsync(storageKey, legacy); }
                    catch { }
                    Preferences.Default.Remove(storageKey);
                }
            }

            CachedKeys[provider] = key;
        }

        Apply();
    }

    /// <summary>Reads the stored settings and applies them to the shared <see cref="Translator"/>.</summary>
    public static void Apply()
    {
        var keys = new Dictionary<TranslationEngine, string>();
        foreach (var provider in KeyedProviders)
        {
            string key = GetKey(provider);
            if (!string.IsNullOrWhiteSpace(key))
                keys[provider] = key;
        }

        var models = new Dictionary<TranslationEngine, string>();
        foreach (var provider in LlmProviders)
        {
            string model = GetModel(provider);
            if (!string.IsNullOrWhiteSpace(model))
                models[provider] = model;
        }

        Translator.ConfigureProviders(Engine, keys, AzureRegion);
        Translator.ConfigureModels(models);
    }

    /// <summary>Writes the keys to encrypted storage and the non-secret settings to
    /// Preferences, then applies everything to the shared <see cref="Translator"/>.</summary>
    public static async Task SaveAsync(TranslationEngine engine,
        IReadOnlyDictionary<TranslationEngine, string> keys,
        IReadOnlyDictionary<TranslationEngine, string> models, string azureRegion)
    {
        Engine = engine;
        AzureRegion = azureRegion;

        foreach (var provider in LlmProviders)
            SetModel(provider, models.TryGetValue(provider, out var m) ? m : "");

        // Let an in-flight initial load finish so it cannot overwrite the cache afterwards.
        if (_loadTask != null) await _loadTask;

        foreach (var provider in KeyedProviders)
        {
            string value = keys.TryGetValue(provider, out var k) ? k ?? "" : "";
            CachedKeys[provider] = value;

            string storageKey = KeyPrefix + provider;
            try
            {
                if (string.IsNullOrEmpty(value)) SecureStorage.Default.Remove(storageKey);
                else await SecureStorage.Default.SetAsync(storageKey, value);
            }
            catch { /* keep the in-memory value when secure storage is unavailable */ }
        }

        Apply();
    }
}
