// SPDX-License-Identifier: MPL-2.0
// The input is the dialog's private body snapshot, never the foreground.
// Clamp samples at the stored texel centres to avoid transparent borders.
sampler2D scene : register(s0);
float4 delta : register(c0); // UV tap spacing, half texel
float4 sampleScene(float2 uv) {
    return tex2D(scene, clamp(uv, delta.zw, 1 - delta.zw));
}
float4 main(float2 uv : TEXCOORD0) : COLOR0 {
    float2 x = float2(delta.x, 0), y = float2(0, delta.y);
    float4 sides = sampleScene(uv-x) + sampleScene(uv+x) + sampleScene(uv-y) + sampleScene(uv+y);
    float4 corners = sampleScene(uv-x-y) + sampleScene(uv+x-y) + sampleScene(uv-x+y) + sampleScene(uv+x+y);
    return (4*sampleScene(uv) + 2*sides + corners) / 16;
}
