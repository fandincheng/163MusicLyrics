using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MusicLyricApp.Core.Service;
using MusicLyricApp.Core.Utils;

namespace MusicLyricApp.Core.Service.Music;

public abstract class BaseNativeApi(Func<string> cookieFunc)
{
    public const string Useragent =
        "Mozilla/5.0 (Windows NT 10.0; WOW64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/63.0.3239.132 Safari/537.36";

    private readonly string _defaultCookie = "NMTID=" + Guid.NewGuid();

    /// <summary>
    /// 单次 API 请求超时（秒）。
    /// </summary>
    private const int RequestTimeoutSeconds = 60;

    /// <summary>
    /// 请求失败最大重试次数（不含首次）。
    /// </summary>
    private const int MaxRetries = 2;

    protected abstract string HttpRefer();

    /// <summary>
    /// 发送 application/x-www-form-urlencoded POST 请求，使用共享 HttpClient 连接池。
    /// 每次请求使用独立 CancellationToken，单个请求超时不会影响其他请求；
    /// 超时/网络异常自动重试 MaxRetries 次。
    /// </summary>
    protected string SendPost(string url, Dictionary<string, string> paramDict)
    {
        return SendWithRetry(() =>
        {
            var cookie = cookieFunc.Invoke();
            if (string.IsNullOrWhiteSpace(cookie))
            {
                cookie = _defaultCookie;
            }

            using var request = new HttpRequestMessage(HttpMethod.Post, url);
            request.Headers.Referrer = new Uri(HttpRefer());
            request.Headers.UserAgent.ParseAdd(Useragent);
            request.Headers.Add("Cookie", cookie);
            request.Content = new FormUrlEncodedContent(paramDict);

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(RequestTimeoutSeconds));
            var response = NetworkClientFactory.SharedHttpClient
                .SendAsync(request, cts.Token).GetAwaiter().GetResult();
            response.EnsureSuccessStatusCode();
            return response.Content.ReadAsStringAsync(cts.Token).GetAwaiter().GetResult();
        });
    }

    /// <summary>
    /// 发送 application/json POST 请求，使用共享 HttpClient 连接池。
    /// 每次请求使用独立 CancellationToken，单个请求超时不会影响其他请求；
    /// 超时/网络异常自动重试 MaxRetries 次。
    /// </summary>
    protected string SendJsonPost(string url, Dictionary<string, object> paramDict)
    {
        return SendWithRetry(() =>
        {
            var cookie = cookieFunc.Invoke();
            if (string.IsNullOrWhiteSpace(cookie))
            {
                cookie = _defaultCookie;
            }

            using var request = new HttpRequestMessage(HttpMethod.Post, url);
            request.Headers.Referrer = new Uri(HttpRefer());
            request.Headers.UserAgent.ParseAdd(Useragent);
            request.Headers.Add("Cookie", cookie);
            request.Content = new StringContent(paramDict.ToJson(), Encoding.UTF8, "application/json");

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(RequestTimeoutSeconds));
            var response = NetworkClientFactory.SharedHttpClient
                .SendAsync(request, cts.Token).GetAwaiter().GetResult();
            response.EnsureSuccessStatusCode();
            return response.Content.ReadAsStringAsync(cts.Token).GetAwaiter().GetResult();
        });
    }

    /// <summary>
    /// 带重试的请求封装：超时/网络异常时递增退避重试，最多 MaxRetries 次。
    /// 仅对可恢复异常重试，其他异常直接抛出。
    /// </summary>
    private static T SendWithRetry<T>(Func<T> func)
    {
        Exception? lastEx = null;

        for (var attempt = 0; attempt <= MaxRetries; attempt++)
        {
            try
            {
                return func();
            }
            catch (Exception ex) when (
                ex is TaskCanceledException ||
                ex is OperationCanceledException ||
                ex is HttpRequestException ||
                ex is System.Net.WebException)
            {
                lastEx = ex;
                if (attempt < MaxRetries)
                {
                    // 递增退避：500ms → 1000ms
                    Thread.Sleep(500 * (attempt + 1));
                }
            }
        }

        throw lastEx!;
    }
}
