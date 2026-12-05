using System;
using CommunityToolkit.Mvvm.ComponentModel;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;
using GXBRIEL.VPN.Domain.Security;

namespace GXBRIEL.VPN.App.ViewModels;
public sealed partial class SubscriptionItemViewModel : ObservableObject
{
    public string Id { get; }
    public string Name { get; }
    public string Url => MaskedUrl;
    public string MaskedUrl { get; }
    public bool Enabled { get; }
    public int NodeCount { get; }
    public int UpdateIntervalMinutes { get; }
    public string LastStatus { get; }
    public bool IsError { get; }
    public bool IsLocalOnly { get; }

    public string StatusBadge
    {
        get
        {
            if (IsLocalOnly)
            {
                return "Локальная";
            }

            if (!IsError)
            {
                return "Актуальна";
            }

            return "Ошибка";
        }
    }

    public string LastUpdatedText => LastUpdate;
    public string LastUpdate { get; }
    public string NextUpdate { get; }
    public int? HttpStatus { get; }
    public string FetchModeText { get; }
    public string ErrorDescription { get; }

    public string AutoUpdateSummary
    {
        get
        {
            if (UpdateIntervalMinutes <= 0)
            {
                return "Авто: Выкл (Вручную)";
            }

            return $"Авто: каждые {UpdateIntervalMinutes} мин";
        }
    }

    public string DetailsText
    {
        get
        {
            if (IsLocalOnly)
            {
                return $"Локальный импорт · {NodeCount} серверов · Добавлена {LastUpdate}";
            }

            if (IsError)
            {
                string value = (HttpStatus.HasValue ? $"HTTP {HttpStatus.Value} · " : string.Empty);
                return $"{value}{ErrorDescription} · {NodeCount} серверов · {LastUpdate} · {AutoUpdateSummary}";
            }

            return $"Актуальна · {NodeCount} серверов · Обновлено {LastUpdate} · {FetchModeText} · {AutoUpdateSummary}";
        }
    }

    public static bool IsLocalSubscriptionUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return false;
        string unprotected = SecretProtector.Unprotect(url).Trim();
        return unprotected.StartsWith("local://", StringComparison.OrdinalIgnoreCase)
            || unprotected.StartsWith("clipboard://", StringComparison.OrdinalIgnoreCase);
    }

    public SubscriptionItemViewModel(Subscription s)
    {
        Id = s.Id;
        string uri = SecretProtector.Unprotect(s.Url).Trim();
        IsLocalOnly = IsLocalSubscriptionUrl(s.Url);
        string text = s.Name;
        if (string.IsNullOrWhiteSpace(text))
        {
            text = ((!Uri.TryCreate(uri, UriKind.Absolute, out Uri? result) || string.IsNullOrWhiteSpace(result.Host))
                ? ("Подписка " + s.Id.Substring(0, Math.Min(6, s.Id.Length)))
                : result.Host);
        }

        Name = text;
        MaskedUrl = IsLocalOnly ? uri : SecretMasker.RedactUri(uri);
        Enabled = s.Enabled;
        NodeCount = s.LastImportedNodeCount;
        UpdateIntervalMinutes = s.UpdateIntervalMinutes;
        HttpStatus = s.LastHttpStatus;
        IsError = !IsLocalOnly && s.LastErrorType != SubscriptionErrorType.None;
        FetchModeText = s.FetchMode switch
        {
            SubscriptionFetchMode.Auto => "Способ: Авто",
            SubscriptionFetchMode.Direct => "Способ: Прямой",
            SubscriptionFetchMode.Proxy => "Способ: Через VPN",
            _ => "Способ: Авто",
        };
        ErrorDescription = s.LastErrorType switch
        {
            SubscriptionErrorType.DnsFailure => "Ошибка DNS",
            SubscriptionErrorType.ConnectTimeout => "Тайм-аут подключения",
            SubscriptionErrorType.ConnectionReset => "Сброс соединения (DPI)",
            SubscriptionErrorType.TlsHandshakeFailure => "Ошибка TLS",
            SubscriptionErrorType.CertificateFailure => "Недоверенный сертификат",
            SubscriptionErrorType.ProxyUnavailable => "VPN не подключен",
            SubscriptionErrorType.ProxyConnectionFailure => "Сбой локального прокси",
            SubscriptionErrorType.HttpStatusFailure => HttpStatus.HasValue ? $"Статус {HttpStatus.Value}" : "Сетевой сбой",
            SubscriptionErrorType.HttpNotFound => "404 Не найдено",
            SubscriptionErrorType.HttpUnauthorized => "401 Требуется авторизация",
            SubscriptionErrorType.HttpForbidden => "403 Доступ запрещен",
            SubscriptionErrorType.HttpRateLimited => "429 Превышен лимит",
            SubscriptionErrorType.HttpServerError => "5xx Ошибка сервера",
            SubscriptionErrorType.BodyTooLarge => "Слишком большой ответ",
            SubscriptionErrorType.EmptySubscription => "0 узлов (Пустая подписка)",
            SubscriptionErrorType.SanityCheckRejected => "Отклонено защитой",
            SubscriptionErrorType.Cancelled => "Отменено",
            _ => (!string.IsNullOrWhiteSpace(s.LastErrorMessage)) ? s.LastErrorMessage : "Сетевая ошибка",
        };
        LastStatus = IsLocalOnly ? "Локальный импорт" : (IsError ? ("Ошибка: " + ErrorDescription) : "Актуальна");
        DateTime? lastDt = s.LastSuccessAt ?? s.LastAttemptAt;
        LastUpdate = lastDt.HasValue
            ? lastDt.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm")
            : "Ещё не обновлялась";
        NextUpdate = ((s.NextUpdateAt.HasValue && s.UpdateIntervalMinutes > 0) ? s.NextUpdateAt.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm") : "Вручную");
    }
}