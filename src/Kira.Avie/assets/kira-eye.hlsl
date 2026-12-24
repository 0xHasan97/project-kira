// KIRA optical core: three-tomoe marks, three-bladed wheel, authored melt,
// and the original twelve-line lattice. Distance-field geometry, not image swaps.
#define TAU 6.28318530718

cbuffer EyeParams : register(b0)
{
    float4 p0; // x=melt(0..1), y=red(0..1), z=original(0/1), w=time(seconds)
    float4 p1; // x=ignition(0..1), y=voiceLevel(0..1), z=reducedMotion(0/1), w=markPhase
};

struct VSOut { float4 pos : SV_Position; float2 uv : TEXCOORD0; };

VSOut vs(float2 p : POSITION)
{
    VSOut o;
    o.pos = float4(p, 0, 1);
    o.uv = p * 0.5 + 0.5;
    return o;
}

float wrap(float x) { return x - TAU * round(x / TAU); }
float ease(float x) { x = saturate(x); return x * x * (3 - 2 * x); }

float marks(float r, float th, float3 on)
{
    float d = r - lerp(.02, .225, saturate(on.x * 3));
    [unroll] for (int k = 0; k < 3; k++)
    {
        float q = on[k]; if (q < .01) continue;
        float a1 = wrap(th - k * TAU / 3 - .2 + (1 - q) * 2.2);
        float R = lerp(.16, .575, q), z = .128 * q;
        float2 h = float2(r * sin(a1), r * cos(a1) - R);
        d = min(d, length(h) - z);
        float s1 = a1 / .74;
        float rc = R + z * 1.35 * s1 * (1.7 - s1);
        if (s1 > 0 && s1 < 1) d = min(d, (abs(r - rc) - z * pow(1 - s1, .72)) * .86);
    }
    return d;
}

float wheel(float r, float th)
{
    float u = r - .34;
    float L = -1.047 + 2.27 * u - .593 * u * u;
    float R = .75 * exp(-(r - .31) / .07) - .017 + .21 * pow(saturate((r - .31) / .69), 1.2);
    float d = r - .325;
    float m = (L + R) * .5, h = max((R - L) * .5, 0);
    [unroll] for (int k = 0; k < 3; k++)
    {
        float a1 = wrap(th - k * TAU / 3 - m);
        d = min(d, (abs(a1) - h) * r * .82);
    }
    return d;
}

float melt(float x, float y, float m)
{
    if (m <= .001) return x;
    if (m >= .999) return y;
    x += .16 * ease((m - .60) / .40);
    y += .34 * (1 - ease(m / .80));
    float k = .11 * sin(m * 3.14159265) + .001;
    float h = saturate(.5 + .5 * (y - x) / k);
    return lerp(y, x, h) - k * h * (1 - h);
}

float lattice(float r, float th)
{
    const float R = .80, IN = R * .258819;
    float d = r - .155, open = r - R;
    [unroll] for (int j = 0; j < 12; j++)
    {
        float g = 1.0;
        float t = th - j * TAU / 12;
        float l = max(abs(r * cos(t) - IN) - .017, open);
        d = min(d, l);
        float2 n = float2(r * sin(t), r * cos(t) - R * g);
        d = min(d, length(n) - .040);
    }
    return min(d, abs(r - R) - .016);
}

float4 ps(float4 pos : SV_Position, float2 uv : TEXCOORD0) : SV_Target
{
    float2 p = uv * 2 - 1;
    float r = length(p);
    if (r > 1.0) return float4(0, 0, 0, 0);

    float th = atan2(p.x, -p.y) - p1.w;
    float3 on = float3(1, 1, 1);
    float d = p0.z > .5
        ? lattice(r, th)
        : melt(marks(r, th, on), wheel(r, th), p0.x);

    float aa = max(fwidth(d), .004);
    float ink = 1.0 - smoothstep(-aa, aa, d);
    float rim = exp(-abs(d) * 38.0) * .55;

    float iris = smoothstep(1.0, .20, r) * p0.y;
    float pupil = 1.0 - smoothstep(.16, .21, r);
    float dome = pow(saturate(1 - r * r), .5);
    float spec = pow(saturate(dot(normalize(float3(p, dome)), normalize(float3(-.45, -.55, .70)))), 18.0) * .35;

    float3 crim = float3(1.0, .11, .13);
    float3 gold = float3(1.0, .64, .15);
    float3 base = p0.z > .5 ? gold : lerp(float3(.10, .45, .95), crim, p0.y);
    float3 col = base * (iris * (.45 + .35 * dome)) * (1 - pupil * .85);
    col += (p0.z > .5 ? gold : crim) * (ink + rim) * (.85 + .15 * p1.x);
    col += float3(.93, .97, 1.0) * spec;
    col *= p1.x;

    float alpha = saturate(max(max(iris * .85, ink), rim) * p1.x + spec * .5);
    // hard circular clip with smooth antialiased edge
    alpha *= 1.0 - smoothstep(.985, 1.0, r);
    return float4(col * alpha, alpha);
}
