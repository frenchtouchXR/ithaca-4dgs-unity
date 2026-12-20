// SPDX-License-Identifier: MIT
// Ciel procédural des montages « Mes Montages » (20/12/2026, export Unity des ciels) : portage fidèle du FRAG GLSL de
// orchestrateur/site/montages/ciel.js (dégradé haut / horizon / sol, soleil disque + halos, lune et ses mers, étoiles qui
// scintillent, Voie lactée, aurore en rideaux, nuages fbm qui défilent, brume d'horizon, teinte, luminosité, rotation).
// Skybox (RenderSettings.skybox), built-in et URP, Quest (stéréo en une passe).
//
// Deux ciels dans la même passe (A puis B), comme les deux calques du site : couleur = mix(mix(fond, A, opA), B, opB),
// opA = fondus du premier ciel, opB = fondus du second × passage de l'un à l'autre pendant le chevauchement (calculé par
// MontageCiel). Le second n'est calculé que si opB > 0.
//
// Repère : les calculs se font dans le repère du site (three.js, droitier) : direction Unity (x, y, z) → (x, y, −z), comme
// l'importeur. Les couleurs reçues sont les couleurs LINÉAIRES des #rrggbb (Color.set de three.js) ; le site écrit le
// résultat tel quel dans le canevas (ShaderMaterial sans conversion, sans tone mapping) : la valeur affichée est donc
// celle calculée ici, mélangée au fond (#rrggbb du fond, valeur affichée) puis bornée à [0, 1]. En espace linéaire Unity,
// cette valeur affichée est reconvertie (sRGB → linéaire) pour que l'écran montre exactement la même chose.
Shader "ITHACA/Ciel Montage"
{
    Properties
    {
        _Temps ("Temps du montage (s)", Float) = 0
        _Fond ("Fond (valeur affichée, sans conversion)", Vector) = (0, 0, 0, 1)

        [Header(Ciel A)]
        _OpA ("Opacité A", Range(0, 1)) = 1
        _HautA ("Haut (linéaire)", Vector) = (0.05, 0.19, 0.58, 0)
        _HorA ("Horizon (linéaire)", Vector) = (0.48, 0.66, 0.85, 0)
        _SolA ("Sol (linéaire)", Vector) = (0.15, 0.14, 0.12, 0)
        _AstreCA ("Astre : couleur (linéaire)", Vector) = (1, 0.92, 0.79, 0)
        _AstreDA ("Astre : direction (repère du site)", Vector) = (0, 1, 0, 0)
        _NuagesCA ("Nuages : couleur (linéaire)", Vector) = (0.9, 0.92, 0.94, 0)
        _OmbreNA ("Nuages : ombre (linéaire)", Vector) = (0.4, 0.45, 0.53, 0)
        _TeinteA ("Teinte (linéaire)", Vector) = (1, 1, 1, 0)
        _P1A ("astreT, astreG, lune, etoiles", Vector) = (0, 0, 0, 0)
        _P2A ("voie, aurore, nuages, brume", Vector) = (0, 0, 0, 0)
        _P3A ("lum, vitN, rot (rad), jour", Vector) = (1, 1, 0, 1)

        [Header(Ciel B)]
        _OpB ("Opacité B", Range(0, 1)) = 0
        _HautB ("Haut (linéaire)", Vector) = (0, 0, 0, 0)
        _HorB ("Horizon (linéaire)", Vector) = (0, 0, 0, 0)
        _SolB ("Sol (linéaire)", Vector) = (0, 0, 0, 0)
        _AstreCB ("Astre : couleur (linéaire)", Vector) = (0, 0, 0, 0)
        _AstreDB ("Astre : direction (repère du site)", Vector) = (0, -1, 0, 0)
        _NuagesCB ("Nuages : couleur (linéaire)", Vector) = (0, 0, 0, 0)
        _OmbreNB ("Nuages : ombre (linéaire)", Vector) = (0, 0, 0, 0)
        _TeinteB ("Teinte (linéaire)", Vector) = (1, 1, 1, 0)
        _P1B ("astreT, astreG, lune, etoiles", Vector) = (0, 0, 0, 0)
        _P2B ("voie, aurore, nuages, brume", Vector) = (0, 0, 0, 0)
        _P3B ("lum, vitN, rot (rad), jour", Vector) = (1, 1, 0, 1)
    }
    SubShader
    {
        Tags { "Queue" = "Background" "RenderType" = "Background" "PreviewType" = "Skybox" }
        Cull Off ZWrite Off

        Pass
        {
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #pragma multi_compile_instancing
            #include "UnityCG.cginc"

            float _Temps;
            float4 _Fond;
            float _OpA, _OpB;
            float4 _HautA, _HorA, _SolA, _AstreCA, _AstreDA, _NuagesCA, _OmbreNA, _TeinteA, _P1A, _P2A, _P3A;
            float4 _HautB, _HorB, _SolB, _AstreCB, _AstreDB, _NuagesCB, _OmbreNB, _TeinteB, _P1B, _P2B, _P3B;

            struct appdata
            {
                float4 vertex : POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float3 dir : TEXCOORD0;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            v2f vert(appdata v)
            {
                v2f o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_OUTPUT(v2f, o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.pos = UnityObjectToClipPos(v.vertex);
                o.dir = mul((float3x3)unity_ObjectToWorld, v.vertex.xyz);
                return o;
            }

            struct Ciel
            {
                float3 haut, hor, sol, astreC, astreD, nuagesC, ombreN, teinte;
                float astreT, astreG, lune, etoiles, voie, aurore, nuages, brume, lum, vitN, rot, jour;
            };

            #define DEG 0.017453292519943295

            float h1(float3 p) { p = frac(p * 0.3183099 + 0.1); p *= 17.0; return frac(p.x * p.y * p.z * (p.x + p.y + p.z)); }
            float h2(float2 p) { return frac(sin(dot(p, float2(127.1, 311.7))) * 43758.5453); }
            float b2(float2 p)
            {
                float2 i = floor(p), f = frac(p); f = f * f * (3.0 - 2.0 * f);
                return lerp(lerp(h2(i), h2(i + float2(1.0, 0.0)), f.x), lerp(h2(i + float2(0.0, 1.0)), h2(i + float2(1.0, 1.0)), f.x), f.y);
            }
            float fbm(float2 p)
            {
                float s = 0.0, a = 0.5;
                [unroll] for (int i = 0; i < 5; i++) { s += a * b2(p); p = p * 2.03 + float2(1.7, 9.2); a *= 0.5; }
                return s;
            }
            float b3(float3 p)
            {
                float3 i = floor(p), f = frac(p); f = f * f * (3.0 - 2.0 * f);
                return lerp(lerp(lerp(h1(i), h1(i + float3(1, 0, 0)), f.x), lerp(h1(i + float3(0, 1, 0)), h1(i + float3(1, 1, 0)), f.x), f.y),
                            lerp(lerp(h1(i + float3(0, 0, 1)), h1(i + float3(1, 0, 1)), f.x), lerp(h1(i + float3(0, 1, 1)), h1(i + float3(1, 1, 1)), f.x), f.y), f.z);
            }

            // d : direction normalisée dans le repère du site ; renvoie la couleur « affichée » du ciel (avant fondu)
            float3 Calcul(float3 d, Ciel C, float uT)
            {
                float cr = cos(C.rot), sr = sin(C.rot);
                float3 q = float3(cr * d.x + sr * d.z, d.y, -sr * d.x + cr * d.z);   // rotation du ciel
                float y = d.y;
                float3 c = y >= 0.0 ? lerp(C.hor, C.haut, pow(saturate(y), 0.55)) : lerp(C.hor, C.sol, saturate(-y * 5.0));
                // astre (soleil ou lune) : disque, halo, éclat autour du soleil
                float ca = dot(d, C.astreD), rr = max(C.astreT, 0.0001) * DEG;
                float disque = C.astreT > 0.0 ? smoothstep(cos(rr), cos(rr * 0.85), ca) : 0.0;
                float pca = max(ca, 0.0);
                if (C.lune > 0.5)
                {
                    float3 tg = normalize(cross(C.astreD, float3(0.0, 1.0, 0.0)) + 1e-4), bt = cross(tg, C.astreD);
                    float2 l = float2(dot(d, tg), dot(d, bt)) / rr;
                    float mers = 0.75 + 0.25 * b2(l * 3.0 + 4.0);
                    c = lerp(c, C.astreC * mers * 1.25, disque) + C.astreC * pow(pca, 900.0) * C.astreG * 0.6;
                }
                else c += C.astreC * (disque * 6.0 + pow(pca, 300.0) * 1.2 * C.astreG + pow(pca, 12.0) * 0.35 * C.astreG);
                // étoiles et Voie lactée (masquées par le jour, les nuages et près de l'horizon)
                float nuit = 1.0 - C.jour, haut = smoothstep(-0.02, 0.25, y);
                if (C.etoiles > 0.0)
                {
                    float3 p = q * 260.0, i = floor(p), f = frac(p) - 0.5;
                    float h = h1(i), v = step(1.0 - 0.012 * C.etoiles, h);
                    float ecl = v * smoothstep(0.32, 0.0, length(f)) * (0.55 + 0.45 * sin(uT * (1.5 + 3.0 * frac(h * 37.0)) + h * 60.0));
                    c += float3(0.85, 0.9, 1.0) * ecl * 2.2 * haut * nuit;
                }
                if (C.voie > 0.0)
                {
                    float3 n = normalize(float3(0.35, 0.55, 0.76));
                    float x = dot(q, n) / 0.16;                       // pow(x, 2.0) du site (x négatif : carré)
                    float bd = exp(-x * x), nb = b3(q * 7.0) * 0.6 + b3(q * 19.0) * 0.4;
                    c += float3(0.62, 0.66, 0.8) * bd * smoothstep(0.35, 0.95, nb) * 0.55 * C.voie * haut * nuit;
                }
                // aurore : rideaux qui ondulent (ligne de base qui serpente, rayons verticaux, vert en bas → violet en haut)
                if (C.aurore > 0.0 && y > 0.0)
                {
                    float az = atan2(q.z, q.x), hz = y / (y + 0.35);
                    [unroll] for (int k = 0; k < 2; k++)
                    {
                        float fk = (float)k;
                        float base = 0.22 + 0.09 * fk + 0.06 * sin(az * (2.0 + fk) + uT * 0.06 + fk * 2.0) + 0.05 * (b2(float2(az * 3.0 + fk * 7.0, uT * 0.04)) - 0.5);
                        float e = hz - base, rideau = smoothstep(-0.02, 0.01, e) * exp(-max(e, 0.0) / (0.16 + 0.06 * fk));
                        float br = b2(float2(az * 55.0 + fk * 13.0, uT * 0.25));
                        float rayons = 0.35 + 0.65 * br * br, vie = 0.6 + 0.4 * sin(uT * 0.5 + az * 4.0 + fk);
                        float3 col = lerp(float3(0.15, 1.0, 0.5), float3(0.65, 0.3, 1.0), smoothstep(0.0, 0.18, e));
                        c += col * rideau * rayons * vie * (1.0 - 0.35 * fk) * C.aurore * smoothstep(0.0, 0.06, y);
                    }
                }
                // nuages : couche plane au-dessus de la scène, qui défile ; éclairés par l'astre, liseré près du soleil
                if (C.nuages > 0.0 && y > 0.0)
                {
                    float2 uv = q.xz / (y + 0.12) * 0.9 + float2(uT * 0.012 * C.vitN, uT * 0.004 * C.vitN);
                    float n = fbm(uv * 1.3);
                    float m = smoothstep(1.0 - C.nuages * 0.95, 1.18 - C.nuages * 0.95, n + 0.08 * C.nuages) * smoothstep(0.0, 0.12, y);
                    float ep = smoothstep(0.3, 1.0, fbm(uv * 1.3 + float2(0.07, 0.05)));
                    float3 cn = lerp(C.nuagesC, C.ombreN, ep * 0.85);
                    cn += C.astreC * pow(pca, 20.0) * 0.8 * C.astreG * C.jour;
                    c = lerp(c, cn, m * 0.97);
                }
                // brume : l'horizon se fond dans la couleur de l'horizon
                c = lerp(c, C.hor * 1.04, C.brume * exp(-max(y, 0.0) * 7.0) * 0.9);
                return c * C.teinte * C.lum;
            }

            Ciel CielA()
            {
                Ciel C;
                C.haut = _HautA.rgb; C.hor = _HorA.rgb; C.sol = _SolA.rgb; C.astreC = _AstreCA.rgb; C.astreD = _AstreDA.xyz;
                C.nuagesC = _NuagesCA.rgb; C.ombreN = _OmbreNA.rgb; C.teinte = _TeinteA.rgb;
                C.astreT = _P1A.x; C.astreG = _P1A.y; C.lune = _P1A.z; C.etoiles = _P1A.w;
                C.voie = _P2A.x; C.aurore = _P2A.y; C.nuages = _P2A.z; C.brume = _P2A.w;
                C.lum = _P3A.x; C.vitN = _P3A.y; C.rot = _P3A.z; C.jour = _P3A.w;
                return C;
            }

            Ciel CielB()
            {
                Ciel C;
                C.haut = _HautB.rgb; C.hor = _HorB.rgb; C.sol = _SolB.rgb; C.astreC = _AstreCB.rgb; C.astreD = _AstreDB.xyz;
                C.nuagesC = _NuagesCB.rgb; C.ombreN = _OmbreNB.rgb; C.teinte = _TeinteB.rgb;
                C.astreT = _P1B.x; C.astreG = _P1B.y; C.lune = _P1B.z; C.etoiles = _P1B.w;
                C.voie = _P2B.x; C.aurore = _P2B.y; C.nuages = _P2B.z; C.brume = _P2B.w;
                C.lum = _P3B.x; C.vitN = _P3B.y; C.rot = _P3B.z; C.jour = _P3B.w;
                return C;
            }

            // sRGB → linéaire exact (même formule que three.js)
            float3 VersLineaire(float3 c)
            {
                return lerp(c * 0.0773993808, pow(max(c * 0.9478672986 + 0.0521327014, 1e-6), 2.4), step(0.04045, c));
            }

            half4 frag(v2f i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                float3 du = normalize(i.dir);
                float3 d = float3(du.x, du.y, -du.z);                  // repère du site (three.js)
                float3 c = _Fond.rgb;
                [branch] if (_OpA > 0.0) c = saturate(lerp(c, saturate(Calcul(d, CielA(), _Temps)), _OpA));
                [branch] if (_OpB > 0.0) c = saturate(lerp(c, saturate(Calcul(d, CielB(), _Temps)), _OpB));
            #ifndef UNITY_COLORSPACE_GAMMA
                c = VersLineaire(c);
            #endif
                return half4(c, 1.0);
            }
            ENDHLSL
        }
    }
    Fallback Off
}
