// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
using System;
using System.Runtime.CompilerServices;

namespace PCLCS.Applications;

public interface IInstanceSelectionApplicationService<TInstance> where TInstance : class {
    InstanceSelectionSnapshot<TInstance> ReadSnapshot();
    bool Select(TInstance? instance);
    bool SelectFolder(string folder);
    event Action? Changed;
}

/// <summary>Projects the current immutable identity into this adapter's model type, never the previous shell's type.</summary>
public sealed class InstanceSelectionRuntimeState<TInstance> where TInstance : class {
    private readonly InstanceSelectionApplicationCommands<TInstance> commands;
    private readonly ConditionalWeakTable<LauncherInstance, TInstance> models = new();
    private string? localFolder;
    private TInstance? localInstance;

    internal InstanceSelectionRuntimeState(InstanceSelectionApplicationCommands<TInstance> commands) => this.commands = commands;
    private LauncherSelection? Selection => commands.Session?.Invoke().Selection;
    public string? FolderCache {
        get => Selection is { } selection ? selection.ReadSnapshot().FolderCache : localFolder;
        set {
            if (Selection is { } selection) selection.StoreFolder(value, remember: true);
            else localFolder = value;
        }
    }
    public TInstance? Instance {
        get => Selection is { } selection ? Resolve(selection.ReadSnapshot().Selected) : localInstance;
        set {
            if (Selection is not { } selection) { localInstance = value; return; }
            var snapshot = selection.ReadSnapshot();
            if (snapshot.Selected == null && value == null || snapshot.Selected != null &&
                models.TryGetValue(snapshot.Selected, out var previous) && ReferenceEquals(previous, value)) return;
            // Keep the selected item identical to its catalog row in both adapters.
            var selected = value == null ? null : snapshot.Cards.SelectMany(card => card.Instances)
                .FirstOrDefault(row => models.TryGetValue(row, out var model) && ReferenceEquals(model, value)) ?? Capture(value);
            selection.StoreInstance(selected);
        }
    }

    internal TInstance? Resolve(LauncherInstance? value) =>
        value is null ? null : models.GetValue(value, row => commands.Restore!(row));
    internal LauncherInstance Capture(TInstance value) {
        // A filtered list (for example after deleting a different version) can reuse
        // the selected model. Its peer must continue to resolve that exact row.
        if (Selection?.ReadSnapshot().Selected is { } selected &&
            models.TryGetValue(selected, out var model) && ReferenceEquals(model, value)) return selected;
        var row = commands.Capture!(value);
        models.Add(row, value);
        return row;
    }
}

public sealed class InstanceSelectionApplicationCommands<TInstance> where TInstance : class {
    // Resolve the session lazily, after the desktop host has bound both composition roots.
    public Func<LauncherSession>? Session;
    public Func<ShellKind?>? Shell;
    public Func<TInstance, LauncherInstance>? Capture;
    public Func<LauncherInstance, TInstance>? Restore;
    public Func<TInstance?, bool> CanSelect = null!;
    public Func<bool>? CanChangeFolder;
    public Func<string> ReadFolder = null!;
    public Action<string> SetFolder = null!;
    public Action<TInstance?> ApplySelection = null!;
}

public sealed class InstanceSelectionApplicationService<TInstance> : IInstanceSelectionApplicationService<TInstance> where TInstance : class {
    private readonly InstanceSelectionApplicationCommands<TInstance> commands;
    private event Action? localChanged;
    public InstanceSelectionApplicationService(InstanceSelectionApplicationCommands<TInstance> commands) {
        if (commands.Session != null && (commands.Capture == null || commands.Restore == null))
            throw new ArgumentException("A shared selection requires local model adapters.", nameof(commands));
        this.commands = commands;
        Runtime = new(commands);
    }
    [Newtonsoft.Json.JsonIgnore]
    public InstanceSelectionRuntimeState<TInstance> Runtime { get; }
    internal LauncherSelection Selection => commands.Session!().Selection;
    public event Action? Changed {
        add { if (commands.Session == null) localChanged += value; else Selection.Changed += value; }
        remove { if (commands.Session == null) localChanged -= value; else Selection.Changed -= value; }
    }

    public InstanceSelectionSnapshot<TInstance> ReadSnapshot() {
        if (commands.Session == null) return new(commands.ReadFolder(), Runtime.Instance);
        var snapshot = Selection.ReadSnapshot();
        if (snapshot.Folder == null) {
            ObserveFolder(commands.ReadFolder());
            snapshot = Selection.ReadSnapshot();
        }
        return new(snapshot.Folder ?? "", Runtime.Resolve(snapshot.Selected));
    }

    // Resolve a scan result without changing the live selection or notifying a UI.
    // The catalog supplies valid candidates in display order and owns the group semantics.
    internal static InstanceSelectionSnapshot<TInstance> ResolveCatalog(string folder, string? saved,
        IEnumerable<(TInstance Item, string Name, bool CanBeDefault)> candidates) {
        TInstance? fallback = null;
        foreach (var (item, name, canBeDefault) in candidates) {
            if (!string.IsNullOrEmpty(saved) && name == saved) return new(folder, item);
            if (!canBeDefault || fallback != null) continue;
            fallback = item;
            if (string.IsNullOrEmpty(saved)) break;
        }
        return new(folder, fallback);
    }

    private bool CanPublish() => commands.Session?.Invoke() is not { } session ||
        !session.IsSwitching && (commands.Shell?.Invoke() is not { } shell || session.ActiveShell == shell);

    // A row still mounted from the previous folder must not write its name into the new PCL.ini.
    private static bool InCurrentFolder(string path, string? folder) =>
        string.IsNullOrEmpty(folder) || LauncherSelection.ContainsVersion(folder, path);

    // Run before evaluating PathIndie: its legacy migration can write instance settings.
    public bool CanLaunchFromCurrentFolder(string version) =>
        CanPublish() && commands.Session?.Invoke().Selection.IsPublishing != true &&
        LauncherSelection.ContainsVersion(commands.ReadFolder(), version);

    private bool CanSelect(TInstance? value, bool changingFolder = false) {
        if (!CanPublish()) return false;
        if (commands.Session?.Invoke() is { } session) {
            var current = session.Selection.ReadSnapshot();
            if (session.Launching != null || session.IsCleaning || session.Instances.BlocksNavigation(current.InstancePath)) return false;
            if (!changingFolder && value != null) {
                var path = commands.Capture!(value).Path;
                if (session.Instances.BlocksNavigation(path) || !InCurrentFolder(path, commands.ReadFolder())) return false;
            }
        }
        return commands.CanSelect(value);
    }

    public bool Select(TInstance? instance) {
        return Apply(instance, () => CanSelect(instance));
    }

    public bool SelectFolder(string folder) {
        bool Accepted() => CanPublish() && CanSelect(Runtime.Instance, changingFolder: true) && commands.CanChangeFolder?.Invoke() != false;
        if (commands.Session == null) {
            if (!Accepted()) return false;
            string previous = commands.ReadFolder();
            commands.SetFolder(folder);
            if (previous != commands.ReadFolder()) localChanged?.Invoke();
            return true;
        }
        return Selection.TryChange(() => {
            commands.SetFolder(folder);
            ObserveFolder(commands.ReadFolder());
        }, Accepted);
    }

    /// <summary>Compatibility updates can refresh a running launch's catalog, but cannot replace its pinned target.</summary>
    public bool ApplyLegacySelection(TInstance? instance) => Apply(instance, () => CanPublish() &&
        (instance == null || commands.Session == null || InCurrentFolder(commands.Capture!(instance).Path, commands.ReadFolder())));

    private bool Apply(TInstance? instance, Func<bool> accept) {
        if (commands.Session == null) {
            if (!accept()) return false;
            var previous = Runtime.Instance;
            commands.ApplySelection(instance);
            if (!ReferenceEquals(previous, Runtime.Instance)) localChanged?.Invoke();
            return true;
        }
        return Selection.TryChange(() => {
            if (ReferenceEquals(Runtime.Instance, instance)) return;
            ObserveFolder(commands.ReadFolder());
            commands.ApplySelection(instance);
        }, accept);
    }

    internal void ObserveFolder(string folder) {
        if (commands.Session != null && CanPublish() && Selection.ReadSnapshot().Folder != folder)
            Selection.StoreFolder(folder, remember: false);
    }

    /// <summary>Stage adapter side effects until persistence has succeeded, including a folder scan's choice.</summary>
    public void AfterCommit(Action callback) {
        if (commands.Session == null) callback();
        else Selection.AfterCommit(callback);
    }

    public TInstance? PrepareHandoff() {
        Selection.InvalidateScans();
        return Runtime.Instance;
    }

    internal LauncherSelection.FolderScan? BeginFolderScan() =>
        CanPublish() ? Selection.BeginFolderScan(CanPublish) : null;

    public LauncherSelection.CatalogScan? BeginScan(string folder) {
        if (!CanPublish()) return null;
        ObserveFolder(commands.ReadFolder());
        return Selection.BeginScan(folder, CanPublish);
    }
}
