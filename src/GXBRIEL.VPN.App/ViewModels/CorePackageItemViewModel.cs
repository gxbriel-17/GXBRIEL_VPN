using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using GXBRIEL.VPN.Domain.Models;

namespace GXBRIEL.VPN.App.ViewModels;
public sealed partial class CorePackageItemViewModel : ObservableObject
{
    public string CoreId { get; }
    public string DisplayName { get; }
    public string Name => DisplayName;
    public string ReleaseChannel { get; }
    public string CurrentVersion { get; }
    public string AvailableVersion { get; }
    public string? KnownGoodVersion { get; }
    public string? CandidateVersion { get; }
    public string State { get; }
    public bool CanRollback { get; }
    public string DiagnosticsText { get; }

    public bool HasAdapter
    {
        get
        {
            string coreId = CoreId;
            if (coreId == "xray" || coreId == "sing-box" || coreId == "v2fly")
            {
                return true;
            }

            return false;
        }
    }

    public bool CanManage => HasAdapter;

    public Visibility AdapterActionsVisibility
    {
        get
        {
            if (!HasAdapter)
            {
                return Visibility.Collapsed;
            }

            return Visibility.Visible;
        }
    }

    public Visibility MissingAdapterVisibility
    {
        get
        {
            if (!HasAdapter)
            {
                return Visibility.Visible;
            }

            return Visibility.Collapsed;
        }
    }

    public bool IsUsable
    {
        get
        {
            if (IsInstalled)
            {
                return HasAdapter;
            }

            return false;
        }
    }

    public string AdapterStatusText
    {
        get
        {
            if (!HasAdapter)
            {
                return "Пакет доступен; запуск в разработке";
            }

            return "Адаптер поддерживается";
        }
    }

    public string StatusText
    {
        get
        {
            if (!HasAdapter)
            {
                return State == "Staged" ? "Пакет скачан (без адаптера)" : "Нет адаптера запуска";
            }

            return State switch
            {
                "Current" => "Установлен",
                "Installed" => "Установлен",
                "NotInstalled" => "Не установлен",
                "UpdateAvailable" => "Доступно обновление",
                "CandidateReady" => "Кандидат готов",
                "Candidate" => "Проверено",
                "Pinned" => "Закреплено",
                "Downloading" => "Загрузка...",
                "Downloaded" => "Загружено",
                "Staged" => "Ожидает проверки",
                "Validating" => "Проверка...",
                "CandidateInvalid" => "Ошибка пакета",
                "Broken" => "Повреждено",
                "Removed" => "Удалено",
                "RollbackRequired" => "Требуется откат",
                _ => State,
            };
        }
    }

    public bool IsInstalled { get; }

    public bool IsPinned { get; }
    public bool SmokeTestPassed { get; }
    public string LastVerified { get; }

    public CorePackageItemViewModel(CorePackageMetadata m)
    {
        CoreId = m.CoreId;
        DisplayName = m.DisplayName;
        ReleaseChannel = m.ReleaseChannel.ToString();
        CurrentVersion = ((!string.IsNullOrWhiteSpace(m.CurrentVersion)) ? m.CurrentVersion : "—");
        AvailableVersion = ((!string.IsNullOrWhiteSpace(m.CandidateVersion)) ? m.CandidateVersion : ((CurrentVersion != "—") ? CurrentVersion : "—"));
        KnownGoodVersion = m.KnownGoodVersion ?? "—";
        CandidateVersion = m.CandidateVersion ?? "—";
        State = m.State.ToString();
        IsInstalled = !string.IsNullOrWhiteSpace(m.CurrentExecutablePath) && System.IO.File.Exists(m.CurrentExecutablePath);
        CanRollback = !string.IsNullOrWhiteSpace(m.KnownGoodExecutablePath) &&
            !string.Equals(m.CurrentExecutablePath, m.KnownGoodExecutablePath, StringComparison.OrdinalIgnoreCase) &&
            System.IO.File.Exists(m.KnownGoodExecutablePath);
        DiagnosticsText = m.Events.LastOrDefault()?.Message ?? "";
        IsPinned = m.IsPinned;
        SmokeTestPassed = m.SmokeTestPassed;
        LastVerified = m.LastVerifiedAt?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") ?? "—";
    }
}
