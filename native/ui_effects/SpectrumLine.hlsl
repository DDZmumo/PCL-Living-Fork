// SPDX-License-Identifier: MPL-2.0
// One column of cubic coefficients per segment. No full-width waveform texture or GPU readback.
sampler2D points : register(s1);
float4 size : register(c0);    // width, reciprocal height, amplitude per step, physical pixels per DIP
float4 ink : register(c1);     // RGB, visibility
float4 mapping : register(c2); // segment count, reciprocal segment count, padded height, max level in DIPs
float4 main(float2 uv : TEXCOORD0) : COLOR0 {
    float position = uv.x * mapping.x;
    float i = min(floor(position), mapping.x - 1);
    float t = position - i;
    float x = (i + .5) * mapping.y;
    // Signed 16-bit Catmull-Rom coefficients, then the nonnegative start height.
    float3 hi = tex2D(points, float2(x, 1.0/6)).rgb;
    float3 lo = tex2D(points, float2(x, .5)).rgb;
    float3 abc = (hi + lo / 256 - .5) * float3(4, 5, 1);
    float p1 = dot(tex2D(points, float2(x, 5.0/6)).rg, float2(1, 1.0/256));
    float a = abc.x, b = abc.y, c = abc.z;
    float level = ((a*t + b)*t + c)*t + p1;
    float slope = ((3*a*t + 2*b)*t + c) * size.z;
    float bottom = (1 - uv.y) * mapping.z;
    float d = (bottom - 2 - level * mapping.w) * rsqrt(1 + slope*slope);
    float2 stroke = saturate(.5 + (float2(4, 1) - abs(d)) * size.w) * float2(40.0/255, 210.0/255);
    float h = 1 - bottom * size.y;
    float fill = saturate(.5 - d * size.w) * ((78.0/255) * saturate(h/.65) + (42.0/255) * saturate((h-.65)/.35));
    float alpha = (1 - (1 - fill) * (1 - stroke.x) * (1 - stroke.y)) * ink.a;
    return float4(ink.rgb * alpha, alpha);
}
