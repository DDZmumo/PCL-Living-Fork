// SPDX-License-Identifier: MPL-2.0
using System.ComponentModel;
using System.IO.Compression;
using PCL;

namespace PCLLF.Native.Facade.Tests;

// Run with the genuine shell adapter in the isolated application-services
// child. Only visible dialogs and OS file launches are replaced.
internal static class CrashPresentationChecks
{
    internal static void Run(string root)
    {
        string temp = Directory.CreateDirectory(Path.Combine(root, "crash-output")).FullName;
        string game = Directory.CreateDirectory(Path.Combine(root, "crash-game", "versions", "test")).FullName;
        Directory.CreateDirectory(Path.Combine(game, "crash-reports"));
        string destination = Path.Combine(temp, "report.zip");
        int activations = 0, selections = 0, feedback = 0, exported = 0, dialogs = 0;
        string? opened = null, revealed = null;
        bool manual = true, cancel = true, direct = false;
        var host = new CrashAnalyzer.DesktopCrashHost {
            RequestTaskTempFolder = () => temp, TempPath = () => temp,
            ShowWindowToTop = () => activations++,
            FeedbackInfo = () => feedback++,
            OpenRestorePoint = (_, _) => throw new InvalidOperationException("No baseline was provided."),
            MessageBox = (details, title, _, second, third, viewOutput) => {
                dialogs++;
                Native.Check(details.Contains("内存"), "The shell did not receive the actual game diagnosis.");
                if (manual) {
                    Native.Check(title == "错误报告分析结果" && second == "" && third == "" && viewOutput is null,
                        "Manual analysis offered automatic game-session actions.");
                    return 1;
                }
                Native.Check(title == "Minecraft 出现错误" && second == "查看输出" && third == "导出错误报告" && viewOutput is not null,
                    "Automatic analysis lost output or export actions.");
                if (!direct) return 3;
                viewOutput!();
                return 2;
            },
            StartProcess = path => { opened = path; throw new Win32Exception(1155); },
            OpenExplorer = path => revealed = path,
            SaveReportPath = (_, name) => {
                selections++;
                Native.Check(name.EndsWith(".zip") && ModBase.RunInUi(), "The ZIP picker ran outside the desktop thread.");
                return cancel ? null! : destination;
            },
            ExportedHint = _ => exported++
        };
        var analyzer = new CrashAnalyzer(host, instance: null!);
        analyzer.Collect(game, ["java.lang.OutOfMemoryError"]);
        Native.Check(analyzer.Prepare(), "Real crash input was lost.");
        analyzer.Analyze();
        analyzer.Output(manual);
        Native.Check(selections == 0 && opened is null, "Manual analysis performed a file action.");
        manual = false;
        direct = true;
        analyzer.Output(manual);
        Native.Check(opened != null && File.Exists(opened) && opened == revealed, "The original output was not revealed after an association failure.");
        direct = false;
        revealed = null;
        analyzer.Output(manual);
        Native.Check(selections == 1 && feedback == 0 && exported == 0 && revealed is null && !File.Exists(destination),
            "Canceling the picker caused export side effects.");
        cancel = false;
        analyzer.Output(manual);
        Native.Check(selections == 2 && feedback == 1 && exported == 1 && revealed == destination &&
            dialogs == 4 && activations == 4, "The saved report did not receive exactly one completion.");
        using var archive = ZipFile.OpenRead(destination);
        Native.Check(archive.GetEntry("游戏崩溃前的输出.txt") is not null, "The desktop export skipped the selected evidence.");
    }
}
