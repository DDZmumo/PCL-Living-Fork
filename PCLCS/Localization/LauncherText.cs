// SPDX-License-Identifier: MPL-2.0
using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;

namespace PCLCS;

/// <summary>Launcher UI only. Never change the process culture used by Minecraft, JSON or version parsing.</summary>
public static class LauncherText
{
    public const string Setting = "UiLanguage";
    public const string Chinese = "zh-CN";
    public const string English = "en-US";
    public static string Active { get; private set; } = Chinese;
    public static string Selected { get; private set; } = Chinese;
    public static string Normalize(string? code) => code == English ? English : Chinese;

    // Both frontends share the same process. Already constructed pages keep their language until restart.
    public static void Initialize(string? code) => Active = Selected = Normalize(code);
    public static void Select(string code) => Selected = Normalize(code);

    private static readonly Lazy<Dictionary<string, string>> EnglishStrings = new(() =>
    {
        using var stream = typeof(LauncherText).Assembly.GetManifestResourceStream("PCLCS.Localization.en-US.json");
        if (stream is null) return new();
        using var reader = new StreamReader(stream);
        return JsonConvert.DeserializeObject<Dictionary<string, string>>(reader.ReadToEnd()) ?? new();
    });

    // Translate only the template. Arguments such as names, URLs and exception messages stay verbatim.
    public static string Format(string template, params object?[] arguments) =>
        string.Format(System.Globalization.CultureInfo.CurrentCulture, Get(template), arguments);

    // Dialog titles and button labels can also come from a custom home page.
    public static string? DialogLabel(string? text) => text is "提示" or "确定" or "取消" or "警告" or "错误" or "重试" or "关闭" or "Minecraft 出现错误"
        ? Get(text) : text;

    public static string Get(string text) => Get(text, Active);
    public static string Get(string text, string language) =>
        language == English && EnglishStrings.Value.TryGetValue(text, out var value)
            && !string.IsNullOrWhiteSpace(value) ? value : text;
}
