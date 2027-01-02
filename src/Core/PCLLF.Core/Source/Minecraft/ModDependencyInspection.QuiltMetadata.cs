// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
#nullable disable
using System.Collections.Generic;
namespace PCLCS;
// Full LF declarations at 50b028da5fcad2226d74d901a41d8c43a249bfb2 (MPL-2.0 for PCLLF-original code).
// PCL/CE fixed-source provenance remains in Contracts; no CE policy imported.
public sealed partial class ModDependencyInspection<TContext,TMod,TDependency,TEdge,TIssue,TImpact,TReport,TOnlineProject,TOnlineDependency,TOnlineFile> {

        private static void ReadQuiltMetadata(string Content, string RootPath, string MetadataPath, bool Enabled,
            bool Nested, TReport Report, List<TMod> Items, List<string> NestedJars)
        {
            var Json = global::Newtonsoft.Json.Linq.JObject.Parse(Content);
            global::Newtonsoft.Json.Linq.JObject Loader = Json["quilt_loader"] as global::Newtonsoft.Json.Linq.JObject;
            if (Loader is null)
                throw new global::System.FormatException("缺少 quilt_loader");
            if (((Text(Json["schema_version"]) != "1") && (Enabled)))
                Incomplete(Report, global::System.IO.Path.GetFileName(RootPath) + "：Quilt 元数据并非受支持的 schema_version 1。");
            foreach (var Name in new[] { "depends", "breaks", "provides", "jars" })
            {
                if (((Loader[Name] is not null && (!(Loader[Name] is global::Newtonsoft.Json.Linq.JArray))) && (Enabled)))
                    Incomplete(Report, ((global::System.IO.Path.GetFileName(RootPath) + "：无法完整读取 ") + Name) + " 声明。");
            }
            var Item = NewMod(Loader["id"], Loader["metadata"]?["name"], Loader["version"], RootPath, MetadataPath, "Quilt", Enabled, Nested);
            Item.Group = Text(Loader["group"]);
            Item.IconPath = ReadIconPath(Loader["metadata"]?["icon"]);
            ReadDisplayOwnership(Item, Json, Loader["metadata"]?["contact"] as global::Newtonsoft.Json.Linq.JObject);
            Item.Side = ReadSide(Json["minecraft"]?["environment"]);
            foreach (var AliasValue in ArrayValues(Loader["provides"]))
            {
                global::System.String AliasId = (AliasValue.Type == global::Newtonsoft.Json.Linq.JTokenType.String) ? (Text(AliasValue)) : (Text(AliasValue["id"]));
                if (string.IsNullOrEmpty(AliasId))
                    continue;
                global::System.String AliasVersion = ((AliasValue.Type == global::Newtonsoft.Json.Linq.JTokenType.Object) && AliasValue["version"] is not null) ? (Text(AliasValue["version"])) : (Item.Version);
                Item.Provides[AliasId] = AliasVersion;
                if (((!(AliasId.Contains(":"))) && !string.IsNullOrEmpty(Item.Group)))
                    Item.Provides[(Item.Group + ":") + AliasId] = AliasVersion;
                if (AliasId.Contains(":"))
                    Item.Provides[AliasId.Substring((AliasId.LastIndexOf(':')) + (1))] = AliasVersion;
            }
            foreach (var Value in ArrayValues(Loader["depends"]))
                Item.Dependencies.Add(ReadQuiltDependency(Value, ModDependencyKind.Required, true));
            foreach (var Value in ArrayValues(Loader["breaks"]))
                Item.Dependencies.Add(ReadQuiltDependency(Value, ModDependencyKind.Incompatible, false));
            Items.Add(Item);
            foreach (var Jar in ArrayValues(Loader["jars"]))
            {
                if ((Jar.Type == global::Newtonsoft.Json.Linq.JTokenType.String))
                    NestedJars.Add(Text(Jar));
            }
        }

        private static TDependency ReadQuiltDependency(global::Newtonsoft.Json.Linq.JToken Value, ModDependencyKind Kind, global::System.Boolean Any)
        {
            var Result = new TDependency() { KindValue = Kind, Join = (Any) ? ("any") : ("all"), Syntax = "quilt" };
            if (Value is global::Newtonsoft.Json.Linq.JArray)
            {
                foreach (var Child in ((global::Newtonsoft.Json.Linq.JArray)(Value)))
                    Result.Children.Add(ReadQuiltDependency(Child, Kind, Any));
                Result.IsUnknown = ((Result.Children.Count) == (0));
            }
            else if ((Value.Type == global::Newtonsoft.Json.Linq.JTokenType.String))
            {
                Result.Id = CanonicalId(Text(Value));
            }
            else if (Value is global::Newtonsoft.Json.Linq.JObject)
            {
                Result.Id = CanonicalId(Text(Value["id"]));
                Result.Versions = (Value["versions"]?.DeepClone()) ?? (new global::Newtonsoft.Json.Linq.JValue("*"));
                Result.Reason = Text(Value["reason"]);
                if (Text(Value["optional"]).Equals("true", global::System.StringComparison.OrdinalIgnoreCase))
                {
                    Result.KindValue = ModDependencyKind.Optional;
                    Result.EnforceWhenPresent = true;
                }
                if (Value["unless"] is not null)
                    Result.Unless = ReadQuiltDependency(Value["unless"], ModDependencyKind.Required, true);
            }
            else
            {
                Result.IsUnknown = true;
            }
            if ((((Result.Children.Count) == (0)) && (global::System.String.IsNullOrEmpty(Result.Id))))
                Result.IsUnknown = true;
            return Result;
        }
}
