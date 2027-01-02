// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Markdig;
using Markdig.Extensions.Footnotes;
using Markdig.Extensions.TaskLists;
using Md = Markdig.Syntax;
using Mi = Markdig.Syntax.Inlines;
using Mt = Markdig.Extensions.Tables;
using PCLLF.Wpf.Motion;

namespace PCL;

/// <summary>Render assistant text as a selectable document. No HTML execution or automatic media requests.</summary>
internal sealed class GlassAgentMarkdown(string source)
{
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UsePipeTables().UseGridTables().UseTaskLists().UseAutoLinks().UseEmphasisExtras().UseFootnotes().Build();
    private static FontFamily Mono => GlassControls.MonoFont;

    internal static RichTextBox Render(string source)
    {
        var doc = CreateDocument();
        AppendBlocks(doc.Blocks, source);
        if (doc.Blocks.Count == 0) doc.Blocks.Add(new Paragraph(new Run(source)));
        var box = new RichTextBox { Document = doc };
        Configure(box);
        return box;
    }

    internal static FlowDocument CreateDocument()
    {
        var doc = new FlowDocument { PagePadding = new Thickness(0), FontSize = 14, LineHeight = 22 };
        doc.SetResourceReference(FlowDocument.FontFamilyProperty, "GlassPresentationFont");
        doc.SetResourceReference(FlowDocument.ForegroundProperty, "GlassPresentationText");
        return doc;
    }

    /// <summary>A selectable, read-only host without its own chrome or scrolling.</summary>
    internal static void Configure(RichTextBox box)
    {
        box.IsReadOnly = true;
        box.IsUndoEnabled = false;
        box.IsDocumentEnabled = true;
        box.BorderThickness = new Thickness(0);
        box.Background = Brushes.Transparent;
        box.Padding = new Thickness(0);
        box.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
        box.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
    }

    /// <summary>Renders <paramref name="source"/> after the existing blocks. Malformed input appends it as plain text.</summary>
    internal static void AppendBlocks(BlockCollection target, string source)
    {
        var rendered = new Section();
        try {
            new GlassAgentMarkdown(source).Blocks(rendered.Blocks, Markdown.Parse(source, Pipeline));
        } catch (Exception ex) when (ex is not OutOfMemoryException) {
            // A malformed answer in saved history must not prevent opening the conversation.
            target.Add(new Paragraph(new Run(source)));
            return;
        }
        while (rendered.Blocks.FirstBlock is { } block) {
            rendered.Blocks.Remove(block);
            target.Add(block);
        }
    }

    internal static void Reveal(FrameworkElement element)
    {
        if (!MotionPreferences.AllowsAnimation) return;
        // WPF may paint the base value before its first animation clock tick.
        element.Opacity = 0;
        var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(170)) {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
        };
        fade.Completed += (_, _) => {
            element.Opacity = 1;
            element.BeginAnimation(UIElement.OpacityProperty, null);
        };
        element.BeginAnimation(UIElement.OpacityProperty, fade);
    }

    private string Original(Md.MarkdownObject node)
    {
        var span = node.Span;
        return span.Start >= 0 && span.End >= span.Start && span.End < source.Length
            ? source.Substring(span.Start, span.Length) : "";
    }

    private void Blocks(BlockCollection target, Md.ContainerBlock parent, bool compact = false)
    {
        foreach (var block in parent) {
            switch (block) {
                case Md.HeadingBlock heading:
                    var title = new Paragraph {
                        FontSize = heading.Level switch { 1 => 19, 2 => 17, _ => 15 },
                        FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 7, 0, 6)
                    };
                    Inlines(title.Inlines, heading.Inline);
                    target.Add(title);
                    break;
                case Md.CodeBlock code:
                    var pre = new Paragraph(new Run(code.Lines.ToString().TrimEnd('\r', '\n'))) {
                        FontFamily = Mono, FontSize = 12.5, Padding = new Thickness(12, 9, 12, 9),
                        Margin = new Thickness(0, 2, 0, 8)
                    };
                    pre.SetResourceReference(TextElement.BackgroundProperty, "GlassPresentationField");
                    target.Add(pre);
                    break;
                case Mt.Table table:
                    target.Add(RenderTable(table));
                    break;
                case Md.ListBlock list:
                    var items = new System.Windows.Documents.List {
                        MarkerStyle = list.IsOrdered ? TextMarkerStyle.Decimal : TextMarkerStyle.Disc,
                        Margin = new Thickness(0, 2, 0, compact ? 2 : 8),
                        Padding = new Thickness(list.IsOrdered ? 26 : 18, 0, 0, 0)
                    };
                    if (list.IsOrdered && int.TryParse(list.OrderedStart, out int start) && start > 0)
                        items.StartIndex = start;
                    bool tasks = list.OfType<Md.ListItemBlock>().All(item =>
                        item.FirstOrDefault() is Md.ParagraphBlock { Inline.FirstChild: TaskList });
                    if (tasks) { items.MarkerStyle = TextMarkerStyle.None; items.Padding = new Thickness(0); }
                    foreach (var item in list.OfType<Md.ListItemBlock>()) {
                        var entry = new ListItem();
                        Blocks(entry.Blocks, item, !list.IsLoose);
                        items.ListItems.Add(entry);
                    }
                    target.Add(items);
                    break;
                case Md.QuoteBlock quote:
                    var section = new Section {
                        BorderThickness = new Thickness(3, 0, 0, 0), Padding = new Thickness(12, 2, 0, 2),
                        Margin = new Thickness(0, 2, 0, 8)
                    };
                    section.SetResourceReference(Block.BorderBrushProperty, "GlassPresentationEdge");
                    Blocks(section.Blocks, quote, true);
                    target.Add(section);
                    break;
                case Md.ThematicBreakBlock:
                    var rule = new Paragraph { BorderThickness = new Thickness(0, 1, 0, 0),
                        LineHeight = 1, FontSize = 1, Margin = new Thickness(0, 5, 0, 10) };
                    rule.SetResourceReference(Block.BorderBrushProperty, "GlassPresentationEdge");
                    target.Add(rule);
                    break;
                case Md.LinkReferenceDefinitionGroup:
                    break;
                case Footnote note:
                    var foot = new Section { FontSize = 12.5, Margin = new Thickness(0, 4, 0, 0) };
                    Blocks(foot.Blocks, note, true);
                    if (foot.Blocks.FirstBlock is Paragraph { Inlines.FirstInline: { } first } paragraph)
                        paragraph.Inlines.InsertBefore(first, new Run($"[{note.Order}] "));
                    target.Add(foot);
                    break;
                case Md.ContainerBlock nested:
                    Blocks(target, nested, compact);
                    break;
                case Md.LeafBlock { Inline: { } content }:
                    var p = new Paragraph { Margin = new Thickness(0, 0, 0, compact ? 0 : 8) };
                    Inlines(p.Inlines, content);
                    target.Add(p);
                    break;
                default:
                    target.Add(new Paragraph(new Run(Original(block))));
                    break;
            }
        }
    }

    private Table RenderTable(Mt.Table table)
    {
        var grid = new Table { CellSpacing = 0, Margin = new Thickness(0, 3, 0, 10), FontSize = 13.5, LineHeight = 20 };
        var rows = new TableRowGroup();
        grid.RowGroups.Add(rows);
        foreach (var row in table.OfType<Mt.TableRow>()) {
            var line = new TableRow();
            if (row.IsHeader) {
                line.FontWeight = FontWeights.SemiBold;
                line.SetResourceReference(TextElement.BackgroundProperty, "GlassPresentationSelected");
            }
            int column = 0;
            foreach (var cell in row.OfType<Mt.TableCell>()) {
                int index = cell.ColumnIndex < 0 ? column : cell.ColumnIndex;
                var alignment = index < table.ColumnDefinitions.Count ? table.ColumnDefinitions[index].Alignment : null;
                var box = new TableCell {
                    ColumnSpan = Math.Max(1, cell.ColumnSpan), RowSpan = Math.Max(1, cell.RowSpan),
                    BorderThickness = new Thickness(column == 0 ? 1 : 0, rows.Rows.Count == 0 ? 1 : 0, 1, 1),
                    Padding = new Thickness(8, 5, 8, 5),
                    TextAlignment = alignment switch {
                        Mt.TableColumnAlign.Center => TextAlignment.Center,
                        Mt.TableColumnAlign.Right => TextAlignment.Right,
                        _ => TextAlignment.Left
                    }
                };
                box.SetResourceReference(TableCell.BorderBrushProperty, "GlassPresentationEdge");
                Blocks(box.Blocks, cell, true);
                if (box.Blocks.Count == 0) box.Blocks.Add(new Paragraph { Margin = new Thickness(0) });
                line.Cells.Add(box);
                column += box.ColumnSpan;
            }
            rows.Rows.Add(line);
        }
        return grid;
    }

    private void Inlines(InlineCollection target, Mi.ContainerInline? container, bool inLink = false)
    {
        for (var cur = container?.FirstChild; cur != null; cur = cur.NextSibling) {
            switch (cur) {
                case Mi.LiteralInline literal:
                    target.Add(new Run(literal.Content.ToString()));
                    break;
                case Mi.CodeInline code:
                    var run = new Run(code.Content) { FontFamily = Mono, FontSize = 12.5 };
                    run.SetResourceReference(TextElement.BackgroundProperty, "GlassPresentationSelected");
                    target.Add(run);
                    break;
                case Mi.EmphasisInline emphasis:
                    var span = new Span();
                    switch (emphasis.DelimiterChar) {
                        case '~' when emphasis.DelimiterCount == 2: span.TextDecorations = TextDecorations.Strikethrough; break;
                        case '~': span.BaselineAlignment = BaselineAlignment.Subscript; break;
                        case '^': span.BaselineAlignment = BaselineAlignment.Superscript; break;
                        case '+': span.TextDecorations = TextDecorations.Underline; break;
                        case '=': span.SetResourceReference(TextElement.BackgroundProperty, "GlassPresentationSelected"); break;
                        default:
                            if (emphasis.DelimiterCount >= 2) span.FontWeight = FontWeights.Bold;
                            if (emphasis.DelimiterCount % 2 != 0) span.FontStyle = FontStyles.Italic;
                            break;
                    }
                    Inlines(span.Inlines, emphasis, inLink);
                    target.Add(span);
                    break;
                case Mi.LineBreakInline line:
                    target.Add(line.IsHard ? new LineBreak() : new Run(" "));
                    break;
                case Mi.HtmlInline html when html.Tag.Replace(" ", "").ToLowerInvariant() is "<br>" or "<br/>":
                    target.Add(new LineBreak());
                    break;
                case Mi.HtmlEntityInline entity:
                    target.Add(new Run(entity.Transcoded.ToString()));
                    break;
                case TaskList task:
                    target.Add(new Run(task.Checked ? "☑ " : "☐ ") { FontFamily = new FontFamily("Segoe UI Symbol") });
                    break;
                case Mi.LinkInline link:
                    var label = Link(inLink ? null : link.Url);
                    if (link.IsImage) label.Inlines.Add(new Run("图片 · "));
                    if (link.FirstChild is null) label.Inlines.Add(new Run(link.Url ?? ""));
                    else Inlines(label.Inlines, link, true);
                    target.Add(label);
                    break;
                case Mi.AutolinkInline auto:
                    var url = Link(inLink || auto.IsEmail ? null : auto.Url);
                    url.Inlines.Add(new Run(auto.Url));
                    target.Add(url);
                    break;
                case FootnoteLink reference:
                    if (!reference.IsBackLink) target.Add(new Run($"[{reference.Footnote.Order}]") {
                        BaselineAlignment = BaselineAlignment.Superscript, FontSize = 11
                    });
                    break;
                case Mi.ContainerInline nested:
                    Inlines(target, nested, inLink);
                    break;
                default:
                    target.Add(new Run(Original(cur)));
                    break;
            }
        }
    }

    private static Span Link(string? address)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") ||
            uri.Host.Length == 0 || uri.UserInfo.Length > 0) return new Span();
        var link = new Hyperlink { NavigateUri = uri, ToolTip = uri.AbsoluteUri };
        link.SetResourceReference(TextElement.ForegroundProperty, "GlassPresentationText");
        link.RequestNavigate += (_, e) => { e.Handled = true; ModBase.OpenWebsite(uri.AbsoluteUri); };
        return link;
    }
}
