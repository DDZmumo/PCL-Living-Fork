// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;
using PCLLF.Wpf.Motion;

namespace PCL;

/// <summary>
/// The answer while it streams in. Characters appear at a steady typing pace that speeds up to catch up with the
/// stream, and the newest few fade in. Markdown is rendered as the text arrives. Finished blocks (everything before a
/// new top-level block that follows a blank line, outside code fences) are rendered once and kept; only the unfinished
/// tail is rendered again on each frame. In the tail, a dangling ** or ` is closed so formatting shows at once, and an
/// unfinished table stays hidden until its delimiter row arrives. On completion the whole answer is rendered once more,
/// so the result is identical to a reply opened from history.
/// </summary>
internal sealed class GlassAgentLiveText : RichTextBox, IDisposable
{
    private const int FadeLength = 6;
    private readonly FlowDocument _doc = GlassAgentMarkdown.CreateDocument();
    private readonly DispatcherTimer _timer;
    private bool _sleeping;
    private readonly List<Block> _tail = new();
    private string _target = "";
    private int _shown, _stable;
    private string? _final;
    private bool _done;

    /// <summary>Raised after each change of the rendered text, so the conversation can follow it.</summary>
    internal event Action? Rendered;

    internal bool HasText => _target.Length > 0;

    internal GlassAgentLiveText()
    {
        Document = _doc;
        GlassAgentMarkdown.Configure(this);
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(33) };
        _timer.Tick += (_, _) => Advance();
        // Typing pauses while the conversation is hidden and resumes where it stopped.
        WindowActivity.Watch(this, sleeping => {
            _sleeping = sleeping;
            if (sleeping) _timer.Stop();
            else if (!_done && (_shown < _target.Length || _final is not null)) Start();
        });
    }

    /// <summary>Paint the already delivered prefix once when a new window attaches mid-turn.</summary>
    internal void Restore(string text)
    {
        if (_done || _final is not null) return;
        Retarget(text);
        _shown = _target.Length;
        Render(fade: false);
    }

    public void Dispose()
    {
        _timer.Stop();
        _done = true;
        Rendered = null;
    }

    /// <summary>Streams towards <paramref name="text"/>. Text that no longer extends what is shown starts over.</summary>
    internal void SetTarget(string text)
    {
        if (_done || _final is not null) return;
        Retarget(text);
        Start();
    }

    /// <summary>Types the rest of <paramref name="text"/>, then renders the whole answer for its final layout.</summary>
    internal void Complete(string text)
    {
        if (_done) return;
        _final = text;
        Retarget(text);
        Start();
    }

    private void Retarget(string text)
    {
        if (!text.StartsWith(_target[.._shown], StringComparison.Ordinal))
        {
            _doc.Blocks.Clear();
            _tail.Clear();
            _shown = _stable = 0;
            Rendered?.Invoke();
        }
        _target = text;
    }

    private void Start()
    {
        if (_sleeping) return;
        if (!MotionPreferences.AllowsAnimation)
        {
            _shown = _target.Length;
            if (_final is not null) Finish();
            else Render(fade: false);
            return;
        }
        if (!_timer.IsEnabled) _timer.Start();
    }

    private void Advance()
    {
        int backlog = _target.Length - _shown;
        if (backlog <= 0)
        {
            _timer.Stop();
            if (_final is not null) Finish();
            else Render(fade: false);
            return;
        }
        // About 60 characters a second, plus a sixth of the backlog per frame so a burst is never far behind.
        _shown = Math.Min(_target.Length, _shown + Math.Max(2, (int)Math.Ceiling(backlog / 6.0)));
        if (_shown < _target.Length && char.IsLowSurrogate(_target[_shown])) _shown++;
        Render(fade: true);
    }

    private void Finish()
    {
        _timer.Stop();
        _done = true;
        string text = _final ?? _target;
        _doc.Blocks.Clear();
        _tail.Clear();
        GlassAgentMarkdown.AppendBlocks(_doc.Blocks, text);
        if (_doc.Blocks.Count == 0) _doc.Blocks.Add(new Paragraph(new Run(text)));
        _shown = _stable = text.Length;
        Rendered?.Invoke();
    }

    private void Render(bool fade)
    {
        string shown = _target[.._shown];
        RemoveTail();
        int boundary = StableBoundary(shown, _stable);
        if (boundary > _stable)
        {
            GlassAgentMarkdown.AppendBlocks(_doc.Blocks, shown[_stable..boundary]);
            _stable = boundary;
        }
        string tail = LiveTail(shown[_stable..]);
        if (tail.Length > 0)
        {
            Block? before = _doc.Blocks.LastBlock;
            GlassAgentMarkdown.AppendBlocks(_doc.Blocks, tail);
            for (Block? block = before is null ? _doc.Blocks.FirstBlock : before.NextBlock; block is not null; block = block.NextBlock)
                _tail.Add(block);
            if (fade) FadeEnd();
        }
        Rendered?.Invoke();
    }

    private void RemoveTail()
    {
        foreach (Block block in _tail) _doc.Blocks.Remove(block);
        _tail.Clear();
    }

    /// <summary>
    /// The end of the finished blocks: the start of the last line that opens a new top-level block after a blank line,
    /// outside code fences. Scanning starts at the previous boundary, which is always outside a fence.
    /// </summary>
    private static int StableBoundary(string text, int from)
    {
        int boundary = from, position = from;
        bool fence = false, blank = false;
        char fenceChar = '\0';
        while (position < text.Length)
        {
            int end = text.IndexOf('\n', position);
            string line = (end < 0 ? text[position..] : text[position..end]).TrimEnd('\r');
            if (!fence && blank && position > from && line.Length > 0 && !char.IsWhiteSpace(line[0])) boundary = position;
            if (end < 0) break;
            string trimmed = line.TrimStart();
            if (line.Length - trimmed.Length <= 3 && (trimmed.StartsWith("```", StringComparison.Ordinal) || trimmed.StartsWith("~~~", StringComparison.Ordinal)))
            {
                if (!fence) { fence = true; fenceChar = trimmed[0]; }
                else if (trimmed[0] == fenceChar) fence = false;
            }
            blank = !fence && trimmed.Length == 0;
            position = end + 1;
        }
        return boundary;
    }

    /// <summary>The unfinished tail as it should look now: no half-received table, no dangling ** or `.</summary>
    private static string LiveTail(string tail)
    {
        if (tail.Length == 0) return tail;
        string[] lines = tail.Split('\n');
        bool fence = false;
        foreach (string line in lines)
        {
            string trimmed = line.TrimStart();
            if (trimmed.StartsWith("```", StringComparison.Ordinal) || trimmed.StartsWith("~~~", StringComparison.Ordinal)) fence = !fence;
        }
        // An open code fence renders as code to the end already.
        if (fence) return tail;

        // A table shows once its header and delimiter rows are both there.
        int last = lines[^1].Trim().Length == 0 ? lines.Length - 1 : lines.Length;
        int run = last;
        while (run > 0 && lines[run - 1].TrimStart().StartsWith('|')) run--;
        if (run < last && (last - run < 2 || !IsDelimiterRow(lines[run + 1])))
        {
            int cut = 0;
            for (int index = 0; index < run; index++) cut += lines[index].Length + 1;
            return tail[..Math.Min(cut, tail.Length)].TrimEnd();
        }

        // Close inline formatting of the last paragraph; drop a marker that has no text after it yet.
        int start = tail.LastIndexOf("\n\n", StringComparison.Ordinal);
        string paragraph = start < 0 ? tail : tail[(start + 2)..];
        if (Count(paragraph, "`") % 2 == 1)
            return tail.EndsWith('`') ? tail[..^1] : tail + "`";
        if (Count(paragraph, "**") % 2 == 1)
            return tail.EndsWith("**", StringComparison.Ordinal) ? tail[..^2] : tail + "**";
        return tail;
    }

    private static bool IsDelimiterRow(string line)
    {
        string trimmed = line.Trim().Trim('|');
        if (trimmed.Length == 0) return false;
        foreach (string cell in trimmed.Split('|'))
        {
            string value = cell.Trim().Trim(':');
            if (value.Length == 0 || value.Trim('-').Length != 0) return false;
        }
        return true;
    }

    private static int Count(string text, string marker)
    {
        int count = 0;
        for (int index = text.IndexOf(marker, StringComparison.Ordinal); index >= 0;
             index = text.IndexOf(marker, index + marker.Length, StringComparison.Ordinal))
            count++;
        return count;
    }

    // The newest characters fade in: split the last plain run into single characters of rising transparency.
    private void FadeEnd()
    {
        if (LastRun(_doc.Blocks.LastBlock) is not { Text.Length: > 0 } run ||
            run.ReadLocalValue(TextElement.BackgroundProperty) != DependencyProperty.UnsetValue ||
            run.Foreground is not SolidColorBrush { Color: var color }) return;
        string text = run.Text;
        int[] starts = StringInfo.ParseCombiningCharacters(text);
        int count = Math.Min(FadeLength, starts.Length);
        run.Text = text[..starts[^count]];
        Inline anchor = run;
        for (int index = 0; index < count; index++)
        {
            int begin = starts[starts.Length - count + index];
            int end = index + 1 < count ? starts[starts.Length - count + index + 1] : text.Length;
            var brush = new SolidColorBrush(color) { Opacity = (double)(count - index) / (count + 1) };
            brush.Freeze();
            var piece = new Run(text[begin..end]) { Foreground = brush };
            run.SiblingInlines.InsertAfter(anchor, piece);
            anchor = piece;
        }
    }

    private static Run? LastRun(Block? block) => block switch
    {
        Paragraph paragraph => LastRun(paragraph.Inlines.LastInline),
        List list => LastRun(list.ListItems.LastListItem?.Blocks.LastBlock),
        Section section => LastRun(section.Blocks.LastBlock),
        _ => null
    };

    private static Run? LastRun(Inline? inline) => inline switch
    {
        Run run => run,
        Span span => LastRun(span.Inlines.LastInline),
        _ => null
    };
}
