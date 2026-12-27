// FrameBatch emits an offset into a float4 stream for each conservative quad.
// SDL GPU fragment bindings go in set/space 2, with samplers first.
// Fixed bindings avoid descriptor array indexing on devices without that feature.
Texture2D image0 : register(t0, space2);
Texture2D image1 : register(t1, space2);
Texture2D image2 : register(t2, space2);
Texture2D image3 : register(t3, space2);
SamplerState point0 : register(s0, space2);
SamplerState point1 : register(s1, space2);
SamplerState point2 : register(s2, space2);
SamplerState point3 : register(s3, space2);
StructuredBuffer<float4> stream : register(t4, space2);

struct Pixel
{
    float4 pos : SV_POSITION;
    nointerpolation uint offset : TEXCOORD0;
};

Pixel VSMain(float2 pos : TEXCOORD0, uint offset : TEXCOORD1)
{
    Pixel p;
    p.pos = float4(pos, 0, 1);
    p.offset = offset;
    return p;
}

static const uint RECT = 0, POLYGON = 1, LINES = 2, ELLIPSE = 3, ARC = 4, SPRITE = 5, LINEAR = 7, RADIAL = 8;
static const float PI = 3.141592654;

bool ink(float distance, uint first, uint count, float period)
{
    if (!count) return true;
    float cycle = floor(distance / period);
    float x = distance - cycle * period;
    // GDI+ restarts with ink on each repetition, even for odd dash counts.
    [loop] for (uint k = 0; k < count; ++k)
        if (x < stream[first + k].x) return (k & 1) == 0;
    return true;
}

float arcDistance(float angle, uint first)
{
    float quarters = frac(angle / (2 * PI)) * 4;
    uint q = (uint)quarters;
    float f = frac(quarters);
    float t = (q & 1 ? 1 - f : f) * 128;
    uint i = min((uint)t, 127u);
    float length = stream[first + 128].x;
    float along = lerp(stream[first + i].x, stream[first + i + 1].x, t - i);
    return q * length + (q & 1 ? length - along : along);
}

bool polygon(float2 p, uint first, uint count)
{
    bool inside = false;
    float2 a = stream[first + count - 1].xy;
    [loop] for (uint i = 0; i < count; i++)
    {
        float2 b = stream[first + i].xy;
        if ((a.y > p.y) != (b.y > p.y) && p.x < a.x + (p.y - a.y) * (b.x - a.x) / (b.y - a.y))
            inside = !inside;
        a = b;
    }
    return inside;
}

bool pathStroke(float2 p, uint first, uint count, uint dashes, float width, float period)
{
    float2 previous = 0;
    [loop] for (uint i = 0; i + 1 < count; ++i)
    {
        float4 a = stream[first + i];
        if (a.w <= 0) continue;
        float2 dir = (stream[first + i + 1].xy - a.xy) / a.w;
        float2 delta = p - a.xy;
        float along = dot(delta, dir);
        float halfWidth = width * .5;
        float across = dot(delta, float2(-dir.y, dir.x));
        if (abs(across) <= halfWidth)
        {
            if (along >= 0 && along <= a.w && ink(a.z + along, first + count, dashes, period)) return true;
            // Intersect the two extended strips only on the outside of a bend.
            if (along < 0 && dot(delta, previous) > 0 &&
                abs(dot(delta, float2(-previous.y, previous.x))) <= halfWidth &&
                dot(delta, delta) <= 100 * halfWidth * halfWidth &&
                ink(a.z, first + count, dashes, period)) return true;
        }
        previous = dir;
    }
    return false;
}

bool covers(float2 p, uint kind, float4 box, float4 pen, uint path, uint4 counts)
{
    if (kind == POLYGON) return polygon(p, path, counts.y);
    if (kind == LINES) return pathStroke(p, path, counts.y, counts.z, pen.x, pen.w);
    float2 radii = box.zw * .5;
    float2 d = p - box.xy - radii;
    float2 outer = radii + pen.x * .5;
    float2 inner = radii - pen.x * .5;
    if (kind == ELLIPSE || kind == RADIAL || kind == ARC)
    {
        float2 u = d / outer;
        if (dot(u, u) > 1) return false;
        if (pen.x == 0) return true;
        float2 v = d / max(inner, 1.e-6);
        if (all(inner > 0) && dot(v, v) < 1) return false;
        if (kind == ARC || counts.z)
        {
            if (kind == ARC)
            {
                // DrawArc angles are measured about the center in the drawing plane.
                float angle = atan2(d.y, d.x);
                float turn = frac((angle / (2 * PI) - pen.y / 360) * sign(pen.z));
                return turn * 360 <= abs(pen.z);
            }
            float2 n = d / radii;
            float distance = arcDistance(atan2(n.y, n.x), path + counts.z);
            return ink(distance + pen.y, path, counts.z, pen.w);
        }
        return true;
    }
    return all(d >= -outer) && all(d < outer) && !(pen.x > 0 && all(d >= -inner) && all(d < inner));
}

float4 gradient(float2 p, uint baseIndex, uint path, uint count)
{
    float4 axis = stream[baseIndex + 6];
    float t = frac(dot(p - axis.xy, axis.zw));
    if (count == 0) return lerp(stream[baseIndex + 1], stream[baseIndex + 7], t);
    [loop] for (uint j = 1; j < count; ++j)
    {
        uint i = path + 2 * j;
        float end = stream[i].x;
        if (t <= end)
        {
            float start = stream[i - 2].x;
            return lerp(stream[i - 1], stream[i + 1], (t - start) / (end - start));
        }
    }
    return stream[baseIndex + 7];
}

// GDI+ uses the centroid of the 13 cubic control points of a closed ellipse.
// Its rightmost point occurs twice. Interpolate along the ray from that center
// to the unit circle, using the normalized integral of a Gaussian (sigma = 1/4).
float radial(float2 p)
{
    const float c = 1.0 / 13, f = 1 - c * c;
    p.x -= c;
    float r = (sqrt(p.x * p.x + f * p.y * p.y) + c * p.x) / f;
    float t = saturate(r) * 2 - 1;
    // Composite Simpson integration from the midpoint. Normalize by the value at t=1.
    float q = -2 * t * t;
    float area = 1 + 4 * exp(q / 16) + 2 * exp(q / 4) + 4 * exp(q * 9 / 16) + exp(q);
    const float full = 1 + 4 * exp(-.125) + 2 * exp(-.5) + 4 * exp(-1.125) + exp(-2.0);
    return .5 + .5 * t * area / full;
}

float4 premultiplied(Texture2D atlas, int2 pixel)
{
    float4 c = atlas.Load(int3(pixel, 0));
    return float4(c.rgb * c.a, c.a);
}

// Filter in premultiplied space so invisible RGB cannot tint adjacent texels.
// Return straight alpha to the same source-over pipeline used for all shapes.
float4 sprite(Texture2D atlas, SamplerState filtering, float2 at, int4 bounds)
{
    // Only nearest sampling has an empty texel range and normalized UVs.
    if (bounds.z == 0) return atlas.SampleLevel(filtering, at, 0);
    float2 texel = at - .5;
    // Clamp every load, including the neighbor with zero weight at a cell edge.
    int2 p = (int2)floor(texel);
    int2 a = clamp(p, bounds.xy, bounds.zw - 1);
    int2 b = clamp(p + 1, bounds.xy, bounds.zw - 1);
    float2 t = frac(texel);
    float4 top = lerp(premultiplied(atlas, a), premultiplied(atlas, int2(b.x, a.y)), t.x);
    float4 bottom = lerp(premultiplied(atlas, int2(a.x, b.y)), premultiplied(atlas, b), t.x);
    float4 c = lerp(top, bottom, t.y);
    return float4(c.rgb / max(c.a, 1.e-8), c.a);
}

float4 PSMain(Pixel input) : SV_TARGET
{
    uint k = input.offset;
    float4 box = stream[k], color = stream[k + 1], x = stream[k + 2], y = stream[k + 3];
    uint4 counts = (uint4)stream[k + 4];
    float4 pen = stream[k + 5];
    uint kind = (uint)y.w;
    float3 screen = float3(input.pos.xy, 1);
    // Clips belong to the transform at the point of definition, not the child's transform.
    uint path = k + 8 + 2 * counts.x;
    [loop] for (uint i = k + 8; i < path; ++i)
    {
        float4 clipRow = stream[i];
        float at = dot(clipRow.xyz, float3(screen.xy - .5, 1));
        if (at < 0 || at >= clipRow.w) discard;
    }
    // Sprite coverage is a half-open test at the output pixel center for both
    // filters. Only antialiased vector paths use GDI+ integer coordinates.
    if (kind != SPRITE && x.w != 0) screen.xy -= .5;
    float2 p = float2(dot(x.xyz, screen), dot(y.xyz, screen));
    if (kind == SPRITE)
    {
        float2 uv = (p - box.xy) / box.zw;
        if (any(uv < 0) || any(uv >= 1)) discard;
        float2 at = pen.xy + uv * pen.zw;
        int4 bounds = (int4)stream[k + 6];
        switch ((uint)stream[k + 7].x)
        {
            case 0: return sprite(image0, point0, at, bounds) * color;
            case 1: return sprite(image1, point1, at, bounds) * color;
            case 2: return sprite(image2, point2, at, bounds) * color;
            default: return sprite(image3, point3, at, bounds) * color;
        }
    }
    float amount = 0;
    if (x.w == 0) amount = covers(p, kind, box, pen, path, counts);
    else
    {
        // Four by four subpixel coverage in output coordinates, transformed into shape space.
        [loop] for (int n = 0; n < 16; n++)
        {
            float2 offset = float2(n % 4, n / 4) * .25 - .375;
            float2 local = p + float2(dot(offset, x.xy), dot(offset, y.xy));
            if (covers(local, kind, box, pen, path, counts)) amount += .0625;
        }
    }
    if (amount == 0) discard;
    if (kind == LINEAR) color = gradient(p, k, path, counts.w);
    if (kind == RADIAL)
    {
        float t = radial((p - box.xy) * 2 / box.zw - 1);
        color = lerp(color, stream[k + 7], t);
    }
    color.a *= amount;
    return color;
}
