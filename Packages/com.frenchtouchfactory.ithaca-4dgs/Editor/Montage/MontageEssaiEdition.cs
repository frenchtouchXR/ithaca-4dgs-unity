// SPDX-License-Identifier: MIT
// Essai de l'aperçu en mode édition (12/12/2026, export étape 2), en batch (sans -nographics) :
//   Unity -batchmode -projectPath … -executeMethod GaussianSplatting4D.Editor.MontageEssaiEdition.Lancer
//     -scene Assets/ITHACA/Montages/<nom>/<nom>.unity -captures 10,45 -sortie TestOutput/edition [-cycle]
// 1. captures PNG SANS Play (horloge du montage au temps voulu, vidéos visibles chargées par l'aperçu, caméra du
//    montage, suffixe _edition) ;
// 2. avec -cycle : Édition → Play → Édition ; à chaque étape, décompte des rendus de gaussiennes (temporaires de l'aperçu
//    et de la lecture) ; à la fin, aperçu arrêté : plus aucun objet temporaire ni asset de gaussiennes.
// État dans SessionState (rechargement du domaine à l'entrée en Play).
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
    public static class MontageEssaiEdition
    {
        const string Cle = "ITHACA_MONTAGE_EDITION";
        const double kMaxParImage = 240;

        static MontageEssaiEdition()
        {
            if (!string.IsNullOrEmpty(SessionState.GetString(Cle, ""))) EditorApplication.update += Etape;
        }

        // état : scène | instants | sortie | cycle | phase | index | début de la phase
        static string[] Etat() => SessionState.GetString(Cle, "").Split('|');
        static void Ecrire(string[] e) => SessionState.SetString(Cle, string.Join("|", e));
        static double Maintenant => EditorApplication.timeSinceStartup;
        static string Inv(double x) => x.ToString(CultureInfo.InvariantCulture);

        public static void Lancer()
        {
            var args = Environment.GetCommandLineArgs();
            string Arg(string nom, string defaut = null) { int i = Array.IndexOf(args, nom); return i >= 0 && i + 1 < args.Length ? args[i + 1] : defaut; }
            MontageEssaiOmbres.PipelineSiDemande();
            var sortie = Path.GetFullPath(Arg("-sortie", "TestOutput/edition"));
            Directory.CreateDirectory(sortie);
            var scene = Arg("-scene");
            EditorSceneManager.OpenScene(scene);
            Ecrire(new[] { scene, Arg("-captures", "10"), sortie, Array.IndexOf(args, "-cycle") >= 0 ? "1" : "0", "capture", "0", Inv(Maintenant) });
            Debug.Log($"MONTAGE édition : {scene}, instants {Arg("-captures", "10")}, {Compte()}");
            EditorApplication.update -= Etape;
            EditorApplication.update += Etape;
        }

        static int s_Stables;
        static double s_Stable;

        static void Fin(int code)
        {
            SessionState.EraseString(Cle);
            EditorApplication.update -= Etape;
            Debug.Log($"MONTAGE édition : fin ({code})");
            EditorApplication.Exit(code);
        }

        static void Etape()
        {
            var e = Etat();
            if (e.Length < 7) { EditorApplication.update -= Etape; return; }
            var instants = e[1].Split(',').Select(x => float.Parse(x, CultureInfo.InvariantCulture)).ToArray();
            int index = int.Parse(e[5]);
            double debut = double.Parse(e[6], CultureInfo.InvariantCulture);
            var tl = UnityEngine.Object.FindFirstObjectByType<MontageTimeline>();
            switch (e[4])
            {
                case "capture":
                {
                    if (Application.isPlaying || !tl) return;
                    tl.apercuEdition = true;
                    if (Array.IndexOf(Environment.GetCommandLineArgs(), "-sans-projette") >= 0) foreach (var sg in tl.segments) sg.projette = false;
                    { int id = Array.IndexOf(Environment.GetCommandLineArgs(), "-ombre-debug"); Shader.SetGlobalInteger("_GOmbreDebug", id >= 0 ? int.Parse(Environment.GetCommandLineArgs()[id + 1]) : 0); }
                    if (Array.IndexOf(Environment.GetCommandLineArgs(), "-source-atlas") >= 0 && tl.GetComponent<Gaussian4DUnityLights>())
                        tl.GetComponent<Gaussian4DUnityLights>().source = Gaussian4DUnityLights.SourceOmbres.AtlasITHACA;
                    tl.regardEdition = MontageTimeline.CibleRegard.CameraDuMontage;
                    tl.lectureEdition = false;
                    tl.temps = instants[index];
                    EditorApplication.QueuePlayerLoopUpdate();
                    bool stable = tl.ImageStable();
                    if (stable) { if (s_Stables++ == 0) s_Stable = Maintenant; } else s_Stables = 0;
                    bool trop = Maintenant - debut > kMaxParImage;
                    if (!(stable && s_Stables >= 30 && Maintenant - s_Stable > 1.5) && !trop) return;
                    if (trop) Debug.LogWarning($"MONTAGE édition : t = {instants[index]} s capturé sans attendre la fin du chargement");
                    MontageCaptureEssai.Capturer(tl, e[0], e[2], instants[index], "_edition");
                    Debug.Log($"MONTAGE édition après capture t = {instants[index]} s : {Compte()}");
                    s_Stables = 0;
                    if (++index < instants.Length) { e[5] = index.ToString(); e[6] = Inv(Maintenant); Ecrire(e); return; }
                    if (e[3] != "1") { Fin(0); return; }
                    e[4] = "play"; e[6] = Inv(Maintenant); Ecrire(e);
                    Debug.Log("MONTAGE édition → Play");
                    EditorApplication.isPlaying = true;
                    return;
                }
                case "play":
                {
                    if (!Application.isPlaying) return;
                    if (Maintenant - debut < 12) return;     // lecture quelques secondes (vidéos chargées)
                    Debug.Log($"MONTAGE en Play : {Compte()}");
                    e[4] = "retour"; e[6] = Inv(Maintenant); Ecrire(e);
                    EditorApplication.isPlaying = false;
                    return;
                }
                case "retour":
                {
                    if (Application.isPlaying) return;
                    EditorApplication.QueuePlayerLoopUpdate();
                    if (Maintenant - debut < 15) return;     // aperçu rechargé
                    Debug.Log($"MONTAGE retour en édition (aperçu) : {Compte()}");
                    if (tl) tl.Arreter();
                    if (tl) tl.apercuEdition = false;
                    Debug.Log($"MONTAGE aperçu arrêté : {Compte()}");
                    Fin(0);
                    return;
                }
            }
        }

        // rendus de gaussiennes chargés (temporaires : HideAndDontSave), objets temporaires, assets de gaussiennes en mémoire
        public static string Compte()
        {
            var rendus = Resources.FindObjectsOfTypeAll<Gaussian4DSplatRenderer>().Where(r => !EditorUtility.IsPersistent(r)).ToArray();
            int temporaires = rendus.Count(r => (r.gameObject.hideFlags & HideFlags.DontSave) != 0);
            int charges = rendus.Count(r => r.m_Asset != null);
            int fantomes = Resources.FindObjectsOfTypeAll<GameObject>().Count(g => !EditorUtility.IsPersistent(g) && (g.hideFlags & HideFlags.DontSave) != 0 && (g.name == "Scene" || g.name == "Cadrage" || g.name.StartsWith("Sequence")));
            int assets = Resources.FindObjectsOfTypeAll<GaussianSplatAsset>().Count(a => !EditorUtility.IsPersistent(a));
            int ombres = Resources.FindObjectsOfTypeAll<MeshRenderer>().Count(r => r.name == "OmbreGaussiennesURP" && r.enabled);
            foreach (var r in rendus) if (r.m_Asset != null) Debug.Log($"MONTAGE ombre URP {r.name} : {r.etatOmbreUrp}");
            return $"ombres URP de gaussiennes actives {ombres}, rendus de gaussiennes {rendus.Length} (temporaires {temporaires}, avec données {charges}), objets temporaires du lecteur {fantomes}, assets de gaussiennes en mémoire {assets}";
        }
    }
}
