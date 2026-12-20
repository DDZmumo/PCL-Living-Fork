// SPDX-License-Identifier: MPL-2.0
// Composite the update card's two moving radial brushes over its existing sweep.
sampler2D sweep : register(s0);
float4 colorA : register(c0);
float4 colorB : register(c1);
float4 xA : register(c2);
float4 yA : register(c3);
float4 xB : register(c4);
float4 yB : register(c5);
float4 over(float4 base, float4 glow, float2 p) {
    float weight = saturate(1 - length(p * float2(1/0.55, 1)));
    return glow * weight + base * (1 - glow.a * weight);
}
float4 main(float2 uv : TEXCOORD0) : COLOR0 {
    float4 value = over(tex2D(sweep, uv), colorA, uv - float2(.78+xA.x, .55+yA.x));
    return over(value, colorB, uv - float2(.22+xB.x, .65+yB.x));
}
