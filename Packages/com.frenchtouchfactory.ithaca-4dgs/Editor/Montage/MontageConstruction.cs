// SPDX-License-Identifier: MIT
// Fichiers des montages dans les constructions (12/12/2026, export Unity étape 4).
// Les séquences (.trgz, .ftgsz, scènes .ply…) et les poids du rig sont lus par chemin (MontageSegment, relatifs au projet :
// Assets/ITHACA/Montages/…) ; ce ne sont pas des assets Unity. Avant une construction, ceux des scènes construites sont
// copiés dans Assets/StreamingAssets/<même chemin> (MontageTimeline.Chemin les y cherche d'abord), puis retirés après :
// rien n'est dupliqué dans le projet. Les GLB, sons et squelettes sont des assets référencés par la scène : Unity les
// embarque tout seul.
// Liste des fichiers copiés et de leur taille, avec une version (instant de la construction) : StreamingAssets/
// ITHACA/montages_fichiers.json. Android (Quest, 0.2.1) : les StreamingAssets restent dans l'APK ; au lancement,
// MontageCopie les recopie en flux dans persistentDataPath (une fois par construction) avant la lecture.
// Essais : -executeMethod GaussianSplatting4D.Editor.MontageConstruction.EssaiWindows -scene <scène> [-sortie Build_Win/Montage]
//          -executeMethod GaussianSplatting4D.Editor.MontageConstruction.CompilerAndroid (scripts du joueur Android)
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Player;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace GaussianSplatting4D.Editor
{
    public class MontageConstruction : IPreprocessBuildWithReport, IPostprocessBuildWithReport
    {
        public int callbackOrder => 0;
        const string Journal = "Temp/ITHACA_montages_copies.txt";
        static string[] s_Scenes;          // scènes de la construction en cours (essais) ; sinon les scènes cochées

        public void OnPreprocessBuild(BuildReport report)
        {
            var scenes = s_Scenes ?? EditorBuildSettings.scenes.Where(s => s.enabled).Select(s => s.path).ToArray();
            Preparer(scenes, report.summary.platform);
        }

        public void OnPostprocessBuild(BuildReport report) => Nettoyer();

        /// <summary>Fichiers lus par chemin des montages de ces scènes, copiés dans StreamingAssets.</summary>
        public static int Preparer(IEnumerable<string> scenes, BuildTarget cible, string destination = "Assets/StreamingAssets")
        {
            bool vrai = destination == "Assets/StreamingAssets";
            if (vrai) Nettoyer();
            var fichiers = new SortedSet<string>();
            var re = new Regex(@"^\s*(?:-\s*)?(?:url|rig):\s*'?(Assets/ITHACA/Montages/[^'\r\n]+?)'?\s*$", RegexOptions.Multiline);
            foreach (var sc in scenes)
            {
                if (!File.Exists(sc)) continue;
                foreach (Match m in re.Matches(File.ReadAllText(sc))) fichiers.Add(m.Groups[1].Value.Trim());
            }
            if (fichiers.Count == 0) return 0;
            var copies = new List<string>();
            var liste = new GaussianSplatting4D.Runtime.MontageCopie.Liste { version = DateTime.UtcNow.ToString("yyyyMMddHHmmss") };
            var entrees = new List<GaussianSplatting4D.Runtime.MontageCopie.Entree>();
            long octets = 0;
            foreach (var f in fichiers)
            {
                if (!File.Exists(f)) { Debug.LogWarning("MONTAGE construction : fichier absent " + f); continue; }
                var dst = Path.Combine(destination, f);
                Directory.CreateDirectory(Path.GetDirectoryName(dst));
                File.Copy(f, dst, true);
                copies.Add(dst);
                long n = new FileInfo(dst).Length;
                octets += n;
                entrees.Add(new GaussianSplatting4D.Runtime.MontageCopie.Entree { chemin = f.Replace('\\', '/'), octets = n });
            }
            liste.fichiers = entrees.ToArray();
            var man = Path.Combine(destination, GaussianSplatting4D.Runtime.MontageCopie.Manifeste);
            Directory.CreateDirectory(Path.GetDirectoryName(man));
            File.WriteAllText(man, JsonUtility.ToJson(liste, true));
            copies.Add(man);
            if (vrai) File.WriteAllLines(Journal, copies);
            Debug.Log($"MONTAGE construction{(cible == BuildTarget.Android ? " Android" : "")} : {copies.Count - 1} fichiers ({octets / 1e6:0} Mo) copiés dans {destination} (version {liste.version}){(cible == BuildTarget.Android ? " ; recopiés dans persistentDataPath au premier lancement (MontageCopie)" : "")}");
            return copies.Count;
        }

        /// <summary>Copies de la dernière construction retirées (avec les dossiers vidés et leurs .meta).</summary>
        public static void Nettoyer()
        {
            if (!File.Exists(Journal)) return;
            foreach (var f in File.ReadAllLines(Journal))
            {
                try { if (File.Exists(f)) File.Delete(f); if (File.Exists(f + ".meta")) File.Delete(f + ".meta"); } catch (Exception) { }
            }
            File.Delete(Journal);
            foreach (var racine0 in new[] { "Assets/StreamingAssets/ITHACA" })
                if (Directory.Exists(racine0) && !Directory.EnumerateFiles(racine0, "*", SearchOption.AllDirectories).Any(e => !e.EndsWith(".meta")))
                { Directory.Delete(racine0, true); if (File.Exists(racine0 + ".meta")) File.Delete(racine0 + ".meta"); }
            var racine = "Assets/StreamingAssets/Assets";
            if (Directory.Exists(racine))
            {
                foreach (var d in Directory.GetDirectories(racine, "*", SearchOption.AllDirectories).OrderByDescending(x => x.Length))
                    if (!Directory.EnumerateFileSystemEntries(d).Any(e => !e.EndsWith(".meta"))) { Directory.Delete(d, true); if (File.Exists(d + ".meta")) File.Delete(d + ".meta"); }
                if (!Directory.EnumerateFileSystemEntries(racine).Any(e => !e.EndsWith(".meta"))) { Directory.Delete(racine, true); if (File.Exists(racine + ".meta")) File.Delete(racine + ".meta"); }
            }
            if (Directory.Exists("Assets/StreamingAssets") && !Directory.EnumerateFileSystemEntries("Assets/StreamingAssets").Any())
            {
                Directory.Delete("Assets/StreamingAssets");
                if (File.Exists("Assets/StreamingAssets.meta")) File.Delete("Assets/StreamingAssets.meta");
            }
            AssetDatabase.Refresh();
        }

        public static void EssaiWindows()
        {
            try
            {
                var args = Environment.GetCommandLineArgs();
                string Arg(string n, string d = null) { int i = Array.IndexOf(args, n); return i >= 0 && i + 1 < args.Length ? args[i + 1] : d; }
                var scene = Arg("-scene");
                var sortie = Arg("-sortie", "Build_Win/Montage");
                s_Scenes = new[] { scene };
                var r = BuildPipeline.BuildPlayer(new BuildPlayerOptions
                {
                    scenes = s_Scenes, locationPathName = Path.Combine(sortie, "Montage.exe"),
                    target = BuildTarget.StandaloneWindows64, options = BuildOptions.None,
                });
                s_Scenes = null;
                Debug.Log($"MONTAGE construction Windows : {r.summary.result}, {r.summary.totalErrors} erreur(s), {r.summary.totalSize / 1e6:0} Mo, {sortie}");
                EditorApplication.Exit(r.summary.result == BuildResult.Succeeded ? 0 : 1);
            }
            catch (Exception e) { Debug.LogError("MONTAGE construction : " + e); EditorApplication.Exit(1); }
        }

        // essai de la copie (Android simulé) : StreamingAssets simulé dans le dossier source donné à
        // -montage-copie-simulee <source> <copie>, puis lecture en Play et capture (MontageCaptureEssai)
        //   -executeMethod GaussianSplatting4D.Editor.MontageConstruction.EssaiCopie -scene … -captures 7.5 -sortie … -montage-copie-simulee <src> <dst> [-refaire-source]
        public static void EssaiCopie()
        {
            var args = Environment.GetCommandLineArgs();
            string Arg(string n, string d = null) { int i = Array.IndexOf(args, n); return i >= 0 && i + 1 < args.Length ? args[i + 1] : d; }
            var scene = Arg("-scene");
            int k = Array.IndexOf(args, "-montage-copie-simulee");
            var src = args[k + 1];
            if (Array.IndexOf(args, "-refaire-source") >= 0 || !Directory.Exists(src))
            {
                if (Directory.Exists(src)) Directory.Delete(src, true);
                Preparer(new[] { scene }, BuildTarget.Android, src);
            }
            MontageCaptureEssai.Lancer(scene, Arg("-captures", "7.5"), Path.GetFullPath(Arg("-sortie", "TestOutput/copie")));
        }

        public static void ConstruireApk()
        {
            try
            {
                var args = Environment.GetCommandLineArgs();
                string Arg(string n, string d = null) { int i = Array.IndexOf(args, n); return i >= 0 && i + 1 < args.Length ? args[i + 1] : d; }
                s_Scenes = new[] { Arg("-scene") };
                EditorUserBuildSettings.androidBuildSubtarget = MobileTextureSubtarget.ASTC;
                var r = BuildPipeline.BuildPlayer(new BuildPlayerOptions { scenes = s_Scenes, locationPathName = Arg("-apk", "Build_Quest/Montage.apk"), target = BuildTarget.Android, options = BuildOptions.None });
                s_Scenes = null;
                Debug.Log($"MONTAGE construction APK : {r.summary.result}, {r.summary.totalErrors} erreur(s), {r.summary.totalSize / 1e6:0} Mo");
                EditorApplication.Exit(r.summary.result == BuildResult.Succeeded ? 0 : 1);
            }
            catch (Exception e) { Debug.LogError("MONTAGE construction APK : " + e); EditorApplication.Exit(1); }
        }

        // compilation des scripts du joueur Android (sans changer la cible du projet ni construire d'APK)
        public static void CompilerAndroid()
        {
            var dossier = Path.GetFullPath("Temp/CompilationAndroid");
            var r = PlayerBuildInterface.CompilePlayerScripts(new ScriptCompilationSettings
            {
                target = BuildTarget.Android, group = BuildTargetGroup.Android, options = ScriptCompilationOptions.None,
            }, dossier);
            int n = r.assemblies?.Count ?? 0;
            Debug.Log($"MONTAGE compilation Android : {n} assemblies ({string.Join(", ", (r.assemblies ?? (IEnumerable<string>)Array.Empty<string>()).Where(a => a.Contains("Gaussian") || a.Contains("Assembly-CSharp")))})");
            EditorApplication.Exit(n > 0 ? 0 : 1);
        }
    }
}
