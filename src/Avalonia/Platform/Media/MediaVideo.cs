// SPDX-License-Identifier: MPL-2.0

namespace PCLLF.Desktop.Platform;

public static class MediaVideo
{
    public static bool IsVideo(string? path) => Path.GetExtension(path)?.ToLowerInvariant() is
        ".mp4" or ".m4v" or ".mov" or ".webm" or ".mkv" or ".avi" or ".wmv";
}
