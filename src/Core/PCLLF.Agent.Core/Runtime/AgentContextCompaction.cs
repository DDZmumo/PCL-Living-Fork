// SPDX-License-Identifier: MPL-2.0
using Microsoft.Agents.AI.Compaction;

namespace PCLLF.Agent.Core.Runtime;

internal static class AgentContextCompaction
{
    // Check the full configured window, including the output reserve. Compact tool results
    // first, then evict whole old turns. Keep the newest prompt and harness todo reminder.
    internal static CompactionStrategy Create(int window, long? reported = null)
    {
        int trigger = PclAgentOptions.CompactionThreshold(window);
        int target = (int)(window * .8);
        if (reported is long used)
        {
            // Provider tokenization can differ from the local index. Scale the target to
            // the observed ratio without adding totals from overlapping tool requests.
            int? localTarget = null;
            bool Reached(CompactionMessageIndex index)
            {
                localTarget ??= (int)(index.IncludedTokenCount * (double)target / used);
                return index.IncludedTokenCount <= localTarget;
            }
            return Pipeline(index => !Reached(index), Reached);
        }
        return Pipeline(index => index.IncludedTokenCount >= trigger, index => index.IncludedTokenCount <= target);
    }

    private static CompactionStrategy Pipeline(CompactionTrigger start, CompactionTrigger done) =>
        new PipelineCompactionStrategy([
            new ToolResultCompactionStrategy(start, minimumPreservedGroups: 3, target: done),
            new SlidingWindowCompactionStrategy(start, minimumPreservedTurns: 2, target: done)
        ]);
}
