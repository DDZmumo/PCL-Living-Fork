// SPDX-License-Identifier: MPL-2.0
// Only the tint plane is sampled. The later WPF content layer owns input,
// glyphs and text. Its layout width stays fixed while the reveal changes.
sampler2D paint : register(s0);
float4 bounds : register(c0); // allocated width/height, revealed width/height (px)
float4 shape : register(c1);  // uniform radius, stroke width (px)
float4 rim : register(c2);    // premultiplied sRGB

float4 main(float2 uv : TEXCOORD0) : COLOR0 {
    float2 pos = clamp(floor(uv * bounds.xy + .125) + .5, .5, bounds.xy - .5);
    float2 halfSize = .5 * bounds.zw;
    float r = min(shape.x, min(halfSize.x, halfSize.y));
    float2 q = abs(pos - halfSize) - halfSize + r;
    float distance = length(max(q, 0)) + min(max(q.x, q.y), 0) - r;
    float outer = saturate(.5 - distance);
    float inner = saturate(.5 - distance - shape.y);
    float4 base = tex2D(paint, uv);
    return base * inner + (rim + base * (1 - rim.a)) * (outer - inner);
}
