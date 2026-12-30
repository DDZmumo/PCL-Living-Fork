// SPDX-License-Identifier: MPL-2.0
using System.Text;
using PCLLF.Agent.Core.Bridges;

namespace PCLLF.Agent.Core.Conversation;

/// <summary>Unsent input is held in memory only. The archive receives only reviewed display metadata.</summary>
public sealed record AgentDraftAttachment(
    string Name,
    string Text,
    bool Excerpt,
    byte[]? ImageBytes = null,
    string? MediaType = null,
    long SizeBytes = 0,
    string? SourcePath = null,
    string? ThumbnailBase64 = null,
    int ImageWidth = 0,
    int ImageHeight = 0)
{
    public int Tokens { get; } = ImageBytes is null ? (Encoding.UTF8.GetByteCount(Text) + 2) / 3 : 1024;
    public bool IsImage => ImageBytes is not null;

    public AgentChatAttachmentRecord ToRecord() => new()
    {
        Name = Name,
        IsImage = IsImage,
        MediaType = MediaType,
        SizeBytes = SizeBytes > 0 ? SizeBytes : (ImageBytes?.Length ?? Encoding.UTF8.GetByteCount(Text)),
        Excerpt = Excerpt,
        SourcePath = SourcePath,
        ThumbnailBase64 = ThumbnailBase64
    };
}

public sealed class AgentDraft
{
    public string Text { get; set; } = "";
    public List<AgentDraftAttachment> Files { get; } = [];
    public bool Reviewing { get; set; }
    public bool NewThreadForDiagnostic { get; set; }
    public string? PendingPrompt { get; set; }
    public string? TextBeforeDiagnostic { get; set; }
    public ILauncherRepairSession? DiagnosticRepair { get; set; }

    internal void CancelReview()
    {
        if (Reviewing) Text = TextBeforeDiagnostic ?? "";
        PendingPrompt = null;
        Reviewing = NewThreadForDiagnostic = false;
        TextBeforeDiagnostic = null;
        (DiagnosticRepair as IDisposable)?.Dispose();
        DiagnosticRepair = null;
    }

    internal void Clear()
    {
        CancelReview();
        Text = "";
        Files.Clear();
    }
}
