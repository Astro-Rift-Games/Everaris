// Local presentation only: blurred occlusion mask with a smooth, inward-only clear fade and noise erosion.
Shader "Grimhold/Visibility/VisionFog"
{
    Properties
    {
        _FogColor ("Fog Color", Color) = (0.38, 0.4, 0.46, 0.6)
        _InsideDensity ("Inside Density", Range(0, 1)) = 0.18
        _NoiseScale ("Noise Scale", Float) = 0.12
        _NoiseStrength ("Noise Strength", Range(0, 1)) = 0.45
        _WindVelocity ("Wind Velocity", Vector) = (0.06, 0.02, 0, 0)
        _PixelsPerUnit ("Pixels Per Unit", Float) = 16
        _VisionMask ("Vision Mask", 2D) = "black" {}
        _MaskWorldRect ("Mask World Rect", Vector) = (0, 0, 1, 1)
        _EdgeBreakup ("Edge Breakup", Range(0, 0.45)) = 0.25
        _FarFogStart ("Far Fog Start", Float) = 4
        _FarFogEnd ("Far Fog End", Float) = 10
        _FarFogDensity ("Far Fog Density", Range(0, 1)) = 0.5
        _VisionOrigin ("Vision Origin", Vector) = (0, 0, 0, 0)
        _VisionClearStrength ("Vision Clear Strength", Range(0, 1)) = 0
    }
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "Queue" = "Transparent" "RenderType" = "Transparent" "IgnoreProjector" = "True" }
        Pass
        {
            // Sorting layers place this 2D overlay above the world, irrespective of world depth.
            ZTest Always
            ZWrite Off
            Cull Off
            Blend SrcAlpha OneMinusSrcAlpha

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            TEXTURE2D(_VisionMask);
            SAMPLER(sampler_VisionMask);

            // Must match VisionFogLightRules.MaxLights. (x, y, radius, strength) per visible lit light.
            #define MAX_FOG_LIGHTS 16
            float4 _FogLights[MAX_FOG_LIGHTS];
            // Parallel to _FogLights: (r, g, b, 1) tint of each light, in the shader's colour space.
            float4 _FogLightColors[MAX_FOG_LIGHTS];
            float _FogLightCount;
            float _LightClearStrength;
            float _LightInnerRatio;
            // 0 keeps the fog colour exactly as without lights; the glow is the lit mist left in tinted fog.
            float _LightTintStrength;
            float _LightTintGlow;

            // Must match FogImpulseRules.MaxImpulses. (x, y, age seconds, power) per live impulse; age is set on the CPU.
            #define MAX_FOG_IMPULSES 8
            float4 _FogImpulses[MAX_FOG_IMPULSES];
            float _FogImpulseCount;
            float _ImpulseSpeed;
            float _ImpulseWidth;
            float _ImpulseDisplacement;
            float _ImpulseClearStrength;
            float _ImpulseDuration;

            CBUFFER_START(UnityPerMaterial)
                float4 _FogColor;
                float4 _WindVelocity;
                float4 _VisionOrigin;
                float4 _MaskWorldRect;
                float _InsideDensity;
                float _NoiseScale;
                float _NoiseStrength;
                float _PixelsPerUnit;
                float _EdgeBreakup;
                float _FarFogStart;
                float _FarFogEnd;
                float _FarFogDensity;
                float _VisionClearStrength;
            CBUFFER_END

            struct Attributes { float4 positionOS : POSITION; };
            struct Varyings { float4 positionCS : SV_POSITION; float2 positionWS : TEXCOORD0; };

            Varyings Vert(Attributes input)
            {
                Varyings output;
                float3 world = TransformObjectToWorld(input.positionOS.xyz);
                output.positionCS = TransformWorldToHClip(world);
                output.positionWS = world.xy;
                return output;
            }

            float Hash(float2 p)
            {
                // Sine-free hash: sin() of large arguments loses GPU precision and bands the noise.
                float3 p3 = frac(float3(p.xyx) * 0.1031);
                p3 += dot(p3, p3.yzx + 33.33);
                return frac((p3.x + p3.y) * p3.z);
            }

            float ValueNoise(float2 p)
            {
                float2 cell = floor(p);
                float2 f = frac(p);
                float2 u = f * f * (3.0 - 2.0 * f);
                return lerp(lerp(Hash(cell), Hash(cell + float2(1, 0)), u.x),
                            lerp(Hash(cell + float2(0, 1)), Hash(cell + float2(1, 1)), u.x), u.y);
            }

            float Fbm(float2 p)
            {
                return (ValueNoise(p) * 0.5 + ValueNoise(p * 2.03 + float2(17.2, 9.1)) * 0.25
                    + ValueNoise(p * 4.11 + float2(31.7, 47.3)) * 0.125) / 0.875;
            }

            float SampleMask(float2 uv)
            {
                if (any(uv < 0.0) || any(uv > 1.0))
                    return 0.0;
                return SAMPLE_TEXTURE2D(_VisionMask, sampler_VisionMask, uv).r;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                float2 p = input.positionWS;
                if (_PixelsPerUnit > 0.0)
                    p = (floor(p * _PixelsPerUnit) + 0.5) / _PixelsPerUnit;

                // Impulses (attacks, impacts, magic): an expanding ring thins the fog and pushes its noise outward.
                // Runs before the noise samples so the displacement moves both existing evaluations; no extra noise.
                float pulseClear = 0.0;
                float2 pulseDisplacement = 0.0;
                int impulseCount = (int)_FogImpulseCount;
                float impulseWidth = max(_ImpulseWidth, 1e-3);
                for (int k = 0; k < MAX_FOG_IMPULSES; k++)
                {
                    if (k >= impulseCount)
                        break;
                    float4 impulse = _FogImpulses[k];
                    float2 fromImpulse = p - impulse.xy;
                    float dist = length(fromImpulse);
                    float radius = impulse.z * _ImpulseSpeed;
                    float envelope = impulse.w * saturate(1.0 - impulse.z / max(_ImpulseDuration, 1e-4));
                    float ringOffset = dist - radius;
                    float ring = exp(-(ringOffset * ringOffset) / (2.0 * impulseWidth * impulseWidth));
                    float inner = 0.5 * saturate(1.0 - dist / (radius + 1e-4));
                    pulseClear = max(pulseClear, saturate(envelope * (ring * 0.95 + inner)));
                    pulseDisplacement += fromImpulse / max(dist, 1e-4) * (envelope * ring * _ImpulseDisplacement);
                }

                float2 noisePosition = (p + pulseDisplacement) * _NoiseScale + _Time.y * _WindVelocity.xy * _NoiseScale;
                float noise1 = Fbm(noisePosition);
                float noise2 = Fbm(noisePosition + float2(83.4, 129.7));
                // Guard the initial no-viewer state, before a mask has been rendered.
                float2 rectSize = max(_MaskWorldRect.zw, float2(1e-4, 1e-4));
                float2 uv = (p - _MaskWorldRect.xy) / rectSize;
                float mask = SampleMask(uv);
                float threshold = 0.5 + noise2 * _EdgeBreakup;
                float clear = saturate((mask - threshold) / max(1.0 - threshold, 1e-4));
                clear *= (1.0 - _FarFogDensity * smoothstep(_FarFogStart,
                    max(_FarFogEnd, _FarFogStart + 1e-4), distance(p, _VisionOrigin.xy))) * _VisionClearStrength;
                // Lights the viewer can see thin the fog around them (shared torchlight).
                float lit = 0.0;
                float3 tintSum = 0.0;
                float tintWeight = 0.0;
                int lightCount = (int)_FogLightCount;
                for (int i = 0; i < MAX_FOG_LIGHTS; i++)
                {
                    if (i >= lightCount)
                        break;
                    float4 fogLight = _FogLights[i];
                    float reach = 1.0 - smoothstep(fogLight.z * _LightInnerRatio, fogLight.z, distance(p, fogLight.xy));
                    float influence = reach * fogLight.w;
                    lit = max(lit, influence);
                    tintSum += _FogLightColors[i].rgb * influence;
                    tintWeight += influence;
                }
                clear = max(clear, lit * _LightClearStrength * _VisionClearStrength);
                clear = max(clear, pulseClear * _ImpulseClearStrength * _VisionClearStrength);
                float alpha = _FogColor.a * lerp(1.0 - _NoiseStrength, 1.0, noise1)
                    * lerp(1.0, _InsideDensity, clear);
                // Lights tint the fog with their own colour; the lit mist (noise-modulated) keeps it from reading flat.
                // Without a contributing light, or at _LightTintStrength 0, this leaves colour and alpha unchanged.
                float tintMix = saturate(tintWeight) * _LightTintStrength * _VisionClearStrength;
                float mist = lerp(0.55, 1.0, noise1);
                // Capped at 1 per channel: the project Bloom threshold is 1.05, and the fog must never bloom.
                float3 litTint = min(tintSum / max(tintWeight, 1e-4) * (1.0 + _LightTintGlow * mist), 1.0);
                float3 rgb = lerp(_FogColor.rgb, litTint, tintMix);
                alpha = saturate(alpha + tintMix * _LightTintGlow * 0.25 * mist);
                return half4(rgb, alpha);
            }
            ENDHLSL
        }
    }
}
