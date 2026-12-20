// SPDX-License-Identifier: MPL-2.0
// WPF supplies a cropped, already blurred image. Keep the hit target and all
// text outside this pass. Coordinates and stroke width are in physical pixels.
sampler2D source : register(s0);
float4 geometry : register(c0); // width, height, rim width, highlight strength
float4 corners : register(c1);  // TL, TR, BR, BL
float4 tint : register(c2);     // premultiplied sRGB
float4 rim : register(c3);
// Display sRGB. Coefficients are folded on CPU to operate directly on premultiplied input.
// x = contrast * saturation, y = contrast * (1-saturation), z = brightness + .5 * (1-contrast).
float4 tone : register(c4);

float4 main(float2 uv : TEXCOORD0) : COLOR0 {
    float2 halfSize = geometry.xy * 0.5;
    // WPF's software channel may report the top-left texel boundary while
    // a hardware sampler is already centred. Snap only the SDF (not the image)
    // to a pixel centre, tolerating small interpolation errors at integer UVs.
    float2 p = clamp(floor(uv * geometry.xy + .125) + .5, .5, geometry.xy - .5) - halfSize;
    float2 side = p.x < 0 ? corners.xw : corners.yz;
    float r = p.y < 0 ? side.x : side.y;
    float2 q = abs(p) - halfSize + r;
    float distance = length(max(q, 0)) + min(max(q.x, q.y), 0) - r;
    float outer = saturate(0.5 - distance);
    float inner = saturate(0.5 - distance - geometry.z);
    float4 rgb = tex2D(source, uv);
    float gray = dot(rgb.rgb, float3(.2126, .7152, .0722));
    rgb.rgb = clamp(rgb.rgb * tone.x + gray * tone.y + rgb.a * tone.z, 0, rgb.a);
    rgb = tint + rgb * (1 - tint.a);
    float light = saturate(geometry.w * (1 - uv.y));
    rgb = light + rgb * (1 - light);
    // Use the difference of coverages so the outer curve is antialiased once.
    float4 stroke = rim + rgb * (1 - rim.a);
    return rgb * inner + stroke * (outer - inner);
}
