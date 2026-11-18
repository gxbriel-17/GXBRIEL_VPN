using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using GXBRIEL.VPN.Application.Contracts;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;
using GXBRIEL.VPN.Domain.Security;

namespace GXBRIEL.VPN.Infrastructure.Subscriptions;

public sealed class SubscriptionFetcher : ISubscriptionFetcher
{
    private readonly HttpClient? _injectedClient;
    public const int MaxResponseBytes = 10 * 1024 * 1024; // 10 MB
    public const int DefaultTimeoutSeconds = 20;

    public static string DefaultUserAgent => "v2rayN/7.8.9";

    public SubscriptionFetcher(HttpClient? injectedClient = null)
    {
        _injectedClient = injectedClient;
    }

    public async Task<SubscriptionFetchResult> FetchAsync(
        Subscription subscription,
        string? localProxyEndpoint = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(subscription);

        if (string.IsNullOrWhiteSpace(subscription.Url))
        {
            return new SubscriptionFetchResult
            {
                StatusCode = null,
                ErrorType = SubscriptionErrorType.InvalidContent,
                ErrorMessage = "URL подписки не указан."
            };
        }

        var mode = subscription.FetchMode;

        // 1. Explicit PROXY mode
        if (mode is SubscriptionFetchMode.Proxy or SubscriptionFetchMode.ThroughCurrentProxy)
        {
            if (string.IsNullOrWhiteSpace(localProxyEndpoint))
            {
                return new SubscriptionFetchResult
                {
                    StatusCode = null,
                    ErrorType = SubscriptionErrorType.ProxyUnavailable,
                    ErrorMessage = "Режим загрузки требует активного подключения к VPN, но локальный прокси не запущен."
                };
            }
            return await ExecuteFetchAsync(subscription, localProxyEndpoint, ct);
        }

        // 2. Explicit DIRECT mode
        if (mode == SubscriptionFetchMode.Direct)
        {
            return await ExecuteFetchAsync(subscription, proxyEndpoint: null, ct);
        }

        // 3. AUTO mode (Default)
        if (!string.IsNullOrWhiteSpace(localProxyEndpoint))
        {
            // When GX is connected: Try Proxy first
            var proxyResult = await ExecuteFetchAsync(subscription, localProxyEndpoint, ct);
            if (proxyResult.IsSuccess || proxyResult.IsNotModified)
            {
                proxyResult.AttemptDetails = $"Успешно через локальный прокси ({localProxyEndpoint})";
                return proxyResult;
            }

            // Fallback to Direct if proxy failed with a network/proxy issue
            if (IsTransientNetworkError(proxyResult.ErrorType))
            {
                var directResult = await ExecuteFetchAsync(subscription, proxyEndpoint: null, ct);
                if (directResult.IsSuccess || directResult.IsNotModified)
                {
                    directResult.AttemptDetails = $"Прокси ({localProxyEndpoint}) вернул ошибку [{proxyResult.ErrorType}], успешно через прямое соединение (Direct)";
                    return directResult;
                }

                // Both failed
                directResult.AttemptDetails = $"Попытка через прокси: [{proxyResult.ErrorType}: {proxyResult.ErrorMessage}]; Прямое соединение: [{directResult.ErrorType}: {directResult.ErrorMessage}]";
                return directResult;
            }

            return proxyResult;
        }
        else
        {
            // When GX is disconnected: Try Direct
            var directResult = await ExecuteFetchAsync(subscription, proxyEndpoint: null, ct);
            if (directResult.IsSuccess || directResult.IsNotModified)
            {
                directResult.AttemptDetails = "Успешно через прямое соединение (Direct)";
                return directResult;
            }

            // Bootstrap failure: explain clearly to user that VPN connection is needed for blocked sources
            directResult.ErrorMessage = "Не удалось загрузить подписку напрямую. Для загрузки через VPN сначала требуется рабочее подключение или импорт хотя бы одного узла.";
            directResult.AttemptDetails = "Прямое соединение не удалось (VPN отключен).";
            return directResult;
        }
    }

    private async Task<SubscriptionFetchResult> ExecuteFetchAsync(
        Subscription subscription,
        string? proxyEndpoint,
        CancellationToken ct)
    {
        HttpClient client;
        var shouldDisposeClient = false;

        if (_injectedClient != null)
        {
            client = _injectedClient;
        }
        else if (!string.IsNullOrWhiteSpace(proxyEndpoint))
        {
            client = CreateProxyHttpClient(proxyEndpoint);
            shouldDisposeClient = true;
        }
        else
        {
            client = CreateDirectHttpClient();
            shouldDisposeClient = true;
        }

        try
        {
            var rawUrl = subscription.Url.Trim();
            string? host = null;
            if (Uri.TryCreate(rawUrl, UriKind.Absolute, out var parsedUri))
            {
                host = parsedUri.Host;
            }

            using var request = new HttpRequestMessage(HttpMethod.Get, rawUrl);
            var ua = !string.IsNullOrWhiteSpace(subscription.CustomUserAgent) 
                ? subscription.CustomUserAgent 
                : DefaultUserAgent;

            request.Headers.TryAddWithoutValidation("User-Agent", ua);
            request.Headers.Accept.ParseAdd("*/*");

            if (parsedUri != null && !string.IsNullOrEmpty(parsedUri.UserInfo))
            {
                var authBytes = Encoding.UTF8.GetBytes(parsedUri.UserInfo);
                request.Headers.TryAddWithoutValidation("Authorization", "Basic " + Convert.ToBase64String(authBytes));
            }

            // Conditional headers
            if (!string.IsNullOrWhiteSpace(subscription.ETag))
            {
                request.Headers.TryAddWithoutValidation("If-None-Match", subscription.ETag);
            }
            if (!string.IsNullOrWhiteSpace(subscription.LastModified))
            {
                request.Headers.TryAddWithoutValidation("If-Modified-Since", subscription.LastModified);
            }

            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            var statusCode = (int)response.StatusCode;

            if (response.StatusCode == HttpStatusCode.NotModified)
            {
                return new SubscriptionFetchResult
                {
                    StatusCode = 304,
                    ErrorType = SubscriptionErrorType.None,
                    ETag = subscription.ETag,
                    LastModified = subscription.LastModified
                };
            }

            if (!response.IsSuccessStatusCode)
            {
                return ClassifyHttpError(response.StatusCode, SecretMasker.RedactUri(subscription.Url));
            }

            // Bounded stream reading
            var (content, byteCount, tooLarge) = await ReadBoundedStringAsync(response.Content, MaxResponseBytes, ct);
            if (tooLarge)
            {
                return new SubscriptionFetchResult
                {
                    StatusCode = statusCode,
                    ErrorType = SubscriptionErrorType.BodyTooLarge,
                    ErrorMessage = $"Размер ответа превысил допустимый лимит {MaxResponseBytes / 1024 / 1024} МБ."
                };
            }

            var etag = response.Headers.ETag?.Tag;
            var lastModified = response.Content.Headers.LastModified?.ToString("R");
            var contentHash = ComputeContentHash(content);

            return new SubscriptionFetchResult
            {
                StatusCode = statusCode,
                Content = content,
                ByteCount = byteCount,
                ETag = etag,
                LastModified = lastModified,
                ContentHash = contentHash,
                ErrorType = SubscriptionErrorType.None
            };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return new SubscriptionFetchResult
            {
                StatusCode = null,
                ErrorType = SubscriptionErrorType.Cancelled,
                ErrorMessage = "Загрузка подписки была отменена."
            };
        }
        catch (OperationCanceledException)
        {
            return new SubscriptionFetchResult
            {
                StatusCode = null,
                ErrorType = SubscriptionErrorType.ConnectTimeout,
                ErrorMessage = "Превышено время ожидания ответа от сервера подписки (Connect Timeout)."
            };
        }
        catch (HttpRequestException ex)
        {
            string? targetHost = null;
            if (Uri.TryCreate(subscription.Url, UriKind.Absolute, out var u)) targetHost = u.Host;
            return ClassifyHttpRequestException(ex, targetHost, proxyEndpoint);
        }
        catch (Exception ex)
        {
            return new SubscriptionFetchResult
            {
                StatusCode = null,
                ErrorType = SubscriptionErrorType.UnknownNetworkError,
                ErrorMessage = $"Сбой загрузки подписки: {ex.Message}"
            };
        }
        finally
        {
            if (shouldDisposeClient)
            {
                client.Dispose();
            }
        }
    }

    private static SocketsHttpHandler CreateBaseHandler(IWebProxy? webProxy)
    {
        return new SocketsHttpHandler
        {
            Proxy = webProxy,
            UseProxy = webProxy != null,
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 10,
            ConnectTimeout = TimeSpan.FromSeconds(15),
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            AutomaticDecompression = DecompressionMethods.All,
            SslOptions = new SslClientAuthenticationOptions
            {
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13
                // Strict TLS validation preserved. Never bypass certs.
            }
        };
    }

    public static HttpClient CreateDirectHttpClient()
    {
        var handler = CreateBaseHandler(webProxy: null);
        return new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(DefaultTimeoutSeconds)
        };
    }

    public static HttpClient CreateProxyHttpClient(string proxyEndpoint)
    {
        var normalized = (proxyEndpoint ?? string.Empty).Trim();
        if (!normalized.Contains("://", StringComparison.Ordinal))
        {
            normalized = $"socks5://{normalized}";
        }
        var uri = new Uri(normalized);
        var webProxy = new WebProxy(uri);
        var handler = CreateBaseHandler(webProxy);
        return new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(DefaultTimeoutSeconds)
        };
    }

    private static async Task<(string Content, long ByteCount, bool TooLarge)> ReadBoundedStringAsync(
        HttpContent httpContent,
        int maxBytes,
        CancellationToken ct)
    {
        await using var stream = await httpContent.ReadAsStreamAsync(ct);
        using var ms = new MemoryStream();
        var buffer = new byte[8192];
        long totalBytes = 0;

        while (true)
        {
            var read = await stream.ReadAsync(buffer, ct);
            if (read == 0) break;

            totalBytes += read;
            if (totalBytes > maxBytes)
            {
                return (string.Empty, totalBytes, true);
            }

            ms.Write(buffer, 0, read);
        }

        var content = Encoding.UTF8.GetString(ms.ToArray());
        return (content, totalBytes, false);
    }

    private static SubscriptionFetchResult ClassifyHttpError(HttpStatusCode status, string redactedUrl)
    {
        var code = (int)status;
        var (errorType, message) = status switch
        {
            HttpStatusCode.NotFound => (SubscriptionErrorType.HttpNotFound, $"Сервер вернул 404 Not Found для {redactedUrl}"),
            HttpStatusCode.Unauthorized => (SubscriptionErrorType.HttpUnauthorized, "Ошибка авторизации (401 Unauthorized)."),
            HttpStatusCode.Forbidden => (SubscriptionErrorType.HttpForbidden, "Доступ к подписке запрещен (403 Forbidden)."),
            HttpStatusCode.TooManyRequests => (SubscriptionErrorType.HttpRateLimited, "Превышен лимит запросов (429 Too Many Requests)."),
            _ when code >= 500 => (SubscriptionErrorType.HttpServerError, $"Ошибка на стороне сервера ({code})."),
            _ => (SubscriptionErrorType.HttpStatusFailure, $"HTTP-запрос завершился со статусом {code}.")
        };

        return new SubscriptionFetchResult
        {
            StatusCode = code,
            ErrorType = errorType,
            ErrorMessage = message
        };
    }

    private static SubscriptionFetchResult ClassifyHttpRequestException(
        HttpRequestException ex, 
        string? host, 
        string? proxyEndpoint)
    {
        var targetText = !string.IsNullOrWhiteSpace(host) ? $" к {host}" : string.Empty;

        if (ex.InnerException is SocketException sockEx)
        {
            if (sockEx.SocketErrorCode is SocketError.HostNotFound or SocketError.NoData)
            {
                return new SubscriptionFetchResult
                {
                    StatusCode = null,
                    ErrorType = SubscriptionErrorType.DnsFailure,
                    ErrorMessage = $"Ошибка разрешения DNS{targetText}: хост не найден."
                };
            }

            if (sockEx.SocketErrorCode is SocketError.TimedOut)
            {
                return new SubscriptionFetchResult
                {
                    StatusCode = null,
                    ErrorType = SubscriptionErrorType.ConnectTimeout,
                    ErrorMessage = $"Тайм-аут подключения{targetText} (Connect Timeout)."
                };
            }

            if (sockEx.SocketErrorCode is SocketError.ConnectionReset or SocketError.ConnectionAborted)
            {
                return new SubscriptionFetchResult
                {
                    StatusCode = null,
                    ErrorType = SubscriptionErrorType.ConnectionReset,
                    ErrorMessage = $"Соединение{targetText} сброшено (Connection Reset / DPI блокировка)."
                };
            }

            if (sockEx.SocketErrorCode is SocketError.ConnectionRefused)
            {
                if (!string.IsNullOrWhiteSpace(proxyEndpoint))
                {
                    return new SubscriptionFetchResult
                    {
                        StatusCode = null,
                        ErrorType = SubscriptionErrorType.ProxyConnectionFailure,
                        ErrorMessage = $"Не удалось подключиться к локальному прокси ({proxyEndpoint}): в соединении отказано."
                    };
                }

                return new SubscriptionFetchResult
                {
                    StatusCode = null,
                    ErrorType = SubscriptionErrorType.ConnectionReset,
                    ErrorMessage = $"В соединении{targetText} отказано (Connection Refused)."
                };
            }

            if (sockEx.SocketErrorCode is SocketError.NetworkUnreachable or SocketError.HostUnreachable)
            {
                return new SubscriptionFetchResult
                {
                    StatusCode = null,
                    ErrorType = SubscriptionErrorType.UnknownNetworkError,
                    ErrorMessage = $"Сетевой маршрут недоступен: {sockEx.SocketErrorCode}"
                };
            }
        }

        if (ex.InnerException is AuthenticationException authEx)
        {
            if (authEx.Message.Contains("certificate", StringComparison.OrdinalIgnoreCase) ||
                authEx.Message.Contains("untrusted", StringComparison.OrdinalIgnoreCase) ||
                authEx.Message.Contains("chain", StringComparison.OrdinalIgnoreCase))
            {
                return new SubscriptionFetchResult
                {
                    StatusCode = null,
                    ErrorType = SubscriptionErrorType.CertificateFailure,
                    ErrorMessage = $"Сертификат сервера{targetText} не прошел проверку подлинности."
                };
            }

            return new SubscriptionFetchResult
            {
                StatusCode = null,
                ErrorType = SubscriptionErrorType.TlsHandshakeFailure,
                ErrorMessage = $"Сбой защищенного рукопожатия TLS/SSL{targetText}: {authEx.Message}"
            };
        }

        if (ex.HttpRequestError == HttpRequestError.NameResolutionError)
        {
            return new SubscriptionFetchResult
            {
                StatusCode = null,
                ErrorType = SubscriptionErrorType.DnsFailure,
                ErrorMessage = $"Ошибка разрешения DNS{targetText}."
            };
        }

        if (ex.HttpRequestError == HttpRequestError.ConnectionError)
        {
            return new SubscriptionFetchResult
            {
                StatusCode = null,
                ErrorType = SubscriptionErrorType.ConnectionReset,
                ErrorMessage = $"Ошибка сетевого подключения{targetText} (сброс или блокировка соединения)."
            };
        }

        if (ex.HttpRequestError == HttpRequestError.SecureConnectionError)
        {
            return new SubscriptionFetchResult
            {
                StatusCode = null,
                ErrorType = SubscriptionErrorType.TlsHandshakeFailure,
                ErrorMessage = $"Ошибка установки TLS-соединения{targetText}."
            };
        }

        if (ex.StatusCode.HasValue)
        {
            var code = (int)ex.StatusCode.Value;
            return new SubscriptionFetchResult
            {
                StatusCode = code,
                ErrorType = SubscriptionErrorType.HttpStatusFailure,
                ErrorMessage = $"Сервер вернул HTTP {code}."
            };
        }

        return new SubscriptionFetchResult
        {
            StatusCode = null,
            ErrorType = SubscriptionErrorType.UnknownNetworkError,
            ErrorMessage = $"Сетевая ошибка при обращении{targetText}: {ex.Message}"
        };
    }

    private static bool IsTransientNetworkError(SubscriptionErrorType type)
    {
        return type is SubscriptionErrorType.UnknownNetworkError
                    or SubscriptionErrorType.DnsFailure
                    or SubscriptionErrorType.ConnectTimeout
                    or SubscriptionErrorType.ConnectionReset
                    or SubscriptionErrorType.TlsHandshakeFailure
                    or SubscriptionErrorType.ProxyUnavailable
                    or SubscriptionErrorType.ProxyConnectionFailure;
    }

    private static string ComputeContentHash(string content)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(content));
        return Convert.ToHexStringLower(bytes);
    }
}
