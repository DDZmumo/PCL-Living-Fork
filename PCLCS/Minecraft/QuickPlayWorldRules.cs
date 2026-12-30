// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace PCLCS;

/// <summary>Read version details lazily so an invalid instance never triggers a metadata load.</summary>
public interface IQuickPlayVersion {
    bool VersionValid { get; }
    int VanillaMajor { get; }
    bool IsSnapshot { get; }
    DateTime ReleaseTime { get; }
}

/// <summary>Shared eligibility and explicit destination rules for ordinary and managed games.</summary>
public static class QuickPlayWorldRules {
    private static readonly DateTime FirstSnapshot = new(2023, 4, 5, 0, 0, 0, DateTimeKind.Utc);
    private static readonly string[] TargetFlags =
        ["--quickPlaySingleplayer", "--quickPlayMultiplayer", "--quickPlayRealms", "--server", "--port"];

    public static bool Supported(IQuickPlayVersion? version) =>
        version is not null && version.VersionValid && version.VanillaMajor >= 20 &&
        (!version.IsSnapshot || version.ReleaseTime.ToUniversalTime() >= FirstSnapshot);

    private static bool IsTarget(string token) {
        int separator = token.IndexOf('=');
        return Array.IndexOf(TargetFlags, separator < 0 ? token : token[..separator]) >= 0;
    }

    public static bool HasTarget(IEnumerable<string> arguments) => arguments.Any(IsTarget);

    internal static void ClearTargets(List<string> arguments) {
        RemoveArguments(arguments, TargetFlags);
        // An inline value is a single token. Never consume the next unrelated argument.
        arguments.RemoveAll(IsTarget);
    }

    // The compiled profile is part of the verified MMC input. Only editable
    // preference tokens may be rewritten to select a new destination.
    public static void ApplyManagedTarget(List<string> arguments, IEnumerable<string> profile, IQuickPlayVersion? version,
        string? world, string? server, Action<string>? verifyWorld = null) {
        if (world is null && server is null) return;
        if (HasTarget(profile)) throw new InvalidDataException("整合包已指定启动目标。");
        ApplyTarget(arguments, version, world, server, verifyWorld);
    }

    /// <summary>Validate the chosen destination before replacing any supplied game arguments.</summary>
    public static void ApplyTarget(List<string> arguments, IQuickPlayVersion? version,
        string? world, string? server, Action<string>? verifyWorld = null) {
        if (world is not null) {
            if (server is not null) throw new ArgumentException("不能同时指定存档和服务器。");
            if (!Supported(version)) throw new IOException("该 Minecraft 版本不支持 Quick Play。");
            verifyWorld?.Invoke(world);
            ClearTargets(arguments);
            arguments.AddRange(["--quickPlaySingleplayer", world]);
            return;
        }
        if (server is null) return;
        if (!LegacyServerAddress.TryParse(server, out var name, out int port))
            throw new InvalidDataException("无效的服务器地址。");
        // Some managed release profiles carry only a version and use the 1970 date
        // sentinel. A known older client still requires the separate host and port.
        bool modern = Supported(version) && (version!.ReleaseTime.Year == 1970 ||
            version.ReleaseTime.ToUniversalTime() >= FirstSnapshot);
        ClearTargets(arguments);
        if (modern) arguments.AddRange(["--quickPlayMultiplayer", server]);
        else arguments.AddRange(["--server", name, "--port", port.ToString(CultureInfo.InvariantCulture)]);
    }

    public static string WorldPath(string gameFolder, string? identifier, Action<string, string> ensureWithin) {
        if (string.IsNullOrWhiteSpace(identifier) || identifier == "." || identifier == ".." || LegacyFileName(identifier!) != identifier || identifier!.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new IOException("存档文件夹名称无效。");
        LegacyPathCharacters.Check(gameFolder);
        string root = Path.Combine(gameFolder, "saves");
        string world = Path.Combine(root, identifier!);
        ensureWithin(root, world);
        if (!Directory.Exists(world) || !File.Exists(Path.Combine(world, "level.dat")))
            throw new IOException("该存档已移动、删除或尚未完整生成，请刷新存档列表。");
        return world;
    }

    private static string LegacyFileName(string path) {
        LegacyPathCharacters.Check(path);
        return Path.GetFileName(path);
    }

    public static void RemoveArguments(List<string> arguments, IEnumerable<string> names) {
        HashSet<string> setNames = new(names, StringComparer.Ordinal);
        int index = 0;
        while (index < arguments.Count) {
            if (setNames.Contains(arguments[index])) {
                arguments.RemoveAt(index);
                if (index < arguments.Count && !arguments[index].StartsWith("--", StringComparison.Ordinal)) arguments.RemoveAt(index);
            } else {
                index++;
            }
        }
    }
}
