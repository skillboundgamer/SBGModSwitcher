// Shared by the living shaders of the art test page. One source, two targets:
//   web page: build_page.py puts a small header in front (GLSL names) and writes js/shaders.js
//   WPF:      the same text compiled with fxc as ps_3_0 (build_page.py does it as a test), two samplers only:
//             s0 = the photo WPF draws, s1 = one sheet with all helper pictures, as in ../../probe/shaders
//
// No jump, ever: Time runs 0..1280 s and starts again. Every speed is a whole number times Q.

#ifndef GLSL
sampler2D Img : register(s0);
sampler2D Sheet : register(s1);
float Time : register(c0);
float4 Crop : register(c1);     // x, y, width, height of the shown part, in photo uv
float Power : register(c2);     // 1 = full motion, 0 = the plain picture
float Grow : register(c3);      // frost, 0 = none, 1 = grown in
float4 MaskAt : register(c4);   // where each picture lies in the sheet
float4 NoiseAt : register(c5);
float4 PlateAt : register(c6);
float4 LayerAt : register(c7);
float4 IceAt : register(c8);
float4 Mouse : register(c9);    // x, y = -1..1 from the middle; z, w = the lamp of the carved look, in photo uv
float4 Shade : register(c10);   // dark side for the text: strength left, where it ends, strength below, all
float4 Pool : register(c11);     // a soft dark oval behind the text: middle x, y, half width, half height, in box uv
float3 S(float4 at, float2 p) { return tex2D(Sheet, at.xy + saturate(p) * at.zw).rgb; }
float3 Mask(float2 p) { return S(MaskAt, p); }
float3 Plate(float2 p) { return S(PlateAt, p); }
float3 Layer(float2 p) { return S(LayerAt, p); }
float3 Ice(float2 p) { return S(IceAt, p); }
float3 N(float2 p) { return tex2D(Sheet, NoiseAt.xy + frac(p) * NoiseAt.zw).rgb; }
// WPF gives only the shown part, so the photo is read with box coordinates
// outside of it WPF has nothing: stay half a pixel inside
float3 Photo(float2 pu) { return tex2D(Img, clamp((pu - Crop.xy) / Crop.zw, 0.0005, 0.9995)).rgb; }
#endif

#define Q (1.0 / 1280.0)
#define TAU 6.28318

// square units over the photo: 1.57 = height of the photo
float2 Sq(float2 pu) { return pu * float2(2.791, 1.57); }

// exact random numbers for a whole-number cell
float R1(float2 id) { return N((floor(frac((id + 0.5) / 256.0) * 256.0) + 0.5) / 256.0).b; }

// one layer of small flying things (from the probe). vel = multiples of 0.2 cells a second, stretch > 1 = streaks
float Fly(float2 q, float scale, float2 vel, float seed, float size, float stretch, float density)
{
    float2 p = q * scale + Time * vel * 0.2;
    float2 id = floor(p), f = p - id;
    float a = R1(id + seed), b = R1(id + seed + 37.0), c = R1(id.yx + seed * 3.0 + 91.0);
    float turn = TAU * (Time * (64.0 + floor(c * 128.0)) * Q + a);
    float2 at = float2(0.28 + 0.44 * a + 0.13 * sin(turn), 0.25 + 0.5 * b);
    float2 d = f - at;
    d.x += d.y * 0.35 * cos(turn);
    d.y /= stretch;
    float r = size * (0.45 + 0.55 * b);
    return step(1.0 - density, c) * saturate(1.0 - dot(d, d) / (r * r));
}

#ifdef KIND
#define POOL 0.72
#else
#define POOL 0.60
#endif
// the quiet side for text; always on, also in Still. keep = which colours stay longest in the dark (fire dies red, not olive)
// no thick ice under the name of the app
float Clear(float2 uv) { return 1.0 - 0.80 * smoothstep(0.24, 0.17, uv.x) * smoothstep(0.10, 0.05, uv.y); }

float3 Dark(float3 c, float2 uv, float3 to, float3 keep)
{
    float l = Shade.x * smoothstep(Shade.y, 0.0, uv.x);
    float b = Shade.z * smoothstep(0.68, 0.98, uv.y);
    float t = 0.45 * smoothstep(0.12, 0.0, uv.y);
    float p = POOL * smoothstep(1.0, 0.15, length((uv - Pool.xy) / Pool.zw));
    float k = 1.0 - saturate(max(max(max(l, p), b), max(t, Shade.w)));
    return saturate(c) * k * lerp(keep, float3(1.0, 1.0, 1.0), k) + to * (1.0 - k);
}
