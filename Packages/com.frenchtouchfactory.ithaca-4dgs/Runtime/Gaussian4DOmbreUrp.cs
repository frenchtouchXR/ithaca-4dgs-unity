// SPDX-License-Identifier: MIT
// Ombre d'un rendu de gaussiennes dans les cartes d'ombre d'URP (12/12/2026, export Unity étape 3) : un MeshRenderer
// « ombres seules » (ShadowCastingMode.ShadowsOnly), temporaire (HideAndDontSave), dont le maillage n'a que des
// numéros de sommets (3 par gaussienne, partagé entre rendus par capacité) ; le shader Hidden/ITHACA/GaussiennesOmbreURP
// lit le centre, la taille et l'opacité de chaque gaussienne (_SplatOmbre, calculés par Splat4DUtilities.compute). URP le
// dessine dans toutes ses cartes d'ombre (lumière principale, spots, ponctuelles) : les maillages URP Lit reçoivent
// l'ombre des personnes sans shader spécial. Boîte de visibilité : celle du modèle, agrandie d'un mètre.
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace GaussianSplatting4D.Runtime
{
    sealed class Gaussian4DOmbreUrp
    {
        static readonly Dictionary<int, Mesh> s_Maillages = new();
        static Material s_Mat;
        static readonly int kOmbre = Shader.PropertyToID("_SplatOmbre"), kNombre = Shader.PropertyToID("_SplatOmbreCount");

        GameObject m_Go;
        MeshRenderer m_Rendu;
        MeshFilter m_Filtre;
        MaterialPropertyBlock m_Mpb;

        static Mesh Maillage(int n)
        {
            int cap = Mathf.NextPowerOfTwo(Mathf.Max(n, 1024));
            if (s_Maillages.TryGetValue(cap, out var m) && m) return m;
            m = new Mesh { name = $"OmbreGaussiennes{cap}", hideFlags = HideFlags.HideAndDontSave, indexFormat = IndexFormat.UInt32 };
            int sommets = 3 * cap;
            m.SetVertexBufferParams(sommets, new VertexAttributeDescriptor(VertexAttribute.Position, VertexAttributeFormat.Float16, 4));
            var idx = new int[sommets];
            for (int i = 0; i < sommets; i++) idx[i] = i;
            m.SetIndexBufferParams(sommets, IndexFormat.UInt32);
            m.SetIndexBufferData(idx, 0, 0, sommets, MeshUpdateFlags.DontRecalculateBounds | MeshUpdateFlags.DontValidateIndices);
            m.subMeshCount = 1;
            m.SetSubMesh(0, new SubMeshDescriptor(0, sommets, MeshTopology.Triangles), MeshUpdateFlags.DontRecalculateBounds | MeshUpdateFlags.DontValidateIndices);
            m.bounds = new Bounds(Vector3.zero, Vector3.one * 1e4f);
            s_Maillages[cap] = m;
            return m;
        }

        /// <summary>Met à jour (ou cache) l'ombre : buffer de la gaussienne (null : rien), nombre, boîte monde, couche.</summary>
        public void Maj(bool actif, Shader shader, GraphicsBuffer buffer, int n, Bounds monde, int couche)
        {
            if (!actif || buffer == null || n <= 0)
            {
                if (m_Rendu) m_Rendu.enabled = false;
                return;
            }
            if (!s_Mat)
            {
                if (!shader) shader = Shader.Find("Hidden/ITHACA/GaussiennesOmbreURP");
                if (!shader) return;
                s_Mat = new Material(shader) { name = "OmbreGaussiennesURP", hideFlags = HideFlags.HideAndDontSave };
            }
            if (!m_Go)
            {
                m_Go = new GameObject("OmbreGaussiennesURP") { hideFlags = HideFlags.HideAndDontSave };
                m_Filtre = m_Go.AddComponent<MeshFilter>();
                m_Rendu = m_Go.AddComponent<MeshRenderer>();
                m_Rendu.sharedMaterial = s_Mat;
                m_Rendu.shadowCastingMode = ShadowCastingMode.ShadowsOnly;
                m_Rendu.receiveShadows = false;
                m_Rendu.lightProbeUsage = LightProbeUsage.Off;
                m_Rendu.reflectionProbeUsage = ReflectionProbeUsage.Off;
                m_Rendu.allowOcclusionWhenDynamic = false;
                m_Mpb = new MaterialPropertyBlock();
            }
            var mesh = Maillage(n);
            if (m_Filtre.sharedMesh != mesh) m_Filtre.sharedMesh = mesh;
            m_Go.layer = couche;
            m_Mpb.SetBuffer(kOmbre, buffer);
            m_Mpb.SetInt(kNombre, n);
            m_Rendu.SetPropertyBlock(m_Mpb);
            monde.Expand(2f);
            m_Rendu.bounds = monde;
            m_Rendu.enabled = true;
        }

        public string Etat => m_Go ? $"{m_Go.name} actif {m_Rendu.enabled}, maillage {(m_Filtre.sharedMesh ? m_Filtre.sharedMesh.name : "-")}, matériau {(s_Mat ? s_Mat.shader.name : "-")}" : "pas d'objet";

        public void Liberer()
        {
            if (m_Go) { if (Application.isPlaying) Object.Destroy(m_Go); else Object.DestroyImmediate(m_Go); }
            m_Go = null; m_Rendu = null; m_Filtre = null;
        }
    }
}
