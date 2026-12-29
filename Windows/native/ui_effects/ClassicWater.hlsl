// SPDX-License-Identifier: MPL-2.0
// Two diagonal bubble edges, depth and three ripples, all in one pass.
// Coordinates and wave amplitudes are normalized to the bubble radius.
sampler2D ink : register(s0);
float4 axis : register(c0); // dot(1-uv, xy) = distance from lower right, zw = tangent
float4 levels : register(c1); // front, back, reciprocal front, physical pixels per radius
float4 drift : register(c2); // two horizontal phases, two breathing phases
float4 opacities : register(c3); // front, back, reserved, ripple antialias width
float4 phase : register(c4); // ripple phases in turns
float4 strengths : register(c5); // ripple alpha, gated by water depth
float4 main(float2 uv : TEXCOORD0) : COLOR0 {
    float2 p = 1 - uv;
    float d = dot(p, axis.xy);
    float x = dot(p, axis.zw);
    float2 cell = x * float2(.952381,.769231) - drift.xy;
    float2 offset = frac(cell + .5) - .5;
    float2 a = frac(cell * .381966 + drift.zw) - .5;
    float2 r = float2(1,1.15) - a*a*1.15;
    float2 edge = sqrt(max(0, r*r - offset*offset*float2(1.1025,1.69))) - .3*r;
    float2 h = levels.xy - d;
    float2 layer = saturate((edge + h) * levels.w + .5) * opacities.xy;
    layer.x *= .588235 + .411765*saturate(h.x * levels.z);
    float3 t = frac(x * float3(.222222,.166667,.133333) + phase.xyz) - .5;
    float3 wave = (16*t*(abs(t)-.5)) * float3(.14,.19,.24);
    float3 delta = abs(h.x - float3(1.9,3.9,6.8) - wave);
    float3 ripples = saturate(opacities.w - delta*levels.w);
    float foam = dot(ripples, strengths.xyz);
    float alpha = 1 - (1-layer.x)*(1-layer.y)*(1-foam);
    return tex2D(ink,uv) * alpha;
}
