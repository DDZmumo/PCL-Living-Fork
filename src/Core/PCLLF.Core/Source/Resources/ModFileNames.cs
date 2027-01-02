// SPDX-License-Identifier: MPL-2.0
using System;

namespace PCLCS;

public static class ModFileNames {
    // Match one disabled suffix, like the loader. Interior markers are part of the name.
    public static string EnabledPath(string path) =>
        path.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase) ? path[..^9] :
        path.EndsWith(".old", StringComparison.OrdinalIgnoreCase) ? path[..^4] : path;
}
