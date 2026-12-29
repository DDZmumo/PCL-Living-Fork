// SPDX-License-Identifier: MPL-2.0
using Newtonsoft.Json.Linq;

namespace PCLLF.Mac;

internal static partial class Host {
    // One short-lived child per step. Secrets travel only inside the existing
    // stdin/stdout pipes. Net disables redirects and cookies at the handler.
    static Task<object> Account(JObject input, CancellationToken token) =>
        input.Value<string>("provider") is "external" or "appearance"
            ? new AccountOperations(Net).Run(input,token)
            : new AccountClient(Net).Run(input,token);
}
