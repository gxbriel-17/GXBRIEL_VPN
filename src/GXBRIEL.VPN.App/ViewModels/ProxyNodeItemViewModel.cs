using System;
using System.CodeDom.Compiler;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using CommunityToolkit.Mvvm.ComponentModel;
using GXBRIEL.VPN.Application.Health;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Helpers;
using GXBRIEL.VPN.Domain.Models;

namespace GXBRIEL.VPN.App.ViewModels;
public sealed partial class ProxyNodeItemViewModel : ObservableObject
{
    [ObservableProperty]
    [NotifyPropertyChangedFor("StatusRank")]
    private bool _isActive;
    [ObservableProperty]
    private bool _isFavorite;
    [ObservableProperty]
    [NotifyPropertyChangedFor("HealthStatusText")]
    [NotifyPropertyChangedFor("HealthHint")]
    [NotifyPropertyChangedFor("HealthAgeText")]
    [NotifyPropertyChangedFor("LastResultText")]
    [NotifyPropertyChangedFor("StatusRank")]
    private string _status = "Не проверен";
    [ObservableProperty]
    [NotifyPropertyChangedFor("LatencyMsText")]
    [NotifyPropertyChangedFor("LatencyColor")]
    private string _latency = "—";
    [ObservableProperty]
    [NotifyPropertyChangedFor("SpeedMbpsText")]
    [NotifyPropertyChangedFor("SpeedColor")]
    [NotifyPropertyChangedFor("ServerMetaText")]
    private string _speed = "—";
    [ObservableProperty]
    private string _speedDetails = "Скорость ещё не измерена.";
    [ObservableProperty]
    private string _jitter = "—";
    [ObservableProperty]
    private string _p95Latency = "—";
    [ObservableProperty]
    [NotifyPropertyChangedFor("ScoreText")]
    private string _score = "—";
    [ObservableProperty]
    private string _confidence = "—";
    [ObservableProperty]
    [NotifyPropertyChangedFor("HealthHint")]
    [NotifyPropertyChangedFor("LastResultText")]
    private string _failureReason = "—";
    [ObservableProperty]
    [NotifyPropertyChangedFor("HealthHint")]
    [NotifyPropertyChangedFor("HealthAgeText")]
    [NotifyPropertyChangedFor("LastResultText")]
    [NotifyPropertyChangedFor("LastTestedSortTicks")]
    private string _lastTestedText = "Не проверялся";
    [ObservableProperty]
    [NotifyPropertyChangedFor("HealthAgeText")]
    [NotifyPropertyChangedFor("HealthHint")]
    [NotifyPropertyChangedFor("LastResultText")]
    [NotifyPropertyChangedFor("LastTestedSortTicks")]
    private DateTime? _lastTestedAt;
    [ObservableProperty]
    [NotifyPropertyChangedFor("HealthHint")]
    [NotifyPropertyChangedFor("LastResultText")]
    private bool _isTesting;
    [ObservableProperty]
    [NotifyPropertyChangedFor("HealthHint")]
    [NotifyPropertyChangedFor("HealthAgeText")]
    [NotifyPropertyChangedFor("LastResultText")]
    private bool _hasMeasuredHealth;
    [ObservableProperty]
    [NotifyPropertyChangedFor("LatencyColor")]
    private int _latencyVal = int.MaxValue;
    [ObservableProperty]
    [NotifyPropertyChangedFor("SpeedColor")]
    [NotifyPropertyChangedFor("ServerMetaText")]
    private double _speedVal = -1.0;
    [ObservableProperty]
    [NotifyPropertyChangedFor("HealthHint")]
    [NotifyPropertyChangedFor("LastResultText")]
    private string _qualityStatus = "—";
    public ProxyNode DomainNode { get; }
    public string Id { get; }
    public string DisplayName { get; }
    public string Remark => DisplayName;
    public string Protocol { get; }
    public string Endpoint { get; }
    public string Address { get; }
    public string Port { get; }
    public string Transport { get; }
    public string Security { get; }
    public string Sni { get; }
    public bool IsLegacyActive { get; }
    private string? _flagEmoji;
    public string FlagEmoji => _flagEmoji ??= CountryFlagResolver.ResolveFlag(DisplayName, Address);
    private string? _countryCode;
    public string CountryCode => _countryCode ??= NodeCountry.GetCode(DomainNode);
    public string CountryName => CountryFlagResolver.GetCountryName(CountryCode);
    public string CountryGroupHeader => FlagEmoji + "  " + CountryName;
    public string FlagIconSource => "/GXBRIEL_VPN;component/Assets/Flags/" + CountryCode + ".png";
    private string? _cleanDisplayName;
    public string CleanDisplayName => _cleanDisplayName ??= CountryFlagResolver.CleanDisplayName(DisplayName);
    public string SearchIndex { get; }
    public string SourceText { get; }
    public string HealthStatusText => Status;
    public string LatencyMsText => Latency;

    public string LatencyColor
    {
        get
        {
            if (Latency == "-1")
            {
                return "#EF4444";
            }

            if (LatencyVal <= 250)
            {
                return "#10B981";
            }

            if (LatencyVal <= 500)
            {
                return "#38BDF8";
            }

            if (LatencyVal <= 1000)
            {
                return "#F59E0B";
            }

            if (LatencyVal < int.MaxValue)
            {
                return "#F97316";
            }

            return "#94A3B8";
        }
    }

    public string SpeedMbpsText => Speed;

    public string SpeedColor
    {
        get
        {
            if (Speed == "Ошибка" || SpeedVal == 0.0)
        {
            return "#EF4444";
        }

            if (Speed == "Нет замера" || Speed == "Пропустить тест")
            {
                return "#94A3B8";
            }

            if (SpeedVal >= 50.0)
            {
                return "#10B981";
            }

            if (SpeedVal >= 15.0)
            {
                return "#38BDF8";
            }

            if (SpeedVal >= 2.0)
            {
                return "#F59E0B";
            }

            if (SpeedVal > 0.0)
            {
                return "#F97316";
            }

            return "#94A3B8";
        }
    }

    public string ScoreText => Score;
    public string ConnectivityStatus => Status;

    public int StatusRank
    {
        get
        {
            if (IsActive)
            {
                return 0;
            }

            return Status switch
            {
                "Работает" => 1,
                "Не проверен" => 2,
                "Ретест..." => 3,
                "Не отвечает" => 4,
                "Недоступен" => 5,
                "Нет ядра" => 6,
                _ => 7,
            };
        }
    }

    public string EndpointDisplay => Address + ":" + Port;

    public string ProtocolBadge
    {
        get
        {
            if (!Security.Equals("reality", StringComparison.OrdinalIgnoreCase))
            {
                return Protocol;
            }

            return Protocol + " Reality";
        }
    }

    public string ServerMetaText
    {
        get
        {
            string text = ((string.IsNullOrWhiteSpace(Transport) || Transport.Equals("Tcp", StringComparison.OrdinalIgnoreCase)) ? "tcp" : Transport.ToLowerInvariant());
            string text2 = ((string.IsNullOrWhiteSpace(Security) || Security.Equals("None", StringComparison.OrdinalIgnoreCase)) ? string.Empty : (" · " + Security.ToLowerInvariant()));
            return EndpointDisplay + " · " + text + text2;
        }
    }

    public long LastTestedSortTicks => LastTestedAt?.Ticks ?? 0;

    public string HealthAgeText
    {
        get
        {
            if (!HasMeasuredHealth || !LastTestedAt.HasValue)
            {
                return "Нет теста";
            }

            return FormatRelativeAge(LastTestedAt.Value);
        }
    }

    public string HealthHint
    {
        get
        {
            if (IsTesting)
            {
                return "Идёт проверка";
            }

            if (FailureReason != "—" && Status != "Работает")
            {
                return FailureReason;
            }

            if (!HasMeasuredHealth)
            {
                return "Ещё не проверялся";
            }

            if (Status == "Работает")
            {
                return ((QualityStatus == "—") ? "Работает" : QualityStatus) + " · " + HealthAgeText;
            }

            if (!string.IsNullOrWhiteSpace(FailureReason) && !(FailureReason == "—"))
            {
                return FailureReason;
            }

            return Status;
        }
    }

    public string LastResultText
    {
        get
        {
            if (IsTesting)
            {
                return "Идёт проверка";
            }

            if (Status != "Работает" && Status != "Не проверен")
            {
                return Status;
            }

            if (!HasMeasuredHealth)
            {
                return "Ещё не проверялся";
            }

            if (Status == "Работает")
            {
                if (!(QualityStatus == "—"))
                {
                    return QualityStatus;
                }

                return "Работает";
            }

            if (Status == "Недоступен")
            {
                return "Недоступен";
            }

            if (!string.IsNullOrWhiteSpace(Status))
            {
                return Status;
            }

            return "Не проверен";
        }
    }

    public ProxyNodeItemViewModel(ProxyNode n, NodeHealth? h = null)
    {
        DomainNode = n;
        Id = n.Id;
        DisplayName = n.DisplayName;
        Protocol = n.Protocol.ToString().ToUpperInvariant();
        Address = n.Address;
        Port = n.Port.ToString();
        Endpoint = Address + ":" + Port;
        Transport = n.Transport.ToString();
        Security = n.Security.ToString();
        Sni = n.Sni ?? string.Empty;
        IsLegacyActive = n.IsLegacyActive;
        IsFavorite = n.IsFavorite;
        SourceText = BuildSourceText(n);
        string countryName = CountryFlagResolver.GetCountryName(CountryCode);
        var buffer = new string[12];
        buffer[0] = DisplayName;
        buffer[1] = Endpoint;
        buffer[2] = Address;
        buffer[3] = Port;
        buffer[4] = Protocol;
        buffer[5] = Transport;
        buffer[6] = Security;
        buffer[7] = Sni;
        buffer[8] = CountryCode;
        buffer[9] = countryName;
        buffer[10] = CleanDisplayName;
        buffer[11] = SourceText;
        SearchIndex = string.Join(' ', buffer).ToLowerInvariant();
        if (h != null && HasRealHealthSample(h))
        {
            UpdateHealth(h);
        }
    }

    private static string BuildSourceText(ProxyNode node)
    {
        if (string.IsNullOrWhiteSpace(node.SourceUri))
        {
            if (!node.IsManual)
            {
                return "Локально";
            }

            return "Ручной";
        }

        if (node.SourceUri.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || node.SourceUri.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return "Подписка";
        }

        if (node.SourceUri.StartsWith("vless://", StringComparison.OrdinalIgnoreCase) || node.SourceUri.StartsWith("vmess://", StringComparison.OrdinalIgnoreCase) || node.SourceUri.StartsWith("trojan://", StringComparison.OrdinalIgnoreCase) || node.SourceUri.StartsWith("ss://", StringComparison.OrdinalIgnoreCase) || node.SourceUri.StartsWith("hy2://", StringComparison.OrdinalIgnoreCase) || node.SourceUri.StartsWith("tuic://", StringComparison.OrdinalIgnoreCase))
        {
            return "Ссылка";
        }

        return "Импорт";
    }

    public void UpdateHealth(NodeHealth h)
    {
        int num = ((h.LastRttMs > 0) ? h.LastRttMs : h.MedianRttMs);
        bool flag = num > 0;
        bool flag2 = h.SpeedMbps > 0.0;
        bool isSpeedZeroFailure = (h.SpeedMbps == 0.0 && h.LastFailureReason != null && h.LastFailureReason.Contains("0 Mbps"))
                               || (h.Status == NodeHealthStatus.Dead && h.SpeedMbps == 0.0 && h.LastTestedAt.HasValue && h.SampleCount > 0);
        LastTestedAt = h.LastTestedAt ?? h.LastSuccessAt ?? h.LastFailureAt ?? DateTime.UtcNow;
        LastTestedText = LastTestedAt.Value.ToLocalTime().ToString("dd.MM HH:mm");
        LatencyVal = (flag ? num : int.MaxValue);
        SpeedVal = (flag2 ? h.SpeedMbps : (isSpeedZeroFailure ? 0.0 : -1.0));
        if (h.Status == NodeHealthStatus.Unsupported || h.LastFailureType == ProbeFailureType.NoCompatibleCore || h.LastFailureType == ProbeFailureType.UnsupportedProtocol)
        {
            Status = MeasurementPresentation.CoreStatus(h.LastFailureType);
            QualityStatus = "Проблема";
            Latency = "-1";
            LatencyVal = int.MaxValue;
            P95Latency = "—";
            Jitter = "—";
            Score = "—";
            Confidence = "—";
            Speed = (flag2 ? FormatSpeed(h.SpeedMbps) : "—");
            SpeedVal = (flag2 ? h.SpeedMbps : (-1.0));
            FailureReason = ((!string.IsNullOrWhiteSpace(h.LastFailureReason)) ? h.LastFailureReason : "Требуется установка сетевого ядра");
        }
        else if (h.Status == NodeHealthStatus.Dead || h.Status == NodeHealthStatus.Unhealthy || h.ConsecutiveFailures > 0 || !flag || isSpeedZeroFailure)
        {
            Status = "Недоступен";
            QualityStatus = "Проблема";
            Latency = flag ? $"{num} ms" : "-1";
            LatencyVal = flag ? num : int.MaxValue;
            P95Latency = (h.P95RttMs > 0) ? $"{h.P95RttMs} ms" : (flag ? $"{num} ms" : "—");
            Jitter = (h.JitterMs >= 0) ? $"{h.JitterMs:F1} ms" : "—";
            Score = "0";
            Confidence = "0%";
            Speed = flag2 ? FormatSpeed(h.SpeedMbps) : (isSpeedZeroFailure ? "0.0 МБ/с" : "—");
            SpeedVal = flag2 ? h.SpeedMbps : (isSpeedZeroFailure ? 0.0 : -1.0);
            FailureReason = (!string.IsNullOrWhiteSpace(h.LastFailureReason)) ? h.LastFailureReason : (isSpeedZeroFailure ? "Скорость 0 Mbps (нет передачи данных)" : "RealPing -1");
        }
        else
        {
            Status = "Работает";
            QualityStatus = CalculateQualityStatus(h, num, flag2);
            Latency = $"{num} ms";
            LatencyVal = num;
            P95Latency = ((h.P95RttMs > 0) ? $"{h.P95RttMs} ms" : $"{num} ms");
            Jitter = ((h.JitterMs >= 0) ? $"{h.JitterMs:F1} ms" : "—");
            Score = ((h.Score > 0) ? h.Score.ToString() : "—");
            Confidence = ((h.Confidence > 0) ? $"{h.Confidence}%" : "—");
            Speed = (flag2 ? FormatSpeed(h.SpeedMbps) : "—");
            FailureReason = ((!string.IsNullOrWhiteSpace(h.LastFailureReason)) ? h.LastFailureReason : "—");
        }

        HasMeasuredHealth = true;
    }

    public void MarkInfrastructureProbeFailure(NodeProbeResult r)
    {
        if (r.FailureType != ProbeFailureType.Cancelled)
        {
            Status = MeasurementPresentation.CoreStatus(r.FailureType);
            FailureReason = ((!string.IsNullOrWhiteSpace(r.ErrorMessage)) ? r.ErrorMessage : "Проверка не завершена. Предыдущие замеры сохранены.");
            if (Speed == "Тест...")
            {
                Speed = ((SpeedVal > 0.0) ? FormatSpeed(SpeedVal) : "—");
            }

            IsTesting = false;
        }
    }

    public void UpdateProbeResult(NodeProbeResult r, NodeHealth? h = null)
    {
        if (h != null)
        {
            UpdateHealth(h);
        }
        else if (r.IsSuccess && r.HttpLatencyMs > 0)
        {
            if (SpeedVal == 0.0 && HasMeasuredHealth && Speed != "—" && Speed != "Тест..." && Speed != "Пропущен")
            {
                Status = "Недоступен";
                QualityStatus = "Проблема";
                FailureReason = "Скорость 0 Mbps (нет передачи данных)";
            }
            else
            {
                Status = "Работает";
                int httpLatencyMs = r.HttpLatencyMs;
                QualityStatus = CalculateQualityStatus(httpLatencyMs, SpeedVal > 0.0 ? SpeedVal : null, DateTime.UtcNow);
                Latency = $"{httpLatencyMs} ms";
                LatencyVal = httpLatencyMs;
                P95Latency = $"{httpLatencyMs} ms";
                Jitter = "0 ms";
                Score = Math.Max(1, Math.Min(100, 100 - httpLatencyMs / 10)).ToString();
                Confidence = "50%";
                FailureReason = "—";
            }
            HasMeasuredHealth = true;
            LastTestedAt = DateTime.UtcNow;
            LastTestedText = LastTestedAt.Value.ToLocalTime().ToString("dd.MM HH:mm");
        }
        else
        {
            Status = "Недоступен";
            QualityStatus = "Проблема";
            Latency = "-1";
            LatencyVal = int.MaxValue;
            P95Latency = "—";
            Jitter = "—";
            Score = "0";
            Confidence = "0%";
            FailureReason = ((!string.IsNullOrWhiteSpace(r.ErrorMessage)) ? r.ErrorMessage : "RealPing -1");
            HasMeasuredHealth = true;
            LastTestedAt = DateTime.UtcNow;
            LastTestedText = LastTestedAt.Value.ToLocalTime().ToString("dd.MM HH:mm");
        }
    }

    public void MarkRealPingFailed(NodeProbeResult r)
    {
        Status = "Недоступен";
        QualityStatus = "Проблема";
        Latency = "-1";
        LatencyVal = int.MaxValue;
        P95Latency = "—";
        Jitter = "—";
        Score = "0";
        Confidence = "0%";
        FailureReason = ((!string.IsNullOrWhiteSpace(r.ErrorMessage)) ? r.ErrorMessage : "RealPing -1");
        HasMeasuredHealth = true;
        LastTestedAt = DateTime.UtcNow;
        LastTestedText = LastTestedAt.Value.ToLocalTime().ToString("dd.MM HH:mm");
    }

    private static string FormatSpeed(double speedMbps)
    {
        double num = speedMbps / 8.0;
        if (num > 0.0)
        {
            if (!(num < 0.01))
            {
                return $"{num:F1} МБ/с";
            }

            return $"{num:F4} МБ/с";
        }

        if (speedMbps == 0.0)
        {
            return "0.0 МБ/с";
        }

        return "—";
    }

    private static string CalculateQualityStatus(NodeHealth h, int rtt, bool hasSpeed)
    {
        DateTime testedAtUtc = h.LastTestedAt ?? h.LastSuccessAt ?? DateTime.UtcNow;
        return CalculateQualityStatus(rtt, hasSpeed ? new double? (h.SpeedMbps) : ((double? )null), testedAtUtc);
    }

    internal static string CalculateQualityStatus(int rttMs, double? speedMbps, DateTime testedAtUtc)
    {
        if (speedMbps.HasValue && speedMbps.Value <= 0.0)
        {
            return "Проблема";
        }

        if (DateTime.UtcNow - testedAtUtc > TimeSpan.FromDays(3))
        {
            return "Старые данные";
        }

        if (rttMs <= 120 && (!speedMbps.HasValue || speedMbps.Value >= 10.0))
        {
            return "Отличный";
        }

        if (rttMs <= 300 && (!speedMbps.HasValue || speedMbps.Value >= 2.0))
        {
            return "Хороший";
        }

        if (rttMs <= 800)
        {
            return "Средний";
        }

        return "Медленный";
    }

    private static string FormatRelativeAge(DateTime testedAtUtc)
    {
        TimeSpan timeSpan = DateTime.UtcNow - testedAtUtc;
        if (timeSpan < TimeSpan.Zero)
        {
            timeSpan = TimeSpan.Zero;
        }

        if (timeSpan < TimeSpan.FromMinutes(1L))
        {
            return "только что";
        }

        if (timeSpan < TimeSpan.FromHours(1))
        {
            return $"{Math.Max(1, (int)timeSpan.TotalMinutes)} мин назад";
        }

        if (timeSpan < TimeSpan.FromDays(1))
        {
            return $"{Math.Max(1, (int)timeSpan.TotalHours)} ч назад";
        }

        if (timeSpan < TimeSpan.FromDays(3))
        {
            return $"{Math.Max(1, (int)timeSpan.TotalDays)} д назад";
        }

        return testedAtUtc.ToLocalTime().ToString("dd.MM HH:mm");
    }

    private static bool HasRealHealthSample(NodeHealth h)
    {
        if (h.Status == NodeHealthStatus.Unknown && !(h.SpeedMbps > 0.0) && h.LastRttMs <= 0 && h.MedianRttMs <= 0 && h.P95RttMs <= 0 && h.SampleCount <= 0 && !h.LastTestedAt.HasValue && !h.LastSuccessAt.HasValue)
        {
            return h.LastFailureAt.HasValue;
        }

        return true;
    }
}
