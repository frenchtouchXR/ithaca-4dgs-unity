// SPDX-License-Identifier: MIT
// Ombre des gaussiennes dans les cartes d'ombre d'URP (12/12/2026, export Unity étape 3), comme SHADOW_DEFINES du lecteur
// JS : chaque gaussienne est un disque tourné vers la lumière (rayon 3 sigma), tramé par son opacité × la gaussienne.
// Dessiné par URP lui-même (passe ShadowCaster : lumière principale, cascades, spots, ponctuelles, biais d'URP) au travers
// d'un MeshRenderer « ombres seules » par rendu de gaussiennes (Gaussian4DOmbreUrp) : 3 sommets par gaussienne, lus dans
// _SplatOmbre (centre monde, sigma ; opacité) calculé par Splat4DUtilities.compute à l'image dessinée.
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
                float2 uv : TEXCOORD0;      // en sigmas depuis le centre
                float a : TEXCOORD1;
            };

            v2f vert(uint vid : SV_VertexID)
            {
                v2f o = (v2f)0;
                uint i = vid / 3, c = vid - i * 3;
                if (i >= _SplatOmbreCount) return o;                      // triangle dégénéré : rien
                float4 d = _SplatOmbre[i * 2];
                float a = _SplatOmbre[i * 2 + 1].x;
                if (d.w <= 0 || a < 1.0 / 255.0) return o;
            #if _CASTING_PUNCTUAL_LIGHT_SHADOW
                float3 L = normalize(_LightPosition - d.xyz);
            #else
                float3 L = _LightDirection;
            #endif
                float3 up = abs(L.y) < 0.99 ? float3(0, 1, 0) : float3(1, 0, 0);
                float3 T = normalize(cross(up, L)), B = cross(L, T);
                float ang = c * 2.0943951 + 1.5707963;
                float2 k = float2(cos(ang), sin(ang)) * 2.0;             // triangle circonscrit au cercle unité
                // disque d'au moins un texel et demi de la carte d'ombre (3 sigma), opacité réduite d'autant (même
                // couverture moyenne) : sinon les petites gaussiennes passent entre les texels et l'ombre est trouée
            #if _CASTING_PUNCTUAL_LIGHT_SHADOW
                float texel = 2.0 * length(_LightPosition - d.xyz) / (abs(UNITY_MATRIX_P[0][0]) * max(_GOmbreResAdd, 64.0));
            #else
                float texel = 2.0 / (abs(UNITY_MATRIX_P[0][0]) * max(_GOmbreResPrincipale, 64.0));
            #endif
                float sig = max(d.w, 0.5 * texel);
                a *= (d.w / sig) * (d.w / sig);
                float R = 3.0 * sig;
                float3 p = d.xyz + (T * k.x + B * k.y) * R;
                p = ApplyShadowBias(p, L, L);
                o.pos = TransformWorldToHClip(p);
            #if UNITY_REVERSED_Z
                o.pos.z = min(o.pos.z, UNITY_NEAR_CLIP_VALUE);
            #else
                o.pos.z = max(o.pos.z, UNITY_NEAR_CLIP_VALUE);
            #endif
                o.uv = k * 3.0;
                o.a = a;
                return o;
            }

            half4 frag(v2f i) : SV_Target
            {
                float alpha = i.a * exp(-0.5 * dot(i.uv, i.uv));
                // trame (bruit de gradient entrelacé) : part des pixels qui ombrent = opacité
                float n = frac(52.9829189 * frac(dot(i.pos.xy, float2(0.06711056, 0.00583715))));
                clip(alpha - n);
                return 0;
            }
            ENDHLSL
        }
    }
}
