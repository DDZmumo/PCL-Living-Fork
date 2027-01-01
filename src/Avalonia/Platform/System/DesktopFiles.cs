// SPDX-License-Identifier: MPL-2.0

namespace PCLLF.Desktop.Platform;

/// <summary>Only validated paths and HTTPS URLs reach the host shell.</summary>
public sealed class DesktopFiles(IDesktopFileActions? actions = null)
{
    private IDesktopFileActions Shell => actions ??
        throw new PlatformNotSupportedException("当前环境没有桌面文件服务，文件已保留。");

    public void OpenFolder(string path)
    {
        if (!Directory.Exists(path)) throw new DirectoryNotFoundException("游戏目录不存在。");
        Shell.Open(Path.GetFullPath(path));
    }

    public async Task RevealFileAsync(string path)
    {
        var file = Path.GetFullPath(path);
        if (!File.Exists(file)) throw new FileNotFoundException("文件已移动或删除。", file);
        try
        {
            if (await Shell.RevealAsync(file)) return;
        }
        catch (System.ComponentModel.Win32Exception) { /* Selection is optional on minimal desktops. */ }
        OpenFolder(Path.GetDirectoryName(file)!);
    }

    public void OpenLocalFile(string path)
    {
        if (!Path.IsPathFullyQualified(path) || !File.Exists(path))
            throw new FileNotFoundException("文件已移动或删除。", path);
        Shell.Open(Path.GetFullPath(path));
    }

    public void Visit(string address)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            uri.UserInfo != "") throw new IOException("地址无效。");
        Shell.Open(uri.AbsoluteUri);
    }

    public async Task MoveToTrash(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!Path.IsPathFullyQualified(path) || Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(path)) == null)
            throw new IOException("废纸篓需要明确的本地绝对路径。");
        await Shell.TrashAsync(path, token);
        if (File.Exists(path) || Directory.Exists(path)) throw new IOException("已取消移入回收站。");
    }
}
