// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using MeloongCore;
using PCLCS;
using Entry = PCL.ModMain.HelpEntry;

namespace PCL;

internal static class LauncherHelpCatalog
{
    internal static bool IsVisible(Entry entry) =>
        ModBase.BuildType == ModBase.BuildTypes.Release ? entry.ShowInPublic : entry.ShowInSnapshot;

    internal static void Open(Entry entry)
    {
        try
        {
            if (entry.IsEvent) CustomEvent.Raise(entry.EventType, entry.EventData);
            else ModMain.FrmMain?.PageChange(new FormMain.PageStackData { Page = FormMain.PageType.HelpDetail, Additional = new object[] { entry } });
        }
        catch (Exception error) { Logger.Error(error, "处理帮助项目点击时发生意外错误"); }
    }

    internal static void Open(string location) =>
        LauncherContentActions.OpenHelp(location, entry => ModBase.RunInUi(() => Open(entry)));

    internal static IReadOnlyList<Match> Find(IEnumerable<Entry> entries, string query)
    {
        var input = entries.Where(entry => IsVisible(entry) && entry.ShowInSearch).Select(entry => new Match {
            Item = entry, Sources = new() { new(entry.Title, 1), new(entry.Desc, .5), new(entry.Search, 1.5) }
        }).ToList();
        return LegacyBaseSearch.Search<Match, Token>(input, query, 5, .08);
    }

    internal sealed class Match : ILegacyBaseSearchEntry<Token>
    {
        internal Entry Item = null!;
        public List<Token> Sources { get; set; } = new();
        public bool AbsoluteRight { get; set; }
        public double Similarity { get; set; }
    }

    internal sealed class Token(string? text, double weight) : ILegacyBaseSearchSource
    {
        public string[] Aliases { get; } = [text ?? ""];
        public double Weight { get; } = weight;
    }
}
