// SPDX-License-Identifier: MPL-2.0
#nullable enable
namespace PCL;

public partial class Settings
{
    // The UiBackground prefix also subjects this preference to the pack's wallpaper policy.
    internal const string NeuroPresetKey = "UiBackgroundNeuroPreset";
    internal const string NeuroCardSideKey = "UiBackgroundNeuroCardSide";
    internal const string NeuroParallaxKey = "UiNeuroParallax";
    internal static event System.Action? NeuroParallaxChanged;

    static Settings()
    {
        Entries.Add(PCLCS.LfRegistryStorage.NeuroOnboardingStep, new Setting(PCLCS.LfRegistryStorage.NeuroOnboardingStep, 0, Sources.Registry));
        Entries.Add(PCLCS.LfRegistryStorage.NeuroOnboardingTour, new Setting(PCLCS.LfRegistryStorage.NeuroOnboardingTour, 0, Sources.Registry));
        Entries.Add(NeuroPresetKey, new Setting(NeuroPresetKey, 0));
        Entries.Add(NeuroCardSideKey, new Setting(NeuroCardSideKey, 0));
        Entries.Add(NeuroParallaxKey, new Setting(NeuroParallaxKey, true, OnChanged: _ => NeuroParallaxChanged?.Invoke()));
        Entries.Add("UiNeuroCompanions", new Setting("UiNeuroCompanions", true));
    }
}
