// SPDX-License-Identifier: MIT
// Essai de l'import depuis une archive (12/12/2026, export Unity étape 4) :
//   -executeMethod GaussianSplatting4D.Editor.MontageEssaiArchive.Lancer -archive <zip> -reference <scène importée par lien>
//     [-dossier Assets/ITHACA/Montages/<nom>_archive]
// importe l'archive dans un dossier à part, puis compare les deux scènes objet par objet : chemin dans la hiérarchie,
// transformation locale, composants, réglages des MontageSegment (chemins ramenés au dossier du montage), lumières,
// sources audio (clip), matériaux des maillages. Journal « ARCHIVE identique » ou la liste des écarts.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using GaussianSplatting4D.Runtime;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace GaussianSplatting4D.Editor
{
    public static class MontageEssaiArchive
    {
        public static void Lancer()
        {
            try
            {
                var args = Environment.GetCommandLineArgs();
                string Arg(string n, string d = null) { int i = Array.IndexOf(args, n); return i >= 0 && i + 1 < args.Length ? args[i + 1] : d; }
                var reference = Arg("-reference");
                var dossier = Arg("-dossier", Path.GetDirectoryName(reference).Replace('\\', '/') + "_archive");
                var scene = MontageImporter.ImporterArchive(Arg("-archive"), false, dossier);
                var a = Decrire(reference, Path.GetDirectoryName(reference).Replace('\\', '/'));
                var b = Decrire(scene, dossier);
                var ecarts = new List<string>();
                for (int i = 0; i < Math.Max(a.Count, b.Count); i++)
                {
                    var x = i < a.Count ? a[i] : "(absent)"; var y = i < b.Count ? b[i] : "(absent)";
                    if (x != y) ecarts.Add($"lien : {x}\n   archive : {y}");
                }
                File.WriteAllLines(Path.GetFullPath("TestOutput/archive_reference.txt"), a);
                File.WriteAllLines(Path.GetFullPath("TestOutput/archive_import.txt"), b);
                if (ecarts.Count == 0) Debug.Log($"ARCHIVE identique : {scene} = {reference} ({a.Count} lignes : objets, transformations, composants, réglages)");
                else { Debug.LogError($"ARCHIVE {ecarts.Count} écart(s) :\n" + string.Join("\n", ecarts.Take(30))); EditorApplication.Exit(1); return; }
                EditorApplication.Exit(0);
            }
            catch (Exception e) { Debug.LogError("ARCHIVE échec : " + e); EditorApplication.Exit(1); }
        }

        static string V(Vector3 v) => $"({v.x:0.#####}, {v.y:0.#####}, {v.z:0.#####})";
        static string Q(Quaternion q) => $"({q.x:0.#####}, {q.y:0.#####}, {q.z:0.#####}, {q.w:0.#####})";

        static List<string> Decrire(string chemin, string dossier)
        {
            EditorSceneManager.OpenScene(chemin);
            var l = new List<string>
            {
                $"ambiante {RenderSettings.ambientMode} {RenderSettings.ambientLight} {RenderSettings.ambientSkyColor} {RenderSettings.ambientGroundColor}",
            };
            foreach (var racine in EditorSceneManager.GetActiveScene().GetRootGameObjects())
                foreach (var t in racine.GetComponentsInChildren<Transform>(true))
                {
                    var nom = string.Join("/", t.GetComponentsInParent<Transform>(true).Reverse().Select(x => x.name));
                    var sb = new StringBuilder($"{nom} actif {t.gameObject.activeSelf} p {V(t.localPosition)} r {Q(t.localRotation)} e {V(t.localScale)} [");
                    sb.Append(string.Join(", ", t.GetComponents<Component>().Select(c => c ? c.GetType().Name : "?")));
                    sb.Append(']');
                    if (t.TryGetComponent<MontageSegment>(out var s))
                        sb.Append(" segment ").Append(System.Text.RegularExpressions.Regex.Replace(JsonUtility.ToJson(s).Replace(dossier, "<dossier>"), "\"instanceID\":-?[1-9][0-9]*", "\"instanceID\":<objet>"))
                          .Append(" squelette ").Append(s.squelette ? s.squelette.name : "-")
                          .Append(" contenu ").Append(s.contenu ? s.contenu.name : "-");
                    if (t.TryGetComponent<MontageTimeline>(out var tl)) sb.Append($" timeline {tl.inPt} {tl.outPt} {tl.piloterAmbiante}");
                    if (t.TryGetComponent<Light>(out var li)) sb.Append($" lumière {li.type} {li.color} {li.intensity} {li.range} {li.spotAngle} {li.innerSpotAngle} {li.shadows}");
                    if (t.TryGetComponent<AudioSource>(out var au)) sb.Append($" son {(au.clip ? au.clip.name + " " + au.clip.length.ToString("0.00") : "-")}");
                    if (t.TryGetComponent<MeshRenderer>(out var mr)) sb.Append($" maillage {mr.shadowCastingMode} {mr.receiveShadows} [{string.Join(", ", mr.sharedMaterials.Select(m => m ? m.name + "/" + m.shader.name : "-"))}]");
                    if (t.TryGetComponent<MeshFilter>(out var mf)) sb.Append($" mesh {(mf.sharedMesh ? mf.sharedMesh.name + " " + mf.sharedMesh.vertexCount : "-")}");
                    if (t.TryGetComponent<Camera>(out var cam)) sb.Append($" caméra {cam.fieldOfView}");
                    l.Add(sb.ToString());
                }
            return l;
        }
    }
}
