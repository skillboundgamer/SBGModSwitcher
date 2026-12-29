// NIGHT. Cold light runs through the axe, mist crawls out of the door, his breath freezes, snow drifts,
// and window frost grows in from the edges of the window.
// Mask: G ice, B mist. Layer: R figure, G glow around the axe, B breath. Ice: R the moment a pixel freezes, G crystal, B glitter.
#include "common.hlsli"

float4 main(float2 uv : TEXCOORD0) : COLOR
{
    float2 pu = Crop.xy + uv * Crop.zw;
    float3 ice = Ice(uv);

    // the frost edge: grown once, then it creeps in and out a little, not everywhere at the same time
    float2 w = float2(uv.x * 2.4, uv.y * 1.4);
    float3 n1 = N(w * 0.6 + float2(Time * 32.0 * Q, Time * -48.0 * Q));
    float level = Grow * (0.86 + 0.30 * (n1.r - 0.5) + 0.07 * sin(TAU * Time * 80.0 * Q)) * 1.15;
    float edge = level - ice.r;
    float on = smoothstep(0.0, 0.14, edge) * saturate(Grow * 4.0);
    float fresh = saturate(1.0 - abs(edge - 0.05) * 14.0) * Power;
    float2 slope = float2(ddx(ice.g), ddy(ice.g));
    pu += clamp(slope, -0.3, 0.3) * 0.010 * on;                      // ice bends the picture behind it

    float2 fig = pu - Mouse.xy * float2(0.0026, 0.0024) * Power;
    float3 m = Mask(fig);
    float3 l = Layer(fig);
    float2 q = Sq(pu);

    // the axe: light runs along the blade
    float2 aq = float2(q.x * 0.8 - q.y * 0.5, q.x * 0.5 + q.y * 0.8);
    float r1 = N(aq * float2(2.2, 1.2) + float2(0.0, Time * 320.0 * Q)).r;
    float r2 = N(aq * float2(4.6, 2.4) + float2(r1 * 0.3, Time * 768.0 * Q)).g;
    float2 flow = float2(r1 - 0.5, r2 - 0.5) * 0.009 * m.g * Power;
    float3 photo = Photo(fig + flow);
    float3 c = lerp(photo, lerp(photo, Plate(pu), Power), 1.0 - l.r);
    float slow = 0.5 + 0.5 * sin(TAU * Time * 288.0 * Q + (r1 - 0.5) * 3.0);
    float run = smoothstep(0.50, 0.84, r1 * 0.55 + r2 * 0.55);
    c += m.g * (c * float3(0.10, 0.22, 0.34) * (slow - 0.35) + run * float3(0.16, 0.24, 0.46) * (1.0 - c * 0.85)) * Power;
    c += l.g * float3(0.05, 0.17, 0.40) * (0.15 + 0.60 * slow + 0.4 * (r1 - 0.5)) * Power;

    // mist in the light of the door
    float f1 = N(q * float2(0.42, 0.75) + float2(Time * -40.0 * Q, Time * 16.0 * Q)).r;
    float f2 = N(q * float2(1.0, 1.7) + float2(Time * -96.0 * Q + f1 * 0.25, Time * 32.0 * Q)).g;
    float mist = smoothstep(0.40, 0.95, f1 * 0.7 + f2 * 0.42);
    c += mist * m.b * (1.0 - l.r) * float3(0.16, 0.30, 0.56) * smoothstep(0.25, 0.75, pu.y) * Power;

    // his breath: puffs leave the mouth and thin out
    float b1 = N(float2(q.x * 1.5 - Time * 384.0 * Q, q.y * 2.2 + Time * 64.0 * Q)).r;
    float b2 = N(float2(q.x * 3.3 - Time * 704.0 * Q, q.y * 3.8 + b1 * 0.4)).g;
    float puff = 0.45 + 0.55 * sin(TAU * Time * 320.0 * Q);
    float breath = l.b * smoothstep(0.34, 0.95, b1 * 0.60 + b2 * 0.46) * puff;
    c += breath * float3(0.42, 0.56, 0.78) * (1.0 - c * 0.7) * Power;

    // snow, three depths
    float d = Fly(q, 4.0, float2(1.0, -1.0), 17.0, 0.034, 1.0, 0.40);
    float d2 = Fly(q, 8.0, float2(2.0, -2.0), 61.0, 0.040, 1.0, 0.45) * (1.0 - l.r);
    float d3 = Fly(q, 14.0, float2(3.0, -2.0), 113.0, 0.052, 1.0, 0.42) * (1.0 - l.r);
    float light = 0.25 + 0.75 * smoothstep(0.35, 0.72, pu.x);
    c += (d * d * 0.55 + d2 * 0.60 + d3 * 0.40) * float3(0.55, 0.78, 1.0) * light * Power;

    c = Dark(c, uv, float3(0.012, 0.020, 0.042), float3(0.70, 0.85, 1.0));

    // the ice itself: milky blue film, bright crystals, a band of light wanders over them, single grains flash
    float g = ice.g * on * Clear(uv);
    float3 tint = lerp(float3(0.30, 0.48, 0.78), float3(0.86, 0.95, 1.0), ice.g);
    float band = N(w * float2(0.9, 0.5) + float2(Time * 96.0 * Q, Time * 48.0 * Q)).g;
    c = lerp(c, c * 0.62 + tint * 0.36, saturate(g * 1.3));
    c += tint * g * g * 0.42 + fresh * g * float3(0.35, 0.65, 1.0) * 0.55;
    c += tint * g * smoothstep(0.50, 0.90, band) * 0.60 * Power;
    float grain = sin(TAU * (Time * (128.0 + floor(ice.b * 384.0)) * Q + ice.b * 7.0));
    c += step(0.05, ice.b) * on * pow(saturate(grain), 12.0) * float3(0.8, 0.95, 1.1) * 1.3 * Power;

    return float4(saturate(c), 1.0);
}
