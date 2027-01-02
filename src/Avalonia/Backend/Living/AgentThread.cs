// SPDX-License-Identifier: MPL-2.0
using System.Text;
using PCLLF.Agent.Core.Conversation;

namespace PCLLF.Desktop.Backend;

// Session-only data. Keep attachment snapshots separate from display text and from the saved profile.
public sealed class AgentPrompt
{
    public string Text { get; }
    public IReadOnlyList<AgentAttachment> Files { get; }
    public string Caption { get; }
    public long Tokens { get; }
    public static long Estimate(string? value) => string.IsNullOrEmpty(value) ? 0 : (Encoding.UTF8.GetByteCount(value) + 2L) / 3;

    public AgentPrompt(string text, IEnumerable<AgentAttachment> files)
    {
        Text = text;
        Files = files.ToArray();
        Caption = string.IsNullOrWhiteSpace(text) ? string.Join("、", Files.Select(f => f.Name)) : text.Trim();
        Tokens = Estimate(text) + Files.Sum(f => Estimate(f.Name) + 12 + (f.Image == null ? Estimate(f.Text) : 1024));
    }

    public bool Allowed(bool allowFiles, bool allowImages) =>
        Files.Count == 0 || allowFiles && (allowImages || Files.All(f => f.Image == null));

    public string PromptText()
    {
        var result = new StringBuilder(string.IsNullOrWhiteSpace(Text) ? "请查看附件。" : Text.Trim());
        foreach (var file in Files)
        {
            result.Append("\n\n附件 ").AppendLine(file.Name);
            if (file.Text != null) result.Append(file.Text);
        }
        return result.ToString();
    }
}

public enum AgentReplyState { Sending, Complete, Failed, Stopped, Empty }

public sealed class AgentReply(AgentPrompt input)
{
    public AgentPrompt Input { get; } = input;
    public AgentChatMessageRecord Activity { get; } = new() { Role = "assistant" };
    public AgentReplyState State { get; internal set; }
    public string Answer { get; internal set; } = "";
}

public sealed class AgentPending(AgentPrompt input)
{
    public AgentPrompt Input { get; } = input;
    public bool Paused { get; internal set; }
}

/// <summary>One in-memory conversation. Failed or interrupted turns stay visible and do not enter model context.</summary>
public sealed class AgentThread
{
    private readonly List<AgentReply> replies = [];
    private readonly List<AgentPending> queue = [];
    public IReadOnlyList<AgentReply> Replies => replies;
    public IEnumerable<AgentReply> Context => Archived ? [] : replies.Where(r => r.State == AgentReplyState.Complete);
    public IReadOnlyList<AgentPending> Queue => queue;
    public DateTime Updated { get; private set; } = DateTime.Now;
    public long Tokens { get; private set; }
    public bool Archived { get; private set; }
    public bool AllowFiles { get; set; }
    public AgentPrompt? Draft { get; set; }
    public string Title => (replies.FirstOrDefault()?.Input.Caption ?? Draft?.Caption ?? "新对话").Split('\n', 2)[0];
    public bool HasContent => replies.Count > 0 || queue.Count > 0 || Draft != null;

    private void RequireWritable()
    {
        if (Archived) throw new InvalidOperationException("以前的模型服务对话仅供查看，请新建对话。");
    }

    public AgentReply Begin(AgentPrompt input)
    {
        RequireWritable();
        if (replies.LastOrDefault()?.State == AgentReplyState.Sending)
            throw new InvalidOperationException("请先等待当前回复结束。");
        Updated = DateTime.Now;
        var reply = new AgentReply(input);
        replies.Add(reply);
        return reply;
    }

    public void Finish(string answer, AgentReplyState state)
    {
        RequireWritable();
        var reply = replies.Last();
        if (reply.State != AgentReplyState.Sending || state == AgentReplyState.Sending)
            throw new InvalidOperationException("对话状态已变化。");
        if (state == AgentReplyState.Complete && string.IsNullOrWhiteSpace(answer)) state = AgentReplyState.Empty;
        reply.Answer = answer;
        reply.State = state;
        if (state == AgentReplyState.Complete) Tokens += reply.Input.Tokens + AgentPrompt.Estimate(answer);
        else Pause();
    }

    public void Enqueue(AgentPrompt input)
    {
        RequireWritable();
        if (queue.Count >= 3) throw new IOException("请先发送或移除队列中的消息。");
        queue.Add(new(input));
    }

    public void Pause()
    {
        foreach (var item in queue) item.Paused = true;
    }

    public void Archive()
    {
        Pause();
        AllowFiles = false;
        Archived = true;
    }

    public AgentPrompt Take(AgentPending item)
    {
        RequireWritable();
        if (!queue.Remove(item)) throw new InvalidOperationException("消息已不在队列中。");
        return item.Input;
    }

    public void Prioritize(AgentPending item)
    {
        Take(item);
        item.Paused = false;
        queue.Insert(0, item);
    }

    public AgentPrompt? Next(long limitWithoutInstructions, out bool overflow)
    {
        overflow = false;
        if (Archived || queue.FirstOrDefault(item => !item.Paused) is not { } next) return null;
        if (Tokens + next.Input.Tokens <= limitWithoutInstructions) return Take(next);
        Pause();
        overflow = true;
        return null;
    }
}
