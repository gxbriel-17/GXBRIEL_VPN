using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Windows.Controls;

namespace GXBRIEL.VPN.App.Services;

public sealed class ColumnLayoutInfo
{
    public int DisplayIndex { get; set; }
    public double Width { get; set; }
}

public sealed class UserPreferences
{
    public string AutoCountryCode { get; set; } = "";
    public bool AutoPurgeDeadOnTest { get; set; } = false;
    public string SelectedAutomationPreset { get; set; } = "Баланс (Рекомендуется)";
    public bool AutoSelectEnabled { get; set; } = true;
    public bool AutoFailoverEnabled { get; set; } = true;
    public bool BackgroundHealthEnabled { get; set; } = true;
    public bool TestNewNodesAfterUpdate { get; set; } = true;
    public bool ExcludeDeadFromAuto { get; set; } = true;
    public bool HousekeepingEnabled { get; set; } = true;
    public bool CloseToTray { get; set; } = true;
    public bool StartMinimized { get; set; } = false;
    public bool NotificationsEnabled { get; set; } = true;
    public int InterfaceScalePercent { get; set; } = 100;
    public int MixedConcurrency { get; set; } = 10;
    public string SpeedTestUrl { get; set; } = GXBRIEL.VPN.Application.Health.MeasurementPresentation.DefaultSpeedUrl;
    public string RealDelayUrl { get; set; } = "https://www.google.com/generate_204";
    public string DirectDnsText { get; set; } = "77.88.8.8, 1.1.1.1 (Яндекс / Cloudflare)";
    public string ProxyDnsText { get; set; } = "1.1.1.1, 8.8.8.8 (DoH / DoT encrypted)";
    public bool IsPrivateRouteMode { get; set; } = false;
    public bool PrivateRouteAllowLan { get; set; } = true;
    public bool KillSwitchEnabled { get; set; } = false;
    public GXBRIEL.VPN.Domain.Enums.ConnectionMode ConnectionMode { get; set; } = GXBRIEL.VPN.Domain.Enums.ConnectionMode.SystemProxy;
    public bool IsGroupingByCountry { get; set; } = false;
    public string CurrentSortColumn { get; set; } = "Default";
    public string CurrentSortDirection { get; set; } = "Ascending";
    public Dictionary<string, ColumnLayoutInfo> ColumnLayouts { get; set; } = new();
}

public static class UserPreferencesManager
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private static readonly object SaveLock = new();

    private static string GetPreferencesFilePath()
    {
        var dir = GXBRIEL.VPN.Infrastructure.Environment.AppEnvironment.Default.DataDirectory;
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, "preferences.json");
    }

    public static UserPreferences Load()
    {
        try
        {
            var path = GetPreferencesFilePath();
            if (File.Exists(path))
            {
                var json = File.ReadAllText(path);
                var prefs = JsonSerializer.Deserialize<UserPreferences>(json);
                if (prefs != null)
                {
                    if (string.IsNullOrWhiteSpace(prefs.SpeedTestUrl) || prefs.SpeedTestUrl.Contains("ovh.net", StringComparison.OrdinalIgnoreCase))
                    {
                        prefs.SpeedTestUrl = GXBRIEL.VPN.Application.Health.MeasurementPresentation.DefaultSpeedUrl;
                        Save(prefs);
                    }
                    return prefs;
                }
            }
        }
        catch { }

        return new UserPreferences();
    }

    public static void Save(UserPreferences prefs)
    {
        TrySave(prefs);
    }

    public static bool TrySave(UserPreferences prefs)
    {
        try
        {
            var path = GetPreferencesFilePath();
            SaveToFile(path, prefs);
            return true;
        }
        catch { return false; }
    }

    internal static void SaveToFile(string path, UserPreferences prefs)
    {
        // Serialize first: an invalid value must never truncate the last good file.
        var json = JsonSerializer.Serialize(prefs, JsonOptions);
        lock (SaveLock)
        {
            var temporaryPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temporaryPath, json);
                if (File.Exists(path))
                    File.Replace(temporaryPath, path, null);
                else
                    File.Move(temporaryPath, path);
            }
            finally
            {
                if (File.Exists(temporaryPath)) File.Delete(temporaryPath);
            }
        }
    }

    private static string GetColumnKey(DataGridColumn col)
    {
        var key = col.Header?.ToString();
        if (!string.IsNullOrEmpty(key)) return key;
        if (!string.IsNullOrEmpty(col.SortMemberPath)) return col.SortMemberPath;
        return col is DataGridTemplateColumn ? "Действие" : string.Empty;
    }

    public static void SaveDataGridLayout(DataGrid grid, UserPreferences prefs)
    {
        if (grid == null) return;
        try
        {
            foreach (var col in grid.Columns)
            {
                var key = GetColumnKey(col);
                if (!string.IsNullOrEmpty(key))
                {
                    // For flexible columns that should adapt to window size, do not store fixed pixel widths
                    bool isFlexible = key == "Сервер" || key == "Последний результат" || key == "Локация и Сервер" || key == "Локация / Имя" || key == "Адрес / Порт" || key == "Действие" || col.Width.IsStar;
                    prefs.ColumnLayouts[key] = new ColumnLayoutInfo
                    {
                        DisplayIndex = col.DisplayIndex,
                        Width = isFlexible ? 0 : (col.ActualWidth > 0 ? col.ActualWidth : col.Width.Value)
                    };
                }
            }
            Save(prefs);
        }
        catch { }
    }

    public static void RestoreDataGridLayout(DataGrid grid, UserPreferences prefs)
    {
        if (grid == null || prefs?.ColumnLayouts == null || prefs.ColumnLayouts.Count == 0) return;
        try
        {
            // If saved preferences are from legacy column layout, let new defaults apply cleanly
            if (!prefs.ColumnLayouts.ContainsKey("Локация и Сервер") && grid.Columns.Any(c => GetColumnKey(c) == "Локация и Сервер"))
            {
                return;
            }

            // Restore widths only for fixed-width columns; keep primary columns elastic (Star)
            foreach (var col in grid.Columns)
            {
                var key = GetColumnKey(col);
                if (key == "Сервер" || key == "Последний результат" || key == "Локация и Сервер" || key == "Локация / Имя" || key == "Адрес / Порт" || key == "Действие" || col.Width.IsStar)
                {
                    // Ensure flexible columns stay responsive
                    continue;
                }

                if (!string.IsNullOrEmpty(key) && prefs.ColumnLayouts.TryGetValue(key, out var layout))
                {
                    if (double.IsFinite(layout.Width) && layout.Width > 25)
                    {
                        col.Width = new DataGridLength(Math.Clamp(layout.Width, col.MinWidth, col.MaxWidth), DataGridLengthUnitType.Pixel);
                    }
                }
            }

            // Reserve saved positions; new/unsaved columns fill the gaps in their existing order.
            var columns = grid.Columns.OrderBy(c => c.DisplayIndex).ToList();
            var ordered = new DataGridColumn?[columns.Count];
            foreach (var col in columns)
            {
                var key = GetColumnKey(col);
                if (!string.IsNullOrEmpty(key) && prefs.ColumnLayouts.TryGetValue(key, out var layout))
                {
                    var index = Math.Clamp(layout.DisplayIndex, 0, columns.Count - 1);
                    if (ordered[index] == null) ordered[index] = col;
                }
            }

            var remaining = new Queue<DataGridColumn>(columns.Where(c => !ordered.Contains(c)));
            for (int i = 0; i < ordered.Length; i++)
            {
                (ordered[i] ?? remaining.Dequeue()).DisplayIndex = i;
            }
        }
        catch { }
    }
}
