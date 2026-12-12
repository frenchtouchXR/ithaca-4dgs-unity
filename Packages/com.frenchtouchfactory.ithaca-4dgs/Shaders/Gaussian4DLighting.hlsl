// SPDX-License-Identifier: MIT
// Eclairage et ombres communs aux gaussiennes (Splat4DUtilities.compute) et aux maillages eclaires (shader ITHACA de
// l'application), 05/12/2026, comme la visionneuse du site (render/lighting.js). Valeurs poussees par Gaussian4DLighting.
//   _GLights[4k]   = (genre 1 soleil 2 ponctuelle 3 spot, position monde)
//   _GLights[4k+1] = (direction eclairee, portee ; 0 = sans limite)
//   _GLights[4k+2] = (couleur x intensite, premiere vue d'ombre ou -1)
//   _GLights[4k+3] = (cos cone exterieur, cos interieur, rayon du filtrage en texels, ombres URP : 0 non, 1 lumiere
//                     principale, 2 lumiere additionnelle)
// Ombres URP (12/12/2026, export Unity etape 3 ; seulement avec G4D_OMBRES_URP, defini par Splat4DUtilities.compute) :
// cartes d'ombre d'URP de la camera en cours (_GUrpMainShadow, _GUrpAddShadow, poussees par Gaussian4DURPFeature) et
// matrices globales d'URP ; une lumiere additionnelle est retrouvee par sa position dans _AdditionalLightsPosition.
// Ombres : atlas de profondeur (une vue pour un soleil ou un spot, six pour une ponctuelle : +x -x +y -y +z -z), valeur
// plus grande = plus pres de la lumiere (0 = rien) ; gaussiennes tramees par opacite, filtrage de 8 points.
#ifndef GAUSSIAN4D_LIGHTING_HLSL
#define GAUSSIAN4D_LIGHTING_HLSL

uint _GLightOn, _GLightN, _GHemi;
float3 _GAmbient, _GAmbientGround;
float4 _GLights[32];
float4x4 _GShadowVP[16];          // monde -> clip de chaque vue d'ombre (projection GPU)
float4 _GShadowRect[16];          // rectangle de la vue dans l'atlas (u, v, largeur, hauteur) ; largeur 0 : pas de vue
float4 _GShadowAtlas;             // largeur, hauteur, renverse (1 : profondeur inversee), echelle de la scene
Texture2D<float> _GShadowDepth;

static const float2 G4D_POISSON[8] = { float2(-0.613, 0.354), float2(0.170, -0.940), float2(-0.299, -0.792), float2(0.645, 0.493),
    float2(-0.651, -0.717), float2(0.421, -0.027), float2(-0.818, -0.143), float2(0.180, 0.888) };

float G4DEpaule(float3 c0, out float3 c)
{
    float m = max(c0.r, max(c0.g, c0.b));
    c = c0;
    if (m > 0.8) c = c0 * ((0.8 + 0.2 * (1.0 - exp(-(m - 0.8) / 0.2))) / m);
    return m;
}
float3 Epaule(float3 c) { float3 r; G4DEpaule(c, r); return r; }

// part de lumiere recue (0 : ombre) au point P de la vue d'ombre t
float G4DOmbreVue(int t, float3 P, float rayon)
{
    float4 r = _GShadowRect[t];
    if (r.z <= 0) return 1.0;
    float4 c = mul(_GShadowVP[t], float4(P, 1));
    if (c.w <= 0) return 1.0;
    float3 n = c.xyz / c.w;
    if (abs(n.x) > 1 || abs(n.y) > 1) return 1.0;
    float z = _GShadowAtlas.z > 0.5 ? n.z : 1.0 - (n.z * 0.5 + 0.5);
    if (z <= 0 || z >= 1) return 1.0;
    // ligne de l'atlas : projection GPU d'une image (retournee sur D3D, Vulkan, Metal, qui ont aussi la profondeur
    // inversee : ligne 0 = y +1 ; OpenGL : ligne 0 = y -1), rectangles en lignes Unity (Gaussian4DLighting)
    float2 uv = float2(n.x * 0.5 + 0.5, _GShadowAtlas.z > 0.5 ? 0.5 - 0.5 * n.y : 0.5 + 0.5 * n.y);
    float2 px = (r.xy + uv * r.zw) * _GShadowAtlas.xy;
    float2 lo = r.xy * _GShadowAtlas.xy, hi = (r.xy + r.zw) * _GShadowAtlas.xy - 1;
    float s = 0;
    [unroll] for (int j = 0; j < 8; j++)
    {
        int2 q = (int2)clamp(px + G4D_POISSON[j] * rayon, lo, hi);
        float d = _GShadowDepth.Load(int3(q, 0));
        s += d > z ? 0.0 : 1.0;
    }
    return s / 8.0;
}

#ifdef G4D_OMBRES_URP
Texture2D<float> _GUrpMainShadow;
Texture2D<float> _GUrpAddShadow;
uint _GUrpOn;                          // bit 0 : carte principale, bit 1 : carte des additionnelles
uint _GUrpCascades;                    // cascades de la lumière principale (asset URP, Gaussian4DUnityLights)
float4x4 _MainLightWorldToShadow[5];
float4 _CascadeShadowSplitSpheres0, _CascadeShadowSplitSpheres1, _CascadeShadowSplitSpheres2, _CascadeShadowSplitSpheres3;
float4 _CascadeShadowSplitSphereRadii;
float4 _AdditionalLightsCount;
float4 _AdditionalLightsPosition[32];
float4 _AdditionalShadowParams[32];
float4x4 _AdditionalLightsWorldToShadow[64];

// part de lumiere a la coordonnee c (uv, profondeur) d'une carte d'ombre URP : 4 texels voisins
float G4DUrpCarte(Texture2D<float> tex, float3 c)
{
    if (c.x <= 0 || c.x >= 1 || c.y <= 0 || c.y >= 1 || c.z <= 0 || c.z >= 1) return 1.0;
    uint w, h; tex.GetDimensions(w, h);
    float2 px = c.xy * float2(w, h) - 0.5;
    int2 p0 = (int2)floor(px), hi = int2(w, h) - 1;
    float s = 0;
    [unroll] for (int j = 0; j < 4; j++)
    {
        float d = tex.Load(int3(clamp(p0 + int2(j & 1, j >> 1), int2(0, 0), hi), 0));
        s += (_GShadowAtlas.z > 0.5 ? c.z <= d : c.z >= d) ? 1.0 : 0.0;
    }
    return s * 0.25;
}

float G4DUrpPrincipale(float3 P)
{
    if ((_GUrpOn & 1u) == 0) return 1.0;
    float3 f0 = P - _CascadeShadowSplitSpheres0.xyz, f1 = P - _CascadeShadowSplitSpheres1.xyz;
    float3 f2 = P - _CascadeShadowSplitSpheres2.xyz, f3 = P - _CascadeShadowSplitSpheres3.xyz;
    float4 d2 = float4(dot(f0, f0), dot(f1, f1), dot(f2, f2), dot(f3, f3));
    float4 wgt = float4(d2 < _CascadeShadowSplitSphereRadii);
    wgt.yzw = saturate(wgt.yzw - wgt.xyz);
    int ci = _GUrpCascades <= 1 ? 0 : (int)(4.0 - dot(wgt, float4(4, 3, 2, 1)));   // une cascade : URP ne pose pas les sphères
    if (ci >= 4) return 1.0;
    float4 c = mul(_MainLightWorldToShadow[ci], float4(P, 1));
    return G4DUrpCarte(_GUrpMainShadow, c.xyz);
}

int G4DFace(float3 d)
{
    float3 a = abs(d);
    return a.z >= a.x && a.z >= a.y ? (d.z < 0 ? 5 : 4) : a.y >= a.x ? (d.y < 0 ? 3 : 2) : (d.x < 0 ? 1 : 0);
}

float G4DUrpAdditionnelle(float3 pos, float3 P)
{
    if ((_GUrpOn & 2u) == 0) return 1.0;
    int n = min((int)_AdditionalLightsCount.x, 32);
    for (int j = 0; j < n; j++)
    {
        float4 lp = _AdditionalLightsPosition[j];
        if (lp.w < 0.5 || dot(lp.xyz - pos, lp.xyz - pos) > 1e-6) continue;
        float4 sp = _AdditionalShadowParams[j];
        int slice = (int)sp.w;
        if (slice < 0) return 1.0;
        if (sp.z > 0.5) slice += G4DFace(P - pos);
        if (slice >= 64) return 1.0;
        float4 c = mul(_AdditionalLightsWorldToShadow[slice], float4(P, 1));
        if (c.w <= 0) return 1.0;
        return lerp(1.0, G4DUrpCarte(_GUrpAddShadow, c.xyz / c.w), saturate(sp.x));
    }
    return 1.0;
}
#endif

// lumiere k au point P (deja decale vers la lumiere : pas d'ombre sur soi-meme)
float G4DOmbre(uint k, float3 P)
{
    float4 a = _GLights[k * 4], c = _GLights[k * 4 + 2], d = _GLights[k * 4 + 3];
#ifdef G4D_OMBRES_URP
    if (d.w > 1.5) return G4DUrpAdditionnelle(a.yzw, P);
    if (d.w > 0.5) return G4DUrpPrincipale(P);
#endif
    int t = (int)round(c.w);
    if (t < 0) return 1.0;
    if (a.x > 1.5 && a.x < 2.5)
    {
        float3 v = P - a.yzw, w = abs(v);
        t += w.x >= w.y && w.x >= w.z ? (v.x > 0 ? 0 : 1) : w.y >= w.z ? (v.y > 0 ? 2 : 3) : (v.z > 0 ? 4 : 5);
    }
    return G4DOmbreVue(t, P, max(d.z, 1.0));
}

// direction vers la lumiere k et attenuation (portee, 1 / d^2, cone)
float G4DLumiere(uint k, float3 wp, out float3 l)
{
    float4 a = _GLights[k * 4], b = _GLights[k * 4 + 1], d = _GLights[k * 4 + 3];
    float att = 1.0;
    if (a.x < 1.5) { l = -b.xyz; return 1.0; }
    float3 lv = a.yzw - wp;
    float dist = length(lv);
    l = lv / max(dist, 1e-6);
    att = 1.0 / max(dist * dist, 0.01);
    if (b.w > 0.0) { float r = saturate(1.0 - pow(dist / b.w, 4.0)); att *= r * r; }
    if (a.x > 2.5) att *= smoothstep(d.x, d.y, dot(-l, b.xyz));
    return att;
}

// gaussienne : normale nw (vers la camera), platitude flt, V vers la camera, recoit, wsize : plus grand axe (monde)
float3 LumiereSplat(float3 wp, float3 nw, float flt, float3 V, bool recoit, float wsize)
{
    float3 L = _GHemi != 0 ? lerp(0.5 * (_GAmbient + _GAmbientGround), lerp(_GAmbientGround, _GAmbient, nw.y * 0.5 + 0.5), flt) : _GAmbient;
    float edge = pow(1.0 - max(dot(nw, V), 0.0), 3.0) * flt;
    for (uint k = 0; k < 8; k++)
    {
        if (k >= _GLightN) break;
        float3 l;
        float att = G4DLumiere(k, wp, l);
        if (att <= 0.0) continue;
        float ndl = lerp(0.55, max((dot(nw, l) + 0.35) / 1.35, 0.0), flt);
        float rim = 0.7 * edge * max(dot(-V, l), 0.0);
        float3 c = _GLights[k * 4 + 2].rgb;
        if (att * (ndl + rim) * max(c.r, max(c.g, c.b)) < 1e-3) continue;
        float sh = recoit ? G4DOmbre(k, wp + l * (2.0 * wsize + 0.01 * _GShadowAtlas.w)) : 1.0;
        L += c * att * (ndl + rim) * sh;
    }
    return L;
}

// maillage eclaire (Lambert, comme les maillages three.js du site ; intensite 1 = couleur d'origine face a la lumiere)
float3 LumiereMaillage(float3 wp, float3 n, bool recoit)
{
    if (_GLightOn == 0) return float3(1, 1, 1);
    float3 L = _GHemi != 0 ? lerp(_GAmbientGround, _GAmbient, n.y * 0.5 + 0.5) : _GAmbient;
    for (uint k = 0; k < 8; k++)
    {
        if (k >= _GLightN) break;
        float3 l;
        float att = G4DLumiere(k, wp, l);
        float ndl = max(dot(n, l), 0.0);
        if (att * ndl <= 0.0) continue;
        float sh = recoit ? G4DOmbre(k, wp + (n * 0.01 + l * 0.02) * _GShadowAtlas.w) : 1.0;
        L += _GLights[k * 4 + 2].rgb * att * ndl * sh;
    }
    return L;
}
#endif
