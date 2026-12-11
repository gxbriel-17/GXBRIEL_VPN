using GXBRIEL.VPN.Domain.Enums;

namespace GXBRIEL.VPN.Application.Health;

public static class MeasurementPresentation
{
    public const string DefaultSpeedUrl = "https://cachefly.cachefly.net/50mb.test";
    public const string FallbackSpeedUrl = "https://speed.cloudflare.com/__down?bytes=50000000";

    public static string NormalizeSpeedUrl(string? url) =>
        string.IsNullOrWhiteSpace(url) || url.Contains("ovh.net", StringComparison.OrdinalIgnoreCase)
            ? DefaultSpeedUrl
            : url.Trim();

    public static bool IsExpectedProbeStatus(int actualStatus, int expectedStatus) => actualStatus == expectedStatus;

    public static string CoreStatus(ProbeFailureType failure) => failure switch
    {
        ProbeFailureType.NoCompatibleCore => "Нет ядра",
        ProbeFailureType.UnsupportedProtocol => "Не поддерживается",
        ProbeFailureType.BaselineUnavailable or ProbeFailureType.LocalDnsUnavailable => "Нет сети",
        ProbeFailureType.HealthTargetUnavailable => "Сбой тестового сайта",
        ProbeFailureType.Cancelled => "Отменён",
        ProbeFailureType.Unknown or ProbeFailureType.None => "Не проверен",
        _ => "Ошибка ядра"
    };

    public static string SpeedFailure(string source)
    {
        if (string.IsNullOrWhiteSpace(source)) return "Не удалось измерить скорость: нет ответа от сервера.";
        if (source.StartsWith("UnexpectedContentType:")) return "Тестовый сайт вернул страницу вместо файла. Выберите другой URL в настройках подключения.";
        if (source.StartsWith("HTTP/429")) return "Тестовый сайт ограничил запросы (HTTP 429). Повторите позже или смените URL.";
        if (source.StartsWith("HTTP/403")) return "Тестовый сайт заблокировал запрос (HTTP 403 Forbidden). Смените URL теста скорости.";
        if (source.StartsWith("HTTP/")) return $"Тестовый сайт вернул ошибку ({source}).";
        if (source == "InsufficientPayload") return "Получено слишком мало данных (менее 4 КБ) за время замера.";
        if (source == "NoCompatibleCore") return "Для этого сервера не найдено установленное сетевое ядро.";
        if (source == "UnsupportedProtocol") return "Протокол сервера не поддерживается установленными ядрами.";
        if (source.StartsWith("CoreFailedToListen")) return "Установленное ядро не открыло локальный порт для проверки. Повторите тест.";
        if (source.Contains("CanceledException") || source.Contains("Timeout") || source == "Timeout") return "Превышено время ожидания скачивания через сервер.";
        return $"Сбой замера скорости: {source}";
    }
}
