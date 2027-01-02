// SPDX-License-Identifier: MPL-2.0
using PCLCS;
using PCLLF.Desktop.Backend;

namespace PCLLF.Modern;

public partial class Workbench
{
    internal Func<Instance, MmcCommandReview, CancellationToken, Task<bool>>? ReviewManagedLaunch { get; set; }
}
