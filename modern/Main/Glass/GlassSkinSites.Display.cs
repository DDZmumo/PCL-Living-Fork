// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using PCLLF.Presentation.Launch;

namespace PCL;

/// <summary>Only the names and identities needed to draw the current site and its role cards.</summary>
internal sealed class SkinSiteDisplay
{
    private sealed record Account(string Username, (string Id, string Name)[] Profiles);
    private readonly Account[] _accounts;
    private readonly string _username;
    internal string SiteName { get; }
    internal string Server { get; }
    internal string ProfileId { get; }
    internal string ProfileName { get; }
    internal string Key { get; }
    internal LegacySkinRequest Request => new(ProfileName, ProfileId, Server, UsesSkinSite: true);

    internal SkinSiteDisplay(SkinSiteCharacter selected)
    {
        SiteName = selected.Site.Name;
        Server = selected.Site.Server;
        _username = selected.Account.Username;
        ProfileId = selected.Profile.Id;
        ProfileName = selected.Profile.Name;
        Key = selected.Key;
        _accounts = ReadAccounts(selected.Site);
    }

    private static Account[] ReadAccounts(SkinSite site) => site.Accounts.Select(account =>
        new Account(account.Username, account.Profiles.Select(profile => (profile.Id, profile.Name)).ToArray())).ToArray();

    internal static SkinSite CopyForDisplay(SkinSite source) =>
        BuildSite(source.Name, source.Server, source.Register, ReadAccounts(source));

    private static SkinSite BuildSite(string name, string server, string register, Account[] accounts) => new() {
        Name = name, Server = server, Register = register,
        Accounts = accounts.Select(account => new SkinSiteAccount {
            Username = account.Username,
            Profiles = account.Profiles.Select(profile => new SkinSiteProfile { Id = profile.Id, Name = profile.Name }).ToList()
        }).ToList()
    };

    // Build a detached, credential-free copy only when constructing cards. UseCharacter resolves
    // the requested identity against the current store before it starts authentication.
    internal SkinSite ToSite() => BuildSite(SiteName, Server, "", _accounts);
    internal SkinSiteCharacter ToCharacter() => GlassSkinSites.Characters(ToSite())
        .First(role => role.Account.Username == _username && role.Profile.Id == ProfileId);
}

internal static partial class GlassSkinSites
{
    // Settings owns the source strings. A display cache must never extend the lifetime of the
    // serialized passwords and tokens, or retain mutable account objects used by login and save.
    private sealed record DisplayCache(WeakReference<string> Sites, WeakReference<string> Selection,
        InstanceLogin Login, SkinSiteDisplay? Character);
    private static volatile DisplayCache? _display;

    internal static SkinSiteDisplay? CurrentForDisplay()
    {
        if (!IsActive) { _display = null; return null; }
        string json = Settings.Get<string>("LfSkinSites");
        string selection = Settings.Get<string>("LfSkinSiteSelection");
        var login = InstanceLogin.Active;
        if (_display is { } cached && cached.Login == login &&
            cached.Sites.TryGetTarget(out var sites) && sites == json &&
            cached.Selection.TryGetTarget(out var saved) && saved == selection) return cached.Character;

        SkinSiteDisplay? result = null;
        try {
            if (ResolveSelected(ParseSites(json), login, selection) is { } selected)
                result = new SkinSiteDisplay(selected);
        } catch (JsonException) { /* Invalid settings have no displayable role. */ }
        _display = new(new(json), new(selection), login, result);
        return result;
    }

    private static List<SkinSite> ParseSites(string json) =>
        string.IsNullOrWhiteSpace(json) ? new() : JsonConvert.DeserializeObject<List<SkinSite>>(json) ?? new();

    private static SkinSiteCharacter? ResolveSelected(List<SkinSite> sites, InstanceLogin login, string selection)
    {
        var selected = selection.Length == 0 ? null : JsonConvert.DeserializeObject<Selection>(selection);
        return login.ResolveSite(sites, selected == null ? null : Find(sites, selected));
    }
}
