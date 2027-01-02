// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Text;
using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;

namespace PCLLF.Agent.Core.Runtime;

public sealed record AgentSkillSummary(
    string Name,
    string Description,
    bool IsBuiltIn);

/// <summary>
/// Built-in Minecraft troubleshooting skills + read-only user custom SKILL.md discovery
/// backed by Microsoft.Agents.AI.AgentSkillsProvider (no arbitrary script execution).
/// </summary>
public static class PclAgentSkillsCatalog
{
    public static IReadOnlyList<AgentSkill> CreateBuiltInSkills() =>
    [
        new AgentInlineSkill(
            name: "mc-crash-diagnosis",
            description: "Systematic triage for Minecraft client crashes, Forge/Fabric/NeoForge loader errors, Mixin failures, missing dependencies, JVM OOM, and GPU driver faults.",
            instructions: """
                # Minecraft Crash Diagnosis Protocol

                Follow this evidence-first sequence whenever a Minecraft instance fails to launch or crashes:

                1. **Parallel Read-Only Triage**:
                   - Call `crash_analyze` and `mod_inspect` together first (and `sys_info` if Java/memory/GPU looks involved).
                   - Do NOT dump full raw log files into chat; read only the relevant exception stack traces via `fs_grep` / `fs_read`.
                2. **Classify the Root Cause** from actual log evidence:
                   - **Missing / mismatched dependency**: identify exact missing mod ID and required version range; offer `mc_resource_search` to locate the compatible file.
                   - **Mixin / ASM conflict**: pinpoint both conflicting mods from `MixinApplyError` / `InvalidMixinException` / `Target class` frames.
                   - **Java / Loader mismatch**: compare Minecraft version against the actual Java major version (1.16.5- -> Java 8; 1.17 -> Java 16/17; 1.18–1.20.4 -> Java 17; 1.20.5+ -> Java 21+).
                   - **OutOfMemoryError / native crash (`hs_err_pid`)**: check allocated RAM vs host available RAM via `settings_get` + `sys_info`, or GPU driver (`atio6axx`/`nvoglv64`/`igxelpicd`).
                   - **Recent environment changes**: highlight recently added/updated mods or edited configs shown in the crash report or restore points.
                3. **Safe, Minimal Fix**:
                   - Before disabling mods (`mod_toggle`) or editing configs (`fs_edit`), note that PCLLF restore points protect instance changes.
                   - Present: **Root Cause (with exact log/mod evidence)** -> **Exact Fix** -> **Optional Verification Step**.
                   - Never tell the user to reinstall Minecraft or wipe worlds unless file corruption is proven and backed up.
                """),

        new AgentInlineSkill(
            name: "mc-mod-shader-conflict",
            description: "Diagnose and resolve rendering, shader, and library conflicts in Minecraft modpacks (Sodium, Iris, Embeddium, Oculus, OptiFine, Create/Flywheel, Sinytra Connector).",
            instructions: """
                # Mod & Shader Compatibility Triage

                Use this workflow when the user reports black screen, rendering glitches, OpenGL errors, shader crashes, or mod incompatibility:

                1. **Inspect Installed Rendering Stack**:
                   - Call `mod_inspect` to list installed rendering/optimization mods and check for incompatible pairs:
                     - OptiFine paired with Sodium/Iris/Embeddium/Oculus/Rubidium.
                     - Multiple forks of the same renderer (e.g., Sodium + Embeddium, Iris + Oculus).
                     - Create / Flywheel backend mismatches with Sodium/Iris/Oculus (check `flywheel-client.toml` backend setting or Iris-Flywheel-Compat / Colorwheel).
                     - Fabric mods on Forge/NeoForge via Sinytra Connector / Forgified Fabric API version mismatches.
                2. **Inspect Client Configs Safely**:
                   - Use `fs_glob` + `fs_read` on `config/` (`iris.properties`, `sodium-options.json`, `embeddium-options.json`, `flywheel-client.toml`, `options.txt`) before proposing changes.
                3. **Apply Minimal Reversible Changes**:
                   - Prefer toggling a single suspect mod (`mod_toggle`) or editing one config key (`fs_edit`) rather than disabling many mods at once.
                   - If compatibility details depend on a specific recent release, use `web_search` (when enabled) to verify upstream Modrinth/GitHub compatibility notes.
                """),

        new AgentInlineSkill(
            name: "mc-performance-tuning",
            description: "Optimize Minecraft FPS, frame-time stutters, garbage collection pauses, Java runtime selection, and memory allocation in PCLLF.",
            instructions: """
                # Minecraft Performance & JVM Tuning Guide

                Follow this measurement-first checklist when the user asks to reduce lag, stutter, or long GC pauses:

                1. **Gather Hardware & Launcher Baseline in Parallel**:
                   - Call `sys_info` (physical RAM, available RAM, CPU cores, installed Java runtimes).
                   - Call `settings_search` + `settings_get` for memory (`LaunchRamType`, `LaunchRamCustom`, `VersionRamType`, `VersionRamCustom`) and JVM arguments (`LaunchAdvanceJvm`, `VersionAdvanceJvm`).
                   - Call `mod_inspect` to see what optimization mods are already installed.
                2. **Apply Sound Memory & Java Rules**:
                   - Never allocate more than ~70% of total RAM or leave less than 4 GB for Windows + integrated GPU.
                   - Vanilla / light packs: 2–4 GB; medium modpacks: 4–6 GB; heavy modpacks (200+ mods): 6–10 GB. Over-allocating (e.g., 16 GB+) often worsens GC lag spikes.
                   - Recommend matching modern 64-bit Java (Java 17 for 1.18–1.20.4, Java 21 for 1.20.5+).
                   - Suggest safe GC options only when justified (G1GC defaults or Generational ZGC `-XX:+UseZGC -XX:+ZGenerational` on Java 21+ with sufficient RAM headroom); never inject unverified Cargo-Cult JVM flag walls.
                3. **Respect Settings Discipline**:
                   - Always inspect current values with `settings_get` before calling `settings_patch`, and remind the user that launcher settings changes can be undone in one click.
                """)
    ];

    public static AgentSkillsSource CreateCompositeSource(
        IEnumerable<string>? userSkillDirectories,
        bool includeBuiltInSkills = true,
        ILoggerFactory? loggerFactory = null)
    {
        var sources = new List<AgentSkillsSource>();
        if (includeBuiltInSkills)
        {
            sources.Add(new AgentInMemorySkillsSource(CreateBuiltInSkills()));
        }

        if (userSkillDirectories is not null)
        {
            List<string> validDirs = userSkillDirectories
                .Where(d => !string.IsNullOrWhiteSpace(d) && Directory.Exists(d))
                .Select(Path.GetFullPath)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (validDirs.Count > 0)
            {
                // Read-only Markdown skills only (scriptRunner = null prevents arbitrary script execution from skill dirs).
                sources.Add(new AgentFileSkillsSource(
                    validDirs,
                    scriptRunner: null,
                    options: null,
                    loggerFactory: loggerFactory));
            }
        }

        return new CompositeAgentSkillsSource(sources);
    }

    public static void EnsureUserSkillsDirectory(string directoryPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directoryPath);
        Directory.CreateDirectory(directoryPath);

        string readmePath = Path.Combine(directoryPath, "README.txt");
        if (!File.Exists(readmePath))
        {
            const string template = """
                PCLLF 自定义 AI Skills 目录说明
                ==================================

                将自定义技能放到本目录的子文件夹中，每个技能包含一个 SKILL.md 文件，例如：
                  skills\my-modpack-guide\SKILL.md

                SKILL.md 格式示例：
                ---
                name: my-modpack-guide
                description: 排查我的整合包常见崩溃与配置问题
                ---

                # 排查步骤
                1. 先检查 ...
                2. 再核对 ...

                说明：
                - 为保障安全，PCLLF 仅按需读取 Markdown 技能说明，不会自动执行技能目录内的外部脚本。
                - 新增或修改技能后，新建对话即可生效。
                """;
            File.WriteAllText(readmePath, template, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }
    }

    private static readonly AIAgent DiscoveryProbeAgent = new SkillDiscoveryProbeAgent();

    public static async Task<IReadOnlyList<AgentSkillSummary>> DiscoverSkillsSummaryAsync(
        IEnumerable<string>? userSkillDirectories,
        bool includeBuiltInSkills = true,
        CancellationToken cancellationToken = default)
    {
        using AgentSkillsSource source = CreateCompositeSource(userSkillDirectories, includeBuiltInSkills);
        IList<AgentSkill> skills = await source
            .GetSkillsAsync(new AgentSkillsSourceContext(DiscoveryProbeAgent, session: null), cancellationToken)
            .ConfigureAwait(false);
        return skills
            .Select(s => new AgentSkillSummary(
                s.Frontmatter.Name,
                s.Frontmatter.Description,
                s is AgentInlineSkill))
            .ToList();
    }

    private sealed class SkillDiscoveryProbeAgent : AIAgent
    {
        protected override ValueTask<AgentSession> CreateSessionCoreAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        protected override ValueTask<JsonElement> SerializeSessionCoreAsync(
            AgentSession session,
            JsonSerializerOptions? jsonSerializerOptions = null,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        protected override ValueTask<AgentSession> DeserializeSessionCoreAsync(
            JsonElement serializedState,
            JsonSerializerOptions? jsonSerializerOptions = null,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        protected override Task<AgentResponse> RunCoreAsync(
            IEnumerable<ChatMessage> messages,
            AgentSession? session = null,
            AgentRunOptions? options = null,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        protected override IAsyncEnumerable<AgentResponseUpdate> RunCoreStreamingAsync(
            IEnumerable<ChatMessage> messages,
            AgentSession? session = null,
            AgentRunOptions? options = null,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class CompositeAgentSkillsSource : AgentSkillsSource
    {
        private readonly IReadOnlyList<AgentSkillsSource> _sources;

        public CompositeAgentSkillsSource(IReadOnlyList<AgentSkillsSource> sources)
        {
            _sources = sources;
        }

        public override async Task<IList<AgentSkill>> GetSkillsAsync(
            AgentSkillsSourceContext context,
            CancellationToken cancellationToken = default)
        {
            var merged = new Dictionary<string, AgentSkill>(StringComparer.OrdinalIgnoreCase);
            foreach (AgentSkillsSource source in _sources)
            {
                try
                {
                    IList<AgentSkill> batch = await source.GetSkillsAsync(context, cancellationToken).ConfigureAwait(false);
                    foreach (AgentSkill skill in batch)
                    {
                        // User skills loaded later override built-in skills with the same kebab-case name.
                        merged[skill.Frontmatter.Name] = skill;
                    }
                }
                catch
                {
                    // Skip broken external skill source rather than breaking the entire agent session.
                }
            }

            return merged.Values.ToList();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                foreach (AgentSkillsSource source in _sources)
                {
                    try { source.Dispose(); }
                    catch { }
                }
            }

            base.Dispose(disposing);
        }
    }
}
