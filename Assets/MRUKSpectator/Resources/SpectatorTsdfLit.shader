Shader "MRUKSpectator/TsdfVertexColorLit"
{
    Properties
    {
        _Color ("Tint", Color) = (1, 1, 1, 1)
    }
    SubShader
    {
        Tags
        {
            "RenderType" = "Opaque"
            "Queue" = "Geometry"
            "RenderPipeline" = "UniversalPipeline"
        }

        Pass
        {
            Name "UniversalForward"
            Tags { "LightMode" = "UniversalForward" }

            Cull Off
            ZWrite On
            ZTest LEqual

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.5

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Color.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
                float4 color      : COLOR;
            };

            struct Varyings
            {
                float4 positionHCS   : SV_POSITION;
                float3 positionWS    : TEXCOORD0;
                float3 normalWS      : TEXCOORD1;
                float3 positionLocal : TEXCOORD2;
                float3 normalLocal   : TEXCOORD3;
                float4 color         : COLOR;
            };

            TEXTURE2D_ARRAY(_KeyframeRgbArray);
            SAMPLER(sampler_KeyframeRgbArray);
            TEXTURE2D_ARRAY(_KeyframeDepthArray);
            SAMPLER(sampler_KeyframeDepthArray);

            int _KeyframeCount;
            float4x4 _KeyframeRgbRoomToUv[12];
            float4x4 _KeyframeDepthRoomToClip[12];
            float4 _KeyframeDepthZParams[12];
            float4 _KeyframeOrigins[12];

            CBUFFER_START(UnityPerMaterial)
            float4 _Color;
            CBUFFER_END

            Varyings vert(Attributes input)
            {
                Varyings output;
                output.positionHCS = TransformObjectToHClip(input.positionOS.xyz);
                output.positionWS = TransformObjectToWorld(input.positionOS.xyz);
                output.normalWS = TransformObjectToWorldNormal(input.normalOS);
                output.positionLocal = input.positionOS.xyz;
                output.normalLocal = input.normalOS;
                output.color = input.color;
                return output;
            }

            half4 frag(Varyings input) : SV_Target
            {
                float3 normalWS = normalize(input.normalWS);
                float3 viewDir = normalize(GetCameraPositionWS() - input.positionWS);
                if (dot(normalWS, viewDir) < 0.0)
                {
                    normalWS = -normalWS;
                }

                // Fallback vertex albedo stored as perceptual sRGB UNorm8x4 -> decode to linear
                float3 vtxAlbedo = SRGBToLinear(saturate(input.color.rgb));

                float3 kfColorSum = float3(0.0, 0.0, 0.0);
                float kfWeightSum = 0.0;

                if (_KeyframeCount > 0)
                {
                    float3 nLocal = normalize(input.normalLocal);
                    [loop]
                    for (int k = 0; k < 12; k++)
                    {
                        if (k >= _KeyframeCount) break;

                        float4 rgbH = mul(_KeyframeRgbRoomToUv[k], float4(input.positionLocal, 1.0));
                        if (rgbH.z <= 0.15) continue;

                        float2 rgbUv = rgbH.xy / rgbH.z;
                        if (rgbUv.x <= 0.02 || rgbUv.x >= 0.98 || rgbUv.y <= 0.02 || rgbUv.y >= 0.98) continue;

                        // Depth-aware occlusion check against keyframe k's filtered depth map
                        float4 dClip = mul(_KeyframeDepthRoomToClip[k], float4(input.positionLocal, 1.0));
                        if (dClip.w <= 0.12) continue;

                        float2 dUv = (dClip.xy / dClip.w + 1.0) * 0.5;
                        if (dUv.x <= 0.01 || dUv.x >= 0.99 || dUv.y <= 0.01 || dUv.y >= 0.99) continue;

                        float denom = (dClip.z / dClip.w) + _KeyframeDepthZParams[k].y;
                        if (abs(denom) < 1e-6) continue;
                        float fragDepth = _KeyframeDepthZParams[k].x / denom;
                        if (fragDepth <= 0.1) continue;

                        float kfDepth = SAMPLE_TEXTURE2D_ARRAY_LOD(_KeyframeDepthArray, sampler_KeyframeDepthArray, dUv, k, 0).r;
                        if (kfDepth <= 0.1 || abs(fragDepth - kfDepth) > max(0.05, fragDepth * 0.035)) continue;

                        float3 toCam = _KeyframeOrigins[k].xyz - input.positionLocal;
                        float distSq = max(0.16, dot(toCam, toCam));
                        if (distSq > 5.76) continue;
                        float ndotv = dot(nLocal, toCam * rsqrt(distSq));
                        if (ndotv <= 0.18) continue;

                        float edgeFade = saturate(min(min(rgbUv.x, 1.0 - rgbUv.x), min(rgbUv.y, 1.0 - rgbUv.y)) * 12.0);
                        float wBase = (ndotv * ndotv * edgeFade) / distSq;
                        float w = wBase * wBase;

                        float3 kfSrgb = SAMPLE_TEXTURE2D_ARRAY_LOD(_KeyframeRgbArray, sampler_KeyframeRgbArray, rgbUv, k, 0).rgb;
                        kfColorSum += SRGBToLinear(saturate(kfSrgb)) * w;
                        kfWeightSum += w;
                    }
                }

                float3 albedo = (kfWeightSum > 1e-5) ? (kfColorSum / kfWeightSum) : vtxAlbedo;

                // Passthrough-preserving relief shading: keeps real-world textures vibrant while revealing 3D shape
                Light mainLight = GetMainLight();
                float ndotl = saturate(dot(normalWS, normalize(mainLight.direction)));
                float headDot = saturate(dot(normalWS, viewDir));
                float relief = saturate(ndotl * 0.55 + headDot * 0.45);
                float shade = lerp(0.84, 1.10, relief);

                float3 lit = albedo * _Color.rgb * shade;
                return half4(lit, 1.0);
            }
            ENDHLSL
        }
    }
}
