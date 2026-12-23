using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Shuka.Core;

namespace Shuka;

/// <summary>
/// Translation engine selected in the Windows TUI.
///
/// The first three are the built-in engines (free scrapers, offline Local AI, bundled
/// Chromium). The BYOK group (<see cref="Auto"/> + DeepL/Azure/OpenAI/Claude/Gemini)
/// routes through <see cref="Translator"/>, which tries the user's own API key
/// first and only falls back to the free scrapers when the key is absent, rejected, or
/// rate-limited.
///
/// Values are appended (never reordered) because the enum is persisted as its numeric
/// value in translator-settings.json — reordering would silently change an existing
/// user's saved engine.
/// </summary>
public enum TranslatorEngine
{
    Google,              // free scrapers (core Translator)
    LocalLlama,          // on-device GGUF model (offline)
    PlaywrightTranslate, // bundled Chromium (translate.google.com)
    Auto,                // BYOK: prefer a configured key, else free scrapers
    DeepL,
    Azure,
    OpenAI,
    Claude,
    Gemini
}

public sealed class TranslatorSettings
{
    public TranslatorEngine Engine { get; set; } = TranslatorEngine.Auto;

    /// <summary>The offline local model id (see <see cref="LocalModelCatalog"/>) used when
    /// <see cref="Engine"/> is <see cref="TranslatorEngine.LocalLlama"/>. An unknown or blank id
    /// resolves to the catalog default via <see cref="LocalModelCatalog.Resolve"/>.</summary>
    public string LocalModelId { get; set; } = LocalModelCatalog.Default.Id;

    /// <summary>Azure Translator region (required for multi-service / global resources).</summary>
    public string AzureRegion { get; set; } = "";

    /// <summary>User-supplied API keys, keyed by provider. Empty entries are ignored.
    /// Held in memory only — it is persisted DPAPI-encrypted in <see cref="ProtectedKeys"/>
    /// so the on-disk settings file never contains the keys in cleartext.</summary>
    [JsonIgnore]
    public Dictionary<TranslationEngine, string> Keys { get; set; } = [];

    /// <summary>The API keys encrypted with Windows DPAPI (current-user scope) and
    /// base64-encoded. Empty when no key is configured.</summary>
    public string ProtectedKeys { get; set; } = "";

    /// <summary>Optional model overrides for the LLM providers (OpenAI / Claude / Gemini).
    /// Blank values keep the core default.</summary>
    public Dictionary<TranslationEngine, string> Models { get; set; } = [];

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

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private static string SettingsPath =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Shuka", "translator-settings.json");

    public static TranslatorSettings Load()
    {
        try
        {
            string path = SettingsPath;
            if (!File.Exists(path)) return new TranslatorSettings();
            string json = File.ReadAllText(path);
            var loaded = JsonSerializer.Deserialize<TranslatorSettings>(json) ?? new TranslatorSettings();
            loaded.Models ??= [];
            loaded.Keys = UnprotectKeys(loaded.ProtectedKeys);

            // One-time migration: older versions wrote the keys in cleartext under "Keys".
            // Re-wrap them with DPAPI and rewrite the file without the plaintext copy.
            if (loaded.Keys.Count == 0 && TryReadCleartextKeys(json, out var legacy))
            {
                loaded.Keys = legacy;
                loaded.Save();
            }
            return loaded;
        }
        catch { return new TranslatorSettings(); }
    }

    public void Save()
    {
        try
        {
            ProtectedKeys = ProtectKeys(Keys);
            string path = SettingsPath;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            // Atomic replace: write to a sibling temp file and move it into place so a
            // crash mid-write cannot leave a truncated/corrupt settings file that would
            // silently reset the user's saved engine and API keys.
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, JsonOptions));
            File.Move(tmp, path, overwrite: true);
        }
        catch { /* non-fatal */ }

        Apply();
    }

    /// <summary>Encrypts the API keys with Windows DPAPI (current user) and base64-encodes
    /// the blob so it can be stored in the JSON settings file.</summary>
    private static string ProtectKeys(Dictionary<TranslationEngine, string> keys)
    {
        try
        {
            if (!OperatingSystem.IsWindows()) return "";

            var meaningful = keys.Where(kv => !string.IsNullOrWhiteSpace(kv.Value))
                                 .ToDictionary(kv => kv.Key, kv => kv.Value);
            if (meaningful.Count == 0) return "";

            byte[] plain = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(meaningful));
            byte[] blob  = ProtectedData.Protect(plain, optionalEntropy: null, DataProtectionScope.CurrentUser);
            return Convert.ToBase64String(blob);
        }
        catch { return ""; }
    }

    /// <summary>Reverses <see cref="ProtectKeys"/>. Returns an empty map when the blob is
    /// absent or cannot be decrypted (e.g. the file was copied from another machine/user).</summary>
    private static Dictionary<TranslationEngine, string> UnprotectKeys(string protectedBase64)
    {
        if (string.IsNullOrEmpty(protectedBase64)) return [];
        if (!OperatingSystem.IsWindows()) return [];
        try
        {
            byte[] blob  = Convert.FromBase64String(protectedBase64);
            byte[] plain = ProtectedData.Unprotect(blob, optionalEntropy: null, DataProtectionScope.CurrentUser);
            return JsonSerializer.Deserialize<Dictionary<TranslationEngine, string>>(plain) ?? [];
        }
        catch { return []; }
    }

    /// <summary>Reads API keys from a legacy settings file that stored them in cleartext
    /// under a "Keys" property.</summary>
    private static bool TryReadCleartextKeys(string json, out Dictionary<TranslationEngine, string> keys)
    {
        keys = [];
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("Keys", out var node) || node.ValueKind != JsonValueKind.Object)
                return false;

            foreach (var entry in node.EnumerateObject())
            {
                if (entry.Value.ValueKind != JsonValueKind.String) continue;
                string value = entry.Value.GetString() ?? "";
                if (string.IsNullOrWhiteSpace(value)) continue;
                if (Enum.TryParse<TranslationEngine>(entry.Name, out var provider))
                    keys[provider] = value;
            }
            return keys.Count > 0;
        }
        catch { return false; }
    }

    /// <summary>True when a non-blank API key is stored for the provider.</summary>
    public bool HasKey(TranslationEngine provider) =>
        Keys.TryGetValue(provider, out var k) && !string.IsNullOrWhiteSpace(k);

    /// <summary>True when the selected engine will actually use a configured API key, so
    /// translation can proceed without the offline Local AI fallback model.</summary>
    public bool UsesConfiguredKey => Engine switch
    {
        TranslatorEngine.Auto   => KeyedProviders.Any(HasKey),
        TranslatorEngine.DeepL  => HasKey(TranslationEngine.DeepL),
        TranslatorEngine.Azure  => HasKey(TranslationEngine.Azure),
        TranslatorEngine.OpenAI => HasKey(TranslationEngine.OpenAI),
        TranslatorEngine.Claude => HasKey(TranslationEngine.Claude),
        TranslatorEngine.Gemini => HasKey(TranslationEngine.Gemini),
        _                       => false
    };

    /// <summary>Pushes the persisted BYOK settings into the shared core <see cref="Translator"/>.</summary>
    public void Apply()
    {
        var keys = new Dictionary<TranslationEngine, string>();
        foreach (var provider in KeyedProviders)
            if (HasKey(provider))
                keys[provider] = Keys[provider];

        var models = new Dictionary<TranslationEngine, string>();
        foreach (var provider in LlmProviders)
            if (Models.TryGetValue(provider, out var m) && !string.IsNullOrWhiteSpace(m))
                models[provider] = m;

        Translator.ConfigureProviders(ToCoreEngine(Engine), keys, AzureRegion);
        Translator.ConfigureModels(models);
    }

    /// <summary>Maps the TUI engine choice onto the core provider enum. Local AI and
    /// Browser Translate resolve to the free scrapers here so their internal fallback to
    /// the core translator still works when no key is configured.</summary>
    public static TranslationEngine ToCoreEngine(TranslatorEngine engine) => engine switch
    {
        TranslatorEngine.Auto   => TranslationEngine.Auto,
        TranslatorEngine.DeepL  => TranslationEngine.DeepL,
        TranslatorEngine.Azure  => TranslationEngine.Azure,
        TranslatorEngine.OpenAI => TranslationEngine.OpenAI,
        TranslatorEngine.Claude => TranslationEngine.Claude,
        TranslatorEngine.Gemini => TranslationEngine.Gemini,
        _                       => TranslationEngine.Free
    };
}
