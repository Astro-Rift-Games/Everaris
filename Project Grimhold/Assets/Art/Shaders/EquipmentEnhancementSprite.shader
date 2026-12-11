Shader "Grimhold/Presentation/EquipmentEnhancementSprite"
{
    // Additive overlay drawn over an equipped sprite (presentation only). It mirrors the sprite of the piece it decorates
    // and adds, inside the silhouette only: an inner rim from the alpha edge, a shine band that sweeps the sprite and
    // pixel-sized glints in the colors of the socketed gems. Per-piece values arrive through a MaterialPropertyBlock, so
    // every overlay shares this one material. Unlit like HitFlashSprite: the 2D lights do not dim it.
    Properties
    {
        [PerRendererData] _MainTex ("Sprite Texture", 2D) = "white" {}
        [HDR] _RimColor ("Rim Color", Color) = (1,1,1,1)
        _RimIntensity ("Rim Intensity", Float) = 0
        [HDR] _ShineColor ("Shine Color", Color) = (1,1,1,1)
        _ShineIntensity ("Shine Intensity", Float) = 0
        _ShinePeriod ("Shine Period (seconds)", Float) = 3
        _ShineSpan ("Shine Span (sprite units)", Float) = 2.4
        _ShineWidth ("Shine Width (sprite units)", Float) = 0.28
        _GlintCount ("Glint Color Count", Float) = 0
        _GlintRate ("Glint Rate", Float) = 1
        _GlintDensity ("Glint Density", Range(0, 0.3)) = 0.06
        [HDR] _GemColor0 ("Gem Color 0", Color) = (0,0,0,0)
        [HDR] _GemColor1 ("Gem Color 1", Color) = (0,0,0,0)
        [HDR] _GemColor2 ("Gem Color 2", Color) = (0,0,0,0)
        [HDR] _GemColor3 ("Gem Color 3", Color) = (0,0,0,0)
        [HDR] _GemColor4 ("Gem Color 4", Color) = (0,0,0,0)
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "Queue"="Transparent" "RenderType"="Transparent" }
        Cull Off
        ZWrite Off
        Blend SrcAlpha One

        // Like URP 17's Sprite-Unlit-Default, an unlit pass is usable by the 2D Renderer.
        Pass
        {
            Tags { "LightMode"="SRPDefaultUnlit" }
            HLSLPROGRAM
            #pragma vertex EnhanceVertex
            #pragma fragment EnhanceFragment
            #pragma multi_compile_instancing
            #pragma multi_compile _ SKINNED_SPRITE
            #include "Packages/com.unity.render-pipelines.universal/Shaders/2D/Include/Core2D.hlsl"

            struct Attributes
            {
                COMMON_2D_INPUTS
                half4 color : COLOR;
                UNITY_SKINNED_VERTEX_INPUTS
            };
            struct Varyings
            {
                COMMON_2D_OUTPUTS
                half alpha : COLOR;
                float2 localPos : TEXCOORD4;
            };
            #include "Packages/com.unity.render-pipelines.universal/Shaders/2D/Include/2DCommon.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _RimColor;
                half _RimIntensity;
                half4 _ShineColor;
                half _ShineIntensity;
                float _ShinePeriod;
                float _ShineSpan;
                float _ShineWidth;
                float _GlintCount;
                float _GlintRate;
                half _GlintDensity;
                half4 _GemColor0;
                half4 _GemColor1;
                half4 _GemColor2;
                half4 _GemColor3;
                half4 _GemColor4;
            CBUFFER_END

            Varyings EnhanceVertex(Attributes input)
            {
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_SKINNED_VERTEX_COMPUTE(input);
                SetUpSpriteInstanceProperties();
                input.positionOS = UnityFlipSprite(input.positionOS, unity_SpriteProps.xy);
                Varyings output = CommonUnlitVertex(input);
                // The SpriteRenderer color only fades the overlay (EntityVisibilityPresenter writes its alpha).
                output.alpha = input.color.a * unity_SpriteColor.a;
                output.localPos = input.positionOS.xy;
                return output;
            }

            float Hash21(float2 p)
            {
                p = frac(p * float2(123.34, 456.21));
                p += dot(p, p + 45.32);
                return frac(p.x * p.y);
            }

            half4 GemColorAt(int index)
            {
                if (index <= 0) return _GemColor0;
                if (index == 1) return _GemColor1;
                if (index == 2) return _GemColor2;
                if (index == 3) return _GemColor3;
                return _GemColor4;
            }

            // Brightness of the twinkle that starts in one texel (0 when the texel is not a glint seed).
            half GlintPulse(float2 cell)
            {
                float seed = Hash21(cell);
                if (seed > _GlintDensity) return 0;
                float phase = frac(_Time.y * _GlintRate * 0.4 + Hash21(cell + 17.31));
                half pulse = saturate(1.0 - abs(phase - 0.5) * 7.0);
                return pulse * pulse;
            }

            half4 EnhanceFragment(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                half coverage = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, input.uv).a;
                if (coverage <= 0.01h) return half4(0, 0, 0, 0);

                float2 size;
                _MainTex.GetDimensions(size.x, size.y);
                float2 texel = 1.0 / size;
                half3 color = 0;

                // Inner rim: an opaque texel with a transparent 4-neighbour. The sprite mesh never draws outside its silhouette.
                if (_RimIntensity > 0)
                {
                    half minNeighbour = min(
                        min(SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, input.uv + float2(texel.x, 0)).a,
                            SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, input.uv - float2(texel.x, 0)).a),
                        min(SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, input.uv + float2(0, texel.y)).a,
                            SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, input.uv - float2(0, texel.y)).a));
                    half edge = coverage * (1.0h - minNeighbour);
                    color += _RimColor.rgb * (_RimIntensity * edge);
                }

                // Shine: one diagonal band per period, travelling over a longer span so the sprite rests between sweeps.
                if (_ShineIntensity > 0)
                {
                    float travel = frac(_Time.y / max(_ShinePeriod, 0.1));
                    float along = dot(input.localPos, float2(0.7071, 0.7071)) / _ShineSpan;
                    float offset = frac(along - travel + 0.5) - 0.5;
                    half band = saturate(1.0 - abs(offset) * _ShineSpan / max(_ShineWidth, 0.001));
                    band = band * band * (3.0h - 2.0h * band);
                    color += _ShineColor.rgb * (_ShineIntensity * band * coverage);
                }

                // Glints: a few texels twinkle (plus-shaped), each in one of the socketed gem colors.
                if (_GlintCount > 0.5)
                {
                    float2 cell = floor(input.uv * size);
                    float2 offsets[5] = { float2(0, 0), float2(1, 0), float2(-1, 0), float2(0, 1), float2(0, -1) };
                    [unroll]
                    for (int i = 0; i < 5; i++)
                    {
                        float2 seedCell = cell + offsets[i];
                        half pulse = GlintPulse(seedCell);
                        if (pulse <= 0) continue;
                        int pick = (int)floor(Hash21(seedCell + 3.7) * _GlintCount);
                        half weight = i == 0 ? 1.0h : 0.45h;
                        color += GemColorAt(pick).rgb * (pulse * weight * 1.6h * coverage);
                    }
                }

                return half4(color, input.alpha);
            }
            ENDHLSL
        }
    }
}
