using System;
using System.Collections.Generic;
using System.Linq;
using MeloongCore;
using Newtonsoft.Json.Linq;
using PCLCS;
using FileEngine = PCLCS.LocalResourceLoaderEngine<PCL.LocalResourceFile, PCL.ResourceProject, PCL.ResourceVersion>;

namespace PCL
{
    public static class LocalResourceLoaders
    {
        public static PCL.ModLoader.LoaderTask<string, List<PCL.LocalResourceFile>> LocalResourceLoader = new PCL.ModLoader.LoaderTask<string, List<PCL.LocalResourceFile>>("LocalResourceLoader", LocalResourceLoaders.LocalResourceFileLoad);
        public static PCL.ModLoader.LoaderTask<(List<PCL.LocalResourceFile> ModList, JObject Cache, McVersion Target), int> LocalResourceOnlineLoader = new PCL.ModLoader.LoaderTask<(List<PCL.LocalResourceFile> ModList, JObject Cache, McVersion Target), int>("LocalResourceOnlineLoader", LocalResourceLoaders.LocalResourceOnlineLoad);
        private readonly static FileEngine Engine = CreateResourceEngine();
        private static FileEngine CreateResourceEngine()
        {
            return new FileEngine(new LocalResourceLoaderHost<LocalResourceFile, ResourceProject, ResourceVersion>
            {
                ReadCompatibility = ReadCompatibility,
                CreateLocal = path => new LocalResourceFile(path),
                CreateProject = data => new ResourceProject(data),
                ReadVersion = ResourceVersion.FromPlatformJson,
                ProjectCache = () => ResourceProject.Cache,
                Request = (url, method, body, contentType) => ModDownload.DlModRequest(url, method, body, contentType),
                StartThread = (work, name) => ModBase.RunInNewThread(() => work(), name),
                TempPath = () => ModBase.PathTemp,
                DebugMode = () => ModBase.ModeDebug,
                CacheVersion = () => Versions.LocalModCacheVersion,
                CurrentVersion = () => LocalModPageRuntime.CurrentInstance?.Version,
                IsUpdatingFolder = path => PageInstanceMod.UpdatingInstanceModFolders.Contains(path),
                SetShowProgress = SetShowProgress,
                SetLoadText = SetLoadText,
                ReloadFolder = () => ModMain.FrmInstanceMod?.LoaderRun(ModLoader.LoaderFolderRunType.UpdateOnly),
                StartOnline = (mods, cache, target) => LocalResourceOnlineLoader.Start((mods, cache, target), IsForceRestart: true),
                IsUpdateFilter = () => ModMain.FrmInstanceMod?.Filter is PageInstanceMod.FilterType.CanUpdate or PageInstanceMod.FilterType.Duplicate,
                RefreshUi = () => ModBase.RunInUi(() => ModMain.FrmInstanceMod?.RefreshUI()),
                RefreshBars = () => ModBase.RunInUi(() => ModMain.FrmInstanceMod?.RefreshBars()),
                Info = message => Logger.Info(message),
                Warning = message => Logger.Warn(message),
                WarnQuiet = message => Logger.Warn(message, LogBehavior.None),
                Trace = message => Logger.Trace(message),
                Warn = (error, message) => Logger.Warn(error, message)
            });
        }

        private static LocalResourceCompatibilityContext ReadCompatibility()
        {
            var Target = LocalModPageRuntime.CurrentInstance;
            if (Target is null) return null;
            return new LocalResourceCompatibilityContext {
                Folder = System.IO.Path.Combine(Target.PathIndie, "mods"),
                Inspect = (Folder, Token) => PCL.ModDependencyInspector.Inspect(Folder, PCL.ModDependencyInspector.ContextForInstance(Target), Token),
                ReadIdsWithUpdate = (Folder, Token, afterUpdate) => {
                    var context = ModDependencyInspector.ContextForInstance(Target);
                    var report = afterUpdate
                        ? ModDependencyInspector.InspectForUpdate(Folder, context, Token)
                        : ModDependencyInspector.Inspect(Folder, context, Token);
                    return report.Mods.Where(mod => !mod.IsNested && !mod.IsBuiltin && !mod.IsMetadataOnly && !string.IsNullOrWhiteSpace(mod.Id))
                        .GroupBy(mod => MeloongCore.PathUtils.RemoveExtendedPrefix(mod.RootPath),StringComparer.OrdinalIgnoreCase)
                        .ToDictionary(group => group.Key,group => group.Select(mod => mod.Id).Distinct(StringComparer.Ordinal).ToArray(),StringComparer.OrdinalIgnoreCase);
                }
            };
        }

        private static void SetShowProgress(bool Value)
        {
            PCL.ModBase.RunInUiWait(() =>
            {
                if (PCL.ModMain.FrmInstanceMod is not null)
                    PCL.ModMain.FrmInstanceMod.SetLoadingProgress(Value);
            });
        }

        private static void SetLoadText(string Value)
        {
            PCL.ModBase.RunInUiWait(() =>
            {
                if (PCL.ModMain.FrmInstanceMod is not null)
                    PCL.ModMain.FrmInstanceMod.SetLoadingCaption(Value);
            });
        }

        private static void LocalResourceFileLoad(PCL.ModLoader.LoaderTask<string, List<PCL.LocalResourceFile>> Loader)
        {
            Engine.LoadFiles(new LocalResourceFileTask<LocalResourceFile>
            {
                CreateCancellationToken = Loader.CreateCancellationToken,
                Input = () => Loader.Input,
                IsCanceled = () => Loader.IsCanceled,
                SetOutput = value => Loader.Output = value
            });
        }

        private static void LocalResourceOnlineLoad(PCL.ModLoader.LoaderTask<(List<PCL.LocalResourceFile> ModList, JObject Cache, McVersion Target), int> Loader)
        {
            Engine.LoadOnline(new LocalResourceOnlineTask<PCL.LocalResourceFile> {
                Input = () => Loader.Input, OwnsSnapshot = true, Cancellation = Loader.CreateCancellationToken(),
                IsCanceled = () => Loader.IsCanceled, IsCanceledWithThread = Loader.IsCanceledWithThread
            });
        }
    }
}
