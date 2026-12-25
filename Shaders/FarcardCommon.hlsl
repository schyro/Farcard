#ifndef FARCARD_COMMON_INCLUDED
#define FARCARD_COMMON_INCLUDED

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
#if defined(LOD_FADE_CROSSFADE)
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/LODCrossFade.hlsl"
#endif

TEXTURE2D(_AlbedoAtlas);    SAMPLER(sampler_AlbedoAtlas);
TEXTURE2D(_SurfaceAtlas);   SAMPLER(sampler_SurfaceAtlas);
Texture2D<float4> _StripTexture;

CBUFFER_START(UnityPerMaterial)
    float4 _Center;
    float4 _Extent;     // half tile width and height, bounding radius
    float4 _Cylinder;   // bounding cylinder radius and half height
    float4 _Grid;       // views per side, tile size, last mip, 1 for a full sphere
    float _Metallic;
    float _Cutoff;
    float _CardShadowBias;  // in texels of a baked view
CBUFFER_END

// Strips are made for viewers at least this many bounding radii away and, on a half sphere, not
// lower than this. Other viewers get the whole card. Must match StripBuilder.cs.
#define FARCARD_MIN_VIEWER_DISTANCE 5.0
#define FARCARD_LOWEST_VIEWER -0.25


// How fast a view loses weight, per texel, when its depth search misses the surface and when
// another view finds something nearer. Chosen by comparing cards with their meshes.
#define FARCARD_MISS_FALLOFF 0.5
#define FARCARD_BEHIND_FALLOFF 0.2
#define FARCARD_EMPTY_WEIGHT 0.5      // weight of a view that found nothing, compared to one that found the surface

// The card lies in front of the object, so the real surface is never nearer than the card.
// Telling the hardware so keeps the early depth test working.
#if UNITY_REVERSED_Z
    #define FARCARD_DEPTH SV_DepthLessEqual
#else
    #define FARCARD_DEPTH SV_DepthGreaterEqual
#endif

struct Attributes
{
    float3 corner : POSITION;   // side, bottom or top (0 or 1), strip index or -1 for the whole card
    UNITY_VERTEX_INPUT_INSTANCE_ID
};

struct Varyings
{
    // D3D requires this interpolation mode together with conservative depth.
    noperspective centroid float4 positionCS : SV_POSITION;
    float3 cardOS : TEXCOORD0;                      // relative to the object center
    float2 texel : TEXCOORD1;                       // card position in tile texels, for mip selection
    nointerpolation float4 viewerOS : TEXCOORD2;    // xyz: viewer position, or direction when w is 0
    nointerpolation float3 weights : TEXCOORD3;     // blend weights of the first two views, strip index
    nointerpolation uint2 cells : TEXCOORD4;        // the three views, see PackCells; ambient light from below
    nointerpolation uint4 ambient : TEXCOORD5;      // ambient light from the sides and from above, see PackAmbient
    UNITY_VERTEX_INPUT_INSTANCE_ID
    UNITY_VERTEX_OUTPUT_STEREO
};

struct ImpostorSurface
{
    float3 albedo;
    float3 normalWS;
    float smoothness;
    float3 positionWS;
};

// ---- Octahedral mapping, must match OctahedralMapping.cs

float2 OctahedralFold(float2 p)
{
    return (1.0 - abs(p.yx)) * (p >= 0.0 ? 1.0 : -1.0);
}

float2 OctahedralEncode(float3 d)
{
    if (_Grid.w < 0.5)
    {
        d.y = max(d.y, 0.0);
        float2 h = d.xz / max(abs(d.x) + d.y + abs(d.z), 1e-6);
        return float2(h.x + h.y, h.y - h.x) * 0.5 + 0.5;
    }
    float2 p = d.xz / (abs(d.x) + abs(d.y) + abs(d.z));
    if (d.y < 0.0)
        p = OctahedralFold(p);
    return p * 0.5 + 0.5;
}

float3 OctahedralDecode(float2 uv)
{
    float2 e = uv * 2.0 - 1.0;
    float2 p = _Grid.w < 0.5 ? float2(e.x - e.y, e.x + e.y) * 0.5 : e;
    float y = 1.0 - abs(p.x) - abs(p.y);
    if (_Grid.w > 0.5 && y < 0.0)
        p = OctahedralFold(p);
    return normalize(float3(p.x, y, p.y));
}

void ViewBasis(float3 d, out float3 right, out float3 up)
{
    float lengthSquared = dot(d.xz, d.xz);
    right = lengthSquared < 1e-8 ? float3(-1, 0, 0) : float3(-d.z, 0, d.x) / sqrt(lengthSquared);
    up = cross(right, d);
}

// ---- Vertex

// Half size of the card seen from d. The bounding cylinder always fits. Must match StripBuilder.cs.
float2 CardHalfSize(float3 d)
{
    float2 halfSize = float2(_Cylinder.x, _Cylinder.x * abs(d.y) + _Cylinder.y * length(d.xz));
    return halfSize * (1.0 + 4.0 / _Grid.y);
}

// Eight strips of one view, one byte each.
uint2 LoadStrips(float2 cell)
{
    uint4 pairs = (uint4)(_StripTexture.Load(int3(cell, 0)) * 65535.0 + 0.5);
    return pairs.xz | pairs.yw << 16;
}

// Merges the strips of the three blended views: 4 x (first column | last column << 4) per component.
float2 MergedStrip(uint2 a, uint2 b, uint2 c, uint strip)
{
    uint shift = (strip & 3) * 8;
    uint3 bits = strip < 4 ? uint3(a.x, b.x, c.x) : uint3(a.y, b.y, c.y);
    bits >>= shift;
    uint3 first = bits & 15, last = (bits >> 4) & 15;
    return float2(min(first.x, min(first.y, first.z)), max(last.x, max(last.y, last.z)) + 1.0) / 8.0 - 1.0;
}

// xy: grid cell, z: blend weight
void SortViews(inout float3 a, inout float3 b)
{
    if (a.z < b.z)
    {
        float3 swap = a;
        a = b;
        b = swap;
    }
}

// The three views are corners of one grid square: its position takes 10 + 10 bits, every corner 2 bits.
uint PackCells(float2 square, float2 a, float2 b, float2 c)
{
    uint3 x = (uint3)(float3(a.x, b.x, c.x) - square.x);
    uint3 y = (uint3)(float3(a.y, b.y, c.y) - square.y);
    uint3 corners = (x | y << 1) << uint3(20, 22, 24);
    return (uint)square.x | (uint)square.y << 10 | corners.x | corners.y | corners.z;
}

float2 UnpackCell(uint cells, uint view)
{
    uint corner = cells >> (20 + 2 * view);
    return float2((cells & 1023) + (corner & 1), (cells >> 10 & 1023) + (corner >> 1 & 1));
}

// The GPU Resident Drawer keeps the ambient probe of every object in one large buffer. Seven reads from it
// for every pixel are slow when neighbouring objects are far apart in the buffer. So the vertex shader reads the
// probe and passes on the light from five directions: three to the sides, above and below.
static const float3 AmbientSides[3] = { float3(0, 0, 1), float3(0.8660254, 0, -0.5), float3(-0.8660254, 0, -0.5) };

uint PackAmbient(float3 direction)
{
    return PackToR11G11B10f(max(SampleSH(direction), 0.0));
}

// Exact for the constant and linear parts of the probe and for the gradient between ground, horizon and sky.
float3 UnpackAmbient(uint4 ambient, uint below, float3 normal)
{
    float squared = normal.y * normal.y;
    float3 sides = (1.0 - squared) / 3.0
        + 2.0 / 3.0 * float3(dot(normal, AmbientSides[0]), dot(normal, AmbientSides[1]), dot(normal, AmbientSides[2]));
    float3 light = UnpackFromR11G11B10f(ambient.x) * sides.x
        + UnpackFromR11G11B10f(ambient.y) * sides.y
        + UnpackFromR11G11B10f(ambient.z) * sides.z
        + UnpackFromR11G11B10f(ambient.w) * (0.5 * (squared + normal.y))
        + UnpackFromR11G11B10f(below) * (0.5 * (squared - normal.y));
    return max(light, 0.0);
}

// viewer: position relative to the object center (w = 1) or direction towards the viewer (w = 0), object space
// pixelAngle: size of a pixel at distance 1, or its size when the viewer is a direction
Varyings BuildCard(Attributes input, float4 viewer, float pixelAngle)
{
    Varyings o = (Varyings)0;
    UNITY_TRANSFER_INSTANCE_ID(input, o);

    // The card stands in front of the object. Its corners are laid out on the plane through the
    // center and pulled towards the viewer from there.
    float viewerDistance = length(viewer.xyz);
    float3 d = viewer.xyz / viewerDistance;
    float front = min(_Cylinder.x * length(d.xz) + _Cylinder.y * abs(d.y), _Extent.z);
    float pull = 1.0;
    float pixel = pixelAngle;
    if (viewer.w > 0.5)
    {
        front = min(front, viewerDistance * 0.95);
        pull = 1.0 - front / viewerDistance;
        pixel *= viewerDistance;
    }

    // Viewers below the horizon of a half sphere are exactly on the edge, where rounding could leave the grid.
    float2 g = saturate(OctahedralEncode(d)) * (_Grid.x - 1.0);
    float2 cell = min(floor(g), _Grid.x - 2.0);
    float2 f = g - cell;
    float3 a = float3(cell, 1.0 - max(f.x, f.y));
    float3 b = float3(cell + (f.x > f.y ? float2(1, 0) : float2(0, 1)), abs(f.x - f.y));
    float3 c = float3(cell + 1.0, min(f.x, f.y));

    // The view closest to the viewer first: its depth is the most reliable.
    SortViews(a, b);
    SortViews(b, c);
    SortViews(a, b);
    o.cells.x = PackCells(cell, a.xy, b.xy, c.xy);
    o.weights = float3(a.z, b.z, input.corner.z);

    // Nothing in the bounding cylinder can appear outside this range.
    float2 halfSize = CardHalfSize(d);
    float limit = 1.0 / pull;
    float2 columns = float2(-limit, limit);
    float2 rows = float2(-limit, limit);
    if (input.corner.z >= 0.0)
    {
        bool cut = (viewer.w < 0.5 || viewerDistance >= FARCARD_MIN_VIEWER_DISTANCE * _Extent.z)
            && (_Grid.w > 0.5 || d.y >= FARCARD_LOWEST_VIEWER);
        if (cut)
        {
            float2 strip = MergedStrip(LoadStrips(a.xy), LoadStrips(b.xy), LoadStrips(c.xy), input.corner.z);
            float margin = pixel / halfSize.x;
            columns.x = strip.x <= -1.0 ? -limit : max(strip.x - margin, -limit);
            columns.y = strip.y >= 1.0 ? limit : min(strip.y + margin, limit);
            if (strip.x >= strip.y)
                columns = 0.0;
        }

        // Neighbouring strips overlap by a fraction of a pixel so that rounding cannot open a gap.
        float bottom = input.corner.z / 4.0 - 1.0;
        float overlap = 0.05 * pixel / halfSize.y;
        rows.x = input.corner.z < 0.5 ? -limit : bottom - overlap;
        rows.y = input.corner.z > 6.5 ? limit : bottom + 0.25 + overlap;
    }

    float2 card = float2(input.corner.x < 0.5 ? columns.x : columns.y, input.corner.y < 0.5 ? rows.x : rows.y);
    card *= halfSize * pull;

    float3 right, up;
    ViewBasis(d, right, up);
    o.cardOS = d * front + right * card.x + up * card.y;
    o.texel = card / (2.0 * _Extent.xy) * _Grid.y;
    o.viewerOS = viewer;
    return o;
}

// Size of a pixel at distance 1 in object space, or its size for an orthographic camera.
float CameraPixelAngle()
{
    float pixel = 2.0 / (abs(UNITY_MATRIX_P._m11) * _ScreenParams.y);
    if (IsPerspectiveProjection())
        return pixel;   // distances and sizes scale together
    return pixel * length(TransformWorldToObjectDir(UNITY_MATRIX_V._m10_m11_m12, false));
}

float4 CameraViewer()
{
    float4 viewer = float4(TransformWorldToObjectDir(-GetViewForwardDir()), 0.0);
    if (IsPerspectiveProjection())
        viewer = float4(TransformWorldToObject(GetCameraPositionWS()) - _Center.xyz, 1.0);
    return viewer;
}

float3 CardToWorld(float3 positionOS)
{
    return TransformObjectToWorld(positionOS + _Center.xyz);
}

Varyings CardVertex(Attributes input)
{
    UNITY_SETUP_INSTANCE_ID(input);
    Varyings o = BuildCard(input, CameraViewer(), CameraPixelAngle());
    UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
    o.positionCS = TransformWorldToHClip(CardToWorld(o.cardOS));
    o.ambient = uint4(PackAmbient(AmbientSides[0]), PackAmbient(AmbientSides[1]), PackAmbient(AmbientSides[2]), PackAmbient(float3(0, 1, 0)));
    o.cells.y = PackAmbient(float3(0, -1, 0));
    return o;
}

// ---- Fragment

struct ViewSample
{
    float t;
    float4 albedo;      // a: coverage
    float3 normalOS;
    float smoothness;
    float confidence;   // 1 when the depth search ended on the surface
};

// Width of a texel of a baked view in object units.
float TexelSize()
{
    return 2.0 * _Extent.x / _Grid.y;
}

// start: guess for the distance to the surface along the ray
ViewSample SampleView(float2 cell, float3 origin, float3 ray, float lod, float start, uniform int steps)
{
    float3 d = OctahedralDecode(cell / (_Grid.x - 1.0));
    float3 right, up;
    ViewBasis(d, right, up);

    float3 q = float3(dot(origin, right), dot(origin, up), dot(origin, d)) / _Extent.xyz;
    float3 r = float3(dot(ray, right), dot(ray, up), dot(ray, d)) / _Extent.xyz;
    r.z = min(r.z, -1e-3);

    // Slide along the ray to the depth stored in this view.
    float inset = 0.5 * exp2(lod) / _Grid.y;
    float t = start;
    float2 uv = 0;
    float4 surface = 0;
    [unroll] for (int i = 0; i < steps; i++)
    {
        uv = (clamp((q.xy + r.xy * t) * 0.5 + 0.5, inset, 1.0 - inset) + cell) / _Grid.x;
        surface = SAMPLE_TEXTURE2D_LOD(_SurfaceAtlas, sampler_SurfaceAtlas, uv, lod);
        t = (surface.z * 2.0 - 1.0 - q.z) / r.z;
    }

    float2 position = q.xy + r.xy * t;
    uv = (clamp(position * 0.5 + 0.5, inset, 1.0 - inset) + cell) / _Grid.x;
    surface = SAMPLE_TEXTURE2D_LOD(_SurfaceAtlas, sampler_SurfaceAtlas, uv, lod);

    ViewSample s;
    s.t = t;
    float miss = abs(surface.z * 2.0 - 1.0 - q.z - r.z * t) * _Extent.z / TexelSize();
    s.confidence = exp2(-miss * FARCARD_MISS_FALLOFF) + 1e-4;
    s.albedo = SAMPLE_TEXTURE2D_LOD(_AlbedoAtlas, sampler_AlbedoAtlas, uv, lod);
    s.albedo.a *= all(abs(position) <= 1.0) ? 1.0 : 0.0;
    float2 n = surface.xy * 2.0 - 1.0;
    float nz = 1.0 - abs(n.x) - abs(n.y);
    n = nz >= 0.0 ? n : OctahedralFold(n);
    s.normalOS = normalize(right * n.x + up * n.y + d * nz);
    s.smoothness = surface.w;
    return s;
}

// Same as TransformObjectToWorldNormal, but without reading the inverse matrix from the instance buffer.
float3 NormalToWorld(float3 normalOS)
{
    float3x3 m = (float3x3)GetObjectToWorldMatrix();
    float3 x = cross(m[1], m[2]);
    float3 normal = float3(dot(x, normalOS), dot(cross(m[2], m[0]), normalOS), dot(cross(m[0], m[1]), normalOS));
    return SafeNormalize(dot(m[0], x) < 0.0 ? -normal : normal);
}

ImpostorSurface TraceImpostor(Varyings input)
{
    #if defined(LOD_FADE_CROSSFADE)
        LODFadeCrossFade(input.positionCS);
    #endif

    float3 ray = input.viewerOS.w > 0.5 ? normalize(input.cardOS - input.viewerOS.xyz) : -normalize(input.viewerOS.xyz);
    float2 dx = ddx(input.texel), dy = ddy(input.texel);
    float lod = clamp(0.5 * log2(max(max(dot(dx, dx), dot(dy, dy)), 1e-8)), 0.0, _Grid.z);

    // Start where the ray comes closest to the center, measured in proportions of the object: near the
    // axis of a tall one and near the ground plane of a flat one.
    float3 o = input.cardOS / _Cylinder.xyx, v = ray / _Cylinder.xyx;
    float start = -dot(o, v) / dot(v, v);

    ViewSample a = SampleView(UnpackCell(input.cells.x, 0), input.cardOS, ray, lod, start, 2);
    // Only a view that found the surface gives the next one a better start.
    start = a.albedo.a >= _Cutoff ? a.t : start;
    ViewSample b = SampleView(UnpackCell(input.cells.x, 1), input.cardOS, ray, lod, start, 2);
    start = a.albedo.a < _Cutoff && b.albedo.a >= _Cutoff ? b.t : start;
    ViewSample c = SampleView(UnpackCell(input.cells.x, 2), input.cardOS, ray, lod, start, 2);

    // A surface on the ray proves that something is there. An empty texel only says that the search ended
    // in the wrong place or that this one point is empty, so it counts less.
    float3 found = float3(a.albedo.a, b.albedo.a, c.albedo.a);
    float3 w = float3(input.weights.xy, 1.0 - input.weights.x - input.weights.y) * float3(a.confidence, b.confidence, c.confidence) * lerp(FARCARD_EMPTY_WEIGHT, 1.0, found);
    w /= w.x + w.y + w.z;
    w *= found;
    float coverage = w.x + w.y + w.z;

    #if !defined(_SHOW_STRIPS)
        clip(coverage - _Cutoff);
    #endif

    // Views can see past an edge that hides the background from here.
    float3 t = float3(a.t, b.t, c.t);
    float3 covered = found > 0.3 ? t : 1e9;
    float nearest = min(covered.x, min(covered.y, covered.z));
    w *= exp2(-max(t - nearest, 0.0) / TexelSize() * FARCARD_BEHIND_FALLOFF);
    w /= max(w.x + w.y + w.z, 1e-6);

    ImpostorSurface s;
    s.albedo = a.albedo.rgb * w.x + b.albedo.rgb * w.y + c.albedo.rgb * w.z;
    s.normalWS = NormalToWorld(a.normalOS * w.x + b.normalOS * w.y + c.normalOS * w.z);
    s.smoothness = a.smoothness * w.x + b.smoothness * w.y + c.smoothness * w.z;
    s.positionWS = CardToWorld(input.cardOS + ray * dot(w, t));
    #if defined(_SHOW_STRIPS)
        // Strips are tinted, and pixels that would be discarded are red.
        s.albedo = lerp(s.albedo, HsvToRgb(float3((input.weights.z + 1.0) / 9.0, 0.7, 0.9)), 0.5);
        if (coverage < _Cutoff)
        {
            s.albedo = float3(1, 0, 0);
            s.positionWS = CardToWorld(input.cardOS);
            s.normalWS = GetWorldSpaceNormalizeViewDir(s.positionWS);
        }
    #endif
    return s;
}

float ConservativeDepth(float4 positionCS, float cardDepth)
{
    float depth = positionCS.z / positionCS.w;
    #if UNITY_REVERSED_Z
        return min(depth, cardDepth);
    #else
        return max(depth * 0.5 + 0.5, cardDepth);
    #endif
}

void BuildLightingInputs(ImpostorSurface s, Varyings input, out InputData inputData, out SurfaceData surfaceData)
{
    inputData = (InputData)0;
    inputData.positionWS = s.positionWS;
    inputData.positionCS = input.positionCS;
    inputData.normalWS = s.normalWS;
    inputData.viewDirectionWS = GetWorldSpaceNormalizeViewDir(s.positionWS);
    inputData.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(input.positionCS);
    inputData.shadowMask = half4(1, 1, 1, 1);
    inputData.bakedGI = UnpackAmbient(input.ambient, input.cells.y, s.normalWS);
    #if defined(MAIN_LIGHT_CALCULATE_SHADOWS)
        inputData.shadowCoord = TransformWorldToShadowCoord(s.positionWS);
    #endif
    inputData.fogCoord = InitializeInputDataFog(float4(s.positionWS, 1.0), 0.0);

    surfaceData = (SurfaceData)0;
    surfaceData.albedo = s.albedo;
    surfaceData.metallic = _Metallic;
    surfaceData.smoothness = s.smoothness;
    surfaceData.normalTS = half3(0, 0, 1);
    surfaceData.occlusion = 1.0;
    surfaceData.alpha = 1.0;
}

#endif
