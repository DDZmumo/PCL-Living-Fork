// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
#nullable enable
using System;
using System.IO;
using System.Text;
using MeloongCore;
using Newtonsoft.Json;

namespace PCL;

/// <summary>Small atomic JSON documents under PCL\Advanced. Corrupt files are preserved for diagnosis and reset in memory.</summary>
internal static class LauncherFeatureStorage
{
    private static readonly object Gate = new();
    private static readonly JsonSerializerSettings Json = new()
    {
        Formatting = Formatting.Indented, ObjectCreationHandling = ObjectCreationHandling.Replace,
        DateParseHandling = DateParseHandling.DateTime, DateTimeZoneHandling = DateTimeZoneHandling.Utc,
        TypeNameHandling = TypeNameHandling.None, MaxDepth = 32
    };

    internal static string DirectoryPath => Path.Combine(Paths.Base, "PCL", "Advanced");
    internal static string PathFor(string name) => Path.Combine(DirectoryPath, name + ".json");

    internal static T Read<T>(string name, Func<T> fallback) where T : class
    {
        lock (Gate)
        {
            string file = PathFor(name);
            if (!File.Exists(file)) return fallback();
            try
            {
                string text = File.ReadAllText(file, Encoding.UTF8);
                if (text.Length > 16 * 1024 * 1024) throw new InvalidDataException("扩展功能配置文件超过大小限制。");
                return JsonConvert.DeserializeObject<T>(text, Json) ?? fallback();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
            {
                Logger.Warn(error, "扩展功能配置无法读取，已保留原文件并使用安全默认值：" + file);
                try
                {
                    string corrupt = file + ".corrupt-" + DateTime.UtcNow.ToString("yyyyMMddHHmmssfff");
                    if (File.Exists(file) && !File.Exists(corrupt)) File.Copy(file, corrupt, overwrite: false);
                }
                catch (Exception backupError) when (backupError is IOException or UnauthorizedAccessException)
                {
                    Logger.Warn(backupError, "无法备份损坏的扩展功能配置。");
                }
                return fallback();
            }
        }
    }

    internal static void Write<T>(string name, T value) where T : class
    {
        lock (Gate)
        {
            Directory.CreateDirectory(DirectoryPath);
            string file = PathFor(name);
            string temporary = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                string text = JsonConvert.SerializeObject(value, Json);
                File.WriteAllText(temporary, text, new UTF8Encoding(false));
                File.Move(temporary, file, overwrite: true);
            }
            finally
            {
                try { if (File.Exists(temporary)) File.Delete(temporary); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }
}
