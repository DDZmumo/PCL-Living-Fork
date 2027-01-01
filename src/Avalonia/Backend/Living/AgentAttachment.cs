// SPDX-License-Identifier: MPL-2.0
using System.IO.Compression;
using System.Text;
using PCLCS;
using PCLCS.Applications;
using PCLLF.Agent.Core.Workspace;
using SkiaSharp;

namespace PCLLF.Desktop.Backend;

// In-memory snapshot of one explicitly picked attachment. Never include its local path.
public sealed record AgentAttachment(string Name, string? Text, byte[]? Image, string? MediaType)
{
    public int ImageWidth { get; private init; }
    public int ImageHeight { get; private init; }
    public override string ToString() => Name;

    // Same exclusions as GlassAgentChatView.ReadAttachment, before opening a picked file.
    public static void ValidateSource(string path)
    {
        var full = Path.GetFullPath(path);
        if (AgentWorkspaceGuard.IsSensitivePath(full) ||
            AgentWorkspaceGuard.IsSensitivePath(AgentWorkspaceGuard.ResolvePhysicalPath(full)) ||
            (File.GetAttributes(full) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
            throw new IOException("不能添加凭据、私密配置或链接文件。");
    }

    public static async Task<AgentAttachment> ReadAsync(string name, Stream input, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        string file = Path.GetFileName(name.Replace('\\', '/'));
        if (AgentWorkspaceGuard.IsSensitivePath(file) || file.Any(char.IsControl))
            throw new IOException("不能添加凭据、私密配置或链接文件。");
        bool gzip = file.EndsWith(".log.gz", StringComparison.OrdinalIgnoreCase);
        string? media = Path.GetExtension(name).ToLowerInvariant() switch
        {
            ".png" => "image/png", ".jpg" or ".jpeg" => "image/jpeg", ".webp" => "image/webp",
            ".gz" when gzip => null,
            ".log" or ".txt" or ".md" or ".json" or ".json5" or ".toml" or ".properties" or ".yaml" or ".yml" or ".cfg"
                or ".ini" or ".xml" or ".csv" or ".cs" or ".java" or ".js" or ".py" => null,
            _ => throw new IOException("请选择日志、文本、配置文件或 PNG、JPEG、WebP 图片。")
        };
        bool log = gzip || file.EndsWith(".log", StringComparison.OrdinalIgnoreCase);
        int limit = log || media != null ? 4 * 1024 * 1024 : 128 * 1024;
        var bytes = await ReadBounded(input);
        if (gzip)
        {
            using var compressed = new MemoryStream(bytes, writable: false);
            using var expanded = new GZipStream(compressed, CompressionMode.Decompress);
            bytes = await ReadBounded(expanded);
        }
        if (media != null)
        {
            using var stream = new MemoryStream(bytes, writable: false);
            using var codec = SKCodec.Create(stream);
            var expected = media switch
            {
                "image/png" => SKEncodedImageFormat.Png,
                "image/jpeg" => SKEncodedImageFormat.Jpeg,
                _ => SKEncodedImageFormat.Webp
            };
            if (codec == null || codec.EncodedFormat != expected) throw new IOException("附件与图片格式不匹配。");
            LauncherContentDownload.ValidateImageSize(codec.Info.Width, codec.Info.Height);
            var format = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var image = new SKBitmap(format);
            if (codec.GetPixels(format, image.GetPixels()) != SKCodecResult.Success) throw new IOException("附件与图片格式不匹配。");
            ct.ThrowIfCancellationRequested();
            return new(file, null, bytes, media) { ImageWidth = format.Width, ImageHeight = format.Height };
        }
        if (bytes.Contains((byte)0)) throw new IOException("不支持二进制文件。");
        try
        {
            var text = new UTF8Encoding(false, true).GetString(bytes).TrimStart('\uFEFF');
            if (string.IsNullOrWhiteSpace(text)) throw new IOException("所选文件为空，无法添加。");
            var sanitizer = new LogExportBackend.LineSanitizer();
            // A credential header can lie outside both excerpt windows. Preserve the same
            // sanitizer state through all lines, including folded Authorization values.
            var clean = new StringBuilder(text.Length);
            bool first = true;
            foreach (var line in text.AsSpan().EnumerateLines())
            {
                ct.ThrowIfCancellationRequested();
                if (!first) clean.Append('\n');
                clean.Append(sanitizer.Clean(line.ToString()));
                first = false;
            }
            text = clean.ToString();
            if (log && text.Length > 32000)
            {
                int head = text.LastIndexOf('\n', 7999);
                int tail = text.IndexOf('\n', text.Length - 24000);
                if (head < 0 && tail < 0) throw new IOException("日志行过长，请先截取相关内容。");
                text = (head < 0 ? "" : text[..head]) + "\n… 已省略中间内容 …\n" +
                    (tail < 0 ? "" : text[(tail + 1)..]);
            }
            ct.ThrowIfCancellationRequested();
            return new(file, text, null, null);
        }
        catch (DecoderFallbackException) { throw new IOException("请选择 UTF-8 文本文件。"); }

        async Task<byte[]> ReadBounded(Stream stream)
        {
            var data = new byte[limit + 1];
            int n = await stream.ReadAtLeastAsync(data, data.Length, false, ct);
            if (n == 0 || n > limit)
                throw new IOException("附件为空或过大。文本上限 128 KiB，图片和日志上限 4 MiB，压缩日志按解压前后分别检查。");
            return data[..n];
        }
    }
}
