using System;
using PCLCS;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MeloongCore;
using MeloongCore.Extensions;
using Microsoft.VisualBasic.CompilerServices;
using PCLLF.Presentation.Controls;
using PCLLF.Presentation.Foundation;

namespace PCLLF.Presentation.Shell;

public sealed class MainHintHost<TKind> {
    public Func<ConcurrentQueue<MainHintData<TKind>>> Queue = null!;
    public Func<MainHintData<TKind>, bool> Deliver = null!;
    public Action DismissAll = null!;
}

public sealed class MainHintRuntime<TKind>(MainHintHost<TKind> host) {
    public void Enqueue(string? text, TKind type, bool log = true) =>
        host.Queue().Enqueue(new MainHintData<TKind> { Text = text ?? "", Type = type, Log = log });

    public void Tick() => LauncherHints.Drain(host.Queue(), host.Deliver, Environment.TickCount64);

    public void HideAll() => host.DismissAll();
}
