using System.Diagnostics;

namespace GXBRIEL.VPN.Updater;

public static class Program
{
    public static int Main(string[] args)
    {
        Console.WriteLine("=== GXBRIEL_VPN Standalone Application Updater Helper ===");

        string? sourceDir = null;
        string? targetDir = null;
        string? backupDir = null;
        int waitPid = 0;
        string? restartExe = null;
        bool isRollback = false;

        for (int i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (arg.Equals("--source", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                sourceDir = args[++i];
            else if (arg.Equals("--target", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                targetDir = args[++i];
            else if (arg.Equals("--backup", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                backupDir = args[++i];
            else if (arg.Equals("--wait-pid", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length && int.TryParse(args[++i], out var pid))
                waitPid = pid;
            else if (arg.Equals("--restart", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                restartExe = args[++i];
            else if (arg.Equals("--rollback", StringComparison.OrdinalIgnoreCase))
                isRollback = true;
        }

        if (string.IsNullOrWhiteSpace(targetDir))
        {
            Console.Error.WriteLine("Error: --target directory must be specified.");
            return 1;
        }

        // 1. Wait for GX parent process to exit
        if (waitPid > 0)
        {
            try
            {
                var proc = Process.GetProcessById(waitPid);
                Console.WriteLine($"Waiting for PID {waitPid} to exit...");
                if (!proc.WaitForExit(10000))
                {
                    Console.WriteLine($"Process {waitPid} did not exit in 10s, killing process tree...");
                    proc.Kill(entireProcessTree: true);
                    proc.WaitForExit(2000);
                }
            }
            catch (ArgumentException)
            {
                // Process already exited
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Warning while waiting for PID {waitPid}: {ex.Message}");
            }
        }

        // Brief settling delay
        Thread.Sleep(500);

        try
        {
            if (isRollback)
            {
                if (string.IsNullOrWhiteSpace(backupDir) || !Directory.Exists(backupDir))
                {
                    Console.Error.WriteLine("Error: --backup directory required for rollback.");
                    return 2;
                }

                Console.WriteLine($"Rolling back from '{backupDir}' to '{targetDir}'...");
                CopyDirectoryWithRetry(backupDir, targetDir);
                Console.WriteLine("Rollback file restoration completed.");
            }
            else
            {
                if (string.IsNullOrWhiteSpace(sourceDir) || !Directory.Exists(sourceDir))
                {
                    Console.Error.WriteLine("Error: --source directory required for update.");
                    return 3;
                }

                // 2. Backup current target before replacement if backupDir provided
                if (!string.IsNullOrWhiteSpace(backupDir))
                {
                    Console.WriteLine($"Creating KnownGood backup in '{backupDir}'...");
                    if (Directory.Exists(backupDir)) Directory.Delete(backupDir, recursive: true);
                    Directory.CreateDirectory(backupDir);
                    CopyDirectoryWithRetry(targetDir, backupDir, skipSubdirs: ["data", "logs", "temp", "backups"]);
                }

                // 3. Apply staged update files
                Console.WriteLine($"Applying update from '{sourceDir}' to '{targetDir}'...");
                CopyDirectoryWithRetry(sourceDir, targetDir);
                Console.WriteLine("Update replacement completed successfully.");
            }

            // 4. Restart application if requested
            if (!string.IsNullOrWhiteSpace(restartExe))
            {
                var exePath = Path.IsPathRooted(restartExe) ? restartExe : Path.Combine(targetDir, restartExe);
                if (File.Exists(exePath))
                {
                    Console.WriteLine($"Restarting application: '{exePath}'...");
                    var psi = new ProcessStartInfo
                    {
                        FileName = exePath,
                        WorkingDirectory = targetDir,
                        UseShellExecute = true
                    };
                    Process.Start(psi);
                }
                else
                {
                    Console.WriteLine($"Warning: Restart executable '{exePath}' not found.");
                }
            }

            Console.WriteLine("Updater helper finished with code 0.");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Fatal updater helper error: {ex.Message}");
            return 4;
        }
    }

    private static void CopyDirectoryWithRetry(string source, string destination, string[]? skipSubdirs = null)
    {
        Directory.CreateDirectory(destination);

        var skipSet = new HashSet<string>(skipSubdirs ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);

        foreach (var dir in Directory.GetDirectories(source, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(source, dir);
            var firstSegment = relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)[0];
            if (skipSet.Contains(firstSegment)) continue;

            var targetSubDir = Path.Combine(destination, relative);
            Directory.CreateDirectory(targetSubDir);
        }

        foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(source, file);
            var firstSegment = relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)[0];
            if (skipSet.Contains(firstSegment)) continue;

            var targetFile = Path.Combine(destination, relative);

            // Bounded retry on locked files
            var copied = false;
            for (int attempt = 1; attempt <= 5; attempt++)
            {
                try
                {
                    File.Copy(file, targetFile, overwrite: true);
                    copied = true;
                    break;
                }
                catch (IOException) when (attempt < 5)
                {
                    Thread.Sleep(500);
                }
            }

            if (!copied)
            {
                File.Copy(file, targetFile, overwrite: true);
            }
        }
    }
}
