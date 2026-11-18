using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;

namespace GXBRIEL.VPN.Application.Automation;

public static class AutomationPolicyFactory
{
    public static AutomationPolicy CreatePolicy(AutomationPreset preset)
    {
        return preset switch
        {
            AutomationPreset.Balanced => CreateBalancedPolicy(),
            AutomationPreset.LowestLatency => CreateLowestLatencyPolicy(),
            AutomationPreset.MaximumStability => CreateMaximumStabilityPolicy(),
            AutomationPreset.Manual => CreateManualPolicy(),
            _ => CreateBalancedPolicy()
        };
    }

    public static AutomationPolicy CreateBalancedPolicy()
    {
        return new AutomationPolicy
        {
            Preset = AutomationPreset.Balanced,
            Name = "Сбалансированный (Balanced)",
            Description = "Рекомендуемый режим. Оптимальный баланс между скоростью, низким пингом и стабильностью подключения.",
            LatencyWeight = 0.50,
            StabilityWeight = 0.50,
            ConfidenceWeight = 0.30,
            StreakPenaltyMultiplier = 1.0,
            MinConfidenceRequirement = 20.0,
            MinScoreRequirement = 25.0,
            AllowUnknownFallback = true,
            FailoverScoreHysteresisPercent = 20.0,
            FailoverLatencyReductionMs = 35,
            FailoverHoldDownSeconds = 180,
            MaxConsecutiveFailuresBeforeFailover = 3
        };
    }

    public static AutomationPolicy CreateLowestLatencyPolicy()
    {
        return new AutomationPolicy
        {
            Preset = AutomationPreset.LowestLatency,
            Name = "Минимальная задержка (Lowest Latency)",
            Description = "Приоритет самому быстрому отклику и низкому пингу. Выбирает самый быстрый сервер среди стабильных.",
            LatencyWeight = 0.80,
            StabilityWeight = 0.20,
            ConfidenceWeight = 0.20,
            StreakPenaltyMultiplier = 1.2,
            MinConfidenceRequirement = 30.0,
            MinScoreRequirement = 30.0,
            AllowUnknownFallback = false,
            FailoverScoreHysteresisPercent = 10.0,
            FailoverLatencyReductionMs = 20,
            FailoverHoldDownSeconds = 60,
            MaxConsecutiveFailuresBeforeFailover = 2
        };
    }

    public static AutomationPolicy CreateMaximumStabilityPolicy()
    {
        return new AutomationPolicy
        {
            Preset = AutomationPreset.MaximumStability,
            Name = "Максимальная стабильность (Maximum Stability)",
            Description = "Приоритет долговечности и надежности. Выбирает проверенные серверы с длительной историей доступности без сбоев.",
            LatencyWeight = 0.20,
            StabilityWeight = 0.80,
            ConfidenceWeight = 0.50,
            StreakPenaltyMultiplier = 2.0,
            MinConfidenceRequirement = 50.0,
            MinScoreRequirement = 40.0,
            AllowUnknownFallback = false,
            FailoverScoreHysteresisPercent = 30.0,
            FailoverLatencyReductionMs = 50,
            FailoverHoldDownSeconds = 300,
            MaxConsecutiveFailuresBeforeFailover = 4
        };
    }

    public static AutomationPolicy CreateManualPolicy()
    {
        return new AutomationPolicy
        {
            Preset = AutomationPreset.Manual,
            Name = "Ручной режим (Manual)",
            Description = "Автоматический выбор узлов отключен. Переключение серверов происходит только по явному указанию пользователя.",
            LatencyWeight = 0.0,
            StabilityWeight = 0.0,
            ConfidenceWeight = 0.0,
            StreakPenaltyMultiplier = 0.0,
            MinConfidenceRequirement = 0.0,
            MinScoreRequirement = 0.0,
            AllowUnknownFallback = true,
            FailoverScoreHysteresisPercent = 100.0,
            FailoverLatencyReductionMs = 9999,
            FailoverHoldDownSeconds = 86400,
            MaxConsecutiveFailuresBeforeFailover = 999
        };
    }
}
