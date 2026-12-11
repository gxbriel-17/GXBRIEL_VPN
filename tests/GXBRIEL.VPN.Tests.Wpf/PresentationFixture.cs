using System.Collections.ObjectModel;
using System.Reflection;
using System.Runtime.CompilerServices;
using GXBRIEL.VPN.App.Services;
using GXBRIEL.VPN.App.ViewModels;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;

namespace GXBRIEL.VPN.Tests.Wpf;

internal static class PresentationFixture
{
    // Deliberately bypass the production composition root: no database, firewall, proxy or core processes.
    internal static MainViewModel CreateModel()
    {
        var model = (MainViewModel)RuntimeHelpers.GetUninitializedObject(typeof(MainViewModel));
        foreach (var field in typeof(MainViewModel).GetFields(BindingFlags.Instance | BindingFlags.NonPublic))
        {
            if (field.FieldType == typeof(string)) field.SetValue(model, string.Empty);
            if (field.FieldType.IsGenericType && field.FieldType.GetGenericTypeDefinition() is var collectionType
                && (collectionType == typeof(ObservableCollection<>) || collectionType == typeof(BatchObservableCollection<>)))
                field.SetValue(model, Activator.CreateInstance(field.FieldType));
        }
        Set(model, "_isLoadingPreferences", true);
        Set(model, "_autoSelectEnabled", true);
        Set(model, "_autoFailoverEnabled", true);
        Set(model, "_currentScreen", "Servers");
        Set(model, "_selectedSettingsSection", "General");
        Set(model, "_selectedFilterChip", "All");
        Set(model, "_currentSortColumn", "Default");
        Set(model, "_currentSortDirection", "Ascending");
        Set(model, "_trafficTelemetryProvider", new GXBRIEL.VPN.Application.Telemetry.TrafficTelemetryProvider());
        Set(model, "_interfaceScalePercent", 100);
        model.InterfaceScaleOptions.Add(100);
        model.InterfaceScaleOptions.Add(125);
        model.InterfaceScaleOptions.Add(150);
        Set(model, "_trafficDownText", "0.0 КБ/с");
        Set(model, "_trafficUpText", "0.0 КБ/с");
        Set(model, "_trafficPeakSpeedText", "0.0 КБ/с");
        Set(model, "_sessionTotalBytesText", "0 МБ");
        Set(model, "_connectionDurationText", "00:00:00");
        Set(model, "_selectedCoreFilter", "All");
        Set(model, "_activeRoutingPreset", "Smart");
        Set(model, "_connectionStateText", "Отключено");
        Set(model, "_selectedServerLocationText", "AUTO · Рекомендуемый сервер");
        Set(model, "_statusMessage", "Готово · Выберите сервер или добавьте подписку");
        Set(model, "<CurrentPreferences>k__BackingField", new UserPreferences());
        for (int i = 0; i < 5; i++)
        {
            var node = new ProxyNodeItemViewModel(new ProxyNode
            {
                Id = "preview-" + i, Remark = new[] { "Netherlands · Amsterdam", "Germany · Frankfurt", "France · Paris", "Finland · Helsinki", "Poland · Warsaw" }[i],
                Address = "server" + i + ".example.invalid", Port = 443, Protocol = ProxyProtocol.Vless, IsFavorite = i == 0
            }, new NodeHealth
            {
                Status = NodeHealthStatus.Healthy, MedianRttMs = 50 + 20 * i, LastRttMs = 50 + 20 * i,
                LastTestedAt = DateTime.UtcNow, SampleCount = 5, Score = 90 - i, Confidence = 80
            });
            model.Nodes.Add(node);
            model.FilteredNodes.Add(node);
        }
        Set(model, "_totalNodesCount", 5);
        Set(model, "_healthyNodesCount", 5);
        Set(model, "_serverListSummary", "Показано 5 из 5");
        model.CountryChoices.Add(new MainViewModel.CountryChoice("", "Все страны", "", 5, "Все страны", null));
        return model;
    }

    internal static void Set(MainViewModel model, string field, object? value) =>
        typeof(MainViewModel).GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)?.SetValue(model, value);
}
