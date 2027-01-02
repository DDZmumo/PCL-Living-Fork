// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using JsonSerializer = System.Text.Json.JsonSerializer;
using MeloongCore;
using PCLCS.Platform;

namespace PCLLF.Agent.Core.Conversation;

public sealed class AgentChatAttachmentRecord
{
    public string Name { get; set; } = string.Empty;
    public bool IsImage { get; set; }
    public string? MediaType { get; set; }
    public long SizeBytes { get; set; }
    public bool Excerpt { get; set; }
    public string? SourcePath { get; set; }
    public string? ThumbnailBase64 { get; set; }

    internal AgentChatAttachmentRecord Snapshot() => (AgentChatAttachmentRecord)MemberwiseClone();
}

public sealed class AgentChatMessageRecord
{
    public string Role { get; set; } = "user"; // "user" | "assistant" | "system"
    public string Text { get; set; } = string.Empty;
    public DateTimeOffset Timestamp { get; set; } = DateTimeOffset.UtcNow;
    public List<string> ToolSummaries { get; set; } = new();
    public List<AgentActionRecord> Actions { get; set; } = new();
    public List<AgentChatAttachmentRecord> Attachments { get; set; } = new();
    public long? ElapsedMs { get; set; }

    internal AgentChatMessageRecord Snapshot()
    {
        var copy = (AgentChatMessageRecord)MemberwiseClone();
        copy.ToolSummaries = [.. ToolSummaries];
        copy.Attachments = Attachments.ConvertAll(static item => item.Snapshot());
        copy.Actions = SnapshotActions();
        return copy;
    }

    internal List<AgentActionRecord> SnapshotActions() => Actions.ConvertAll(static item => new AgentActionRecord {
        Progress = item.Progress, Tool = item.Tool, Target = item.Target, Summary = item.Summary,
        State = item.State, DurationMs = item.DurationMs, Started = item.Started
    });
}

public sealed class AgentChatThreadRecord
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
    public string Title { get; set; } = "新对话";
    public bool TitleAutoNamed { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public List<AgentChatMessageRecord> Messages { get; set; } = new();

    // A queued copy shares only this opaque identity and immutable values with its UI record.
    internal readonly object HistoryIdentity = new();

    // Missing fields get their empty initializers. Explicit nulls and null collection
    // elements cannot be rendered or copied safely and must not overwrite the archive.
    internal bool HasValidContent() =>
        !string.IsNullOrWhiteSpace(Id) && Title != null && Messages != null &&
        Messages.TrueForAll(static m => m != null && m.Role != null && m.Text != null &&
            m.ToolSummaries != null && !m.ToolSummaries.Contains(null!) &&
            m.Actions != null && !m.Actions.Contains(null!) &&
            m.Attachments != null && !m.Attachments.Contains(null!));

    internal AgentChatThreadRecord? Snapshot()
    {
        if (!HasValidContent()) return null;
        var copy = (AgentChatThreadRecord)MemberwiseClone();
        copy.Messages = Messages.ConvertAll(static message => message.Snapshot());
        return copy;
    }
}

/// <summary>
/// Persists AI chat history threads locally under AppData\PCL Living Fork\Agent\chat-history.json.
/// </summary>
public sealed class LauncherAgentChatHistoryStore(string directory, IUserCredentialProtection credentials)
{
    // Both shells and replacement views must observe one submission order, including reads.
    // Only queue bookkeeping is locked. No file access or callbacks occur under this lock.
    private static readonly object Gate = new();
    private static Task _tail = Task.CompletedTask;
    private const string Prefix = "PCLLF-CHAT-DPAPI-1:";
    private static readonly byte[] Purpose = Encoding.UTF8.GetBytes("PCLLF.Agent.ChatHistory.v1");
    private static readonly JsonSerializerOptions ArchiveOptions = new() { RespectNullableAnnotations = true };
    private static bool _reportedFailure;

    private readonly IUserCredentialProtection _credentials = credentials ?? throw new ArgumentNullException(nameof(credentials));
    private readonly string HistoryFilePath = Path.GetFullPath(Path.Combine(directory, "chat-history.json"));

    static LauncherAgentChatHistoryStore()
    {
        PCLCS.Startup.LegacyMainTermination.BeforeLogFlush += DrainOnExit;
        AppDomain.CurrentDomain.ProcessExit += static (_, _) => DrainOnExit();
    }

    private static Task<T> Enqueue<T>(Func<T> operation)
    {
        var result = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (Gate)
        {
            // Keep the result separate so the tail never holds the last decrypted archive.
            _tail = _tail.ContinueWith(_ => {
                try { result.SetResult(operation()); }
                catch (Exception error) { result.SetException(error); }
            }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        }
        return result.Task;
    }

    private static Task PendingOperations()
    {
        lock (Gate) return _tail;
    }

    public Task FlushAsync() => PendingOperations();

    private static void DrainOnExit()
    {
        Task drain;
        lock (Gate)
        {
            // Only inspect the writer-owned collection directly when the queue is idle.
            if (_tail.IsCompleted && Staged.Count == 0) return;
            long stoppedAt = Stopwatch.GetTimestamp();
            drain = Enqueue(() => SaveInterruptedTurns(stoppedAt));
        }
        if (!drain.Wait(TimeSpan.FromSeconds(5)))
            Logger.Warn(PCLCS.LauncherText.Get("等待 AI 聊天记录保存超时，最近的对话可能未保存。"), LogBehavior.Toast);
    }

    // Keep revocation markers only while a view or pending snapshot can submit a late reply.
    // These entries have no message content and are accessed exclusively on the queue.
    private sealed class Registration(string path, string id)
    {
        public bool Revoked;
        public DateTimeOffset? ActiveTurn;
        public bool Matches(string archive, string? threadId) =>
            string.Equals(path, archive, StringComparison.OrdinalIgnoreCase) &&
            (threadId is null || string.Equals(id, threadId, StringComparison.OrdinalIgnoreCase));
    }
    private static readonly ConditionalWeakTable<object, Registration> Registrations = new();

    private void Revoke(string? id = null)
    {
        foreach (var (key, entry) in Registrations)
            if (entry.Matches(HistoryFilePath, id)) {
                entry.Revoked = true;
                Staged.Remove(key);
            }
    }

    // A stream may produce many tool updates. Retain just its latest display metadata,
    // never the live buffer, raw tool calls, view, or a second copy of the conversation.
    private sealed record InterruptedTurn(string Path, string Id, DateTimeOffset Revision, DateTimeOffset ReplyTime,
        string Status, List<AgentActionRecord> Actions, long ElapsedMs, long CapturedAt, IUserCredentialProtection Credentials);
    private static readonly Dictionary<object, InterruptedTurn> Staged = new();

    public void StageInterruptedTurn(AgentChatThreadRecord thread, long elapsedMs, string interruptedStatus)
    {
        if (thread.Messages?.LastOrDefault() is not { Role: "assistant", Actions: { } actions } reply ||
            actions.Contains(null!)) return;
        var key = thread.HistoryIdentity;
        var turn = new InterruptedTurn(HistoryFilePath, thread.Id, thread.UpdatedAt, reply.Timestamp,
            interruptedStatus, reply.SnapshotActions(), elapsedMs, Stopwatch.GetTimestamp(), _credentials);
        _ = Enqueue(() => {
            if (!Registrations.TryGetValue(key, out var entry) || entry.Revoked ||
                entry.ActiveTurn != turn.Revision || !entry.Matches(turn.Path, turn.Id)) return false;
            Staged[key] = turn;
            return true;
        });
    }

    private static bool SaveInterruptedTurns(long stoppedAt)
    {
        foreach (var archive in Staged.GroupBy(pair => pair.Value.Path, StringComparer.OrdinalIgnoreCase))
        {
            if (ReadHistoryCore(archive.Key, archive.First().Value.Credentials, migrate: false) is not { } all) continue;
            bool changed = false;
            foreach (var (_, turn) in archive)
            {
                var thread = all.Find(t => t.UpdatedAt == turn.Revision && string.Equals(t.Id, turn.Id, StringComparison.OrdinalIgnoreCase));
                if (thread?.Messages.LastOrDefault() is not { Role: "assistant" } reply ||
                    reply.Timestamp != turn.ReplyTime || reply.Text != turn.Status) continue;
                long elapsed = turn.ElapsedMs + (long)Stopwatch.GetElapsedTime(turn.CapturedAt, stoppedAt).TotalMilliseconds;
                reply.ElapsedMs = elapsed;
                reply.Actions = turn.Actions;
                foreach (var action in reply.Actions)
                    if (action.Pending) {
                        action.State = AgentActionState.Interrupted;
                        action.DurationMs = Math.Max(0, elapsed - action.Started);
                    }
                changed = true;
            }
            if (!changed || WriteAtomic(archive.Key, all, archive.First().Value.Credentials))
                foreach (var (key, _) in archive) Staged.Remove(key);
        }
        return Staged.Count == 0;
    }

    public void ClearAll() => ClearAllAsync().GetAwaiter().GetResult();

    public Task ClearAllAsync() => Enqueue(() => {
        string folder = Path.GetDirectoryName(HistoryFilePath)!;
        try
        {
            // Only the archive and leftover files from WriteAtomic belong to chat history.
            string prefix = Path.GetFileName(HistoryFilePath) + ".";
            foreach (string path in Directory.EnumerateFiles(folder, prefix + "*.tmp")) {
                var name = Path.GetFileName(path);
                if (name.Length == prefix.Length + 32 + 4 && Guid.TryParseExact(name.AsSpan(prefix.Length, 32), "N", out _))
                    File.Delete(path);
            }
            File.Delete(HistoryFilePath);
        }
        catch (DirectoryNotFoundException) { }
        Revoke();
        _reportedFailure = false;
        return true;
    });

    public List<AgentChatThreadRecord> LoadAll() => LoadAllAsync().GetAwaiter().GetResult();

    public Task<List<AgentChatThreadRecord>> LoadAllAsync() => Enqueue(() => {
        var threads = ReadHistoryCore(HistoryFilePath, _credentials, migrate: true) ?? new();
        foreach (var thread in threads)
            Registrations.Add(thread.HistoryIdentity, new Registration(HistoryFilePath, thread.Id));
        return threads;
    });

    public static List<AgentChatThreadRecord>? ReadHistory(string path, IUserCredentialProtection credentials, bool migrate) =>
        Enqueue(() => ReadHistoryCore(path, credentials, migrate)).GetAwaiter().GetResult();

    // A failed read is distinct from a new history. Never replace an unreadable archive.
    private static List<AgentChatThreadRecord>? ReadHistoryCore(string path, IUserCredentialProtection credentials, bool migrate)
    {
        try
        {
            string stored = File.ReadAllText(path, Encoding.UTF8);
            bool encrypted = stored.StartsWith(Prefix, StringComparison.Ordinal);
            byte[] bytes = encrypted
                ? credentials.Unprotect(Convert.FromBase64String(stored[Prefix.Length..]), Purpose)
                : Encoding.UTF8.GetBytes(stored);
            List<AgentChatThreadRecord> threads;
            try
            {
                threads = JsonSerializer.Deserialize<List<AgentChatThreadRecord>>(bytes, ArchiveOptions)
                    ?? throw new InvalidDataException();
                if (threads.Any(static t => t is null || !t.HasValidContent()))
                    throw new InvalidDataException();
                threads = threads.OrderByDescending(t => t.UpdatedAt).ToList();
            }
            finally { CryptographicOperations.ZeroMemory(bytes); }
            if (!encrypted && migrate) WriteAtomic(path, threads, credentials);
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

    public void SaveThread(AgentChatThreadRecord thread) => SaveThreadAsync(thread).GetAwaiter().GetResult();

    public Task<bool> SaveThreadAsync(AgentChatThreadRecord thread, string? interruptedStatus = null)
    {
        ArgumentNullException.ThrowIfNull(thread);
        var copy = thread.Snapshot();
        if (copy == null) return Enqueue(static () => { ReportFailure(); return false; });
        copy.UpdatedAt = thread.UpdatedAt = DateTimeOffset.UtcNow;
        // A forced exit may bypass Dispose. Keep the recovery text out of the live conversation.
        if (interruptedStatus != null && copy.Messages.LastOrDefault() is { Role: "assistant", Text.Length: 0 } reply)
            reply.Text = interruptedStatus;
        return Enqueue(() => {
            var entry = Registrations.GetValue(copy.HistoryIdentity, _ => new Registration(HistoryFilePath, copy.Id));
            if (entry.Revoked || !entry.Matches(HistoryFilePath, copy.Id) ||
                ReadHistoryCore(HistoryFilePath, _credentials, migrate: false) is not { } all) return false;
            all.RemoveAll(t => string.Equals(t.Id, copy.Id, StringComparison.OrdinalIgnoreCase));
            all.Insert(0, copy);
            var evicted = all.Count > 100 ? all.GetRange(100, all.Count - 100) : null;
            if (evicted != null) all.RemoveRange(100, evicted.Count);
            if (!WriteAtomic(HistoryFilePath, all, _credentials)) return false;
            Staged.Remove(copy.HistoryIdentity);
            entry.ActiveTurn = interruptedStatus == null ? null : copy.UpdatedAt;
            if (evicted != null) foreach (var expired in evicted) Revoke(expired.Id);
            return true;
        });
    }

    public Task<bool> SaveTitleAsync(AgentChatThreadRecord thread)
    {
        ArgumentNullException.ThrowIfNull(thread);
        var (identity, id, title, autoNamed) = (thread.HistoryIdentity, thread.Id, thread.Title, thread.TitleAutoNamed);
        return Enqueue(() => {
            if (!Registrations.TryGetValue(identity, out var entry) || entry.Revoked || !entry.Matches(HistoryFilePath, id) ||
                ReadHistoryCore(HistoryFilePath, _credentials, migrate: false) is not { } all) return false;
            var target = all.Find(t => string.Equals(t.Id, id, StringComparison.OrdinalIgnoreCase));
            if (target is null) return false;
            target.Title = title;
            target.TitleAutoNamed = autoNamed;
            return WriteAtomic(HistoryFilePath, all, _credentials);
        });
    }

    public void DeleteThread(string threadId) => DeleteThreadAsync(threadId).GetAwaiter().GetResult();

    public Task<bool> DeleteThreadAsync(string threadId) => Enqueue(() => {
        if (string.IsNullOrWhiteSpace(threadId)) return false;
        if (ReadHistoryCore(HistoryFilePath, _credentials, migrate: false) is not { } all) return false;
        if (all.RemoveAll(t => string.Equals(t.Id, threadId, StringComparison.OrdinalIgnoreCase)) > 0 &&
            !WriteAtomic(HistoryFilePath, all, _credentials)) return false;
        Revoke(threadId);
        return true;
    });

    public static string DeriveTitle(string firstUserMessage, IReadOnlyList<AgentChatAttachmentRecord>? attachments = null)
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

    private static bool WriteAtomic(string path, List<AgentChatThreadRecord> threads, IUserCredentialProtection credentials)
    {
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(threads, ArchiveOptions);
            byte[] encrypted;
            try { encrypted = credentials.Protect(bytes, Purpose); }
            finally { CryptographicOperations.ZeroMemory(bytes); }
            File.WriteAllText(temp, Prefix + Convert.ToBase64String(encrypted), Encoding.UTF8);
            File.Move(temp, path, overwrite: true);
            _reportedFailure = false;
            return true;
        }
        catch (Exception) { ReportFailure(); return false; }
        finally { try { File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }
}
