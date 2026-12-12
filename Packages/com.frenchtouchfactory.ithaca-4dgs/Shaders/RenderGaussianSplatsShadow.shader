// SPDX-License-Identifier: MIT
// Cartes d'ombre (05/12/2026, Gaussian4DLighting) : comme Render Splats, mais chaque point est garde avec une probabilite
// ~ noyau x opacite et la profondeur vue de la lumiere est ecrite dans la seconde cible (plus grande = plus pres).
Shader "Gaussian Splatting/Render Splats Shadow"
{
    SubShader
    {
        Tags { "RenderType"="Transparent" "Queue"="Transparent" }

        Pass
        {
            ZWrite Off
            Blend 0 OneMinusDstAlpha One
            Blend 1 One One
            BlendOp 1 Max
            Cull Off
            
CGPROGRAM
#pragma vertex vert
#pragma fragment frag
#pragma require compute
#pragma use_dxc

#include "GaussianSplatting.hlsl"

StructuredBuffer<uint> _OrderBuffer;

struct v2f
{
    half4 col : COLOR0;
    float2 pos : TEXCOORD0;
    float splatDepth : TEXCOORD1;
    float4 vertex : SV_POSITION;
};

StructuredBuffer<SplatViewData> _SplatViewData;
ByteAddressBuffer _SplatSelectedBits;
uint _SplatBitsValid;
float4 _Gaussian4DTargetSize;   // taille de l'image des gaussiennes (passe URP 4D) ; 0 = _ScreenParams
// passe d'ombre (05/12/2026, vues hors ecran shadowPass, Gaussian4DLighting) : chaque point garde avec une probabilite
// ~ noyau x opacite (seuil tire par point et par gaussienne : les gaussiennes superposees s'additionnent), profondeur
// vue de la lumiere ecrite (plus grande = plus pres) ; le filtrage de la lecture rend une ombre continue
float4 _GShadowAtlas;

v2f vert (uint vtxID : SV_VertexID, uint instID : SV_InstanceID)
{
    v2f o = (v2f)0;
    instID = _OrderBuffer[instID];
    o.splatDepth = (float)((instID * 2654435761u) >> 8) / 16777216.0;   // graine de la gaussienne (tramage des ombres ; même valeur aux 4 coins)
	SplatViewData view = _SplatViewData[instID];
	float4 centerClipPos = view.pos;
	bool behindCam = centerClipPos.w <= 0;
	if (behindCam)
	{
		o.vertex = asfloat(0x7fc00000); // NaN discards the primitive
	}
	else
	{
		o.col.r = f16tof32(view.color.x >> 16);
		o.col.g = f16tof32(view.color.x);
		o.col.b = f16tof32(view.color.y >> 16);
		o.col.a = f16tof32(view.color.y);

		uint idx = vtxID;
		float2 quadPos = float2(idx&1, (idx>>1)&1) * 2.0 - 1.0;
		quadPos *= 2;

		o.pos = quadPos;

		float2 taille = _Gaussian4DTargetSize.x > 0 ? _Gaussian4DTargetSize.xy : _ScreenParams.xy;
		float2 deltaScreenPos = (quadPos.x * view.axis1 + quadPos.y * view.axis2) * 2 / taille;
		o.vertex = centerClipPos;
		o.vertex.xy += deltaScreenPos * centerClipPos.w;

		// is this splat selected?
		if (_SplatBitsValid)
		{
			uint wordIdx = instID / 32;
			uint bitIdx = instID & 31;
			uint selVal = _SplatSelectedBits.Load(wordIdx * 4);
			if (selVal & (1 << bitIdx))
			{
				o.col.a = -1;				
			}
		}
	}
	FlipProjectionIfBackbuffer(o.vertex);
    return o;
}

struct FragOut
{
    half4 color : SV_Target0;
    float depth : SV_Target1;
};
FragOut frag (v2f i)
{
    FragOut fo = (FragOut)0;
	float power = -dot(i.pos, i.pos);
	if (power < -4.0) discard;
	float alpha = saturate(exp(power) * max(i.col.a, 0));
	float n = frac(52.9829189 * frac(dot(i.vertex.xy, float2(0.06711056, 0.00583715))) + i.splatDepth);
	if (alpha < 0.6 * n + 0.002) discard;
	fo.color = half4(0, 0, 0, 1);
	fo.depth = _GShadowAtlas.z > 0.5 ? i.vertex.z : 1.0 - i.vertex.z;
	return fo;
}
ENDCG
        }
    }
}
