# Delete Merge Versions

A companion to the [Merge Versions plugin](https://github.com/danieladov/jellyfin-plugin-mergeversions)
for Jellyfin 12.4. Merge Versions groups releases under one movie entry.
Delete Merge Versions lets the existing Jellyfin or Infuse **Delete** action
remove every file linked to that entry.

It works with ordinary movie files on local disks and writable network shares,
including Jellyfin's native same-folder versions. It also supports `.strm`
files on writable local or mounted filesystems. The plugin checks delete permission for each version and removes the
exact files Jellyfin grouped. Other files in the folder are preserved.

Enable it only for the movie library where you want one Delete to remove all
versions. On a mount that forwards file deletes to its backend, removing a
`.strm` can also delete the underlying media. Episodes and bulk item requests
keep Jellyfin's normal behavior.

## Install the prebuilt plugin

1. Download [Delete Merge Versions 0.1.0](releases/DeleteMergeVersions-0.1.0.zip?raw=true)
   and extract the `DeleteMergeVersions_0.1.0.0` folder into your Jellyfin
   data directory's `plugins/` folder. Make sure Jellyfin can write to the
   extracted plugin folder, then restart Jellyfin.
2. As a Jellyfin administrator, find the movie library's `ItemId` with
   `GET /Library/VirtualFolders`. Send `{"MoviesLibraryId":"<library-id>"}`
   to `POST /Plugins/7a742254-3da7-40d2-8ec2-3526dd0e1020/Configuration`.

Grouped deletion is off by default. Use the all-zero GUID to turn it off again.
The plugin handles file-based versions. Disc folders, multipart movies, and
symlinks below the configured library root are outside its scope.

## Build from source

Use the .NET 10 SDK and Jellyfin 12.4 assemblies.

```sh
dotnet build -c Release
dotnet run --project tests/FilePaths/FilePaths.csproj -c Release
```

The build references `/usr/lib/jellyfin/bin`. Pass
`-p:JellyfinBin=/path/to/jellyfin/bin` to build against another installation.
