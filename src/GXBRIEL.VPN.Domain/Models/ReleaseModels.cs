using GXBRIEL.VPN.Domain.Enums;

namespace GXBRIEL.VPN.Domain.Models;

public sealed class GXVersionInfo
{
    public string Version { get; set; } = "0.16.0";
    public BuildChannel Channel { get; set; } = BuildChannel.Stable;
    public string Architecture { get; set; } = "win-x64";
    public string CommitSha { get; set; } = "dev";
    public DateTime BuildDate { get; set; } = DateTime.UtcNow;
    public bool IsPrerelease => Channel != BuildChannel.Stable;

    public string DisplayVersion => $"{Version}{(IsPrerelease ? $"-{Channel.ToString().ToLowerInvariant()}" : "")} ({Architecture})";

    public static GXVersionInfo Current { get; set; } = new();
    public static string CurrentVersion => Current.Version;
}

public sealed class ApplicationUpdateManifest
{
    public string Version { get; set; } = string.Empty;
    public BuildChannel Channel { get; set; } = BuildChannel.Stable;
    public DateTime PublishedAt { get; set; } = DateTime.UtcNow;
    public string ReleaseNotes { get; set; } = string.Empty;
    public string AssetUrl { get; set; } = string.Empty;
    public string Sha256 { get; set; } = string.Empty;
    public string Architecture { get; set; } = "win-x64";
    public string? MinimumSupportedVersion { get; set; }
    public bool CriticalUpdate { get; set; }
    public long SizeBytes { get; set; }
}

public sealed class ApplicationUpdateState
{
    public ApplicationUpdateStatus Status { get; set; } = ApplicationUpdateStatus.NoUpdate;
    public ApplicationUpdateManifest? Manifest { get; set; }
    public string? DownloadedPath { get; set; }
    public string? StagedPath { get; set; }
    public double ProgressPercent { get; set; }
    public string? ErrorMessage { get; set; }
    public string? RollbackReason { get; set; }
    public DateTime? StartedAt { get; set; }
    public DateTime? CompletedAt { get; set; }
}

public sealed class DatabaseBackupInfo
{
    public string FileName { get; set; } = string.Empty;
    public string FilePath { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public long SizeBytes { get; set; }
    public int SchemaVersion { get; set; }
    public string Description { get; set; } = string.Empty;
}

public sealed class IpcMessage
{
    public IpcCommandType Command { get; set; }
    public string? Payload { get; set; }
    public DateTime Timestamp { get; set; } = DateTime.UtcNow;
    public int SenderPid { get; set; }
}

public sealed class IpcResponse
{
    public bool Success { get; set; }
    public string? Message { get; set; }
    public string? StateSummary { get; set; }
}

public sealed class ReleaseManifest
{
    public string AppName { get; set; } = "GXBRIEL_VPN";
    public string Version { get; set; } = "0.15.5";
    public string Channel { get; set; } = "Stable";
    public string Architecture { get; set; } = "win-x64";
    public DateTime BuildTimestamp { get; set; } = DateTime.UtcNow;
    public string DotNetVersion { get; set; } = "net9.0";
    public Dictionary<string, string> BundledCores { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> BundledResources { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, ArtifactInfo> Artifacts { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> FileHashes { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class ArtifactInfo
{
    public string FileName { get; set; } = string.Empty;
    public string Sha256 { get; set; } = string.Empty;
    public long SizeBytes { get; set; }
}
