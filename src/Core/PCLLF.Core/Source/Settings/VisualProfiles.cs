// SPDX-License-Identifier: MPL-2.0
using System;

namespace PCLCS;

// Stable on-disk values shared by both frontends. Do not infer them from translated captions.
public enum VisualProfile { Quality = 0, Balanced = 1, Performance = 2 }

public static class VisualProfiles {
    public const string Key = "UiVisualProfile";
    public const string LegacyKey = "UiPerformanceMode";
    public const VisualProfile Default = VisualProfile.Balanced;

    public static VisualProfile Normalize(int value) => value switch {
        (int)VisualProfile.Quality => VisualProfile.Quality,
        (int)VisualProfile.Performance => VisualProfile.Performance,
        _ => Default
    };

    public static int Read(string? value, Func<string?> legacy) {
        if (string.IsNullOrWhiteSpace(value)) {
            string? old = legacy()?.Trim();
            if (old is "1" or "-1" || string.Equals(old, "true", StringComparison.OrdinalIgnoreCase))
                return (int)VisualProfile.Performance;
        }
        return int.TryParse(value, out int n) ? (int)Normalize(n) : (int)Default;
    }

    // A frozen wallpaper may need one frame to display. Pausing and first-frame recovery
    // are owned by the presenter, independently of the budget used during decoding.
    public static int VideoRate(VisualProfile profile, bool focused, bool playing, bool software) {
        if (profile == VisualProfile.Performance) return 0;
        if (!focused) return 12;
        if (playing) return 15;
        if (software) return 20;
        return profile == VisualProfile.Quality ? 60 : 30;
    }

    public static int SpectrumRate(VisualProfile profile, bool cpu) =>
        profile == VisualProfile.Performance ? 0 : !cpu && profile == VisualProfile.Quality ? 60 : 30;
}
