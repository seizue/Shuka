using Shuka.Core;

namespace Shuka.Android.Services;

/// <summary>
/// Persists the optional "bring your own key" translation providers and pushes them into
/// <see cref="Translator"/>, so every download / browsing preview shares the same engine.
/// When no key is configured the free scrapers (Google / Bing / MyMemory) are used as before.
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

    /// <summary>Reads the stored key for a provider (empty string when unset).</summary>
    public static string GetKey(TranslationEngine provider)
        => Preferences.Default.Get(KeyPrefix + provider, "");

    private static void SetKey(TranslationEngine provider, string value)
        => Preferences.Default.Set(KeyPrefix + provider, value ?? "");

    /// <summary>Reads the stored model override for a provider (empty string when unset).</summary>
    public static string GetModel(TranslationEngine provider)
        => Preferences.Default.Get(ModelPrefix + provider, "");

    private static void SetModel(TranslationEngine provider, string value)
        => Preferences.Default.Set(ModelPrefix + provider, value ?? "");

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

    public static void Save(TranslationEngine engine,
        IReadOnlyDictionary<TranslationEngine, string> keys,
        IReadOnlyDictionary<TranslationEngine, string> models, string azureRegion)
    {
        Engine = engine;
        foreach (var provider in KeyedProviders)
            SetKey(provider, keys.TryGetValue(provider, out var k) ? k : "");
        foreach (var provider in LlmProviders)
            SetModel(provider, models.TryGetValue(provider, out var m) ? m : "");
        AzureRegion = azureRegion;
        Apply();
    }
}
