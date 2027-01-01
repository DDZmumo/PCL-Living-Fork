# PCLLF Headless CLI

The headless executable provides a read-only command-line entry point without loading WPF.

## Local instance listing

```powershell
dotnet run --project PCLLF.Headless -c Release -- -game -list -workdir "D:\Minecraft"
dotnet run --project PCLLF.Headless -c Release -- -game -list -name "Fabric" -game-version 1.20.1
dotnet run --project PCLLF.Headless -c Release -- -game -list -json
```

`-workdir` is the Minecraft root folder and defaults to the current working directory. Listing supports name substring and exact game-version filters, plus `-page` and `-limit` (1-1000; default page 1, limit 20). JSON output uses a stable success/code/action/data envelope; errors include an error type and message. Paths are included in output and should be removed before sharing.

Global help and version options are `-help`/`-h` and `-version`/`-v`. `-json`, `-quiet`, and `-no-color` are also accepted.

The earlier read-only snapshot command remains available:

```powershell
dotnet run --project PCLLF.Headless -c Release -- scan --root "D:\Minecraft"
```

Starting instances, resource-center search, and downloads are not available in this CLI yet. The listing command intentionally does not alter launcher selection, configuration, caches, or files.
