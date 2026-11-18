using System.IO.Compression;

namespace GXBRIEL.VPN.CoreAdapters.PackageManager;

/// <summary>
/// Provides secure archive extraction with strict Zip Slip / Path Traversal protection.
/// Ensures no file or directory can be extracted outside the designated target directory.
/// </summary>
public static class SafeArchiveExtractor
{
    public static void ExtractZipSafely(string zipPath, string destinationDirectory, bool overwrite = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(zipPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationDirectory);

        if (!File.Exists(zipPath))
            throw new FileNotFoundException("Zip file not found.", zipPath);

        var canonicalDest = Path.GetFullPath(destinationDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        Directory.CreateDirectory(canonicalDest);

        using var archive = ZipFile.OpenRead(zipPath);
        foreach (var entry in archive.Entries)
        {
            // Normalize path separators to current OS
            var cleanRelativePath = entry.FullName.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);

            // Compute destination full path
            var destPath = Path.GetFullPath(Path.Combine(canonicalDest, cleanRelativePath));

            // Strict Zip Slip defense: destination must start with canonical destination prefix
            if (!destPath.StartsWith(canonicalDest, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"Security error: Archive entry '{entry.FullName}' attempts to escape target directory (Zip Slip attack detected).");
            }

            // If entry is a directory
            if (string.IsNullOrEmpty(entry.Name) || cleanRelativePath.EndsWith(Path.DirectorySeparatorChar))
            {
                Directory.CreateDirectory(destPath);
                continue;
            }

            var entryDir = Path.GetDirectoryName(destPath);
            if (!string.IsNullOrEmpty(entryDir))
            {
                Directory.CreateDirectory(entryDir);
            }

            entry.ExtractToFile(destPath, overwrite);
        }
    }
}
