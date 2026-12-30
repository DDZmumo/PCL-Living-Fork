// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
namespace PCLCS.Applications;

public sealed partial class LauncherSession {
    private readonly object libraryGate = new();
    private SkinLibraryService? skinLibrary;
    private ResourceFavoriteStore? favorites;

    // The two views may first access these on different workers. A host owns one root for each
    // library, including its pending writes and cached snapshots. Never silently retarget a writer.
    public SkinLibraryService OpenSkinLibrary(string directory, Action<byte[]> decodePng) =>
        OpenSkinLibrary(directory, decodePng, null, null);

    internal SkinLibraryService OpenSkinLibrary(string directory, Action<byte[]> decodePng,
        HttpClient? profiles, HttpClient? textures) {
        ArgumentNullException.ThrowIfNull(decodePng);
        lock (libraryGate) {
            skinLibrary ??= new(new SkinLibraryStore(directory, decodePng), Accounts, profiles, textures);
            RequireSameLocation(skinLibrary.Store.RootDirectory, directory);
            return skinLibrary;
        }
    }

    public ResourceFavoriteStore OpenResourceFavorites(string file) {
        lock (libraryGate) {
            favorites ??= new(file);
            RequireSameLocation(favorites.FilePath, file);
            return favorites;
        }
    }

    private static void RequireSameLocation(string existing, string path) {
        if (!string.Equals(Path.TrimEndingDirectorySeparator(existing),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            throw new InvalidOperationException("启动器会话已在使用另一目录。");
    }
}
