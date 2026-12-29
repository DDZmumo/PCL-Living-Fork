// SPDX-License-Identifier: MPL-2.0
using System.IO.Compression;
using Newtonsoft.Json.Linq;
using PCLCS;

namespace PCLLF.Mac;
internal static partial class Host {
    private static async Task CheckLauncherUpdates(string root) {
        Require(LauncherReleaseVersion.Compare("v1.4.0-pre.9","1.4.0-pre.11")<0 &&
                LauncherReleaseVersion.Compare("1.4.0","1.4.0-pre.99")>0 &&
                LauncherReleaseVersion.Compare("1.4.0.0","1.4.0")==0,"Launcher release order.");
        var offer=new JObject {
            ["tag_name"]="v2.1.1",["name"]="Release",
            ["assets"]=new JArray(new JObject {
                ["name"]="PCL-Living-Fork-2.1.1-win-x64.zip",["size"]=4096,
                ["digest"]="sha256:"+new string('1',64)
            })
        };
        LauncherOffer Read(bool preview=false)=>ParseLauncherReleases([offer],"1.8.4",preview,false).Single();
        Require(Read().payload==null,"Do not treat a Windows release as a Mac update.");
        string name="PCL-Living-Fork-2.1.1-macos-arm64.zip";
        var mac=(JObject)offer["assets"]![0]!;
        mac["name"]=name;
        mac["browser_download_url"]="https://example.invalid/"+name;
        Require(Read().payload==null,"Reject update from a foreign URL.");
        mac["browser_download_url"]="https://github.com/DDZmumo/PCL-Living-Fork/releases/download/v2.1.1/"+name;
        Require(Read() is {allowed:true,newer:true,payload:not null},"Match the ARM64 release asset.");
        offer["prerelease"]=true;
        Require(!Read().allowed && Read(true).allowed,"Filter the preview channel.");
        mac.Remove("digest");
        Require(Read(true).payload==null,"Do not install an unauthenticated asset suggestion.");
        async Task Unpack(string extra,int mode=0) {
            string working=Directory.CreateDirectory(Under(root,Guid.NewGuid().ToString("N"))).FullName;
            await using var archive=File.Open(Under(root,Guid.NewGuid().ToString("N")),FileMode.CreateNew,FileAccess.ReadWrite);
            using (var zip=new ZipArchive(archive,ZipArchiveMode.Create,true)) {
                byte[] arm=new byte[40];
                BitConverter.GetBytes(0xfeedfacfU).CopyTo(arm,0);
                BitConverter.GetBytes(0x0100000c).CopyTo(arm,4);
                BitConverter.GetBytes(2).CopyTo(arm,12);
                foreach (string file in new[] {"MacOS/Workbench","Resources/Core/WorkbenchCore"}) {
                    var entry=zip.CreateEntry("PCLLF.app/Contents/"+file);
                    entry.ExternalAttributes=unchecked((int)0x81ED0000);
                    using var data=entry.Open();
                    data.Write(arm);
                }
                var test=zip.CreateEntry("PCLLF.app/Contents/"+extra);
                test.ExternalAttributes=mode;
                using var payload=test.Open();payload.Write("payload"u8);
            }
            await ExtractLauncher(archive,working,default);
        }
        await Unpack("Info.plist");
        await Reject<IOException>(()=>Unpack("../../../bad"));
        await Reject<IOException>(()=>Unpack("macos/workbench"));
        await Reject<IOException>(()=>Unpack("Link",unchecked((int)0xa1ff0000)));
        Console.WriteLine("PASS 10 Mac updater channel, archive extraction, platform filtering, foreign URL, traversal, collision and symlink refusal");
    }
}
