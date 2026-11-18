using GXBRIEL.VPN.Application.Contracts;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Application.Health;
using GXBRIEL.VPN.Domain.Models;
using Microsoft.Extensions.Logging;

namespace GXBRIEL.VPN.Application.Automation;

public sealed class NodeQuarantineService : INodeQuarantineService
{
    private readonly INodeQuarantineRepository _repository;
    private readonly ILogger<NodeQuarantineService> _logger;

    public NodeQuarantineService(INodeQuarantineRepository repository, ILogger<NodeQuarantineService> logger)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public Task<NodeQuarantine?> GetActiveQuarantineAsync(string nodeId, CancellationToken ct = default)
    {
        return _repository.GetActiveQuarantineAsync(nodeId, ct);
    }

    public Task<IReadOnlyList<NodeQuarantine>> GetActiveQuarantinesAsync(CancellationToken ct = default)
    {
        return _repository.GetActiveQuarantinesAsync(ct);
    }

    public async Task<bool> IsQuarantinedAsync(string nodeId, CancellationToken ct = default)
    {
        var active = await _repository.GetActiveQuarantineAsync(nodeId, ct);
        return active != null && !active.IsExpired();
    }

    public async Task ClearQuarantineAsync(string nodeId, CancellationToken ct = default)
    {
        await _repository.DeactivateQuarantineAsync(nodeId, ct);
    }

    public async Task RecordSuccessAsync(string nodeId, CancellationToken ct = default)
    {
        await _repository.DeactivateQuarantineAsync(nodeId, ct);
    }

    public async Task<NodeQuarantine?> RecordFailureAsync(string nodeId, ProbeFailureType failureType, string? errorMessage, CancellationToken ct = default)
    {
        // 1. Never quarantine if failure is caused by local baseline network being down or user cancellation
        if (ProbeOutcomePolicy.IsInconclusive(failureType))
        {
            return null;
        }

        var existing = await _repository.GetActiveQuarantineAsync(nodeId, ct);
        var failureCount = (existing?.FailureCount ?? 0) + 1;
        var now = DateTime.UtcNow;

        var cooldownDuration = CalculateCooldown(failureType, failureCount);
        var expiresAt = now.Add(cooldownDuration);
        var reason = FormatHumanReason(failureType, failureCount, cooldownDuration, errorMessage);

        var quarantine = new NodeQuarantine
        {
            Id = existing?.Id ?? Guid.NewGuid().ToString("N")[..12],
            NodeId = nodeId,
            FailureType = failureType,
            Reason = reason,
            StartedAt = now,
            ExpiresAt = expiresAt,
            FailureCount = failureCount,
            IsActive = true
        };

        await _repository.SaveQuarantineAsync(quarantine, ct);
        _logger.LogInformation("Node {NodeId} placed in quarantine ({Type}, count {Count}) until {ExpiresAt}. Reason: {Reason}",
            nodeId, failureType, failureCount, expiresAt, reason);

        return quarantine;
    }

    public static TimeSpan CalculateCooldown(ProbeFailureType failureType, int failureCount)
    {
        switch (failureType)
        {
            case ProbeFailureType.EndpointTimeout:
            case ProbeFailureType.HttpTimeout:
            case ProbeFailureType.ProxyConnectTimeout:
                return failureCount switch
                {
                    1 => TimeSpan.FromMinutes(1),
                    2 => TimeSpan.FromMinutes(5),
                    3 => TimeSpan.FromMinutes(15),
                    _ => TimeSpan.FromHours(1)
                };

            case ProbeFailureType.EndpointRefused:
            case ProbeFailureType.EndpointUnreachable:
                return failureCount switch
                {
                    1 => TimeSpan.FromMinutes(2),
                    2 => TimeSpan.FromMinutes(10),
                    _ => TimeSpan.FromHours(1)
                };

            case ProbeFailureType.TlsFailure:
            case ProbeFailureType.RealityHandshakeFailure:
            case ProbeFailureType.ProtocolHandshakeFailure:
                return failureCount switch
                {
                    1 => TimeSpan.FromMinutes(5),
                    2 => TimeSpan.FromMinutes(30),
                    _ => TimeSpan.FromHours(2)
                };

            case ProbeFailureType.AuthenticationFailure:
                return TimeSpan.FromHours(2);

            case ProbeFailureType.CoreConfigRejected:
            case ProbeFailureType.UnsupportedProtocol:
            case ProbeFailureType.NoCompatibleCore:
                return TimeSpan.FromHours(24);

            default:
                return failureCount switch
                {
                    1 => TimeSpan.FromMinutes(1),
                    2 => TimeSpan.FromMinutes(5),
                    _ => TimeSpan.FromMinutes(30)
                };
        }
    }

    private static string FormatHumanReason(ProbeFailureType failureType, int failureCount, TimeSpan duration, string? error)
    {
        var minutes = (int)Math.Ceiling(duration.TotalMinutes);
        var timeStr = minutes >= 60 ? $"{minutes / 60} ч." : $"{minutes} мин.";

        var failDesc = failureType switch
        {
            ProbeFailureType.EndpointTimeout => "таймаут подключения к серверу",
            ProbeFailureType.HttpTimeout => "таймаут передачи данных через прокси",
            ProbeFailureType.ProxyConnectTimeout => "таймаут ответа локального ядра",
            ProbeFailureType.EndpointRefused => "сервер отклонил соединение",
            ProbeFailureType.EndpointUnreachable => "сервер недоступен в сети",
            ProbeFailureType.TlsFailure => "ошибка TLS сертификата/рукопожатия",
            ProbeFailureType.RealityHandshakeFailure => "сбой Reality-рукопожатия",
            ProbeFailureType.AuthenticationFailure => "ошибка авторизации (неверный ключ/пароль)",
            ProbeFailureType.CoreConfigRejected => "конфигурация сервера не поддерживается ядром",
            ProbeFailureType.UnsupportedProtocol => "протокол сервера не поддерживается",
            _ => error ?? "неизвестная ошибка связи"
        };

        if (failureCount == 1)
        {
            return $"Сервер временно исключён: {failDesc}. Будет повторно проверен через {timeStr}";
        }

        return $"Сервер временно исключён: {failureCount} сбоя подряд ({failDesc}). Будет повторно проверен через {timeStr}";
    }
}
