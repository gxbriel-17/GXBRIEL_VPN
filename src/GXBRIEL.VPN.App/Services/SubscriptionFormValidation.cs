namespace GXBRIEL.VPN.App.Services;

internal static class SubscriptionFormValidation
{
    // A year is ample for scheduled refreshes and keeps AddMinutes within range.
    internal const int MaxUpdateIntervalMinutes = 525600;

    internal static string Validate(string? url, int intervalMinutes)
    {
        if (!Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            || string.IsNullOrWhiteSpace(uri.Host))
        {
            return "Введите полный URL подписки, начинающийся с https:// или http://.";
        }

        if (intervalMinutes < 0 || intervalMinutes > MaxUpdateIntervalMinutes)
        {
            return $"Интервал: от 0 до {MaxUpdateIntervalMinutes} минут. 0 — обновлять вручную.";
        }

        return string.Empty;
    }
}
