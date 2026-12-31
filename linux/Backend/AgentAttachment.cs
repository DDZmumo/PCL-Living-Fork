// SPDX-License-Identifier: MPL-2.0
using System.Text;

namespace PCLLF.Desktop.Backend;

// In-memory snapshot of one explicitly picked attachment. Never include its local path.
public sealed record AgentAttachment(string Name, string? Text, byte[]? Image, string? MediaType)
{
    public override string ToString() => Name;

    public static async Task<AgentAttachment> ReadAsync(string name, Stream input, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        string? media = Path.GetExtension(name).ToLowerInvariant() switch
        {
            ".png" => "image/png", ".jpg" or ".jpeg" => "image/jpeg", ".webp" => "image/webp",
            ".log" or ".txt" or ".md" or ".json" or ".toml" or ".properties" or ".yaml" or ".yml" or ".cfg" => null,
            _ => throw new IOException("请选择日志、文本、配置文件或 PNG、JPEG、WebP 图片。")
        };
        int limit = media == null ? 128 * 1024 : 4 * 1024 * 1024;
        var data = new byte[limit + 1];
        int n = await input.ReadAtLeastAsync(data, data.Length, false, ct);
        if (n == 0 || n > limit) throw new IOException("附件为空或过大。文本上限 128 KiB，图片上限 4 MiB。");
        var bytes = data.AsSpan(0, n);
        string file = Path.GetFileName(name.Replace('\\', '/')).ReplaceLineEndings(" ");
        if (media != null)
        {
            bool valid = media switch
            {
                "image/png" => bytes.StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }),
                "image/jpeg" => bytes.StartsWith(new byte[] { 255, 216, 255 }),
                _ => n >= 12 && bytes.StartsWith("RIFF"u8) && bytes[8..].StartsWith("WEBP"u8)
            };
            if (!valid) throw new IOException("附件与图片格式不匹配。");
            return new(file, null, bytes.ToArray(), media);
        }
        if (bytes.Contains((byte)0)) throw new IOException("不支持二进制文件。");
        try { return new(file, new UTF8Encoding(false, true).GetString(bytes).TrimStart('\uFEFF'), null, null); }
        catch (DecoderFallbackException) { throw new IOException("请选择 UTF-8 文本文件。"); }
    }
}
