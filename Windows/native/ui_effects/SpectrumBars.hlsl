// SPDX-License-Identifier: MPL-2.0
// One normalized sample per band. FFT, envelope and clock remain on the host.
sampler2D bands : register(s1);
float4 size : register(c0); // width, height, spacing, radius
float4 ink : register(c1);  // RGB and eased presence
float4 mapping : register(c2); // bar count, reciprocal, first centre, anti-alias width
float4 main(float2 uv : TEXCOORD0) : COLOR0 {
    float2 p = uv * size.xy;
    float index = clamp(floor((p.x - mapping.z) / size.z + 0.5), 0, mapping.x-1);
    float level = tex2D(bands, float2((index+0.5)*mapping.y, 0.5)).r;
    float h = 2*size.w + level*(size.y - 2*size.w);
    float2 delta = float2(p.x - (mapping.z + index*size.z), min(0, p.y - (size.y-h+size.w)));
    float coverage = saturate(0.5 + (size.w - length(delta)) * mapping.w);
    float shade = 18 + 52 * saturate(uv.y / 0.65) + 35 * saturate((uv.y-0.65) / 0.35);
    float alpha = coverage * step(0.015, level) * (shade / 255.0) * ink.a;
    return float4(ink.rgb * alpha, alpha);
}
