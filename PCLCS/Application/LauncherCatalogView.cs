// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
using System.Runtime.CompilerServices;

namespace PCLCS.Applications;

// A row carries display metadata only. JSON, credentials and writable configuration
// providers are deliberately absent. Each reader gets a fresh mutable McVersion.
internal sealed record InstancePresentation(
    MmcConfigurationContextStamp Identity, string CacheNamespace, string Info, string? Logo,
    int State, int DisplayType, bool Starred, bool Managed, McVersion? Version);

/// <summary>Lazy local models for the last committed folder list and ordered catalog.</summary>
public sealed class LauncherCatalogView<TInstance, TState, TCard, TFolder, TFolderKind>(
    InstanceSelectionApplicationService<TInstance> adapter)
    where TInstance : LegacyMcInstance<TInstance, TState, TCard>
    where TFolder : LegacyMinecraftFolder<TFolderKind>, new()
    where TState : struct, Enum where TCard : struct, Enum where TFolderKind : struct, Enum {
    private readonly ConditionalWeakTable<IReadOnlyList<LauncherFolder>, List<TFolder>> folders = new();
    private readonly ConditionalWeakTable<IReadOnlyList<LauncherCard>, Dictionary<TCard, List<TInstance>>> cards = new();

    public List<TFolder> Folders {
        get => folders.GetValue(adapter.Selection.Folders, rows => rows.Select(row => new TFolder {
            Location = row.Location, Name = row.Name, Type = LegacyMinecraftCodes.Value<TFolderKind>(row.Type)
        }).ToList());
        set {
            var rows = value.Select(folder => new LauncherFolder(folder.Location, folder.Name,
                LegacyMinecraftCodes.Number(folder.Type))).ToList().AsReadOnly();
            folders.Add(rows, value);
            adapter.Selection.StoreFolders(rows);
        }
    }

    public Dictionary<TCard, List<TInstance>> Cards {
        get => cards.GetValue(adapter.Selection.ReadSnapshot().Cards, rows => rows.ToDictionary(
            row => LegacyMinecraftCodes.Value<TCard>(row.Type),
            row => row.Instances.Select(item => adapter.Runtime.Resolve(item)!).ToList()));
        set {
            var rows = value.Select(group => new LauncherCard(LegacyMinecraftCodes.Number(group.Key),
                group.Value.Select(adapter.Runtime.Capture).ToList().AsReadOnly())).ToList().AsReadOnly();
            cards.Add(rows, value);
            adapter.Selection.StoreCards(rows);
        }
    }
}
