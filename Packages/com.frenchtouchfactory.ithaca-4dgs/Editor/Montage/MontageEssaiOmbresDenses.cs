// SPDX-License-Identifier: MIT
// Essai de la densité de l'ombre des gaussiennes (20/12/2026, branche ombres-denses), en batch sans -nographics, en
// mode édition, sur la scène d'essai Assets/ITHACA/Essais/ombres_avec.unity (MontageEssaiOmbres.Scenes : sol + Anaïs 4D
// + cube, directionnelle + spot) :
//   -executeMethod GaussianSplatting4D.Editor.MontageEssaiOmbresDenses.Lancer -sortie TestOutput/ombres_denses/<avant|apres>
//   [-pipeline-export] [-instant 3]
// Quatre captures au même instant et au même cadrage : directionnelle + spot (ombre_dirspot_avec / _sans) et spot seul
// (ombre_spot_avec / _sans) ; « avec » : la personne projette son ombre (op), « sans » : elle ne projette pas. La
// personne est éclairée et ne reçoit pas d'ombre dans les quatre : la différence avec / sans est exactement son ombre
// (mesure des trous : comparaison des images avec / sans).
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
    public static class MontageEssaiOmbresDenses
    {
        const string Cle = "ITHACA_MONTAGE_OMBRES_DENSES";
        const string Scene = "Assets/ITHACA/Essais/ombres_avec.unity";
        static readonly (string mode, bool projette)[] Variantes = { ("dirspot", true), ("dirspot", false), ("spot", true), ("spot", false) };

        static MontageEssaiOmbresDenses() { if (!string.IsNullOrEmpty(SessionState.GetString(Cle, ""))) EditorApplication.update += Etape; }

        public static void Lancer()
        {
            var args = Environment.GetCommandLineArgs();
            string Arg(string n, string d = null) { int i = Array.IndexOf(args, n); return i >= 0 && i + 1 < args.Length ? args[i + 1] : d; }
            var sortie = Path.GetFullPath(Arg("-sortie", "TestOutput/ombres_denses"));
            Directory.CreateDirectory(sortie);
            MontageEssaiOmbres.PipelineSiDemande();
            EditorSceneManager.OpenScene(Scene);
            SessionState.SetString(Cle, string.Join("|", sortie, "0", Arg("-instant", "3"), EditorApplication.timeSinceStartup.ToString(CultureInfo.InvariantCulture)));
            EditorApplication.update -= Etape;
            EditorApplication.update += Etape;
        }

        static int s_Stables, s_Pose = -1;
        static double s_Stable, s_Debut;

        static void Etape()
        {
            try { EtapeSure(); }
            catch (Exception x) { Debug.LogError("OMBRES DENSES : échec : " + x); Fin(1); }
        }

        static void EtapeSure()
        {
            var e = SessionState.GetString(Cle, "").Split('|');
            if (e.Length < 4) { EditorApplication.update -= Etape; return; }
            int index = int.Parse(e[1]);
            float t = float.Parse(e[2], CultureInfo.InvariantCulture);
            var tl = UnityEngine.Object.FindFirstObjectByType<MontageTimeline>();
            if (!tl) return;
            var personne = tl.segments.FirstOrDefault(s => s && s.genre == MontageSegment.Genre.Video4D);
            if (!personne) throw new Exception("pas de vidéo dans la scène");
            var (mode, projette) = Variantes[index];
            personne.eclaire = true; personne.recoit = false; personne.projette = projette;
            var soleil = GameObject.Find("Soleil")?.GetComponent<Light>();
            if (soleil) soleil.enabled = mode == "dirspot";
            tl.apercuEdition = true; tl.lectureEdition = false; tl.pilotageExterne = true;
            tl.regardEdition = MontageTimeline.CibleRegard.CameraDuMontage;
            tl.temps = t;
            EditorApplication.QueuePlayerLoopUpdate();
            if (s_Pose != index) { s_Pose = index; s_Stables = 0; s_Debut = EditorApplication.timeSinceStartup; }
            bool stable = tl.ImageStable();
            if (stable) { if (s_Stables++ == 0) s_Stable = EditorApplication.timeSinceStartup; } else s_Stables = 0;
            bool trop = EditorApplication.timeSinceStartup - s_Debut > 300;
            if (!(stable && s_Stables >= 30 && EditorApplication.timeSinceStartup - s_Stable > 1.5) && !trop) return;
            if (trop) Debug.LogWarning("OMBRES DENSES : capture sans attendre la fin du chargement");
            MontageCaptureEssai.Capturer(tl, $"ombre_{mode}_{(projette ? "avec" : "sans")}", e[0], t, "");
            index++;
            if (index >= Variantes.Length) { Fin(0); return; }
            e[1] = index.ToString();
            SessionState.SetString(Cle, string.Join("|", e));
        }

        static void Fin(int code)
        {
            SessionState.EraseString(Cle);
            EditorApplication.update -= Etape;
            Debug.Log($"OMBRES DENSES : fin ({code})");
            EditorApplication.Exit(code);
        }
    }
}
