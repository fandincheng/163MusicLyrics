using System;
using System.Net;
using System.Net.Http;
using System.Threading;
using MusicLyricApp.Models;

namespace MusicLyricApp.Core.Service;

public static class NetworkClientFactory
{
    private static NetworkProxyModeEnum _proxyMode = NetworkProxyModeEnum.SYSTEM_PROXY;
    private static string _proxyHost = "";
    private static int _proxyPort = 80;
    private static string _proxyUsername = "";
    private static string _proxyPassword = "";

    /// <summary>
    /// 共享 SocketsHttpHandler，提供连接池复用，避免每次请求新建 TCP 连接。
    /// </summary>
    private static SocketsHttpHandler? _sharedHandler;

    /// <summary>
    /// 共享 HttpClient，基于共享 handler。用于 API 调用等常规请求。
    /// </summary>
    private static HttpClient? _sharedHttpClient;

    private static readonly object _syncRoot = new();

    public static void Configure(NetworkProxyModeEnum mode)
    {
        _proxyMode = mode;
        ResetSharedInstances();
    }

    public static void Configure(ConfigBean config)
    {
        Configure(config.NetworkProxyMode, config.ProxyHost, config.ProxyPort, config.ProxyUsername, config.ProxyPassword);
    }

    public static void Configure(NetworkProxyModeEnum mode, string? host, int port, string? username, string? password)
    {
        _proxyMode = mode;
        _proxyHost = host?.Trim() ?? "";
        _proxyPort = port;
        _proxyUsername = username ?? "";
        _proxyPassword = password ?? "";
        ResetSharedInstances();
    }

    /// <summary>
    /// 获取共享 HttpClient（带连接池）。常规 API 请求优先使用此实例。
    /// 注意：不设置全局 Timeout，避免单个请求超时导致整个 HttpClient 失效。
    /// 每次调用方应使用独立 CancellationTokenSource 控制单次请求超时。
    /// </summary>
    public static HttpClient SharedHttpClient
    {
        get
        {
            if (_sharedHttpClient == null)
            {
                lock (_syncRoot)
                {
                    _sharedHttpClient ??= new HttpClient(GetOrCreateHandler())
                    {
                        Timeout = Timeout.InfiniteTimeSpan
                    };
                }
            }

            return _sharedHttpClient;
        }
    }

    /// <summary>
    /// 创建基于共享 handler 的 HttpClient（连接池复用）。
    /// 不设置全局 Timeout，调用方应使用独立 CancellationTokenSource 控制超时。
    /// </summary>
    public static HttpClient CreateHttpClient()
    {
        return new HttpClient(GetOrCreateHandler(), disposeHandler: false)
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
    }

    /// <summary>
    /// 兼容旧调用的重载。timeoutSeconds 参数已忽略（不再设置全局超时），
    /// 调用方应使用独立 CancellationTokenSource 控制单次请求超时。
    /// </summary>
    [Obsolete("Use CreateHttpClient() with per-request CancellationToken instead.")]
    public static HttpClient CreateHttpClient(int timeoutSeconds)
    {
        return CreateHttpClient();
    }

    public static void ConfigureWebClient(WebClient client)
    {
        if (_proxyMode == NetworkProxyModeEnum.DIRECT_CONNECT)
        {
            client.Proxy = null;
            return;
        }

        if (_proxyMode == NetworkProxyModeEnum.HTTP_PROXY)
        {
            var proxy = BuildHttpProxy();
            client.Proxy = proxy;
            return;
        }

        client.Proxy = WebRequest.DefaultWebProxy;
    }

    private static SocketsHttpHandler GetOrCreateHandler()
    {
        if (_sharedHandler == null)
        {
            lock (_syncRoot)
            {
                if (_sharedHandler == null)
                {
                    var handler = new SocketsHttpHandler
                    {
                        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
                        PooledConnectionIdleTimeout = TimeSpan.FromMinutes(2),
                        MaxConnectionsPerServer = 32,
                        UseCookies = false,
                        AutomaticDecompression = DecompressionMethods.All,
                        ConnectTimeout = TimeSpan.FromSeconds(15)
                    };
                    ApplyProxyMode(handler);
                    _sharedHandler = handler;
                }
            }
        }

        return _sharedHandler;
    }

    private static void ResetSharedInstances()
    {
        lock (_syncRoot)
        {
            _sharedHttpClient?.Dispose();
            _sharedHttpClient = null;
            _sharedHandler?.Dispose();
            _sharedHandler = null;
        }
    }

    private static void ApplyProxyMode(SocketsHttpHandler handler)
    {
        if (_proxyMode == NetworkProxyModeEnum.DIRECT_CONNECT)
        {
            handler.UseProxy = false;
            handler.Proxy = null;
            return;
        }

        if (_proxyMode == NetworkProxyModeEnum.HTTP_PROXY)
        {
            var proxy = BuildHttpProxy();
            if (proxy == null)
            {
                handler.UseProxy = false;
                handler.Proxy = null;
                return;
            }

            handler.UseProxy = true;
            handler.Proxy = proxy;
            return;
        }

        handler.UseProxy = true;
        handler.Proxy = WebRequest.DefaultWebProxy;
    }

    private static IWebProxy? BuildHttpProxy()
    {
        if (string.IsNullOrWhiteSpace(_proxyHost) || _proxyPort <= 0)
        {
            return null;
        }

        var proxy = new WebProxy(new Uri($"http://{_proxyHost}:{_proxyPort}"));
        if (!string.IsNullOrWhiteSpace(_proxyUsername))
        {
            proxy.Credentials = new NetworkCredential(_proxyUsername, _proxyPassword ?? "");
        }

        return proxy;
    }
}
