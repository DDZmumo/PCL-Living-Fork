// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace PCLLF.Agent.Tests;

internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        var suites = new (string Name, Func<Task> Run)[]
        {
            ("workspace-guard", AgentCoreTestSuites.RunWorkspaceGuardTestsAsync),
            ("workspace-files", AgentCoreTestSuites.RunWorkspaceFileToolsTestsAsync),
            ("launcher-settings", AgentCoreTestSuites.RunSettingsToolsTestsAsync),
            ("launcher-accounts", AgentCoreTestSuites.RunAccountToolsTestsAsync),
            ("launcher-instances-crash", AgentCoreTestSuites.RunInstanceAndCrashToolsTestsAsync),
            ("world-tools", WorldToolTests.Run),
            ("system-shell-and-web", AgentCoreTestSuites.RunSystemAndWebToolsTestsAsync),
            ("harness-midturn-steering", AgentCoreTestSuites.RunHarnessSteeringIntegrationTestsAsync),
            ("streaming-tools", AgentCoreTestSuites.RunStreamingToolsAsync),
            ("conversation-handoff", AgentCoreTestSuites.CheckConversationHandoffAsync),
            ("context-window", AgentCoreTestSuites.CheckContextWindowAsync),
            ("approval-modes", AgentCoreTestSuites.CheckApprovalModesAsync),
            ("model-catalog-and-reasoning", AgentCoreTestSuites.RunModelCatalogAndReasoningTestsAsync),
            ("prompt-skills-and-mcp", AgentCoreTestSuites.RunPromptSkillsAndMcpTestsAsync)
        };

        if (args is not ([] or ["--group", _]))
        {
            Console.Error.WriteLine("Usage: PCLLF.Agent.Tests [--group <name>]");
            return 2;
        }

        string? filter = args.Length == 0 ? null : args[1];
        int passed = 0;
        int failed = 0;

        foreach ((string name, Func<Task> run) in suites)
        {
            if (filter is not null && !name.Equals(filter, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            try
            {
                await run().ConfigureAwait(false);
                Console.WriteLine($"PASS {name}");
                passed++;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"FAIL {name}: {ex}");
                failed++;
            }
        }

        if (passed + failed == 0)
        {
            Console.Error.WriteLine($"No tests selected for group '{filter}'. Available groups: {string.Join(", ", suites.Select(s => s.Name))}");
            return 2;
        }

        Console.WriteLine($"Summary: {passed} passed, {failed} failed.");
        return failed == 0 ? 0 : 1;
    }
}

internal static class Assert
{
    public static void True(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException($"Assert.True failed: {message}");
    }

    public static void False(bool condition, string message)
    {
        if (condition) throw new InvalidOperationException($"Assert.False failed: {message}");
    }

    public static void Equal<T>(T expected, T actual, string message)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new InvalidOperationException($"Assert.Equal failed ({message}): expected '{expected}', actual '{actual}'.");
        }
    }

    public static void Contains(string substring, string actual, string message)
    {
        if (!actual.Contains(substring, StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"Assert.Contains failed ({message}): expected substring '{substring}' in '{actual}'.");
        }
    }
}
