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
CBUFFER_END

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
    nointerpolation float4 cells : TEXCOORD3;       // first and second view
    nointerpolation float4 weights : TEXCOORD4;     // blend weights, strip index
    nointerpolation float2 lastCell : TEXCOORD5;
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

// Corner of the card in units of its half size.
//   shrink: smallest scale perspective gives to a point behind the card
//   sag:    how far points move vertically because the viewer is below the lowest baked view, in half heights
//   pixel:  one screen pixel in half sizes
float2 CardCorner(float3 corner, uint2 a, uint2 b, uint2 c, float shrink, float sag, float2 pixel)
{
    if (corner.z < 0.0)
        return corner.xy * 2.0 - 1.0;

    float bottom = corner.z / 4.0 - 1.0;
    float top = bottom + 0.25;

    // Rows of the silhouette that perspective or the lower viewer can bring into this strip.
    float from = min(bottom, bottom / shrink) - sag - pixel.y;
    float to = max(top, top / shrink) + sag + pixel.y;

    float2 range = float2(1.0, -1.0);
    [loop]
    for (uint i = 0; i < 8; i++)
    {
        float rowBottom = i / 4.0 - 1.0;
        if (rowBottom < to && rowBottom + 0.25 > from)
        {
            float2 strip = MergedStrip(a, b, c, i);
            if (strip.x < strip.y)
                range = float2(min(range.x, strip.x), max(range.y, strip.y));
        }
    }
    if (range.x > range.y)
        return 0.0;

    // Perspective pulls edges towards the center: only an edge on the far side has to follow.
    range.x = min(range.x, range.x * shrink) - pixel.x;
    range.y = max(range.y, range.y * shrink) + pixel.x;

    // Neighbouring strips overlap by a fraction of a pixel so that rounding cannot open a gap.
    float2 rows = float2(bottom, top) + float2(-0.05, 0.05) * pixel.y;
    return clamp(float2(corner.x < 0.5 ? range.x : range.y, corner.y < 0.5 ? rows.x : rows.y), -1.0, 1.0);
}

// viewer: position relative to the object center (w = 1) or direction towards the viewer (w = 0), object space
// pixelAngle: size of a pixel at distance 1, or its size when the viewer is a direction
Varyings BuildCard(Attributes input, float4 viewer, float pixelAngle)
{
    Varyings o = (Varyings)0;
    UNITY_TRANSFER_INSTANCE_ID(input, o);

    float viewerDistance = length(viewer.xyz);
    float3 d = viewer.xyz / viewerDistance;
    float reach = min(_Cylinder.x * length(d.xz) + _Cylinder.y * abs(d.y), _Extent.z);
    float front = reach;
    float shrink = 1.0;
    float pixel = pixelAngle;
    if (viewer.w > 0.5)
    {
        front = min(front, viewerDistance * 0.95);
        shrink = (viewerDistance - front) / (viewerDistance + reach);
        pixel *= viewerDistance - front;
    }

    float2 g = OctahedralEncode(d) * (_Grid.x - 1.0);
    float2 cell = min(floor(g), _Grid.x - 2.0);
    float2 f = g - cell;
    o.cells = float4(cell, cell + (f.x > f.y ? float2(1, 0) : float2(0, 1)));
    o.lastCell = cell + 1.0;
    o.weights = float4(1.0 - max(f.x, f.y), abs(f.x - f.y), min(f.x, f.y), input.corner.z);

    // A half sphere has no views from below. The side views are used there, and tilting them
    // moves points up or down by their depth.
    float2 halfSize = CardHalfSize(d);
    float sag = _Grid.w < 0.5 && d.y < 0.0 ? (_Cylinder.x * -d.y + _Cylinder.y * (1.0 - length(d.xz))) / halfSize.y : 0.0;

    float2 card = CardCorner(input.corner,
        LoadStrips(o.cells.xy), LoadStrips(o.cells.zw), LoadStrips(o.lastCell),
        shrink, sag, pixel / halfSize) * halfSize;

    // Perspective only shrinks the silhouette on the card, because everything lies behind it.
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
    return o;
}

// ---- Fragment

struct ViewSample
{
    float t;
    float4 albedo;      // a: coverage
    float3 normalOS;
    float smoothness;
};

ViewSample SampleView(float2 cell, float3 origin, float3 ray, float lod)
{
    float3 d = OctahedralDecode(cell / (_Grid.x - 1.0));
    float3 right, up;
    ViewBasis(d, right, up);

    float3 q = float3(dot(origin, right), dot(origin, up), dot(origin, d)) / _Extent.xyz;
    float3 r = float3(dot(ray, right), dot(ray, up), dot(ray, d)) / _Extent.xyz;
    r.z = min(r.z, -1e-3);

    // Slide along the ray to the depth stored in this view, starting from the center plane.
    float inset = 0.5 * exp2(lod) / _Grid.y;
    float t = -q.z / r.z;
    float2 uv = 0;
    float4 surface = 0;
    for (int i = 0; i < 2; i++)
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
    s.albedo = SAMPLE_TEXTURE2D_LOD(_AlbedoAtlas, sampler_AlbedoAtlas, uv, lod);
    s.albedo.a *= all(abs(position) <= 1.0) ? 1.0 : 0.0;
    float2 n = surface.xy * 2.0 - 1.0;
    s.normalOS = right * n.x + up * n.y + d * sqrt(saturate(1.0 - dot(n, n)));
    s.smoothness = surface.w;
    return s;
}

ImpostorSurface TraceImpostor(Varyings input)
{
    #if defined(LOD_FADE_CROSSFADE)
        LODFadeCrossFade(input.positionCS);
    #endif

    float3 ray = input.viewerOS.w > 0.5 ? normalize(input.cardOS - input.viewerOS.xyz) : -normalize(input.viewerOS.xyz);
    float2 dx = ddx(input.texel), dy = ddy(input.texel);
    float lod = clamp(0.5 * log2(max(max(dot(dx, dx), dot(dy, dy)), 1e-8)), 0.0, _Grid.z);

    ViewSample a = SampleView(input.cells.xy, input.cardOS, ray, lod);
    ViewSample b = SampleView(input.cells.zw, input.cardOS, ray, lod);
    ViewSample c = SampleView(input.lastCell, input.cardOS, ray, lod);

    float3 w = input.weights.xyz * float3(a.albedo.a, b.albedo.a, c.albedo.a);
    float coverage = w.x + w.y + w.z;
    clip(coverage - _Cutoff);
    w /= coverage;

    ImpostorSurface s;
    s.albedo = a.albedo.rgb * w.x + b.albedo.rgb * w.y + c.albedo.rgb * w.z;
    s.normalWS = TransformObjectToWorldNormal(a.normalOS * w.x + b.normalOS * w.y + c.normalOS * w.z);
    s.smoothness = a.smoothness * w.x + b.smoothness * w.y + c.smoothness * w.z;
    s.positionWS = CardToWorld(input.cardOS + ray * dot(w, float3(a.t, b.t, c.t)));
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

void BuildLightingInputs(ImpostorSurface s, float4 positionCS, out InputData inputData, out SurfaceData surfaceData)
{
    inputData = (InputData)0;
    inputData.positionWS = s.positionWS;
    inputData.positionCS = positionCS;
    inputData.normalWS = s.normalWS;
    inputData.viewDirectionWS = GetWorldSpaceNormalizeViewDir(s.positionWS);
    inputData.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(positionCS);
    inputData.shadowMask = half4(1, 1, 1, 1);
    inputData.bakedGI = SampleSH(s.normalWS);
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
