#ifndef FARCARD_COMMON_INCLUDED
#define FARCARD_COMMON_INCLUDED

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
#if defined(LOD_FADE_CROSSFADE)
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/LODCrossFade.hlsl"
#endif

TEXTURE2D(_AlbedoAtlas);    SAMPLER(sampler_AlbedoAtlas);
TEXTURE2D(_SurfaceAtlas);   SAMPLER(sampler_SurfaceAtlas);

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
    float3 corner : POSITION;   // card corners, -1 to 1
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
    nointerpolation float4 weights : TEXCOORD4;     // blend weights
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

// viewer: position relative to the object center (w = 1) or direction towards the viewer (w = 0), object space
Varyings BuildCard(Attributes input, float4 viewer)
{
    Varyings o = (Varyings)0;
    UNITY_TRANSFER_INSTANCE_ID(input, o);

    float3 d = normalize(viewer.xyz);
    float horizontal = length(d.xz);
    float front = min(_Cylinder.x * horizontal + _Cylinder.y * abs(d.y), _Extent.z);
    if (viewer.w > 0.5)
        front = min(front, length(viewer.xyz) * 0.95);

    // Seen from d, the bounding cylinder fits this rectangle. Perspective only shrinks it,
    // because everything lies behind the card.
    float2 halfSize = float2(_Cylinder.x, _Cylinder.x * abs(d.y) + _Cylinder.y * horizontal);
    halfSize *= 1.0 + 2.0 / _Grid.y;

    float3 right, up;
    ViewBasis(d, right, up);
    float2 card = input.corner.xy * halfSize;
    o.cardOS = d * front + right * card.x + up * card.y;
    o.texel = card / (2.0 * _Extent.xy) * _Grid.y;
    o.viewerOS = viewer;

    float2 g = OctahedralEncode(d) * (_Grid.x - 1.0);
    float2 cell = min(floor(g), _Grid.x - 2.0);
    float2 f = g - cell;
    o.cells = float4(cell, cell + (f.x > f.y ? float2(1, 0) : float2(0, 1)));
    o.lastCell = cell + 1.0;
    o.weights = float4(1.0 - max(f.x, f.y), abs(f.x - f.y), min(f.x, f.y), 0.0);
    return o;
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
    Varyings o = BuildCard(input, CameraViewer());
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
