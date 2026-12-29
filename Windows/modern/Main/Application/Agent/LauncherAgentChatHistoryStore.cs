// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using JsonSerializer = System.Text.Json.JsonSerializer;
using MeloongCore;

namespace PCL;

internal sealed class AgentChatAttachmentRecord
{
    public string Name { get; set; } = string.Empty;
    public bool IsImage { get; set; }
    public string? MediaType { get; set; }
    public long SizeBytes { get; set; }
    public bool Excerpt { get; set; }
    public string? SourcePath { get; set; }
    public string? ThumbnailBase64 { get; set; }
}

internal sealed class AgentChatMessageRecord
{
    public string Role { get; set; } = "user"; // "user" | "assistant" | "system"
    public string Text { get; set; } = string.Empty;
    public DateTimeOffset Timestamp { get; set; } = DateTimeOffset.UtcNow;
    public List<string> ToolSummaries { get; set; } = new();
    public List<AgentActionRecord> Actions { get; set; } = new();
    public List<AgentChatAttachmentRecord> Attachments { get; set; } = new();
    public long? ElapsedMs { get; set; }
}

internal sealed class AgentChatThreadRecord
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
    public string Title { get; set; } = "新对话";
    public bool TitleAutoNamed { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public List<AgentChatMessageRecord> Messages { get; set; } = new();
}

/// <summary>
/// Persists AI chat history threads locally under AppData\PCL Living Fork\Agent\chat-history.json.
/// </summary>
internal sealed class LauncherAgentChatHistoryStore(string directory)
{
    private static readonly object Gate = new();
    private const string Prefix = "PCLLF-CHAT-DPAPI-1:";
    private static readonly byte[] Purpose = Encoding.UTF8.GetBytes("PCLLF.Agent.ChatHistory.v1");
    private static bool _reportedFailure;

    private readonly string HistoryFilePath = Path.Combine(directory, "chat-history.json");

    internal void ClearAll()
    {
        lock (Gate)
        {
            string folder = Path.GetDirectoryName(HistoryFilePath)!;
            if (!Directory.Exists(folder)) return;
            // Only the archive and leftover files from WriteAtomic belong to chat history.
            string prefix = Path.GetFileName(HistoryFilePath) + ".";
            foreach (string path in Directory.EnumerateFiles(folder, prefix + "*.tmp")) {
                var name = Path.GetFileName(path);
                if (name.Length == prefix.Length + 32 + 4 && Guid.TryParseExact(name.AsSpan(prefix.Length, 32), "N", out _))
                    File.Delete(path);
            }
            File.Delete(HistoryFilePath);
            _reportedFailure = false;
        }
    }

    internal List<AgentChatThreadRecord> LoadAll()
    {
        lock (Gate)
        {
            return ReadHistory(HistoryFilePath, migrate: true) ?? new();
        }
    }

    // A failed read is distinct from a new history. Never replace an unreadable archive.
    internal static List<AgentChatThreadRecord>? ReadHistory(string path, bool migrate)
    {
        try
        {
            string stored = File.ReadAllText(path, Encoding.UTF8);
            bool encrypted = stored.StartsWith(Prefix, StringComparison.Ordinal);
            byte[] bytes = encrypted
                ? ProtectedData.Unprotect(Convert.FromBase64String(stored[Prefix.Length..]), Purpose, DataProtectionScope.CurrentUser)
                : Encoding.UTF8.GetBytes(stored);
            List<AgentChatThreadRecord> threads;
            try
            {
                threads = JsonSerializer.Deserialize<List<AgentChatThreadRecord>>(bytes)
                    ?? throw new InvalidDataException();
                threads = threads.OrderByDescending(t => t.UpdatedAt).ToList();
            }
            finally { CryptographicOperations.ZeroMemory(bytes); }
            if (!encrypted && migrate) WriteAtomic(path, threads);
            return threads;
        }
        catch (FileNotFoundException) { return new(); }
        catch (DirectoryNotFoundException) { return new(); }
        catch (Exception) { ReportFailure(); return null; }
    }

    private static void ReportFailure()
    {
        if (_reportedFailure) return;
        _reportedFailure = true;
        Logger.Warn("无法读取或保存 AI 聊天记录，原文件已保留。请确认正在使用原 Windows 账户。", LogBehavior.Toast);
    }

    internal void SaveThread(AgentChatThreadRecord thread)
    {
        ArgumentNullException.ThrowIfNull(thread);
        lock (Gate)
        {
            if (ReadHistory(HistoryFilePath, migrate: false) is not { } all) return;
            all.RemoveAll(t => string.Equals(t.Id, thread.Id, StringComparison.OrdinalIgnoreCase));
            thread.UpdatedAt = DateTimeOffset.UtcNow;
            all.Insert(0, thread);
            if (all.Count > 100)
            {
                all.RemoveRange(100, all.Count - 100);
            }

            WriteAtomic(HistoryFilePath, all);
        }
    }

    internal void DeleteThread(string threadId)
    {
        if (string.IsNullOrWhiteSpace(threadId)) return;
        lock (Gate)
        {
            if (ReadHistory(HistoryFilePath, migrate: false) is not { } all) return;
            if (all.RemoveAll(t => string.Equals(t.Id, threadId, StringComparison.OrdinalIgnoreCase)) > 0)
            {
                WriteAtomic(HistoryFilePath, all);
            }
        }
    }

    internal static string DeriveTitle(string firstUserMessage, IReadOnlyList<AgentChatAttachmentRecord>? attachments = null)
    {
        string singleLine = (firstUserMessage ?? string.Empty).Replace("\r", " ").Replace("\n", " ").Trim();
        if (singleLine.Length == 0 && attachments is { Count: > 0 })
        {
            if (attachments.All(a => a.IsImage))
                return attachments.Count == 1 ? "图片分析" : $"分析 {attachments.Count} 张图片";
            if (attachments.Count == 1)
                singleLine = "分析 " + attachments[0].Name;
            else
                return $"分析 {attachments.Count} 个附件";
        }
        if (singleLine.Length == 0) return "新对话";
        return singleLine.Length <= 22 ? singleLine : singleLine[..22] + "…";
    }

    private static void WriteAtomic(string path, List<AgentChatThreadRecord> threads)
    {
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(threads);
            byte[] encrypted;
            try { encrypted = ProtectedData.Protect(bytes, Purpose, DataProtectionScope.CurrentUser); }
            finally { CryptographicOperations.ZeroMemory(bytes); }
            File.WriteAllText(temp, Prefix + Convert.ToBase64String(encrypted), Encoding.UTF8);
            File.Move(temp, path, overwrite: true);
            _reportedFailure = false;
        }
        catch (Exception) { ReportFailure(); }
        finally { try { File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }
}
