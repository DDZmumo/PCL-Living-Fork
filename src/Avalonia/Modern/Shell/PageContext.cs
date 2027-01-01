// SPDX-License-Identifier: MPL-2.0

namespace PCLLF.Modern;

/// <summary>One workbench, one active document. Capture Token before awaiting a page operation.</summary>
internal sealed class PageContext(Workbench model, Action<Route> navigate) : IDisposable
{
    private readonly PageLifetime lifetime = new();
    internal Workbench Model => model;
    internal CancellationToken Token => lifetime.Token;
    internal void Begin() => lifetime.Begin(model.Lifetime.Token);
    internal void Go(Route route) => navigate(route);
    internal void Notify(string message) => model.Notify(message);
    public void Dispose() => lifetime.Dispose();
}
