using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Text;
using MusicLyricApp.Core.Utils;

namespace MusicLyricApp.Core.Service.Music;

public abstract class BaseNativeApi(Func<string> cookieFunc, Func<HttpClient>? httpClientFactory = null)
{
    public const string Useragent =
        "Mozilla/5.0 (Windows NT 10.0; WOW64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/63.0.3239.132 Safari/537.36";

    private readonly string _defaultCookie = "NMTID=" + Guid.NewGuid();

    protected abstract string HttpRefer();

    protected string SendPost(string url, Dictionary<string, string> paramDict)
    {
        using var content = new FormUrlEncodedContent(paramDict);
        return Send(url, content);
    }

    protected virtual string SendJsonPost(string url, Dictionary<string, object> paramDict)
    {
        using var content = new StringContent(paramDict.ToJson(), Encoding.UTF8, "application/json");
        return Send(url, content);
    }

    /// <summary>Attempts per request; the music APIs rate-limit bursts, and a retry is far cheaper than a failed save.</summary>
    private const int MaxAttempts = 3;

    private string Send(string url, HttpContent content)
    {
        Exception? lastError = null;

        for (var attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            using var client = httpClientFactory?.Invoke() ?? NetworkClientFactory.CreateHttpClient();
            var cookie = cookieFunc.Invoke();
            client.DefaultRequestHeaders.TryAddWithoutValidation("Cookie",
                string.IsNullOrWhiteSpace(cookie) ? _defaultCookie : cookie);
            client.DefaultRequestHeaders.Referrer = new Uri(HttpRefer());
            client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", Useragent);

            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                using var response = client.PostAsync(url, content, cts.Token).GetAwaiter().GetResult();

                if (attempt < MaxAttempts && IsTransient(response.StatusCode))
                {
                    Thread.Sleep(RetryDelay(attempt));
                    continue;
                }

                response.EnsureSuccessStatusCode();
                return response.Content.ReadAsStringAsync(cts.Token).GetAwaiter().GetResult();
            }
            catch (Exception ex) when (attempt < MaxAttempts && IsTransient(ex))
            {
                lastError = ex;
                Thread.Sleep(RetryDelay(attempt));
            }
        }

        throw lastError ?? new HttpRequestException($"{url} failed after {MaxAttempts} attempts");
    }

    private static bool IsTransient(HttpStatusCode statusCode) => (int)statusCode is 408 or 425 or 429 or 500
        or 502 or 503 or 504;

    private static bool IsTransient(Exception ex) =>
        ex is HttpRequestException or TaskCanceledException or IOException;

    /// <summary>Short backoff; keeps a whole batch moving while still easing off a rate-limited API.</summary>
    private static TimeSpan RetryDelay(int attempt) => TimeSpan.FromMilliseconds(attempt == 1 ? 400 : 1200);
}
