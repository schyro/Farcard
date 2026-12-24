Shader "Farcard/Impostor"
{
    Properties
    {
        [NoScaleOffset] _AlbedoAtlas ("Albedo Atlas", 2D) = "white" {}
        [NoScaleOffset] _SurfaceAtlas ("Surface Atlas", 2D) = "gray" {}
        [NoScaleOffset] _StripTexture ("Strips", 2D) = "black" {}
        _Cutoff ("Coverage Cutoff", Range(0.05, 0.95)) = 0.5
        _Metallic ("Metallic", Range(0, 1)) = 0
        _CardShadowBias ("Shadow Bias (texels)", Range(0, 16)) = 6
        [Toggle(_SHOW_STRIPS)] _ShowStrips ("Show Strips", Float) = 0
        [HideInInspector] _Center ("Center", Vector) = (0, 0, 0, 0)
        [HideInInspector] _Extent ("Extent", Vector) = (1, 1, 1, 0)
        [HideInInspector] _Cylinder ("Cylinder", Vector) = (1, 1, 0, 0)
        [HideInInspector] _Grid ("Grid", Vector) = (12, 160, 0, 0)
    }

    SubShader
    {
        // Static batching would bake the transform into the vertices and lose object space.
        Tags
        {
            "RenderPipeline" = "UniversalPipeline"
            "RenderType" = "TransparentCutout"
            "Queue" = "AlphaTest"
            "DisableBatching" = "True"
            "UniversalMaterialType" = "Lit"
        }
        Cull Off

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }

            HLSLPROGRAM
            #pragma target 4.5
            #pragma exclude_renderers gles3 glcore
            #pragma vertex CardVertex
            #pragma fragment Fragment

            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _ADDITIONAL_LIGHTS
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_BLENDING
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_BOX_PROJECTION
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_ATLAS
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile_fragment _ _SCREEN_SPACE_OCCLUSION
            #pragma shader_feature_local_fragment _SHOW_STRIPS
            #pragma multi_compile_fragment _ _LIGHT_COOKIES
            #pragma multi_compile _ _LIGHT_LAYERS
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #pragma multi_compile _ LOD_FADE_CROSSFADE
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/RenderingLayers.hlsl"
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Fog.hlsl"
            #pragma multi_compile_instancing
            #pragma instancing_options renderinglayer
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DOTS.hlsl"

            #include "FarcardCommon.hlsl"

            half4 Fragment(Varyings input, out float depth : FARCARD_DEPTH) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(input);
                ImpostorSurface s = TraceImpostor(input);
                depth = ConservativeDepth(TransformWorldToHClip(s.positionWS), input.positionCS.z);

                InputData inputData;
                SurfaceData surfaceData;
                BuildLightingInputs(s, input.positionCS, inputData, surfaceData);
                half4 color = UniversalFragmentPBR(inputData, surfaceData);
                color.rgb = MixFog(color.rgb, inputData.fogCoord);
                return half4(color.rgb, 1);
            }
            ENDHLSL
        }

        Pass
        {
            Name "GBuffer"
            Tags { "LightMode" = "UniversalGBuffer" }

            HLSLPROGRAM
            #pragma target 4.5
            #pragma exclude_renderers gles3 glcore
            #pragma vertex CardVertex
            #pragma fragment Fragment

            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_BLENDING
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_BOX_PROJECTION
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile_fragment _ _RENDER_PASS_ENABLED
            #pragma shader_feature_local_fragment _SHOW_STRIPS
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #pragma multi_compile _ LOD_FADE_CROSSFADE
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/RenderingLayers.hlsl"
            #pragma multi_compile_instancing
            #pragma instancing_options renderinglayer
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DOTS.hlsl"

            #include "FarcardCommon.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/GBufferOutput.hlsl"
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/GBufferOutputFormat.hlsl"

            GBufferFragOutput Fragment(Varyings input, out float depth : FARCARD_DEPTH)
            {
                UNITY_SETUP_INSTANCE_ID(input);
                ImpostorSurface s = TraceImpostor(input);
                depth = ConservativeDepth(TransformWorldToHClip(s.positionWS), input.positionCS.z);

                InputData inputData;
                SurfaceData surfaceData;
                BuildLightingInputs(s, input.positionCS, inputData, surfaceData);
                inputData.positionCS.z = depth;

                BRDFData brdf;
                InitializeBRDFData(surfaceData, brdf);
                Light light = GetMainLight(inputData.shadowCoord, inputData.positionWS, inputData.shadowMask);
                MixRealtimeAndBakedGI(light, inputData.normalWS, inputData.bakedGI, inputData.shadowMask);
                half3 gi = GlobalIllumination(brdf, (BRDFData)0, 0, inputData.bakedGI, surfaceData.occlusion,
                    inputData.positionWS, inputData.normalWS, inputData.viewDirectionWS, inputData.normalizedScreenSpaceUV);
                return PackGBuffersBRDFData(brdf, inputData, surfaceData.smoothness, gi, surfaceData.occlusion);
            }
            ENDHLSL
        }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }
            ColorMask 0

            HLSLPROGRAM
            #pragma target 4.5
            #pragma exclude_renderers gles3 glcore
            #pragma vertex ShadowVertex
            #pragma fragment Fragment
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW
            #pragma multi_compile _ LOD_FADE_CROSSFADE
            #pragma multi_compile_instancing
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DOTS.hlsl"

            #include "FarcardCommon.hlsl"

            float3 _LightDirection;
            float3 _LightPosition;

            // The card turns to the light instead of the camera.
            Varyings ShadowVertex(Attributes input)
            {
                UNITY_SETUP_INSTANCE_ID(input);
                #if defined(_CASTING_PUNCTUAL_LIGHT_SHADOW)
                    float4 viewer = float4(TransformWorldToObject(_LightPosition) - _Center.xyz, 1.0);
                #else
                    float4 viewer = float4(TransformWorldToObjectDir(_LightDirection), 0.0);
                #endif
                Varyings o = BuildCard(input, viewer, 0.0);
                o.positionCS = ApplyShadowClamping(TransformWorldToHClip(CardToWorld(o.cardOS)));
                return o;
            }

            half4 Fragment(Varyings input, out float depth : FARCARD_DEPTH) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(input);
                ImpostorSurface s = TraceImpostor(input);
                float3 toLight = TransformObjectToWorldDir(input.viewerOS.w > 0.5
                    ? input.viewerOS.xyz - input.cardOS : input.viewerOS.xyz);
                float3 positionWS = ApplyShadowBias(s.positionWS, toLight, toLight);
                positionWS -= TransformObjectToWorldDir(TransformWorldToObjectDir(toLight) * (_CardShadowBias * TexelSize()), false);
                depth = ConservativeDepth(TransformWorldToHClip(positionWS), input.positionCS.z);
                return 0;
            }
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }
            ColorMask R

            HLSLPROGRAM
            #pragma target 4.5
            #pragma exclude_renderers gles3 glcore
            #pragma vertex CardVertex
            #pragma fragment Fragment
            #pragma multi_compile _ LOD_FADE_CROSSFADE
            #pragma multi_compile_instancing
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DOTS.hlsl"

            #include "FarcardCommon.hlsl"

            half Fragment(Varyings input, out float depth : FARCARD_DEPTH) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(input);
                ImpostorSurface s = TraceImpostor(input);
                depth = ConservativeDepth(TransformWorldToHClip(s.positionWS), input.positionCS.z);
                return depth;
            }
            ENDHLSL
        }

        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormals" }

            HLSLPROGRAM
            #pragma target 4.5
            #pragma exclude_renderers gles3 glcore
            #pragma vertex CardVertex
            #pragma fragment Fragment
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT
            #pragma multi_compile _ LOD_FADE_CROSSFADE
            #pragma multi_compile_instancing
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DOTS.hlsl"

            #include "FarcardCommon.hlsl"

            half4 Fragment(Varyings input, out float depth : FARCARD_DEPTH) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(input);
                ImpostorSurface s = TraceImpostor(input);
                depth = ConservativeDepth(TransformWorldToHClip(s.positionWS), input.positionCS.z);
                #if defined(_GBUFFER_NORMALS_OCT)
                    float2 oct = saturate(PackNormalOctQuadEncode(s.normalWS) * 0.5 + 0.5);
                    return half4(PackFloat2To888(oct), 0);
                #else
                    return half4(s.normalWS, 0);
                #endif
            }
            ENDHLSL
        }
    }
}
