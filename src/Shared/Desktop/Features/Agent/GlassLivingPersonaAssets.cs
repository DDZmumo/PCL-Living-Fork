// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

#nullable enable
using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace PCL;

/// <summary>
/// Embedded Living (予生) persona artwork resources and crisp WPF visual factories
/// shared across LivingAgent chat, settings, and crash diagnosis surfaces.
/// </summary>
internal static class GlassLivingPersonaAssets
{
    internal const string DefaultGreeting = "人！LivingAgent来帮你啦！";

    private static readonly Lazy<BitmapSource?> AvatarLazy = new(() => Load("LivingAvatar.png"));
    private static readonly Lazy<BitmapSource?> PeekLazy = new(() => Load("LivingPeek.png"));
    private static readonly Lazy<BitmapSource?> PeekPoutLazy = new(() => Load("LivingPeekPout.png"));
    private static readonly Lazy<BitmapSource?> PeekAngryLazy = new(() => Load("LivingPeekAngry.png"));
    private static readonly Lazy<BitmapSource?> ThinkingLazy = new(() => Load("LivingThinking.png"));
    private static readonly Lazy<BitmapSource?> DiagnoseLazy = new(() => Load("LivingDiagnose.png"));

    private static readonly string[] PoutLines =
    [
        "喂，戳我干嘛啦！",
        "唔，别老戳予生的呆毛呀！",
        "人！有问题请在下面打字啦！",
        "再戳发卡就要歪掉啦！",
        "别闹嘛，输入框就在下面呢！",
        "戳来戳去的，很痒的呀！",
        "我又不是按钮，点我也启动不了游戏啦！",
        "唔，头发都要被你戳乱了啦！",
        "人，你是不是很闲呀？",
        "别点我啦，去点启动游戏嘛！",
        "哼，才不是给你当解压玩具的呢！",
        "喂喂，手不要乱戳人家脸呀！",
        "明明下面就能打字，偏要戳我！",
        "别戳啦，予生还要帮你看模组呢！",
        "唔，再点我就把呆毛藏起来啦！",
        "好不容易才探出头的，别戳回去嘛！",
        "人！你这样戳，我是不会给糖吃的哦！",
        "模组还没装完吧，怎么光顾着戳我呀？",
        "哼，就知道欺负探头出来的予生！",
        "别点啦，鼠标左键都要被按坏了呢！",
        "哎呀，轻轻的也不行啦！",
        "问问题可以，戳脸不可以呀！",
        "我帮你修崩溃，你居然戳我玩！",
        "唔，真拿你没办法，快去打字啦！",
        "别老拿光标在我面前晃呀晃的！",
        "人，再这样我就不理你一分钟啦！",
        "戳我一下，等会儿查日志多收一颗钻石哦！",
        "哼，看在你挺可爱的份上，这次就算啦！",
        "发带都被你戳得晃来晃去啦！",
        "喂，我是助手，不是敲木鱼的木鱼啦！"
    ];

    private static readonly string[] AngryLines =
    [
        "够了啦！不准再戳予生了！",
        "人！你真的把予生戳生气啦！",
        "都说了别戳了嘛，手拿开啦！",
        "再点一下，我就缩回输入框后面了哦！",
        "气死我啦！头发全乱套了！",
        "喂！你把予生当成点击器了吗！",
        "停手停手！再戳就要罢工了啦！",
        "不理你了！有报错你自己看日志去！",
        "哼！真讨厌，一直点一直点的！",
        "警告！再戳就把游戏内存改成 1MB 哦！",
        "好烦好烦！别再戳我的脸啦！",
        "人！你今天是不是专门来逗我的！",
        "呜哇，发卡都歪了，快赔我！",
        "不干啦！予生现在宣布休假五秒钟！",
        "再点就把你最爱的整合包藏起来哦！",
        "都点这么多次了，你手指不累吗！",
        "气鼓鼓！快给我去下面好好提问啦！",
        "喂！尊重一下正在值班的 LivingAgent！",
        "再戳我就把你的光标没收掉啦！",
        "哼，记在小本本上了，等会儿算账！",
        "别点啦别点啦！脑袋都要晕了啦！",
        "人！我数到三，快把鼠标移开！",
        "真生气了哦！哄不好的那种！",
        "下次崩溃别叫予生帮忙了啦，哼！",
        "讨厌！一直戳，一点都不让人省心！",
        "停！再戳一下我就要炸毛给你看了！",
        "不行了不行了，腮帮子都要气圆啦！",
        "再点一下，今晚方块全给你摆歪哦！"
    ];

    private static readonly Queue<string> PoutBag = new();
    private static readonly Queue<string> AngryBag = new();
    private static string? _lastPoutLine;
    private static string? _lastAngryLine;

    internal static BitmapSource? Avatar => AvatarLazy.Value;
    internal static BitmapSource? Peek => PeekLazy.Value;
    internal static BitmapSource? PeekPout => PeekPoutLazy.Value;
    internal static BitmapSource? PeekAngry => PeekAngryLazy.Value;
    internal static BitmapSource? Thinking => ThinkingLazy.Value;
    internal static BitmapSource? Diagnose => DiagnoseLazy.Value;

    internal static bool IsEnabled => LauncherAgentConfigStore.Current.ShowAssistantPersonaVisuals;

    internal static string NextPoutLine() => NextFromBag(PoutLines, PoutBag, ref _lastPoutLine);

    internal static string NextAngryLine() => NextFromBag(AngryLines, AngryBag, ref _lastAngryLine);

    private static string NextFromBag(string[] pool, Queue<string> bag, ref string? last)
    {
        if (bag.Count == 0)
        {
            var indices = new int[pool.Length];
            for (int i = 0; i < indices.Length; i++) indices[i] = i;
            for (int i = indices.Length - 1; i > 0; i--)
            {
                int j = Random.Shared.Next(i + 1);
                (indices[i], indices[j]) = (indices[j], indices[i]);
            }
            if (indices.Length > 1 && string.Equals(pool[indices[0]], last, StringComparison.Ordinal))
                (indices[0], indices[^1]) = (indices[^1], indices[0]);
            foreach (int idx in indices) bag.Enqueue(pool[idx]);
        }
        string line = bag.Dequeue();
        last = line;
        return line;
    }

    internal static Border? CreateAvatarBadge(double size, double borderThickness = 0.9, Thickness margin = default)
    {
        if (Avatar is not { } src) return null;
        var brush = new ImageBrush(src)
        {
            Stretch = Stretch.UniformToFill,
            AlignmentX = AlignmentX.Center,
            AlignmentY = AlignmentY.Center
        };
        RenderOptions.SetBitmapScalingMode(brush, BitmapScalingMode.HighQuality);
        var badge = new Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(size * 0.5),
            BorderThickness = new Thickness(borderThickness),
            Background = brush,
            Margin = margin,
            VerticalAlignment = VerticalAlignment.Center,
            SnapsToDevicePixels = true,
            IsHitTestVisible = false
        };
        badge.SetResourceReference(Border.BorderBrushProperty, "GlassPresentationEdge");
        return badge;
    }

    internal static Image? CreateSticker(BitmapSource? source, double width, double height, Thickness margin = default)
    {
        if (source is null) return null;
        var img = new Image
        {
            Source = source,
            Width = width,
            Height = height,
            Stretch = Stretch.Uniform,
            Margin = margin,
            VerticalAlignment = VerticalAlignment.Center,
            SnapsToDevicePixels = true,
            IsHitTestVisible = false
        };
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
        return img;
    }

    internal static Ellipse CreateSpeechDot(double size, Thickness margin = default)
    {
        var dot = new Ellipse
        {
            Width = size,
            Height = size,
            StrokeThickness = 0.85,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = margin,
            SnapsToDevicePixels = true,
            IsHitTestVisible = false
        };
        dot.SetResourceReference(Shape.FillProperty, "GlassPresentationDialogFill");
        dot.SetResourceReference(Shape.StrokeProperty, "GlassPresentationPrimaryEdge");
        return dot;
    }

    private static BitmapSource? Load(string fileName)
    {
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.UriSource = new Uri($"pack://application:,,,/{typeof(GlassLivingPersonaAssets).Assembly.GetName().Name};component/Images/Agent/{fileName}", UriKind.Absolute);
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }
}
