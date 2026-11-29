using System;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using MusicLyricApp.Models;

namespace MusicLyricApp.Core.Service;

public static class NetworkClientFactory
{
    private static NetworkProxyModeEnum _proxyMode = NetworkProxyModeEnum.SYSTEM_PROXY;
    private static string _proxyHost = "";
    private static int _proxyPort = 80;
    private static string _proxyUsername = "";
    private static string _proxyPassword = "";

    public static void Configure(NetworkProxyModeEnum mode)
    {
        _proxyMode = mode;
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
    }

    private static readonly object HandlerLock = new();
    private static SocketsHttpHandler? _sharedHandler;
    private static string _sharedHandlerKey = "";

    /// <summary>
    /// One connection pool for the whole process. Every call used to create its own handler, so each request
    /// opened a fresh TCP/TLS connection; searching and saving a batch of songs paid that handshake hundreds of
    /// times. The pool is rebuilt only when the proxy settings change.
    /// </summary>
    private static SocketsHttpHandler GetSharedHandler()
    {
        var key = string.Join("|", _proxyMode, _proxyHost, _proxyPort, _proxyUsername, _proxyPassword);

        lock (HandlerLock)
        {
            if (_sharedHandler != null && _sharedHandlerKey == key)
            {
                return _sharedHandler;
            }

            var handler = new SocketsHttpHandler
            {
                PooledConnectionLifetime = TimeSpan.FromMinutes(10),
                PooledConnectionIdleTimeout = TimeSpan.FromSeconds(90),
                MaxConnectionsPerServer = 64,
                EnableMultipleHttp2Connections = true,
                AutomaticDecompression = DecompressionMethods.All,
                ConnectTimeout = TimeSpan.FromSeconds(15),
                ResponseDrainTimeout = TimeSpan.FromSeconds(5)
            };

            switch (_proxyMode)
            {
                case NetworkProxyModeEnum.DIRECT_CONNECT:
                    handler.UseProxy = false;
                    handler.Proxy = null;
                    break;
                case NetworkProxyModeEnum.HTTP_PROXY:
                    var proxy = BuildHttpProxy();
                    handler.UseProxy = proxy != null;
                    handler.Proxy = proxy;
                    break;
                default:
                    handler.UseProxy = true;
                    handler.Proxy = HttpClient.DefaultProxy;
                    break;
            }

            var previous = _sharedHandler;
            _sharedHandler = handler;
            _sharedHandlerKey = key;

            // Give in-flight requests on the old pool a moment before it is torn down.
            if (previous != null)
            {
                _ = Task.Run(async () =>
                {
                    await Task.Delay(TimeSpan.FromSeconds(15)).ConfigureAwait(false);
                    previous.Dispose();
                });
            }

            return handler;
        }
    }

    public static HttpClient CreateHttpClient(int timeoutSeconds = 30)
    {
        // disposeHandler: false - the pooled handler outlives every individual client.
        return new HttpClient(GetSharedHandler(), disposeHandler: false)
        {
            Timeout = TimeSpan.FromSeconds(timeoutSeconds)
        };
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

    private static void ApplyProxyMode(HttpClientHandler handler)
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
