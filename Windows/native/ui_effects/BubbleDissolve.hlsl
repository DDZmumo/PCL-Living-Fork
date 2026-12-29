// SPDX-License-Identifier: MPL-2.0
// Distance to the four neighbouring bubble fronts. Reverse propagation on exit.
sampler2D layer : register(s0);
float4 grid : register(c0); // dimensions in cells, cell pitch in DIPs, inverse half-diagonal
float4 wave : register(c1); // time / growth, spread / growth, start bias, foam luminance
float4 main(float2 uv : TEXCOORD0) : COLOR0 {
    float2 pos = (uv - .5) * grid.xy;
    float2 f = frac(pos);
    float4 x = f.x - float4(0,1,0,1);
    float4 y = f.y - float4(0,0,1,1);
    float4 cx = pos.x - x, cy = pos.y - y;
    float4 along = saturate(sqrt(cx*cx + cy*cy) * grid.w);
    float4 p = saturate(wave.x - (wave.z + wave.y * along));
    p = p*p*(3-2*p);
    float4 d = sqrt(x*x+y*y) + .14 - p * 1.02;
    float edge = min(min(d.x,d.y),min(d.z,d.w)) * grid.z;
    float4 color = tex2D(layer,uv);
    float foam = saturate(1.1 - abs(edge - 5)) * .30;
    color.rgb = lerp(color.rgb, wave.www * color.a, foam);
    return color * saturate(edge + .5);
}
