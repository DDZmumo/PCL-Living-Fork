// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
#nullable disable
using System.Linq;
namespace PCLCS;
// Full LF declarations at 50b028da5fcad2226d74d901a41d8c43a249bfb2 (MPL-2.0 for PCLLF-original code).
// PCL/CE fixed-source provenance remains in Contracts; no CE policy imported.
public sealed partial class ModDependencyInspection<TContext,TMod,TDependency,TEdge,TIssue,TImpact,TReport,TOnlineProject,TOnlineDependency,TOnlineFile> {

        public static global::System.Boolean IsLegacyForge(TContext Context)
        {
            if ((Context is null || (!(Context.LoaderVersions.ContainsKey("forge")))))
                return false;
            return ((global::System.Text.RegularExpressions.Regex.IsMatch((Context.MinecraftVersion) ?? (""), @"^1\.(?:[0-9]|1[0-2])(?:\.|$)")) || (global::System.Text.RegularExpressions.Regex.IsMatch((Context.LoaderVersions["forge"]) ?? (""), @"^(?:[1-9]|1[0-4])\.")));
        }

        private static global::System.Boolean? NeoModernMetadata(TContext Context)
        {
            global::System.Version Version = (global::System.Version)null;
            if (((!(Context.LoaderVersions.ContainsKey("neoforge"))) || (!(global::System.Version.TryParse(Context.MinecraftVersion, out Version)))))
                return (global::System.Boolean?)(default(global::System.Boolean?));
            return ((Version) >= (new global::System.Version(1, 20, 5)));
        }
        private static global::System.Boolean LoaderAccepts(global::System.String Metadata, TContext Context, global::System.String DeclaredPlatform = "")
        {
            if (((!(Context.LoaderKnown)) || ((Context.LoaderVersions.Count) == (0))))
                return true;
            var Loaders = Context.LoaderVersions;
            switch ((Metadata ?? ""))
            {
                case "fabric.mod.json":
                    {
                        return ((Loaders.ContainsKey("fabricloader")) || (Loaders.ContainsKey("quilt_loader")));
                    }
                case "quilt.mod.json":
                    {
                        return Loaders.ContainsKey("quilt_loader");
                    }
                case "META-INF/neoforge.mods.toml":
                    {
                        return ((Loaders.ContainsKey("neoforge")) && (NeoModernMetadata(Context).GetValueOrDefault(true)));
                    }
                case "META-INF/mods.toml":
                    {
                        if ((DeclaredPlatform == "neoforge"))
                            return ((Loaders.ContainsKey("neoforge")) && (!(NeoModernMetadata(Context).GetValueOrDefault(false))));
                        if ((DeclaredPlatform == "forge"))
                            return (((((Loaders.ContainsKey("forge")) && (!(IsLegacyForge(Context)))))) || ((((Loaders.ContainsKey("neoforge")) && (Context.MinecraftVersion == "1.20.1")))));
                        return (((((Loaders.ContainsKey("forge")) && (!(IsLegacyForge(Context)))))) || ((((Loaders.ContainsKey("neoforge")) && (!(NeoModernMetadata(Context).GetValueOrDefault(false)))))));
                    }
                case "legacy":
                    {
                        return IsLegacyForge(Context);
                    }
                case "litemod.json":
                    {
                        return Loaders.ContainsKey("liteloader");
                    }

                default:
                    {
                        return true;
                    }
            }
        }

        public static global::System.String LoaderDisplay(TContext Context)
        {
            if (Context.LoaderVersions.ContainsKey("quilt_loader"))
                return "Quilt";
            if (Context.LoaderVersions.ContainsKey("fabricloader"))
                return "Fabric";
            if (Context.LoaderVersions.ContainsKey("neoforge"))
                return "NeoForge";
            if (Context.LoaderVersions.ContainsKey("forge"))
                return (IsLegacyForge(Context)) ? ("Forge（旧版）") : ("Forge");
            if (Context.LoaderVersions.ContainsKey("liteloader"))
                return "LiteLoader";
            return "当前加载器";
        }
        public static global::System.String RuntimeOwnerId(global::System.String Id, TContext Context)
        {
            switch (((Id) ?? ("") ?? ""))
            {
                case "javafml":
                case "lowcodefml":
                case "fml":
                case "FML":
                    {
                        return (Context.LoaderVersions.ContainsKey("neoforge")) ? ("neoforge") : ("forge");
                    }
                case "forge":
                case "neoforge":
                case "fabricloader":
                case "quilt_loader":
                case "liteloader":
                case "minecraft":
                case "java":
                    {
                        return Id;
                    }

                default:
                    {
                        return "";
                    }
            }
        }
        public static global::System.Boolean IsInternalLoaderId(global::System.String Id)
        {
            return new[] { "javafml", "lowcodefml", "fml", "FML" }.Contains((Id) ?? (""));
        }
        public static global::System.String RuntimeDisplayName(global::System.String Id)
        {
            switch ((Id ?? ""))
            {
                case "forge":
                    {
                        return "Forge";
                    }
                case "neoforge":
                    {
                        return "NeoForge";
                    }
                case "fabricloader":
                    {
                        return "Fabric Loader";
                    }
                case "quilt_loader":
                    {
                        return "Quilt Loader";
                    }
                case "liteloader":
                    {
                        return "LiteLoader";
                    }
                case "minecraft":
                    {
                        return "Minecraft";
                    }
                case "java":
                    {
                        return "Java";
                    }

                default:
                    {
                        return Id;
                    }
            }
        }
        public static global::System.String RequirementDisplay(TDependency Requirement, TContext Context)
        {
            if (((Requirement.Children.Count) > (0)))
                return (("(" + global::System.String.Join((Requirement.Join == "all") ? (" 且 ") : (" 或 "), Requirement.Children.Select(Child => RequirementDisplay(Child, Context)))) + ")");
            global::System.String Owner = RuntimeOwnerId(Requirement.Id, Context);
            if (string.IsNullOrEmpty(Owner))
                return Requirement.Display;
            if (IsInternalLoaderId(Requirement.Id))
                return (RuntimeDisplayName(Owner) + " 内置支持");
            return (RuntimeDisplayName(Owner) + Requirement.Display.Substring(((Requirement.Id) ?? ("")).Length));
        }
}
