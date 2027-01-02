// SPDX-License-Identifier: MPL-2.0
using System.Security.Cryptography;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.VisualTree;
using PCLLF.Desktop.Backend;
using PCLLF.Modern;

namespace PCLLF.Desktop.Tests;

internal static partial class Program
{
    private static void CheckEmbeddedFonts(Window window)
    {
        const string folder = "avares://PCLLF.Avalonia.Modern/Assets/Fonts";
        var family = App.InterfaceFont;
        Check(window.FontFamily == family && family.Key != null, "embedded window family");
        foreach (var (file, weight, sha) in new[] {
            ("Regular", FontWeight.Normal, "297B088424BE212207DF2CE8B98E335468B782AA6B96832AF0B8B773D711E2B1"),
            ("Medium", FontWeight.Medium, "6ED1553EDCCDDC48EB27FF25D134A4A715CF54211238D4840B3038576CBA1944"),
            ("Bold", FontWeight.Bold, "43A424B85E47FB53A17B3B32026A71801F86F8E022CA6798D186B47D39FA5F01")
        })
        {
            using var stream = AssetLoader.Open(new Uri($"{folder}/HarmonyOS_Sans_SC_{file}.ttf"));
            Check(Convert.ToHexString(SHA256.HashData(stream)) == sha, "embedded font must be unmodified: " + file);
            if (!FontManager.Current.TryGetGlyphTypeface(new Typeface(family, FontStyle.Normal, weight), out var glyphs))
                throw new InvalidOperationException("Unable to resolve " + family + " " + weight);
            Console.WriteLine($"Font {file} => {glyphs.FamilyName}, {glyphs.TypographicFamilyName}, {glyphs.Weight}, {glyphs.FontSimulations}");
            Check((glyphs.TypographicFamilyName == "HarmonyOS Sans SC" || glyphs.FamilyName == "HarmonyOS Sans SC") &&
                glyphs.Weight == weight && glyphs.FontSimulations == FontSimulations.None,
                "rendering a different family or weight for " + file);
        }
        Check(InformationCatalog.LicenseText("HarmonyOS-Sans.txt").Contains("Copyright 2021 Huawei Device Co., Ltd."),
            "missing embedded HarmonyOS Sans license");
        CheckWindowLabels(window);
    }

    private static void CheckWindowLabels(Window window)
    {
        var labels = window.GetVisualDescendants().OfType<TextBlock>()
            .Where(t => t.IsEffectivelyVisible && !string.IsNullOrWhiteSpace(t.Text)).ToList();
        Check(labels.Count != 0, "font sample needs visible labels");
        var different = labels.FirstOrDefault(t => t.FontFamily != App.InterfaceFont);
        Check(different == null, $"unexpected UI font {different?.FontFamily}, {different?.GetType().Name} on {different?.Text}");
    }
}
