// SPDX-License-Identifier: MIT
// Copyright (c) 2026 French Touch Factory / ITHACA
//
// Essai de la liste de suppressions par le lecteur de séquences (13/12/2026), comme une application qui ouvre un
// partage : Gaussian4DSequencePlayer.Open(<description JSON>) en Play (aussi en -batchmode sans -nographics). La
// description est celle d'un partage (séquences, « suppressions » : lien ou chemin), ou une description réduite au
// fichier .4dgs (« fichier »), comme la copie hors ligne de l'application Quest.
//   Unity -batchmode -projectPath <projet> -executeMethod GaussianSplatting4D.Editor.SuppressionsEssaiLecture.Lancer
//         -json <description.json> -instants 2,20 -sortie <dossier> [-prefixe avec]
// À chaque instant (secondes) : lecture posée, attente de l'image prête, capture 1280 × 720 de face
// (<sortie>/<prefixe>_t<instant>.png) ; journal « SUPPRESSIONS lecture » : séquence affichée, gaussiennes retirées par
// la liste, gaussiennes dessinées. Résumé dans <sortie>/<prefixe>.json.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using GaussianSplatting4D.Runtime;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace GaussianSplatting4D.Editor
{
    [InitializeOnLoad]
    public static class SuppressionsEssaiLecture
    {
        const string Cle = "ITHACA_SUPPR_LECTURE", CleDebut = "ITHACA_SUPPR_LECTURE_DEBUT";
        const double kMaxParImage = 300, kMaxEntree = 120;

        static Gaussian4DSequencePlayer s_Lecteur;
        static Camera s_Camera;
        static int s_Index = -1, s_Stables;
        static double s_Pose;
        static readonly StringBuilder s_Resume = new StringBuilder();

        static SuppressionsEssaiLecture()
        {
            if (!string.IsNullOrEmpty(SessionState.GetString(Cle, ""))) EditorApplication.update += Etape;
        }

        public static void Lancer()
        {
            var args = Environment.GetCommandLineArgs();
            string Arg(string n) { int i = Array.IndexOf(args, n); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
            string json = Arg("-json"), sortie = Arg("-sortie"), instants = Arg("-instants") ?? "1", prefixe = Arg("-prefixe") ?? "lecture";
            Directory.CreateDirectory(sortie);
            SessionState.SetString(Cle, string.Join("|", json, instants, sortie, prefixe));
            SessionState.SetString(CleDebut, EditorApplication.timeSinceStartup.ToString(CultureInfo.InvariantCulture));
            EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Single);
            EditorApplication.update -= Etape;
            EditorApplication.update += Etape;
            EditorApplication.isPlaying = true;
        }

        static void Fin(int code, string sortie, string prefixe)
        {
            SessionState.EraseString(Cle);
            EditorApplication.update -= Etape;
            if (sortie != null) File.WriteAllText(Path.Combine(sortie, prefixe + ".json"), "[" + s_Resume + "]");
            Debug.Log($"SUPPRESSIONS lecture : fin ({code})");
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
                if (maintenant - debut > kMaxEntree) { Debug.LogError("SUPPRESSIONS lecture : Play n'a pas démarré"); Fin(1, p[2], p[3]); }
                return;
            }
            if (!s_Lecteur)
            {
                var racine = new GameObject("Essai");
                var modele = MontageImporter.ModeleGaussiennes(racine.transform);
                var go = new GameObject("Lecteur");
                go.transform.rotation = Quaternion.AngleAxis(180, Vector3.right);   // repère des rendus (y vers le bas), comme l'importeur
                s_Lecteur = go.AddComponent<Gaussian4DSequencePlayer>();
                s_Lecteur.template = modele;
                s_Lecteur.loop = false;
                s_Lecteur.keepDownloads = true;
                s_Lecteur.Open(File.ReadAllText(p[0]));
                s_Lecteur.Pause();
                s_Camera = Camera.main;
                s_Index = 0; Poser(instants[0]);
                return;
            }
            if (s_Lecteur.state == Gaussian4DSequencePlayer.State.Error) { Debug.LogError("SUPPRESSIONS lecture : " + s_Lecteur.status); Fin(1, p[2], p[3]); return; }
            if (s_Lecteur.rendu == null || s_Lecteur.rendu.sequences == null) return;     // .4dgs : index pas encore lu
            if (s_Pose < 0) { s_Lecteur.Seek(instants[s_Index]); s_Pose = maintenant; }
            float fps = Mathf.Max(s_Lecteur.rendu.fps, 1);
            var dessines = s_Lecteur.GetComponentsInChildren<Gaussian4DSplatRenderer>(false).Where(r => r.enabled && r.asset && !r.suspended).ToList();
            bool pret = s_Lecteur.state == Gaussian4DSequencePlayer.State.Playing && dessines.Count > 0
                        && Mathf.Abs(s_Lecteur.currentFrame - Mathf.Min(instants[s_Index], s_Lecteur.rendu.total / fps - 1e-4f) * fps) <= 1.5f;
            s_Stables = pret ? s_Stables + 1 : 0;
            bool trop = maintenant - s_Pose > kMaxParImage;
            if (s_Stables < 60 && !trop) return;
            if (trop) Debug.LogWarning($"SUPPRESSIONS lecture : t = {instants[s_Index]} s capturé sans attendre ({s_Lecteur.state}, « {s_Lecteur.status} »)");
            Capturer(dessines, p[2], p[3], instants[s_Index]);
            if (++s_Index >= instants.Length) { Fin(0, p[2], p[3]); return; }
            Poser(instants[s_Index]);
        }

        static void Poser(float t) { s_Pose = -1; s_Stables = 0; }

        static void Capturer(List<Gaussian4DSplatRenderer> dessines, string sortie, string prefixe, float t)
        {
            // cadrage de la caméra : boîte du cadrage du rendu (découpe « intérieur ») si elle existe, sinon boîte des
            // gaussiennes dessinées ; vue de face (−z du lecteur), toute la boîte dans l'image
            var b = new Bounds();
            bool premier = true;
            void Coin(Vector3 w) { if (premier) { b = new Bounds(w, Vector3.zero); premier = false; } else b.Encapsulate(w); }
            var boite = s_Lecteur.GetComponentInChildren<GaussianCutout>();
            if (boite && !boite.m_Invert)
                for (int k = 0; k < 8; k++) Coin(boite.transform.TransformPoint(new Vector3((k & 1) * 2 - 1, ((k >> 1) & 1) * 2 - 1, ((k >> 2) & 1) * 2 - 1)));
            else
            {
                // sans cadrage : modèle centré sur le lecteur, pieds au sol ; boîte robuste (modelRadius), pas celle de toutes
                // les gaussiennes (scènes 3DGS : quelques gaussiennes très loin)
                float m = Mathf.Max(s_Lecteur.modelRadius, 0.2f);
                var o = s_Lecteur.transform.position;
                Coin(o + new Vector3(-m, 0, -m)); Coin(o + new Vector3(m, 1.2f * m, m));
            }
            float rayon = Mathf.Max(b.extents.magnitude, 0.2f);
            float dist = rayon / Mathf.Tan(s_Camera.fieldOfView * 0.5f * Mathf.Deg2Rad) * 1.05f;
            s_Camera.transform.position = b.center + new Vector3(0, 0.25f, -1f).normalized * dist;
            s_Camera.transform.LookAt(b.center);
            s_Camera.nearClipPlane = 0.02f; s_Camera.farClipPlane = Mathf.Max(100f, 4 * dist);
            s_Camera.clearFlags = CameraClearFlags.SolidColor; s_Camera.backgroundColor = Color.black;
            const int W = 1280, H = 720;
            var rt = new RenderTexture(W, H, 24, RenderTextureFormat.ARGB32) { name = "CaptureSuppressions" };
            s_Camera.targetTexture = rt;
            s_Camera.Render();
            s_Camera.Render();
            s_Camera.targetTexture = null;
            var actif = RenderTexture.active;
            RenderTexture.active = rt;
            var tex = new Texture2D(W, H, TextureFormat.RGB24, false);
            tex.ReadPixels(new Rect(0, 0, W, H), 0, 0);
            tex.Apply();
            RenderTexture.active = actif;
            rt.Release();
            int allumes = tex.GetPixels32().Count(x => x.r + x.g + x.b > 24);
            var fichier = Path.Combine(sortie, $"{prefixe}_t{t.ToString("0.##", CultureInfo.InvariantCulture)}.png");
            File.WriteAllBytes(fichier, tex.EncodeToPNG());
            UnityEngine.Object.DestroyImmediate(tex);
            int seq = Array.FindLastIndex(s_Lecteur.rendu.sequences, q => q.premiere <= s_Lecteur.currentFrame);
            int splats = dessines.Sum(r => r.asset.splatCount);
            var st = s_Lecteur.stats;
            Debug.Log($"SUPPRESSIONS lecture t = {t} s : séquence {seq + 1}, {splats} gaussiennes dessinées, {st.removedGaussians} retirées (dernière préparée), "
                      + $"{allumes * 100f / (W * H):0.0} % de pixels non noirs → {fichier}");
            if (s_Resume.Length > 0) s_Resume.Append(',');
            s_Resume.Append($"{{\"t\":{t.ToString(CultureInfo.InvariantCulture)},\"sequence\":{seq + 1},\"dessinees\":{splats},\"modeles\":{dessines.Count},"
                            + $"\"pixels_allumes\":{allumes},\"image\":\"{Path.GetFileName(fichier)}\"}}");
        }
    }
}
