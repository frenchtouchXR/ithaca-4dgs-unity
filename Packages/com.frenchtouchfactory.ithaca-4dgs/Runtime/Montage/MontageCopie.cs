// SPDX-License-Identifier: MIT
// Montages importés dans un APK Android / Quest (0.2.1, 12/12/2026). À la construction, les séquences et poids du rig
// vont dans StreamingAssets (MontageConstruction) ; sur Android ils restent compressés DANS l'APK
// (jar:file://…!/assets/), illisibles par le lecteur de séquences, qui lit des fichiers. Au lancement, les fichiers du
// montage sont donc copiés en flux (UnityWebRequest → DownloadHandlerFile, jamais tout en mémoire) vers
// Application.persistentDataPath/ITHACA/Montages/<nom>/…, une seule fois : la liste des fichiers et leur taille
// (StreamingAssets/ITHACA/montages_fichiers.json, écrite à la construction) porte une version ; une copie complète de la
// même version n'est pas refaite, une autre construction recopie. L'horloge du montage attend la fin de la copie
// (MontageTimeline : attente, progression). Espace disque vérifié avant (message clair s'il manque) ; Supprimer() efface
// la copie. Autres plateformes : rien ne change (fichiers lus sur place).
// Essai hors Android : argument -montage-copie-simulee <dossier source> <dossier copie> (StreamingAssets simulé) ;
// -montage-copie-libre <Mo> impose l'espace libre (message d'espace insuffisant).
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.Networking;

namespace GaussianSplatting4D.Runtime
{
    public static class MontageCopie
    {
        public const string Manifeste = "ITHACA/montages_fichiers.json";

        [Serializable] public class Entree { public string chemin; public long octets; }
        [Serializable] public class Liste { public string version; public Entree[] fichiers; }

        public static bool enCours { get; private set; }
        public static bool prete { get; private set; }
        public static string erreur { get; private set; }
        public static long octetsFaits { get; private set; }
        public static long octetsTotal { get; private set; }
        public static float progression => octetsTotal > 0 ? Mathf.Clamp01((float)octetsFaits / octetsTotal) : prete ? 1 : 0;
        public static string status { get; private set; } = "";

        static bool s_Lu;
        static string s_Source, s_Destination;
        static void LireArguments()
        {
            if (s_Lu) return;
            s_Lu = true;
            var a = Environment.GetCommandLineArgs();
            int i = Array.IndexOf(a, "-montage-copie-simulee");
            if (i >= 0 && i + 2 < a.Length) { s_Source = a[i + 1]; s_Destination = a[i + 2]; }
        }

        /// <summary>Copie nécessaire : Android (fichiers dans l'APK), ou essai simulé.</summary>
        public static bool Active { get { LireArguments(); return Application.isPlaying && (Application.platform == RuntimePlatform.Android || s_Source != null); } }

        public static string Racine { get { LireArguments(); return s_Destination ?? Path.Combine(Application.persistentDataPath, "ITHACA"); } }

        static string Source
        {
            get
            {
                LireArguments();
                var s = s_Source ?? Application.streamingAssetsPath;
                return s.Contains("://") ? s.TrimEnd('/') : new Uri(Path.GetFullPath(s)).AbsoluteUri.TrimEnd('/');
            }
        }

        // Assets/ITHACA/Montages/<nom>/… → <racine>/Montages/<nom>/…
        static string Relatif(string rel)
        {
            rel = rel.Replace('\\', '/');
            const string p = "Assets/ITHACA/";
            return rel.StartsWith(p, StringComparison.Ordinal) ? rel.Substring(p.Length) : rel;
        }

        /// <summary>Chemin de la copie locale d'un fichier du montage (chemin relatif au projet).</summary>
        public static string Local(string rel) => Path.Combine(Racine, Relatif(rel));

        /// <summary>Copie (si besoin) des fichiers de ces chemins (relatifs au projet) ; coroutine.</summary>
        public static IEnumerator Preparer(ICollection<string> rels)
        {
            if (enCours) { while (enCours) yield return null; yield break; }
            enCours = true; prete = false; erreur = null; octetsFaits = 0; octetsTotal = 0;
            status = "copie des fichiers du montage…";
            // liste des fichiers de la construction (version, tailles)
            Liste liste = null;
            using (var req = UnityWebRequest.Get(Source + "/" + Manifeste))
            {
                yield return req.SendWebRequest();
                if (req.result == UnityWebRequest.Result.Success)
                    try { liste = JsonUtility.FromJson<Liste>(req.downloadHandler.text); } catch (Exception) { liste = null; }
            }
            var tailles = new Dictionary<string, long>();
            if (liste?.fichiers != null) foreach (var e in liste.fichiers) tailles[e.chemin.Replace('\\', '/')] = e.octets;
            string version = liste?.version ?? Application.buildGUID;
            var marqueur = Path.Combine(Racine, "copie_version.txt");
            bool memeVersion = File.Exists(marqueur) && File.ReadAllText(marqueur).Trim() == version;
            // à copier : absents, d'une autre taille, ou d'une autre construction
            var aCopier = new List<string>();
            long besoin = 0;
            foreach (var r in rels)
            {
                if (string.IsNullOrEmpty(r)) continue;
                var rel = r.Replace('\\', '/');
                tailles.TryGetValue(rel, out long t);
                var f = new FileInfo(Local(rel));
                if (memeVersion && f.Exists && (t <= 0 || f.Length == t)) continue;
                aCopier.Add(rel);
                besoin += t;
            }
            octetsTotal = besoin;
            if (aCopier.Count == 0)
            {
                enCours = false; prete = true; status = "";
                Debug.Log($"MONTAGE copie : à jour ({rels.Count} fichiers, version {version}) dans {Racine}");
                yield break;
            }
            Directory.CreateDirectory(Racine);
            long libre = EspaceLibre(Racine);
            if (libre >= 0 && besoin > 0 && libre < besoin + (besoin / 20) + (32L << 20))
            {
                erreur = $"espace disque insuffisant pour le montage : {besoin / 1048576} Mo nécessaires, {libre / 1048576} Mo libres";
                status = erreur; enCours = false;
                Debug.LogError("MONTAGE copie : " + erreur);
                yield break;
            }
            if (File.Exists(marqueur)) File.Delete(marqueur);          // copie partielle : jamais prise pour complète
            var chrono = System.Diagnostics.Stopwatch.StartNew();
            long fait = 0;
            foreach (var rel in aCopier)
            {
                var dst = Local(rel);
                Directory.CreateDirectory(Path.GetDirectoryName(dst));
                var part = dst + ".part";
                using (var req = new UnityWebRequest(Source + "/" + rel, UnityWebRequest.kHttpVerbGET) { downloadHandler = new DownloadHandlerFile(part) { removeFileOnAbort = true } })
                {
                    var op = req.SendWebRequest();
                    while (!op.isDone) { octetsFaits = fait + (long)req.downloadedBytes; status = $"copie du montage {progression * 100:0} %"; yield return null; }
                    if (req.result != UnityWebRequest.Result.Success)
                    {
                        erreur = $"copie de {rel} impossible : {req.error}";
                        status = erreur; enCours = false;
                        Debug.LogError("MONTAGE copie : " + erreur);
                        yield break;
                    }
                }
                long n = new FileInfo(part).Length;
                if (tailles.TryGetValue(rel, out long attendu) && attendu > 0 && n != attendu)
                {
                    try { File.Delete(part); } catch (Exception) { }
                    erreur = $"copie de {rel} incomplète ({n} octets sur {attendu})";
                    status = erreur; enCours = false;
                    Debug.LogError("MONTAGE copie : " + erreur);
                    yield break;
                }
                if (File.Exists(dst)) File.Delete(dst);
                File.Move(part, dst);
                fait += n; octetsFaits = fait;
            }
            File.WriteAllText(marqueur, version);
            enCours = false; prete = true; status = "";
            Debug.Log($"MONTAGE copie : {aCopier.Count} fichiers ({fait / 1048576} Mo) copiés en {chrono.Elapsed.TotalSeconds:0.0} s dans {Racine} (version {version})");
        }

        /// <summary>Octets libres sur le volume du dossier (-1 : inconnu).</summary>
        public static long EspaceLibre(string dossier)
        {
            // essai : -montage-copie-libre <Mo> impose l'espace libre
            var a = Environment.GetCommandLineArgs(); int i = Array.IndexOf(a, "-montage-copie-libre");
            if (i >= 0 && i + 1 < a.Length && long.TryParse(a[i + 1], out long mo)) return mo << 20;
#if UNITY_ANDROID && !UNITY_EDITOR
            try { using var st = new AndroidJavaObject("android.os.StatFs", dossier); return st.Call<long>("getAvailableBytes"); }
            catch (Exception) { return -1; }
#else
            try { return new DriveInfo(Path.GetPathRoot(Path.GetFullPath(dossier))).AvailableFreeSpace; }
            catch (Exception) { return -1; }
#endif
        }

        /// <summary>Efface la copie locale des montages (elle sera refaite au prochain lancement d'un montage).</summary>
        public static void Supprimer()
        {
            var d = Path.Combine(Racine, "Montages");
            try { if (Directory.Exists(d)) Directory.Delete(d, true); } catch (Exception e) { Debug.LogWarning("MONTAGE copie : " + e.Message); }
            try { var m = Path.Combine(Racine, "copie_version.txt"); if (File.Exists(m)) File.Delete(m); } catch (Exception) { }
            prete = false;
            Debug.Log("MONTAGE copie supprimée : " + d);
        }
    }
}
