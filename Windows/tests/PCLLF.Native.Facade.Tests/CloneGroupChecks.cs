using System.Windows;
using System.Windows.Controls;
using MeloongCore;
using Newtonsoft.Json.Linq;
using PCL;
using PCLCS;
using Card = PCL.ModMinecraft.McInstanceCardType;
using InstanceValue = PCL.ModMinecraft.McInstance;

namespace PCLLF.Native.Facade.Tests;
// The two generic arguments are closed over the real internal Main DTO types.
// No grouping algorithm, selection model or controls are reimplemented here.
internal static class CloneGroupChecks<TNode, TSet>
    where TNode : InstanceCloneGroupNodeData<TNode> where TSet : InstanceCloneGroupSetData<TNode>
{
    internal static void Run(CloneFixture f)
    {
        const string script = "Test-InstanceCloneGroups.ps1";
        void C(int line, bool value, string message) => f.Check(script, line, value, message);
        void Reject(int line, Action action, string message) => f.Reject(script, line, action, message);
        Type groups = Native.Type("PCL.InstanceCloneGroups");
        TSet Build(params string[] folders) => (TSet)Native.Call(groups, "Build", null, folders, CancellationToken.None)!;
        void All(TSet model, int count, int line)
        {
            HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
            foreach (TNode root in model.Roots)
                foreach (TNode node in (IEnumerable<TNode>)Native.Call(groups, "Flatten", null, root)!)
                    C(line, seen.Add(node.VersionFolder!), "Grouped version appears more than once.");
            C(line, seen.Count == count && model.ByPath.Count == count, "A visible version disappeared from grouping.");
        }

        string versions = f.Folder("groups/minecraft/versions");
        f.SelectMinecraft(Path.GetDirectoryName(versions)!);
        string Version(string name)
        {
            string folder = Path.Combine(versions, name);
            CloneFixture.Put(Path.Combine(folder, name + ".json"), new JObject { ["id"] = name, ["clientVersion"] = "1.20.1", ["type"] = "release", ["mainClass"] = "net.minecraft.client.main.Main", ["libraries"] = new JArray() }.ToString());
            CloneFixture.Put(Path.Combine(folder, "PCL/Setup.ini"), "VersionArgumentIndieV2:True");
            return folder;
        }

        void Origin(string clone, string source) => CloneFixture.Put(Path.Combine(clone, "PCL/CloneOrigin.json"), new JObject { ["schema"] = 1, ["sourceVersionFolder"] = source, ["sourceGameRoot"] = source, ["sourceName"] = Path.GetFileName(source), ["cloneName"] = Path.GetFileName(clone) }.ToString());
        string source = Version("source"), clone = Version("clone"), sibling = Version("sibling"), grandchild = Version("grandchild");
        Origin(clone, source);
        Origin(sibling, source);
        Origin(grandchild, clone);
        TSet model = Build(grandchild, clone, sibling, source, source.ToUpperInvariant());
        All(model, 4, 38);
        C(39, model.Roots.Count == 1 && model.Roots[0].VersionFolder == source && model.ByPath[clone].ParentFolder == source && model.ByPath[grandchild].ParentFolder == clone, "Clone-of-clone or cross-order grouping failed.");
        TSet visible = Build(clone, sibling, grandchild);
        All(visible, 3, 40);
        C(41, string.IsNullOrEmpty(visible.ByPath[clone].ParentFolder) && string.IsNullOrEmpty(visible.ByPath[sibling].ParentFolder) && visible.Roots.Count == 2, "Missing/hidden/locked source was used as a group parent.");
        string orphan = Version("orphan");
        Origin(orphan, Path.Combine(versions, "missing"));
        TSet orphanModel = Build(orphan);
        C(43, orphanModel.Roots.Count == 1 && !string.IsNullOrEmpty(orphanModel.Roots[0].DeclaredSourceFolder), "Orphan clone disappeared or lost minimal source information.");
        string bad = Version("bad");
        CloneFixture.Put(Path.Combine(bad, "PCL/CloneOrigin.json"), """{"schema":"not-an-integer","sourceVersionFolder":"C:\\outside"}""");
        string badJson = Version("bad-json");
        CloneFixture.Put(Path.Combine(badJson, "PCL/CloneOrigin.json"), "[]");
        string large = Version("large");
        CloneFixture.Put(Path.Combine(large, "PCL/CloneOrigin.json"), new string ('x', 65537));
        string external = Version("external"), outsideSource = Path.Combine(f.Root, "groups/other-minecraft/versions/source");
        CloneFixture.Put(Path.Combine(outsideSource, "keep.txt"), "keep-outside");
        Origin(external, outsideSource);
        string renamed = Version("renamed");
        Origin(renamed, source);
        JObject renamedData = JObject.Parse(File.ReadAllText(Path.Combine(renamed, "PCL/CloneOrigin.json")));
        renamedData["cloneName"] = "previous-name";
        CloneFixture.Put(Path.Combine(renamed, "PCL/CloneOrigin.json"), renamedData.ToString());
        TSet invalid = Build(bad, badJson, large, external, renamed, source);
        All(invalid, 6, 49);
        C(50, invalid.Roots.Count == 6, "Invalid relation did not fall back to a standalone version.");
        string cycleA = Version("cycle-a"), cycleB = Version("cycle-b"), cycleChild = Version("cycle-child");
        Origin(cycleA, cycleB);
        Origin(cycleB, cycleA);
        Origin(cycleChild, cycleA);
        TSet cycle = Build(cycleA, cycleB, cycleChild);
        All(cycle, 3, 52);
        C(53, cycle.Roots.Count == 3, "Cyclic source chain was grouped.");
        List<string> chain = new()
        {
            source
        };
        string previous = source;
        for (int i = 1; i <= 36; i++)
        {
            string next = Version("depth-" + i);
            Origin(next, previous);
            chain.Add(next);
            previous = next;
        }

        All(Build(chain.ToArray()), chain.Count, 54);
        string linkedClone = Version("linked-clone"), junction = Path.Combine(versions, "linked-source");
        f.Junction(junction, outsideSource);
        try
        {
            Origin(linkedClone, junction);
            TSet linked = Build(linkedClone, junction);
            All(linked, 2, 56);
            C(56, linked.Roots.Count == 2, "Reparse source was followed for grouping.");
        }
        finally
        {
            f.Unlink(junction);
        }

        C(58, File.ReadAllText(Path.Combine(outsideSource, "keep.txt")) == "keep-outside", "Relation parser modified linked data.");
        using (CancellationTokenSource cancel = new())
        {
            cancel.Cancel();
            Reject(59, () => Native.Call(groups, "Build", null, new[] { source, clone }, cancel.Token), "Canceled relation scan completed.");
        }

        ModMinecraft.McInstance Instance(string path)
        {
            ModMinecraft.McInstance instance = new(path)
            {
                Version = new McVersion("1.20.1", true),
                State = ModMinecraft.McInstance.McInstanceState.Original,
                IsLoaded = true,
                Info = "Fixture instance",
                Logo = "pack://application:,,,/images/Blocks/Grass.png"
            };
            foreach (Settings.Setting setting in Settings.Entries.Values)
                if (setting.Source == Settings.Sources.Instance)
                    setting.ValueCache[instance.PathVersion] = setting.DefaultValue!;
            Settings.Entries["VersionArgumentIndieV2"].ValueCache[instance.PathVersion] = true;
            return instance;
        }

        ModMinecraft.McInstance sourceInstance = Instance(source), cloneInstance = Instance(clone), siblingInstance = Instance(sibling), grandInstance = Instance(grandchild);
        siblingInstance.IsStar = true;
        ClonePage(f, versions, sourceInstance, cloneInstance, Instance(orphan), Instance(bad));
        var cards = new Dictionary<ModMinecraft.McInstanceCardType, List<ModMinecraft.McInstance>> {
            [ModMinecraft.McInstanceCardType.OriginalLike] = [sourceInstance, cloneInstance, siblingInstance, grandInstance]
        };
        using var chooser = new GlassInstanceSelectionPage(FileTaskShell.Install());
        var main = (Panel)Native.Get(chooser, "_groups")!;
        void Render(Dictionary<Card, List<InstanceValue>> data, bool hidden = false) {
            ModMinecraft.McInstanceList = data;
            chooser.ShowHidden = hidden;
            chooser.RenderInstances();
        }
        static IEnumerable<FrameworkElement> Elements(DependencyObject parent) {
            foreach (var child in LogicalTreeHelper.GetChildren(parent).OfType<FrameworkElement>()) {
                yield return child;
                foreach (var nested in Elements(child)) yield return nested;
            }
        }
        StackPanel? Family(string path) => Elements(main).OfType<StackPanel>().SingleOrDefault(panel => Equals(panel.Tag, path));
        int Commands(Grid item) => ((Panel)Native.Property(item.GetType(), "Actions").GetValue(item)!).Children
            .OfType<Button>().Count(b => b.ToolTip is not string hint || !hint.Contains("测试副本"));
        LauncherApplicationServices.SelectionOwner.Runtime.Instance = sourceInstance;
        Render(cards);
        var family = Family(source)!;
        C(111, family is { Children.Count: 2 }, "Missing source and clone body.");
        var sourceRow = (Grid)family.Children[0];
        var expander = Elements(family).OfType<Expander>().First();
        C(113, ReferenceEquals(sourceRow.Tag, sourceInstance) && !expander.IsExpanded &&
            !Elements(expander).Any(e => e.Tag is InstanceValue), "Expected lazy initial collapse.");
        C(115, Commands(sourceRow) == 3, "Source lost favorite/delete/settings.");
        expander.IsExpanded = true;
        C(117, Elements(expander).Count(e => e.Tag is InstanceValue) == 2, "Missing sibling or eagerly built grandchild.");
        var branch = Family(clone)!;
        C(119, branch is { Children.Count: 2 }, "Clone-of-clone family lost.");
        var row = (Grid)branch.Children[0];
        C(121, ReferenceEquals(row.Tag, cloneInstance), "Nested row points at its source.");
        C(123, Commands(row) == 3, "Nested row lost favorite/delete/settings.");
        LauncherApplicationServices.SelectionOwner.Runtime.Instance = grandInstance;
        Render(cards);
        C(125, Elements(Family(source)!).OfType<Expander>().Count(e => e.IsExpanded) == 2 &&
            Elements(main).Any(e => ReferenceEquals(e.Tag, grandInstance)), "Selected descendant did not expand its ancestors.");
        var split = new Dictionary<Card, List<InstanceValue>> {
            [Card.OriginalLike] = [sourceInstance], [Card.API] = [cloneInstance, siblingInstance, grandInstance], [Card.Star] = [siblingInstance]
        };
        Render(split);
        C(129, main.Children.Count == 2 && Family(source) != null, "Cross-category group or favorite missing.");
        Render(new() { [Card.OriginalLike] = [sourceInstance], [Card.Hidden] = [cloneInstance] }, true);
        C(132, main.Children.Count == 1 && Family(source) == null && Elements(main).Any(e => ReferenceEquals(e.Tag, cloneInstance)),
            "Hidden clone should stand alone.");
        var worker = new RedoableWorker((Action)(() => { }));
        C(135, ModMinecraft.McInstanceLock.TryAcquire(worker, sourceInstance.PathVersion), "Cannot lock source.");
        try {
            Render(split);
            C(138, Family(source) == null && main.Children.Count == 2 && Family(clone) != null, "Locked source hid its clones.");
        } finally { ModMinecraft.McInstanceLock.Release(worker, sourceInstance.PathVersion); }
        var target = PCLCS.InstanceSelectionPageController<ModMinecraft.McInstance, ModMinecraft.McInstance.McInstanceState, ModMinecraft.McInstanceCardType, InstanceCloneGroupNode, InstanceCloneGroupSet>.ResolveDeleteTarget(row, cloneInstance);
        C(146, ReferenceEquals(target, cloneInstance), "Delete target did not come from its own row Tag.");
        Reject(147, () => PCLCS.InstanceSelectionPageController<ModMinecraft.McInstance, ModMinecraft.McInstance.McInstanceState, ModMinecraft.McInstanceCardType, InstanceCloneGroupNode, InstanceCloneGroupSet>.ResolveDeleteTarget(row, sourceInstance), "Mismatched delete target was accepted.");
        var pruned = PCLCS.InstanceSelectionPageController<ModMinecraft.McInstance, ModMinecraft.McInstance.McInstanceState, ModMinecraft.McInstanceCardType, InstanceCloneGroupNode, InstanceCloneGroupSet>.WithoutDeletedInstance(cards, clone);
        var all = pruned.Values.SelectMany(value => value).ToArray();
        C(150, !all.Any(item => CloneFixture.SamePath(item.PathVersion, clone)) && new[] { source, sibling, grandchild }.All(path => all.Any(item => CloneFixture.SamePath(item.PathVersion, path))), "Deleting one clone pruned a source, sibling or descendant.");
        C(151, PCLCS.InstanceSelectionPageController<ModMinecraft.McInstance, ModMinecraft.McInstance.McInstanceState, ModMinecraft.McInstanceCardType, InstanceCloneGroupNode, InstanceCloneGroupSet>.SelectionAfterDelete(cloneInstance, clone)is null, "Deleted selected clone was retained.");
        C(152, ReferenceEquals(PCLCS.InstanceSelectionPageController<ModMinecraft.McInstance, ModMinecraft.McInstance.McInstanceState, ModMinecraft.McInstanceCardType, InstanceCloneGroupNode, InstanceCloneGroupSet>.SelectionAfterDelete(sourceInstance, clone), sourceInstance), "Deleting a clone changed an unrelated selected source.");
        TSet afterDelete = Build(source, sibling, grandchild);
        All(afterDelete, 3, 153);
        C(154, string.IsNullOrEmpty(afterDelete.ByPath[grandchild].ParentFolder), "Descendant disappeared into a deleted parent group.");
        foreach (string path in new[]
        {
            source,
            clone,
            sibling,
            grandchild
        }

        )
            C(155, File.Exists(Path.Combine(path, Path.GetFileName(path) + ".json")), "UI/deletion contract touched a version directory.");
    }

    private static void ClonePage(CloneFixture f, string versions, ModMinecraft.McInstance source,
        ModMinecraft.McInstance clone, ModMinecraft.McInstance orphan, ModMinecraft.McInstance bad)
    {
        void C(int line, bool value, string message) => f.Check("Test-InstanceCloneGroups.ps1", line, value, message);
        var previous = LauncherInstanceContext.Instance;
        try {
            LauncherInstanceContext.Instance = source;
            var page = new PageInstanceClone();
            page.Refresh();
            foreach (string part in new[] { "TextName", "BtnClone", "BtnMigrate", "LabSource", "LabOrigin",
                "LabValidation", "CardOrigin", "CheckSaves", "CheckScreenshots", "CheckServers" })
                C(72, page.FindName(part) != null, "Missing clone part " + part);
            var name = page.TextName;
            C(74, name.Text == source.Name + " - 测试" && page.LabSource.Text == "当前版本：" + source.Name &&
                page.CardOrigin.Visibility == Visibility.Collapsed && page.BtnClone.IsEnabled, "Invalid clone defaults.");
            var rules = (List<Validate>)Native.Get(page, "nameRules")!;
            C(75, rules.Count == 1 && rules[0] is ValidateFolderName rule && CloneFixture.SamePath(rule.Folder, versions), "Wrong validator folder.");
            foreach (var option in new[] { page.CheckSaves, page.CheckScreenshots, page.CheckServers })
                C(76, !option.IsThreeState && option.IsChecked == false, "Invalid copy option defaults.");
            page.CheckSaves.IsChecked = page.CheckServers.IsChecked = true;
            name.Text = source.Name;
            C(79, !page.BtnClone.IsEnabled && page.LabValidation.Visibility == Visibility.Visible &&
                page.LabValidation.Text == "同名版本已存在，请使用新的测试版本名称。", "Existing instance name accepted.");
            name.Text = "invalid:name";
            C(81, !page.BtnClone.IsEnabled && !string.IsNullOrWhiteSpace(page.LabValidation.Text), "Invalid clone name accepted.");
            var before = Directory.GetDirectories(versions).ToHashSet();
            void TryClone() => Native.Call(typeof(PageInstanceClone), "CloneVersion", page);
            TryClone();
            C(84, !InstanceClonerUi.IsBusy && before.SetEquals(Directory.GetDirectories(versions)), "Invalid clone dispatched.");
            name.Text = "ui-clone-valid";
            page.Refresh();
            C(86, page.BtnClone.IsEnabled && page.LabValidation.Visibility == Visibility.Collapsed && name.Text == "ui-clone-valid" &&
                page.CheckSaves.IsChecked == true && page.CheckServers.IsChecked == true && page.CheckScreenshots.IsChecked == false, "Lost clone edits.");
            LauncherInstanceContext.Instance = clone;
            TryClone();
            C(89, !InstanceClonerUi.IsBusy && before.SetEquals(Directory.GetDirectories(versions)), "Stale owner dispatched clone.");
            page.Refresh();
            C(91, name.Text == clone.Name + " - 测试" && page.CardOrigin.Visibility == Visibility.Visible &&
                page.LabOrigin.Text.StartsWith("来源版本：" + source.Name, StringComparison.Ordinal) && page.BtnMigrate.IsEnabled, "Missing migration origin.");
            LauncherInstanceContext.Instance = orphan;
            page.Refresh();
            C(93, page.CardOrigin.Visibility == Visibility.Collapsed, "Missing source still actionable.");
            LauncherInstanceContext.Instance = bad;
            page.Refresh();
            C(95, page.CardOrigin.Visibility == Visibility.Visible && !page.BtnMigrate.IsEnabled &&
                page.LabOrigin.Text == "副本来源记录不可用，无法自动迁移。请在资源管理器中检查版本目录。", "Bad origin was not reported.");
            LauncherInstanceContext.Instance = source;
            Native.Call(typeof(PageInstanceClone), "PageLoaded", page);
            try {
                name.Text = "ui-retained-on-changed";
                InstanceClonerUi.ManagedChanged();
                C(99, name.Text == "ui-retained-on-changed", "Changed discarded name.");
                LauncherInstanceContext.Instance = clone;
                InstanceClonerUi.ManagedChanged();
                C(101, name.Text == clone.Name + " - 测试" && page.LabSource.Text == "当前版本：" + clone.Name, "Owner change ignored.");
            } finally { Native.Call(typeof(PageInstanceClone), "PageUnloaded", page); }
            LauncherInstanceContext.Instance = source;
            InstanceClonerUi.ManagedChanged();
            C(104, page.LabSource.Text == "当前版本：" + clone.Name, "Unloaded page retained Changed subscription.");
        } finally { LauncherInstanceContext.Instance = previous; }
    }
}
