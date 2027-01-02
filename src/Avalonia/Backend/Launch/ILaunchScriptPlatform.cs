// SPDX-License-Identifier: MPL-2.0

namespace PCLLF.Desktop.Backend;

public interface ILaunchScriptPlatform
{
    string Extension => "bat";
    string LocateHost();
    void ValidateLocal(string path);
    string Render(string host, string key);
}
