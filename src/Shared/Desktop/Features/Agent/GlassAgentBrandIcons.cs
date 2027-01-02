// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
//
// Official AI provider SVG vector paths adapted from Lobe Icons (https://github.com/lobehub/lobe-icons), MIT License.

#nullable enable
using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Shapes;
using PCLLF.Agent.Core.Runtime;
using WpfPath = System.Windows.Shapes.Path;

namespace PCL;

internal enum AgentBrandKind
{
    Custom = 0,
    DeepSeek,
    OpenAI,
    Claude,
    Gemini,
    Qwen,
    Glm,
    Kimi,
    MiniMax,
    Doubao,
    Grok,
    SiliconFlow,
    OpenRouter,
    Local
}

/// <summary>
/// Official 24x24 vector brand icons (Lobe Icons, MIT) for AI providers, local runtimes,
/// and model-ID families across LivingAgent settings and chat model pickers.
/// </summary>
internal static class GlassAgentBrandIcons
{
    private static readonly SolidColorBrush Solid_4D6BFE = Frozen(0x4D, 0x6B, 0xFE);
    private static readonly SolidColorBrush Solid_D97757 = Frozen(0xD9, 0x77, 0x57);
    private static readonly Brush Grad_Gemini_0 = FrozenLinearGradient(BrushMappingMode.Absolute, new Point(7, 15.5), new Point(11, 12), new GradientStop(Color.FromArgb(0xFF, 0x08, 0xB9, 0x62), 0), new GradientStop(Color.FromArgb(0x00, 0x08, 0xB9, 0x62), 1));
    private static readonly Brush Grad_Gemini_1 = FrozenLinearGradient(BrushMappingMode.Absolute, new Point(8, 5.5), new Point(11.5, 11), new GradientStop(Color.FromArgb(0xFF, 0xF9, 0x45, 0x43), 0), new GradientStop(Color.FromArgb(0x00, 0xF9, 0x45, 0x43), 1));
    private static readonly Brush Grad_Gemini_2 = FrozenLinearGradient(BrushMappingMode.Absolute, new Point(3.5, 13.5), new Point(17.5, 12), new GradientStop(Color.FromArgb(0xFF, 0xFA, 0xBC, 0x12), 0), new GradientStop(Color.FromArgb(0x00, 0xFA, 0xBC, 0x12), 0.46));
    private static readonly SolidColorBrush Solid_3186FF = Frozen(0x31, 0x86, 0xFF);
    private static readonly SolidColorBrush Solid_082DFF = Frozen(0x08, 0x2D, 0xFF);
    private static readonly SolidColorBrush Solid_3859FF = Frozen(0x38, 0x59, 0xFF);
    private static readonly SolidColorBrush Solid_1783FF = Frozen(0x17, 0x83, 0xFF);
    private static readonly Brush Grad_MiniMax_0 = FrozenLinearGradient(BrushMappingMode.RelativeToBoundingBox, new Point(0, 0.50057), new Point(1.00182, 0.50057), new GradientStop(Color.FromArgb(0xFF, 0xE2, 0x16, 0x7E), 0), new GradientStop(Color.FromArgb(0xFF, 0xFE, 0x60, 0x3C), 1));
    private static readonly SolidColorBrush Solid_1E37FC = Frozen(0x1E, 0x37, 0xFC);
    private static readonly SolidColorBrush Solid_37E1BE = Frozen(0x37, 0xE1, 0xBE);
    private static readonly SolidColorBrush Solid_A569FF = Frozen(0xA5, 0x69, 0xFF);
    private static readonly SolidColorBrush Solid_6E29F6 = Frozen(0x6E, 0x29, 0xF6);

    private static readonly Geometry Geo_DeepSeek0_0 = FrozenGeometry("F1 M 23.748 4.482 c -0.254 -0.124 -0.364 0.113 -0.512 0.234 -0.051 0.039 -0.094 0.09 -0.137 0.136 -0.372 0.397 -0.806 0.657 -1.373 0.626 -0.829 -0.046 -1.537 0.214 -2.163 0.848 -0.133 -0.782 -0.575 -1.248 -1.247 -1.548 -0.352 -0.156 -0.708 -0.311 -0.955 -0.65 -0.172 -0.241 -0.219 -0.51 -0.305 -0.774 -0.055 -0.16 -0.11 -0.323 -0.293 -0.35 -0.2 -0.031 -0.278 0.136 -0.356 0.276 -0.313 0.572 -0.434 1.202 -0.422 1.84 0.027 1.436 0.633 2.58 1.838 3.393 0.137 0.093 0.172 0.187 0.129 0.323 -0.082 0.28 -0.18 0.552 -0.266 0.833 -0.055 0.179 -0.137 0.217 -0.329 0.14 a 5.526 5.526 0 0 1 -1.736 -1.18 c -0.857 -0.828 -1.631 -1.742 -2.597 -2.458 a 11.365 11.365 0 0 0 -0.689 -0.471 c -0.985 -0.957 0.13 -1.743 0.388 -1.836 0.27 -0.098 0.093 -0.432 -0.779 -0.428 -0.872 0.004 -1.67 0.295 -2.687 0.684 a 3.055 3.055 0 0 1 -0.465 0.137 9.597 9.597 0 0 0 -2.883 -0.102 c -1.885 0.21 -3.39 1.102 -4.497 2.623 C 0.082 8.606 -0.231 10.684 0.152 12.85 c 0.403 2.284 1.569 4.175 3.36 5.653 1.858 1.533 3.997 2.284 6.438 2.14 1.482 -0.085 3.133 -0.284 4.994 -1.86 0.47 0.234 0.962 0.327 1.78 0.397 0.63 0.059 1.236 -0.03 1.705 -0.128 0.735 -0.156 0.684 -0.837 0.419 -0.961 -2.155 -1.004 -1.682 -0.595 -2.113 -0.926 1.096 -1.296 2.746 -2.642 3.392 -7.003 0.05 -0.347 0.007 -0.565 0 -0.845 -0.004 -0.17 0.035 -0.237 0.23 -0.256 a 4.173 4.173 0 0 0 1.545 -0.475 c 1.396 -0.763 1.96 -2.015 2.093 -3.517 0.02 -0.23 -0.004 -0.467 -0.247 -0.588 z M 11.581 18 c -2.089 -1.642 -3.102 -2.183 -3.52 -2.16 -0.392 0.024 -0.321 0.471 -0.235 0.763 0.09 0.288 0.207 0.486 0.371 0.739 0.114 0.167 0.192 0.416 -0.113 0.603 -0.673 0.416 -1.842 -0.14 -1.897 -0.167 -1.361 -0.802 -2.5 -1.86 -3.301 -3.307 -0.774 -1.393 -1.224 -2.887 -1.298 -4.482 -0.02 -0.386 0.093 -0.522 0.477 -0.592 a 4.696 4.696 0 0 1 1.529 -0.039 c 2.132 0.312 3.946 1.265 5.468 2.774 0.868 0.86 1.525 1.887 2.202 2.891 0.72 1.066 1.494 2.082 2.48 2.914 0.348 0.292 0.625 0.514 0.891 0.677 -0.802 0.09 -2.14 0.11 -3.054 -0.614 z m 1 -6.44 a 0.306 0.306 0 0 1 0.415 -0.287 0.302 0.302 0 0 1 0.2 0.288 0.306 0.306 0 0 1 -0.31 0.307 0.303 0.303 0 0 1 -0.304 -0.308 z m 3.11 1.596 c -0.2 0.081 -0.399 0.151 -0.59 0.16 a 1.245 1.245 0 0 1 -0.798 -0.254 c -0.274 -0.23 -0.47 -0.358 -0.552 -0.758 a 1.73 1.73 0 0 1 0.016 -0.588 c 0.07 -0.327 -0.008 -0.537 -0.239 -0.727 -0.187 -0.156 -0.426 -0.199 -0.688 -0.199 a 0.559 0.559 0 0 1 -0.254 -0.078 c -0.11 -0.054 -0.2 -0.19 -0.114 -0.358 0.028 -0.054 0.16 -0.186 0.192 -0.21 0.356 -0.202 0.767 -0.136 1.146 0.016 0.352 0.144 0.618 0.408 1.001 0.782 0.391 0.451 0.462 0.576 0.685 0.914 0.176 0.265 0.336 0.537 0.445 0.848 0.067 0.195 -0.019 0.354 -0.25 0.452 z");
    private static readonly Geometry Geo_OpenAI0_1 = FrozenGeometry("F0 M 9.205 8.658 v -2.26 c 0 -0.19 0.072 -0.333 0.238 -0.428 l 4.543 -2.616 c 0.619 -0.357 1.356 -0.523 2.117 -0.523 2.854 0 4.662 2.212 4.662 4.566 0 0.167 0 0.357 -0.024 0.547 l -4.71 -2.759 a 0.797 0.797 0 0 0 -0.856 0 l -5.97 3.473 z m 10.609 8.8 V 12.06 c 0 -0.333 -0.143 -0.57 -0.429 -0.737 l -5.97 -3.473 1.95 -1.118 a 0.433 0.433 0 0 1 0.476 0 l 4.543 2.617 c 1.309 0.76 2.189 2.378 2.189 3.948 0 1.808 -1.07 3.473 -2.76 4.163 z M 7.802 12.703 l -1.95 -1.142 c -0.167 -0.095 -0.239 -0.238 -0.239 -0.428 V 5.899 c 0 -2.545 1.95 -4.472 4.591 -4.472 1 0 1.927 0.333 2.712 0.928 L 8.23 5.067 c -0.285 0.166 -0.428 0.404 -0.428 0.737 v 6.898 z M 12 15.128 l -2.795 -1.57 v -3.33 L 12 8.658 l 2.795 1.57 v 3.33 L 12 15.128 z m 1.796 7.23 c -1 0 -1.927 -0.332 -2.712 -0.927 l 4.686 -2.712 c 0.285 -0.166 0.428 -0.404 0.428 -0.737 v -6.898 l 1.974 1.142 c 0.167 0.095 0.238 0.238 0.238 0.428 v 5.233 c 0 2.545 -1.974 4.472 -4.614 4.472 z m -5.637 -5.303 l -4.544 -2.617 c -1.308 -0.761 -2.188 -2.378 -2.188 -3.948 A 4.482 4.482 0 0 1 4.21 6.327 v 5.423 c 0 0.333 0.143 0.571 0.428 0.738 l 5.947 3.449 -1.95 1.118 a 0.432 0.432 0 0 1 -0.476 0 z m -0.262 3.9 c -2.688 0 -4.662 -2.021 -4.662 -4.519 0 -0.19 0.024 -0.38 0.047 -0.57 l 4.686 2.71 c 0.286 0.167 0.571 0.167 0.856 0 l 5.97 -3.448 v 2.26 c 0 0.19 -0.07 0.333 -0.237 0.428 l -4.543 2.616 c -0.619 0.357 -1.356 0.523 -2.117 0.523 z m 5.899 2.83 a 5.947 5.947 0 0 0 5.827 -4.756 C 22.287 18.339 24 15.84 24 13.296 c 0 -1.665 -0.713 -3.282 -1.998 -4.448 0.119 -0.5 0.19 -0.999 0.19 -1.498 0 -3.401 -2.759 -5.947 -5.946 -5.947 -0.642 0 -1.26 0.095 -1.88 0.31 A 5.962 5.962 0 0 0 10.205 0 a 5.947 5.947 0 0 0 -5.827 4.757 C 1.713 5.447 0 7.945 0 10.49 c 0 1.666 0.713 3.283 1.998 4.448 -0.119 0.5 -0.19 1 -0.19 1.499 0 3.401 2.759 5.946 5.946 5.946 0.642 0 1.26 -0.095 1.88 -0.309 a 5.96 5.96 0 0 0 4.162 1.713 z");
    private static readonly Geometry Geo_Claude0_2 = FrozenGeometry("F1 M 4.709 15.955 l 4.72 -2.647 0.08 -0.23 -0.08 -0.128 H 9.2 l -0.79 -0.048 -2.698 -0.073 -2.339 -0.097 -2.266 -0.122 -0.571 -0.121 L 0 11.784 l 0.055 -0.352 0.48 -0.321 0.686 0.06 1.52 0.103 2.278 0.158 1.652 0.097 2.449 0.255 h 0.389 l 0.055 -0.157 -0.134 -0.098 -0.103 -0.097 -2.358 -1.596 -2.552 -1.688 -1.336 -0.972 -0.724 -0.491 -0.364 -0.462 -0.158 -1.008 0.656 -0.722 0.881 0.06 0.225 0.061 0.893 0.686 1.908 1.476 2.491 1.833 0.365 0.304 0.145 -0.103 0.019 -0.073 -0.164 -0.274 -1.355 -2.446 -1.446 -2.49 -0.644 -1.032 -0.17 -0.619 a 2.97 2.97 0 0 1 -0.104 -0.729 L 6.283 0.134 6.696 0 l 0.996 0.134 0.42 0.364 0.62 1.414 1.002 2.229 1.555 3.03 0.456 0.898 0.243 0.832 0.091 0.255 h 0.158 V 9.01 l 0.128 -1.706 0.237 -2.095 0.23 -2.695 0.08 -0.76 0.376 -0.91 0.747 -0.492 0.584 0.28 0.48 0.685 -0.067 0.444 -0.286 1.851 -0.559 2.903 -0.364 1.942 h 0.212 l 0.243 -0.242 0.985 -1.306 1.652 -2.064 0.73 -0.82 0.85 -0.904 0.547 -0.431 h 1.033 l 0.76 1.129 -0.34 1.166 -1.064 1.347 -0.881 1.142 -1.264 1.7 -0.79 1.36 0.073 0.11 0.188 -0.02 2.856 -0.606 1.543 -0.28 1.841 -0.315 0.833 0.388 0.091 0.395 -0.328 0.807 -1.969 0.486 -2.309 0.462 -3.439 0.813 -0.042 0.03 0.049 0.061 1.549 0.146 0.662 0.036 h 1.622 l 3.02 0.225 0.79 0.522 0.474 0.638 -0.079 0.485 -1.215 0.62 -1.64 -0.389 -3.829 -0.91 -1.312 -0.329 h -0.182 v 0.11 l 1.093 1.068 2.006 1.81 2.509 2.33 0.127 0.578 -0.322 0.455 -0.34 -0.049 -2.205 -1.657 -0.851 -0.747 -1.926 -1.62 h -0.128 v 0.17 l 0.444 0.649 2.345 3.521 0.122 1.08 -0.17 0.353 -0.608 0.213 -0.668 -0.122 -1.374 -1.925 -1.415 -2.167 -1.143 -1.943 -0.14 0.08 -0.674 7.254 -0.316 0.37 -0.729 0.28 -0.607 -0.461 -0.322 -0.747 0.322 -1.476 0.389 -1.924 0.315 -1.53 0.286 -1.9 0.17 -0.632 -0.012 -0.042 -0.14 0.018 -1.434 1.967 -2.18 2.945 -1.726 1.845 -0.414 0.164 -0.717 -0.37 0.067 -0.662 0.401 -0.589 2.388 -3.036 1.44 -1.882 0.93 -1.086 -0.006 -0.158 h -0.055 L 4.132 18.56 l -1.13 0.146 -0.487 -0.456 0.061 -0.746 0.231 -0.243 1.908 -1.312 -0.006 0.006 z");
    private static readonly Geometry Geo_Gemini0_3 = FrozenGeometry("F1 M 20.616 10.835 a 14.147 14.147 0 0 1 -4.45 -3.001 14.111 14.111 0 0 1 -3.678 -6.452 0.503 0.503 0 0 0 -0.975 0 14.134 14.134 0 0 1 -3.679 6.452 14.155 14.155 0 0 1 -4.45 3.001 c -0.65 0.28 -1.318 0.505 -2.002 0.678 a 0.502 0.502 0 0 0 0 0.975 c 0.684 0.172 1.35 0.397 2.002 0.677 a 14.147 14.147 0 0 1 4.45 3.001 14.112 14.112 0 0 1 3.679 6.453 0.502 0.502 0 0 0 0.975 0 c 0.172 -0.685 0.397 -1.351 0.677 -2.003 a 14.145 14.145 0 0 1 3.001 -4.45 14.113 14.113 0 0 1 6.453 -3.678 0.503 0.503 0 0 0 0 -0.975 13.245 13.245 0 0 1 -2.003 -0.678 z");
    private static readonly Geometry Geo_Qwen0_4 = FrozenGeometry("F1 M 19.713 2.825 h -5.907 c 0 -0.251 -0.066 -0.503 -0.196 -0.728 L 12.819 0.728 A 1.46 1.46 0 0 0 11.559 0 h -1.58 c -0.52 0 -1 0.275 -1.26 0.728 l -2.42 4.19 a 1.45 1.45 0 0 0 0 1.453 l 0.791 1.37 c 0.26 0.448 0.74 0.727 1.26 0.727 h 11.36 c 0.52 0 1 -0.275 1.26 -0.728 l 0.79 -1.37 a 1.45 1.45 0 0 0 0 -1.451 l -0.79 -1.37 a 1.46 1.46 0 0 0 -1.26 -0.728 z M 0.195 9.905 l 2.951 5.115 a 1.46 1.46 0 0 0 -0.531 0.531 l -0.791 1.37 a 1.45 1.45 0 0 0 0 1.452 l 0.79 1.37 c 0.26 0.448 0.74 0.727 1.26 0.727 h 4.84 c 0.52 0 1 -0.275 1.26 -0.728 l 0.79 -1.37 a 1.45 1.45 0 0 0 0 -1.451 L 5.086 7.083 a 1.46 1.46 0 0 0 -1.26 -0.728 h -1.58 c -0.52 0 -1 0.276 -1.26 0.728 l -0.79 1.37 a 1.45 1.45 0 0 0 0 1.452 m 15.888 13.367 l 2.951 -5.115 c 0.217 0.125 0.469 0.196 0.728 0.196 h 1.582 c 0.52 0 1 -0.275 1.26 -0.728 l 0.79 -1.37 a 1.45 1.45 0 0 0 0 -1.451 l -2.42 -4.191 a 1.46 1.46 0 0 0 -1.259 -0.728 h -1.582 c -0.52 0 -1 0.276 -1.259 0.728 l -5.678 9.838 a 1.45 1.45 0 0 0 0 1.452 l 0.79 1.37 c 0.26 0.448 0.74 0.727 1.26 0.727 h 1.582 c 0.52 0 1 -0.275 1.26 -0.728 z");
    private static readonly Geometry Geo_Glm0_5 = FrozenGeometry("F1 M 11.991 23.503 a 0.24 0.24 0 0 0 -0.244 0.248 0.24 0.24 0 0 0 0.244 0.249 0.24 0.24 0 0 0 0.245 -0.249 0.24 0.24 0 0 0 -0.22 -0.247 l -0.025 -0.001 z M 9.671 5.365 a 1.697 1.697 0 0 1 1.099 2.132 l -0.071 0.172 -0.016 0.04 -0.018 0.054 c -0.07 0.16 -0.104 0.32 -0.104 0.498 -0.035 0.71 0.47 1.279 1.186 1.314 h 0.366 c 1.309 0.053 2.338 1.173 2.286 2.523 -0.052 1.332 -1.152 2.38 -2.478 2.327 h -0.174 c -0.715 0.018 -1.274 0.64 -1.239 1.368 0 0.124 0.018 0.23 0.053 0.337 0.209 0.373 0.54 0.658 0.96 0.8 0.75 0.23 1.517 -0.125 1.9 -0.782 l 0.018 -0.035 c 0.402 -0.64 1.17 -0.96 1.92 -0.711 0.854 0.284 1.378 1.226 1.099 2.167 a 1.661 1.661 0 0 1 -2.077 1.102 1.711 1.711 0 0 1 -0.907 -0.711 l -0.017 -0.035 c -0.2 -0.323 -0.463 -0.58 -0.851 -0.711 l -0.056 -0.018 a 1.646 1.646 0 0 0 -1.954 0.746 1.66 1.66 0 0 1 -1.065 0.764 1.677 1.677 0 0 1 -1.989 -1.279 c -0.209 -0.906 0.332 -1.83 1.257 -2.043 a 1.51 1.51 0 0 1 0.296 -0.035 h 0.018 c 0.68 -0.071 1.151 -0.622 1.116 -1.333 a 1.307 1.307 0 0 0 -0.227 -0.693 2.515 2.515 0 0 1 -0.366 -1.403 2.39 2.39 0 0 1 0.366 -1.208 c 0.14 -0.195 0.21 -0.444 0.227 -0.693 0.018 -0.71 -0.506 -1.261 -1.186 -1.332 l -0.07 -0.018 a 1.43 1.43 0 0 1 -0.299 -0.07 l -0.05 -0.019 a 1.7 1.7 0 0 1 -1.047 -2.114 1.68 1.68 0 0 1 2.094 -1.101 z m -5.575 10.11 c 0.26 -0.264 0.639 -0.367 0.994 -0.27 0.355 0.096 0.633 0.379 0.728 0.74 0.095 0.362 -0.007 0.748 -0.267 1.013 -0.402 0.41 -1.053 0.41 -1.455 0 a 1.062 1.062 0 0 1 0 -1.482 z m 14.845 -0.294 c 0.359 -0.09 0.738 0.024 0.992 0.297 0.254 0.274 0.344 0.665 0.237 1.025 -0.107 0.36 -0.396 0.634 -0.756 0.718 -0.551 0.128 -1.1 -0.22 -1.23 -0.781 a 1.05 1.05 0 0 1 0.757 -1.26 z m -0.064 -4.39 c 0.314 0.32 0.49 0.753 0.49 1.206 0 0.452 -0.176 0.886 -0.49 1.206 -0.315 0.32 -0.74 0.5 -1.185 0.5 -0.444 0 -0.87 -0.18 -1.184 -0.5 a 1.727 1.727 0 0 1 0 -2.412 1.654 1.654 0 0 1 2.369 0 z m -11.243 0.163 c 0.364 0.484 0.447 1.128 0.218 1.691 a 1.665 1.665 0 0 1 -2.188 0.923 c -0.855 -0.36 -1.26 -1.358 -0.907 -2.228 a 1.68 1.68 0 0 1 1.33 -1.038 c 0.593 -0.08 1.183 0.169 1.547 0.652 z m 11.545 -4.221 c 0.368 0 0.708 0.2 0.892 0.524 0.184 0.324 0.184 0.724 0 1.048 a 1.026 1.026 0 0 1 -0.892 0.524 c -0.568 0 -1.03 -0.47 -1.03 -1.048 0 -0.579 0.462 -1.048 1.03 -1.048 z m -14.358 0 c 0.368 0 0.707 0.2 0.891 0.524 0.184 0.324 0.184 0.724 0 1.048 a 1.026 1.026 0 0 1 -0.891 0.524 c -0.569 0 -1.03 -0.47 -1.03 -1.048 0 -0.579 0.461 -1.048 1.03 -1.048 z m 10.031 -1.475 c 0.925 0 1.675 0.764 1.675 1.706 s -0.75 1.705 -1.675 1.705 -1.674 -0.763 -1.674 -1.705 c 0 -0.942 0.75 -1.706 1.674 -1.706 z m -2.626 -0.684 c 0.362 -0.082 0.653 -0.356 0.761 -0.718 a 1.062 1.062 0 0 0 -0.238 -1.028 1.017 1.017 0 0 0 -0.996 -0.294 c -0.547 0.14 -0.881 0.7 -0.752 1.257 0.13 0.558 0.675 0.907 1.225 0.783 z m 0 16.876 c 0.359 -0.087 0.644 -0.36 0.75 -0.72 a 1.062 1.062 0 0 0 -0.237 -1.019 1.018 1.018 0 0 0 -0.985 -0.301 1.037 1.037 0 0 0 -0.762 0.717 c -0.108 0.361 -0.017 0.754 0.239 1.028 0.245 0.263 0.606 0.377 0.953 0.305 l 0.043 -0.01 z M 17.19 3.5 a 0.631 0.631 0 0 0 0.628 -0.64 c 0 -0.355 -0.279 -0.64 -0.628 -0.64 a 0.631 0.631 0 0 0 -0.628 0.64 c 0 0.355 0.28 0.64 0.628 0.64 z m -10.38 0 a 0.631 0.631 0 0 0 0.628 -0.64 c 0 -0.355 -0.28 -0.64 -0.628 -0.64 a 0.631 0.631 0 0 0 -0.628 0.64 c 0 0.355 0.279 0.64 0.628 0.64 z m -5.182 7.852 a 0.631 0.631 0 0 0 -0.628 0.64 c 0 0.354 0.28 0.639 0.628 0.639 a 0.63 0.63 0 0 0 0.627 -0.606 l 0.001 -0.034 a 0.62 0.62 0 0 0 -0.628 -0.64 z m 5.182 9.13 a 0.631 0.631 0 0 0 -0.628 0.64 c 0 0.355 0.279 0.64 0.628 0.64 a 0.631 0.631 0 0 0 0.628 -0.64 c 0 -0.355 -0.28 -0.64 -0.628 -0.64 z m 10.38 0.018 a 0.631 0.631 0 0 0 -0.628 0.64 c 0 0.355 0.28 0.64 0.628 0.64 a 0.631 0.631 0 0 0 0.628 -0.64 c 0 -0.355 -0.279 -0.64 -0.628 -0.64 z m 5.182 -9.148 a 0.631 0.631 0 0 0 -0.628 0.64 c 0 0.354 0.279 0.639 0.628 0.639 a 0.631 0.631 0 0 0 0.628 -0.64 c 0 -0.355 -0.28 -0.64 -0.628 -0.64 z m -0.384 -4.992 a 0.24 0.24 0 0 0 0.244 -0.249 0.24 0.24 0 0 0 -0.244 -0.249 0.24 0.24 0 0 0 -0.244 0.249 c 0 0.142 0.122 0.249 0.244 0.249 z M 11.991 0.497 a 0.24 0.24 0 0 0 0.245 -0.248 A 0.24 0.24 0 0 0 11.99 0 a 0.24 0.24 0 0 0 -0.244 0.249 c 0 0.133 0.108 0.236 0.223 0.247 l 0.021 0.001 z M 2.011 6.36 a 0.24 0.24 0 0 0 0.245 -0.249 0.24 0.24 0 0 0 -0.244 -0.249 0.24 0.24 0 0 0 -0.244 0.249 0.24 0.24 0 0 0 0.244 0.249 z m 0 11.263 a 0.24 0.24 0 0 0 -0.243 0.248 0.24 0.24 0 0 0 0.244 0.249 0.24 0.24 0 0 0 0.244 -0.249 0.252 0.252 0 0 0 -0.244 -0.248 z m 19.995 -0.018 a 0.24 0.24 0 0 0 -0.245 0.248 0.24 0.24 0 0 0 0.245 0.25 0.24 0.24 0 0 0 0.244 -0.25 0.252 0.252 0 0 0 -0.244 -0.248 z");
    private static readonly Geometry Geo_Kimi0_6 = FrozenGeometry("F1 M 21.846 0 a 1.923 1.923 0 1 1 0 3.846 H 20.15 a 0.226 0.226 0 0 1 -0.227 -0.226 V 1.923 C 19.923 0.861 20.784 0 21.846 0 z");
    private static readonly Geometry Geo_Kimi1_7 = FrozenGeometry("F1 M 11.065 11.199 l 7.257 -7.2 c 0.137 -0.136 0.06 -0.41 -0.116 -0.41 H 14.3 a 0.164 0.164 0 0 0 -0.117 0.051 l -7.82 7.756 c -0.122 0.12 -0.302 0.013 -0.302 -0.179 V 3.82 c 0 -0.127 -0.083 -0.23 -0.185 -0.23 H 3.186 c -0.103 0 -0.186 0.103 -0.186 0.23 V 19.77 c 0 0.128 0.083 0.23 0.186 0.23 h 2.69 c 0.103 0 0.186 -0.102 0.186 -0.23 v -3.25 c 0 -0.069 0.025 -0.135 0.069 -0.178 l 2.424 -2.406 a 0.158 0.158 0 0 1 0.205 -0.023 l 6.484 4.772 a 7.677 7.677 0 0 0 3.453 1.283 c 0.108 0.012 0.2 -0.095 0.2 -0.23 v -3.06 c 0 -0.117 -0.07 -0.212 -0.164 -0.227 a 5.028 5.028 0 0 1 -2.027 -0.807 l -5.613 -4.064 c -0.117 -0.078 -0.132 -0.279 -0.028 -0.381 z");
    private static readonly Geometry Geo_MiniMax0_8 = FrozenGeometry("F1 M 16.278 2 c 1.156 0 2.093 0.927 2.093 2.07 v 12.501 a 0.74 0.74 0 0 0 0.744 0.709 0.74 0.74 0 0 0 0.743 -0.709 V 9.099 a 2.06 2.06 0 0 1 2.071 -2.049 A 2.06 2.06 0 0 1 24 9.1 v 6.561 a 0.649 0.649 0 0 1 -0.652 0.645 0.649 0.649 0 0 1 -0.653 -0.645 V 9.1 a 0.762 0.762 0 0 0 -0.766 -0.758 0.762 0.762 0 0 0 -0.766 0.758 v 7.472 a 2.037 2.037 0 0 1 -2.048 2.026 2.037 2.037 0 0 1 -2.048 -2.026 v -12.5 a 0.785 0.785 0 0 0 -0.788 -0.753 0.785 0.785 0 0 0 -0.789 0.752 l -0.001 15.904 A 2.037 2.037 0 0 1 13.441 22 a 2.037 2.037 0 0 1 -2.048 -2.026 V 18.04 c 0 -0.356 0.292 -0.645 0.652 -0.645 0.36 0 0.652 0.289 0.652 0.645 v 1.934 c 0 0.263 0.142 0.506 0.372 0.638 0.23 0.131 0.514 0.131 0.744 0 a 0.734 0.734 0 0 0 0.372 -0.638 V 4.07 c 0 -1.143 0.937 -2.07 2.093 -2.07 z m -5.674 0 c 1.156 0 2.093 0.927 2.093 2.07 v 11.523 a 0.648 0.648 0 0 1 -0.652 0.645 0.648 0.648 0 0 1 -0.652 -0.645 V 4.07 a 0.785 0.785 0 0 0 -0.789 -0.78 0.785 0.785 0 0 0 -0.789 0.78 v 14.013 a 2.06 2.06 0 0 1 -2.07 2.048 2.06 2.06 0 0 1 -2.071 -2.048 V 9.1 a 0.762 0.762 0 0 0 -0.766 -0.758 0.762 0.762 0 0 0 -0.766 0.758 v 3.8 a 2.06 2.06 0 0 1 -2.071 2.049 A 2.06 2.06 0 0 1 0 12.9 v -1.378 c 0 -0.357 0.292 -0.646 0.652 -0.646 0.36 0 0.653 0.29 0.653 0.646 V 12.9 c 0 0.418 0.343 0.757 0.766 0.757 s 0.766 -0.339 0.766 -0.757 V 9.099 a 2.06 2.06 0 0 1 2.07 -2.048 2.06 2.06 0 0 1 2.071 2.048 v 8.984 c 0 0.419 0.343 0.758 0.767 0.758 0.423 0 0.766 -0.339 0.766 -0.758 V 4.07 c 0 -1.143 0.937 -2.07 2.093 -2.07 z");
    private static readonly Geometry Geo_Doubao0_9 = FrozenGeometry("F1 M 5.31 15.756 c 0.172 -3.75 1.883 -5.999 2.549 -6.739 -3.26 2.058 -5.425 5.658 -6.358 8.308 v 1.12 C 1.501 21.513 4.226 24 7.59 24 a 6.59 6.59 0 0 0 2.2 -0.375 c 0.353 -0.12 0.7 -0.248 1.039 -0.378 0.913 -0.899 1.65 -1.91 2.243 -2.992 -4.877 2.431 -7.974 0.072 -7.763 -4.5 l 0.002 0.001 z");
    private static readonly Geometry Geo_Doubao1_10 = FrozenGeometry("F1 M 22.57 10.283 c -1.212 -0.901 -4.109 -2.404 -7.397 -2.8 0.295 3.792 0.093 8.766 -2.1 12.773 a 12.782 12.782 0 0 1 -2.244 2.992 c 3.764 -1.448 6.746 -3.457 8.596 -5.219 2.82 -2.683 3.353 -5.178 3.361 -6.66 a 2.737 2.737 0 0 0 -0.216 -1.084 v -0.002 z");
    private static readonly Geometry Geo_Doubao2_11 = FrozenGeometry("F1 M 14.303 1.867 C 12.955 0.7 11.248 0 9.39 0 7.532 0 5.883 0.677 4.545 1.807 2.791 3.29 1.627 5.557 1.5 8.125 v 9.201 c 0.932 -2.65 3.097 -6.25 6.357 -8.307 0.5 -0.318 1.025 -0.595 1.569 -0.829 1.883 -0.801 3.878 -0.932 5.746 -0.706 -0.222 -2.83 -0.718 -5.002 -0.87 -5.617 h 0.001 z");
    private static readonly Geometry Geo_Doubao3_12 = FrozenGeometry("F1 M 17.305 4.961 a 199.47 199.47 0 0 1 -1.08 -1.094 c -0.202 -0.213 -0.398 -0.419 -0.586 -0.622 l -1.333 -1.378 c 0.151 0.615 0.648 2.786 0.869 5.617 3.288 0.395 6.185 1.898 7.396 2.8 -1.306 -1.275 -3.475 -3.487 -5.266 -5.323 z");
    private static readonly Geometry Geo_Grok0_13 = FrozenGeometry("F0 M 9.27 15.29 l 7.978 -5.897 c 0.391 -0.29 0.95 -0.177 1.137 0.272 0.98 2.369 0.542 5.215 -1.41 7.169 -1.951 1.954 -4.667 2.382 -7.149 1.406 l -2.711 1.257 c 3.889 2.661 8.611 2.003 11.562 -0.953 2.341 -2.344 3.066 -5.539 2.388 -8.42 l 0.006 0.007 c -0.983 -4.232 0.242 -5.924 2.75 -9.383 0.06 -0.082 0.12 -0.164 0.179 -0.248 l -3.301 3.305 v -0.01 L 9.267 15.292 M 7.623 16.723 c -2.792 -2.67 -2.31 -6.801 0.071 -9.184 1.761 -1.763 4.647 -2.483 7.166 -1.425 l 2.705 -1.25 a 7.808 7.808 0 0 0 -1.829 -1 A 8.975 8.975 0 0 0 5.984 5.83 c -2.533 2.536 -3.33 6.436 -1.962 9.764 1.022 2.487 -0.653 4.246 -2.34 6.022 -0.599 0.63 -1.199 1.259 -1.682 1.925 l 7.62 -6.815");
    private static readonly Geometry Geo_SiliconFlow0_14 = FrozenGeometry("F0 M 22.956 6.521 H 12.522 c -0.577 0 -1.044 0.468 -1.044 1.044 v 3.13 c 0 0.577 -0.466 1.044 -1.043 1.044 H 1.044 c -0.577 0 -1.044 0.467 -1.044 1.044 v 4.174 C 0 17.533 0.467 18 1.044 18 h 10.434 c 0.577 0 1.044 -0.467 1.044 -1.043 v -3.13 c 0 -0.578 0.466 -1.044 1.043 -1.044 h 9.391 c 0.577 0 1.044 -0.467 1.044 -1.044 V 7.565 c 0 -0.576 -0.467 -1.044 -1.044 -1.044 z");
    private static readonly Geometry Geo_OpenRouter0_15 = FrozenGeometry("F0 M 18.654 3.87 a 5.087 5.087 0 1 1 0 10.174 L 23.7 19.09 c 0.64 0.641 0.187 1.737 -0.72 1.737 H 8.48 a 8.479 8.479 0 0 1 0 -16.958 h 10.175 z M 8.479 7.26 a 5.087 5.087 0 1 0 0 10.176 5.087 5.087 0 0 0 0 -10.175 z");
    private static readonly Geometry Geo_Local0_16 = FrozenGeometry("F0 M 7.905 1.09 c 0.216 0.085 0.411 0.225 0.588 0.41 0.295 0.306 0.544 0.744 0.734 1.263 0.191 0.522 0.315 1.1 0.362 1.68 a 5.054 5.054 0 0 1 2.049 -0.636 l 0.051 -0.004 c 0.87 -0.07 1.73 0.087 2.48 0.474 0.101 0.053 0.2 0.11 0.297 0.17 0.05 -0.569 0.172 -1.134 0.36 -1.644 0.19 -0.52 0.439 -0.957 0.733 -1.264 a 1.67 1.67 0 0 1 0.589 -0.41 c 0.257 -0.1 0.53 -0.118 0.796 -0.042 0.401 0.114 0.745 0.368 1.016 0.737 0.248 0.337 0.434 0.769 0.561 1.287 0.23 0.934 0.27 2.163 0.115 3.645 l 0.053 0.04 0.026 0.019 c 0.757 0.576 1.284 1.397 1.563 2.35 0.435 1.487 0.216 3.155 -0.534 4.088 l -0.018 0.021 0.002 0.003 c 0.417 0.762 0.67 1.567 0.724 2.4 l 0.002 0.03 c 0.064 1.065 -0.2 2.137 -0.814 3.19 l -0.007 0.01 0.01 0.024 c 0.472 1.157 0.62 2.322 0.438 3.486 l -0.006 0.039 a 0.651 0.651 0 0 1 -0.747 0.536 0.648 0.648 0 0 1 -0.54 -0.742 c 0.167 -1.033 0.01 -2.069 -0.48 -3.123 a 0.643 0.643 0 0 1 0.04 -0.617 l 0.004 -0.006 c 0.604 -0.924 0.854 -1.83 0.8 -2.72 -0.046 -0.779 -0.325 -1.544 -0.8 -2.273 a 0.644 0.644 0 0 1 0.18 -0.886 l 0.009 -0.006 c 0.243 -0.159 0.467 -0.565 0.58 -1.12 a 4.229 4.229 0 0 0 -0.095 -1.974 c -0.205 -0.7 -0.58 -1.284 -1.105 -1.683 -0.595 -0.454 -1.383 -0.673 -2.38 -0.61 a 0.653 0.653 0 0 1 -0.632 -0.371 c -0.314 -0.665 -0.772 -1.141 -1.343 -1.436 a 3.288 3.288 0 0 0 -1.772 -0.332 c -1.245 0.099 -2.343 0.801 -2.67 1.686 a 0.652 0.652 0 0 1 -0.61 0.425 c -1.067 0.002 -1.893 0.252 -2.497 0.703 -0.522 0.39 -0.878 0.935 -1.066 1.588 a 4.07 4.07 0 0 0 -0.068 1.886 c 0.112 0.558 0.331 1.02 0.582 1.269 l 0.008 0.007 c 0.212 0.207 0.257 0.53 0.109 0.785 -0.36 0.622 -0.629 1.549 -0.673 2.44 -0.05 1.018 0.186 1.902 0.719 2.536 l 0.016 0.019 a 0.643 0.643 0 0 1 0.095 0.69 c -0.576 1.236 -0.753 2.252 -0.562 3.052 a 0.652 0.652 0 0 1 -1.269 0.298 c -0.243 -1.018 -0.078 -2.184 0.473 -3.498 l 0.014 -0.035 -0.008 -0.012 a 4.339 4.339 0 0 1 -0.598 -1.309 l -0.005 -0.019 a 5.764 5.764 0 0 1 -0.177 -1.785 c 0.044 -0.91 0.278 -1.842 0.622 -2.59 l 0.012 -0.026 -0.002 -0.002 c -0.293 -0.418 -0.51 -0.953 -0.63 -1.545 l -0.005 -0.024 a 5.352 5.352 0 0 1 0.093 -2.49 c 0.262 -0.915 0.777 -1.701 1.536 -2.269 0.06 -0.045 0.123 -0.09 0.186 -0.132 -0.159 -1.493 -0.119 -2.73 0.112 -3.67 0.127 -0.518 0.314 -0.95 0.562 -1.287 0.27 -0.368 0.614 -0.622 1.015 -0.737 0.266 -0.076 0.54 -0.059 0.797 0.042 z m 4.116 9.09 c 0.936 0 1.8 0.313 2.446 0.855 0.63 0.527 1.005 1.235 1.005 1.94 0 0.888 -0.406 1.58 -1.133 2.022 -0.62 0.375 -1.451 0.557 -2.403 0.557 -1.009 0 -1.871 -0.259 -2.493 -0.734 -0.617 -0.47 -0.963 -1.13 -0.963 -1.845 0 -0.707 0.398 -1.417 1.056 -1.946 0.668 -0.537 1.55 -0.849 2.485 -0.849 z m 0 0.896 a 3.07 3.07 0 0 0 -1.916 0.65 c -0.461 0.37 -0.722 0.835 -0.722 1.25 0 0.428 0.21 0.829 0.61 1.134 0.455 0.347 1.124 0.548 1.943 0.548 0.799 0 1.473 -0.147 1.932 -0.426 0.463 -0.28 0.7 -0.686 0.7 -1.257 0 -0.423 -0.246 -0.89 -0.683 -1.256 -0.484 -0.405 -1.14 -0.643 -1.864 -0.643 z m 0.662 1.21 l 0.004 0.004 c 0.12 0.151 0.095 0.37 -0.056 0.49 l -0.292 0.23 v 0.446 a 0.375 0.375 0 0 1 -0.376 0.373 0.375 0.375 0 0 1 -0.376 -0.373 v -0.46 l -0.271 -0.218 a 0.347 0.347 0 0 1 -0.052 -0.49 0.353 0.353 0 0 1 0.494 -0.051 l 0.215 0.172 0.22 -0.174 a 0.353 0.353 0 0 1 0.49 0.051 z m -5.04 -1.919 c 0.478 0 0.867 0.39 0.867 0.871 a 0.87 0.87 0 0 1 -0.868 0.871 0.87 0.87 0 0 1 -0.867 -0.87 0.87 0.87 0 0 1 0.867 -0.872 z m 8.706 0 c 0.48 0 0.868 0.39 0.868 0.871 a 0.87 0.87 0 0 1 -0.868 0.871 0.87 0.87 0 0 1 -0.867 -0.87 0.87 0.87 0 0 1 0.867 -0.872 z M 7.44 2.3 l -0.003 0.002 a 0.659 0.659 0 0 0 -0.285 0.238 l -0.005 0.006 c -0.138 0.189 -0.258 0.467 -0.348 0.832 -0.17 0.692 -0.216 1.631 -0.124 2.782 0.43 -0.128 0.899 -0.208 1.404 -0.237 l 0.01 -0.001 0.019 -0.034 c 0.046 -0.082 0.095 -0.161 0.148 -0.239 0.123 -0.771 0.022 -1.692 -0.253 -2.444 -0.134 -0.364 -0.297 -0.65 -0.453 -0.813 a 0.628 0.628 0 0 0 -0.107 -0.09 L 7.44 2.3 z m 9.174 0.04 l -0.002 0.001 a 0.628 0.628 0 0 0 -0.107 0.09 c -0.156 0.163 -0.32 0.45 -0.453 0.814 -0.29 0.794 -0.387 1.776 -0.23 2.572 l 0.058 0.097 0.008 0.014 h 0.03 a 5.184 5.184 0 0 1 1.466 0.212 c 0.086 -1.124 0.038 -2.043 -0.128 -2.722 -0.09 -0.365 -0.21 -0.643 -0.349 -0.832 l -0.004 -0.006 a 0.659 0.659 0 0 0 -0.285 -0.239 h -0.004 z");
    private static readonly Geometry Geo_CustomLines = FrozenGeometry("F1 M 4 7 H 20 M 4 12 H 20 M 4 17 H 20");
    private static readonly Geometry Geo_OfficialGrid = FrozenGeometry("F1 M 4.5 4.5 H 10.5 V 10.5 H 4.5 Z M 13.5 4.5 H 19.5 V 10.5 H 13.5 Z M 4.5 13.5 H 10.5 V 19.5 H 4.5 Z M 13.5 13.5 H 19.5 V 19.5 H 13.5 Z");

    private static SolidColorBrush Frozen(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    private static Brush FrozenLinearGradient(BrushMappingMode mappingMode, Point start, Point end, params GradientStop[] stops)
    {
        var brush = new LinearGradientBrush
        {
            MappingMode = mappingMode,
            StartPoint = start,
            EndPoint = end
        };
        foreach (GradientStop stop in stops) brush.GradientStops.Add(stop);
        brush.Freeze();
        return brush;
    }

    private static Geometry FrozenGeometry(string data)
    {
        Geometry geometry = Geometry.Parse(data);
        if (geometry.CanFreeze) geometry.Freeze();
        return geometry;
    }

    internal static AgentBrandKind ResolveForEndpoint(string? baseUrl, AgentModelProviderKind kind)
    {
        if (kind == AgentModelProviderKind.Anthropic)
        {
            if (string.IsNullOrWhiteSpace(baseUrl) || baseUrl.Contains("anthropic.com", StringComparison.OrdinalIgnoreCase))
                return AgentBrandKind.Claude;
        }

        string url = (baseUrl ?? string.Empty).Trim().ToLowerInvariant();
        if (url.Length == 0) return AgentBrandKind.Custom;
        if (url.Contains("deepseek.com", StringComparison.Ordinal)) return AgentBrandKind.DeepSeek;
        if (url.Contains("api.openai.com", StringComparison.Ordinal)) return AgentBrandKind.OpenAI;
        if (url.Contains("anthropic.com", StringComparison.Ordinal)) return AgentBrandKind.Claude;
        if (url.Contains("generativelanguage.googleapis.com", StringComparison.Ordinal) || url.Contains("googleapis.com", StringComparison.Ordinal))
            return AgentBrandKind.Gemini;
        if (url.Contains("dashscope", StringComparison.Ordinal) || url.Contains("aliyuncs.com", StringComparison.Ordinal))
            return AgentBrandKind.Qwen;
        if (url.Contains("bigmodel.cn", StringComparison.Ordinal) || url.Contains("zhipuai", StringComparison.Ordinal))
            return AgentBrandKind.Glm;
        if (url.Contains("moonshot.cn", StringComparison.Ordinal) || url.Contains("moonshot.ai", StringComparison.Ordinal) || url.Contains("kimi.com", StringComparison.Ordinal))
            return AgentBrandKind.Kimi;
        if (url.Contains("minimax", StringComparison.Ordinal)) return AgentBrandKind.MiniMax;
        if (url.Contains("volces.com", StringComparison.Ordinal) || url.Contains("volcengine", StringComparison.Ordinal))
            return AgentBrandKind.Doubao;
        if (url.Contains("api.x.ai", StringComparison.Ordinal) || url.Contains("x.ai/", StringComparison.Ordinal))
            return AgentBrandKind.Grok;
        if (url.Contains("siliconflow", StringComparison.Ordinal) || url.Contains("siliconcloud", StringComparison.Ordinal))
            return AgentBrandKind.SiliconFlow;
        if (url.Contains("openrouter.ai", StringComparison.Ordinal)) return AgentBrandKind.OpenRouter;
        if (AgentModelCatalogService.IsLoopbackEndpoint(url)) return AgentBrandKind.Local;
        return AgentBrandKind.Custom;
    }

    internal static AgentBrandKind ResolveForModel(string? modelId, string? baseUrl, AgentModelProviderKind kind)
    {
        string id = (modelId ?? string.Empty).Trim().ToLowerInvariant();
        if (id.Length > 0)
        {
            if (id.Contains("deepseek", StringComparison.Ordinal)) return AgentBrandKind.DeepSeek;
            if (id.StartsWith("claude", StringComparison.Ordinal) || id.Contains("/claude", StringComparison.Ordinal) || id.StartsWith("anthropic/", StringComparison.Ordinal))
                return AgentBrandKind.Claude;
            if (id.StartsWith("gpt", StringComparison.Ordinal) || id.Contains("/gpt", StringComparison.Ordinal) ||
                id.StartsWith("chatgpt", StringComparison.Ordinal) || id.StartsWith("codex", StringComparison.Ordinal) ||
                id.StartsWith("openai/", StringComparison.Ordinal) ||
                id.StartsWith("o1", StringComparison.Ordinal) || id.StartsWith("o3", StringComparison.Ordinal) || id.StartsWith("o4", StringComparison.Ordinal))
                return AgentBrandKind.OpenAI;
            if (id.StartsWith("gemini", StringComparison.Ordinal) || id.Contains("/gemini", StringComparison.Ordinal) ||
                id.StartsWith("gemma", StringComparison.Ordinal) || id.StartsWith("google/", StringComparison.Ordinal))
                return AgentBrandKind.Gemini;
            if (id.StartsWith("qwen", StringComparison.Ordinal) || id.Contains("/qwen", StringComparison.Ordinal) ||
                id.StartsWith("qwq", StringComparison.Ordinal) || id.StartsWith("qvq", StringComparison.Ordinal))
                return AgentBrandKind.Qwen;
            if (id.StartsWith("glm", StringComparison.Ordinal) || id.Contains("/glm", StringComparison.Ordinal) ||
                id.StartsWith("chatglm", StringComparison.Ordinal) || id.StartsWith("zhipu", StringComparison.Ordinal))
                return AgentBrandKind.Glm;
            if (id.StartsWith("kimi", StringComparison.Ordinal) || id.Contains("/kimi", StringComparison.Ordinal) ||
                id.StartsWith("moonshot", StringComparison.Ordinal))
                return AgentBrandKind.Kimi;
            if (id.StartsWith("minimax", StringComparison.Ordinal) || id.Contains("/minimax", StringComparison.Ordinal) ||
                id.StartsWith("abab", StringComparison.Ordinal))
                return AgentBrandKind.MiniMax;
            if (id.StartsWith("doubao", StringComparison.Ordinal) || id.Contains("/doubao", StringComparison.Ordinal) ||
                id.StartsWith("ep-", StringComparison.Ordinal))
                return AgentBrandKind.Doubao;
            if (id.StartsWith("grok", StringComparison.Ordinal) || id.Contains("/grok", StringComparison.Ordinal) ||
                id.StartsWith("x-ai/", StringComparison.Ordinal))
                return AgentBrandKind.Grok;
        }

        return ResolveForEndpoint(baseUrl, kind);
    }

    internal static FrameworkElement Create(AgentBrandKind brand, double size, Thickness margin = default)
    {
        var canvas = new Canvas { Width = 24, Height = 24 };
        PopulateBrandCanvas(canvas, brand);
        return WrapCanvas(canvas, size, margin);
    }

    internal static FrameworkElement CreateOfficialCatalogIcon(double size, Thickness margin = default)
    {
        var canvas = new Canvas { Width = 24, Height = 24 };
        var path = new WpfPath
        {
            Data = Geo_OfficialGrid,
            StrokeThickness = 1.75,
            StrokeLineJoin = PenLineJoin.Round
        };
        path.SetResourceReference(Shape.StrokeProperty, "GlassPresentationText");
        canvas.Children.Add(path);
        return WrapCanvas(canvas, size, margin);
    }

    internal static FrameworkElement CreateForModel(string? modelId, string? baseUrl, AgentModelProviderKind kind, double size, Thickness margin = default) =>
        Create(ResolveForModel(modelId, baseUrl, kind), size, margin);

    internal static DataTemplate CreateModelItemTemplate(Func<(string BaseUrl, AgentModelProviderKind Kind)> endpointProvider, double iconSize = 14)
    {
        var converter = new ModelBrandIconConverter(endpointProvider, iconSize);

        var iconHost = new FrameworkElementFactory(typeof(ContentPresenter));
        iconHost.SetBinding(ContentPresenter.ContentProperty, new Binding(".") { Converter = converter });
        iconHost.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        iconHost.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 8, 0));

        var label = new FrameworkElementFactory(typeof(TextBlock));
        label.SetBinding(TextBlock.TextProperty, new Binding("."));
        label.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        label.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);

        var row = new FrameworkElementFactory(typeof(StackPanel));
        row.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
        row.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        row.AppendChild(iconHost);
        row.AppendChild(label);

        return new DataTemplate { VisualTree = row };
    }

    private sealed class ModelBrandIconConverter(Func<(string BaseUrl, AgentModelProviderKind Kind)> provider, double size) : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            var (url, kind) = provider();
            return CreateForModel(value as string, url, kind, size);
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
            Binding.DoNothing;
    }

    private static Viewbox WrapCanvas(Canvas canvas, double size, Thickness margin) =>
        new()
        {
            Width = size,
            Height = size,
            Stretch = Stretch.Uniform,
            Margin = margin,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            IsHitTestVisible = false,
            Child = canvas
        };

    private static void PopulateBrandCanvas(Canvas canvas, AgentBrandKind brand)
    {
        switch (brand)
        {
            case AgentBrandKind.DeepSeek:
                AddFill(canvas, Geo_DeepSeek0_0, Solid_4D6BFE);
                break;

            case AgentBrandKind.OpenAI:
                AddThemeFill(canvas, Geo_OpenAI0_1, "GlassPresentationText");
                break;

            case AgentBrandKind.Claude:
                AddFill(canvas, Geo_Claude0_2, Solid_D97757);
                break;

            case AgentBrandKind.Gemini:
                AddFill(canvas, Geo_Gemini0_3, Solid_3186FF);
                AddFill(canvas, Geo_Gemini0_3, Grad_Gemini_0);
                AddFill(canvas, Geo_Gemini0_3, Grad_Gemini_1);
                AddFill(canvas, Geo_Gemini0_3, Grad_Gemini_2);
                break;

            case AgentBrandKind.Qwen:
                AddFill(canvas, Geo_Qwen0_4, Solid_082DFF);
                break;

            case AgentBrandKind.Glm:
                AddFill(canvas, Geo_Glm0_5, Solid_3859FF);
                break;

            case AgentBrandKind.Kimi:
                AddFill(canvas, Geo_Kimi0_6, Solid_1783FF);
                AddThemeFill(canvas, Geo_Kimi1_7, "GlassPresentationText");
                break;

            case AgentBrandKind.MiniMax:
                AddFill(canvas, Geo_MiniMax0_8, Grad_MiniMax_0);
                break;

            case AgentBrandKind.Doubao:
                AddFill(canvas, Geo_Doubao0_9, Solid_1E37FC);
                AddFill(canvas, Geo_Doubao1_10, Solid_37E1BE);
                AddFill(canvas, Geo_Doubao2_11, Solid_A569FF);
                AddFill(canvas, Geo_Doubao3_12, Solid_1E37FC);
                break;

            case AgentBrandKind.Grok:
                AddThemeFill(canvas, Geo_Grok0_13, "GlassPresentationText");
                break;

            case AgentBrandKind.SiliconFlow:
                AddFill(canvas, Geo_SiliconFlow0_14, Solid_6E29F6);
                break;

            case AgentBrandKind.OpenRouter:
                AddThemeFill(canvas, Geo_OpenRouter0_15, "GlassPresentationText");
                break;

            case AgentBrandKind.Local:
                AddThemeFill(canvas, Geo_Local0_16, "GlassPresentationText");
                break;

            default:
                AddThemeStroke(canvas, Geo_CustomLines, 1.8, "GlassPresentationSecondary");
                AddThemeEllipse(canvas, 7.2, 5.1, 3.8, "GlassPresentationText");
                AddThemeEllipse(canvas, 13.0, 10.1, 3.8, "GlassPresentationText");
                AddThemeEllipse(canvas, 8.5, 15.1, 3.8, "GlassPresentationText");
                break;
        }
    }

    private static void AddFill(Canvas canvas, Geometry geometry, Brush fill)
    {
        canvas.Children.Add(new WpfPath { Data = geometry, Fill = fill });
    }

    private static void AddThemeFill(Canvas canvas, Geometry geometry, string resourceKey)
    {
        var path = new WpfPath { Data = geometry };
        path.SetResourceReference(Shape.FillProperty, resourceKey);
        canvas.Children.Add(path);
    }

    private static void AddThemeStroke(Canvas canvas, Geometry geometry, double thickness, string resourceKey)
    {
        var path = new WpfPath
        {
            Data = geometry,
            StrokeThickness = thickness,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round
        };
        path.SetResourceReference(Shape.StrokeProperty, resourceKey);
        canvas.Children.Add(path);
    }

    private static void AddThemeEllipse(Canvas canvas, double left, double top, double size, string resourceKey)
    {
        var dot = new Ellipse { Width = size, Height = size };
        dot.SetResourceReference(Shape.FillProperty, resourceKey);
        Canvas.SetLeft(dot, left);
        Canvas.SetTop(dot, top);
        canvas.Children.Add(dot);
    }
}
