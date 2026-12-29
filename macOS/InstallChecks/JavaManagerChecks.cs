// SPDX-License-Identifier: MPL-2.0
using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json.Linq;
using PCLCS;

namespace PCLLF.Mac;

internal static partial class Host {
    private sealed partial class Fixture {
        public JObject JavaIndex(byte[] archive,string? invalid = null) {
            const string id = "abd456789abcdef0123456789abcdef0";
            const string filename = "OpenJDK21U-jdk_aarch64_mac_hotspot_21.0.1_3.tar.gz";
            const string feed = "https://api.foojay.io/disco/v3.0/";
            const string url = "https://github.com/adoptium/temurin21-binaries/releases/download/jdk-21.0.1%2B3/"+filename;
            string sha = Convert.ToHexStringLower(SHA256.HashData(archive));
            var package = new {
                id, filename, major_version = 21, java_version = "21.0.1+3", operating_system = "macos", architecture = "aarch64",
                distribution = "temurin", archive_type = "tar.gz", package_type = "jdk", release_status = "ga",
                directly_downloadable = true, free_use_in_production = true, size = archive.Length
            };
            var wrong = JObject.FromObject(package);
            wrong["operating_system"] = "windows";
            wrong["id"] = "bbbb";
            Add(feed+"packages?version=21&latest=available&operating_system=macos&architecture=aarch64&archive_type=tar.gz"+
                "&release_status=ga&directly_downloadable=true&distro=temurin&package_type=jdk",
                JObject.FromObject(new { result = new[] { wrong,JObject.FromObject(package) } }).ToString());
            Add(feed+"ids/"+id,JObject.FromObject(new { result = new[] { new {
                filename, direct_download_uri = invalid == "url" ? url.Replace("adoptium/","other/") : url,
                checksum_type = "sha256", checksum = invalid == "hash" ? new string('a',64) : sha
            } } }).ToString());
            data[url] = archive;
            return JObject.FromObject(new {id,major=21,version=package.java_version,file=filename,distribution="temurin",
                architecture="arm64",packageType="jdk",size=archive.Length});
        }
    }

    private static byte[] JavaArchiveFixture(string? invalid = null) {
        using var bytes = new MemoryStream();
        using (var gzip = new GZipStream(bytes,CompressionMode.Compress,true))
        using (var tar = new TarWriter(gzip,leaveOpen:true)) {
            const string home = "jdk-21/Contents/Home/";
            void Add(string name,byte[] contents) {
                using var source = new MemoryStream(contents);
                var value = new PaxTarEntry(TarEntryType.RegularFile,name) { DataStream = source };
                value.Mode |= UnixFileMode.UserExecute;
                tar.WriteEntry(value);
            }
            var header = new byte[32];
            new byte[] {0xcf,0xfa,0xed,0xfe,12,0,0,1,0,0,0,0,2}.CopyTo(header,0);
            if (invalid == "intel") header[4] = 7;
            Add(home+"bin/java",header);
            Add(home+"bin/javac",header);
            string arch = invalid == "intel" ? "x86_64" : "aarch64";
            Add(home+"release",Encoding.UTF8.GetBytes($"JAVA_VERSION=\"21.0.1\"\nIMPLEMENTOR=\"Eclipse Adoptium\"\nOS_ARCH=\"{arch}\""));
            if (invalid == "duplicate") Add(home+"bin/java",header);
            if (invalid == "traversal") Add("../../outside",header);
            tar.WriteEntry(new PaxTarEntry(TarEntryType.SymbolicLink,home+"bin/alias") {
                LinkName = invalid == "link" ? "../../../../outside" : "../release"
            });
        }
        return bytes.ToArray();
    }

    private static async Task CheckJavaManager(string root,string java) {
        string folder = Directory.CreateDirectory(Under(root,"runtime-test")).FullName;
        var package = Server.JavaIndex(JavaArchiveFixture());
        var list = JObject.FromObject(await RuntimeCatalog(package,default));
        Require(list["packages"]!.Single().Value<string>("file") == package.Value<string>("file"),
            "Java catalog accepted a foreign operating system.");
        package["root"] = folder;
        package["action"] = "package";
        await Reject<IOException>(()=>InstallRuntime(package,default));
        package["approved"] = true;
        foreach (string defect in new[]{"url","hash","duplicate","intel","link","traversal"}) {
            var fixture = Server.JavaIndex(JavaArchiveFixture(defect),defect);
            package["size"] = fixture["size"];
            try {
                await InstallRuntime(package,default);
                throw new Exception("Unsafe Java release accepted: "+defect);
            } catch (Exception error) when (error is IOException or InvalidDataException) {}
            Require(!Directory.EnumerateFileSystemEntries(folder).Any(),"Failed Java publication leaked staging directory.");
        }
        package["size"] = Server.JavaIndex(JavaArchiveFixture())["size"];
        var install = JObject.FromObject(await InstallRuntime(package,default));
        var managed = ReadJava(install.Value<string>("path")!)!;
        Require(managed is {major:21,architecture:"arm64",packageType:"jdk",vendor:"Eclipse Adoptium"} &&
            new FileInfo(Path.Combine(Path.GetDirectoryName(managed.path)!,"alias")).LinkTarget == "../release",
            "Managed Java metadata or in-bundle symlink missing.");
        await Reject<IOException>(()=>InstallRuntime(package,default));
        var old = ReadJava(java)!;
        var request = new JObject { ["root"]=folder,["action"]="removal",["path"]=old.path,["stamp"]=old.stamp };
        await Reject<IOException>(()=>InstallRuntime(request,default));
        request["path"] = managed.path;
        await Reject<IOException>(()=>InstallRuntime(request,default));
        request["stamp"] = managed.stamp;
        var removal = JObject.FromObject(await InstallRuntime(request,default));
        Require(Path.GetDirectoryName(removal.Value<string>("path")) == folder && File.Exists(managed.path),
            "Removal preview must not delete anything.");
        var intel = new MacJava("/intel/bin/java","21.0.4",21,architecture:"x64");
        var newer = new MacJava("/new/bin/java","25.0.2",25);
        var order = new JObject {["javaPriority"]=new JArray(intel.path,newer.path,managed.path),["javaHidden"]=new JArray(old.path)};
        var sorted = OrderedJava([old,managed,intel,newer,managed],order);
        Require(sorted.Length == 3 && sorted[0] == intel && sorted[1] == newer &&
            SelectJava(sorted,null,21,null) == newer.path && SelectJava(sorted,null,21,null,forgeLike:true) == managed.path &&
            SelectJava(sorted,null,21,"0.16.14") == managed.path && SelectJava(sorted,java,21,null) == java,
            "Priority, direct Java pin, hidden list or loader constraints changed.");
        Console.WriteLine("PASS macOS JDK catalog, digest and archive checks, runtime priority, compatibility and bounded removal");
    }
}
