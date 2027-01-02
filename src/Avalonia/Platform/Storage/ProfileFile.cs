// SPDX-License-Identifier: MPL-2.0
using System.Text.Json;

namespace PCLLF.Desktop.Platform;

/// <summary>An absent profile may be created. An unreadable or stale profile must never be replaced.</summary>
public sealed class ProfileFile(string path)
{
    private byte[]? snapshot;
    private bool blocked;

    private byte[]? Read()
    {
        try { return File.ReadAllBytes(path); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    public T Load<T>(Func<T> defaults, Func<T, bool> valid) where T : class
    {
        try
        {
            snapshot = Read();
            if (snapshot == null) return defaults();
            using var input = new MemoryStream(snapshot);
            using var reader = new StreamReader(input, new System.Text.UTF8Encoding(false, true));
            if (JsonSerializer.Deserialize<T>(reader.ReadToEnd()) is { } data && valid(data)) return data;
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or System.Text.DecoderFallbackException)
        { Console.Error.WriteLine(e.Message); }
        blocked = true;
        return defaults();
    }

    private FileStream Lock()
    {
        if (blocked) throw new IOException($"无法读取 {Path.GetFileName(path)}，已暂停保存并保留原文件。");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        // Serialize writers across processes. The lock file must not be unlinked while another writer can open it.
        return new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
    }

    private void Validate()
    {
        var current = Read();
        if ((current == null) != (snapshot == null) || !current.AsSpan().SequenceEqual(snapshot))
        {
            blocked = true;
            throw new IOException($"{Path.GetFileName(path)} 已由其他窗口修改。已暂停保存，请重新打开启动器。");
        }
    }

    public void Save<T>(T data)
    {
        using var lease = Lock();
        Validate();
        Write(JsonSerializer.SerializeToUtf8Bytes(data));
    }

    private void Write(byte[] next, Action? commit = null)
    {
        if (next.AsSpan().SequenceEqual(snapshot)) { commit?.Invoke(); return; }
        var temp = path + "." + Guid.NewGuid().ToString("N");
        string? previous = commit != null && snapshot != null ? temp + ".rollback" : null;
        try
        {
            File.WriteAllBytes(temp, next);
            if (previous != null) File.Replace(temp, path, previous);
            else File.Move(temp, path, overwrite: snapshot != null);
            var old = snapshot;
            snapshot = next;
            try { commit?.Invoke(); }
            catch
            {
                // Both writer locks are still held. Leave the backup available
                // if a third-party edit prevents restoring the original bytes.
                Validate();
                if (previous != null) File.Move(previous, path, overwrite: true);
                else File.Delete(path);
                snapshot = old;
                throw;
            }
            if (previous != null)
            {
                try { File.Delete(previous); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                { Console.Error.WriteLine("无法移除设置导入的临时回退文件。"); }
            }
        }
        finally { File.Delete(temp); }
    }

    // WPF import spans workspace.json and settings.json. Check both snapshots
    // before the first rename and restore either file on a write or selection failure.
    internal void SavePair<T>(T data, ProfileFile preferences, Preferences next, Func<bool> select)
    {
        var workspaceBytes = JsonSerializer.SerializeToUtf8Bytes(data);
        var settingsBytes = JsonSerializer.SerializeToUtf8Bytes(next);
        using var workspaceLock = Lock();
        using var settingsLock = preferences.Lock();
        Validate();
        preferences.Validate();
        Write(workspaceBytes, () => preferences.Write(settingsBytes, () =>
        {
            if (!select()) throw new IOException("游戏目录或任务状态已变化，请重新导入。");
        }));
    }
}
