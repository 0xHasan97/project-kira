// KIRA optical core: ported from ITACHI src/Itachi.Spatial/Fx.hlsl (ps_iris, Eye/marks/wheel/melt/lattice/relief).
// The eye is a ball worked out per pixel: the iris is a bowl sunk into it, the tomoe or the
// three-bladed wheel stand up out of the bowl, fibres run on the wall, and a clear dome covers it.
// KIRA maps its state onto ITACHI's a/b/c/col/mood register groups.
#define TAU 6.28318530718
#define PI 3.14159265359
static const float3 CYAN = float3(.10, .55, 1.0);
static const float3 GOLD = float3(1.0, .64, .15);
static const float3 CRIM = float3(1.0, .08, .08);

cbuffer EyeParams : register(b0)
{
    float4 p0; // x=melt(0..1), y=red flood(0..1), z=original eye, w=time
    float4 p1; // x=ignition, y=voice level, z=reduced motion, w=pattern angle
    float4 p2; // x=pupil, y=focus flash, z=presence, w=blur (radians)
    float4 p3; // x=look x (yaw), y=look y (pitch), z=work level (rings), w unused
};

struct VSOut { float4 pos : SV_Position; float2 uv : TEXCOORD0; };

VSOut vs(float2 p : POSITION)
{
    VSOut o;
    o.pos = float4(p, 0, 1);
    o.uv = p * .5 + .5;
    return o;
}

float hash(float2 p) { p = frac(p * float2(123.34, 456.21)); p += dot(p, p + 45.32); return frac(p.x * p.y); }
float noise(float2 p) { float2 i = floor(p), f = frac(p); f = f * f * (3 - 2 * f); return lerp(lerp(hash(i), hash(i + float2(1, 0)), f.x), lerp(hash(i + float2(0, 1)), hash(i + 1), f.x), f.y); }
float ease(float t) { t = saturate(t); return t * t * (3 - 2 * t); }
float wrap(float x) { return x - TAU * round(x / TAU); }

// Three comma marks on a ring, and the three-bladed wheel they melt into. Both are distance fields.
float marks(float r, float th, float3 on)
{
    float d = r - lerp(.02, .225, saturate(on.x * 3));
    [unroll] for (int k = 0; k < 3; k++)
    {
        float q = on[k]; if (q < .01) continue;
        float a1 = wrap(th - k * TAU / 3 - .2 + (1 - q) * 2.2), R = lerp(.16, .575, q), z = .128 * q;
        float2 h = float2(r * sin(a1), r * cos(a1) - R);
        d = min(d, length(h) - z);
        float s1 = a1 / .74, rc = R + z * 1.35 * s1 * (1.7 - s1);
        if (s1 > 0 && s1 < 1) d = min(d, (abs(r - rc) - z * pow(1 - s1, .72)) * .86);
    }
    return d;
}

float wheel(float r, float th)
{
    float u = r - .34, L = -1.047 + 2.27 * u - .593 * u * u,
          R = .75 * exp(-(r - .31) / .07) - .017 + .21 * pow(saturate((r - .31) / .69), 1.2),
          d = r - .325;
    float m_ = (L + R) * .5, h = max((R - L) * .5, 0);
    [unroll] for (int k = 0; k < 3; k++)
    {
        float a1 = wrap(th - k * TAU / 3 - m_);
        d = min(d, (abs(a1) - h) * r * .82);
    }
    return d;
}

// The blades swell out of the pupil while the marks still turn, reach them, and draw them in.
float melt(float x, float y, float m)
{
    if (m <= .001) return x;
    if (m >= .999) return y;
    x += .16 * ease((m - .60) / .40);
    y += .34 * (1 - ease(m / .80));
    float k = .11 * sin(m * PI) + .001, h = saturate(.5 + .5 * (y - x) / k);
    return lerp(y, x, h) - k * h * (1 - h);
}

struct Eye { float ang, red, m, blur, pupil, orig; float3 on; };

// ITACHI's own pattern (original eye): twelve points, each joined to the fifth after it.
float lattice(float r, float th, Eye y)
{
    const float R = .80, IN = R * .258819;
    float d = r - lerp(.02, .155, saturate(y.on.x * 3)), open = r - R;
    [unroll] for (int j = 0; j < 12; j++)
    {
        float g = y.on[j % 3];
        float t = th - j * TAU / 12 + (1 - g) * 1.4;
        float l = max(abs(r * cos(t) - IN) - lerp(-.02, .017, g), open);
        d = min(d, l);
        float2 n = float2(r * sin(t), r * cos(t) - R * g);
        d = min(d, length(n) - lerp(-.02, .040, g) - .012 * y.m);
    }
    return min(d, abs(r - R) - lerp(-.02, .016, y.m));
}

float inkAt(float2 e, Eye y)
{
    float r = length(e) / .945, th = atan2(e.x, -e.y) - y.ang;
    if (y.orig > .5) return lattice(r, th, y);
    return melt(marks(r, th, y.on), wheel(r, th), y.m);
}

float relief(float2 e, Eye y)
{
    float r = length(e), z = -.30 * (1 - r * r);
    float hole = lerp(y.pupil, .212, y.red);
    z -= .20 * smoothstep(hole + .02, hole - .05, r) * (1 - y.m);
    if (y.red > .01)
    {
        float d = inkAt(e, y);
        z += .135 * smoothstep(.022, -.040, d) * y.red * saturate(1 - y.blur * 5) * lerp(smoothstep(.215, .30, r), 1, y.m);
        float g = .165 * ease((y.m - .72) / .28);
        z += .05 * sqrt(saturate(1 - r * r / (g * g + 1e-5))) * step(.001, g);
    }
    return z * .80;
}

float4 ps(float4 pos : SV_Position, float2 uv : TEXCOORD0) : SV_Target
{
    // ITACHI register groups
    float4 a = float4(p1.x, p2.x, p0.y, p1.y);         // ignition, pupil, red flood, voice level
    float4 b = float4(p0.w * .18, p2.y, p2.z, p2.w);   // fibre turn, focus flash, presence, blur
    float4 c = float4(1, 1, 1, saturate(p0.x));        // three marks on, how far they became the wheel
    float4 col = float4(p1.w + p0.w * .06, p3.x, p3.y, 1);   // pattern angle, look x, look y, alpha
    float4 mood = float4(p0.x, 0, p0.z, 0);            // advanced, sweep, original eye, eye distance

    float2 p = (uv * 2 - 1) * 1.34;
    float r0 = length(p), w = max(fwidth(r0), .003);
    if (r0 > 1.34) discard;
    if (r0 > 1.0)
    {
        // ITACHI outer rings (Oculus.Draw): hairline, scale ticks, work arcs, orbit lights, flash ring, voice waves.
        float ang = atan2(p.x, -p.y);
        float t = p0.w;
        float work = saturate(p3.z);
        float lit2 = .30 + .70 * a.x;
        float wa = max(fwidth(r0), .004);
        float3 tone = lerp(CYAN, float3(1.15, .18, .16), a.z);
        float3 pale = lerp(float3(.55, .8, 1.0), float3(1.0, .60, .55), a.z);
        float ringH = smoothstep(wa, -wa, abs(r0 - 1.085)) * .42;
        float tick = step(frac(ang / TAU * 120 + t * .04), .55);
        float ringS = smoothstep(wa, -wa, abs(r0 - 1.155)) * tick * .34;
        float runA = frac(ang / TAU - t * (.10 + .30 * work));
        float arcA = smoothstep(0, .025, runA) * smoothstep(.30, .275, runA) * work;
        float arcB0 = frac(ang / TAU + t * (.08 + .22 * work));
        float arcB = smoothstep(0, .02, arcB0) * smoothstep(.12, .10, arcB0) * work;
        float ringW = smoothstep(wa, -wa, abs(r0 - 1.155)) * arcA * .85;
        float ringW2 = smoothstep(wa, -wa, abs(r0 - 1.225)) * arcB * .65;
        float dots = 0;
        [loop] for (int oi = 0; oi < 2; oi++)
        {
            float da = frac(t * (.07 + .24 * work) + oi * .5) * TAU;
            float2 dp = float2(sin(da), -cos(da)) * 1.235;
            dots += exp(-dot(dp, dp) / .0018);
        }
        float flashRing = exp(-pow((r0 - (1.0 + .26 * (1 - saturate(b.y)))) / .035, 2)) * b.y;
        float wave = 0;
        if (a.w > .002)
        {
            float wph = frac(t * .55);
            float wr = 1.01 + .28 * wph;
            wave = exp(-pow((r0 - wr) / .028, 2)) * (1 - wph) * a.w;
        }
        float3 kR = tone * (ringH + ringS + ringW + flashRing) + pale * ringW2 + lerp(pale, tone, .5) * dots * .95
                  + lerp(CYAN, float3(1.2, .32, .28), a.z) * wave * 1.25;
        float aR = saturate(ringH + ringS + ringW + ringW2 + dots + flashRing + wave * 1.4) * (.35 + .65 * lit2);
        aR *= smoothstep(1.33, 1.28, r0);
        return float4(saturate(kR), aR);
    }
    float3 N = float3(p, sqrt(saturate(1 - r0 * r0))), ray = normalize(float3(p * .16, -1));
    float sy = sin(col.g), cy = cos(col.g), sx = sin(col.b), cx = cos(col.b);
    float3 F = float3(sy * cx, sx, cy * cx), X = float3(cy, 0, -sy), Y = normalize(float3(0, 1, 0) - F * F.y);
    X = normalize(X - F * dot(X, F));
    float3x3 to = float3x3(X, Y, F);
    float3 n = mul(to, N), v = mul(to, ray), Lw = normalize(float3(-.50, -.62, .60)), L = mul(to, Lw);
    Eye y;
    y.ang = col.r; y.red = saturate(a.z * 1.4 - .2); y.m = c.w; y.blur = b.w; y.pupil = a.y; y.orig = mood.z; y.on = c.xyz;
    const float Z0 = .60, RI = .80;
    float3 glow = lerp(CYAN, float3(1, .10, .10), a.z), k;
    float lit = .30 + .70 * a.x;

    if (n.z > Z0)
    {
        float3 d = refract(v, n, 1 / 1.22);
        float3 q = n;
        float t0 = (n.z - (Z0 + .12)) / max(-d.z, .2);
        q += d * max(t0, 0);
        float dt = (.12 + .46) / 30 / max(-d.z, .2);
        float3 last = q; bool hit = false;
        [loop] for (int s1 = 0; s1 < 30; s1++)
        {
            if (q.z < Z0 + relief(q.xy / RI, y)) { hit = true; break; }
            last = q; q += d * dt;
        }
        [loop] for (int s2 = 0; s2 < 5; s2++)
        {
            float3 h = (last + q) * .5;
            if (h.z < Z0 + relief(h.xy / RI, y)) q = h; else last = h;
        }
        float2 e = q.xy / RI;
        float r = length(e), w1 = w * 1.5, dd = .006;
        float h0 = relief(e, y);
        float3 nn = normalize(float3(-(relief(e + float2(dd, 0), y) - h0) / (dd * RI), -(relief(e + float2(0, dd), y) - h0) / (dd * RI), 1));
        float tq = atan2(e.y, e.x) + b.x, u = saturate((r - a.y) / (1 - a.y));
        float2 c1 = float2(cos(tq), sin(tq));
        float f1 = noise(c1 * 17 + u * 1.1 + 3), f2 = noise(c1 * 41 + u * 2.3 + 9), f3 = noise(c1 * 88 + u * 3 + 21);
        float fib = saturate(f1 * .5 + f2 * .36 + f3 * .30 - .22); fib = fib * fib * 1.9;
        float jag = (f2 - .5) * .34, red = ease((a.z * 1.5 - u - .18 + jag) / .20),
              front = exp(-pow((a.z * 1.5 - u - .18 + jag) / .07, 2)) * step(.001, a.z) * step(a.z, .995);
        float dif = saturate(dot(nn, L));
        float3 H = normalize(L - v);

        // at rest: blue fibres on the wall of the bowl, a deep pupil, one point of light far down in it
        k = lerp(float3(.006, .050, .170), float3(.05, .36, .92), fib);
        k = lerp(k, float3(.62, .92, 1.12), saturate(fib * 1.5 - .62) * (1 - u * .55));
        k += float3(.40, .85, 1.1) * exp(-pow((u - .14) / .05, 2)) * .40 * (.5 + fib);
        k *= (.45 + .75 * dif) * lit * (1 + .55 * a.w);
        k *= lerp(1, .40, ease((r - .62) / .38));
        k = lerp(k, float3(.001, .008, .024) + float3(.45, .85, 1.1) * exp(-r * r / (.0016 + .006 * a.w + .02 * b.y)) * a.x * 1.4,
                 smoothstep(a.y + w1, a.y - w1, r));
        k += CYAN * exp(-pow((r - a.y) / .016, 2)) * .55 * a.x;

        if (a.z > .001)
        {
            float th = atan2(e.x, -e.y) - col.r, m = c.w;
            float3 g = lerp(float3(.46, .008, .018), float3(.95, .070, .060), ease((r - .14) / .42));
            g *= .80 + .42 * fib;
            float band = smoothstep(.775 - w1, .775 + w1, r);
            g = lerp(g, float3(.34, .022, .060) * (.85 + .35 * fib), band * lerp(.62, 1, m));
            float ta = frac(th / TAU * 60), tk = smoothstep(.5 * w1 * 60 / (TAU * max(r, .1)) + .10, .06, abs(ta - .5));
            float dial = smoothstep(.040, .040 - w1, abs(r - .405)) * tk * saturate(c.z) * (1 - m) * .75;
            float sect = wrap((th - .90) * 3) / 3, ar = smoothstep(.40, .37, abs(sect));
            float tb = frac(sect / .105 + .5), bow = r - .715 + sect * sect * .10;
            float scale_ = (smoothstep(.006 + w1, .006, abs(bow)) +
                            smoothstep(.5 * w1 / (.105 * .7) + .07, .05, abs(tb - .5)) * step(0, bow) * smoothstep(.062, .062 - w1, bow))
                           * ar * ease(m * 2 - 1);
            float ink = 0; int cnt = b.w > .004 ? 12 : 1;
            [loop] for (int j = 0; j < cnt; j++)
            {
                Eye y1 = y;
                y1.ang += cnt > 1 ? ((j + .5) / cnt - .5) * b.w : 0;
                ink += smoothstep(w1 * .8, -w1 * .8, inkAt(e, y1));
            }
            ink /= cnt;
            float sh = smoothstep(.05, -.05, inkAt(e + L.xy * .085, y)) * (1 - ink) * saturate(1 - b.w * 5);
            g *= (.52 + .72 * dif) * (1 - .62 * sh);
            g += float3(1, .16, .10) * exp(-pow((r - .50) / .20, 2)) * .16 * (1 - band);
            g = lerp(g, float3(.05, .003, .008), saturate(max(dial, scale_)) * .9);
            float3 metal = float3(.012, .004, .007) + float3(.07, .026, .030) * dif * dif
                           + float3(1, .80, .78) * pow(saturate(dot(nn, H)), 90) * .30
                           + float3(1, .10, .08) * pow(1 - saturate(nn.z), 1.6) * .85;
            float hollow = smoothstep(.235, .20, r) * (1 - m);
            metal = lerp(metal, float3(.006, .001, .002), hollow);
            g = lerp(g, metal, ink);
            float ge = .165 * ease((m - .72) / .28), gm = smoothstep(ge + w1, ge - w1, r) * step(.001, ge);
            g = lerp(g, float3(.95, .060, .055) * (.55 + .70 * dif) + pow(saturate(dot(nn, H)), 24) * .5, gm);
            g *= 1 + .18 * a.w;
            g += float3(1, .25, .18) * front * 1.4;
            k = lerp(k, g, red);
        }
        k *= lerp(1, .12, smoothstep(.93, 1.0, r));
        k += glow * exp(-pow((r - .985) / .020, 2)) * .55 * lit;
        k += lerp(CYAN, float3(1.3, .35, .28), a.z) * b.y * exp(-r * r * 3.2) * .8;
    }
    else
    {
        // the ball around it: dark, glossy, with a few fine lines cut into it
        k = lerp(float3(.008, .030, .068), float3(.050, .006, .012), a.z) * (.5 + 1.6 * saturate(dot(n, L)));
        float la = atan2(n.x, -n.y) / TAU;
        float ln = exp(-pow((n.z - .47) / .010, 2)) + .6 * exp(-pow((n.z - .20) / .008, 2));
        float tick = smoothstep(.16, .08, abs(frac(la * 48) - .5)) * step(.30, n.z) * step(n.z, .40);
        k += glow * (ln * .55 + tick * .38) * lit;
        k += glow * .30 * exp(-(Z0 - n.z) / .07) * lit;
    }

    // the dome and the ball share one polished surface, and the room in it stays put while the eye turns under it
    float3 rf = reflect(ray, N);
    float fr = pow(1 - saturate(N.z), 3);
    float2 hl = float2((p.x + .36) * .88 + (p.y + .43) * -.47, (p.y + .43) * .88 + (p.x + .36) * .47);
    k += float3(1, .99, .98) * smoothstep(1.10, .80, length(hl / float2(.200, .070))) * .95 * lit;
    float2 h2 = float2(p.x - .34, p.y - .47);
    k += lerp(float3(.5, .8, 1), float3(1, .62, .58), a.z) * smoothstep(1.2, .2, length(h2 / float2(.11, .040))) * .30 * lit;
    float strip = smoothstep(.10, 0, abs(r0 - .90)) * smoothstep(.15, .85, dot(normalize(p + 1e-4), normalize(float2(.45, .89))));
    k += glow * strip * .42 * lit;
    k += lerp(glow, 1, .25) * fr * .75 * lit;

    // ITACHI voice: the iris brightens with the live voice level; wave rings travel outside the ball.
    if (a.w > .002) k *= 1 + .14 * a.w * (.5 + .5 * sin(p0.w * 22));

    if (mood.z > .5) k = lerp(k, float3(k.r, max(k.g, k.r * .64), k.b), a.z);

    float al = smoothstep(1 + w, 1 - w, r0) * col.a * saturate(.25 + a.x * 2) * b.z;
    return float4(saturate(k), al);
}
