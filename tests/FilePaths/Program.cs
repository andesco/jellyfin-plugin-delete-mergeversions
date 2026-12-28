using Jellyfin.Plugin.DeleteMergeVersions;

using var workspace = new TemporaryDirectory(Directory.CreateTempSubdirectory("delete-merge-versions-paths-"));
var library = Directory.CreateDirectory(Path.Combine(workspace.Path, "Movies")).FullName;
var movie = Directory.CreateDirectory(Path.Combine(library, "A Movie (2026)")).FullName;
var movie4K = Path.Combine(movie, "A Movie (2026) - 4K.mkv");
var movie1080p = Path.Combine(movie, "A Movie (2026) - 1080p.mp4");
var metadata = Path.Combine(movie, "movie.nfo");
var stream = Path.Combine(library, "Another Movie.strm");
var outside = Directory.CreateDirectory(Path.Combine(workspace.Path, "Movies Other")).FullName;
var outsideFile = Path.Combine(outside, "Other Movie.mkv");
foreach (var path in new[] { movie4K, movie1080p, metadata, stream, outsideFile })
{
    File.WriteAllText(path, "disposable test file");
}

var roots = new[] { library };
Require(MovieFile.TryGetPath(movie4K, roots, out var first) && first == movie4K, "4K file");
Require(MovieFile.TryGetPath(movie1080p, roots, out var second) && second == movie1080p, "1080p file in the same folder");
Require(MovieFile.TryGetPath(stream, roots, out _), "STRM directly under the library root");
Require(!MovieFile.TryGetPath(movie, roots, out _), "directory rejected");
Require(!MovieFile.TryGetPath(outsideFile, roots, out _), "sibling library prefix rejected");
Require(!MovieFile.TryGetPath(Path.Combine(library, "..", "Movies Other", "Other Movie.mkv"), roots, out _),
    "parent traversal rejected");
if (!OperatingSystem.IsWindows())
{
    var alias = Path.Combine(library, "Alias");
    Directory.CreateSymbolicLink(alias, outside);
    Require(!MovieFile.TryGetPath(Path.Combine(alias, "Other Movie.mkv"), roots, out _), "directory symlink rejected");
}

MovieFile.Delete(movie4K);
MovieFile.Delete(movie1080p);
MovieFile.Delete(stream);
MovieFile.Delete(movie1080p);
Require(!File.Exists(movie4K) && !File.Exists(movie1080p) && !File.Exists(stream), "exact version files deleted");
Require(Directory.Exists(movie) && File.Exists(metadata) && File.Exists(outsideFile), "folder and unrelated files preserved");
Require(!MovieFile.TryGetPath(movie4K, [Path.Combine(library, "Unavailable")], out _), "unavailable root rejected");
Console.WriteLine("Passed local movie files, same-folder versions, STRMs, and path boundary checks.");

static void Require(bool condition, string name)
{
    if (!condition)
    {
        throw new InvalidOperationException($"Failed: {name}");
    }
}

file sealed class TemporaryDirectory(DirectoryInfo directory) : IDisposable
{
    internal string Path => directory.FullName;
    public void Dispose() => directory.Delete(recursive: true);
}
