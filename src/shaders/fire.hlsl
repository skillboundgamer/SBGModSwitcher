// FIRE. The burning wall behind him streams upwards, flames rise from the two blades, the hot veins in the steel run,
// embers fly. Face, armour and hands are never touched: they come from the photo as it is.
// Mask: R fire. Layer: R figure, G fuel (1 on what burns, fading upwards), B the blades.
#include "common.hlsli"

float3 Ramp(float x)            // black, dark red, orange, yellow, nearly white
{
    return float3(saturate(x * 2.3), saturate(x * x * 1.25 - 0.02), saturate(x * x * x * 0.85 - 0.18));
}

float4 main(float2 uv : TEXCOORD0) : COLOR
{
    float2 pu = Crop.xy + uv * Crop.zw;
    float2 fig = pu - Mouse.xy * float2(0.0026, 0.0024) * Power;    // he stands nearer than the wall
    float3 m = Mask(pu);
    float3 l = Layer(fig);
    float2 q = Sq(pu);

    // turbulence that climbs
    float3 n1 = N(q * float2(1.7, 1.1) + float2(0.0, Time * 256.0 * Q));
    float3 n2 = N(q * float2(3.9, 2.3) + float2(n1.r * 0.25, Time * 704.0 * Q));
    float2 wob = float2(n2.r + n1.g - 1.0, n2.g - 0.5);

    // the wall: two copies travel up and fade into each other, each is invisible while it jumps back
    float a = frac(Time * 832.0 * Q + n1.r * 0.9), b = frac(a + 0.5);
    float2 up = float2(wob.x * 0.010, 0.040 + 0.020 * wob.y) * m.r * Power;
    float2 sway = float2(wob.x * 0.007, wob.y * 0.005) * m.r * Power;
    float3 wall = lerp(Plate(pu + up * (a - 0.5) + sway), Plate(pu + up * (b - 0.5) - sway), abs(a * 2.0 - 1.0));
    float slow = N(q * 0.45 + float2(Time * 64.0 * Q, Time * 128.0 * Q)).r;
    float beat = (slow - 0.42) * 1.3 + (n2.r - 0.5) * 0.6;
    wall *= 1.0 + m.r * beat * Power;
    float3 photo = Photo(fig);
    float3 c = lerp(lerp(photo, wall, saturate(m.r * 3.0) * Power), photo, l.r);

    // the blades: heat runs through the veins from the grip to the tip
    float2 bq = float2(q.x * 0.80 - q.y * 0.45, q.x * 0.5 + q.y * 0.85);
    float v1 = N(bq * float2(0.8, 1.3) - float2(Time * 128.0 * Q, 0.0)).r;
    float v2 = N(bq * float2(1.7, 2.3) - float2(Time * 320.0 * Q, v1 * 0.3)).g;
    float run = v1 * 0.62 + v2 * 0.42;
    c *= 1.0 + l.b * (clamp(run - 0.55, -0.24, 0.0) * float3(0.9, 1.5, 1.8) + max(run - 0.55, 0.0) * float3(1.0, 0.50, 0.10)) * Power;
    c += l.b * smoothstep(0.55, 0.86, run) * float3(0.40, 0.11, 0.0) * (1.0 - c) * Power;

    // flames: upright noise in two sizes, bent by the turbulence, starved with the height above what burns
    float fuel = l.g;
    float2 fq = q + float2(wob.x * 0.050 * (1.25 - fuel), 0.0);
    float t1 = N(float2(fq.x * 3.1, fq.y * 1.15 + Time * 1088.0 * Q)).r;
    float t2 = N(float2(fq.x * 7.3 + 0.37, fq.y * 2.6 + Time * 2048.0 * Q)).g;
    float t3 = N(float2(fq.x * 1.3 + 0.11, fq.y * 0.7 + Time * 448.0 * Q)).r;
    float body = t1 * 0.58 + t2 * 0.38 + (t3 - 0.5) * 0.55;
    float need = 1.02 - fuel * 0.80;                                 // much fuel: nearly always on
    float heat = smoothstep(need, need + 0.42, body) * smoothstep(0.02, 0.30, fuel);
    heat *= 1.0 - 0.88 * smoothstep(0.55, 0.98, l.b);          // on the steel itself only a breath, the veins stay clear
    float3 flame = Ramp(heat * (0.62 + 0.5 * t2));
    c = c + flame * (1.0 - c * 0.80) * Power;

    // light of the fire on him, uneven like a real fire
    c *= 1.0 + 0.16 * (slow - 0.45) * l.r * smoothstep(0.35, 0.75, pu.x) * Power;

    // embers: three depths, the small ones behind him
    float side = smoothstep(0.30, 0.75, pu.x);
    float e = Fly(q, 4.0, float2(-1.0, 3.0), 11.0, 0.024, 2.4, 0.42) * (1.0 - l.r * smoothstep(0.55, 0.42, pu.y));
    float e2 = Fly(q, 8.0, float2(-2.0, 6.0), 53.0, 0.034, 2.2, 0.45) * (1.0 - l.r);
    float e3 = Fly(q, 14.0, float2(-2.0, 7.0), 97.0, 0.048, 1.7, 0.40) * (1.0 - l.r);
    float ember = (e * 1.3 + e2 + e3 * 0.7) * (0.55 + 0.9 * n2.g) * (0.12 + 0.88 * side);
    c += ember * float3(1.6, 0.74, 0.22) * Power;

    return float4(Dark(c, uv, float3(0.030, 0.018, 0.014), float3(1.0, 0.52, 0.26)), 1.0);
}
