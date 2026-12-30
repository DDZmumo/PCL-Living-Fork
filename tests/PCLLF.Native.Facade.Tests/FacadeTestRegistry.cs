namespace PCLLF.Native.Facade.Tests;

internal static partial class FacadeTestRegistry
{
    internal static IReadOnlyDictionary<string, Action<FixtureEnvironment>> Cases { get; }
    internal static IReadOnlyDictionary<string, Action<FixtureEnvironment>> ExplicitCases { get; }

    static FacadeTestRegistry()
    {
        // This order drives --list-groups and the default run. Add rejects duplicate names.
        var cases = new Dictionary<string, Action<FixtureEnvironment>>(StringComparer.Ordinal);
        RegisterShell(cases);
        RegisterLauncher(cases);
        RegisterResources(cases);
        RegisterMmcInstances(cases);
        RegisterMmcComponents(cases);
        RegisterMmcPlatformAndRecovery(cases);
        RegisterLaunchAndAccountPages(cases);
        RegisterMmcPages(cases);

        // These groups use a fresh profile or other explicit fixture inputs.
        var explicitCases = new Dictionary<string, Action<FixtureEnvironment>>(StringComparer.Ordinal);
        RegisterExplicit(explicitCases);
        foreach (string name in explicitCases.Keys)
            if (cases.ContainsKey(name))
                throw new InvalidOperationException($"Facade group registered as both regular and explicit: {name}.");

        Cases = cases;
        ExplicitCases = explicitCases;
    }
}
