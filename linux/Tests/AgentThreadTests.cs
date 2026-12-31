// SPDX-License-Identifier: MPL-2.0
using PCLLF.Desktop.Backend;
using Xunit;

namespace PCLLF.Modern.Tests;

public sealed class AgentThreadTests
{
    private static AgentPrompt Input(string text) => new(text, []);

    [Theory]
    [InlineData(AgentReplyState.Failed)]
    [InlineData(AgentReplyState.Stopped)]
    [InlineData(AgentReplyState.Empty)]
    public void FailedTurnPausesQueueAndCannotEnterLaterContext(AgentReplyState state)
    {
        var chat = new AgentThread();
        var first = Input("retry this");
        chat.Begin(first);
        var files = new List<AgentAttachment> { new("file.log", "private", null, null) };
        var queued = new AgentPrompt("next", files);
        chat.Enqueue(queued);
        files.Clear();
        chat.Finish("incomplete", state);
        Assert.Empty(chat.Context);
        Assert.Equal(0L, chat.Tokens);
        Assert.Same(first, Assert.Single(chat.Replies).Input);
        Assert.Equal("incomplete", chat.Replies[0].Answer);
        Assert.True(Assert.Single(chat.Queue).Paused);
        Assert.Null(chat.Next(1000, out _));
        chat.Begin(first);
        chat.Finish("done", AgentReplyState.Complete);
        Assert.Same(first, Assert.Single(chat.Context).Input);
        Assert.Null(chat.Next(1000, out _));
        Assert.Same(queued, chat.Take(chat.Queue[0]));
        Assert.Equal("private", Assert.Single(queued.Files).Text);
        Assert.DoesNotContain("private", queued.Caption);
        Assert.Contains("private", queued.PromptText());
    }

    [Fact]
    public void ContextLimitRetainsEveryQueuedItemAndDoesNotAutoResume()
    {
        var chat = new AgentThread();
        chat.Begin(Input("first"));
        chat.Enqueue(Input("a long follow up"));
        chat.Enqueue(Input("another"));
        chat.Finish("a much longer reply than anticipated", AgentReplyState.Complete);
        Assert.Null(chat.Next(chat.Tokens, out bool overflow));
        Assert.True(overflow);
        Assert.Equal(2, chat.Queue.Count);
        Assert.All(chat.Queue, item => Assert.True(item.Paused));
        Assert.Null(chat.Next(10_000, out _));
    }

    [Fact]
    public void WhitespaceOnlyStreamingResultDoesNotSendTheNextInput()
    {
        var chat = new AgentThread();
        chat.Begin(Input("question"));
        chat.Enqueue(Input("wait for a reply"));
        chat.Finish("\n   ", AgentReplyState.Complete);
        Assert.Equal(AgentReplyState.Empty, Assert.Single(chat.Replies).State);
        Assert.Null(chat.Next(8192, out _));
        Assert.True(Assert.Single(chat.Queue).Paused);
    }

    [Fact]
    public void QueueLimitAndStaleActionsCannotLoseAnotherIdenticalMessage()
    {
        var chat = new AgentThread();
        chat.Begin(Input("question"));
        var repeated = Input("same");
        chat.Enqueue(repeated);
        chat.Enqueue(repeated);
        chat.Enqueue(repeated);
        Assert.Throws<IOException>(() => chat.Enqueue(Input("extra")));
        var first = chat.Queue[0];
        Assert.Same(repeated, chat.Take(first));
        Assert.Throws<InvalidOperationException>(() => chat.Take(first));
        Assert.Equal(2, chat.Queue.Count);
    }

    [Fact]
    public void PriorityDoesNotCancelTheActiveTurnOrResumeOtherPausedItems()
    {
        var chat = new AgentThread();
        chat.Begin(Input("first"));
        chat.Enqueue(Input("paused"));
        chat.Finish("", AgentReplyState.Stopped);
        chat.Begin(Input("second"));
        var next = Input("priority");
        chat.Enqueue(Input("later"));
        chat.Enqueue(next);
        chat.Prioritize(chat.Queue.Last());
        Assert.Equal(AgentReplyState.Sending, chat.Replies.Last().State);
        chat.Finish("done", AgentReplyState.Complete);
        Assert.Same(next, chat.Next(8192, out _));
        Assert.Equal("later", chat.Next(8192, out _)!.Text);
        Assert.True(Assert.Single(chat.Queue).Paused);
    }

    [Fact]
    public void ProviderChangeRetainsDraftAndAttachmentsButForbidsReplayingThem()
    {
        var chat = new AgentThread { AllowFiles = true };
        var draft = new AgentPrompt("unsent", [new("preview.png", null, [1, 2], "image/png")]);
        chat.Draft = draft;
        chat.Begin(Input("question"));
        chat.Enqueue(draft);
        chat.Finish("answer", AgentReplyState.Complete);
        chat.Archive();
        Assert.Single(chat.Replies);
        Assert.Empty(chat.Context);
        Assert.Same(draft, chat.Draft);
        Assert.Same(draft, Assert.Single(chat.Queue).Input);
        Assert.False(chat.AllowFiles);
        Assert.Throws<InvalidOperationException>(() => chat.Begin(draft));
        Assert.Null(chat.Next(8192, out _));
        Assert.Throws<InvalidOperationException>(() => chat.Take(chat.Queue[0]));
        Assert.False(draft.Allowed(true, false));
        Assert.False(draft.Allowed(false, true));
    }

    [Fact]
    public async Task AttachmentLabelDoesNotExposeHostPathOrFileContents()
    {
        using var input = new MemoryStream("private text"u8.ToArray());
        var file = await AgentAttachment.ReadAsync(@"C:\Users\Example\private\latest.log", input);
        Assert.Equal("latest.log", file.Name);
        Assert.Equal("latest.log", file.ToString());
        Assert.Equal("private text", file.Text);
    }

    [Fact]
    public void InspectionHidesWindowsAndMacUserDirectoriesAndPlayerIds()
    {
        var root = Directory.CreateTempSubdirectory("agent-evidence-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "logs"));
            File.WriteAllLines(Path.Combine(root, "logs", "latest.log"), [
                @"ERROR Missing C:\Users\Private Name\mods\example.jar",
                "ERROR Missing /Users/Private Name/Library/mods/example.jar",
                "ERROR user 12345678-1234-1234-1234-123456789abc",
                "ERROR --username PrivateUser"]);
            var report = AgentInspection.Inspect(new(root, "1.20.1", "1.20.1", null), InspectionKind.Errors);
            Assert.Contains("example.jar", report);
            Assert.DoesNotContain("Private", report);
            Assert.DoesNotContain("12345678", report);
        }
        finally { Directory.Delete(root, true); }
    }
}
