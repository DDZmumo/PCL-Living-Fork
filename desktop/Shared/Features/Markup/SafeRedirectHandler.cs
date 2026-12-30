// SPDX-License-Identifier: MPL-2.0
using System;
using System.Net.Http;

namespace PCL;

// Preserve the SDK-facing Main names. The portable network layer owns the actual policy.
internal sealed class SafeRedirectHandler(HttpMessageHandler transport) : PCLCS.Network.SafeRedirectHandler(transport);

internal sealed partial class BuildCredentials
{
    internal static bool IsCurseForgeRequest(Uri address) => PCLCS.Network.SafeRedirectHandler.IsCurseForgeRequest(address);
}
