using System.Collections.Generic;
using System.Windows;
using System.Windows.Input;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Newtonsoft.Json.Linq;
using PCL;
using PCLCS;
using PCLCS.Loaders;
using static PCLLF.Native.Facade.Tests.BackupResourceChecks;

namespace PCLLF.Native.Facade.Tests;

internal static class BackupStorageChecks {
    private sealed class TestPreference : IBackupStoragePreference {
        internal string? Value;
        public string? Read() => Value;
        public void Write(string root, string? expected) {
            if (expected != Value) throw new IOException("Stale preference.");
            Value = root;
        }
    }

    internal static void Run(Scope scope) {
        var profileProperty=Native.Property(Native.Type("PCL.LocalGameData"),"TestRoot");
        var worldProperty=Native.Property(Native.Type("PCL.WorldBackups"),"TestRoot");
        var historyProperty=Native.Property(Native.Type("PCL.EnvironmentHistory"),"TestRoot");
        object? oldProfile=profileProperty.GetValue(null),oldWorld=worldProperty.GetValue(null),oldHistory=historyProperty.GetValue(null);
        string root=Path.Combine(scope.Root,"storage-location"),profile=Path.Combine(root,"profile"),target=Path.Combine(root,"selected-folder");
        Directory.CreateDirectory(profile);Directory.CreateDirectory(target);
        var loaderHost=(LegacyLoaderHost<ModLoader.LoaderBase,ModBase.LoadState,LauncherLoadingState>)Native.Field(typeof(ModLoader),"NativeLoaderHost").GetValue(null)!;
        Action oldRefresh=loaderHost.RefreshExtraDownload;int refreshes=0;
        // The fixture has no startup window. Observe and drain the genuine
        // combo's final UI notification before restoring its host callback.
        loaderHost.RefreshExtraDownload=()=>Interlocked.Increment(ref refreshes);
        try {
            profileProperty.SetValue(null,profile);worldProperty.SetValue(null,null);historyProperty.SetValue(null,null);
            PageSetupSystem page=new(); Native.Call(typeof(PageSetupSystem),"RefreshBackupStorage",page);
            var label=Part<System.Windows.Controls.TextBox>(page,"TextBackupStoragePath");var button=Part<System.Windows.Controls.Button>(page,"BtnBackupStorageChoose");
            Native.Check(label.Text==profile && label.IsReadOnly && button.Content?.ToString()=="更改" && button.IsEnabled,"Settings did not reuse the native path textbox and picker button.");
            int confirmations=0;
            Native.Set(page,"SelectBackupFolder",new Func<string>(()=>""));
            Native.Set(page,"ConfirmBackupMove",new Func<string,string,bool>((_,_)=>{confirmations++;return false;}));
            void Click()=>button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            Click();Native.Check(confirmations==0 && !File.Exists(Path.Combine(profile,"backup-storage.json")),"Canceled folder picker changed the location.");
            Native.Set(page,"SelectBackupFolder",new Func<string>(()=>target));Click();
            Native.Check(confirmations==1 && !File.Exists(Path.Combine(profile,"backup-storage.json")),"Rejected migration confirmation changed the location.");
            string? validationError=null;
            Native.Set(page,"ReportBackupStorageError",new Action<string>(message=>validationError=message));
            string occupied=Path.Combine(root,"occupied-target");Directory.CreateDirectory(occupied);Put(Path.Combine(occupied,"keep.txt"),"foreign");
            Native.Set(page,"SelectBackupFolder",new Func<string>(()=>occupied));Click();
            Native.Check(confirmations==1 && validationError?.Contains("空文件夹",StringComparison.Ordinal)==true && File.ReadAllText(Path.Combine(occupied,"keep.txt"))=="foreign",
                "Invalid destination opened migration confirmation or hid its actual reason.");
            validationError=null;Native.Set(page,"SelectBackupFolder",new Func<string>(()=>Path.GetPathRoot(root)!));Click();
            Native.Check(confirmations==1 && validationError?.Contains("根目录",StringComparison.Ordinal)==true,
                "Drive-root selection did not report the actionable preflight error.");
            string mc=Path.Combine(root,"minecraft"),version=Path.Combine(mc,"versions/example");
            var owner=Instance(version);string game=owner.PathIndie;
            Put(Path.Combine(game,"saves/World/level.dat"),"world-before-move");Put(Path.Combine(game,"mods/example.jar"),"mod-before-move");
            string worldId=Capture(game,"World");
            string historyId=(string)Native.Static("PCL.EnvironmentHistory","Capture",version,game,"before move",None,null,"")!;
            Put(Path.Combine(profile,"personal-options.json"),"personal-kept");
            var result=(BackupStorageMoveResult)Native.Static("PCL.BackupStorage","MoveTo",target,None,null,null)!;
            Native.Check(result.CleanupComplete && result.Files>0 && Points(game).Any(point=>(string?)point["id"]==worldId),"Actual world backups did not follow the committed selected root.");
            var history=(List<JObject>)Native.Static("PCL.EnvironmentHistory","Points",version)!;
            Native.Check(history.Any(point=>(string?)point["id"]==historyId) && new BackupStorageLocation(profile).Root==target,"History points or persisted storage root were lost.");
            string worldStore=(string)World("Store",game)!,historyStore=(string)Native.Static("PCL.EnvironmentHistory","Store",version)!;
            Native.Check(worldStore.StartsWith(Path.Combine(target,"world-backups"),StringComparison.OrdinalIgnoreCase) && historyStore.StartsWith(Path.Combine(target,"environment-history"),StringComparison.OrdinalIgnoreCase),"Engines still resolve their former default storage.");
            Native.Check(!Directory.Exists(Path.Combine(profile,"world-backups")) && !Directory.Exists(Path.Combine(profile,"environment-history")) && File.ReadAllText(Path.Combine(profile,"personal-options.json"))=="personal-kept","Migration retained old bulk data or moved unrelated personal settings.");
            Put(Path.Combine(game,"saves/World/level.dat"),"new-world");Restore(game,worldId);
            Native.Check(File.ReadAllText(Path.Combine(game,"saves/World/level.dat"))=="world-before-move","World restoration cannot consume the relocated archive.");
            Put(Path.Combine(game,"mods/example.jar"),"new-mod");
            Native.Static("PCL.EnvironmentHistory","Restore",version,game,mc,historyId,None,null,null);
            Native.Check(File.ReadAllText(Path.Combine(game,"mods/example.jar"))=="mod-before-move","Environment restoration cannot consume relocated content objects.");
            string next=Path.Combine(root,"second-choice");Directory.CreateDirectory(next);
            bool completed=false;BackupStorageMoveResult? asyncResult=null;Exception? asyncError=null;bool wasCanceled=false;
            var callback=new Action<BackupStorageMoveResult,Exception,bool>((r,e,c)=>{asyncResult=r;asyncError=e;wasCanceled=c;completed=true;});
            Native.Check((bool)Native.Static("PCL.BackupStorage","StartMove",next,callback)!,"Native storage file task did not start.");
            VisualAssetChecks.Pump(()=>completed && Volatile.Read(ref refreshes)>=1,"Storage migration did not complete through its actual loader/worker lifecycle.",30000);
            Native.Check(asyncError is null && !wasCanceled && asyncResult?.Root==next && !(bool)Native.Property(Native.Type("PCL.BackupStorage"),"IsChanging").GetValue(null)!,
                "Native storage file task failed or retained its global busy flag: "+asyncError);
            target=next;
            completed=false;asyncError=null;asyncResult=null;
            Native.Check((bool)Native.Static("PCL.BackupStorage","StartMove",occupied,callback)!,"Owned rejection task failed to start.");
            VisualAssetChecks.Pump(()=>completed && Volatile.Read(ref refreshes)>=2,"Rejected storage task did not finish.",30000);
            Native.Check(asyncError is IOException && asyncError.Message.Contains("空文件夹",StringComparison.Ordinal) && asyncResult is null && File.ReadAllText(Path.Combine(occupied,"keep.txt"))=="foreign" &&
                !(bool)Native.Property(Native.Type("PCL.BackupStorage"),"IsChanging").GetValue(null)!,
                "Native worker replaced the root validation error with its generic loader message or retained busy state.");
            Native.Call(typeof(PageSetupSystem),"RefreshBackupStorage",page);Native.Check(label.Text==target,"Settings did not refresh to the selected root.");
            string? preview=Environment.GetEnvironmentVariable("PCLLF_PERSONAL_OPTIONS_PREVIEW_DIR");
            if(!string.IsNullOrWhiteSpace(preview)) {
                Directory.CreateDirectory(preview);var stack=Part<StackPanel>(page,"PanMain");foreach(PCLLF.Wpf.Glass.GlassSurface card in stack.Children.OfType<PCLLF.Wpf.Glass.GlassSurface>())_=card.Child as TextBlock;
                page.Measure(new Size(850,650));page.Arrange(new Rect(0,0,850,650));page.UpdateLayout();
                RenderTargetBitmap bitmap=new(850,650,96,96,PixelFormats.Pbgra32);bitmap.Render(page);PngBitmapEncoder encoder=new();encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using FileStream file=File.Create(Path.Combine(preview,"backup-storage-settings.png"));encoder.Save(file);
            }
            string link = Path.Combine(root, "redirected"), empty = Path.Combine(root, "new-location");
            Directory.CreateDirectory(empty);
            var start = new System.Diagnostics.ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe")) {
                UseShellExecute = false, CreateNoWindow = true,
                ArgumentList = { "-NoProfile", "-NonInteractive", "-Command",
                    "New-Item -ItemType Junction -Path $env:LF_LINK -Target $env:LF_TARGET -ErrorAction Stop | Out-Null" }
            };
            start.Environment["LF_LINK"] = link;
            start.Environment["LF_TARGET"] = profile;
            using var child = System.Diagnostics.Process.Start(start)!;
            Native.Check(child.WaitForExit(15000) && child.ExitCode == 0, "Could not set up the redirected profile.");
            var factory = Native.Field(Native.Type("PCL.BackupStorage"), "PreferenceFactory");
            object? originalFactory = factory.GetValue(null);
            var pref = new TestPreference();
            try {
                factory.SetValue(null, new Func<IBackupStoragePreference>(() => pref));
                profileProperty.SetValue(null, link);
                Native.Call(typeof(PageSetupSystem), "RefreshBackupStorage", page);
                var open = Part<Button>(page, "BtnBackupStorageOpen");
                Native.Check(label.Text == link && !open.IsEnabled && button.IsEnabled, "Blocked path or recovery controls are incorrect.");
                bool accepted = false;
                int prompts = 0;
                validationError = null;
                Native.Set(page, "SelectBackupFolder", new Func<string>(() => empty));
                Native.Set(page, "ConfirmBackupRecovery", new Func<string, string, bool>((message, path) => {
                    Native.Check(message.Contains(link) && path == empty, "Recovery confirmation did not identify both paths.");
                    prompts++;
                    return accepted;
                }));
                Click();
                Native.Check(prompts == 1 && pref.Value is null, "Canceling recovery changed the location.");
                accepted = true;
                Click();
                VisualAssetChecks.Pump(() => label.Text == empty || validationError is not null, "Recovery did not complete.", 15000);
                Native.Check(pref.Value == empty && open.IsEnabled && validationError is null && prompts == 2,
                    "Failed to switch to the empty folder: " + validationError);
                Native.Static("PCL.WorldBackups", "RecoverBeforeLaunch", game, None);
                Native.Check(!Directory.EnumerateFileSystemEntries(empty).Any(), "Recovery copied old files.");
            } finally {
                factory.SetValue(null, originalFactory);
                profileProperty.SetValue(null, profile);
                Directory.Delete(link);
            }
        } finally {loaderHost.RefreshExtraDownload=oldRefresh;profileProperty.SetValue(null,oldProfile);worldProperty.SetValue(null,oldWorld);historyProperty.SetValue(null,oldHistory);}
        Console.WriteLine("PASS backup storage: real native settings button/picker cancellation, both actual engines relocate, persisted root, preserved personal settings and successful world/environment restoration from the chosen folder.");
    }
}
