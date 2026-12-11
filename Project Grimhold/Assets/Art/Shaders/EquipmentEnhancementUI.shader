Shader "Grimhold/Presentation/EquipmentEnhancementUI"
{
    // Slot enhancement effects for the inventory UI (presentation only). ONE material is shared by every layer of every cell;
    // the per-cell parameters ride in the vertex data written by ItemEnhancementGlow, and every animation runs on the shader
    // clock, so no mesh is rebuilt per frame. Every effect is drawn on a pixel grid (one effect pixel = GridPx canvas pixels,
    // about one native pixel of the 64 px slot art) so it reads as pixel art, not smooth VFX.
    //
    // Vertex data (needs the canvas channels TexCoord1..TexCoord3, Normal and Tangent):
    //   UV1 = (element/rim color rgb, rim strength)          [apply ring: ring color rgb, start time]
    //   UV2 = (gx, gy, width, height)                        grid-pixel position of the vertex relative to the item rect
    //                                                        (the item sprite fills 0..width x 0..height; the layer mesh is
    //                                                        larger so effects can spill beyond the silhouette) and its size
    //   UV3 = (code, shine strength, shine period, seed)     [apply ring: code, duration, -, seed]
    //   NORMAL = (gem 0, gem 1, gem 2) and TANGENT = (gem 3, gem 4, gem count, -): socketed gem colors in socket order, each an exactly
    //   representable 8-bit RGB float (r*65536 + g*256 + b)
    //   code = element + 8*mode + 64*tier + 256*armor level + 1024*grade + 8192*highlighted (hover or selected)
    //   element 0 none, 1 fire, 2 ice, 3 lightning, 4 toxic
    //   mode 0 item layer, 1 slot aura (minimal), 2 frame corner, 3 orbit gems behind the item (upper half of the ellipse), 4 apply ring,
    //   5 orbit gems in front of the item (lower half)
    //
    // The item layer samples the item sprite at the effect pixel centre (the sprite must be a whole, unpacked texture), so it can
    // recolor the item (palette shift toward the element ramp), paint animated patterns masked by the item alpha, outline it and
    // throw particles outside its silhouette.
    Properties
    {
        [PerRendererData] _MainTex ("Sprite Texture", 2D) = "white" {}
        _Color ("Tint", Color) = (1,1,1,1)

        _StencilComp ("Stencil Comparison", Float) = 8
        _Stencil ("Stencil ID", Float) = 0
        _StencilOp ("Stencil Operation", Float) = 0
        _StencilWriteMask ("Stencil Write Mask", Float) = 255
        _StencilReadMask ("Stencil Read Mask", Float) = 255

        _ColorMask ("Color Mask", Float) = 15

        [Toggle(UNITY_UI_ALPHACLIP)] _UseUIAlphaClip ("Use Alpha Clip", Float) = 0


    }

    SubShader
    {
        Tags
        {
            "Queue"="Transparent"
            "IgnoreProjector"="True"
            "RenderType"="Transparent"
            "PreviewType"="Plane"
            "CanUseSpriteAtlas"="False"
        }

        Stencil
        {
            Ref [_Stencil]
            Comp [_StencilComp]
            Pass [_StencilOp]
            ReadMask [_StencilReadMask]
            WriteMask [_StencilWriteMask]
        }

        Cull Off
        Lighting Off
        ZWrite Off
        ZTest [unity_GUIZTestMode]
        Blend SrcAlpha OneMinusSrcAlpha
        ColorMask [_ColorMask]

        Pass
        {
            Name "Default"
        CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0

            #include "UnityCG.cginc"
            #include "UnityUI.cginc"

            #pragma multi_compile_local _ UNITY_UI_CLIP_RECT
            #pragma multi_compile_local _ UNITY_UI_ALPHACLIP

            struct appdata_t
            {
                float4 vertex   : POSITION;
                float4 color    : COLOR;
                float2 texcoord : TEXCOORD0;
                float4 uv1      : TEXCOORD1;
                float4 uv2      : TEXCOORD2;
                float4 uv3      : TEXCOORD3;
                float3 normal   : NORMAL;
                float4 tangent  : TANGENT;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct v2f
            {
                float4 vertex        : SV_POSITION;
                fixed4 color         : COLOR;
                float2 texcoord      : TEXCOORD0;
                float4 worldPosition : TEXCOORD1;
                float4 uv1           : TEXCOORD2;
                float4 uv2           : TEXCOORD3;
                float4 uv3           : TEXCOORD4;
                float3 gemA          : TEXCOORD5;
                float4 gemB          : TEXCOORD6;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            sampler2D _MainTex;
            fixed4 _Color;
            fixed4 _TextureSampleAdd;
            float4 _ClipRect;
            float4 _MainTex_ST;

            v2f vert(appdata_t v)
            {
                v2f OUT;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_OUTPUT(v2f, OUT);
                UNITY_TRANSFER_VERTEX_OUTPUT_STEREO(v, OUT);
                OUT.worldPosition = v.vertex;
                OUT.vertex = UnityObjectToClipPos(OUT.worldPosition);
                OUT.texcoord = TRANSFORM_TEX(v.texcoord, _MainTex);
                OUT.color = v.color * _Color;
                OUT.uv1 = v.uv1;
                OUT.uv2 = v.uv2;
                OUT.uv3 = v.uv3;
                OUT.gemA = v.normal;
                OUT.gemB = v.tangent;
                return OUT;
            }

            // ---- helpers -------------------------------------------------------------------------------------------------
            #define White float3(1, 1, 1)
            #define Cream float3(0.906, 0.871, 0.788)

            float Clock() { return _Time.y; }
            float H11(float n) { return frac(sin(n * 12.9898) * 43758.5453); }
            float H21(float2 p) { return frac(sin(dot(p, float2(127.1, 311.7))) * 43758.5453); }
            float Quant(float v, float steps) { return floor(saturate(v) * steps + 0.5) / steps; }

            // A socketed gem color: an 8-bit RGB packed as r*65536 + g*256 + b (rounded first: interpolation may be off by an ulp).
            float3 UnpackColor(float packedColor)
            {
                float v = floor(packedColor + 0.5);
                float r = floor(v / 65536.0);
                float rest = v - r * 65536.0;
                float g = floor(rest / 256.0);
                return float3(r, g, rest - g * 256.0) / 255.0;
            }

            float GemCountOf(v2f IN) { return floor(IN.gemB.z + 0.5); }

            float3 GemColorAt(v2f IN, int index)
            {
                float v = index == 0 ? IN.gemA.x : (index == 1 ? IN.gemA.y : (index == 2 ? IN.gemA.z : (index == 3 ? IN.gemB.x : IN.gemB.y)));
                return UnpackColor(v);
            }

            // Alpha of the item sprite at effect pixel p (an integer grid position). Outside the item rect there is nothing.
            float ItemAlpha(float2 p, float2 size)
            {
                float2 uv = (p + 0.5) / size;
                if (uv.x < 0 || uv.y < 0 || uv.x > 1 || uv.y > 1) return 0;
                return tex2Dlod(_MainTex, float4(uv, 0, 0)).a > 0.5 ? 1 : 0;
            }

            float3 ItemColor(float2 p, float2 size)
            {
                float2 uv = clamp((p + 0.5) / size, 0.001, 0.999);
                return tex2Dlod(_MainTex, float4(uv, 0, 0)).rgb;
            }

            // A 4-neighbour of p is part of the silhouette.
            float NeighbourAlpha(float2 p, float2 size)
            {
                return max(max(ItemAlpha(p + float2(1, 0), size), ItemAlpha(p - float2(1, 0), size)),
                           max(ItemAlpha(p + float2(0, 1), size), ItemAlpha(p - float2(0, 1), size)));
            }

            // Palette ramp of an element: dark -> element color -> pale highlight, banded to 4 levels.
            float3 Ramp(float l, float3 c, float element)
            {
                float q = Quant(l, 4);
                float3 dark = c * 0.28;
                float3 mid = c;
                float3 high = lerp(c, White, element == 2 ? 0.78 : 0.55);
                if (element == 1) { dark = float3(0.38, 0.08, 0.02); high = lerp(c, float3(1.0, 0.85, 0.35), 0.6); }
                // lightning: near-black blue shadows, bright yellow body, white highlights (reads electric on the dark slot)
                if (element == 3) { dark = float3(0.60, 0.52, 0.06); mid = float3(1.0, 0.95, 0.28); high = float3(1.0, 1.0, 0.95); }
                // toxic: acid, not moss: dark green shadows, saturated acid green body, yellow-green highlights
                if (element == 4) { dark = float3(0.02, 0.20, 0.02); mid = float3(0.30, 0.95, 0.06); high = float3(0.85, 1.0, 0.30); }
                return q < 0.5 ? lerp(dark, mid, q * 2.0) : lerp(mid, high, (q - 0.5) * 2.0);
            }

            // Plus-shaped twinkle star of arm length 1..2 around a centre pixel; returns 0..1.
            float Star(float2 p, float2 centre, float pulse)
            {
                float2 d = abs(p - centre);
                float arm = pulse > 0.75 ? 2 : 1;
                if (pulse < 0.25) return 0;
                if (d.x == 0 && d.y == 0) return 1;
                if ((d.x == 0 && d.y <= arm) || (d.y == 0 && d.x <= arm)) return pulse > 0.5 ? 0.85 : 0.45;
                return 0;
            }

            // Sparkle stars scattered over coarse cells: density rises with the grade.
            float4 Stars(float2 p, float t, float density, float seed, float3 tint)
            {
                float cell = 7;
                float2 id = floor(p / cell);
                float h = H21(id + seed * 13.0);
                if (h > density) return 0;
                float2 centre = id * cell + 1 + floor(float2(H21(id + 3.1), H21(id + 8.7)) * (cell - 2));
                float phase = frac(t * (0.35 + 0.25 * H21(id + 1.9)) + H21(id + 5.5));
                float pulse = 1 - abs(phase * 2 - 1);
                float s = Star(p, centre, pulse);
                return float4(lerp(tint, White, 0.7), s);
            }

            // ---- lightning arcs (shared by the icon pattern and the rim flash) ----------------------------------------
            // Returns (alpha of the arc pixel at p, global flash 0..1). Arcs crawl up the item in short jagged runs.
            float2 LightningArc(float2 p, float2 size, float t, float amp, float seed)
            {
                float period = 0.75;
                float tt = t + seed * 3.1;
                float k = floor(tt / period);
                float phase = tt / period - k;
                float arc = 0, flash = 0;
                for (int i = 0; i < 2; i++)
                {
                    float e = H11(k * 7.0 + i * 31.0 + seed * 17.0);
                    if (i > 0 && e > 0.55 + 0.30 * amp) continue;
                    float x0 = floor(H11(k * 3.0 + i * 5.0 + seed) * max(size.x - 2, 1)) + 1;
                    float progress = saturate(phase / 0.22);
                    float fade = phase < 0.22 ? 1 : saturate(1 - (phase - 0.22) / 0.30);
                    flash = max(flash, phase < 0.10 ? 1 : fade * 0.6);
                    float y = p.y;
                    float xa = x0 + floor(H11(floor(y / 2) + k * 13.0 + i) * 5) - 2;
                    float xb = x0 + floor(H11(floor((y + 1) / 2) + k * 13.0 + i) * 5) - 2;
                    float lo = min(xa, xb), hi = max(xa, xb);
                    if (p.x >= lo && p.x <= hi && y >= 0 && y <= progress * size.y) arc = max(arc, fade);
                }
                return float2(arc, flash);
            }

            // ---- item layer (mode 0) --------------------------------------------------------------------------------------
            float4 ItemLayer(v2f IN, float element, float tier, float armor, float grade, float highlight, float seed, float t)
            {
                float2 size = IN.uv3.w >= 0 ? IN.uv2.zw : IN.uv2.zw;
                float2 p = floor(IN.uv2.xy);
                float amp = tier <= 0 ? 0.25 : 0.4 + 0.3 * (tier - 1);
                float3 c = IN.uv1.rgb;
                float rimStrength = IN.uv1.w;
                float cov = ItemAlpha(p, size);
                float near = NeighbourAlpha(p, size);
                float4 outc = 0;
                float3 rgb = 0;
                float a = 0;

                if (cov > 0.5)
                {
                    float3 src = ItemColor(p, size);
                    float lum = dot(src, float3(0.30, 0.59, 0.11));
                    float strength = 0;
                    if (element == 1) strength = 0.62;
                    else if (element == 2) strength = 0.66;
                    else if (element == 3) strength = 0.94;
                    else if (element == 4) strength = 0.92;
                    strength = saturate(strength * (0.45 + 0.55 * amp) + grade * 0.025) * (element > 0 ? 1 : 0);
                    rgb = Ramp(lum, c, element);
                    a = strength;

                    if (element == 1) // fire: molten cracks + glowing bottom edge
                    {
                        float cs = clamp(floor(min(size.x, size.y) / 3.0), 3.0, 8.0);
                        float2 cell = floor(p / cs);
                        float d1 = 9, d2 = 9;
                        for (int j = -1; j <= 1; j++)
                            for (int i = -1; i <= 1; i++)
                            {
                                float2 g = cell + float2(i, j);
                                float2 centre = (g + float2(H21(g + seed * 7.0), H21(g + 17.3 + seed))) * cs;
                                float d = length(p + 0.5 - centre);
                                if (d < d1) { d2 = d1; d1 = d; } else if (d < d2) d2 = d;
                            }
                        float crack = (d2 - d1) < (0.55 + 0.40 * amp) ? 1 : 0;
                        float pulse = 0.5 + 0.5 * sin(t * 2.2 + p.y * 0.35 + p.x * 0.2);
                        float glow = Quant(0.45 + 0.55 * pulse, 3);
                        float3 lava = lerp(float3(1.0, 0.30, 0.02), float3(1.0, 0.95, 0.45), glow);
                        rgb = lerp(rgb, lava, crack);
                        a = max(a, crack * saturate(0.55 + 0.45 * amp));
                        // molten bottom edge: silhouette pixels with nothing below them within two pixels
                        float below = max(ItemAlpha(p - float2(0, 1), size), ItemAlpha(p - float2(0, 2), size));
                        float edge = below < 0.5 ? 1 : 0;
                        float flick = Quant(H21(float2(p.x, floor(t * 7.0)) + seed), 3);
                        float3 molten = lerp(float3(1.0, 0.4, 0.05), float3(1.0, 0.85, 0.3), flick);
                        rgb = lerp(rgb, molten, edge * 0.9);
                        a = max(a, edge * saturate(0.5 + 0.5 * amp));
                    }
                    else if (element == 2) // ice: frost creeping from the silhouette edge, twinkling
                    {
                        float depth = 0;
                        for (int r = 1; r <= 3; r++)
                        {
                            float miss = 1 - min(min(ItemAlpha(p + float2(r, 0), size), ItemAlpha(p - float2(r, 0), size)),
                                                 min(ItemAlpha(p + float2(0, r), size), ItemAlpha(p - float2(0, r), size)));
                            depth = max(depth, miss * (4 - r));
                        }
                        float reach = 1.2 + 1.8 * amp + 0.8 * sin(t * 0.7 + seed * 6.0);
                        float seedNoise = H21(floor(p / 2) + seed * 5.0);
                        float frost = (depth > 0 && seedNoise * 3.5 < reach * depth * 0.55) ? 1 : 0;
                        rgb = lerp(rgb, lerp(float3(0.82, 0.95, 1.0), White, 0.5), frost);
                        a = max(a, frost * (0.55 + 0.35 * amp));
                        float tw = H21(floor(p) + floor(t * 3.0) * 5.3 + seed);
                        if (tw < 0.025 * (0.5 + amp)) { rgb = White; a = 1; }
                    }
                    else if (element == 3) // lightning: arcs crawl over the item
                    {
                        float2 arc = LightningArc(p, size, t, amp, seed);
                        float3 bolt = lerp(c, White, 0.65);
                        rgb = lerp(rgb, White, arc.x);
                        a = max(a, arc.x);
                        a = max(a, arc.y * 0.2 * (1 - cov * 0));
                        rgb = lerp(rgb, bolt, arc.y * 0.25);
                    }
                    else if (element == 4) // toxic: slime bubbles popping on the surface
                    {
                        float cell = 6;
                        float2 id = floor(p / cell);
                        float h = H21(id + seed * 9.0);
                        if (h < 0.45 + 0.30 * amp)
                        {
                            float2 centre = id * cell + 2 + floor(float2(H21(id + 2.2), H21(id + 6.1)) * 2);
                            float life = frac(t * (0.25 + 0.2 * H21(id + 4.4)) + H21(id + 9.9));
                            float2 off = p - centre;
                            float dist = length(off);
                            float ring = abs(dist - (1.0 + life * 1.5)) < 0.6 ? 1 : 0;
                            float pop = life > 0.85 ? (abs(abs(off.x) - abs(off.y)) < 0.5 && abs(off.x) > 1 ? 1 : 0) : 0;
                            float m = (life < 0.85 ? ring : pop) * (1 - life * 0.6);
                            rgb = lerp(rgb, float3(0.85, 1.0, 0.35), m);
                            a = max(a, m);
                        }
                        float ooze = Quant(0.5 + 0.5 * sin(p.y * 0.55 + t * 1.3 + p.x * 0.4), 2);
                        
                    }

                    // grade shine sweep (no letter: the grade is felt as a faster, brighter sweep)
                    if (IN.uv3.y > 0)
                    {
                        float travel = frac(t / max(IN.uv3.z, 0.1));
                        float along = p.x + p.y;
                        float centre = lerp(-6.0, size.x + size.y + 6.0, travel);
                        float dd = abs(along - centre);
                        float band = dd < 1 ? 1.0 : (dd < 2 ? 0.6 : (dd < 3 ? 0.3 : 0.0));
                        rgb = lerp(rgb, White, band * saturate(IN.uv3.y));
                        a = max(a, band * saturate(IN.uv3.y * 0.9));
                    }
                }

                // Outer outline in the element color (cream for items without an element), flickering per element.
                if (cov < 0.5 && near > 0.5 && (rimStrength > 0 || highlight > 0.5))
                {
                    float f = 1;
                    if (element == 1) f = 0.7 + 0.3 * step(0.5, H11(floor(t * 9.0) + seed));
                    else if (element == 2) f = 0.85 + 0.15 * sin(t * 1.6);
                    else if (element == 3) f = 0.8 + 0.6 * LightningArc(p, size, t, amp, seed).y;
                    else if (element == 4) f = 0.7 + 0.3 * sin(t * 2.1);
                    else f = 0.8 + 0.2 * sin(t * 2.4 + seed * 6.0);
                    rgb = c * saturate(f);
                    rgb = lerp(rgb, White, element == 3 ? saturate((f - 0.8) * 2.2) : saturate(f - 1.0) * 0.8);
                    a = saturate(rimStrength * (0.8 + 0.2 * amp)) * saturate(f);
                    // hovered or selected: a clean cream outline instead of the element one
                    if (highlight > 0.5) { rgb = Cream; a = 1; }
                }

                // Particles outside the silhouette.
                if (cov < 0.5 && element > 0)
                {
                    float4 particle = 0;
                    float2 q = p;
                    if (element == 1) // flames licking up from the silhouette, embers rising
                    {
                        float dBelow = 0;
                        for (int fk = 1; fk <= 3; fk++)
                            if (dBelow == 0 && ItemAlpha(q - float2(0, fk), size) > 0.5) dBelow = fk;
                        float flameH = 1 + floor(H21(float2(q.x, floor(t * 8.0)) + seed * 3.0) * (1.0 + 2.0 * amp));
                        if (dBelow > 0 && dBelow <= flameH && H11(q.x * 1.7 + floor(t * 4.0) + seed) < 0.75)
                            particle = float4(lerp(float3(1.0, 0.95, 0.4), float3(1.0, 0.4, 0.05), dBelow / 3.0), 1.0);
                        for (int layer = 0; layer < 2; layer++)
                        {
                            float colId = q.x + layer * 41 + seed * 53;
                            if (H11(colId) < 0.10 + 0.10 * amp)
                            {
                                float speed = 4 + 7 * H11(colId + 3.7);
                                float yy = frac(t * speed / (size.y + 14) + H11(colId + 7.1)) * (size.y + 14) - 5;
                                float sway = floor(sin(t * 3 + colId) * 0.99);
                                float2 ember = float2(q.x - sway, floor(yy));
                                if (q.x - sway == q.x && abs(q.y - ember.y) < 0.5)
                                {
                                    float life = saturate((ember.y + 5) / (size.y + 14));
                                    float3 ec = lerp(float3(1.0, 0.9, 0.35), c, life);
                                    particle = float4(ec, 0.55 + 0.45 * (1 - life));
                                }
                            }
                        }
                    }
                    else if (element == 2) // snow flecks drifting down, twinkling plus stars
                    {
                        float colId = q.x + seed * 29;
                        if (H11(colId) < 0.10 + 0.08 * amp)
                        {
                            float yy = frac(-t * (2.5 + 3 * H11(colId + 2.3)) / (size.y + 12) + H11(colId + 6.6)) * (size.y + 12) - 4;
                            if (abs(q.y - floor(yy)) < 0.5) particle = float4(lerp(float3(0.75, 0.93, 1.0), White, 0.6), 0.9);
                        }
                        float4 st = Stars(q, t, 0.10 + 0.10 * amp, seed + 2.0, c);
                        if (st.a > particle.a) particle = float4(st.rgb, st.a);
                    }
                    else if (element == 3) // sparks flickering around the item
                    {
                        float tick = floor(t * 14.0);
                        float h = H21(q + tick * 1.7 + seed);
                        if (h < 0.02 + 0.015 * amp && near < 0.5) particle = float4(lerp(c, White, 0.6), 0.95);
                        // idle crackle: the silhouette edge always spits a few white sparks
                        if (near > 0.5 && H21(q + floor(t * 8.0) * 3.3 + seed) < 0.12) particle = float4(White, 0.9);
                        float2 arc = LightningArc(q + float2(0, 0), size, t, amp, seed);
                        if (arc.x > 0.01 && q.x >= -3 && q.x <= size.x + 3) particle = float4(lerp(c, White, 0.7), arc.x * 0.8);
                    }
                    else if (element == 4) // drips below the item and tiny bubbles rising
                    {
                        float d = 0;
                        for (int k = 1; k <= 5; k++)
                            if (d == 0 && ItemAlpha(q + float2(0, k), size) > 0.5) d = k;
                        float colId = q.x + seed * 17;
                        if (d > 0 && H11(colId) < 0.35 + 0.15 * amp)
                        {
                            float len = 1 + floor(frac(t * 0.45 + H11(colId + 1.7)) * 5);
                            if (d <= len) particle = float4(lerp(c, White, d == len ? 0.5 : 0.0), 0.9);
                        }
                        float bcol = q.x + seed * 23;
                        if (H11(bcol + 9.0) < 0.07 + 0.05 * amp)
                        {
                            float yy = frac(t * (3 + 4 * H11(bcol + 4.1)) / (size.y + 12) + H11(bcol + 8.8)) * (size.y + 12) - 4;
                            if (abs(q.y - floor(yy)) < 0.5) particle = float4(float3(0.80, 1.0, 0.30), 0.95);
                        }
                    }
                    if (particle.a > a) { rgb = particle.rgb; a = particle.a * amp * 0.0 + particle.a; }
                }

                // Grade twinkle stars over the item and just beyond it (A and S sparkle the most).
                if (grade >= 1)
                {
                    float density = 0.02 + 0.045 * (grade - 1);
                    float4 st = Stars(p, t, density, seed, element > 0 ? c : White);
                    if (st.a > 0 && (cov > 0.5 || NeighbourAlpha(p, size) > 0.5))
                    {
                        rgb = lerp(rgb, st.rgb, st.a);
                        a = max(a, st.a);
                    }
                }

                // Gem twinkles: one "+" at a time, in the color of the next gem in socket order, white core, radius 1 -> 2 -> 1 in eight
                // steps of 0.07 s. They cycle through spots on the silhouette; more gems means more frequent twinkles.
                float gemCount = GemCountOf(IN);
                if (gemCount > 0.5)
                {
                    float period = clamp(3.2 / gemCount, 0.62, 3.2);
                    float tt = t + seed * 7.0;
                    float k = floor(tt / period);
                    float phase = tt - k * period;
                    float stepIndex = floor(phase / 0.07);
                    if (stepIndex < 8)
                    {
                        float radius = (stepIndex < 0.5 || stepIndex > 6.5) ? 0 : ((stepIndex > 2.5 && stepIndex < 4.5) ? 2 : 1);
                        float3 gemColor = GemColorAt(IN, (int)fmod(k, gemCount));
                        float nearAny = 0;
                        for (int j = 0; j < 6; j++)
                        {
                            float2 cand = floor(float2(H11(k * 7.0 + j * 13.0 + seed * 3.0), H11(k * 11.0 + j * 5.0 + seed * 9.0 + 0.5)) * size);
                            float2 dd = abs(p - cand);
                            if (dd.x <= 2 && dd.y <= 2) nearAny = 1;
                        }

                        if (nearAny > 0.5 && cov > 0.5)
                        {
                            float2 spot = float2(-99, -99);
                            float found = 0;
                            for (int m = 0; m < 6; m++)
                            {
                                float2 cand = floor(float2(H11(k * 7.0 + m * 13.0 + seed * 3.0), H11(k * 11.0 + m * 5.0 + seed * 9.0 + 0.5)) * size);
                                if (found < 0.5 && ItemAlpha(cand, size) > 0.5) { found = 1; spot = cand; }
                            }

                            float2 d = abs(p - spot);
                            float core = (d.x == 0 && d.y == 0) ? 1 : 0;
                            float arm = ((d.x == 0 && d.y <= radius) || (d.y == 0 && d.x <= radius)) ? 1 : 0;
                            if (found > 0.5 && (core > 0.5 || arm > 0.5))
                            {
                                rgb = core > 0.5 ? White : gemColor;
                                a = 1;
                            }
                        }
                    }
                }

                return float4(rgb, a);
            }

            // ---- slot aura (mode 1, minimal) ---------------------------------------------------------------------------
            float4 AuraLayer(v2f IN, float element, float tier, float seed, float t)
            {
                float2 p = floor(IN.uv2.xy);
                float2 size = IN.uv2.zw;
                float amp = 0.4 + 0.3 * (tier - 1);
                float h = (p.y + 0.5) / size.y;
                float g = Quant(saturate(1 - h / 0.14), 3);
                float flick = element == 1 ? 0.75 + 0.25 * step(0.5, H11(floor(t * 8) + seed)) : 1;
                return float4(IN.uv1.rgb, g * 0.12 * amp * flick);
            }

            // ---- gem orbit (modes 3 and 5) -------------------------------------------------------------------------------
            // Hover or selected: one small 5x5 gem per socketed gem orbits the item on an ellipse (18 x 6 effect pixels), centred a
            // little below the item's middle, one turn in 1.7 s, evenly spaced. The upper half of the ellipse is drawn by the layer
            // behind the item (back = 1), the lower half by the layer in front (back = 0): the split is a pure function of the angle.
            float4 OrbitLayer(v2f IN, float back, float seed, float t)
            {
                float2 size = IN.uv2.zw;
                float2 p = floor(IN.uv2.xy);
                float gems = GemCountOf(IN);
                if (gems < 0.5) return 0;
                float2 centre = float2(size.x * 0.5, size.y * 0.5 - 3.0);
                float3 ink = float3(0.0627, 0.0706, 0.0784);
                float4 outc = 0;
                for (int i = 0; i < 5; i++)
                {
                    if (i >= gems) break;
                    float angle = 6.2831853 * (t / 1.7 + i / gems + seed);
                    float s = sin(angle);
                    if ((back > 0.5) != (s > 0)) continue;
                    float2 gemPixel = floor(centre + float2(cos(angle) * 18.0, s * 6.0) + 0.5);
                    float2 d = p - gemPixel;
                    if (abs(d.x) > 2 || abs(d.y) > 2) continue;
                    float col = d.x + 2;
                    float row = 2 - d.y;
                    float3 gem = GemColorAt(IN, i);
                    float3 pixel = 0;
                    float on = 0;
                    if (row == 0) { if (col == 2) { pixel = ink; on = 1; } }
                    else if (row == 1) { if (col == 1 || col == 3) { pixel = ink; on = 1; } else if (col == 2) { pixel = White; on = 1; } }
                    else if (row == 2) { if (col == 0 || col == 4) { pixel = ink; on = 1; } else { pixel = gem; on = 1; } }
                    else if (row == 3) { if (col == 1 || col == 3) { pixel = ink; on = 1; } else if (col == 2) { pixel = gem * 0.55; on = 1; } }
                    else { if (col == 2) { pixel = ink; on = 1; } }
                    if (on > 0.5) outc = float4(pixel, 1);
                }

                return outc;
            }

            // ---- frame corners (mode 2) ---------------------------------------------------------------------------------
            float4 CornerLayer(v2f IN, float tier, float armor, float seed, float t)
            {
                float4 sprite = tex2Dlod(_MainTex, float4(IN.texcoord, 0, 0)) + _TextureSampleAdd;
                float4 color = sprite * IN.color;
                // The armor level makes the ornaments breathe: stronger and quicker per level.
                float pulse = 0.5 + 0.5 * sin(t * (1.6 + 0.7 * armor) + seed * 6.28);
                float q = Quant(pulse, 3);
                float boost = armor * 0.22 * q + (tier > 0 ? 0.05 * q : 0);
                color.rgb = saturate(color.rgb * (1 + boost) + boost * 0.25);
                return color;
            }

            // ---- apply ring (mode 4) -------------------------------------------------------------------------------------
            float4 ApplyLayer(v2f IN, float seed, float t)
            {
                float3 tint = IN.uv1.rgb;
                float start = IN.uv1.w;
                float duration = max(IN.uv3.y, 0.1);
                float u = (t - start) / duration;
                if (u < 0 || u > 1) return 0;
                float2 size = IN.uv2.zw;
                float2 p = floor(IN.uv2.xy);
                float cov = ItemAlpha(p, size);
                float near = NeighbourAlpha(p, size);
                float fade = 1 - u * u;
                float4 outc = 0;
                // Outline around the item, in the gem color.
                if (cov < 0.5 && near > 0.5) outc = float4(lerp(tint, White, 0.3), fade);
                // Dashed magic circle expanding past the item.
                float2 centre = size * 0.5;
                float r0 = 0.5 * length(size) + 1;
                float ease = 1 - (1 - u) * (1 - u);
                float radius = r0 + ease * 7;
                float2 d = p + 0.5 - centre;
                float dist = length(d);
                if (abs(dist - radius) < 0.75)
                {
                    float ang = atan2(d.y, d.x) + t * 1.5;
                    float dash = floor(ang / 6.2831853 * 20) % 2;
                    if (abs(dash) < 0.5) outc = float4(tint, fade * 0.95);
                }
                // Plus sparkles riding the circle: white core, gem-colored arms.
                for (int i = 0; i < 5; i++)
                {
                    float a = (i + H11(seed + i)) / 5.0 * 6.2831853 + u * 2.0;
                    float2 sp = floor(centre + float2(cos(a), sin(a)) * radius);
                    float pulse = 1 - abs(frac(u * 2 + H11(i + seed)) * 2 - 1);
                    float s = Star(p, sp, pulse);
                    if (s > 0)
                    {
                        float2 dd = abs(p - sp);
                        float core = (dd.x == 0 && dd.y == 0) ? 1 : 0;
                        outc = float4(lerp(tint, White, core), max(outc.a, s * fade));
                    }
                }
                return outc;
            }

            fixed4 frag(v2f IN) : SV_Target
            {
                float code = IN.uv3.x;
                float mode = floor((code + 0.01) / 8.0) % 4.0;
                float element = fmod(floor(code + 0.01), 8.0);
                // mode occupies 3 bits (8..39 span): decode explicitly
                float c = floor(code + 0.01);
                element = fmod(c, 8.0);
                mode = fmod(floor(c / 8.0), 8.0);
                float tier = fmod(floor(c / 64.0), 4.0);
                float armor = fmod(floor(c / 256.0), 4.0);
                float grade = fmod(floor(c / 1024.0), 8.0);
                float highlight = fmod(floor(c / 8192.0), 2.0);
                float seed = IN.uv3.w;
                float t = Clock();

                float4 color;
                if (mode == 0) color = ItemLayer(IN, element, tier, armor, grade, highlight, seed, t);
                else if (mode == 1) color = AuraLayer(IN, element, tier, seed, t);
                else if (mode == 2) color = CornerLayer(IN, tier, armor, seed, t);
                else if (mode == 3) color = OrbitLayer(IN, 1, seed, t);
                else if (mode == 5) color = OrbitLayer(IN, 0, seed, t);
                else color = ApplyLayer(IN, seed, t);

                if (mode != 2) color.a *= IN.color.a;

                #ifdef UNITY_UI_CLIP_RECT
                color.a *= UnityGet2DClipping(IN.worldPosition.xy, _ClipRect);
                #endif

                #ifdef UNITY_UI_ALPHACLIP
                clip(color.a - 0.001);
                #endif

                return color;
            }
        ENDCG
        }
    }
}
