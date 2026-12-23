using Shuka.Core;

namespace Shuka.Test;

/// <summary>
/// Tests for the offline local-LLM model catalog and its prompt builder
/// (the model picker exposed by the Windows build).
/// </summary>
public class LocalModelCatalogTests
{
    [Fact]
    public void Default_IsTheHistoricalSmallestModel()
    {
        // The default must stay the 0.5B model with the original file name and pinned hash so
        // users who already downloaded it are not forced to re-download after upgrading.
        Assert.Equal("qwen2.5-0.5b", LocalModelCatalog.Default.Id);
        Assert.Equal("qwen2.5-0.5b-instruct-q4_k_m.gguf", LocalModelCatalog.Default.FileName);
        Assert.Equal(
            "74A4DA8C9FDBCD15BD1F6D01D621410D31C6FC00986F5EB687824E7B93D7A9DB",
            LocalModelCatalog.Default.Sha256);
    }

    [Theory]
    [InlineData("qwen2.5-0.5b")]
    [InlineData("qwen2.5-1.5b")]
    [InlineData("qwen2.5-3b")]
    [InlineData("qwen3-1.7b")]
    public void Catalog_ContainsTheExpectedModels(string id)
    {
        Assert.NotNull(LocalModelCatalog.Find(id));
    }

    [Fact]
    public void AllPresets_HaveUniqueIdsAndFileNames()
    {
        Assert.Equal(
            LocalModelCatalog.All.Count,
            LocalModelCatalog.All.Select(p => p.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count());

        Assert.Equal(
            LocalModelCatalog.All.Count,
            LocalModelCatalog.All.Select(p => p.FileName).Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public void AllPresets_AreWellFormed()
    {
        foreach (var p in LocalModelCatalog.All)
        {
            Assert.False(string.IsNullOrWhiteSpace(p.Id));
            Assert.False(string.IsNullOrWhiteSpace(p.DisplayName));
            Assert.True(p.MinBytes > 0, $"{p.Id}: MinBytes must be positive.");

            Assert.EndsWith(".gguf", p.FileName, StringComparison.OrdinalIgnoreCase);

            Assert.StartsWith("https://", p.DownloadUrl, StringComparison.OrdinalIgnoreCase);
            Assert.EndsWith("/" + p.FileName, p.DownloadUrl, StringComparison.OrdinalIgnoreCase);

            Assert.True(p.Sha256.Length == 64 && p.Sha256.All(Uri.IsHexDigit),
                $"{p.Id}: Sha256 must be 64 hex chars.");
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("does-not-exist")]
    public void Find_ReturnsNull_ForBlankOrUnknownIds(string? id)
    {
        Assert.Null(LocalModelCatalog.Find(id));
    }

    [Fact]
    public void Find_IsCaseInsensitive()
    {
        Assert.Equal("qwen2.5-3b", LocalModelCatalog.Find("QWEN2.5-3B")?.Id);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("bogus")]
    public void Resolve_FallsBackToDefault(string? id)
    {
        Assert.Same(LocalModelCatalog.Default, LocalModelCatalog.Resolve(id));
    }

    [Fact]
    public void Resolve_ReturnsTheMatchingPreset()
    {
        Assert.Equal("qwen2.5-1.5b", LocalModelCatalog.Resolve("qwen2.5-1.5b").Id);
    }

    [Fact]
    public void BuildPrompt_OmitsNoThink_ForStandardModels()
    {
        string prompt = LocalModelCatalog.BuildPrompt(LocalModelCatalog.Resolve("qwen2.5-3b"), "你好世界");

        Assert.DoesNotContain("/no_think", prompt);
        Assert.Contains("你好世界", prompt);
    }

    [Fact]
    public void BuildPrompt_AppendsNoThink_ForThinkingModels()
    {
        // Qwen3 emits a chain-of-thought block unless told /no_think; it must never leak into
        // the translation, so the soft switch has to be present.
        string prompt = LocalModelCatalog.BuildPrompt(LocalModelCatalog.Resolve("qwen3-1.7b"), "你好世界");

        Assert.Contains("/no_think", prompt);
        Assert.Contains("你好世界", prompt);
    }

    [Fact]
    public void BuildPrompt_UsesChatMlStructure()
    {
        string prompt = LocalModelCatalog.BuildPrompt(LocalModelCatalog.Default, "text");

        Assert.StartsWith("<|im_start|>system\n", prompt);
        Assert.Contains("<|im_end|>\n<|im_start|>user\n", prompt);
        Assert.EndsWith("<|im_start|>assistant\n", prompt);
        Assert.Contains("professional literary translator", prompt);
    }
}
