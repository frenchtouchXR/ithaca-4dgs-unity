// SPDX-License-Identifier: MIT
// Essai de l'import des montages (12/12/2026) : la scène importée est lue dans l'éditeur (Play, aussi en -batchmode sans
// -nographics) ; à chaque instant demandé, l'horloge du montage est imposée (MontageTimeline.pilotageExterne), on attend
// que les vidéos visibles soient prêtes et calées, puis la caméra du montage est rendue dans une RenderTexture
// (Camera.Render, URP) et enregistrée en PNG (<sortie>/<scène>_t<instant>.png).
// L'état survit au rechargement du domaine à l'entrée en Play (SessionState, [InitializeOnLoad]).
// Option -eclairage (essai de Gaussian4DUnityLights) : toutes les gaussiennes « éclairées », qui projettent et reçoivent ;
// au dernier instant, une seconde image avec les lumières Unity à 15 % de leur intensité (suffixe _faible).
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using GaussianSplatting4D.Runtime;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace GaussianSplatting4D.Editor
{
    [InitializeOnLoad]
    public static class MontageCaptureEssai
    {
        const string Cle = "ITHACA_MONTAGE_CAPTURE", CleDebut = "ITHACA_MONTAGE_CAPTURE_DEBUT";
        const double kMaxParImage = 240, kMaxEntree = 120;

        static int s_Index = -1;
        static double s_Pose, s_Stable;
        static int s_ImagesStables;
        static bool s_Faible;

        static MontageCaptureEssai()
        {
            if (!string.IsNullOrEmpty(SessionState.GetString(Cle, ""))) EditorApplication.update += Etape;
        }

        public static void Lancer(string scene, string instants, string sortie)
        {
            Directory.CreateDirectory(sortie);
            SessionState.SetString(Cle, string.Join("|", scene, instants, sortie));
            SessionState.SetString(CleDebut, EditorApplication.timeSinceStartup.ToString(CultureInfo.InvariantCulture));
            EditorSceneManager.OpenScene(scene);
            EditorApplication.update -= Etape;
            EditorApplication.update += Etape;
            EditorApplication.isPlaying = true;
            Debug.Log($"MONTAGE capture : lecture de {scene}, instants {instants}");
        }

        static void Fin(int code)
        {
            SessionState.EraseString(Cle);
            EditorApplication.update -= Etape;
            Debug.Log($"MONTAGE capture : fin ({code})");
            EditorApplication.Exit(code);
        }

        static void Etape()
        {
            var etat = SessionState.GetString(Cle, "");
            if (string.IsNullOrEmpty(etat)) { EditorApplication.update -= Etape; return; }
            var p = etat.Split('|');
            var instants = p[1].Split(',').Select(x => float.Parse(x, CultureInfo.InvariantCulture)).ToArray();
            double maintenant = EditorApplication.timeSinceStartup;
            if (!EditorApplication.isPlaying)
            {
                double.TryParse(SessionState.GetString(CleDebut, "0"), NumberStyles.Float, CultureInfo.InvariantCulture, out var debut);
                if (maintenant - debut > kMaxEntree) { Debug.LogError("MONTAGE capture : la lecture n'a pas démarré"); Fin(1); }
                return;
            }
            var tl = UnityEngine.Object.FindFirstObjectByType<MontageTimeline>();
            if (!tl) return;
            bool eclairage = Array.IndexOf(Environment.GetCommandLineArgs(), "-eclairage") >= 0;
            if (eclairage)
            {
                foreach (var s in tl.segments) if (s.Gaussiennes) { s.eclaire = true; s.projette = true; s.recoit = true; }
                var lum = tl.GetComponent<Gaussian4DUnityLights>(); if (lum) lum.journal = true;
            }
            if (s_Index < 0) { s_Index = 0; Poser(tl, instants[0]); }
            tl.pilotageExterne = true;
            tl.temps = instants[s_Index];
            bool stable = tl.ImageStable();
            if (stable) { if (s_ImagesStables++ == 0) s_Stable = maintenant; } else s_ImagesStables = 0;
            bool pret = stable && s_ImagesStables >= 30 && maintenant - s_Stable > 1.5;
            bool trop = maintenant - s_Pose > kMaxParImage;
            if (!pret && !trop) return;
            if (trop) Debug.LogWarning($"MONTAGE capture : t = {instants[s_Index]} s capturé sans attendre la fin du chargement ({Etat(tl)})");
            Capturer(tl, p[0], p[2], instants[s_Index], s_Faible ? "_faible" : "");
            if (s_Index == instants.Length - 1 && eclairage && !s_Faible)
            {
                // lumières Unity baissées : les gaussiennes éclairées doivent suivre
                s_Faible = true;
                foreach (var s in tl.segments) if (s.genre == MontageSegment.Genre.Lumiere) s.intensite *= 0.15f;
                Poser(tl, instants[s_Index]);
                return;
            }
            if (++s_Index >= instants.Length) { Fin(0); return; }
            Poser(tl, instants[s_Index]);
        }

        static void Poser(MontageTimeline tl, float t)
        {
            s_Pose = EditorApplication.timeSinceStartup;
            s_ImagesStables = 0;
            tl.pilotageExterne = true;
            tl.temps = t;
        }

        static string Etat(MontageTimeline tl) => string.Join(", ", tl.segments.Where(s => s.Gaussiennes).Select(s =>
            $"{s.name} : {(s.lecteur ? $"{s.lecteur.state} image {s.lecteur.currentFrame:0} « {s.lecteur.status} »" : "sans lecteur")}, prêt {s.pret}, erreur {s.erreur}"));

        internal static void Capturer(MontageTimeline tl, string scene, string sortie, float t, string suffixe)
        {
            var cam = Camera.main;
            if (!cam) { Debug.LogError("MONTAGE capture : pas de caméra"); return; }
            const int W = 1280, H = 720;
            var rt = new RenderTexture(W, H, 24, RenderTextureFormat.ARGB32) { name = "CaptureMontage" };
            var prec = cam.targetTexture;
            cam.targetTexture = rt;
            // deux rendus : le premier calcule les gaussiennes (dont leurs ombres URP, lues au rendu suivant)
            cam.Render();
            cam.Render();
            cam.targetTexture = prec;
            var actif = RenderTexture.active;
            RenderTexture.active = rt;
            var tex = new Texture2D(W, H, TextureFormat.RGB24, false);
            tex.ReadPixels(new Rect(0, 0, W, H), 0, 0);
            tex.Apply();
            RenderTexture.active = actif;
            rt.Release();
            int allumes = tex.GetPixels32().Count(c => c.r + c.g + c.b > 24);
            var fichier = Path.Combine(sortie, $"{Path.GetFileNameWithoutExtension(scene)}_t{t.ToString("0.##", CultureInfo.InvariantCulture)}{suffixe}.png");
            File.WriteAllBytes(fichier, tex.EncodeToPNG());
            UnityEngine.Object.DestroyImmediate(tex);
            int visibles = tl.segments.Count(s => s.Visible(t));
            Debug.Log($"MONTAGE capture t = {t} s : {fichier} ({allumes * 100f / (W * H):0.0} % de pixels non noirs, {visibles} segments visibles ; {Etat(tl)})");
        }
    }
}
