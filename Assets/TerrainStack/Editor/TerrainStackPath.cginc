// A PathStamp's line for the composite shaders: up to TS_PATH_MAX points, each world X, Z and the line's height
// there (world Y). pathDistance gives how far a world X/Z spot is from the line and the line's height at the
// nearest point on it.
#ifndef TERRAIN_STACK_PATH_INCLUDED
#define TERRAIN_STACK_PATH_INCLUDED

#define TS_PATH_MAX 256

float4 _PathPts[TS_PATH_MAX]; // x world X, y world Z, z height (world Y)
float _PathCount;
float4 _PathBounds;           // world X/Z min (xy) and max (zw) of everything the path reaches

// x: metres from the line, y: the line's height at its nearest point.
float2 pathDistance(float2 p)
{
    if (p.x < _PathBounds.x || p.y < _PathBounds.y || p.x > _PathBounds.z || p.y > _PathBounds.w) return float2(1e6, 0.0);
    float best = 1e12, height = _PathPts[0].z;
    int n = (int)_PathCount;
    for (int i = 0; i < TS_PATH_MAX - 1; i++)
    {
        if (i >= n - 1) break;
        float2 a = _PathPts[i].xy, b = _PathPts[i + 1].xy, ab = b - a;
        float t = saturate(dot(p - a, ab) / max(dot(ab, ab), 1e-6));
        float2 q = a + ab * t - p;
        float d = dot(q, q);
        if (d < best)
        {
            best = d;
            height = lerp(_PathPts[i].z, _PathPts[i + 1].z, t);
        }
    }
    return float2(sqrt(best), height);
}

#endif
