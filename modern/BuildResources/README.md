# Native resource contract

Both WPF frontends embed the same five runtime payloads, `Custom`, `ForgeInstaller`, `Help`, `libwebp64`, and `Transformer`. Managed assemblies are supplied by the .NET dependency graph or the single-file bundle, with no second copy in `PCL.Resources`.

The version 2 schema pins the five byte-array keys/getters and records excluded managed keys. `ResourceManager` and `Culture` remain compatible. Native WPF pack assets are read from the real project and retain their separate inventory.

After building the Windows host with SDK 10, run the check for each installed frontend. The verifier selects its project by DLL name and confirms the compiled assembly identity.

```text
python modern/BuildResources/tests/Test-NativeResources.py --main desktop/Host/bin/Release/net10.0-windows/win-x64/PCLLF.Modern.dll
python modern/BuildResources/tests/Test-NativeResources.py --main desktop/Host/bin/Release/net10.0-windows/win-x64/PCLLF.Classic.dll
```

The test compares the five generated payloads with their embedded bytes and checks 15 real getter calls under three cultures. It reads the compiled WPF pack and verifies each non-XAML key and SHA-256 against the project inventory, including both forms of `Link` metadata. It also exercises vendor-only inputs and eight CLI rejection cases. On other platforms, use a compatible managed assembly with `--defer-windows-getters` to check bytes and metadata. The 15 Windows getter calls remain pending. Managed dependency identity and bundled bytes are checked separately by the native smoke/credential gates.
