using System.Text.Json;
using PCL;
try {
 bool neuro = args is ["--neuro-slim", _];
 if (!neuro && args.Length != 1) throw new ArgumentException("Provide [--neuro-slim] and the native payload path.");
 string path = args[^1];
 using var bundle = neuro ? File.OpenRead(path) : null;
 var identity = ModernBundleIdentity.Read(path);
 if (!ModernBundleIdentity.IsLivingExecutable(path,"PCL Living Fork")) throw new InvalidDataException("Not a supported genuine LF native payload: "+JsonSerializer.Serialize(identity));
 if (bundle != null) NeuroSlimChecks.Verify(bundle, identity.HeaderOffset);
 Console.WriteLine(JsonSerializer.Serialize(identity));
 return 0;
} catch(Exception error) {Console.Error.WriteLine(error.GetType().Name+": "+error.Message);return 1;}
