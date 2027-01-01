// SPDX-License-Identifier: MPL-2.0
using PCLCS.Applications;

namespace PCLLF.Desktop.Backend;

internal sealed class LaunchNativeDirectory
{
    private const string LocalPrefix = ".pcl-natives-";
    private readonly DirectoryBinding binding;

    private LaunchNativeDirectory(DirectoryBinding binding) => this.binding = binding;

    internal static bool IsLocalName(string leaf) => leaf.StartsWith(LocalPrefix, StringComparison.Ordinal)
        && leaf.Length == LocalPrefix.Length + 32 && Guid.TryParseExact(leaf[LocalPrefix.Length..], "N", out _);

    internal static string Plan(string game, string cache, bool windows, bool authentication = false)
    {
        var id = Guid.NewGuid().ToString("N");
        if (authentication) return Path.Combine(game, LocalPrefix + id);
        var folder = Path.Combine(cache, "natives", id);
        if (!windows) return folder.Contains('=') ? Path.Combine(game, LocalPrefix + id) : folder;

        // java.exe has to find the bridge before it can restore Unicode. On a
        // different volume GetRelativePath returns the complete cache path.
        var relative = Path.GetRelativePath(game, folder);
        return relative.All(char.IsAscii) && relative.IndexOfAny([';', '=']) < 0
            ? folder : Path.Combine(game, LocalPrefix + id);
    }

    internal static LaunchNativeDirectory Create(string folder)
    {
        // Reserve the final name with a move. CreateDirectory by itself can
        // silently adopt an existing folder, which would make cleanup unsafe.
        if (Path.Exists(folder)) throw new IOException("临时目录已被占用。");
        var staging = folder + ".tmp-" + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(staging);
        try { Directory.Move(staging, folder); }
        catch
        {
            Directory.Delete(staging, recursive: false);
            throw;
        }
        try
        {
            if (new DirectoryInfo(folder).LinkTarget != null) throw new IOException("临时目录已变为链接。");
            return new(DirectoryBinding.Capture(folder));
        }
        catch
        {
            Directory.Delete(folder, recursive: false);
            throw;
        }
    }

    internal void Validate()
    {
        binding.Validate();
        if (new DirectoryInfo(binding.LogicalPath).LinkTarget != null)
            throw new IOException("临时目录已变为链接。");
    }

    internal void Publish(byte[] bridge) => WriteNew(InstalledGameService.BridgeName, bridge);

    private void WriteNew(string name, byte[] bytes)
    {
        Validate();
        using var stream = new FileStream(Path.Combine(binding.LogicalPath, name),
            FileMode.CreateNew, FileAccess.Write, FileShare.None);
        stream.Write(bytes);
    }

    internal FileStream PublishInjector()
    {
        return PublishVerified(ExternalSession.InjectorName, ExternalSession.VerifiedInjector());
    }

    internal FileStream PublishVerified(string name, byte[] bytes)
    {
        WriteNew(LibraryFiles.Leaf(name), bytes);
        Validate();
        string file = LibraryFiles.Child(binding.LogicalPath, name);
        var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            byte[] published = new byte[bytes.Length];
            input.ReadExactly(published);
            if (input.Length != bytes.Length || !published.AsSpan().SequenceEqual(bytes))
                throw new IOException("启动支持组件在发布后发生变化：" + name);
            return input;
        }
        catch
        {
            input.Dispose();
            throw;
        }
    }

    internal void Remove()
    {
        Validate();
        Directory.Delete(binding.LogicalPath, recursive: true);
    }
}
