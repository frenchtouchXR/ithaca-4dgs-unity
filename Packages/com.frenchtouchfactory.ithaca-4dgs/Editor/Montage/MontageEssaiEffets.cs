// SPDX-License-Identifier: MIT
// Essai des effets visuels (12/12/2026, export Unity étape 5) : sur la scène d'essai Assets/ITHACA/Essais/ombres_sans.unity
// (personne 4D sur un sol, cube masqué, personne non éclairée), chaque effet du site est posé tour à tour sur la personne
// et capturé au début, au milieu et à la fin de sa fenêtre (<sortie>/effet_<nom>_<début|milieu|fin>[_play].png).
//   -executeMethod GaussianSplatting4D.Editor.MontageEssaiEffets.Lancer -sortie TestOutput/effets [-play] [-effets a,b]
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
    public static class MontageEssaiEffets
    {
        const string Cle = "ITHACA_MONTAGE_EFFETS";
        public const string Scene = "Assets/ITHACA/Essais/ombres_sans.unity";
        // type, sens (bord) ou plage [1, 3] s
        static readonly (string type, string sens)[] Liste =
        {
            ("dissolution", "sortie"), ("teleportation", "entree"), ("evaporation", null), ("flammes", null), ("halo", null),
            ("hologramme", null), ("etincelles", null), ("glitch", null), ("neon", null), ("projection", null),
        };
        static readonly string[] Moments = { "debut", "milieu", "fin" };

        static MontageEssaiEffets() { if (!string.IsNullOrEmpty(SessionState.GetString(Cle, ""))) EditorApplication.update += Etape; }

        public static void Lancer()
        {
            var args = Environment.GetCommandLineArgs();
            string Arg(string n, string d = null) { int i = Array.IndexOf(args, n); return i >= 0 && i + 1 < args.Length ? args[i + 1] : d; }
            var sortie = Path.GetFullPath(Arg("-sortie", "TestOutput/effets"));
            Directory.CreateDirectory(sortie);
            bool play = Array.IndexOf(args, "-play") >= 0;
            var choix = Arg("-effets", string.Join(",", Liste.Select(x => x.type)));
            EditorSceneManager.OpenScene(Scene);
            SessionState.SetString(Cle, string.Join("|", sortie, play ? "1" : "0", choix, "0", EditorApplication.timeSinceStartup.ToString(CultureInfo.InvariantCulture)));
            EditorApplication.update -= Etape;
            EditorApplication.update += Etape;
            if (play) EditorApplication.isPlaying = true;
        }

        static int s_Stables = 0, s_Pose = -1;
        static double s_Stable;

        static void Etape()
        {
            var e = SessionState.GetString(Cle, "").Split('|');
            if (e.Length < 5) { EditorApplication.update -= Etape; return; }
            bool play = e[1] == "1";
            if (play != Application.isPlaying) return;
            var types = e[2].Split(',');
            int index = int.Parse(e[3]);
            var tl = UnityEngine.Object.FindFirstObjectByType<MontageTimeline>();
            if (!tl) return;
            var personne = tl.segments.FirstOrDefault(s => s && s.genre == MontageSegment.Genre.Video4D);
            if (!personne) { Debug.LogError("EFFETS : pas de vidéo dans la scène"); Fin(1); return; }
            var cube = GameObject.Find("Cube"); if (cube) cube.SetActive(false);
            personne.eclaire = false; personne.projette = false; personne.recoit = false;
            var (type, sens) = Liste.First(x => x.type == types[index / 3]);
            var ef = new MontageEffet { type = type, sens = sens };
            if (sens != null) ef.d = 2; else { ef.a = 1; ef.b = 3; }
            personne.effets.Clear(); personne.effets.Add(ef);
            var (a, b) = MontageEffets.Fenetre(personne, ef);
            float t = a + (b - a) * (0.1f + 0.4f * (index % 3));
            if (Application.isPlaying) tl.pilotageExterne = true; else { tl.apercuEdition = true; tl.lectureEdition = false; }
            tl.regardEdition = MontageTimeline.CibleRegard.CameraDuMontage;
            tl.temps = t;
            EditorApplication.QueuePlayerLoopUpdate();
            if (s_Pose != index) { s_Pose = index; s_Stables = 0; }
            bool stable = tl.ImageStable();
            if (stable) { if (s_Stables++ == 0) s_Stable = EditorApplication.timeSinceStartup; } else s_Stables = 0;
            if (!(stable && s_Stables >= 20 && EditorApplication.timeSinceStartup - s_Stable > 1.0)) return;
            MontageCaptureEssai.Capturer(tl, $"effet_{type}", e[0], t, $"_{Moments[index % 3]}{(play ? "_play" : "")}");
            index++;
            if (index >= types.Length * 3) { Fin(0); return; }
            e[3] = index.ToString();
            SessionState.SetString(Cle, string.Join("|", e));
        }

        static void Fin(int code)
        {
            SessionState.EraseString(Cle);
            EditorApplication.update -= Etape;
            Debug.Log($"EFFETS : fin ({code})");
            EditorApplication.Exit(code);
        }
    }
}
