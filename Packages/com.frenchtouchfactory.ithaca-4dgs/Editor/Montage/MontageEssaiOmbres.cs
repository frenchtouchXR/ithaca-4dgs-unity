// SPDX-License-Identifier: MIT
// Essais des ombres croisées (12/12/2026, export Unity étape 3).
//   -executeMethod GaussianSplatting4D.Editor.MontageEssaiOmbres.Scenes
//     construit, à partir du montage importé « Anaïs au Hintze Hall » (sa vidéo 4DGS « XR version »), trois scènes
//     d'essai dans Assets/ITHACA/Essais/ : sol + personne 4D + cube, une directionnelle et un spot avec ombres :
//       ombres_avec.unity    personne éclairée, projette (op) et reçoit (or) ;
//       ombres_sans.unity    personne sans op ni or ;
//       ombres_deplace.unity comme « avec », lumières déplacées (directionnelle tournée de 90°, spot de l'autre côté).
//   -executeMethod GaussianSplatting4D.Editor.MontageEssaiOmbres.Play -scene … -captures 3 -sortie …
//     captures en Play (MontageCaptureEssai).
// Option -pipeline-export (tous les essais) : l'asset URP de l'export devient l'asset actif le temps de l'essai (ombres
// des lumières additionnelles) ; les réglages du projet sont à remettre ensuite (git checkout ProjectSettings).
using System;
using System.IO;
using System.Linq;
using GaussianSplatting4D.Runtime;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

namespace GaussianSplatting4D.Editor
{
    public static class MontageEssaiOmbres
    {
        const string Source = "Assets/ITHACA/Montages/anais_au_hintze_hall/anais_au_hintze_hall.unity";
        const string Dossier = "Assets/ITHACA/Essais";

        /// <summary>-pipeline-export : asset URP de l'export actif (essais).</summary>
        public static void PipelineSiDemande()
        {
            if (Array.IndexOf(Environment.GetCommandLineArgs(), "-pipeline-export") < 0) return;
            var a = MontageImporter.PipelineExport();
            GraphicsSettings.defaultRenderPipeline = a;
            for (int i = 0; i < QualitySettings.names.Length; i++) { QualitySettings.SetQualityLevel(i, false); QualitySettings.renderPipeline = a; }
            Debug.Log($"MONTAGE essai : asset URP actif {a.name}");
        }

        public static void Scenes()
        {
            try
            {
                PipelineSiDemande();
                Directory.CreateDirectory(Dossier);
                Construire("ombres_avec", true, false);
                Construire("ombres_sans", false, false);
                Construire("ombres_deplace", true, true);
                AssetDatabase.SaveAssets();
                EditorApplication.Exit(0);
            }
            catch (Exception e) { Debug.LogError("MONTAGE essai ombres : " + e); EditorApplication.Exit(1); }
        }

        static void Construire(string nom, bool opOr, bool deplace)
        {
            var scene = EditorSceneManager.OpenScene(Source);
            var tl = UnityEngine.Object.FindFirstObjectByType<MontageTimeline>();
            MontageSegment personne = null;
            foreach (var s in tl.GetComponentsInChildren<MontageSegment>(true))
            {
                if (s.genre == MontageSegment.Genre.Video4D && personne == null && s.name.Contains("XR version") && !s.name.Contains("Ultra")) { personne = s; continue; }
                UnityEngine.Object.DestroyImmediate(s.gameObject);
            }
            if (!personne) throw new Exception("vidéo « XR version » introuvable dans " + Source);
            tl.inPt = 0; tl.outPt = 10; tl.temps = 3; tl.piloterAmbiante = false;
            personne.a = 0; personne.b = 10; personne.srcA = 0;
            personne.fondus.Clear(); personne.enchainements.Clear();
            personne.eclaire = true; personne.projette = opOr; personne.recoit = opOr;
            personne.transform.position = Vector3.zero;
            personne.name = $"Personne (op {(opOr ? "oui" : "non")}, or {(opOr ? "oui" : "non")})";
            // sol et cube : URP Lit, projettent et reçoivent (ombres URP natives)
            var lit = Shader.Find("Universal Render Pipeline/Lit");
            Material Mat(string n, Color c)
            {
                var chemin = $"{Dossier}/{n}.mat";
                var m = AssetDatabase.LoadAssetAtPath<Material>(chemin);
                if (!m) { m = new Material(lit) { name = n }; m.SetColor("_BaseColor", c); m.SetFloat("_Smoothness", 0.2f); AssetDatabase.CreateAsset(m, chemin); }
                return m;
            }
            var sol = GameObject.CreatePrimitive(PrimitiveType.Plane);
            sol.name = "Sol"; sol.transform.localScale = new Vector3(0.8f, 1, 0.8f);
            sol.GetComponent<MeshRenderer>().sharedMaterial = Mat("Sol", new Color(0.75f, 0.75f, 0.72f));
            var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
            cube.name = "Cube"; cube.transform.localScale = Vector3.one * 0.35f;
            cube.GetComponent<MeshRenderer>().sharedMaterial = Mat("Cube", new Color(0.8f, 0.25f, 0.2f));
            foreach (var r in new[] { sol.GetComponent<MeshRenderer>(), cube.GetComponent<MeshRenderer>() }) { r.shadowCastingMode = ShadowCastingMode.On; r.receiveShadows = true; }
            // directionnelle venant de l'arrière gauche (ombres vers la caméra), cube entre elle et le buste de la personne
            var dirSoleil = deplace ? Quaternion.AngleAxis(90, Vector3.up) * new Vector3(-0.5f, 0.75f, -0.45f) : new Vector3(-0.5f, 0.75f, -0.45f);
            dirSoleil.Normalize();
            var soleil = new GameObject("Soleil").AddComponent<Light>();
            soleil.type = LightType.Directional; soleil.intensity = 1.0f; soleil.shadows = LightShadows.Soft; soleil.shadowStrength = 1;
            soleil.transform.rotation = Quaternion.LookRotation(-dirSoleil, Vector3.up);
            RenderSettings.sun = soleil;
            cube.transform.position = new Vector3(0, 1.0f, 0) + dirSoleil * 0.75f;
            var spot = new GameObject("Spot").AddComponent<Light>();
            spot.type = LightType.Spot; spot.intensity = 3; spot.range = 12; spot.spotAngle = 70; spot.innerSpotAngle = 50;
            spot.shadows = LightShadows.Soft; spot.shadowStrength = 1;
            spot.transform.position = deplace ? new Vector3(-1.8f, 2.5f, -1.2f) : new Vector3(1.8f, 2.5f, -1.2f);
            spot.transform.rotation = Quaternion.LookRotation(new Vector3(0, 0.7f, 0) - spot.transform.position, Vector3.up);
            RenderSettings.ambientMode = AmbientMode.Flat;
            MontageTimeline.AppliquerAmbiante(new Color(0.12f, 0.12f, 0.13f), null);
            var cam = Camera.main;
            cam.transform.position = new Vector3(0.4f, 1.6f, 3.6f);
            cam.transform.rotation = Quaternion.LookRotation(new Vector3(0, 0.7f, 0) - cam.transform.position, Vector3.up);
            cam.backgroundColor = new Color(0.05f, 0.05f, 0.06f);
            EditorSceneManager.SaveScene(scene, $"{Dossier}/{nom}.unity");
            Debug.Log($"MONTAGE essai ombres : {Dossier}/{nom}.unity");
        }

        public static void Play()
        {
            PipelineSiDemande();
            var args = Environment.GetCommandLineArgs();
            string Arg(string n, string d = null) { int i = Array.IndexOf(args, n); return i >= 0 && i + 1 < args.Length ? args[i + 1] : d; }
            MontageCaptureEssai.Lancer(Arg("-scene"), Arg("-captures", "3"), Path.GetFullPath(Arg("-sortie", "TestOutput")));
        }
    }
}
