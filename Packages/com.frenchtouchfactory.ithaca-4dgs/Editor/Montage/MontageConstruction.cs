// SPDX-License-Identifier: MIT
// Fichiers des montages dans les constructions (12/12/2026, export Unity étape 4).
// Les séquences (.trgz, .ftgsz, scènes .ply…) et les poids du rig sont lus par chemin (MontageSegment, relatifs au projet :
// Assets/ITHACA/Montages/…) ; ce ne sont pas des assets Unity. Avant une construction, ceux des scènes construites sont
// copiés dans Assets/StreamingAssets/<même chemin> (MontageTimeline.Chemin les y cherche d'abord), puis retirés après :
// rien n'est dupliqué dans le projet. Les GLB, sons et squelettes sont des assets référencés par la scène : Unity les
// embarque tout seul.
// Android (Quest) : les StreamingAssets restent dans l'APK, illisibles par chemin de fichier ; le lecteur de séquences
// ne lit que des fichiers ou des liens http(s) : un montage exporté n'est pas jouable tel quel dans un APK (avertissement).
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
        public static int Preparer(IEnumerable<string> scenes, BuildTarget cible)
        {
            Nettoyer();
            var fichiers = new SortedSet<string>();
            var re = new Regex(@"^\s*(?:-\s*)?(?:url|rig):\s*'?(Assets/ITHACA/Montages/[^'\r\n]+?)'?\s*$", RegexOptions.Multiline);
            foreach (var sc in scenes)
            {
                if (!File.Exists(sc)) continue;
                foreach (Match m in re.Matches(File.ReadAllText(sc))) fichiers.Add(m.Groups[1].Value.Trim());
            }
            if (fichiers.Count == 0) return 0;
            if (cible == BuildTarget.Android)
                Debug.LogWarning("MONTAGE construction Android : les fichiers des montages iraient dans l'APK (StreamingAssets), illisibles par le lecteur de séquences ; montage non jouable tel quel sur Quest");
            var copies = new List<string>();
            long octets = 0;
            foreach (var f in fichiers)
            {
                if (!File.Exists(f)) { Debug.LogWarning("MONTAGE construction : fichier absent " + f); continue; }
                var dst = Path.Combine("Assets/StreamingAssets", f);
                Directory.CreateDirectory(Path.GetDirectoryName(dst));
                File.Copy(f, dst, true);
                copies.Add(dst);
                octets += new FileInfo(dst).Length;
            }
            File.WriteAllLines(Journal, copies);
            Debug.Log($"MONTAGE construction : {copies.Count} fichiers ({octets / 1e6:0} Mo) copiés dans StreamingAssets");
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
