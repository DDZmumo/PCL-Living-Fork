// SPDX-License-Identifier: MPL-2.0
// Four symmetric pairs. Live dialogs use a separable Gaussian, snapshots
// and video keep their compact two-dimensional kernel. Never sample the dialog.
sampler2D scene : register(s0);
float4 bounds : register(c0); // half texel, centre weight, unused
float4 pair01 : register(c1);
float4 pair23 : register(c2);
float4 weights : register(c3);
float4 sampleScene(float2 uv) {
    return tex2D(scene, clamp(uv, bounds.xy, 1 - bounds.xy));
}
float4 symmetric(float2 uv, float2 offset) {
    return sampleScene(uv-offset) + sampleScene(uv+offset);
}
float4 main(float2 uv : TEXCOORD0) : COLOR0 {
    return bounds.z * sampleScene(uv)
        + weights.x * symmetric(uv, pair01.xy) + weights.y * symmetric(uv, pair01.zw)
        + weights.z * symmetric(uv, pair23.xy) + weights.w * symmetric(uv, pair23.zw);
}
