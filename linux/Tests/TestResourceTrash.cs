// SPDX-License-Identifier: MPL-2.0
namespace PCLLF.Modern.Tests;

// Isolated stand-in for the desktop provider. Both ends stay under the fixture.
internal sealed class TestResourceTrash(string root)
{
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
