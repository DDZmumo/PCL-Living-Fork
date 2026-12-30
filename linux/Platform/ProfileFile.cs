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

    public void Save<T>(T data)
    {
        if (blocked) throw new IOException($"无法读取 {Path.GetFileName(path)}，已暂停保存并保留原文件。");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        // Serialize writers across processes. The lock file must not be unlinked while another writer can open it.
        using var lease = new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
        var current = Read();
        if ((current == null) != (snapshot == null) || !current.AsSpan().SequenceEqual(snapshot))
        {
            blocked = true;
            throw new IOException($"{Path.GetFileName(path)} 已由其他窗口修改。已暂停保存，请重新打开启动器。");
        }
        var next = JsonSerializer.SerializeToUtf8Bytes(data);
        if (next.AsSpan().SequenceEqual(current)) return;
        var temp = path + "." + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllBytes(temp, next);
            File.Move(temp, path, overwrite: current != null);
            snapshot = next;
        }
        finally { File.Delete(temp); }
    }
}
