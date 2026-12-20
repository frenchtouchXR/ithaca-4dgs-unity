// SPDX-License-Identifier: MIT
// Ombre des gaussiennes dans les cartes d'ombre d'URP (12/12/2026, export Unity étape 3 ; 20/12/2026 : méthode du lecteur
// JS et de l'atlas de l'appli Quest, ombre pleine au lieu d'éparse). Dessiné par URP lui-même (passe ShadowCaster :
// lumière principale, cascades, spots, ponctuelles, biais d'URP) au travers d'un MeshRenderer « ombres seules » par rendu
// de gaussiennes (Gaussian4DOmbreUrp) : 3 sommets par gaussienne, lus dans _SplatOmbre (centre monde et opacité, deux
// plus grands axes A1, A2) calculé par Splat4DUtilities.compute à l'image dessinée. Comme SPLAT_SHADOW + shadowFragment
// du lecteur JS (render/shaders.js, render/lighting.js) :
//   - disque ORIENTÉ porté par les deux plus grands axes de la gaussienne (et non plus un disque rond tourné vers la
//     lumière) ;
//   - passe-bas : chaque axe d'au moins un demi-texel de la carte d'ombre (m = √(l² + (texel/2)²)), opacité × l1·l2 /
//     (m1·m2) (même couverture moyenne) : les petites gaussiennes ne passent plus entre les texels ;
//   - couverture stochastique : texel gardé si opacité × exp(−r) ≥ 0,6·n + 0,002, avec un seuil n tiré par texel ET par
//     gaussienne (graine = hachage de l'indice) : des gaussiennes superposées s'additionnent (1 − Π(1 − a)). Avant, le
//     même seuil pour toutes les gaussiennes d'un texel (sans graine) et un seuil = n : un texel couvert par dix
//     gaussiennes d'opacité 0,3 restait éclairé 7 fois sur 10 (ombre en taches). Le filtrage doux d'URP (PCF) des
//     receveurs fait du tramage une ombre continue.
Shader "Hidden/ITHACA/GaussiennesOmbreURP"
{
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Opaque" "Queue" = "Geometry" }
        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }
            ZWrite On
            ZTest LEqual
            ColorMask 0
            Cull Off

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"

            float3 _LightDirection;
            float3 _LightPosition;
            StructuredBuffer<float4> _SplatOmbre;
            uint _SplatOmbreCount;
            float _GOmbreResPrincipale, _GOmbreResAdd;     // résolution d'une tranche de carte d'ombre (Gaussian4DUnityLights)

            struct v2f
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;      // en sigmas le long de A1, A2
                float2 a : TEXCOORD1;       // opacité, graine de la gaussienne
            };

            v2f vert(uint vid : SV_VertexID)
            {
                v2f o = (v2f)0;
                uint i = vid / 3, c = vid - i * 3;
                if (i >= _SplatOmbreCount) return o;                      // triangle dégénéré : rien
                float4 d = _SplatOmbre[i * 3];
                float3 A1 = _SplatOmbre[i * 3 + 1].xyz, A2 = _SplatOmbre[i * 3 + 2].xyz;
                float a = d.w;
                if (a < 1.0 / 255.0) return o;
            #if _CASTING_PUNCTUAL_LIGHT_SHADOW
                float3 L = normalize(_LightPosition - d.xyz);
                float texel = 2.0 * length(_LightPosition - d.xyz) / (abs(UNITY_MATRIX_P[0][0]) * max(_GOmbreResAdd, 64.0));
            #else
                float3 L = _LightDirection;
                float texel = 2.0 / (abs(UNITY_MATRIX_P[0][0]) * max(_GOmbreResPrincipale, 64.0));
            #endif
                // passe-bas de la carte d'ombre (lecteur JS) : chaque axe ≥ un demi-texel, opacité réduite d'autant
                float l1 = length(A1), l2 = length(A2), h2 = 0.25 * texel * texel;
                float m1 = sqrt(l1 * l1 + h2), m2 = sqrt(l2 * l2 + h2);
                a *= (l1 * l2) / max(m1 * m2, 1e-20);
                A1 *= m1 / max(l1, 1e-20); A2 *= m2 / max(l2, 1e-20);
                if (l2 <= 0) A2 = normalize(cross(L, A1)) * m2;           // aiguille : second axe pris face à la lumière
                float ang = c * 2.0943951 + 1.5707963;
                float2 k = float2(cos(ang), sin(ang)) * 4.0;             // triangle circonscrit au cercle de rayon 2 (sigmas)
                float3 p = d.xyz + A1 * k.x + A2 * k.y;
                p = ApplyShadowBias(p, L, L);
                o.pos = TransformWorldToHClip(p);
            #if UNITY_REVERSED_Z
                o.pos.z = min(o.pos.z, UNITY_NEAR_CLIP_VALUE);
            #else
                o.pos.z = max(o.pos.z, UNITY_NEAR_CLIP_VALUE);
            #endif
                o.uv = k;
                o.a = float2(a, (float)((i * 2654435761u) >> 8) / 16777216.0);
                return o;
            }

            half4 frag(v2f i) : SV_Target
            {
                float r = dot(i.uv, i.uv);
                if (r > 4.0) discard;
                // couverture stochastique (lecteur JS, atlas de l'appli Quest) : seuil tiré par texel et par gaussienne
                float cov = i.a.x * exp(-r);
                float n = frac(52.9829189 * frac(dot(i.pos.xy, float2(0.06711056, 0.00583715))) + i.a.y);
                clip(cov - (0.6 * n + 0.002));
                return 0;
            }
            ENDHLSL
        }
    }
}
