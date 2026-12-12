// SPDX-License-Identifier: MIT
// Effets visuels des montages sur les gaussiennes (12/12/2026, export Unity étape 5) : portage ligne à ligne de
// applyEffects du lecteur JS ITHACA 0.8.0 (render/effects.js) : dissolution, évaporation, flammes, halo, hologramme,
// étincelles, glitch, téléportation (faisceau), néon, hologramme projeté. Mêmes valeurs (_Fx : 4 effets × 4 float4, en
// repère objet, calculées par MontageEffets.cs comme effectValues), même hasard (position de repos quantifiée sur 4 mm),
// mêmes formules ; appliqués dans le calcul de vue (Splat4DUtilities.compute) : déplacement, opacité, taille, couleur.
#ifndef GAUSSIAN_EFFETS_HLSL
#define GAUSSIAN_EFFETS_HLSL

uint _FxN;            // effets actifs (0 : aucun, rien ne change)
float4 _Fx[16];

struct FxOut { float4 tint; float3 glow; float size; float4 mono; float4 rim; float3 rimK; float pt; };

FxOut FxVide() { FxOut o; o.tint = 0; o.glow = 0; o.size = 1; o.mono = 0; o.rim = 0; o.rimK = 0; o.pt = 0; return o; }

uint fxHash(uint x) { x ^= x >> 16; x *= 0x7feb352du; x ^= x >> 15; x *= 0x846ca68bu; x ^= x >> 16; return x; }
float fxRand(uint x) { return float(fxHash(x) >> 8) * (1.0 / 16777216.0); }
uint fxCell(float3 q, float cell)
{
    int3 c = (int3)floor(q / cell);
    return fxHash(((uint)c.x * 73856093u) ^ ((uint)c.y * 19349663u) ^ ((uint)c.z * 83492791u));
}

// effets sur une gaussienne (rest : position de repos ; p : position à l'instant dessiné, déplacée ici ; cam : caméra en
// repère objet) ; rend la nouvelle opacité
float AppliquerEffets(float3 rest, inout float3 p, float alpha, inout FxOut o, float3 cam)
{
    for (uint e = 0; e < 4; e++)
    {
        if (e >= _FxN) break;
        uint b0 = e * 4;
        float4 f0 = _Fx[b0], f1 = _Fx[b0 + 1], f2 = _Fx[b0 + 2], f3 = _Fx[b0 + 3];
        int kind = (int)(f0.x + 0.5);
        uint c = fxCell(rest, 0.004 * f3.x);
        if (kind == 1)                                   // dissolution : les grains disparaissent dans un ordre au hasard
        {
            float h = f1.x > 0.004 * f3.x ? fxRand(fxCell(rest, f1.x)) : fxRand(c);
            float am = f0.y * 1.08;
            alpha *= smoothstep(am - 0.08, am, h);
        }
        else if (kind == 2)                              // évaporation : part d'abord du côté opposé à la direction
        {
            float D = max(f0.w, 1e-3), h = fxRand(c);
            float key = clamp((dot(rest, f2.xyz) - f2.w) * f3.y, 0.0, 1.0);
            float tb = ((1.0 - key) * 0.65 + h * 0.35) * 0.5 * D, life = 0.5 * D;
            float l = clamp((f0.z - tb) / life, 0.0, 1.0);
            if (l > 0.0)
            {
                float tau = l * life;
                float3 rnd = float3(fxRand(c + 1u), fxRand(c + 2u), fxRand(c + 3u)) * 2.0 - 1.0;
                p += f1.xyz * tau * (1.0 + l) + rnd * (f1.w * length(f1.xyz) * tau * 1.5);
                alpha *= 1.0 - smoothstep(0.0, 1.0, l);
                o.size *= 1.0 - 0.5 * l;
            }
        }
        else if (kind == 3)                              // flammes : lumière vacillante, langues qui montent et s'éteignent
        {
            float S = f0.w, T = f0.z, fl = f1.w, h = fxRand(c), h2 = fxRand(c + 1u), h3 = fxRand(c + 2u);
            float n = 0.5 + 0.5 * sin(T * (9.0 + 7.0 * h2) + h * 40.0) * sin(T * 5.3 + h3 * 20.0);
            o.glow += f2.rgb * S * (0.12 + 0.3 * fl * n);
            if (h < 0.22 * S)
            {
                float ph = frac(T * (0.7 + 0.8 * fl) * (0.8 + 0.4 * h2) + h3);
                p += f1.xyz * (ph * (0.6 + 0.4 * h2)) + f3.yzw * (sin(T * 6.0 + h * 30.0) * ph);
                float3 fire = lerp(float3(1.0, 0.95, 0.75), f2.rgb, smoothstep(0.0, 0.45, ph));
                o.tint = float4(fire, max(o.tint.a, 0.9 * S));
                alpha *= (1.0 - ph) * (1.0 - 0.3 * fl * n);
                o.size *= 1.0 - 0.5 * ph;
            }
        }
        else if (kind == 4)                              // halo : le sujet s'illumine, ses bords deviennent un halo doux
        {
            float I = f0.y;
            o.glow += f1.rgb * (0.12 * I);
            o.rim = float4(o.rim.rgb + f1.rgb * (1.4 * I), max(o.rim.w, f0.w));
            o.rimK.yz = max(o.rimK.yz, float2(f1.w * I, 0.6 * I));
            if (fxRand(c + 7u) < 0.07)
            {
                o.size *= 1.0 + 4.0 * I;
                alpha *= 1.0 - 0.93 * I;
                o.tint = float4(f1.rgb, max(o.tint.a, I));
                o.glow += f1.rgb * (0.2 * I);
            }
        }
        else if (kind == 5)                              // hologramme : monochrome, lignes qui défilent, scintillement
        {
            float S = f0.y, T = f0.z;
            float y = dot(p, f1.xyz);
            float ph = frac(y * f1.w - T * f0.w * f1.w);
            float ligne = smoothstep(0.0, 0.1, ph) * (1.0 - smoothstep(0.32, 0.46, ph));
            float sw = frac(y * 0.6 - T * 0.4);
            sw = smoothstep(0.86, 0.97, sw) * (1.0 - smoothstep(0.97, 1.0, sw));
            uint k = (uint)(T * 24.0);
            float fk = fxRand(k * 2654435761u + 5u);
            float flick = 1.0 - f2.w * (fk < 0.1 ? 0.6 : 0.2 * fk);
            float grain = 0.82 + 0.18 * fxRand(c + 21u + k);
            o.mono = float4(f2.rgb, max(o.mono.a, 0.9 * S));
            alpha *= lerp(1.0, (0.1 + 0.9 * ligne) * flick * grain, S);
            o.glow += f2.rgb * (S * (0.3 * ligne + 0.55 * sw) * flick);
        }
        else if (kind == 6)                              // étincelles : une part des gaussiennes devient des étincelles
        {
            float S = f0.y;
            if (fxRand(c + 11u) < f0.w * S)
            {
                float T = f0.z, h2 = fxRand(c + 12u), h3 = fxRand(c + 13u);
                float tw = 0.5 + 0.5 * sin(T * (12.0 + 20.0 * h2) + h3 * 60.0);
                tw *= tw; tw *= tw;
                float a2 = 0.3 + 0.7 * tw;
                if (h2 < 0.65)
                {
                    float rate = 0.4 + 0.5 * h3 + 0.3 * f1.w;
                    float ph = frac(T * rate + h3 * 7.31), age = ph / rate;
                    float3 r = float3(fxRand(c + 14u), fxRand(c + 15u), fxRand(c + 16u)) * 2.0 - 1.0;
                    r /= max(length(r), 1e-3);
                    p += (r * (0.8 * f3.x) + f1.xyz * 0.6) * (f1.w * age);
                    a2 *= smoothstep(0.0, 0.06, ph) * (1.0 - smoothstep(0.5, 1.0, ph));
                }
                alpha = 0.95 * S * a2;
                o.tint = float4(lerp(f2.rgb, float3(1, 1, 1), 0.4 * tw), 1.0);
                o.glow += f2.rgb * (0.5 * tw);
                o.pt = f2.w * (0.6 + 1.1 * tw);
            }
        }
        else if (kind == 7)                              // glitch : tranches décalées de côté, couleurs séparées
        {
            float S = f0.y, T = f0.z;
            uint kh = fxHash((uint)(T * 14.0) * 747796405u + 1u);
            if (float(kh >> 8) * (1.0 / 16777216.0) < 0.25 + 0.6 * S)
            {
                float sh = f1.w * (0.4 + 1.6 * fxRand(kh + 1u));
                uint sid = fxHash((uint)((int)floor(dot(p, f1.xyz) / sh) + 100000) ^ kh);
                float r = float(sid >> 8) * (1.0 / 16777216.0);
                if (r < 0.1 + 0.3 * S)
                {
                    float3 lat = cross(f2.xyz, p - cam);
                    float ll = length(lat);
                    if (ll > 1e-6) p += lat * ((fxRand(sid + 1u) * 2.0 - 1.0) * f0.w / ll);
                    float r2 = fxRand(sid + 2u);
                    o.tint = float4(r2 < 0.5 ? float3(1.0, 0.12, 0.55) : float3(0.1, 0.95, 1.0), max(o.tint.a, 0.55 * S));
                    if (r2 > 0.92) alpha *= 1.0 - S;
                }
            }
        }
        else if (kind == 8)                              // téléportation : faisceau qui monte, le sujet (dis)paraît
        {
            float w = max(f2.w, 0.01), u = f0.y;
            float key = (dot(p, f1.xyz) - f1.w) * f3.y;
            float d = (key - (u * (1.0 + 2.0 * w) - w)) / w;
            float gone = smoothstep(-1.0, 1.0, d);
            if (f0.w > 0.5) gone = 1.0 - gone;
            if (fxRand(c + 31u) < gone) alpha = 0.0;
            float b = 1.0 - min(abs(d), 1.0);
            b *= b;
            o.tint = float4(f2.rgb, max(o.tint.a, 0.8 * b));
            o.glow += f2.rgb * (0.7 * b + 0.12 * sin(3.14159 * clamp(u, 0.0, 1.0)));
            o.size *= 1.0 + 0.5 * b;
        }
        else if (kind == 10)                             // hologramme projeté : translucide, grésillant
        {
            float S = f0.y, T = f0.z, fl = f0.w;
            uint k = (uint)(T * 30.0);
            float fk = fxRand(k * 2654435761u + 9u);
            float flick = clamp(1.0 - fl * (fk < 0.15 ? 0.75 : 0.35 * fk) - 0.12 * fl * sin(T * 7.0), 0.0, 1.0);
            uint kg = fxHash((uint)(T * 10.0) * 747796405u + 3u);
            if (float(kg >> 8) * (1.0 / 16777216.0) < 0.08 + 0.22 * fl)
            {
                uint sid = fxHash((uint)((int)floor(dot(p, f1.xyz) / (0.02 + 0.08 * fxRand(kg + 1u))) + 100000) ^ kg);
                if (float(sid >> 8) * (1.0 / 16777216.0) < 0.3)
                {
                    float3 lat = cross(f1.xyz, p - cam);
                    float ll = length(lat);
                    if (ll > 1e-6) p += lat * ((fxRand(sid + 1u) * 2.0 - 1.0) * f2.w / ll);
                }
            }
            float y = dot(p, f1.xyz);
            float ph = frac(y * f1.w - T * 0.2 * f1.w);
            float ligne = smoothstep(0.0, 0.15, ph) * (1.0 - smoothstep(0.4, 0.6, ph));
            float grain = 0.8 + 0.2 * fxRand(c + 45u + k);
            o.mono = float4(f2.rgb, max(o.mono.a, 0.95 * S));
            alpha *= lerp(1.0, (0.07 + 0.33 * ligne) * flick * grain, S);
            o.glow += f2.rgb * (S * 0.2 * ligne * flick);
            o.rim = float4(o.rim.rgb + f2.rgb * (0.9 * S), max(o.rim.w, 2.0));
        }
        else if (kind == 9)                              // néon : bords lumineux, faces assombries
        {
            o.rim = float4(o.rim.rgb + f1.rgb * (1.6 * f0.y), max(o.rim.w, f0.w));
            o.rimK.xy = max(o.rimK.xy, float2(0.7 * f0.y, 0.8 * f0.y));
        }
    }
    return alpha;
}

// couleur finale (après les couleurs et l'éclairage), comme main() du lecteur JS
float3 CouleurEffets(float3 col, FxOut o, float rimF)
{
    if (o.mono.a > 0.0) col = lerp(col, o.mono.rgb * (0.2 + 1.3 * dot(max(col, 0.0), float3(0.2126, 0.7152, 0.0722))), o.mono.a);
    if (o.rim.w > 0.0)
    {
        float rm = max(o.rim.r, max(o.rim.g, o.rim.b));
        col = lerp(col * (1.0 - o.rimK.x * (1.0 - rimF)), o.rim.rgb / max(rm, 1e-3), saturate(rimF * rm)) + o.rim.rgb * (0.3 * rimF);
    }
    col = lerp(col, o.tint.rgb, o.tint.a) + o.glow;
    return saturate(col);
}
#endif
