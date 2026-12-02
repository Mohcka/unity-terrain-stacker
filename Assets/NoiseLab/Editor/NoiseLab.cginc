// Noise Lab's own noises: 3D (x, y and time), so they can evolve as well as scroll.
// A noise is a basis (value, gradient/Perlin, simplex, Worley, Voronoi) run through a fractal (none, fBm, billow, ridged,
// ridged multifractal, turbulence). Every basis returns a signed value of roughly -1..1.
// Adding a noise: one entry in NoiseLabWindow.Basis and one branch in nl_basis.
#ifndef NOISE_LAB
#define NOISE_LAB

// Hashes without sine (Dave Hoskins).
float nl_hash13(float3 p3)
{
    p3 = frac(p3 * 0.1031);
    p3 += dot(p3, p3.zyx + 31.32);
    return frac((p3.x + p3.y) * p3.z);
}

float3 nl_hash33(float3 p3)
{
    p3 = frac(p3 * float3(0.1031, 0.1030, 0.0973));
    p3 += dot(p3, p3.yxz + 33.33);
    return frac((p3.xxy + p3.yxx) * p3.zyx);
}

float3 nl_fade(float3 f) { return f * f * f * (f * (f * 6.0 - 15.0) + 10.0); }

// Value noise: a random value per lattice point, smoothly blended. Blocky, soft.
float nl_value(float3 p)
{
    float3 i = floor(p), f = frac(p), u = nl_fade(f);
    float a = nl_hash13(i),                    b = nl_hash13(i + float3(1, 0, 0));
    float c = nl_hash13(i + float3(0, 1, 0)),  d = nl_hash13(i + float3(1, 1, 0));
    float e = nl_hash13(i + float3(0, 0, 1)),  g = nl_hash13(i + float3(1, 0, 1));
    float h = nl_hash13(i + float3(0, 1, 1)),  k = nl_hash13(i + float3(1, 1, 1));
    float v = lerp(lerp(lerp(a, b, u.x), lerp(c, d, u.x), u.y),
                   lerp(lerp(e, g, u.x), lerp(h, k, u.x), u.y), u.z);
    return v * 2.0 - 1.0;
}

float3 nl_grad(float3 cell) { return normalize(nl_hash33(cell) * 2.0 - 1.0 + 1e-5); }

// Gradient (Perlin) noise: a random slope per lattice point. 0 on every lattice point.
float nl_perlin(float3 p)
{
    float3 i = floor(p), f = frac(p), u = nl_fade(f);
    float a = dot(nl_grad(i),                   f);
    float b = dot(nl_grad(i + float3(1, 0, 0)), f - float3(1, 0, 0));
    float c = dot(nl_grad(i + float3(0, 1, 0)), f - float3(0, 1, 0));
    float d = dot(nl_grad(i + float3(1, 1, 0)), f - float3(1, 1, 0));
    float e = dot(nl_grad(i + float3(0, 0, 1)), f - float3(0, 0, 1));
    float g = dot(nl_grad(i + float3(1, 0, 1)), f - float3(1, 0, 1));
    float h = dot(nl_grad(i + float3(0, 1, 1)), f - float3(0, 1, 1));
    float k = dot(nl_grad(i + float3(1, 1, 1)), f - float3(1, 1, 1));
    float v = lerp(lerp(lerp(a, b, u.x), lerp(c, d, u.x), u.y),
                   lerp(lerp(e, g, u.x), lerp(h, k, u.x), u.y), u.z);
    return v * 1.3;
}

// Simplex noise: gradients on a tetrahedral grid. Fewer straight-line artefacts than Perlin.
float nl_simplex(float3 p)
{
    const float F3 = 1.0 / 3.0, G3 = 1.0 / 6.0;
    float3 s = floor(p + dot(p, F3));
    float3 x = p - s + dot(s, G3);
    float3 e = step(0.0, x - x.yzx);
    float3 i1 = e * (1.0 - e.zxy);
    float3 i2 = 1.0 - e.zxy * (1.0 - e);
    float3 x1 = x - i1 + G3;
    float3 x2 = x - i2 + 2.0 * G3;
    float3 x3 = x - 1.0 + 3.0 * G3;
    float4 w = max(0.6 - float4(dot(x, x), dot(x1, x1), dot(x2, x2), dot(x3, x3)), 0.0);
    float4 d = float4(dot(nl_hash33(s) - 0.5, x), dot(nl_hash33(s + i1) - 0.5, x1),
                      dot(nl_hash33(s + i2) - 0.5, x2), dot(nl_hash33(s + 1.0) - 0.5, x3));
    w *= w; w *= w;
    return dot(d * w, 52.0);
}

// Worley (cellular): one random point per cell. x F1 (nearest), y F2 (second nearest), z the nearest cell's id 0..1.
float3 nl_worley(float3 p, float jitter)
{
    float3 i = floor(p), f = frac(p);
    float f1 = 8.0, f2 = 8.0, id = 0.0;
    for (int z = -1; z <= 1; z++)
    for (int y = -1; y <= 1; y++)
    for (int x = -1; x <= 1; x++)
    {
        float3 cell = float3(x, y, z);
        float3 pt = cell + 0.5 + (nl_hash33(i + cell) - 0.5) * jitter;
        float3 d = pt - f;
        float dd = dot(d, d);
        if (dd < f1) { f2 = f1; f1 = dd; id = nl_hash13(i + cell + 71.3); }
        else if (dd < f2) { f2 = dd; }
    }
    return float3(sqrt(f1), sqrt(f2), id);
}

// Distance in a Voronoi metric: 0 Euclidean (round cells), 1 Manhattan (diamond-cut), 2 Chebyshev (square-cut).
float nl_metric(float3 d, int metric)
{
    float3 a = abs(d);
    if (metric == 1) return a.x + a.y + a.z;
    if (metric == 2) return max(max(a.x, a.y), a.z);
    return length(d);
}

// Voronoi: the cells of one random point per lattice cell, read in several ways (Worley gives the raw distances).
// out: 0 cells (a value per cell), 1 distance (to the nearest point), 2 borders (distance to the nearest cell border,
// even width everywhere, unlike Worley's F2 - F1), 3 tiles (cells with dark grout lines of 'width').
// smoothness 0..1 blends neighbouring cells' values, rounds the distance's creases and makes borders domed. Signed, roughly -1..1.
float nl_voronoi(float3 p, float jitter, int outMode, int metric, float smoothness, float width)
{
    float3 i = floor(p), f = frac(p);
    // Pass 1: the nearest point (and the second nearest, for borders in the non-Euclidean metrics).
    float f1 = 8.0, f2 = 8.0;
    float3 nearCell = 0, nearVec = 0;
    for (int z = -1; z <= 1; z++)
    for (int y = -1; y <= 1; y++)
    for (int x = -1; x <= 1; x++)
    {
        float3 cell = float3(x, y, z);
        float3 d = cell + 0.5 + (nl_hash33(i + cell) - 0.5) * jitter - f;
        float dd = nl_metric(d, metric);
        if (dd < f1) { f2 = f1; f1 = dd; nearCell = cell; nearVec = d; }
        else if (dd < f2) f2 = dd;
    }

    // Pass 2, round the nearest cell: the exact distance to its border (Inigo Quilez's method: the nearest
    // bisector plane between its point and each neighbour's), and the smooth blend of cell values and distances.
    float k = max(smoothness, 1e-3) * 0.25;
    float border = 8.0, wsum = 0.0, idsum = 0.0;
    for (int z2 = -1; z2 <= 1; z2++)
    for (int y2 = -2; y2 <= 2; y2++)
    for (int x2 = -2; x2 <= 2; x2++)
    {
        float3 cell = nearCell + float3(x2, y2, z2);
        float3 d = cell + 0.5 + (nl_hash33(i + cell) - 0.5) * jitter - f;
        float3 between = d - nearVec;
        if (dot(between, between) > 1e-5)
            border = min(border, dot(0.5 * (nearVec + d), normalize(between)));
        float w = exp(-(nl_metric(d, metric) - f1) / k); // relative to f1, so it can't underflow
        wsum += w;
        idsum += w * nl_hash13(i + cell + 71.3);
    }
    if (metric != 0) border = (f2 - f1) * 0.5; // the bisector trick is Euclidean only
    float id = smoothness > 0.0 ? idsum / wsum : nl_hash13(i + nearCell + 71.3);
    float dist = smoothness > 0.0 ? f1 - k * log(wsum) : f1; // a smooth minimum of every point's distance

    if (outMode == 0) return id * 2.0 - 1.0;
    if (outMode == 1) return 1.0 - 2.0 * saturate(dist);
    if (outMode == 2)
    {
        // Smoothness turns the V of the border distance into domes (a steeper, rounded profile): pebbles, cobbles.
        float b = saturate(border * lerp(2.5, 6.0, smoothness));
        return 2.0 * lerp(b, sqrt(b * (2.0 - b)), smoothness) - 1.0;
    }
    float grout = smoothstep(width, width + 0.02 + smoothness * 0.1, border);
    return (id * 0.8 + 0.2) * grout * 2.0 - 1.0;
}

// basis: 0 value, 1 Perlin, 2 simplex, 3 Worley, 4 Voronoi.
// cellular: x the Worley or Voronoi output, y the Voronoi metric, z Voronoi smoothness, w Voronoi grout width.
// Worley outputs: 0 F1, 1 F2, 2 edges (F2 - F1), 3 cells.
float nl_basis(float3 p, int basis, float4 cellular, float jitter)
{
    int outMode = (int)cellular.x;
    float r = 0.0;
    if (basis == 0) r = nl_value(p);
    else if (basis == 1) r = nl_perlin(p);
    else if (basis == 2) r = nl_simplex(p);
    else if (basis == 4) r = nl_voronoi(p, jitter, outMode, (int)cellular.y, cellular.z, cellular.w);
    else
    {
        float3 w = nl_worley(p, jitter);
        if (outMode == 0) r = 1.0 - 2.0 * saturate(w.x);
        else if (outMode == 1) r = 1.0 - 2.0 * saturate(w.y * 0.8);
        else if (outMode == 2) r = 1.0 - 2.0 * saturate((w.y - w.x) * 1.6);
        else r = w.z * 2.0 - 1.0;
    }
    return r;
}

// Each octave is turned and shifted so the layers' grids never line up; time (z) speeds up with the detail.
float3 nl_octave(float3 p, float lacunarity)
{
    const float2x2 turn = float2x2(0.8, -0.6, 0.6, 0.8);
    return float3(mul(turn, p.xy), p.z) * lacunarity + float3(17.31, -9.17, 5.43);
}

// fractal: 0 none, 1 fBm, 2 billow, 3 ridged, 4 ridged multifractal, 5 turbulence. Signed, roughly -1..1.
float nl_fractal(float3 p, int basis, float4 cellular, float jitter, int fractal, int octaves, float lacunarity, float gain)
{
    if (fractal == 0) { fractal = 1; octaves = 1; } // one octave of fBm is the plain basis
    float sum = 0.0, amp = 1.0, norm = 0.0, weight = 1.0;
    for (int o = 0; o < 10; o++)
    {
        if (o >= octaves) break;
        float s = nl_basis(p, basis, cellular, jitter);
        float v = 0.0;
        if (fractal == 1)      v = s;                                   // fBm
        else if (fractal == 2) v = abs(s) * 2.0 - 1.0;                  // billow: puffy, creased in the dips
        else if (fractal == 3) { v = 1.0 - abs(s); v *= v; }            // ridged: sharp crests
        else if (fractal == 4)                                          // ridged multifractal: crests branch off crests
        {
            v = 1.0 - abs(s); v *= v; v *= weight;
            weight = saturate(v * 2.0);
        }
        else                   v = abs(s);                              // turbulence
        sum += v * amp;
        norm += amp;
        amp *= gain;
        p = nl_octave(p, lacunarity);
    }
    sum /= norm;
    return fractal >= 3 ? sum * 2.0 - 1.0 : sum; // ridged and turbulence sum to 0..1
}

#endif
