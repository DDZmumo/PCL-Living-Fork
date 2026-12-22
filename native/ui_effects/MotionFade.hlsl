// SPDX-License-Identifier: MPL-2.0
// Depth fade of a retained page or splash. All samples are premultiplied.
// Position and scale stay on the same Direct3D visual as hit testing.
sampler2D layer : register(s0);
float4 state : register(c0); // opacity, signed vertical sweep, texel x, texel y
float4 main(float2 uv : TEXCOORD0) : COLOR0 {
    float t = saturate(state.x);
    float depth = 1 - t;
    float2 offset = (uv - float2(.5,.42)) * state.zw * (2 * depth);
    float4 c = tex2D(layer, uv);
    float4 sides = tex2D(layer, uv + offset) + tex2D(layer, uv - offset);
    c += (sides - 2*c) * (.2 * depth);
    // WPF also uses the visual's base opacity for desktop frost and reversals.
    // Modulate only the trailing edge here so the base fade is never applied twice.
    return c * saturate(1 + (.5 - uv.y) * state.y * depth);
}
