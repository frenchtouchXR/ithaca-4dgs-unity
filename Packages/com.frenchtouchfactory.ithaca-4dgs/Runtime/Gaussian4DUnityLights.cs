// SPDX-License-Identifier: MIT
// Éclairage des gaussiennes par les lumières Unity de la scène (12/12/2026, export des montages, étape 1) : à chaque image,
// les Light actives (directionnelle, ponctuelle, spot ; au plus 8, celles qui ont des ombres d'abord) et l'ambiante de
// RenderSettings sont décrites à Gaussian4DLighting (même calcul que la visionneuse du site) ; modifier une Light dans
// l'éditeur rééclaire les gaussiennes « éclairées » (Gaussian4DSplatRenderer.m_Lit). Autre hôte que MontagePlayer (qui
// décrit lui-même les lumières de ses montages) : ne pas mettre les deux dans la même scène.
// Conversion (lumières Unity en intensité linéaire, comme URP) : couleur captée × Light.color (linéaire) × intensity ;
// ponctuelle et spot en 1 / d² avec coupure douce à range (la même fenêtre qu'URP et three.js) ; spot : cône extérieur
// spotAngle / 2, intérieur innerSpotAngle / 2. Ambiante : Flat → ambientLight ; Trilight → ciel et sol ; Skybox → ciel
// (ambientSkyColor) × ambientIntensity.
// Ombres reçues par les gaussiennes (étape 3, 12/12/2026) : par défaut les cartes d'ombre d'URP elles-mêmes (lumière
// principale d'URP et lumières additionnelles avec ombre), où URP dessine les maillages qui projettent et les gaussiennes
// qui projettent (Gaussian4DOmbreUrp) : les mêmes ombres pour les maillages et les gaussiennes. Repli (directionnelle qui
// n'est pas la principale d'URP, ou source « Atlas ITHACA ») : atlas de profondeur 2048 comme MontagePlayer, une vue par
// soleil ou spot, six par ponctuelle, au plus 4 quarts, où sont dessinés les gaussiennes et maillages déclarés à chaque
// image par ProjetteGaussiennes / ProjetteMaillage (MontageSegment « op »).
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace GaussianSplatting4D.Runtime
{
    [ExecuteAlways]
    [DefaultExecutionOrder(1000)]
    [AddComponentMenu("ITHACA/Gaussian 4D Unity Lights")]
    public class Gaussian4DUnityLights : MonoBehaviour
    {
        [Tooltip("Ombres reçues par les gaussiennes (atlas ITHACA) pour les lumières Unity qui ont des ombres")]
        public bool ombres = true;
        public enum SourceOmbres { CartesURP, AtlasITHACA }
        [Tooltip("Ombres reçues par les gaussiennes : cartes d'ombre d'URP (mêmes ombres que les maillages) ou atlas ITHACA (comme l'application Quest)")]
        public SourceOmbres source = SourceOmbres.CartesURP;
        [Tooltip("Journal de l'éclairage toutes les 5 s (lecture)")]
        public bool journal;

        // déclarations de l'image (vidées après usage)
        static readonly Dictionary<Gaussian4DSplatRenderer, Bounds> s_Gaussiennes = new();
        static readonly HashSet<Renderer> s_Maillages = new();
        static Bounds s_Scene; static bool s_AScene;

        /// <summary>Gaussiennes qui projettent une ombre à cette image (boîte monde du modèle).</summary>
        public static void ProjetteGaussiennes(Gaussian4DSplatRenderer r, Bounds b) { if (r) s_Gaussiennes[r] = b; }
        /// <summary>Maillage qui projette une ombre sur les gaussiennes à cette image.</summary>
        public static void ProjetteMaillage(Renderer r) { if (r) s_Maillages.Add(r); }
        /// <summary>Boîte d'un objet visible (profondeur des vues d'ombre).</summary>
        public static void DansScene(Bounds b) { if (s_AScene) s_Scene.Encapsulate(b); else { s_Scene = b; s_AScene = true; } }

        readonly List<Light> m_Lights = new();
        readonly List<Gaussian4DLighting.Lumiere> m_Lum = new();
        readonly HashSet<Gaussian4DSplatRenderer> m_RendusProjettent = new();
        readonly List<Renderer> m_ModelesProjettent = new();
        const int kAtlas = 2048;
        RenderTexture m_AtlasCouv, m_AtlasProf;
        readonly Gaussian4DSplatRenderer.OffscreenView[] m_Vues = new Gaussian4DSplatRenderer.OffscreenView[Gaussian4DLighting.MaxVues];
        readonly Matrix4x4[] m_VuesVP = new Matrix4x4[Gaussian4DLighting.MaxVues];
        readonly Rect[] m_VuesRect = new Rect[Gaussian4DLighting.MaxVues];
        Material m_MatProfondeur;
        Bounds m_Projettent; bool m_AProjettent;
        float m_Journal;
        static readonly int kCascades = Shader.PropertyToID("_GUrpCascades"), kResP = Shader.PropertyToID("_GOmbreResPrincipale"), kResA = Shader.PropertyToID("_GOmbreResAdd");

        void OnDisable()
        {
            foreach (var v in m_Vues) if (v != null) { v.enabled = false; Gaussian4DSplatRenderer.offscreenViews.Remove(v); }
            System.Array.Clear(m_Vues, 0, m_Vues.Length);
            Gaussian4DLighting.Eteindre();
        }

        void OnDestroy()
        {
            if (m_AtlasCouv) m_AtlasCouv.Release();
            if (m_AtlasProf) m_AtlasProf.Release();
        }

        static int Rang(Light l) => l.shadows != LightShadows.None ? 0 : 1;

        /// <summary>Couleur linéaire × intensité d'une lumière Unity (température de couleur comprise).</summary>
        public static Color Couleur(Light l)
        {
            var c = l.color.linear;
            if (l.useColorTemperature) c *= Mathf.CorrelatedColorTemperatureToRGB(l.colorTemperature);
            return c * l.intensity;
        }

        void LateUpdate()
        {
            foreach (var v in m_Vues) if (v != null) v.enabled = false;
            // projetants déclarés pour cette image
            m_RendusProjettent.Clear(); m_ModelesProjettent.Clear();
            m_AProjettent = false;
            foreach (var kv in s_Gaussiennes) { m_RendusProjettent.Add(kv.Key); Etendre(kv.Value); }
            foreach (var r in s_Maillages) if (r) { m_ModelesProjettent.Add(r); Etendre(r.bounds); }
            var scene = s_AScene ? s_Scene : m_Projettent;
            bool aScene = s_AScene || m_AProjettent;
            s_Gaussiennes.Clear(); s_Maillages.Clear(); s_AScene = false;

            // lumières de la scène : actives, au plus 8, celles qui ont des ombres d'abord
            m_Lights.Clear();
            foreach (var l in FindObjectsByType<Light>(FindObjectsSortMode.None))
                if (l.isActiveAndEnabled && l.intensity > 0 && (l.type == LightType.Directional || l.type == LightType.Point || l.type == LightType.Spot))
                    m_Lights.Add(l);
            m_Lights.Sort((x, y) => Rang(x) != Rang(y) ? Rang(x) - Rang(y) : y.intensity.CompareTo(x.intensity));

            // ambiante
            Color amb, sol = Color.black;
            bool hemi = false;
            switch (RenderSettings.ambientMode)
            {
                case AmbientMode.Trilight:
                    amb = RenderSettings.ambientSkyColor.linear; sol = RenderSettings.ambientGroundColor.linear; hemi = true; break;
                case AmbientMode.Skybox:
                    amb = RenderSettings.ambientSkyColor.linear * RenderSettings.ambientIntensity; break;
                default:
                    amb = RenderSettings.ambientLight.linear; break;
            }

            // lumière principale d'URP : le soleil de RenderSettings, sinon la directionnelle la plus forte
            Light principale = RenderSettings.sun && RenderSettings.sun.isActiveAndEnabled && RenderSettings.sun.type == LightType.Directional ? RenderSettings.sun : null;
            if (!principale) foreach (var l in m_Lights) if (l.type == LightType.Directional && (!principale || l.intensity > principale.intensity)) principale = l;
            m_Lum.Clear();
            int nVues = 0, quarts = 0;
            bool avecOmbres = ombres && m_AProjettent;
            foreach (var l in m_Lights)
            {
                if (m_Lum.Count >= Gaussian4DLighting.Max) break;
                var seg = l.GetComponent<MontageSegment>();
                float douceur = seg ? seg.douceur : l.shadows == LightShadows.Soft ? 0.3f : 0f;
                var genre = l.type == LightType.Directional ? Gaussian4DLighting.Genre.Soleil : l.type == LightType.Point ? Gaussian4DLighting.Genre.Ponctuelle : Gaussian4DLighting.Genre.Spot;
                var dir = l.transform.forward;
                var pos = l.transform.position;
                var lum = new Gaussian4DLighting.Lumiere
                {
                    genre = genre, position = pos, direction = dir, portee = genre == Gaussian4DLighting.Genre.Soleil ? 0 : l.range,
                    couleur = Couleur(l),
                    cosExterieur = Mathf.Cos(0.5f * l.spotAngle * Mathf.Deg2Rad), cosInterieur = Mathf.Cos(0.5f * Mathf.Min(l.innerSpotAngle, l.spotAngle) * Mathf.Deg2Rad),
                    ombre = -1, filtrage = 1 + 3 * douceur,
                };
                // ombres : soleil et spot = un quart (1024) ; ponctuelle = deux quarts (six vues de 512)
                int besoin = genre == Gaussian4DLighting.Genre.Ponctuelle ? 2 : 1;
                if (ombres && source == SourceOmbres.CartesURP && l.shadows != LightShadows.None && (l == principale || genre != Gaussian4DLighting.Genre.Soleil))
                    lum.ombreUrp = l == principale ? 1 : 2;
                else if (avecOmbres && l.shadows != LightShadows.None && quarts + besoin <= 4)
                {
                    lum.ombre = nVues;
                    if (genre == Gaussian4DLighting.Genre.Ponctuelle)
                        for (int f = 0; f < 6; f++)
                        {
                            int q = quarts + f / 4, j = f % 4;
                            var r = new Rect((q % 2) * 1024 + (j % 2) * 512, (q / 2) * 1024 + (j / 2) * 512, 512, 512);
                            VueOmbre(nVues++, r, pos, Faces[f], Hauts[f], true, 90, l.range, scene, aScene);
                        }
                    else
                    {
                        var r = new Rect((quarts % 2) * 1024, (quarts / 2) * 1024, 1024, 1024);
                        if (genre == Gaussian4DLighting.Genre.Spot) VueOmbre(nVues++, r, pos, dir, Vector3.up, true, Mathf.Min(170, l.spotAngle + 4), l.range, scene, aScene);
                        else VueOmbre(nVues++, r, pos, dir, Vector3.up, false, 0, 0, scene, aScene);
                    }
                    quarts += besoin;
                }
                m_Lum.Add(lum);
            }
            bool premiere = true;
            for (int v = 0; v < nVues; v++) if (m_Vues[v].enabled) { m_Vues[v].clear = premiere; premiere = false; }
#if GS_ENABLE_URP
            // cascades de la lumière principale (URP ne pose pas les sphères de partage avec une seule cascade)
            var urp = GraphicsSettings.currentRenderPipeline as UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset;
            Shader.SetGlobalInteger(kCascades, urp ? urp.shadowCascadeCount : 1);
            // résolution d'une tranche de carte d'ombre (taille minimale des disques d'ombre des gaussiennes)
            Shader.SetGlobalFloat(kResP, urp ? urp.mainLightShadowmapResolution / (urp.shadowCascadeCount > 1 ? 2f : 1f) : 2048);
            Shader.SetGlobalFloat(kResA, urp ? urp.additionalLightsShadowmapResolution / 4f : 512);
#endif
            Gaussian4DLighting.Regler(m_Lum, amb, hemi ? sol : (Color?)null);
            Gaussian4DLighting.ReglerOmbres(m_VuesVP, m_VuesRect, nVues, nVues > 0 ? m_AtlasProf : null, 1);
            if (journal && Application.isPlaying && Time.realtimeSinceStartup > m_Journal)
            {
                m_Journal = Time.realtimeSinceStartup + 5;
                Debug.Log($"ECLAIRAGE Unity : ambiante {amb.r:0.00}/{amb.g:0.00}/{amb.b:0.00}, {m_Lum.Count} lumière(s), vues d'ombre {nVues}, projettent {m_RendusProjettent.Count} rendus + {m_ModelesProjettent.Count} maillages");
            }
        }

        void Etendre(Bounds b) { if (m_AProjettent) m_Projettent.Encapsulate(b); else { m_Projettent = b; m_AProjettent = true; } }

        static readonly Vector3[] Faces = { Vector3.right, Vector3.left, Vector3.up, Vector3.down, Vector3.forward, Vector3.back };
        static readonly Vector3[] Hauts = { Vector3.up, Vector3.up, Vector3.forward, Vector3.forward, Vector3.up, Vector3.up };

        // vue d'ombre n (même calcul que MontagePlayer.VueOmbre) : rectangle de l'atlas, lumière en pos regardant dir
        // (perspective : angle, portée) ou soleil (orthographique cadrée sur les objets qui projettent)
        void VueOmbre(int n, Rect r, Vector3 pos, Vector3 dir, Vector3 haut, bool perspective, float angle, float portee, Bounds scene, bool aScene)
        {
            if (!m_AtlasProf)
            {
                m_AtlasCouv = new RenderTexture(kAtlas, kAtlas, 16, RenderTextureFormat.R8) { name = "AtlasOmbreCouverture" };
                m_AtlasProf = new RenderTexture(kAtlas, kAtlas, 0, RenderTextureFormat.RFloat) { name = "AtlasOmbreProfondeur", filterMode = FilterMode.Point };
                m_AtlasCouv.Create(); m_AtlasProf.Create();
            }
            if (!m_MatProfondeur) m_MatProfondeur = Resources.Load<Material>("OmbreProfondeur");
            if (!Gaussian4DSplatRenderer.shadowMaterial) Gaussian4DSplatRenderer.shadowMaterial = Resources.Load<Material>("OmbreGaussiennes");
            var v = m_Vues[n];
            if (v == null)
            {
                v = m_Vues[n] = new Gaussian4DSplatRenderer.OffscreenView { target = m_AtlasCouv, depthTarget = m_AtlasProf, shadowPass = true };
                v.filter = x => m_RendusProjettent.Contains(x);
                v.extra = cmd =>
                {
                    if (!m_MatProfondeur) return;
                    foreach (var x in m_ModelesProjettent)
                        if (x)
                        {
                            int sm = x is SkinnedMeshRenderer sk && sk.sharedMesh ? sk.sharedMesh.subMeshCount : x.TryGetComponent<MeshFilter>(out var mf) && mf.sharedMesh ? mf.sharedMesh.subMeshCount : 1;
                            for (int k = 0; k < sm; k++) cmd.DrawRenderer(x, m_MatProfondeur, k, 0);
                        }
                };
                int place = 0;
                for (int k = 0; k < n; k++) if (m_Vues[k] != null && Gaussian4DSplatRenderer.offscreenViews.Contains(m_Vues[k])) place = Gaussian4DSplatRenderer.offscreenViews.IndexOf(m_Vues[k]) + 1;
                Gaussian4DSplatRenderer.offscreenViews.Insert(place, v);
            }
            Matrix4x4 proj;
            float R = m_Projettent.extents.magnitude, Rs = aScene ? scene.extents.magnitude : R;
            Vector3 c = m_Projettent.center;
            if (perspective)
            {
                var vc = c - pos; float dc = vc.magnitude;
                bool dedans = dc <= R || Vector3.Angle(dir, vc) <= angle * 0.5f * 1.42f + Mathf.Asin(Mathf.Clamp01(R / Mathf.Max(dc, 1e-4f))) * Mathf.Rad2Deg;
                float far = portee > 0 ? portee : Mathf.Max(dc + Rs * 2, 1);
                proj = Matrix4x4.Perspective(angle, 1, Mathf.Max(0.01f, far * 0.0005f), far);
                v.view = Matrix4x4.TRS(pos, Quaternion.LookRotation(dir, haut), new Vector3(1, 1, -1)).inverse;
                v.enabled = dedans;
            }
            else
            {
                R = Mathf.Max(R, 0.05f);
                var p = c - dir * 2 * R;
                proj = Matrix4x4.Ortho(-R, R, -R, R, 0.01f, 2 * R + 2 * Mathf.Max(R, Rs));
                v.view = Matrix4x4.TRS(p, Quaternion.LookRotation(dir, Mathf.Abs(dir.y) > 0.99f ? Vector3.forward : Vector3.up), new Vector3(1, 1, -1)).inverse;
                v.enabled = true;
            }
            v.projection = proj;
            v.viewport = r;
            m_VuesVP[n] = GL.GetGPUProjectionMatrix(proj, true) * v.view;
            m_VuesRect[n] = v.enabled ? r : new Rect(0, 0, 0, 0);
        }
    }
}
