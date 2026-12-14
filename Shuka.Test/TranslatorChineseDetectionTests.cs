using Shuka.Core;

namespace Shuka.Test;

/// <summary>
/// Covers the untranslated-Chinese heuristics in <see cref="Translator"/>. These decide whether
/// a provider's response is accepted or retried, so a regression shows up as English EPUBs
/// that are still full of Chinese text.
/// </summary>
public class TranslatorChineseDetectionTests
{
    private static readonly string LongChineseOriginal = string.Concat(Enumerable.Repeat("这是第一章的正文内容。", 6));

    // ── IsUntranslatedChinese ───────────────────────────────────────────────

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void IsUntranslatedChinese_BlankResult_IsUntranslated(string result)
    {
        Assert.True(Translator.IsUntranslatedChinese("你好世界", result));
    }

    [Fact]
    public void IsUntranslatedChinese_OriginalWithoutChinese_IsNeverFlagged()
    {
        Assert.False(Translator.IsUntranslatedChinese("Hello world", "你好"));
    }

    [Fact]
    public void IsUntranslatedChinese_EchoedText_IsUntranslated()
    {
        Assert.True(Translator.IsUntranslatedChinese("你好世界，这是测试。", "你好世界，这是测试。"));
    }

    [Fact]
    public void IsUntranslatedChinese_ShortChineseTitleTranslatedToEnglish_IsAccepted()
    {
        Assert.False(Translator.IsUntranslatedChinese("第一章", "Chapter One"));
    }

    [Fact]
    public void IsUntranslatedChinese_ShortTitleWithLeftoverChinese_IsUntranslated()
    {
        Assert.True(Translator.IsUntranslatedChinese("第一章", "Chapter 1 第一章"));
    }

    [Fact]
    public void IsUntranslatedChinese_LongBodyWithManyChinese_IsUntranslated()
    {
        Assert.True(Translator.IsUntranslatedChinese(
            LongChineseOriginal,
            "The story begins here. 仍然有中文未翻译而且还有很多。"));
    }

    [Fact]
    public void IsUntranslatedChinese_LongBodyFullyTranslated_IsAccepted()
    {
        Assert.False(Translator.IsUntranslatedChinese(
            LongChineseOriginal,
            "The story begins here and continues without a single Han character in sight."));
    }

    [Fact]
    public void IsUntranslatedChinese_LongBodyWithOneStrayChineseChar_IsAccepted()
    {
        string result = new string('a', 40) + "中";
        Assert.False(Translator.IsUntranslatedChinese(LongChineseOriginal, result));
    }

    [Fact]
    public void IsUntranslatedChinese_LongBodyWithFewChineseProperNouns_IsAccepted()
    {
        // 6 Han characters (>= the old 5-char cut-off) but only in 2-char bursts, so this is a
        // real translation that merely kept a few names and must not be rejected.
        Assert.False(Translator.IsUntranslatedChinese(
            LongChineseOriginal,
            "Li Ming (李明) met Zhang Wei (张伟) and Wang Fang (王芳) near the old temple."));
    }

    [Fact]
    public void IsUntranslatedChinese_LongBodyWithUntranslatedClause_IsUntranslated()
    {
        Assert.True(Translator.IsUntranslatedChinese(
            LongChineseOriginal,
            "The chapter opens quietly 这是一整段完全没有翻译的中文正文 and then continues."));
    }

    [Fact]
    public void IsUntranslatedChinese_LongBodyDominatedByChinese_IsUntranslated()
    {
        // Punctuation splits the text so no single run is long, but the result is still
        // overwhelmingly Chinese and must be rejected.
        Assert.True(Translator.IsUntranslatedChinese(
            LongChineseOriginal,
            "你好，世界。这是，测试，非常重要。"));
    }

    // ── ContainsUntranslatedChinese ─────────────────────────────────────────

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("plain english only")]
    public void ContainsUntranslatedChinese_NoChinese_IsFalse(string text)
    {
        Assert.False(Translator.ContainsUntranslatedChinese(text));
    }

    [Fact]
    public void ContainsUntranslatedChinese_FiveHanCharacters_IsTrue()
    {
        Assert.True(Translator.ContainsUntranslatedChinese("abc中文中文中def"));
    }

    [Fact]
    public void ContainsUntranslatedChinese_FourHanInShortText_IsTrue()
    {
        // 4 Han characters out of 4 is well above the 5% ratio.
        Assert.True(Translator.ContainsUntranslatedChinese("中文中文"));
    }

    [Fact]
    public void ContainsUntranslatedChinese_FourHanInLongText_IsFalse()
    {
        // 4 Han characters spread through 104 characters stays under both thresholds.
        Assert.False(Translator.ContainsUntranslatedChinese(new string('x', 100) + "中文中文"));
    }

    [Fact]
    public void ContainsUntranslatedChinese_ExactlyFivePercentRatio_IsNotFlagged()
    {
        // 1 Han character in 20 is exactly 5%, and the check is strictly greater-than.
        Assert.False(Translator.ContainsUntranslatedChinese(new string('x', 19) + "中"));
    }

    [Fact]
    public void ContainsUntranslatedChinese_JustOverFivePercentRatio_IsFlagged()
    {
        // 1 Han character in 19 is ~5.3%.
        Assert.True(Translator.ContainsUntranslatedChinese(new string('x', 18) + "中"));
    }

    [Fact]
    public void ContainsUntranslatedChinese_ExtensionABlockIsCounted()
    {
        Assert.True(Translator.ContainsUntranslatedChinese("\u3400\u3400\u3400\u3400\u3400"));
    }

    [Fact]
    public void ContainsUntranslatedChinese_CompatibilityIdeographsAreCounted()
    {
        Assert.True(Translator.ContainsUntranslatedChinese("\uF900\uF900\uF900\uF900\uF900"));
    }

    [Fact]
    public void ContainsUntranslatedChinese_CjkPunctuationIsNotCounted()
    {
        Assert.False(Translator.ContainsUntranslatedChinese("，。！？：；、"));
    }
}
