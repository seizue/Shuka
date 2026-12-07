namespace Shuka.Core;

/// <summary>
/// Base exception for unrecoverable translation errors (such as a missing offline model)
/// that should abort the translation pipeline immediately instead of being retried.
/// </summary>
public class TranslationFatalException : Exception
{
    public TranslationFatalException() { }
    public TranslationFatalException(string message) : base(message) { }
    public TranslationFatalException(string message, Exception inner) : base(message, inner) { }
}
