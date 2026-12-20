// SPDX-License-Identifier: MPL-2.0
// Compare identical kernels first. Integer sample locations and rounding match
// the WPF video sampler, including the clamped edge of each box-filter pass.
Texture2D<float4> image : register(t0);
cbuffer Params : register(b0) {
    uint2 inputSize;
    uint2 outputSize;
    int2 axis;
    int radius;
    int reserved;
};

float4 Fullscreen(uint id : SV_VertexID) : SV_Position {
    return float4(id == 1 ? 3 : -1, id == 2 ? -3 : 1, 0, 1);
}
uint3 rgb8(int2 p) {
    return (uint3)round(image.Load(int3(p, 0)).rgb * 255.0);
}
float4 Opaque(float4 position : SV_Position) : SV_Target {
    // Bgr32 has an unused fourth byte. It is not a premultiplied alpha channel.
    return float4(image.Load(int3((int2)position.xy, 0)).rgb, 1);
}
float4 FrostDown(float4 position : SV_Position) : SV_Target {
    uint2 base = (uint2)position.xy * 4;
    int2 a = (int2)(((base + 1) * inputSize) / (outputSize * 4));
    int2 b = (int2)(((base + 3) * inputSize) / (outputSize * 4));
    uint3 sum = rgb8(a) + rgb8(int2(a.x,b.y)) + rgb8(int2(b.x,a.y)) + rgb8(b);
    return float4(((sum + 2) / 4) * (1.0 / 255.0), 1);
}
float4 Blur(float4 position : SV_Position) : SV_Target {
    int2 p = (int2)position.xy;
    uint3 sum = 0;
    [loop] for (int i = -radius; i <= radius; ++i)
        sum += rgb8(clamp(p + i * axis, int2(0,0), (int2)inputSize - 1));
    return float4(((sum + (uint)radius) / (uint)(radius * 2 + 1)) * (1.0 / 255.0), 1);
}
