// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Rendering.Composition;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PCLCS;
using PCLLF.Desktop.Backend;
using PCLLF.Modern;

namespace PCLLF.Desktop.Tests;

internal static partial class Program
{
    private static async Task CheckProjectNotes(Window window, Workbench vm)
    {
        // Map details with no icon skip both catalog and image requests. The long
        // summary leaves room to restore a nonzero offset even without a note.
        var project = new Favorite("fixture-note", "map", "Local map",
            string.Join("\n", Enumerable.Repeat("Offline description", 30)));
        var host = window.GetVisualDescendants().OfType<WorkspaceHost>().Single();
        var width = window.Width;
        var height = window.Height;
        var motion = vm.Data.Motion;
        using var pointer = new Pointer(Pointer.GetNextFreeId(), PointerType.Mouse, true);
        Button ActionButton(string label) => host.GetVisualDescendants().OfType<Button>()
            .Single(b => b.IsEffectivelyVisible && b.Content as string == LauncherText.Get(label));
        TextBox? Editor() => host.GetVisualDescendants().OfType<TextBox>()
            .SingleOrDefault(b => b.IsEffectivelyVisible && AutomationProperties.GetName(b) == LauncherText.Get("备注内容"));
        async Task Layout()
        {
            await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
            await ElementComposition.GetElementVisual(window)!.Compositor.RequestCompositionBatchCommitAsync()
                .Rendered.WaitAsync(TimeSpan.FromSeconds(3));
        }
        async Task Click(Button button)
        {
            // Hit-test the actual window and route both edges through the control.
            // Raising Click directly would also work on a clipped or obscured button.
            var point = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;
            var hit = window.InputHitTest(point) as InputElement;
            if (hit == null || !hit.GetSelfAndVisualAncestors().Contains(button))
            {
                Snapshot(window, "windows-note-missed");
                throw new InvalidOperationException($"missed note button {button.Content} at {point}; hit {hit?.GetType().Name}");
            }
            hit!.RaiseEvent(new PointerPressedEventArgs(hit, pointer, window, point, 0,
                new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed),
                KeyModifiers.None, 1));
            Check(button.IsPressed, "note button did not receive press");
            hit.RaiseEvent(new PointerReleasedEventArgs(hit, pointer, window, point, 1,
                new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased),
                KeyModifiers.None, MouseButton.Left));
            await Layout();
        }
        void Press(TextBox field, Key key)
        {
            field.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key });
            window.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = key });
        }
        try
        {
            vm.Data.Motion = false;
            SetTestViewport(window, 980, 620);
            vm.Go(Route.Favorites);
            vm.OpenDetail(project);
            await Layout();
            var edit = ActionButton("添加备注");
            var scroll = edit.GetVisualAncestors().OfType<ScrollViewer>().First();
            scroll.Offset = new Vector(0, 32);
            await Layout();
            var origin = scroll.Offset.Y;
            Check(origin > 0 && scroll.Extent.Height - scroll.Viewport.Height > origin + 100, "scrollable note fixture");
            await Click(edit);
            var editor = Editor() ?? throw new InvalidOperationException("note editor missing");
            Check(editor.IsFocused && scroll.Offset.Y > origin + 100, "focus and reveal note");
            editor.Text = "local-ote";
            editor.CaretIndex = 6;
            Check(edit.Focus(), "move focus out of editor");
            await Layout();
            scroll.Offset = new Vector(0, origin);
            await Layout();
            await Click(edit);
            Check(ReferenceEquals(editor, Editor()) && editor.IsFocused && editor.Text == "local-ote" &&
                editor.CaretIndex == 6 && scroll.Offset.Y > origin + 100, "repeat click restores editor and caret");
            editor.RaiseEvent(new TextInputEventArgs { RoutedEvent = InputElement.TextInputEvent, Text = "n" });
            Check(editor.Text == "local-note", "insert at preserved caret");
            editor.SelectionStart = 2;
            editor.SelectionEnd = 5;
            Press(editor, Key.F5);
            await Layout();
            var refreshed = Editor() ?? throw new InvalidOperationException("F5 lost the note editor");
            Check(!editor.IsAttachedToVisualTree() && refreshed.IsFocused && refreshed.Text == "local-note" &&
                refreshed.CaretIndex == 7 && refreshed.SelectedText == "cal", "F5 preserves draft, caret and selection");
            Check(vm.TrySave() && vm.Data.NoteFor(project.Id) == "" && WorkspaceData.Load().NoteFor(project.Id) == "",
                "unrelated settings save must not persist draft");
            Snapshot(window, "windows-note-draft");

            vm.Data.Motion = true;
            scroll = refreshed.GetVisualAncestors().OfType<ScrollViewer>().First();
            var start = scroll.Offset.Y;
            var point = scroll.TranslatePoint(new Point(scroll.Viewport.Width / 2, 80), window)!.Value;
            var source = window.InputHitTest(point) as InputElement;
            Check(source != null && source.GetSelfAndVisualAncestors().Contains(scroll) &&
                !source.GetSelfAndVisualAncestors().OfType<TextBox>().Any(), "wheel above editor");
            source!.RaiseEvent(new PointerWheelEventArgs(source, pointer, window, point, 2,
                new PointerPointProperties(), KeyModifiers.None, new Vector(0, 1)));
            await Until(() => scroll.Offset.Y < start, "note wheel spring starts");
            Check(scroll.Offset.Y > start - 92 && start > origin + 100, "escape during a moving wheel spring");
            Press(refreshed, Key.Escape);
            await Layout();
            Check(vm.Page == Route.Detail && Editor() == null, "escape cancels editing before navigation");
            await Task.Delay(750); // Longer than the remaining scroll spring, including its last frame.
            Check(Math.Abs(scroll.Offset.Y - origin) < 1, $"wheel overwrote original offset {origin} with {scroll.Offset.Y}");
            await Click(ActionButton("添加备注"));
            Check(string.IsNullOrEmpty(Editor()?.Text) && Editor() != null, "escape discards draft");
            Editor()!.Text = "saved";
            await Click(ActionButton("保存"));
            Check(Editor() == null && WorkspaceData.Load().NoteFor(project.Id) == "saved", "explicit note save");
            await Click(ActionButton("编辑备注"));
            Editor()!.Text = "discard";
            await Click(ActionButton("取消"));
            vm.Redraw();
            await Layout();
            Check(Editor() == null && vm.Data.NoteFor(project.Id) == "saved", "cancel keeps original note after redraw");
            Console.WriteLine("PASS project note hit testing, caret, F5 draft, wheel/Escape restoration, save and cancel");
        }
        finally
        {
            vm.Data.Motion = false;
            vm.Home();
            window.Width = width;
            window.Height = height;
            vm.Data.Motion = motion;
            vm.Data.SetProjectNote(project.Id, null);
            vm.Save();
        }
    }
}
