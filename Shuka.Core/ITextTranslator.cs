namespace Shuka.Core;

/// <summary>
/// Platform-agnostic text translator (Android: <see cref="Translator"/>; Windows: WindowsTranslator).
/// </summary>
public interface ITextTranslator
{
    Task<string> Translate(string text, Action<string>? log = null,
        CancellationToken ct = default);

    Task<string> TranslateTitle(string text, CancellationToken ct = default) =>
        Translate(text, null, ct);

    bool IsRateLimited => false;
}
