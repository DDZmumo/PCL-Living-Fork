// SPDX-License-Identifier: MPL-2.0
using PCL;
using PCLCS;

namespace PCLLF.Native.Facade.Tests;

internal static class ShellPersonalizationChecks
{
    internal static void Run(FixtureEnvironment environment)
    {
        Native.Check(!Native.Main.GetReferencedAssemblies().Any(a =>
                a.Name?.StartsWith("PCLLF.Classic", StringComparison.OrdinalIgnoreCase) == true),
            "The workbench still requires a Classic assembly.");
        Native.Check(Native.Main.GetType("PCL.ShellStyleChooser") is null &&
            !Settings.Entries.ContainsKey("UiShellStyle") && !Settings.Entries.ContainsKey("UiOnboardingShellHistory"),
            "The workbench must open without consulting the retired shell selector.");
        SettingsStaySeparate();
        environment.AssertNoForbiddenIo();
        Console.WriteLine("PASS persisted workbench settings, defaults and migration.");
    }

    private static void SettingsStaySeparate()
    {
        object backend = Native.Field(typeof(Settings), "Backend").GetValue(null)!;
        object host = Native.Get(backend, "host")!;
        var has = (Func<string, string, bool>)Native.Get(host, "HasRegistry")!;
        var read = (Func<string, string, string?, string?>)Native.Get(host, "ReadRegistry")!;
        var write = (Action<string, string, string?>)Native.Get(host, "WriteRegistry")!;
        string recentKey = ShellScopedSettings.WorkbenchKey("LaunchRecentWorlds");
        var saved = new Dictionary<string, string?>();
        Native.Set(host, "HasRegistry", new Func<string, string, bool>((path, key) =>
            key == recentKey ? saved.ContainsKey(key) : has(path, key)));
        Native.Set(host, "ReadRegistry", new Func<string, string, string?, string?>((path, key, fallback) =>
            key == recentKey ? saved.GetValueOrDefault(key, fallback) : read(path, key, fallback)));
        Native.Set(host, "WriteRegistry", new Action<string, string, string?>((path, key, value) => {
            if (key == recentKey && path.EndsWith(@"\PCL Living Fork", StringComparison.Ordinal)) saved[key] = value;
            else write(path, key, value);
        }));
        try {
            const string volume = "UiMusicVolume";
            string own = ShellScopedSettings.WorkbenchKey(volume);
            ModBase.WriteIni("Setup", volume, "275");
            Settings.Entries[volume].ValueCache.Clear();
            Settings.InitializeWorkbenchPersonalization();
            Native.Check(Settings.Get<int>(volume) == 275 && ModBase.ReadIni("Setup", own) == "275" && saved.ContainsKey(recentKey),
                "The new interface did not initialize its own copy of the original preferences.");
            ModBase.WriteIni("Setup", volume, "650");
            Settings.Entries[volume].ValueCache.Clear();
            Native.Check(Settings.Get<int>(volume) == 275, "Editing the migration source changed the workbench value.");
            Settings.Set(volume, 350);
            Native.Check(ModBase.ReadIni("Setup", volume) == "650" && ModBase.ReadIni("Setup", own) == "350",
                "A modern edit changed the original value.");
            Settings.Reset(volume);
            Settings.Entries[own].ValueCache.Clear();
            Settings.InitializeWorkbenchPersonalization();
            Native.Check(Settings.Get<int>(volume) == 500 && ModBase.ReadIni("Setup", own) == "500",
                "A reset modern setting followed the original value at the next startup.");
        } finally {
            Native.Set(host, "HasRegistry", has);
            Native.Set(host, "ReadRegistry", read);
            Native.Set(host, "WriteRegistry", write);
        }
    }
}
