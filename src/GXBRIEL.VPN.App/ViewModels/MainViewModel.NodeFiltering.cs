using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using GXBRIEL.VPN.Domain.Helpers;

namespace GXBRIEL.VPN.App.ViewModels;

public sealed partial class MainViewModel
{
    private long _nodeFilterRequestId;

    private async Task ApplyNodeFiltersSafelyAsync(long requestId)
    {
        try
        {
            await ApplyNodeFiltersCoreAsync(requestId).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            if (!_disposed)
                await DispatchToUiAsync(() => StatusMessage = "Ошибка фильтрации серверов: " + ex.Message).ConfigureAwait(false);
        }
    }

    private async Task ApplyNodeFiltersCoreAsync(long requestId)
    {
        // Node status and speed updates can arrive in bursts. Let the latest request win
        // before taking a snapshot or spending time filtering a large subscription.
        await Task.Delay(75).ConfigureAwait(false);
        if (requestId != Volatile.Read(ref _nodeFilterRequestId) || _disposed)
            return;

        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        var input = dispatcher is null || dispatcher.CheckAccess()
            ? CaptureNodeFilterInput()
            : await dispatcher.InvokeAsync(CaptureNodeFilterInput);

        if (requestId != Volatile.Read(ref _nodeFilterRequestId) || _disposed)
            return;

        var filteredNodes = await Task.Run(() => FilterNodes(input)).ConfigureAwait(false);
        if (requestId != Volatile.Read(ref _nodeFilterRequestId) || _disposed)
            return;

        await DispatchToUiAsync(() =>
        {
            if (requestId != Volatile.Read(ref _nodeFilterRequestId) || _disposed)
                return;

            if (FilteredNodes.Count != filteredNodes.Count || !FilteredNodes.SequenceEqual(filteredNodes))
                FilteredNodes.ReplaceAll(filteredNodes);

            HasNoFilteredNodes = FilteredNodes.Count == 0;
            UpdateServerListSummary();
            ApplyGrouping();
        }).ConfigureAwait(false);
    }

    private NodeFilterInput CaptureNodeFilterInput()
    {
        var country = SelectedCountryCode ?? string.Empty;
        if (string.IsNullOrWhiteSpace(country) || country.Contains("DisconnectedItem", StringComparison.Ordinal))
            country = string.Empty;

        return new NodeFilterInput(
            Nodes.ToArray(),
            SearchQuery?.Trim().ToLowerInvariant() ?? string.Empty,
            SelectedFilterChip ?? "All",
            country,
            CurrentSortColumn ?? "Default",
            CurrentSortDirection ?? "Ascending");
    }

    private static System.Collections.Generic.List<ProxyNodeItemViewModel> FilterNodes(NodeFilterInput input)
    {
        var tokens = input.Search.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var result = new System.Collections.Generic.List<ProxyNodeItemViewModel>(input.Nodes.Length);

        foreach (var node in input.Nodes)
        {
            if (!MatchesFilterChip(node, input.FilterChip))
                continue;

            if (!string.IsNullOrEmpty(input.CountryCode) && !NodeCountry.Matches(node.DomainNode, input.CountryCode))
                continue;

            if (tokens.Length > 0 && !tokens.All(token => MatchesSearchToken(node, token)))
                continue;

            result.Add(node);
        }

        var descending = string.Equals(input.SortDirection, "Descending", StringComparison.OrdinalIgnoreCase);
        IOrderedEnumerable<ProxyNodeItemViewModel> ordered = input.SortColumn switch
        {
            "Пинг" or "Latency" or "LatencyVal" => descending
                ? result.OrderByDescending(n => n.IsActive).ThenByDescending(n => n.IsFavorite)
                    .ThenBy(n => n.LatencyVal == int.MaxValue ? 1 : 0).ThenByDescending(n => n.LatencyVal)
                    .ThenBy(n => n.CleanDisplayName, StringComparer.OrdinalIgnoreCase)
                : result.OrderByDescending(n => n.IsActive).ThenByDescending(n => n.IsFavorite)
                    .ThenBy(n => n.LatencyVal == int.MaxValue ? 1 : 0).ThenBy(n => n.LatencyVal)
                    .ThenBy(n => n.CleanDisplayName, StringComparer.OrdinalIgnoreCase),
            "SpeedVal" or "Скорость" or "Speed" => descending
                ? result.OrderByDescending(n => n.IsActive).ThenByDescending(n => n.IsFavorite)
                    .ThenBy(n => n.SpeedVal <= 0 ? 1 : 0).ThenByDescending(n => n.SpeedVal).ThenBy(n => n.LatencyVal)
                : result.OrderByDescending(n => n.IsActive).ThenByDescending(n => n.IsFavorite)
                    .ThenBy(n => n.SpeedVal <= 0 ? 1 : 0).ThenBy(n => n.SpeedVal).ThenBy(n => n.LatencyVal),
            "Protocol" or "Тип" => descending
                ? result.OrderByDescending(n => n.IsActive).ThenByDescending(n => n.IsFavorite)
                    .ThenByDescending(n => n.Protocol, StringComparer.OrdinalIgnoreCase).ThenBy(n => n.LatencyVal)
                : result.OrderByDescending(n => n.IsActive).ThenByDescending(n => n.IsFavorite)
                    .ThenBy(n => n.Protocol, StringComparer.OrdinalIgnoreCase).ThenBy(n => n.LatencyVal),
            "Name" or "CleanDisplayName" or "Сервер" => descending
                ? result.OrderByDescending(n => n.IsActive).ThenByDescending(n => n.IsFavorite)
                    .ThenByDescending(n => n.CleanDisplayName, StringComparer.OrdinalIgnoreCase).ThenBy(n => n.LatencyVal)
                : result.OrderByDescending(n => n.IsActive).ThenByDescending(n => n.IsFavorite)
                    .ThenBy(n => n.CleanDisplayName, StringComparer.OrdinalIgnoreCase).ThenBy(n => n.LatencyVal),
            _ => result.OrderByDescending(n => n.IsActive).ThenByDescending(n => n.IsFavorite)
                .ThenBy(n => n.StatusRank).ThenBy(n => n.LatencyVal).ThenByDescending(n => n.LastTestedSortTicks)
                .ThenBy(n => n.CleanDisplayName, StringComparer.OrdinalIgnoreCase)
        };

        return ordered.ToList();
    }

    private static bool MatchesFilterChip(ProxyNodeItemViewModel node, string filter) => filter switch
    {
        "Healthy" => node.Status == "Работает",
        "Degraded" => node.QualityStatus == "Нестабилен",
        "Quarantined" => IsDeadNodeStatus(node.Status),
        "Favorites" => node.IsFavorite,
        "VLESS" => node.Protocol.Contains("VLESS", StringComparison.OrdinalIgnoreCase),
        "VMess" => node.Protocol.Contains("VMESS", StringComparison.OrdinalIgnoreCase),
        "Trojan" => node.Protocol.Contains("TROJAN", StringComparison.OrdinalIgnoreCase),
        "Shadowsocks" => node.Protocol.Contains("SHADOWSOCKS", StringComparison.OrdinalIgnoreCase)
            || node.Protocol.Equals("SS", StringComparison.OrdinalIgnoreCase),
        "Hy2" or "Hysteria" or "Hysteria2" => node.Protocol.Contains("HYSTERIA", StringComparison.OrdinalIgnoreCase)
            || node.Protocol.Contains("HY2", StringComparison.OrdinalIgnoreCase),
        "TUIC" => node.Protocol.Contains("TUIC", StringComparison.OrdinalIgnoreCase),
        _ => true
    };

    private static bool MatchesSearchToken(ProxyNodeItemViewModel node, string token) => token switch
    {
        ":fav" or "★" or "избранное" => node.IsFavorite,
        ":active" or ":connected" or "активный" => node.IsActive,
        _ => node.SearchIndex.Contains(token) || node.Status.Contains(token, StringComparison.OrdinalIgnoreCase)
    };

    private sealed record NodeFilterInput(
        ProxyNodeItemViewModel[] Nodes,
        string Search,
        string FilterChip,
        string CountryCode,
        string SortColumn,
        string SortDirection);
}
