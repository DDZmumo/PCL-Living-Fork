using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json.Linq;
using PCLCS;
using PCLCS.Applications;

// Production schema/engine/crypto through controlled storage-boundary fixtures.
// No real Registry paths, launcher startup, login requests or user data are used.
// Windows release/audit scripts separately verify actual old-name adapters and IO.
internal static class LegacySettingsTests {
    internal static IEnumerable<(string Name, Action Run)> Cases() {
        yield return ("launcher language is shared, previews without switching and falls back safely", Language);
        yield return ("a verified shell preference survives cold reads without requesting another switch", ShellStylePersistenceTests.Commit);
        yield return ("failed shell preference writes and readback restore the exact original value and kind", ShellStylePersistenceTests.Failures);
        yield return ("session settings share committed values and invalidate local caches without crossing shell or account types", SessionSettings);
        yield return ("settings schema keeps all LF keys and old default types", Definitions);
        yield return ("shared visual profiles migrate the old switch, clamp invalid values and reset across restarts", ProfileSettings);
        yield return ("visibility preferences are shared, persisted and refresh navigation", VisibilityPreferences);
        yield return ("hidden routes fall back in menu order and empty sections leave navigation", VisibilityRoutes);
        yield return ("settings DES retains independently computed LF wire-format vectors", DesWireFormat);
        yield return ("settings saves before callbacks and caches only ordinary values", CacheAndCallbackOrder);
        yield return ("unreadable account settings warn once per failure and recover external writes", DecryptionWarning);
        yield return ("settings instance scopes remain exact path keys", InstanceScopes);
        yield return ("settings account writes preserve snapshots after deletion failure", AccountRollback);
        yield return ("settings account rollback preserves unexpanded registry data on both sides", AccountRawRollback);
        yield return ("settings account cancellation precedes all persistence", AccountCancellation);
        yield return ("settings account marker is last and marker failure restores every original kind", MarkerRollback);
        yield return ("settings migration retains corrupt groups and merges only validated accounts", MigrationGroups);
        yield return ("settings Microsoft upgrade preserves explicit V2 logout and corrupt originals", LegacyMicrosoftUpgrade);
        yield return ("settings preferences respect explicit empty PCL values and rollback", PreferenceRollback);
    }
    private static void SessionSettings() {
        var session = new LauncherSession();
        var first = new Fixture(session: session);
        var second = new Fixture(session: session, storage: first);
        var isolated = new Fixture(session: new LauncherSession());
        int firstChanged = 0, secondChanged = 0;
        first.Entries["WindowWidth"].OnChanged = _ => {
            Equal(1060, second.Engine.Get("WindowWidth"));
            ++firstChanged;
        };
        second.Entries["WindowWidth"].OnChanged = _ => ++secondChanged;
        Equal(1005, second.Engine.Get("WindowWidth"));
        first.Engine.Set("WindowWidth", 1060);
        second.Engine.Set("WindowWidth", 1060);
        Equal(1, firstChanged);
        Equal(0, secondChanged);
        Equal(1L, session.Settings.Generation);
        Equal(1005, isolated.Engine.Get("WindowWidth"));
        second.Engine.Reset("WindowWidth");
        Equal(1005, first.Engine.Get("WindowWidth"));
        Equal(1, secondChanged);
        Equal(2L, session.Settings.Generation);
        var originalSaver = first.Entries["WindowWidth"].Saver;
        first.Entries["WindowWidth"].Saver = (_, _) => throw new IOException("synthetic refusal");
        first.Engine.Set("WindowWidth", 1700);
        Equal(1005, second.Engine.Get("WindowWidth"));
        Throws<IOException>(() => first.Engine.SetQuietly("WindowWidth", 1710));
        Equal(1005, second.Engine.Get("WindowWidth"));
        Equal(2L, session.Settings.Generation);
        Equal(1, firstChanged);
        first.Entries["WindowWidth"].Saver = originalSaver;
        var primary = new Instance("游戏 目录/versions/同名/");
        var other = new Instance("其他/versions/同名/");
        first.Engine.Set("VersionWorldBackupRetention", 9, primary);
        Equal(9, second.Engine.Get("VersionWorldBackupRetention", new Instance(primary.Path)));
        Equal(5, second.Engine.Get("VersionWorldBackupRetention", other));
        second.Engine.Reset("VersionWorldBackupRetention", primary);
        Equal(5, first.Engine.Get("VersionWorldBackupRetention", primary));
        var scoped = ShellScopedSettings.WorkbenchKey("UiPanelOpacity");
        first.Engine.SetQuietly(scoped, 710);
        Equal(710, second.Engine.Get(scoped));
        Equal(850, second.Engine.Get("UiPanelOpacity"));
        Equal(false, ReferenceEquals(first.Entries["LoginType"].ValueCache, second.Entries["LoginType"].ValueCache));
        Equal(false, ReferenceEquals(first.Entries["LfSkinSites"].ValueCache, second.Entries["LfSkinSites"].ValueCache));
        Equal("", second.Engine.Get("LfSkinSites"));
        first.Engine.WriteAccountValues(new Dictionary<string, object?> { ["LfSkinSites"] = "[{}]" });
        Equal("[{}]", second.Engine.Get("LfSkinSites"));
        long committed = session.Settings.Generation;
        first.Pcl.FailAfterSetOnce = LegacySettingsEngine<Instance, Entry, Plan>.RegistryValueName(first.Entries["LfSkinSites"]);
        Throws<InvalidOperationException>(() => first.Engine.WriteAccountValues(new Dictionary<string, object?> { ["LfSkinSites"] = "[]" }));
        Equal(committed, session.Settings.Generation);
        Equal("[{}]", second.Engine.Get("LfSkinSites"));
        Equal(false, JsonConvert.SerializeObject(session.Settings).Contains("[{}]", StringComparison.Ordinal));
    }

    private static void ProfileSettings() {
        int changes = 0;
        var f = new Fixture(onChanged: new Dictionary<string, Action<object>> { [VisualProfiles.Key] = _ => changes++ });
        var entry = f.Entries[VisualProfiles.Key];
        int Reload() { entry.ValueCache.Clear(); return (int)f.Engine.Get(VisualProfiles.Key)!; }
        Equal(false, ShellScopedSettings.IsScoped(VisualProfiles.Key));
        Equal((int)VisualProfile.Balanced, entry.DefaultValue);
        Equal(1, Reload());
        Equal(0, f.Ini.Count);
        f.Ini[("Setup", VisualProfiles.LegacyKey)] = "True";
        Equal(2, Reload());
        Equal(true, f.Engine.Get(VisualProfiles.LegacyKey));
        Equal(false, f.Ini.ContainsKey(("Setup", VisualProfiles.Key)));
        f.Engine.Set(VisualProfiles.Key, 0);
        Equal(0, Reload());
        Equal(false, f.Engine.Get(VisualProfiles.LegacyKey));
        f.Engine.Set(VisualProfiles.LegacyKey, false);
        Equal(0, Reload());
        f.Engine.Set(VisualProfiles.LegacyKey, true);
        Equal(2, Reload());
        f.Engine.Reset(VisualProfiles.Key);
        Equal(1, Reload());
        Equal(3, changes);
        foreach (string unsupported in new[] { "-1", "33", "invalid" }) {
            f.Ini[("Setup", VisualProfiles.Key)] = unsupported;
            Equal(1, Reload());
        }
        Equal(60, VisualProfiles.VideoRate(VisualProfile.Quality, true, false, false));
        Equal(30, VisualProfiles.VideoRate(VisualProfile.Balanced, true, false, false));
        foreach (var mode in new[] { VisualProfile.Quality, VisualProfile.Balanced }) {
            Equal(12, VisualProfiles.VideoRate(mode, false, false, false));
            Equal(15, VisualProfiles.VideoRate(mode, true, true, false));
            Equal(20, VisualProfiles.VideoRate(mode, true, false, true));
        }
        Equal(0, VisualProfiles.VideoRate(VisualProfile.Performance, true, false, false));
        Equal(0, VisualProfiles.SpectrumRate(VisualProfile.Performance, false));
        Equal(30, VisualProfiles.SpectrumRate(VisualProfile.Balanced, false));
        Equal(60, VisualProfiles.SpectrumRate(VisualProfile.Quality, false));
        Equal(30, VisualProfiles.SpectrumRate(VisualProfile.Quality, true));
    }

    private static void Language() {
        var fixture = new Fixture();
        var culture = CultureInfo.CurrentCulture;
        try {
            Equal(LegacySettingSource.Registry, fixture.Entries[LauncherText.Setting].Source);
            LauncherText.Initialize("unsupported");
            Equal("设置", LauncherText.Get("设置"));
            Equal("无法启动 测试：版本 {0}", LauncherText.Format("无法启动 {0}：{1}", "测试", "版本 {0}"));
            LauncherText.Select(LauncherText.English);
            Equal("设置", LauncherText.Get("设置"));
            Equal("Settings", LauncherText.Get("设置", LauncherText.Selected));
            Equal(LauncherText.Chinese, fixture.Engine.Get(LauncherText.Setting));
            fixture.Pcl.FailAfterSetOnce = LauncherText.Setting;
            Throws<InvalidOperationException>(() => fixture.Engine.SaveLanguage(LauncherText.English));
            Equal(LauncherText.Chinese, fixture.Engine.Get(LauncherText.Setting));
            Throws<ArgumentOutOfRangeException>(() => fixture.Engine.SaveLanguage("not-a-locale"));
            fixture.Engine.SaveLanguage(LauncherText.Selected);
            fixture.Entries[LauncherText.Setting].ValueCache.Clear();
            LauncherText.Initialize(fixture.Engine.Get(LauncherText.Setting) as string);
            Equal("Language", LauncherText.Get("语言"));
            Equal("Play", LauncherText.Get("启动游戏"));
            Equal("Welcome to PCL-LF!", LauncherText.Get("欢迎使用 PCL-LF！"));
            Equal("Showing 2 of 9 versions", LauncherText.Format("共 {0} 个版本，显示 {1} 个", 9, 2));
            Equal(@"Could not launch 测试 {0}. D:\实例\{name}", LauncherText.Format("无法启动 {0}：{1}", "测试 {0}", @"D:\实例\{name}"));
            Equal("Sign-in failed. HTTP 401 {0}", LauncherText.Format("登录失败：{0}", "HTTP 401 {0}"));
            Equal("Minecraft error", LauncherText.DialogLabel("Minecraft 出现错误"));
            Equal("实例名称 {1}", LauncherText.DialogLabel("实例名称 {1}"));
            Equal("Untranslated 123", LauncherText.Format("Untranslated {0}", 123));
            Equal("No translation 123", LauncherText.Get("No translation 123"));
            Equal(culture, CultureInfo.CurrentCulture);
        } finally {
            LauncherText.Initialize(LauncherText.Chinese);
        }
    }

    private static void Definitions() {
        var fixture = new Fixture();
        // Notes use a version dismissal. Project favorites own their global JSON store;
        // the obsolete per-file favorite key is deliberately absent from active settings.
        // Base entries and the workbench's own copies of the personalisation settings.
        Equal(272 + ShellScopedSettings.Keys.Count, fixture.Entries.Count);
        foreach (var (key, source) in new[] { ("LaunchAdvanceDisableKeybindPatch", LegacySettingSource.Normal),
            ("VersionAdvanceDisableKeybindPatch", LegacySettingSource.Instance) }) {
            Equal(source, fixture.Entries[key].Source);
            Equal(false, fixture.Entries[key].DefaultValue);
            Equal(false, ShellScopedSettings.IsScoped(key));
        }
        Equal(false, fixture.Entries["UiHiddenOtherLinks"].DefaultValue);
        Equal(LegacySettingSource.Instance, fixture.Entries["VersionLoginMethod"].Source);
        Equal("", fixture.Entries["VersionLoginMethod"].DefaultValue);
        Equal(typeof(string), fixture.Entries["VersionLoginMethod"].Type);
        Equal(false, ShellScopedSettings.IsScoped("VersionLoginMethod"));
        Equal(false, fixture.Entries["UiMusicRepeatOne"].DefaultValue);
        Equal(false, fixture.Entries["UiSkipWindowAnimations"].DefaultValue);
        Equal(false, ShellScopedSettings.IsScoped("UiSkipWindowAnimations"));
        Equal(false, fixture.Entries.ContainsKey("UiLauncherLogo"));
        Equal(false, fixture.Entries.ContainsKey("GlassUiLauncherLogo"));
        Equal(false, fixture.Entries["UiHiddenFunctionHidden"].DefaultValue);
        Equal(false, fixture.Entries["LaunchShowLog"].DefaultValue);
        Equal(false, fixture.Entries["LaunchFastPrepare"].DefaultValue);
        Equal(false, fixture.Entries.ContainsKey("LaunchGameSleep"));
        Equal(false, fixture.Entries["LaunchTiming"].DefaultValue);
        Equal(false, fixture.Entries["LaunchLogWrap"].DefaultValue);
        Equal(true, fixture.Entries["LaunchLogAutoScroll"].DefaultValue);
        foreach (string key in ShellScopedSettings.Keys) {
            Equal(fixture.Entries[key].DefaultValue, fixture.Entries[ShellScopedSettings.WorkbenchKey(key)].DefaultValue);
            Equal(fixture.Entries[key].Source, fixture.Entries[ShellScopedSettings.WorkbenchKey(key)].Source);
        }
        Equal("wallpaper", fixture.Entries["UiMusicVisualizerColor"].DefaultValue);
        Equal(false, fixture.Entries["UiPreviewForceCpu"].DefaultValue);
        Equal(0, fixture.Entries["UiEffectsBackend"].DefaultValue);
        Equal(LegacySettingSource.Normal, fixture.Entries["UiEffectsBackend"].Source);
        Equal(false, ShellScopedSettings.IsScoped("UiEffectsBackend"));
        Equal(LegacySettingSource.Normal, fixture.Entries["UiPreviewForceCpu"].Source);
        Equal(false, ShellScopedSettings.IsScoped("UiPreviewForceCpu"));
        Equal(false, fixture.Entries["UiPerformanceMode"].DefaultValue);
        Equal(LegacySettingSource.Normal, fixture.Entries["UiPerformanceMode"].Source);
        Equal(15, fixture.Entries["ToolDownloadResourcePageSize"].DefaultValue);
        Equal(30, fixture.Entries["ToolLocalModPageSize"].DefaultValue);
        Equal(true, fixture.Entries["ToolLauncherUpdateAutoCheck"].DefaultValue);
        Equal(1, fixture.Entries["UiShellStyle"].DefaultValue);
        Equal(LauncherText.Chinese, fixture.Entries[LauncherText.Setting].DefaultValue);
        Equal(true, LfRegistryStorage.IsOwned(LauncherText.Setting));
        Equal(false, ShellScopedSettings.IsScoped(LauncherText.Setting));
        Equal(true, fixture.Entries["UiShowModUpdateBanner"].DefaultValue);
        Equal("", fixture.Entries["UiGlassWallpaperPath"].DefaultValue);
        Equal("", fixture.Entries["UiGlassSidebarCustomColors"].DefaultValue);
        Equal(LegacySettingSource.Registry, fixture.Entries["UiGlassSidebarCustomColors"].Source);
        Equal(true, fixture.Entries["UiMusicVisualizerEnabled"].DefaultValue);
        Equal(typeof(bool), fixture.Entries["UiMusicVisualizerEnabled"].Type);
        Equal(LegacySettingSource.Normal, fixture.Entries["UiMusicVisualizerEnabled"].Source);
        Equal(0, fixture.Entries["UiMusicVisualizerStyle"].DefaultValue);
        Equal(typeof(int), fixture.Entries["UiMusicVisualizerStyle"].Type);
        Equal(LegacySettingSource.Normal, fixture.Entries["UiMusicVisualizerStyle"].Source);
        foreach (string key in new[] { "CacheAuthCredentialServer", "LfSkinSites", "LfSkinSiteSelection" }) {
            Equal("", fixture.Entries[key].DefaultValue);
            Equal(typeof(string), fixture.Entries[key].Type);
            Equal(LegacySettingSource.Registry, fixture.Entries[key].Source);
            Equal(true, fixture.Entries[key].Encrypted);
        }
        Equal(0, fixture.Entries["LfSkinSiteActive"].DefaultValue);
        Equal(typeof(int), fixture.Entries["LfSkinSiteActive"].Type);
        Equal(LegacySettingSource.Registry, fixture.Entries["LfSkinSiteActive"].Source);
        Equal(false, fixture.Entries["LfSkinSiteActive"].Encrypted);
        Equal(true, fixture.Entries["LaunchEnvironmentHistoryAutoEnabled"].DefaultValue);
        Equal(true, fixture.Entries["VersionEnvironmentHistoryAutoEnabled"].DefaultValue);
        Equal(false, fixture.Entries["LaunchWorldBackupKeepAll"].DefaultValue);
        Equal(false, fixture.Entries["VersionWorldBackupKeepAll"].DefaultValue);
        Equal(5, fixture.Entries["LaunchWorldBackupRetention"].DefaultValue);
        Equal(false, fixture.Entries["LaunchEnvironmentHistoryAutoCleanup"].DefaultValue);
        Equal(10, fixture.Entries["LaunchEnvironmentHistoryRetention"].DefaultValue);
        foreach (string key in new[] { "VersionWorldBackupMode", "VersionEnvironmentHistoryMode" }) {
            Equal(-1, fixture.Entries[key].DefaultValue);
            Equal(typeof(int), fixture.Entries[key].Type);
            Equal(LegacySettingSource.Instance, fixture.Entries[key].Source);
        }
        foreach (string key in new[] { "LaunchWorldBackupAutoEnabled", "ToolDownloadModCompatibility", "ToolDownloadModDependencies" }) {
            Equal(true, fixture.Entries[key].DefaultValue);
            Equal(typeof(bool), fixture.Entries[key].Type);
            Equal(LegacySettingSource.Normal, fixture.Entries[key].Source);
        }
        var skipDependencyConfirmation = fixture.Entries["ToolDownloadModDependenciesSkipConfirmation"];
        Equal(false, skipDependencyConfirmation.DefaultValue);
        Equal(typeof(bool), skipDependencyConfirmation.Type);
        Equal(LegacySettingSource.Normal, skipDependencyConfirmation.Source);
        Equal(false, fixture.Entries["UiLaunchMoreSettings"].DefaultValue);
        Equal(typeof(bool), fixture.Entries["UiLaunchMoreSettings"].Type);
        Equal("[]", fixture.Entries["LaunchPersonalOptionsExcluded"].DefaultValue);
        Equal(typeof(string), fixture.Entries["LaunchPersonalOptionsExcluded"].Type);
        Equal(true, fixture.Entries["LaunchPersonalOptionsCapture"].DefaultValue);
        Equal(typeof(bool), fixture.Entries["LaunchPersonalOptionsCapture"].Type);
        Equal("", fixture.Entries[LegacyUpdateLogPrompt.Key].DefaultValue);
        Equal(typeof(string), fixture.Entries[LegacyUpdateLogPrompt.Key].Type);
        Equal(LegacySettingSource.Normal, fixture.Entries[LegacyUpdateLogPrompt.Key].Source);
        Equal(false, fixture.Entries.ContainsKey("SystemUpdateLogPrompt"));
        Equal(false, fixture.Entries.ContainsKey("UiModFavorite"));
        Equal(false, fixture.Entries["UiHiddenPageFavorites"].DefaultValue);
        Equal(typeof(bool), fixture.Entries["UiHiddenPageFavorites"].Type);
        Equal(LegacySettingSource.Normal, fixture.Entries["UiHiddenPageFavorites"].Source);
        foreach (string key in new[] { "ToolLauncherUpdateSource", "ToolLauncherUpdateChannel" }) {
            Equal(0, fixture.Entries[key].DefaultValue);
            Equal(typeof(int), fixture.Entries[key].Type);
            Equal(LegacySettingSource.Normal, fixture.Entries[key].Source);
        }
        Equal(1, fixture.Entries["UiLauncherColorMode"].DefaultValue);
        Equal(typeof(int), fixture.Entries["UiLauncherColorMode"].Type);
        Equal(LegacySettingSource.Normal, fixture.Entries["UiLauncherColorMode"].Source);
        Equal(850, fixture.Entries["UiPanelOpacity"].DefaultValue);
        Equal(typeof(int), fixture.Entries["UiPanelOpacity"].Type);
        Equal(LegacySettingSource.Normal, fixture.Entries["UiPanelOpacity"].Source);
        Equal(typeof(LoginKind), fixture.Entries["LoginType"].Type);
        Equal(typeof(long), fixture.Entries["CacheMsV2Expires"].Type);
        Equal(LegacySettingSource.Instance, fixture.Entries["VersionWorldBackupRetention"].Source);
        Equal(LfRegistryStorage.Folder, fixture.Engine.RegistryFolderFor(fixture.Entries["LoginMsJson"]));
        Equal("PCL", fixture.Engine.RegistryFolderFor(fixture.Entries["LaunchFolders"]));
        Equal(LfRegistryStorage.Folder, fixture.Engine.RegistryFolderFor(fixture.Entries["ToolLauncherUpdateIgnoredTag"]));
        Equal("LivingPCL", fixture.Engine.RegistryFolderFor(fixture.Entries["UiLauncherThemeHide"]));
        Equal(LegacySettingSource.Normal, fixture.Entries["WindowWidth"].Source);
        Equal(225, fixture.Entries["UiLauncherHue"].DefaultValue);
        Equal(748, fixture.Entries["UiBackgroundOpacity"].DefaultValue);
        Equal(true, fixture.Entries["LoginMsJson"].Encrypted);
        Equal(false, fixture.Entries["CacheMsV2Migrated"].Encrypted);
    }
    private static void VisibilityPreferences() {
        int refreshes = 0, emailChanges = 0;
        var fixture = new Fixture(onChanged: new Dictionary<string, Action<object>> {
            ["UiHiddenPageLink"] = _ => refreshes++,
            ["UiLauncherEmail"] = _ => emailChanges++
        });
        var active = LauncherVisibility.Main.Concat(LauncherVisibility.Setup)
            .Concat(LauncherVisibility.More).Concat(LauncherVisibility.Features).ToArray();
        Sequence(new[] { "UiHiddenPageDownload", "UiHiddenPageFavorites", "UiHiddenPageLink", "UiHiddenPageSetup", "UiHiddenPageOther" },
            LauncherVisibility.Main.Select(item => item.Key));
        Sequence(new[] { "UiLauncherEmail", "UiHiddenFunctionSelect", "UiHiddenFunctionInstanceModify", "UiHiddenFunctionModUpdate", "UiHiddenFunctionHidden" },
            LauncherVisibility.Features.Select(item => item.Key));
        foreach (var option in active) {
            var entry = fixture.Entries[option.Key];
            Equal(typeof(bool), entry.Type);
            Equal(false, entry.DefaultValue);
            Equal(LegacySettingSource.Normal, entry.Source);
            Equal(false, ShellScopedSettings.IsScoped(option.Key));
            Equal(false, fixture.Engine.Get(option.Key));
            fixture.Engine.Set(option.Key, true);
            entry.ValueCache.Clear();
            Equal(true, fixture.Engine.Get(option.Key));
        }
        Equal(active.Length - 1, refreshes);
        Equal(1, emailChanges);
        Equal(0, fixture.Pcl.Writes.Count);
        foreach (string key in new[] { "UiHiddenSetupLink", "UiHiddenOtherFeedback", "UiHiddenOtherVote" }) {
            Equal(true, fixture.Entries.ContainsKey(key));
            Equal(false, active.Any(option => option.Key == key));
        }
        bool Read(string key) => (bool)fixture.Engine.Get(key)!;
        foreach (var page in LauncherVisibility.Main) {
            Equal(true, LauncherVisibility.PageHidden(page.Key, Read));
            Equal(true, LauncherVisibility.PageHidden(page.Key, Read, classic: true));
            // Temporarily bypassing hidden preferences must not mutate the saved values.
            Equal(false, LauncherVisibility.PageHidden(page.Key, _ => false));
            Equal(true, Read(page.Key));
        }
    }

    private static void VisibilityRoutes() {
        // PageSubType numbers differ from display order. Classic projection management opens
        // an instance picker and must never be selected as a navigation fallback.
        Sequence(new[] {
            ("UiHiddenSetupLaunch", 0), ("UiHiddenSetupJava", 6), ("UiHiddenSetupPersonal", 5),
            ("UiHiddenSetupDownload", 7), ("UiHiddenSetupBackup", 8), ("UiHiddenSetupUi", 2),
            ("UiHiddenSetupSystem", 3), ("UiHiddenSetupLanguage", 10), ("UiHiddenSetupExperiments", 9),
            ("UiHiddenSetupUpdate", 4)
        }, LauncherVisibility.Setup.Select(item => (item.Key, item.Route)));
        Sequence(new[] {
            ("UiHiddenOtherAgent", 5), ("UiHiddenOtherSchematics", 3), ("UiHiddenOtherWorldExplorer", 6),
            ("UiHiddenOtherTest", 2), ("UiHiddenOtherHelp", 0), ("UiHiddenOtherLogs", 4),
            ("UiHiddenOtherLinks", 7), ("UiHiddenOtherAbout", 1)
        }, LauncherVisibility.More.Select(item => (item.Key, item.Route)));
        foreach (var (items, parent) in new[] {
            (LauncherVisibility.Setup, "UiHiddenPageSetup"), (LauncherVisibility.More, "UiHiddenPageOther")
        }) {
            foreach (bool classic in new[] { false, true }) {
                var hidden = new HashSet<string>(StringComparer.Ordinal) { parent };
                Equal(true, LauncherVisibility.PageHidden(parent, hidden.Contains, classic));
                hidden.Clear();
                foreach (var option in items) {
                    if (classic && option.Key == "UiHiddenOtherSchematics") continue;
                    Equal(false, LauncherVisibility.PageHidden(parent, hidden.Contains, classic));
                    Equal(option.Route, LauncherVisibility.FirstVisible(items, hidden.Contains, classic));
                    Equal(false, LauncherVisibility.Hidden(items, option.Route, hidden.Contains));
                    hidden.Add(option.Key);
                    Equal(true, LauncherVisibility.Hidden(items, option.Route, hidden.Contains));
                }
                Equal(-1, LauncherVisibility.FirstVisible(items, hidden.Contains, classic));
                Equal(true, LauncherVisibility.PageHidden(parent, hidden.Contains, classic));
                Equal(false, LauncherVisibility.PageHidden("UiHiddenPageDownload", hidden.Contains, classic));
                Equal(false, LauncherVisibility.Hidden(items, int.MaxValue, _ => true));
                hidden.Remove(items[0].Key);
                Equal(false, LauncherVisibility.PageHidden(parent, hidden.Contains, classic));
                Equal(items[0].Route, LauncherVisibility.FirstVisible(items, hidden.Contains, classic));
            }
        }
    }

    private static void DesWireFormat() {
        // Independent OpenSSL 3 DES-CBC/PKCS7 output, using the literal LF IV
        // UTF8("95168702") and old key bytes. These are fixed input/output
        // fixtures, not encryption generated by the production method under test.
        // null key: ASCII "@;$ Abv2". Empty key: stable hash 12218072394304329258 -> "12218072".
        // "PCLsynthetic-device": stable hash 11822917189041074307 -> "11822917".
        (string Plain, string? Key, string Cipher)[] vectors = [
            ("", null, "Z2rkugz11VI="),
            ("synthetic-user", null, "easpyrFDg8NjmwbSatOV+g=="),
            ("synthetic-user", "", "yVKVR2ckWDXyfsNYInb5MQ=="),
            ("{\"fixture\":\"非真实账号\",\"empty\":\"\"}", "PCLsynthetic-device", "U3h0tfLTk5jVI51OcO6CLWlEmQLUs/4kX0EOL0l6KuBKJ0jt5HEudtHi/lecGoib")
        ];
        CultureInfo original = CultureInfo.CurrentCulture;
        try {
            foreach (string culture in new[] { "en-US", "fr-FR" }) {
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
                foreach ((string plain, string? key, string cipher) in vectors) {
                    Equal(cipher, LegacySettingsCrypto.Encrypt(plain, key));
                    Equal(plain, LegacySettingsCrypto.Decrypt(cipher, key));
                }
            }
        } finally { CultureInfo.CurrentCulture = original; }
        Throws<FormatException>(() => LegacySettingsCrypto.Decrypt("*invalid-base64*", "PCLsynthetic-device"));
    }
    private static void CacheAndCallbackOrder() {
        var fixture = new Fixture();
        fixture.Entries["WindowWidth"].OnChanged = value => {
            Equal("1000", fixture.Ini[("Setup", "WindowWidth")]);
            Equal(1000, value);
            fixture.Events.Add("changed");
        };
        Equal(1005, fixture.Engine.Get("WindowWidth"));
        Equal(634, fixture.Engine.Get("WindowHeight"));
        fixture.Engine.Set("WindowWidth", "1000");
        Sequence(new[] { "save:WindowWidth", "changed" }, fixture.Events);
        fixture.Ini[("Setup", "WindowWidth")] = "1200";
        Equal(1000, fixture.Engine.Get("WindowWidth"));
        string first = LegacySettingsCrypto.Encrypt("Alpha", "PCLsynthetic-device");
        string second = LegacySettingsCrypto.Encrypt("Beta", "PCLsynthetic-device");
        Equal("Alpha", fixture.Engine.GetCore("LoginLegacyName", null, _ => first));
        Equal("Beta", fixture.Engine.GetCore("LoginLegacyName", null, _ => second));
        Throws<InvalidOperationException>(() => fixture.Engine.SetSafe("LoginLegacyName", "Name"));
        Throws<KeyNotFoundException>(() => fixture.Engine.SetSafe("missing", "Name"));
        Equal(true, fixture.Engine.Get("UiHiddenSetupLink"));
    }
    private static void DecryptionWarning() {
        var warnings = new List<string>();
        var fixture = new Fixture((_, message, level, toast) => {
            if (level == LegacySettingsLogLevel.WarningLogOnly && !toast) warnings.Add(message);
        });
        const string key = "CacheMsV2OAuthRefresh";
        string stored = "bad-ciphertext";
        object? Read() => fixture.Engine.GetCore(key, null, _ => stored);
        for (int i = 0; i < 12; i++) Equal("", Read());
        Equal(1, warnings.Count);
        Equal("解密设置失败，保留原始密文：" + key, warnings[0]);
        Equal(0, fixture.Pcl.Values.Count);
        stored = LegacySettingsCrypto.Encrypt("fixture-only", "PCLsynthetic-device");
        Equal("fixture-only", Read());
        stored = "another-invalid-value";
        Equal("", Read());
        Equal(2, warnings.Count);
    }
    private static void InstanceScopes() {
        var fixture = new Fixture();
        var first = new Instance("C:\\game\\");
        var second = new Instance("c:\\game\\");
        fixture.Engine.Set("VersionWorldBackupRetention", 7, first);
        Equal(7, fixture.Engine.Get("VersionWorldBackupRetention", first));
        Equal(5, fixture.Engine.Get("VersionWorldBackupRetention", second));
        Equal("7", fixture.Ini[(first.Path + "PCL\\Setup.ini", "VersionWorldBackupRetention")]);
        Throws<NullReferenceException>(() => fixture.Engine.Get("VersionWorldBackupRetention"));
    }
    private static void AccountRollback() {
        var fixture = new Fixture();
        var official = new Store();
        var legacy = new Store();
        // SettingValueKind is only a kind tag through ILegacySettingsStore here.
        // The actual Registry adapter stays Windows-only; no Registry API is used.
        official.Values["LoginLegacyName"] = ("old-native", SettingValueKind.ExpandString);
        legacy.Values["LoginLegacyName"] = ("old-legacy", SettingValueKind.String);
        fixture.Entries["LoginLegacyName"].ValueCache[""] = "cached-before";
        var plan = new Plan { CurrentIdentify = "synthetic-device" };
        plan.Values["LoginLegacyName"] = LegacySettingsCrypto.Encrypt("new", "PCLsynthetic-device");
        plan.DeleteLegacy.Add("LoginLegacyName");
        legacy.FailAfterDeleteOnce = "LoginLegacyName";
        Throws<InvalidOperationException>(() => fixture.Engine.ApplyAccountMigration(plan, official, legacy));
        Equal<object>("old-native", official.Values["LoginLegacyName"].Value);
        Equal(SettingValueKind.ExpandString, official.Values["LoginLegacyName"].Kind);
        Equal<object>("old-legacy", legacy.Values["LoginLegacyName"].Value);
        Equal(SettingValueKind.String, legacy.Values["LoginLegacyName"].Kind);
        Equal("cached-before", fixture.Entries["LoginLegacyName"].ValueCache[""]);
        fixture.Engine.ApplyAccountMigration(plan, official, legacy);
        Equal(false, legacy.Values.ContainsKey("LoginLegacyName"));
        Equal(false, fixture.Entries["LoginLegacyName"].ValueCache.ContainsKey(""));
    }
    private static void AccountRawRollback() {
        var fixture = new Fixture();
        var official = new Store();
        var legacy = new Store();
        const string key = "LoginLegacyName";
        official.Values[key] = ("%TEST_ROOT%/official", SettingValueKind.ExpandString);
        legacy.Values[key] = ("%TEST_ROOT%/legacy", SettingValueKind.ExpandString);
        var plan = new Plan { CurrentIdentify = "synthetic-device" };
        plan.Values[key] = LegacySettingsCrypto.Encrypt("new", "PCLsynthetic-device");
        plan.DeleteLegacy.Add(key);
        legacy.FailAfterDeleteOnce = key;
        Throws<InvalidOperationException>(() => fixture.Engine.ApplyAccountMigration(plan, official, legacy));
        Equal<object>("%TEST_ROOT%/official", official.Values[key].Value);
        Equal<object>("%TEST_ROOT%/legacy", legacy.Values[key].Value);
        Equal(SettingValueKind.ExpandString, official.Values[key].Kind);
        Equal(SettingValueKind.ExpandString, legacy.Values[key].Kind);
    }
    private static void AccountCancellation() {
        var fixture = new Fixture();
        int canceledCalls = 0;
        var batch = new Dictionary<string, object?> {
            ["CacheMsV2Name"] = "synthetic-user", ["CacheMsV2OAuthRefresh"] = "synthetic-token"
        };
        Throws<OperationCanceledException>(() => fixture.Engine.SaveMicrosoftSession(batch, null, () => { canceledCalls++; return true; }));
        Equal(1, canceledCalls);
        Equal(0, fixture.Pcl.Values.Count);
        Equal(0, fixture.OpenCount);
        Throws<OperationCanceledException>(() => fixture.Engine.SaveAccountGroup(batch, () => true));
        Equal(0, fixture.OpenCount);
        fixture.Engine.SaveMicrosoftSession(batch, null);
        Equal("CacheMsV2Migrated_LF", fixture.Pcl.Writes.Last());
        Equal("True", fixture.Pcl.GetValue("CacheMsV2Migrated_LF"));
        string raw = (string)fixture.Pcl.GetValue("LoginMsJson_LF")!;
        Equal("synthetic-token", (string?)JObject.Parse(LegacySettingsCrypto.Decrypt(raw, "PCLsynthetic-device"))["synthetic-user"]);
    }
    private static void MarkerRollback() {
        var fixture = new Fixture();
        string originalName = Encrypt("previous-name");
        fixture.Pcl.Values["CacheMsV2Name_LF"] = (originalName, SettingValueKind.ExpandString);
        fixture.Pcl.Values["CacheMsV2Migrated_LF"] = ("False", SettingValueKind.String);
        fixture.Entries["CacheMsV2Name"].ValueCache[""] = "old-cached-name";
        fixture.Pcl.FailAfterSetOnce = "CacheMsV2Migrated_LF";
        var batch = new Dictionary<string, object?> {
            // Deliberately enumerate the completion marker first. The production
            // transaction must move it after every account-data write.
            ["CacheMsV2Migrated"] = true,
            ["CacheMsV2Name"] = "new-name",
            ["CacheMsV2OAuthRefresh"] = "synthetic-refresh"
        };
        Throws<InvalidOperationException>(() => fixture.Engine.SaveAccountGroup(batch));
        Sequence(new[] { "CacheMsV2Name_LF", "CacheMsV2OAuthRefresh_LF", "CacheMsV2Migrated_LF" }, fixture.Pcl.WritesBeforeFailure!);
        Equal(2, fixture.Pcl.Values.Count);
        Equal(originalName, fixture.Pcl.GetValue("CacheMsV2Name_LF"));
        Equal(SettingValueKind.ExpandString, fixture.Pcl.GetValueKind("CacheMsV2Name_LF"));
        Equal("False", fixture.Pcl.GetValue("CacheMsV2Migrated_LF"));
        Equal("old-cached-name", fixture.Entries["CacheMsV2Name"].ValueCache[""]);
        fixture.Pcl.Writes.Clear();
        fixture.Engine.SaveAccountGroup(batch);
        Equal("CacheMsV2Migrated_LF", fixture.Pcl.Writes.Last());
        Equal(false, fixture.Entries["CacheMsV2Name"].ValueCache.ContainsKey(""));
        Equal("new-name", fixture.Engine.Get("CacheMsV2Name"));
    }
    private static void MigrationGroups() {
        var fixture = new Fixture();
        const string oldIdentify = "old-synthetic-device";
        const string legacyIdentify = "legacy-synthetic-device";
        // The plan consumes logical snapshots: physical _LF selection and exclusion
        // of unattributed private Microsoft records are separately tested through IO.
        var official = new Dictionary<string, string>(StringComparer.Ordinal) {
            ["LoginMsJson"] = Encrypt("{\"Native\":\"native-token\",\"Shared\":\"official-old\"}", oldIdentify),
            ["CacheMsV2Name"] = Encrypt("official-active", oldIdentify),
            ["CacheAuthName"] = Encrypt("official-auth-active", oldIdentify),
            ["CacheAuthAccess"] = Encrypt("official-auth-access", oldIdentify),
            ["LoginLegacyName"] = Encrypt("shared¨Native", oldIdentify)
        };
        var legacy = new Dictionary<string, string>(StringComparer.Ordinal) {
            ["LoginMsJson"] = Encrypt("{\"shared\":\"legacy-new\",\"Local\":\"local-token\"}", legacyIdentify),
            ["CacheMsV2Name"] = Encrypt("must-not-mix", legacyIdentify),
            ["CacheMsV2OAuthRefresh"] = "invalid-ciphertext",
            ["CacheAuthName"] = Encrypt("must-not-mix-auth", legacyIdentify),
            ["CacheAuthAccess"] = "invalid-auth-ciphertext",
            ["LoginLegacyName"] = Encrypt("Alpha¨Shared", legacyIdentify),
            ["UiLauncherThemeHide"] = Encrypt("0|1|2|3|4|7", legacyIdentify)
        };
        Plan plan = fixture.Engine.PlanAccountMigration(official, legacy, new[] { oldIdentify }, new[] { legacyIdentify }, "synthetic-device");
        JObject accounts = JObject.Parse(Decrypt(plan.Values["LoginMsJson"]));
        // main50 deliberately preserves existing LF Microsoft identities/logout;
        // old private client credentials are not merged over this namespace.
        Equal(2, accounts.Count);
        Equal("official-old", (string?)accounts["Shared"]);
        Equal("native-token", (string?)accounts["Native"]);
        Equal<JToken?>(null, accounts["Local"]);
        Equal("official-active", Decrypt(plan.Values["CacheMsV2Name"]));
        Equal(false, plan.Values.ContainsKey("CacheMsV2OAuthRefresh"));
        Equal(false, plan.Values.ContainsKey("CacheAuthName"));
        Equal(false, plan.Values.ContainsKey("CacheAuthAccess"));
        Equal("Alpha¨Shared¨Native", Decrypt(plan.Values["LoginLegacyName"]));
        Sequence(new[] { "LoginLegacyName" }, plan.DeleteLegacy);
        Equal(false, plan.Values.ContainsKey("UiLauncherThemeHide"));
        legacy["LoginMsJson"] = Encrypt("{\"corrupt-shape\":42}", legacyIdentify);
        Plan invalid = fixture.Engine.PlanAccountMigration(official, legacy, new[] { oldIdentify }, new[] { legacyIdentify }, "synthetic-device");
        Equal(false, invalid.DeleteLegacy.Contains("LoginMsJson"));
        Equal("official-old", (string?)JObject.Parse(Decrypt(invalid.Values["LoginMsJson"]))["Shared"]);
        Equal(false, invalid.Values.ContainsKey("CacheAuthName"));
        Equal(false, invalid.DeleteLegacy.Contains("CacheAuthName"));
        Equal(false, invalid.DeleteLegacy.Contains("CacheAuthAccess"));
    }
    private static void LegacyMicrosoftUpgrade() {
        var fixture = new Fixture();
        var raw = new Dictionary<string, string>(StringComparer.Ordinal) {
            ["CacheMsOAuthRefresh"] = Encrypt("old-refresh"), ["CacheMsV2OAuthRefresh"] = ""
        };
        Dictionary<string, string> plan = fixture.Engine.PlanLegacyMicrosoftUpgrade(raw, "synthetic-device");
        Equal(1, plan.Count);
        Equal("True", plan["CacheMsV2Migrated"]);
        raw["CacheMsV2OAuthRefresh"] = "invalid-but-explicit";
        Equal(1, fixture.Engine.PlanLegacyMicrosoftUpgrade(raw, "synthetic-device").Count);
        raw.Remove("CacheMsV2OAuthRefresh");
        plan = fixture.Engine.PlanLegacyMicrosoftUpgrade(raw, "synthetic-device");
        Equal(7, plan.Count);
        Equal("old-refresh", Decrypt(plan["CacheMsV2OAuthRefresh"]));
        Equal("0", Decrypt(plan["CacheMsV2Expires"]));
        Equal("", Decrypt(plan["CacheMsV2ProfileJson"]));
        raw["CacheMsOAuthRefresh"] = "corrupt-old-cipher";
        Equal(0, fixture.Engine.PlanLegacyMicrosoftUpgrade(raw, "synthetic-device").Count);
    }
    private static string Encrypt(string value, string identify = "synthetic-device") => LegacySettingsCrypto.Encrypt(value, "PCL" + identify);
    private static string Decrypt(string value) => LegacySettingsCrypto.Decrypt(value, "PCLsynthetic-device");
    private static void PreferenceRollback() {
        var fixture = new Fixture();
        var old = new Store();
        var pcl = new Store();
        old.Values["LaunchArgumentJavaAll"] = ("[]", SettingValueKind.String);
        old.Values["LaunchFolders"] = ("broken-old-snapshot", SettingValueKind.String);
        pcl.Values["LaunchFolders"] = ("", SettingValueKind.String);
        old.FailAfterSetOnce = "LivingPclSharedPreferencesMigrated";
        Throws<InvalidOperationException>(() => fixture.Engine.MigrateSharedPreferences(old, pcl));
        Equal(false, pcl.Values.ContainsKey("LaunchArgumentJavaAll"));
        Equal("", pcl.GetValue("LaunchFolders"));
        Equal("[]", old.GetValue("LaunchArgumentJavaAll"));
        // LF deliberately does not roll back an already persisted migration marker.
        old.Values.Remove("LivingPclSharedPreferencesMigrated");
        fixture.Engine.MigrateSharedPreferences(old, pcl);
        Equal("[]", pcl.GetValue("LaunchArgumentJavaAll"));
        Equal("True", old.GetValue("LivingPclSharedPreferencesMigrated"));
        Equal<string?>(null, LegacySettingsEngine<Instance, Entry, Plan>.NormalizeSharedPreference(fixture.Entries["ToolDownloadThread"], "256"));
        Equal("255", LegacySettingsEngine<Instance, Entry, Plan>.NormalizeSharedPreference(fixture.Entries["ToolDownloadThread"], "255"));
    }
    private enum LoginKind { Legacy }
    private sealed class Instance {
        public readonly string Path;
        public Instance(string path) => Path = path;
    }
    private sealed class Plan : LegacyAccountMigrationPlan { }
    private sealed class Entry : LegacySettingData<Instance> {
        public LegacySettingSource Source;
        public Action<Entry, Instance?> Saver = null!;
        public Entry(string key, object? value, LegacySettingSource source, bool encrypted, Action<object>? changed)
            : base(key, value, encrypted, changed, (_, message) => throw new Exception(message)) => Source = source;
        public override LegacySettingSource GetSourceCode() => Source;
        protected override string GetInstancePath(Instance instance) => instance.Path;
        public override void Save(Instance? instance = null) => Saver(this, instance);
    }
    private sealed class Fixture {
        public readonly Dictionary<string, Entry> Entries;
        public readonly Dictionary<(string File, string Key), string?> Ini = new();
        public readonly List<string> Events = new();
        public readonly Store Pcl = new();
        public int OpenCount;
        public readonly LegacySettingsEngine<Instance, Entry, Plan> Engine;
        public Fixture(Action<Exception?, string, LegacySettingsLogLevel, bool>? log = null,
            Dictionary<string, Action<object>>? onChanged = null, LauncherSession? session = null, Fixture? storage = null) {
            if (storage != null) { Ini = storage.Ini; Pcl = storage.Pcl; }
            Entries = LegacySettingsDefinitions.Create((key, value, source, encrypted, changed) => new Entry(key, value, source, encrypted, changed),
                key => key switch {
                    "LoginType" => LoginKind.Legacy, "UiLauncherHue" => 225, "UiLauncherSat" => 100,
                    "UiLauncherDelta" => 115, "UiLauncherLight" => 40, "UiBackgroundOpacity" => 748,
                    _ => throw new Exception("Unexpected host default: " + key)
                }, onChanged ?? new Dictionary<string, Action<object>>());
            foreach (var entry in Entries.Values) session?.Settings.Bind(entry);
            Engine = new LegacySettingsEngine<Instance, Entry, Plan>(() => Entries, () => session?.Accounts.SyncRoot ?? this, () => new Plan(), new LegacySettingsHost<Instance> {
                InstancePath = instance => instance.Path, Identify = () => "synthetic-device", RegistryFolder = () => "LivingPCL",
                ReadIni = (file, key, fallback) => Ini.TryGetValue((file, key), out string? value) ? value : fallback,
                WriteIni = (file, key, value) => { Ini[(file, key)] = value; Events.Add("save:" + key); },
                DeleteIni = (file, key) => Ini.Remove((file, key)), HasIni = (file, key) => Ini.ContainsKey((file, key)),
                ReadRegistry = (_, key, fallback) => Pcl.GetValue(key, fallback) as string,
                WriteRegistry = (_, key, value) => Pcl.SetValue(key, value!, SettingValueKind.String),
                HasRegistry = (_, key) => Pcl.Values.ContainsKey(key), OpenRegistry = (_, _, _) => { OpenCount++; return Pcl; },
                IdentifyCandidates = _ => new List<string>(), Log = log ?? ((_, _, _, _) => { })
            });
            foreach (Entry entry in Entries.Values) entry.Saver = (value, instance) => Engine.SaveEntry(value, instance);
        }
    }
    private sealed class Store : ILegacySettingsStore {
        public readonly Dictionary<string, (object Value, SettingValueKind Kind)> Values = new(StringComparer.Ordinal);
        public readonly List<string> Writes = new();
        public string? FailAfterSetOnce, FailAfterDeleteOnce;
        public string[]? WritesBeforeFailure;
        public object? GetValue(string name, object? defaultValue = null, bool doNotExpandEnvironmentNames = false) {
            if (!Values.TryGetValue(name, out var item)) return defaultValue;
            return !doNotExpandEnvironmentNames && item.Kind == SettingValueKind.ExpandString && item.Value is string text
                ? text.Replace("%TEST_ROOT%", "expanded-fixture") : item.Value;
        }
        public SettingValueKind GetValueKind(string name) => Values[name].Kind;
        public void SetValue(string name, object value, SettingValueKind kind) {
            Values[name] = (value, kind); Writes.Add(name);
            if (name == FailAfterSetOnce) { FailAfterSetOnce = null; WritesBeforeFailure = Writes.ToArray(); throw new InvalidOperationException("synthetic set failure"); }
        }
        public void DeleteValue(string name, bool throwOnMissingValue) {
            Values.Remove(name);
            if (name == FailAfterDeleteOnce) { FailAfterDeleteOnce = null; throw new InvalidOperationException("synthetic deletion failure"); }
        }
        public void Dispose() { }
    }
    private static void Equal<T>(T expected, T actual) {
        if (!Equals(expected, actual)) throw new Exception($"Expected {expected}, got {actual}.");
    }
    private static void Sequence<T>(IEnumerable<T> expected, IEnumerable<T> actual) {
        if (!expected.SequenceEqual(actual)) throw new Exception("Sequence mismatch.");
    }
    private static void Throws<T>(Action action) where T : Exception {
        try { action(); } catch (T) { return; }
        throw new Exception("Expected " + typeof(T).Name);
    }
}
