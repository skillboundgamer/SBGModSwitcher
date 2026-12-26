// SKY. Clouds and the red light flow slowly, the broken stones float up and down, each with its own beat,
// Kratos and the ground stand still.
// Mask: R red light, B clouds. Layer: R figure, G near stones, B far stones. Plate: the scene without him and without stones.
#include "common.hlsli"

float4 main(float2 uv : TEXCOORD0) : COLOR
{
    float2 pu = Crop.xy + uv * Crop.zw;
    float3 m = Mask(pu);
    float2 q = Sq(pu);
    float2 px = float2(1.0 / 1920.0, 1.0 / 1080.0);

    // two-phase flow: two copies move along the wind, each is invisible while it jumps back
    float3 n = N(q * 0.55);
    float a = frac(Time * 128.0 * Q + n.r * 1.3), b = frac(a + 0.5);
    float2 v = (float2(0.86, -0.50) + (n.gb - 0.5) * 0.5) * float2(0.038, 0.060) * m.b * Power;
    float2 roll = (N(q * 0.8 + float2(Time * 24.0 * Q, Time * -32.0 * Q)).rg - 0.5) * float2(0.012, 0.018) * m.b * Power;
    float3 sky = lerp(Plate(pu - v * (a - 0.5) + roll), Plate(pu - v * (b - 0.5) + roll), abs(a * 2.0 - 1.0));

    // light runs through the red streak and over the bright clouds
    float run = N(float2(q.x * 0.55 + q.y * 0.35 + Time * 56.0 * Q, q.y * 0.9 - q.x * 0.45 - Time * 24.0 * Q)).r;
    float dip = min(run - 0.60, 0.0), rise = max(run - 0.60, 0.0);  // dimming takes green and blue first, so the red stays red
    sky *= 1.0 + (m.r * (dip * float3(0.35, 0.75, 0.80) + rise * float3(0.50, 0.10, 0.02)) + min(run - 0.52, 0.08) * 0.20 * m.b) * Power;
    sky += m.r * smoothstep(0.52, 0.95, run) * float3(0.30, 0.06, 0.02) * (1.0 - sky) * Power;

    // the stones: far ones first
    float2 fig = pu - Mouse.xy * float2(0.0030, 0.0026) * Power;
    float2 sl = N(q * 0.16).rg;                                      // smooth, so no stone is torn apart
    float2 ofar = float2(sin(TAU * (Time * 96.0 * Q + sl.x * 3.0)), cos(TAU * (Time * 128.0 * Q + sl.y * 3.0))) * px * float2(2.0, 5.0) + Mouse.xy * float2(0.0022, 0.0020);
    float2 onear = float2(sin(TAU * (Time * 80.0 * Q + sl.y * 3.0)) * 3.0, cos(TAU * (Time * 112.0 * Q + sl.x * 3.0)) * 8.0) * px + Mouse.xy * float2(0.0052, 0.0044);
    float2 pf = pu - ofar * Power, pn = pu - onear * Power;
    float af = Layer(pf).b, an = Layer(pn).g;
    float ak = Layer(fig).r;

    float3 c = lerp(Photo(pu), sky, Power);
    c = lerp(c, Photo(pf), af);
    c = lerp(c, Photo(pn), an);
    c = lerp(c, Photo(fig), ak);

    // gold dust in the air, thin
    float open = saturate(m.b * 1.2) * (1.0 - ak) * (1.0 - an);
    float g = Fly(q, 5.0, float2(-1.0, 1.0), 23.0, 0.030, 1.0, 0.34) + 0.7 * Fly(q, 10.0, float2(-2.0, 1.0), 71.0, 0.040, 1.0, 0.32);
    float tw = 0.5 + 0.5 * sin(TAU * (Time * 320.0 * Q + n.b * 5.0));
    c += g * (0.35 + 0.65 * tw) * float3(1.0, 0.82, 0.50) * 0.70 * (0.25 + 0.75 * open) * Power;

    // low mist over the ground
    float f1 = N(q * float2(0.38, 0.9) + float2(Time * -48.0 * Q, 0.0)).r;
    float f2 = N(q * float2(0.95, 2.1) + float2(Time * -112.0 * Q + f1 * 0.2, 0.0)).g;
    float low = smoothstep(0.62, 0.80, pu.y) * smoothstep(1.0, 0.84, pu.y);
    c += smoothstep(0.42, 0.95, f1 * 0.7 + f2 * 0.42) * low * (1.0 - ak) * float3(0.11, 0.125, 0.165) * Power;

    return float4(Dark(c, uv, float3(0.026, 0.032, 0.044), float3(0.90, 0.94, 1.0)), 1.0);
}
