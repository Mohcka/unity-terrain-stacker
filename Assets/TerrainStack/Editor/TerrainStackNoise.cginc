// The Terrain Stack's procedural noises (NoiseSettings.cs), the same kinds as MicroVerse's:
// 1 Simple (gradient / Perlin), 2 FBM, 3 Worley (cellular), 4 Worm (ridged), 5 WormFBM (ridged multifractal), 6 Texture.
// Set _NoiseA.x to the type + 1 (0: no noise), then call TS_Noise(world X/Z). Values sit round 0..1 (0.5 in the middle)
// and go past either end once amplitude and balance push them, as in MicroVerse.
#ifndef TERRAIN_STACK_NOISE
#define TERRAIN_STACK_NOISE

float4x4 _NoiseXform;  // world (x, 0, z, 1) -> noise coordinates in .xz, one unit per feature
float4 _NoiseA;        // x type + 1, y amplitude, z balance, w octaves
float4 _NoiseB;        // x lacunarity, y gain, z jitter
sampler2D _NoiseTex;

// Hash without sine (Dave Hoskins): 2D in, two values 0..1 out. Exact enough for cell coordinates into the thousands.
float2 ts_hash22(float2 p)
{
    float3 p3 = frac(float3(p.xyx) * float3(0.1031, 0.1030, 0.0973));
    p3 += dot(p3, p3.yzx + 33.33);
    return frac((p3.xx + p3.yz) * p3.zy);
}

float2 ts_gradient(float2 cell)
{
    float a = ts_hash22(cell).x * 6.2831853;
    return float2(cos(a), sin(a));
}

// Gradient (Perlin) noise with the quintic fade: roughly -0.7..0.7, 0 on every grid point.
float ts_perlin(float2 p)
{
    float2 i = floor(p), f = frac(p);
    float2 u = f * f * f * (f * (f * 6.0 - 15.0) + 10.0);
    float a = dot(ts_gradient(i), f);
    float b = dot(ts_gradient(i + float2(1.0, 0.0)), f - float2(1.0, 0.0));
    float c = dot(ts_gradient(i + float2(0.0, 1.0)), f - float2(0.0, 1.0));
    float d = dot(ts_gradient(i + 1.0), f - 1.0);
    return lerp(lerp(a, b, u.x), lerp(c, d, u.x), u.y);
}

// Each octave is turned and shifted a little so the grids of the layers never line up.
float2 ts_octave(float2 p, float lacunarity)
{
    const float2x2 turn = float2x2(0.8, -0.6, 0.6, 0.8);
    return mul(turn, p) * lacunarity + float2(17.31, -9.17);
}

float ts_fbm(float2 p, int octaves, float lacunarity, float gain)
{
    float sum = 0.0, amp = 1.0, norm = 0.0;
    for (int o = 0; o < 8; o++)
    {
        if (o >= octaves) break;
        sum += ts_perlin(p) * amp;
        norm += amp;
        amp *= gain;
        p = ts_octave(p, lacunarity);
    }
    return sum / norm; // -0.7..0.7 like a single octave
}

// Worley F1: distance to the nearest of one random point per cell (jitter 0: the cell centres).
float ts_worleyF1(float2 p, float jitter)
{
    float2 i = floor(p), f = frac(p);
    float best = 8.0;
    for (int y = -1; y <= 1; y++)
    for (int x = -1; x <= 1; x++)
    {
        float2 cell = float2(x, y);
        float2 pt = cell + 0.5 + (ts_hash22(i + cell) - 0.5) * jitter;
        float2 d = pt - f;
        best = min(best, dot(d, d));
    }
    return sqrt(best);
}

// 1 on the ridge lines of gradient noise, falling away either side.
float ts_ridge(float2 p)
{
    float r = 1.0 - abs(ts_perlin(p)) * 1.41421356;
    return r * r;
}

float ts_ridgedFbm(float2 p, int octaves, float lacunarity, float gain)
{
    float sum = 0.0, amp = 1.0, norm = 0.0, weight = 1.0;
    for (int o = 0; o < 8; o++)
    {
        if (o >= octaves) break;
        float r = ts_ridge(p) * weight;
        weight = saturate(r * 2.0); // finer ridges only along the coarser ones: branching, not uniform
        sum += r * amp;
        norm += amp;
        amp *= gain;
        p = ts_octave(p, lacunarity);
    }
    return sum / norm;
}

// The raw noise, 0..1-ish, before amplitude and balance.
float TS_NoiseRaw(float2 p)
{
    float type = _NoiseA.x;
    int octaves = (int)_NoiseA.w;
    if (type < 1.5) return 0.5 + ts_perlin(p) * 0.70710678;                                  // Simple
    if (type < 2.5) return 0.5 + ts_fbm(p, octaves, _NoiseB.x, _NoiseB.y) * 0.70710678;      // FBM
    if (type < 3.5) return saturate(1.0 - ts_worleyF1(p, _NoiseB.z));                        // Worley
    if (type < 4.5) return ts_ridge(p);                                                      // Worm
    if (type < 5.5) return ts_ridgedFbm(p, octaves, _NoiseB.x, _NoiseB.y);                   // WormFBM
    return tex2Dlod(_NoiseTex, float4(frac(p), 0.0, 0.0)).r;                                 // Texture
}

// The noise at a world X/Z: amplitude scales it round 0.5, balance shifts it. Not clamped.
float TS_Noise(float2 world)
{
    float2 p = mul(_NoiseXform, float4(world.x, 0.0, world.y, 1.0)).xz;
    return (TS_NoiseRaw(p) - 0.5) * _NoiseA.y + 0.5 + _NoiseA.z;
}

#endif
