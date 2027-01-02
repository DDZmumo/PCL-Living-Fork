// SPDX-License-Identifier: MPL-2.0
using PCLLF.Desktop.Platform;

namespace PCLLF.Modern.Tests;

// Isolated stand-in for the desktop provider. Both ends stay under the fixture.
internal sealed class TestResourceTrash(string root) : IDesktopFileActions
{
    public string? Opened { get; private set; }
    public string? Revealed { get; private set; }
    public bool MissingTools { get; init; }

    public void Open(string location) => Opened = location;
    public Task<bool> RevealAsync(string file)
    {
        Revealed = file;
        if (MissingTools) throw new System.ComponentModel.Win32Exception();
        return Task.FromResult(true);
    }

    public Task TrashAsync(string path, CancellationToken token) =>
        MissingTools ? throw new IOException("Missing desktop tool") : Move(path, token);

    public List<(string Original, string Stored)> Moves { get; } = [];

    public Task Move(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var relative = Path.GetRelativePath(root, path);
        if (Path.IsPathRooted(relative) || relative.Split(Path.DirectorySeparatorChar).Any(part => part is "." or ".."))
            throw new InvalidOperationException("The fixture must not access an external resource.");
        var folder = Directory.CreateDirectory(Path.Combine(root, "fake-desktop", Moves.Count.ToString()));
        var stored = Path.Combine(folder.FullName, Path.GetFileName(path));
        if (Directory.Exists(path)) Directory.Move(path, stored);
        else File.Move(path, stored);
        Moves.Add((path, stored));
        return Task.CompletedTask;
    }

    public void Restore()
    {
        foreach (var (original, stored) in Moves)
        {
            if (Directory.Exists(stored)) Directory.Move(stored, original);
            else File.Move(stored, original);
        }
    }
}
