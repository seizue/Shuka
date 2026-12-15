using System.Net;
using Shuka.Core;

namespace Shuka.Test;

/// <summary>
/// Covers the Yandex fallback layer added behind Bing. The GTranslate library exposes no
/// CancellationToken, so <see cref="Translator.CallYandex"/> races the call against a timeout:
/// a hung endpoint must surface as a <see cref="TimeoutException"/> (letting the pipeline fall
/// through to the next engine) rather than freeze the whole translation.
/// </summary>
public class TranslatorYandexTests
{
    /// <summary>An <see cref="HttpMessageHandler"/> that accepts a request but never completes it
    /// until <see cref="Release"/> is called — simulating an unresponsive endpoint.</summary>
    private sealed class HangingHandler : HttpMessageHandler
    {
        private readonly TaskCompletionSource _release =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Release() => _release.TrySetResult();

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await _release.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("[]")
            };
        }
    }

    [Fact]
    public async Task CallYandex_TimesOut_WhenEndpointNeverResponds()
    {
        var handler = new HangingHandler();
        using var http = new HttpClient(handler);
        using var translator = new Translator(http, new TranslationState());

        await Assert.ThrowsAsync<TimeoutException>(() =>
            translator.CallYandex("你好世界", CancellationToken.None, TimeSpan.FromMilliseconds(200)));

        handler.Release();
    }

    [Fact]
    public async Task CallYandex_PropagatesCancellation()
    {
        var handler = new HangingHandler();
        using var http = new HttpClient(handler);
        using var translator = new Translator(http, new TranslationState());

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            translator.CallYandex("你好世界", cts.Token));

        handler.Release();
    }
}
