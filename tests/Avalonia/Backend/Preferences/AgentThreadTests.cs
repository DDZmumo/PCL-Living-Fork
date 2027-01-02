// SPDX-License-Identifier: MPL-2.0
using System.IO.Compression;
using System.Text;
using PCLLF.Desktop.Backend;
using SkiaSharp;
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
    public async Task AttachmentUsesWpfCredentialPolicyAndValidatesRealPixels()
    {
        using var text = new MemoryStream("accessToken=hide-me\nhello"u8.ToArray());
        await Assert.ThrowsAsync<IOException>(() => AgentAttachment.ReadAsync("launcher_accounts.json", text));
        Assert.Equal(0, text.Position);
        var log = await AgentAttachment.ReadAsync("latest.log", text);
        Assert.DoesNotContain("hide-me", log.Text);
        Assert.Contains("hello", log.Text);
        using var truncated = new MemoryStream([137, 80, 78, 71, 13, 10, 26, 10]);
        await Assert.ThrowsAsync<IOException>(() => AgentAttachment.ReadAsync("preview.png", truncated));
        using var pixels = new SKBitmap(24, 3);
        pixels.Erase(SKColors.Blue);
        using var encoded = pixels.Encode(SKEncodedImageFormat.Png, 100);
        using var source = new MemoryStream(encoded.ToArray());
        var image = await AgentAttachment.ReadAsync("preview.png", source);
        Assert.Equal(24, image.ImageWidth);
        Assert.Equal(3, image.ImageHeight);
        Assert.Equal("image/png", image.MediaType);
    }

    private static async Task<MemoryStream> Zip(byte[] bytes)
    {
        var compressed = new MemoryStream();
        await using (var writer = new GZipStream(compressed, CompressionLevel.Fastest, leaveOpen: true))
            await writer.WriteAsync(bytes);
        compressed.Position = 0;
        return compressed;
    }

    [Theory]
    [InlineData(false, "accessToken:\n")]
    [InlineData(true, "accessToken:\n")]
    [InlineData(false, "Authorization: Bearer value\n first folded line\n\t")]
    [InlineData(true, "Authorization: Bearer value\n first folded line\n\t")]
    public async Task LogExcerptRedactsValuesWhoseCredentialHeaderWasOmitted(bool gzip, string header)
    {
        var bytes = Encoding.UTF8.GetBytes(new string('z', 8400) + "\n" + header + "TEST_MARKER_123\n" +
            new string('x', header.EndsWith('\t') ? 23982 : 23983));
        using var stream = gzip ? await Zip(bytes) : new MemoryStream(bytes);
        var log = await AgentAttachment.ReadAsync(gzip ? "latest.log.gz" : "latest.log", stream);
        Assert.DoesNotContain("TEST_MARKER_123", log.Text);
        Assert.Contains("已省略中间内容", log.Text);
        Assert.EndsWith("xxxxxxxx", log.Text);
    }

    [Fact]
    public async Task CompressedLogsAreBoundedAndLongLogsKeepSanitizedHeadAndTail()
    {
        using var stream = await Zip(Encoding.UTF8.GetBytes("start\n" + new string('a', 140000) +
            "\nAuthorization: Bearer hide-me\nend"));
        var log = await AgentAttachment.ReadAsync("2027-01-01.log.gz", stream);
        Assert.Equal("2027-01-01.log.gz", log.Name);
        Assert.StartsWith("start", log.Text);
        Assert.EndsWith("end", log.Text);
        Assert.DoesNotContain("hide-me", log.Text);
        Assert.True(log.Text!.Length < 100);
        using var oversized = await Zip(new byte[4 * 1024 * 1024 + 1]);
        var error = await Assert.ThrowsAsync<IOException>(() => AgentAttachment.ReadAsync("oversized.log.gz", oversized));
        Assert.Contains("4 MiB", error.Message);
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
