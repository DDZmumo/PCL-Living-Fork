using System.Reflection;
using System.Runtime.Loader;
using System.Globalization;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text.Json;
using PCL;

// The release workflow accepts a dual-frontend bundle. Single-frontend
// validation requires an explicit selection and checks the missing side too.
if (args is ["--self-test-notice-metadata"])
{
    StartupNoticeMetadata.VerifyPolicy();
    BundleFrontends.VerifyLayoutPolicy();
    return 0;
}
string mode = "Both";
if (args is ["--frontends", var selected, ..])
{
    mode = selected;
    args = args[2..];
}
try
{
    if (args is ["--bridge", var bridge, var embedded]) {
        BridgePayload.Verify(bridge, embedded);
        args = [embedded];
    }
    bool startupSentinels = args is ["--startup-sentinels", _, _, _];
    if (args.Length != 1 && !startupSentinels)
        throw new ArgumentException("Use [--frontends ModernOnly|ClassicOnly|Both] followed by EXE, --bridge BRIDGE EXE, or --startup-sentinels EXE fixtureId seed.");
    string path = Path.GetFullPath(startupSentinels ? args[1] : args[0]);
    using FileStream file = new(path, FileMode.Open, FileAccess.Read, FileShare.Read);
    var identity = ModernBundleIdentity.ReadWithFiles(path, out var files);
    if (identity.AssemblyName != "LivingPCL" || identity.Product != "PCL Living Fork")
        throw new InvalidDataException("Not the normal LF native product.");
    using MemoryStream image = new(ModernBundleIdentity.ReadEntryAssembly(path, identity), writable: false);
    using PEReader pe = new(image);
    MetadataReader metadata = pe.GetMetadataReader();
    int token = pe.PEHeaders.CorHeader!.EntryPointTokenOrRelativeVirtualAddress;
    MethodDefinition main = metadata.GetMethodDefinition(MetadataTokens.MethodDefinitionHandle(token & 0xffffff));
    TypeDefinition entryType = metadata.GetTypeDefinition(main.GetDeclaringType());
    string name = metadata.GetString(entryType.Namespace) + "." + metadata.GetString(entryType.Name);
    string method = metadata.GetString(main.Name);
    if (name != "PCL.LauncherEntryPoint" || method != "Main")
        throw new InvalidDataException("Unexpected Windows host entry: " + name + "." + method);

    var frontends = BundleFrontends.Verify(path, mode, identity, files, metadata);
    var profile = frontends[0].Profile;
    var notice = StartupNoticeMetadata.Describe(profile.DisplayName, profile.Version, profile.BuildType,
        profile.Prerelease, profile.Prompt, profile.Notes);
    var startupModules = new Dictionary<string, byte[]>(StringComparer.Ordinal);
    foreach (string key in new[] { "PCLCS", "MeloongCore", "Newtonsoft.Json", "PCLLF.Wpf.Shared", "PCLLF.Platform.Windows" })
    {
        byte[] module = ModernBundleIdentity.ReadBundledAssembly(path, key + ".dll");
        if (module.Length < 1 || module.Length > 16 * 1024 * 1024)
            throw new InvalidDataException("Invalid bundled dependency: " + key);
        if (startupSentinels && key is ("PCLCS" or "MeloongCore" or "Newtonsoft.Json")) startupModules.Add(key, module);
    }

    string hash = Convert.ToHexStringLower(SHA256.HashData(file));
    if (startupSentinels)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Actual startup sentinel generation requires Windows; synthetic-only probes call the explicit private test seam.");
        Console.WriteLine(JsonSerializer.Serialize(StartupSentinels.Create(startupModules, args[2], args[3], hash, mode: mode)));
        return 0;
    }
    Console.WriteLine(JsonSerializer.Serialize(new
    {
        nativeIdentity = identity, entryType = name, entryMethod = method, physicalPath = path, sha256 = hash,
        versionBaseName = profile.Version, displayName = profile.DisplayName, registryFolder = profile.RegistryFolder,
        sourceBranch = profile.SourceBranch, versionCode = profile.VersionCode, buildType = profile.BuildType,
        startupNoticeTitle = notice.Title, startupNoticeStyle = notice.Style, startupNoticeSource = notice.Source,
        verifiedWpfKeys = frontends.SelectMany(ui => ui.WpfKeys).Distinct(StringComparer.Ordinal),
        mode, frontends = frontends.Select(ui => new { ui.Name, ui.Sha256, ui.WpfKeys, ui.PackAssets })
    }));
    return 0;
}
catch (Exception error)
{
    Console.Error.WriteLine(error.GetType().Name + ": " + error.Message);
    return 1;
}


// Test support, not a second settings engine. Encryption/identity/roundtrip use
// the exact Core + Shared bytes embedded in the already-validated native Main.
internal static class StartupSentinels {
 internal static object Create(Dictionary<string,byte[]> modules,string fixtureId,string seed,string nativeSha,Func<Assembly,object?>? readHardware=null,string mode="Both") {
  if(!Guid.TryParseExact(fixtureId,"N",out Guid owner) || owner.ToString("N")!=fixtureId || seed!="native-smoke-seed-"+fixtureId || nativeSha.Length!=64)throw new ArgumentException("Expected synthetic GUID-owned startup fixture inputs.");
  foreach(string name in new[]{"PCLCS","MeloongCore"})if(!modules.ContainsKey(name))throw new InvalidDataException("Actual crypto module missing: "+name);
  using var context=new StartupCoreContext(modules);
  Assembly shared=context.LoadExact("MeloongCore"),core=context.LoadExact("PCLCS");
  Type crypto=core.GetType("PCLCS.LegacySettingsCrypto",true)!;
  MethodInfo source=crypto.GetMethod("SourceIdentify",BindingFlags.Public|BindingFlags.Static,null,[typeof(string),typeof(string)],null)??throw new MissingMethodException("Actual SourceIdentify leaf changed.");
  MethodInfo encrypt=crypto.GetMethod("Encrypt",BindingFlags.Public|BindingFlags.Static,null,[typeof(string),typeof(string)],null)??throw new MissingMethodException("Actual Encrypt leaf changed.");
  MethodInfo decrypt=crypto.GetMethod("Decrypt",BindingFlags.Public|BindingFlags.Static,null,[typeof(string),typeof(string)],null)??throw new MissingMethodException("Actual Decrypt leaf changed.");
  string? hardware="Unknown";
  try {
   object? value=readHardware is null ? shared.GetType("MeloongCore.RegistryUtils",true)!.GetMethod("TryRead",BindingFlags.Public|BindingFlags.Static,null,[typeof(string),typeof(string),typeof(object)],null)!.Invoke(null,[@"HKEY_LOCAL_MACHINE\SYSTEM\HardwareConfig","LastConfig","Unknown"]) : readHardware(shared);
   hardware=Convert.ToString(value,CultureInfo.InvariantCulture);
  }catch { } // Same read-only hardware fallback as the real DeviceIdentify host.
  string identify=(string)source.Invoke(null,[hardware,seed])!;
  if(string.IsNullOrWhiteSpace(identify))throw new InvalidDataException("Actual source identity rejected the owned synthetic seed.");
  string Cipher(string plain) {
   string raw=(string)encrypt.Invoke(null,[plain,"PCL"+identify])!;
   if((string?)decrypt.Invoke(null,[raw,"PCL"+identify])!=plain)throw new InvalidDataException("Actual crypto leaf did not roundtrip its synthetic fixture input.");
   return raw;
  }
  var plain=new Dictionary<string,string>(StringComparer.Ordinal) {
   ["LoginMsJson"]="{}",["CacheMsOAuthRefresh"]="legacy-shadow-refresh-"+fixtureId,["CacheMsAccess"]="legacy-shadow-access-"+fixtureId,
   ["CacheMsProfileJson"]="{\"id\":\"00000000000000000000000000000001\",\"name\":\"SyntheticLegacy\"}",["CacheMsUuid"]="00000000000000000000000000000001",["CacheMsName"]="SyntheticLegacy",
   ["CacheMsV2Migrated"]="True",["CacheMsV2OAuthRefresh"]="v2-authoritative-refresh-"+fixtureId,["CacheMsV2Access"]="v2-authoritative-access-"+fixtureId,
   ["CacheMsV2ProfileJson"]="{\"id\":\"00000000000000000000000000000002\",\"name\":\"SyntheticCurrent\",\"future\":{\"keep\":true}}",["CacheMsV2Uuid"]="00000000000000000000000000000002",["CacheMsV2Name"]="SyntheticCurrent",["CacheMsV2Expires"]="9999999999"
  };
  var records=plain.Select(pair=>new {logicalName=pair.Key,physicalName=pair.Key+"_LF",kind="String",raw=pair.Key=="CacheMsV2Migrated"?pair.Value:Cipher(pair.Value)}).ToArray();
  return new {kind="PCLLF.NativeStartupSyntheticAccounts",schemaVersion=1,mode,fixtureId,seed,nativeSha256=nativeSha,coreSha256=Convert.ToHexString(SHA256.HashData(modules["PCLCS"])).ToLowerInvariant(),sharedSha256=Convert.ToHexString(SHA256.HashData(modules["MeloongCore"])).ToLowerInvariant(),records,scope="Synthetic-only data generated by actual bundled Core crypto; no Main/App/WPF or credential factory invoked. Hardware value and derived device identity are never returned."};
 }
 private sealed class StartupCoreContext : AssemblyLoadContext,IDisposable {
  private readonly Dictionary<string,byte[]> modules;
  internal StartupCoreContext(Dictionary<string,byte[]> modules):base("PclLfNativeStartupCrypto-"+Guid.NewGuid().ToString("N"),true){this.modules=modules;}
  internal Assembly LoadExact(string name) {Assembly result=LoadFromAssemblyName(new AssemblyName(name));if(result.GetName().Name!=name)throw new InvalidDataException("Unexpected actual crypto assembly identity.");return result;}
  protected override Assembly? Load(AssemblyName name) {if(name.Name is not null && modules.TryGetValue(name.Name,out byte[]? bytes)){using MemoryStream input=new(bytes,false);return LoadFromStream(input);}return null;}
  public void Dispose()=>Unload();
 }
}
