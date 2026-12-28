using System.Diagnostics.CodeAnalysis;

namespace Jellyfin.Plugin.DeleteMergeVersions;

internal static class MovieFile
{
    internal static StringComparer PathComparer { get; } =
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    internal static bool TryGetPath(string? path, IEnumerable<string> roots, [NotNullWhen(true)] out string? fullPath)
    {
        fullPath = null;
        if (string.IsNullOrEmpty(path) || !Path.IsPathFullyQualified(path))
        {
            return false;
        }

        try
        {
            var candidate = Path.GetFullPath(path);
            if (roots.Any(root => IsFileUnderRoot(root, candidate)))
            {
                fullPath = candidate;
                return true;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // An inaccessible location cannot be preflighted.
        }

        fullPath = null;
        return false;
    }

    private static bool IsFileUnderRoot(string root, string path)
    {
        var relative = Path.GetRelativePath(root, path);
        var parts = relative.Split(Path.DirectorySeparatorChar);
        if (Path.IsPathRooted(relative) || parts[0] is "." or ".." || !Directory.Exists(root))
        {
            return false;
        }

        var current = root;
        for (var index = 0; index < parts.Length; index++)
        {
            current = Path.Combine(current, parts[index]);
            FileAttributes attributes;
            try
            {
                attributes = File.GetAttributes(current);
            }
            catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
            {
                // A stale catalog item can still be removed if the library itself is reachable.
                return true;
            }

            var isDirectory = (attributes & FileAttributes.Directory) != 0;
            if ((attributes & FileAttributes.ReparsePoint) != 0 || isDirectory != (index < parts.Length - 1))
            {
                return false;
            }
        }

        return true;
    }

    internal static void Delete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (DirectoryNotFoundException)
        {
            // The path may already have disappeared.
        }

        try
        {
            _ = File.GetAttributes(path);
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return;
        }

        throw new IOException("The movie file path still exists after the delete.");
    }
}
