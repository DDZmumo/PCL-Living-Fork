// SPDX-License-Identifier: MPL-2.0
// The existing accent brush owns colour and opacity. Only the two-wave
// shoreline is evaluated here, in DIPs with a one-device-pixel edge.
sampler2D ink : register(s0);
float4 water : register(c0); // height, baseline, first phase (turns), second phase (turns)
float4 scale : register(c1); // vertical dpi scale
float4 main(float2 uv : TEXCOORD0) : COLOR0 {
    float2 angle = (frac(uv.x * float2(1, 2) + water.zw + .5) - .5) * 6.28318530718;
    float y = water.y + dot(sin(angle), float2(6, 3));
    float coverage = saturate(.5 + (uv.y * water.x - y) * scale.x);
    return tex2D(ink, uv) * coverage;
}
