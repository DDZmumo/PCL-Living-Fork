// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
#nullable disable
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
namespace PCLCS;
// Full LF declarations at 50b028da5fcad2226d74d901a41d8c43a249bfb2 (MPL-2.0 for PCLLF-original code).
// PCL/CE fixed-source provenance remains in Contracts; no CE policy imported.
public sealed partial class ModDependencyInspection<TContext,TMod,TDependency,TEdge,TIssue,TImpact,TReport,TOnlineProject,TOnlineDependency,TOnlineFile> {

        private static void ReadFabricMetadata(string Content, string RootPath, string MetadataPath, bool Enabled,
            bool Nested, TReport Report, List<TMod> Items, List<string> NestedJars)
        {
            var Json = global::Newtonsoft.Json.Linq.JObject.Parse(Content);
            global::System.String Schema = Json["schemaVersion"] is null ? ("0") : (Text(Json["schemaVersion"]));
            global::System.Boolean Supported = ((Schema == "0") || (Schema == "1"));
            if (((!(Supported)) && (Enabled)))
                Incomplete(Report, global::System.IO.Path.GetFileName(RootPath) + "：Fabric schemaVersion 未受支持，未推断其中的依赖声明。");
            foreach (var Name in (Schema == "0") ? (new[] { "requires", "recommends", "conflicts" }) : (new[] { "depends", "recommends", "suggests", "breaks", "conflicts" }))
            {
                if (((Json[Name] is not null && (!(Json[Name] is global::Newtonsoft.Json.Linq.JObject))) && (Enabled)))
                    Incomplete(Report, ((global::System.IO.Path.GetFileName(RootPath) + "：无法完整读取 ") + Name) + " 声明。");
            }
            var Item = NewMod(Json["id"], Json["name"], Json["version"], RootPath, MetadataPath, "Fabric", Enabled, Nested);
            if (Supported) Item.FabricSchema = Schema == "0" ? 0 : 1;
            Item.Side = ReadSide(Json[(Schema == "0") ? ("side") : ("environment")]);
            if (((Schema == "0") && (Item.Side == "universal")))
                Item.Side = "*";
            Item.IconPath = ReadIconPath(Json["icon"]);
            ReadDisplayOwnership(Item, Json["custom"] as global::Newtonsoft.Json.Linq.JObject, Json["contact"] as global::Newtonsoft.Json.Linq.JObject);
            foreach (var AliasId in (Schema == "1") ? (ArrayValues(Json["provides"])) : (global::System.Linq.Enumerable.Empty<JToken>()))
            {
                if ((AliasId.Type == global::Newtonsoft.Json.Linq.JTokenType.String))
                    Item.Provides[Text(AliasId)] = Item.Version;
            }
            if (Supported)
                ReadFabricDependencies(Item, Json, Schema == "0");
            Items.Add(Item);
            foreach (var Jar in (Schema == "1") ? (ArrayValues(Json["jars"])) : (global::System.Linq.Enumerable.Empty<JToken>()))
            {
                global::System.String EntryName = (Jar.Type == global::Newtonsoft.Json.Linq.JTokenType.Object) ? (Text(Jar["file"])) : ("");
                if (!string.IsNullOrEmpty(EntryName))
                    NestedJars.Add(EntryName);
            }
        }

        private static void ReadFabricDependencies(TMod Item, global::Newtonsoft.Json.Linq.JObject Json, global::System.Boolean LegacySchema = false)
        {
            var Kinds = (LegacySchema) ? (new global::System.Collections.Generic.Dictionary<global::System.String, ModDependencyKind>() { { "requires", ModDependencyKind.Required }, { "recommends", ModDependencyKind.Suggested }, { "conflicts", ModDependencyKind.Incompatible } }) : (new global::System.Collections.Generic.Dictionary<global::System.String, ModDependencyKind>() { { "depends", ModDependencyKind.Required }, { "recommends", ModDependencyKind.Recommended }, { "suggests", ModDependencyKind.Suggested }, { "breaks", ModDependencyKind.Incompatible }, { "conflicts", ModDependencyKind.Conflict } });
            foreach (var Pair in Kinds)
            {
                global::Newtonsoft.Json.Linq.JObject Values = Json[Pair.Key] as global::Newtonsoft.Json.Linq.JObject;
                if (Values is null)
                    continue;
                foreach (var Entry in Values.Properties())
                    Item.Dependencies.Add(new TDependency() { Id = CanonicalId(Entry.Name), Versions = Entry.Value.DeepClone(), KindValue = Pair.Value });
            }
        }
}
