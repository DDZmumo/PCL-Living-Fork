// SPDX-License-Identifier: MPL-2.0
// Standalone experiments. No input from the desktop or shader compilation at runtime.
Texture2D<float4> plane : register(t0);
SamplerState linearEdge : register(s0);
cbuffer Params : register(b0) {
    uint2 inputSize;
    uint2 outputSize;
    int2 axis;
    int radius;
    int reserved;
};
float3 readPlane(float2 uv) { return plane.SampleLevel(linearEdge, uv, 0).rgb; }
float4 Down(float4 p : SV_Position) : SV_Target {
    float2 uv = p.xy / outputSize;
    float2 offset = (radius / 256.0) / inputSize;
    float2 cross = float2(-offset.x, offset.y);
    float3 sum = 4 * readPlane(uv) + readPlane(uv-offset) + readPlane(uv+offset)
         + readPlane(uv-cross) + readPlane(uv+cross);
    return float4(sum / 8, 1);
}
float4 Up(float4 p : SV_Position) : SV_Target {
    float2 uv = p.xy / outputSize;
    float2 offset = (radius / 256.0) / inputSize;
    float2 x = float2(offset.x * 2, 0), y = float2(0, offset.y * 2);
    float2 cross = float2(-offset.x, offset.y);
    float3 sum = readPlane(uv-x) + readPlane(uv+x) + readPlane(uv-y) + readPlane(uv+y)
         + 2 * (readPlane(uv-offset) + readPlane(uv+offset) + readPlane(uv-cross) + readPlane(uv+cross));
    return float4(sum / 12, 1);
}

// One instanced draw in the original order. Each background is sampled in the
// same viewport; text, foreground controls and input remain in WPF.
struct Instance { float4 bounds; float4 color; float4 style; };
StructuredBuffer<Instance> quads : register(t1);
struct Varying {
    float4 pos : SV_Position;
    float2 local : TEXCOORD0;
    nointerpolation float4 geometry : TEXCOORD1;
    nointerpolation float4 color : TEXCOORD2;
};
Varying Quad(uint vertex : SV_VertexID, uint id : SV_InstanceID) {
    Instance q = quads[id];
    float2 points[6] = {float2(0,0), float2(1,0), float2(0,1), float2(0,1), float2(1,0), float2(1,1)};
    float2 span = q.bounds.zw;
    float2 xy = points[vertex] * span;
    Varying v;
    v.pos = float4((q.bounds.xy + xy) / outputSize * float2(2, -2) + float2(-1,1),0,1);
    v.local = xy - .5*span;
    v.geometry = float4(.5*span, min(q.style.x, .5*min(span.x,span.y)), q.style.y);
    v.color = q.color;
    return v;
}
float4 Decor(Varying v) : SV_Target {
    float2 q = abs(v.local) - v.geometry.xy + v.geometry.z;
    float coverage = saturate(.5 - length(max(q,0)) - min(max(q.x,q.y),0) + v.geometry.z);
    float4 value = float4(v.color.rgb*v.color.a, v.color.a);
    if (v.geometry.w > .5) {
        value += float4(readPlane(v.pos.xy / outputSize), 1) * (1 - value.a);
    }
    return coverage * value;
}
