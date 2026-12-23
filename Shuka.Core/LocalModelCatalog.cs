namespace Shuka.Core;

/// <summary>
/// A downloadable, on-device GGUF translation model the Windows build can run offline via
/// LLamaSharp. <see cref="Sha256"/> is pinned to the HuggingFace LFS object id (the SHA-256 of
/// the file bytes) so a downloaded payload is verified before it reaches the native runtime.
/// </summary>
/// <param name="Id">Stable identifier persisted in the user's settings. Never rename.</param>
/// <param name="DisplayName">Human label shown in the model picker (includes size and speed).</param>
/// <param name="FileName">GGUF file name inside the models folder.</param>
/// <param name="DownloadUrl">Direct HuggingFace <c>resolve</c> URL for the GGUF file.</param>
/// <param name="Sha256">Upper-case hex SHA-256 the downloaded file must match.</param>
/// <param name="MinBytes">Floor size guard — a smaller file is treated as a truncated download.</param>
/// <param name="DisableThinking">True for hybrid-reasoning models (Qwen3) that must be told
/// <c>/no_think</c> so their chain-of-thought block is skipped.</param>
public sealed record LocalModelPreset(
    string Id,
    string DisplayName,
    string FileName,
    string DownloadUrl,
    string Sha256,
    long MinBytes,
    bool DisableThinking);

/// <summary>
/// Catalog of the offline local-LLM models Shuka can translate with. Only ChatML-family Qwen
/// models are listed so they share one prompt format; larger models translate better but run
/// slower on CPU (all inference is CPU-only).
/// </summary>
public static class LocalModelCatalog
{
    public static readonly IReadOnlyList<LocalModelPreset> All =
    [
        new(
            Id: "qwen2.5-0.5b",
            DisplayName: "Qwen2.5 0.5B (fastest · ~468 MB)",
            FileName: "qwen2.5-0.5b-instruct-q4_k_m.gguf",
            DownloadUrl: "https://huggingface.co/Qwen/Qwen2.5-0.5B-Instruct-GGUF/resolve/main/qwen2.5-0.5b-instruct-q4_k_m.gguf",
            Sha256: "74A4DA8C9FDBCD15BD1F6D01D621410D31C6FC00986F5EB687824E7B93D7A9DB",
            MinBytes: 400_000_000,
            DisableThinking: false),

        new(
            Id: "qwen2.5-1.5b",
            DisplayName: "Qwen2.5 1.5B (balanced · ~1065 MB)",
            FileName: "qwen2.5-1.5b-instruct-q4_k_m.gguf",
            DownloadUrl: "https://huggingface.co/Qwen/Qwen2.5-1.5B-Instruct-GGUF/resolve/main/qwen2.5-1.5b-instruct-q4_k_m.gguf",
            Sha256: "6A1A2EB6D15622BF3C96857206351BA97E1AF16C30D7A74EE38970E434E9407E",
            MinBytes: 1_060_000_000,
            DisableThinking: false),

        new(
            Id: "qwen2.5-3b",
            DisplayName: "Qwen2.5 3B (best quality · ~2007 MB)",
            FileName: "qwen2.5-3b-instruct-q4_k_m.gguf",
            DownloadUrl: "https://huggingface.co/Qwen/Qwen2.5-3B-Instruct-GGUF/resolve/main/qwen2.5-3b-instruct-q4_k_m.gguf",
            Sha256: "626B4A6678B86442240E33DF819E00132D3BA7DDDFE1CDC4FBB18E0A9615C62D",
            MinBytes: 2_000_000_000,
            DisableThinking: false),

        new(
            Id: "qwen3-1.7b",
            DisplayName: "Qwen3 1.7B (newer · ~1749 MB)",
            FileName: "Qwen3-1.7B-Q8_0.gguf",
            DownloadUrl: "https://huggingface.co/Qwen/Qwen3-1.7B-GGUF/resolve/main/Qwen3-1.7B-Q8_0.gguf",
            Sha256: "061B54DAADE076B5D3362DAC252678D17DA8C68F07560BE70818CACE6590CB1A",
            MinBytes: 1_740_000_000,
            DisableThinking: true)
    ];

    /// <summary>The model used when nothing is configured — keeps the original 0.5B default.</summary>
    public static LocalModelPreset Default => All[0];

    /// <summary>Looks a preset up by id (case-insensitive). Returns null for unknown/blank ids.</summary>
    public static LocalModelPreset? Find(string? id) =>
        string.IsNullOrWhiteSpace(id)
            ? null
            : All.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>Resolves a persisted id to a preset, falling back to <see cref="Default"/>.</summary>
    public static LocalModelPreset Resolve(string? id) => Find(id) ?? Default;

    /// <summary>
    /// Builds the raw ChatML prompt sent to the model. Hybrid-reasoning models (Qwen3) get a
    /// trailing <c>/no_think</c> soft switch so their thinking block is skipped.
    /// </summary>
    public static string BuildPrompt(LocalModelPreset preset, string text)
    {
        string user = preset.DisableThinking ? text + "\n/no_think" : text;
        return
            "<|im_start|>system\n" +
            "You are a professional literary translator. Translate the following Chinese novel text into " +
            "natural, fluent English. Output ONLY the translation with no extra comments or notes.\n" +
            "<|im_end|>\n" +
            "<|im_start|>user\n" +
            user + "\n" +
            "<|im_end|>\n" +
            "<|im_start|>assistant\n";
    }
}
