using System.Diagnostics;

namespace GXBRIEL.VPN.Tests.Unit;

public sealed class SourceCheckpointTests
{
    private static string SourceLocation([System.Runtime.CompilerServices.CallerFilePath] string path = "") => path;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CheckpointRejectsNulSourceAndArchivesOnlyHealthySource(bool corrupt)
    {
        if (!OperatingSystem.IsWindows()) return;
        var root = Path.Combine(Path.GetTempPath(), "gxbriel-source-check-" + Guid.NewGuid().ToString("N"));
        foreach (var folder in new[] { "src", "scripts", "tests" }) Directory.CreateDirectory(Path.Combine(root, folder));
        await File.WriteAllTextAsync(Path.Combine(root, "Directory.Build.props"), "<Project />");
        await File.WriteAllTextAsync(Path.Combine(root, "GXBRIEL_VPN.sln"), "checkpoint fixture");
        await File.WriteAllBytesAsync(Path.Combine(root, "src", "Sample.cs"), corrupt ? new byte[100] : System.Text.Encoding.UTF8.GetBytes("class Sample {}"));
        try
        {
            var dir = new DirectoryInfo(Path.GetDirectoryName(SourceLocation())!);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "scripts", "validation", "Save-SourceCheckpoint.ps1"))) dir = dir.Parent;
            Assert.NotNull(dir);
            using var process = new Process { StartInfo = new ProcessStartInfo("powershell.exe")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
            }};
            foreach (var arg in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", Path.Combine(dir!.FullName, "scripts", "validation", "Save-SourceCheckpoint.ps1"), "-Workspace", root })
                process.StartInfo.ArgumentList.Add(arg);
            process.Start();
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            var output = await stdout + await stderr;
            if (corrupt)
            {
                Assert.NotEqual(0, process.ExitCode);
                Assert.Contains("integrity failure", output);
                Assert.False(Directory.Exists(Path.Combine(root, "artifacts", "source-checkpoints")));
            }
            else
            {
                Assert.Equal(0, process.ExitCode);
                Assert.Single(Directory.GetFiles(Path.Combine(root, "artifacts", "source-checkpoints"), "*.zip"));
            }
        }
        finally { Directory.Delete(root, true); }
    }
}
