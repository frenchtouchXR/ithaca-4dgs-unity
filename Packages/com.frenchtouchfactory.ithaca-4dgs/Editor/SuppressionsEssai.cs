// SPDX-License-Identifier: MIT
// Essai de la liste de suppressions de gaussiennes (12/12/2026, Runtime/Utils/GaussianRemovals.cs), en -batchmode :
//   Unity -batchmode -projectPath <projet> -executeMethod GaussianSplatting4D.Editor.SuppressionsEssai.Lancer -essai <dossier>
// <dossier>/cas.json : [{ "fichier", "liste" (fichier JSON de la liste ou .4dgs), "nom" (clé, facultative) }]. Pour chaque
// cas : entrée retrouvée (par le nom, puis sans le nom : par le fichier), séquence préparée sans et avec la liste
// (GaussianSplatRuntimeLoader.Prepare, comme le lecteur) ; résultats dans <dossier>/resultats_unity.json et, par cas,
// les rangs du fichier gardés (ordre de l'asset, int32) dans <dossier>/garde_<k>.bin.
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using GaussianSplatting4D.Runtime;
using GaussianSplatting4D.Runtime.Utils;
using UnityEditor;
using UnityEngine;

namespace GaussianSplatting4D.Editor
{
    public static class SuppressionsEssai
    {
        // Capture (montage importé d'une archive, liste de suppressions comprise) :
        //   -executeMethod GaussianSplatting4D.Editor.SuppressionsEssai.Capture -archive <zip> -dossier Assets/ITHACA/Montages/<nom>
        //   -instants 0.9 -sortie <dossier des PNG>   (MontageCaptureEssai : lecture, image de la caméra du montage)
        public static void Capture()
        {
            var args = Environment.GetCommandLineArgs();
            string Arg(string n) { int i = Array.IndexOf(args, n); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
            try
            {
                var scene = MontageImporter.ImporterArchive(Arg("-archive"), false, Arg("-dossier"));
                foreach (var ms in UnityEngine.Object.FindObjectsByType<MontageSegment>(FindObjectsSortMode.None))
                    Debug.Log($"SUPPRESSIONS segment {ms.name} : liste {(string.IsNullOrEmpty(ms.suppressionsJson) ? "absente" : ms.suppressionsJson.Length + " caractères")}");
                MontageCaptureEssai.Lancer(scene, Arg("-instants") ?? "0.9", Arg("-sortie"));
            }
            catch (Exception e) { Debug.LogError("SUPPRESSIONS capture : " + e); EditorApplication.Exit(1); }
        }

        public static void Lancer()
        {
            var args = Environment.GetCommandLineArgs();
            int i = Array.IndexOf(args, "-essai");
            string dossier = i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
            int code = 0;
            var sortie = new StringBuilder("[");
            try
            {
                var cas = File.ReadAllText(Path.Combine(dossier, "cas.json")).FromJson<object>() as List<object>;
                for (int k = 0; k < cas.Count; k++)
                {
                    var c = (Dictionary<string, object>)cas[k];
                    string fichier = Path.Combine(dossier, (string)c["fichier"]), liste = Path.Combine(dossier, (string)c["liste"]);
                    string nom = c.TryGetValue("nom", out var n) ? n as string : null;
                    string texte = liste.EndsWith(".4dgs") ? Format4dgs.LireIndexLocal(liste) : File.ReadAllText(liste);
                    var l = GaussianRemovals.Parse(texte);
                    var parNom = l?.Find(nom, fichier);
                    var parFichier = l?.Find(null, fichier);
                    var bits = parNom != null ? GaussianRemovals.Decode(parNom) : parFichier != null ? GaussianRemovals.Decode(parFichier) : null;
                    var sans = GaussianSplatRuntimeLoader.Prepare(fichier, GaussianSplatRuntimeLoader.Quality.VeryHigh, false, 3);
                    var avec = GaussianSplatRuntimeLoader.Prepare(fichier, GaussianSplatRuntimeLoader.Quality.VeryHigh, false, 3, bits);
                    int nb = 0;
                    if (bits != null) foreach (var b in bits) nb += b;
                    bool aucunRetire = true;
                    foreach (var o in avec.order) if (bits != null && bits[o] != 0) aucunRetire = false;
                    using (var f = File.Create(Path.Combine(dossier, $"garde_{k}.bin")))
                    using (var w = new BinaryWriter(f)) foreach (var o in avec.order) w.Write(o);
                    if (k > 0) sortie.Append(",");
                    sortie.Append($"{{\"cas\":{k},\"fichier\":\"{c["fichier"]}\",\"entree_par_nom\":{(parNom != null ? "true" : "false")},"
                                  + $"\"entree_par_fichier\":{(parFichier != null ? "true" : "false")},\"supprimees_liste\":{nb},"
                                  + $"\"gaussiennes_sans\":{sans.splatCount},\"gaussiennes_avec\":{avec.splatCount},\"retirees\":{avec.removed},"
                                  + $"\"aucun_rang_supprime_garde\":{(aucunRetire ? "true" : "false")},\"empreinte\":\"{GaussianRemovals.Fingerprint(fichier)}\"}}");
                    Debug.Log($"SUPPRESSIONS cas {k} {c["fichier"]} : {sans.splatCount} → {avec.splatCount} (liste {nb})");
                }
            }
            catch (Exception e) { Debug.LogError("SUPPRESSIONS essai : " + e); code = 1; }
            sortie.Append("]");
            if (dossier != null) File.WriteAllText(Path.Combine(dossier, "resultats_unity.json"), sortie.ToString());
            EditorApplication.Exit(code);
        }
    }
}
