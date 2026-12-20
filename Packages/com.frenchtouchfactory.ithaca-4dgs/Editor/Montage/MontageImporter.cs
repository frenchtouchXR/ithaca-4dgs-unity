// SPDX-License-Identifier: MIT
// Import d'un montage « Mes Montages » (éditeur 3D du site ITHACA) dans une scène Unity éditable (12/12/2026, export
// Unity, étape 1). Menu « ITHACA ▸ Importer un montage… » : lien ou code de partage → tous les fichiers du montage
// téléchargés dans Assets/ITHACA/Montages/<nom>/ (rien ne dépend plus des liens signés du site, qui expirent en 2 h) →
// scène Assets/ITHACA/Montages/<nom>/<nom>.unity : racine « Montage <nom> » (MontageTimeline, Gaussian4DUnityLights), un
// objet par segment (MontageSegment), caméra de la vue de départ.
//
// Repère : le site est en three.js (droitier, Y en haut, mètres, rotations en degrés dans l'ordre YXZ, « r » = rotation
// Y) ; Unity est gaucher. Conversion propre par objet, sans échelle négative sur une racine (normales et ombres URP
// intactes) : miroir M = diag(1, 1, −1) porté par chaque transformation, M·T(p)·R·S = T(M·p)·(M·R·M)·S·M, avec
// M·Ry(a)·M = Ry(−a), M·Rx(b)·M = Rx(−b), M·Rz(c)·M = Rz(c). Le M restant est absorbé dans l'enfant :
//   - gaussiennes : MontagePlayer met Rz(180°) sous le repère miroir, sans retournement du lecteur ; M·Rz(180°) = −I =
//     Rx(180°)·diag(−1, 1, 1) → enfant tourné de Rx(180°) et lecteur mirrorX (retournement interne du package) ;
//   - GLB : MontagePlayer met diag(−1, 1, 1) (glTFast retourne x) sous le repère miroir ; M·diag(−1, 1, 1) = Ry(180°) →
//     instance du GLB importé tournée de Ry(180°).
//   Même mise en place que MontagePlayer, au pivot et à l'orientation de l'AR près (ici : origine du site = origine Unity).
//   Vérifié par VerifierRepere (journal « REPERE »).
// Lumières : Light Unity d'intensité égale à celle du site (voir Gaussian4DUnityLights) ; portée 0 (sans limite) → 1000 m.
// Ciels (20/12/2026) : segments « ciel » → MontageSegment de genre Ciel (+ Light directionnelle pour le soleil ou la lune
// des ciels qui en ont un), MontageCiel sur la racine, matériau Ciel.mat (skybox « ITHACA/Ciel Montage ») dans le
// dossier du montage, caméra en fond « Skybox » ; voir MontageCiel.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using GaussianSplatting4D.Runtime;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace GaussianSplatting4D.Editor
{
    public class MontageImporterWindow : EditorWindow
    {
        string m_Lien = "";

        [MenuItem("ITHACA/Importer un montage…")]
        static void Ouvrir()
        {
            var w = GetWindow<MontageImporterWindow>(true, "Importer un montage ITHACA");
            w.minSize = new Vector2(460, 130);
        }

        void OnGUI()
        {
            EditorGUILayout.LabelField("Lien de partage du montage (ou son code)", EditorStyles.boldLabel);
            m_Lien = EditorGUILayout.TextField(m_Lien);
            EditorGUILayout.HelpBox("Tous les fichiers sont téléchargés dans Assets/ITHACA/Montages/<nom>/, puis une scène éditable est créée.", MessageType.None);
            using (new EditorGUI.DisabledScope(string.IsNullOrWhiteSpace(m_Lien)))
                if (GUILayout.Button("Importer", GUILayout.Height(28)))
                {
                    try
                    {
                        var scene = MontageImporter.Importer(m_Lien, true);
                        EditorUtility.DisplayDialog("Montage importé", "Scène : " + scene + (MontageImporter.avertissement != null ? "\n\n" + MontageImporter.avertissement : ""), "OK");
                        Close();
                    }
                    catch (Exception e)
                    {
                        Debug.LogException(e);
                        EditorUtility.DisplayDialog("Import impossible", e.Message, "OK");
                    }
                    finally { EditorUtility.ClearProgressBar(); }
                    GUIUtility.ExitGUI();
                }
            EditorGUILayout.Space(6);
            if (GUILayout.Button("Depuis une archive (.zip)…", GUILayout.Height(24)))
            {
                var zip = EditorUtility.OpenFilePanel("Archive d'export d'un montage ITHACA", "", "zip");
                if (!string.IsNullOrEmpty(zip))
                {
                    try
                    {
                        var scene = MontageImporter.ImporterArchive(zip, true);
                        EditorUtility.DisplayDialog("Montage importé", "Scène : " + scene + (MontageImporter.avertissement != null ? "\n\n" + MontageImporter.avertissement : ""), "OK");
                        Close();
                    }
                    catch (Exception e)
                    {
                        Debug.LogException(e);
                        EditorUtility.DisplayDialog("Import impossible", e.Message, "OK");
                    }
                    finally { EditorUtility.ClearProgressBar(); }
                }
                GUIUtility.ExitGUI();
            }
        }
    }

    public static class MontageImporter
    {
        public const string Site = "https://www.ithaca.eu/wp-admin/admin-ajax.php";
        // même agent que l'application Quest (l'hébergement du site refuse les requêtes sans agent reconnu)
        public const string UserAgent = "ITHACA-4DGS-Unity/1.0";
        public const string Dossier = "Assets/ITHACA/Montages";
        const string Pkg = "Packages/com.frenchtouchfactory.ithaca-4dgs";

        static bool s_Interactif;

        static void Progres(string texte, float f)
        {
            if (s_Interactif)
            {
                if (EditorUtility.DisplayCancelableProgressBar("Import du montage", texte, Mathf.Clamp01(f))) throw new OperationCanceledException("import annulé");
            }
            else Debug.Log($"MONTAGE import {f * 100:0}% : {texte}");
        }

        /// <summary>Code de partage d'un lien (…?ithaca_partage=&lt;jeton&gt;&amp;…, …&amp;j=&lt;jeton&gt;) ou du code seul.</summary>
        public static string Jeton(string entree)
        {
            entree = (entree ?? "").Trim();
            var m = Regex.Match(entree, @"[?&](?:ithaca_partage|j)=([A-Za-z0-9_-]+)");
            if (m.Success) return m.Groups[1].Value;
            if (Regex.IsMatch(entree, @"^[A-Za-z0-9_-]{8,64}$")) return entree;
            throw new ArgumentException("lien ou code de partage illisible : " + entree);
        }

        // ---- import complet : partage du site → fichiers locaux → scène
        public static string Importer(string lienOuJeton, bool interactif, string partageJson = null, string dossierForce = null)
        {
            s_Interactif = interactif;
            try
            {
                if (partageJson == null)
                {
                    var jeton = Jeton(lienOuJeton);
                    Progres("demande du partage au site…", 0);
                    partageJson = Texte($"{Site}?action=ithaca_app_partage&j={jeton}");
                }
                return Coeur(partageJson, dossierForce);
            }
            finally { if (interactif) EditorUtility.ClearProgressBar(); }
        }

        // ---- import depuis une archive d'export du site (montage.ithaca-unity.zip, docs/format_archive_unity.md) :
        // mêmes fichiers, même partage local, même scène qu'un import par lien
        static string s_Archive;     // dossier où l'archive est extraite (sources « fichiers/… » du partage)

        public static string ImporterArchive(string zip, bool interactif, string dossierForce = null)
        {
            s_Interactif = interactif;
            var tmp = Path.Combine(Path.GetFullPath("Temp"), "ITHACA_archive_" + Guid.NewGuid().ToString("N").Substring(0, 8));
            try
            {
                Progres("lecture de l'archive…", 0);
                System.IO.Compression.ZipFile.ExtractToDirectory(zip, tmp);
                var p = Path.Combine(tmp, "partage.json");
                if (!File.Exists(p) || !File.Exists(Path.Combine(tmp, "montage.json"))) throw new Exception("archive sans partage.json ou montage.json à la racine");
                var json = File.ReadAllText(p);
                var partage = MontageJson.Lire(json) as Dictionary<string, object>;
                var format = MontageJson.Texte(partage, "format");
                if (format != null && format != "ithaca-unity-montage") throw new Exception("format d'archive inconnu : " + format);
                if (MontageJson.Nombre(partage, "version_format", 1) > 1) throw new Exception("version d'archive plus récente que cet importeur");
                s_Archive = tmp;
                return Coeur(json, dossierForce);
            }
            finally
            {
                s_Archive = null;
                try { if (Directory.Exists(tmp)) Directory.Delete(tmp, true); } catch (Exception) { }
                if (interactif) EditorUtility.ClearProgressBar();
            }
        }

        static string Coeur(string partageJson, string dossierForce)
        {
            {
                var partage = MontageJson.Lire(partageJson) as Dictionary<string, object> ?? throw new Exception("réponse du site illisible");
                if (MontageJson.Texte(partage, "genre") != "montage")
                    throw new Exception("ce partage n'est pas un montage (" + (MontageJson.Texte(partage, "erreur") ?? MontageJson.Texte(partage, "genre") ?? "réponse inattendue") + ")");
                var titre = MontageJson.Texte(partage, "titre") ?? "montage";
                var dossier = dossierForce ?? $"{Dossier}/{Slug(titre)}";
                Directory.CreateDirectory(dossier);
                var liste = Localiser(partage, dossier);
                Telecharger(liste);
                var erreurs = liste.Where(d => d.erreur != null).ToList();
                foreach (var d in erreurs) Debug.LogWarning($"MONTAGE fichier non téléchargé {d.chemin} : {d.erreur}");
                if (erreurs.Count > 0) throw new Exception($"{erreurs.Count} fichier(s) non téléchargé(s) (voir la console)");
                File.WriteAllText($"{dossier}/partage.json", MontageJson.Ecrire(partage), new UTF8Encoding(false));
                Progres("import des fichiers dans Unity (modèles GLB, sons)…", 0.9f);
                AssetDatabase.Refresh();
                Progres("construction de la scène…", 0.95f);
                var scene = ConstruireScene(dossier);
                Debug.Log($"MONTAGE importé{(s_Archive != null ? " (archive)" : "")} : {titre} → {scene} ({liste.Count} fichiers, {liste.Sum(d => d.octets) / 1e6:0.0} Mo)");
                return scene;
            }
        }

        public static string Slug(string s)
        {
            var d = s.Normalize(NormalizationForm.FormD);
            var sb = new StringBuilder();
            foreach (var c in d)
            {
                if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
                sb.Append(char.IsLetterOrDigit(c) && c < 128 ? char.ToLowerInvariant(c) : '_');
            }
            var r = Regex.Replace(sb.ToString(), "_+", "_").Trim('_');
            return string.IsNullOrEmpty(r) ? "montage" : r.Length > 60 ? r.Substring(0, 60) : r;
        }

        // ---- fichiers : liens du partage remplacés par des chemins relatifs au projet
        class Fichier { public string url, chemin; public bool toujours; public long octets; public string erreur; }

        static string Nom(string url) => Distant(url) ? Path.GetFileName(new Uri(url).AbsolutePath) : Path.GetFileName(url.Split('?')[0]);
        static bool Distant(string url) => url != null && url.StartsWith("http", StringComparison.OrdinalIgnoreCase);
        // source d'un fichier : lien http(s), ou chemin relatif dans l'archive extraite
        static bool Source(string url) => Distant(url) || (s_Archive != null && !string.IsNullOrEmpty(url) && !Path.IsPathRooted(url) && File.Exists(Path.Combine(s_Archive, url)));
        static string Propre(string nom) => Regex.Replace(nom ?? "fichier", @"[^A-Za-z0-9._-]", "_");

        static List<Fichier> Localiser(Dictionary<string, object> partage, string dossier)
        {
            var liste = new List<Fichier>();
            var parChemin = new Dictionary<string, Fichier>();
            string Local(string url, string chemin, bool toujours = false)
            {
                if (!Source(url)) return url;
                if (!Distant(url)) url = Path.Combine(s_Archive, url);
                if (!parChemin.TryGetValue(chemin, out var f)) { f = parChemin[chemin] = new Fichier { url = url, chemin = chemin, toujours = toujours }; liste.Add(f); }
                return chemin;
            }
            partage["montage"] = Local(MontageJson.Texte(partage, "montage"), $"{dossier}/montage.json", true);
            foreach (var kv in MontageJson.Objet(partage, "rendus") ?? new Dictionary<string, object>())
            {
                if (kv.Value is not Dictionary<string, object> r) continue;
                var d = $"{dossier}/rendus/{Propre(kv.Key)}";
                if (r.ContainsKey("manifeste")) r["manifeste"] = Local(MontageJson.Texte(r, "manifeste"), $"{d}/manifest.json", true);
                if (r.ContainsKey("squelette")) r["squelette"] = Local(MontageJson.Texte(r, "squelette"), $"{d}/squelette.json");
                // liste de suppressions de gaussiennes (12/12/2026) : relue à chaque import (elle change sans que le rendu change)
                if (r.TryGetValue("suppressions", out var su) && su is string) r["suppressions"] = Local(MontageJson.Texte(r, "suppressions"), $"{d}/suppressions.json", true);
                foreach (var cle in new[] { "sequences", "scenes" })
                {
                    var o = MontageJson.Objet(r, cle);
                    if (o == null) continue;
                    foreach (var k in o.Keys.ToList()) if (o[k] is string u) o[k] = Local(u, $"{d}/{cle}/{Propre(k)}");
                }
                var rig = MontageJson.Objet(r, "rig");
                if (rig != null) foreach (var k in rig.Keys.ToList()) if (rig[k] is string u) rig[k] = Local(u, $"{d}/rig/{Propre(Nom(u))}");
                foreach (var s in MontageJson.Liste(r, "sons") ?? new List<object>())
                    if (s is Dictionary<string, object> son) Sons(son, $"{d}/son", Local);
            }
            foreach (var kv in MontageJson.Objet(partage, "imports") ?? new Dictionary<string, object>())
            {
                if (kv.Value is not Dictionary<string, object> x) continue;
                var stem = Propre(Path.GetFileNameWithoutExtension(kv.Key));
                var d = $"{dossier}/imports";
                switch (MontageJson.Texte(x, "k"))
                {
                    case "mod": x["glb"] = Local(MontageJson.Texte(x, "glb"), $"{d}/{stem}.glb"); break;
                    case "son": Sons(x, d, Local, stem); break;
                    case "3d": { var u = MontageJson.Texte(x, "scene"); if (u != null) x["scene"] = Local(u, $"{d}/{stem}{Path.GetExtension(Nom(u))}"); break; }
                }
            }
            // garde-fou : plus aucun lien distant dans le partage local (tout autre lien : dossier « autres »)
            void Reste(object o)
            {
                if (o is Dictionary<string, object> dd) { foreach (var k in dd.Keys.ToList()) { if (dd[k] is string u && Source(u) && !u.StartsWith(dossier)) dd[k] = Local(u, $"{dossier}/autres/{Propre(Nom(u))}"); else Reste(dd[k]); } }
                else if (o is List<object> l) for (int i = 0; i < l.Count; i++) { if (l[i] is string u && Source(u) && !u.StartsWith(dossier)) l[i] = Local(u, $"{dossier}/autres/{Propre(Nom(u))}"); else Reste(l[i]); }
            }
            Reste(partage);
            return liste;
        }

        // son : la copie Ogg (lue par Unity partout) ; m4a seulement sans Ogg
        static void Sons(Dictionary<string, object> son, string d, Func<string, string, bool, string> local, string stem = null)
        {
            var ogg = MontageJson.Texte(son, "ogg");
            var m4a = MontageJson.Texte(son, "m4a");
            if (ogg != null) { son["ogg"] = local(ogg, $"{d}/{(stem != null ? stem + ".ogg" : Propre(Nom(ogg)))}", false); son.Remove("m4a"); }
            else if (m4a != null) son["m4a"] = local(m4a, $"{d}/{(stem != null ? stem + ".m4a" : Propre(Nom(m4a)))}", false);
        }

        static HttpClient Client()
        {
            var http = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
            return http;
        }

        static string Texte(string url)
        {
            using var http = Client();
            var t = Task.Run(async () =>
            {
                using var rep = await http.GetAsync(url).ConfigureAwait(false);
                var corps = await rep.Content.ReadAsStringAsync().ConfigureAwait(false);
                if (!rep.IsSuccessStatusCode) throw new Exception($"HTTP {(int)rep.StatusCode} ({new Uri(url).Host})");
                return corps;
            });
            return t.GetAwaiter().GetResult();
        }

        // téléchargements en parallèle (6 à la fois) ; fichiers déjà présents gardés (sauf montage et manifestes)
        static void Telecharger(List<Fichier> liste)
        {
            using var http = Client();
            var sem = new SemaphoreSlim(6);
            int finis = 0;
            var taches = liste.Select(f => Task.Run(async () =>
            {
                await sem.WaitAsync().ConfigureAwait(false);
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(f.chemin));
                    if (!f.toujours && File.Exists(f.chemin) && new FileInfo(f.chemin).Length > 0) { f.octets = new FileInfo(f.chemin).Length; return; }
                    var part = f.chemin + ".part";
                    if (!Distant(f.url))
                    {
                        File.Copy(f.url, part, true);                    // archive : copie
                        f.octets = new FileInfo(part).Length;
                        if (File.Exists(f.chemin)) File.Delete(f.chemin);
                        File.Move(part, f.chemin);
                        return;
                    }
                    using (var rep = await http.GetAsync(f.url, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false))
                    {
                        if (!rep.IsSuccessStatusCode) throw new Exception($"HTTP {(int)rep.StatusCode}");
                        using var flux = await rep.Content.ReadAsStreamAsync().ConfigureAwait(false);
                        using var sortie = File.Create(part);
                        var tampon = new byte[1 << 16];
                        int n;
                        while ((n = await flux.ReadAsync(tampon, 0, tampon.Length).ConfigureAwait(false)) > 0)
                        {
                            await sortie.WriteAsync(tampon, 0, n).ConfigureAwait(false);
                            Interlocked.Add(ref f.octets, n);
                        }
                    }
                    if (File.Exists(f.chemin)) File.Delete(f.chemin);
                    File.Move(part, f.chemin);
                }
                catch (Exception e) { f.erreur = e.GetBaseException().Message; try { File.Delete(f.chemin + ".part"); } catch (Exception) { } }
                finally { Interlocked.Increment(ref finis); sem.Release(); }
            })).ToArray();
            var dernier = DateTime.MinValue;
            while (!Task.WaitAll(taches, 200))
            {
                if ((DateTime.Now - dernier).TotalSeconds < (s_Interactif ? 0.2 : 5)) continue;
                dernier = DateTime.Now;
                Progres($"téléchargement : {finis}/{liste.Count} fichiers, {liste.Sum(x => Interlocked.Read(ref x.octets)) / 1e6:0} Mo", 0.05f + 0.85f * finis / Mathf.Max(1, liste.Count));
            }
        }

        // ---- scène
        class Seg
        {
            public Dictionary<string, object> x;
            public string id, k, p, nom, prod, imp, ply;
            public float a, b, srcA, srcB = -1, ds, v = 1, vol = 1, fi, fo;
            public Vector3 pos, rot, ech = Vector3.one;
            public bool? lit; public bool unlit, son = true, op, or, ombreAR, regard; public float regardK = 1; public int regardImage = -1;
            public string g, couleur, couleurSol; public float i = 1, portee, angle = 30, penombre, douceur = 0.3f; public bool ombres;
            public readonly List<MontageSegment.Fondu> fondus = new();
            public readonly List<MontageSegment.Enchainement> enchainements = new();
            public readonly List<MontageEffet> effets = new();
        }

        static float F(object o, string cle, float defaut = 0) => (float)MontageJson.Nombre(o, cle, defaut);

        static Seg LireSeg(Dictionary<string, object> x, string k)
        {
            var src = MontageJson.Objet(x, "src");
            float sg = F(x, "s", 1);
            var s = new Seg
            {
                x = x, k = k, id = MontageJson.Texte(x, "id") ?? Guid.NewGuid().ToString("N"), p = MontageJson.Texte(x, "p"), nom = MontageJson.Texte(x, "nom"),
                prod = MontageJson.Texte(src, "prod"), imp = MontageJson.Texte(src, "imp"), ply = MontageJson.Texte(src, "ply"),
                a = F(x, "a"), b = F(x, "b"), srcA = F(x, "srcA"), srcB = F(x, "srcB", -1), ds = F(x, "ds"), v = F(x, "v", 1),
                vol = Mathf.Clamp(F(x, "vol", 1), 0, 2), fi = Mathf.Max(0, F(x, "fi")), fo = Mathf.Max(0, F(x, "fo")),
                pos = new Vector3(F(x, "x"), F(x, "y"), F(x, "z")), rot = new Vector3(F(x, "rx"), F(x, "r"), F(x, "rz")),
                ech = new Vector3(F(x, "sx", sg), F(x, "sy", sg), F(x, "sz", sg)),
                unlit = MontageJson.Booleen(x, "unlit", false), son = MontageJson.Booleen(x, "son", true),
            };
            if (MontageJson.A(x, "lit")) s.lit = MontageJson.Booleen(x, "lit", false);
            s.op = MontageJson.Booleen(x, "op", false); s.or = MontageJson.Booleen(x, "or", false); s.ombreAR = MontageJson.Booleen(x, "ombreAR", false);
            s.regard = MontageJson.Booleen(x, "regard", false); s.regardK = Mathf.Clamp01(F(x, "regardK", 1));
            s.regardImage = MontageJson.A(x, "regardImage") ? Mathf.RoundToInt(F(x, "regardImage", -1)) : -1;
            s.g = MontageJson.Texte(x, "g"); s.couleur = MontageJson.Texte(x, "c"); s.couleurSol = MontageJson.Texte(x, "sol");
            s.i = Mathf.Max(0, F(x, "i", 1)); s.portee = Mathf.Max(0, F(x, "portee")); s.angle = Mathf.Clamp(F(x, "angle", 30), 1, 89);
            s.penombre = Mathf.Clamp01(F(x, "penombre")); s.douceur = Mathf.Clamp01(F(x, "douceur", 0.3f));
            s.ombres = MontageJson.Booleen(x, "ombres", false);
            if (s.v <= 0) s.v = 1;
            foreach (var ef in MontageJson.Liste(x, "effets") ?? new List<object>())
                if (MontageJson.Texte(ef, "type") == "fondu")
                    s.fondus.Add(new MontageSegment.Fondu { entree = MontageJson.Texte(ef, "sens") != "sortie", duree = Mathf.Clamp(F(ef, "d"), 0, Mathf.Max(0, s.b - s.a)) });
                else if (MontageJson.Texte(ef, "type") is string type)
                {
                    // autres effets (gaussiennes) : réglages tels quels, NaN si absents (défauts du site à la lecture)
                    float N(string cle) => MontageJson.Nombre(ef, cle, double.NaN) is double v ? (float)v : float.NaN;
                    s.effets.Add(new MontageEffet
                    {
                        id = MontageJson.Texte(ef, "id"), type = type, sens = MontageJson.Texte(ef, "sens"), couleur = MontageJson.Texte(ef, "couleur"),
                        direction = MontageJson.Texte(ef, "direction"), d = N("d"), a = N("a"), b = N("b"), grain = N("grain"), vitesse = N("vitesse"),
                        dispersion = N("dispersion"), hauteur = N("hauteur"), scintillement = N("scintillement"), intensite = N("intensite"),
                        pulsation = N("pulsation"), lignes = N("lignes"), densite = N("densite"), amplitude = N("amplitude"), largeur = N("largeur"),
                        epaisseur = N("epaisseur"), gresillement = N("gresillement"),
                    });
                }
            return s;
        }

        // conversion three.js → Unity (voir l'en-tête)
        public static Vector3 Position(Vector3 p) => new Vector3(p.x, p.y, -p.z);
        public static Quaternion Rotation(Vector3 rxyz) =>
            Quaternion.AngleAxis(-rxyz.y, Vector3.up) * Quaternion.AngleAxis(-rxyz.x, Vector3.right) * Quaternion.AngleAxis(rxyz.z, Vector3.forward);
        // direction visée d'une lumière du site ((0, 0, −1) tournée YXZ par rx, r), dans Unity
        internal static Vector3 Direction(Vector3 rxyz) => Position(Quaternion.AngleAxis(rxyz.y, Vector3.up) * Quaternion.AngleAxis(rxyz.x, Vector3.right) * new Vector3(0, 0, -1)).normalized;

        static Color Couleur(string hex) => !string.IsNullOrEmpty(hex) && ColorUtility.TryParseHtmlString(hex, out var c) ? c : Color.white;

        static Vector3 V3(List<object> l) => l != null && l.Count == 3 ? new Vector3((float)(double)l[0], (float)(double)l[1], (float)(double)l[2]) : Vector3.zero;

        public static string ConstruireScene(string dossier)
        {
            var partage = MontageJson.Lire(File.ReadAllText($"{dossier}/partage.json")) as Dictionary<string, object>;
            var doc = MontageJson.Lire(File.ReadAllText($"{dossier}/montage.json")) as Dictionary<string, object>;
            var rendus = MontageJson.Objet(partage, "rendus") ?? new Dictionary<string, object>();
            var imports = MontageJson.Objet(partage, "imports") ?? new Dictionary<string, object>();
            string nom = MontageJson.Texte(doc, "nom") ?? MontageJson.Texte(partage, "titre") ?? "montage";

            // segments (comme MontagePlayer.Lire)
            var segs = new List<Seg>();
            foreach (var o in MontageJson.Liste(doc, "segs") ?? new List<object>())
            {
                if (o is not Dictionary<string, object> x) continue;
                var k = MontageJson.Texte(x, "k");
                if (k != "4d" && k != "3d" && k != "mod" && k != "son" && k != "lum" && k != "ciel") continue;
                var s = LireSeg(x, k);
                if (s.b > s.a) segs.Add(s);
            }
            // lumières globales des anciens montages (toujours allumées)
            foreach (var o in MontageJson.Liste(doc, "lumieres") ?? new List<object>())
            {
                if (o is not Dictionary<string, object> x) continue;
                var s = LireSeg(x, "lum");
                s.id = "global:" + s.id; s.a = -1e6f; s.b = 1e6f; s.g = MontageJson.Texte(x, "k");
                s.rot = new Vector3(F(x, "rx"), F(x, "ry"), 0);
                segs.Add(s);
            }
            // fondus enchaînés : deux segments de la même piste qui se touchent
            foreach (var e in MontageJson.Liste(doc, "enchaines") ?? new List<object>())
            {
                var A = segs.Find(s => s.id == MontageJson.Texte(e, "de"));
                var B = segs.Find(s => s.id == MontageJson.Texte(e, "vers"));
                if (A == null || B == null || A.p != B.p || Mathf.Abs(A.b - B.a) > 0.02f) continue;
                float d = F(e, "d", 1); if (d <= 0) d = 1;
                d = Mathf.Clamp(d, 0.1f, Mathf.Min(A.b - A.a, B.b - B.a));
                A.enchainements.Add(new MontageSegment.Enchainement { jonction = A.b, duree = d, sortant = true });
                B.enchainements.Add(new MontageSegment.Enchainement { jonction = A.b, duree = d, sortant = false });
            }
            float inPt = F(doc, "inPt", 0), fin = 0;
            foreach (var s in segs) if (s.k != "lum" && s.k != "ciel") fin = Mathf.Max(fin, s.b);
            float outPt = MontageJson.A(doc, "outPt") ? F(doc, "outPt") : fin;
            if (outPt <= inPt + 0.05f) outPt = Mathf.Max(fin, inPt + 0.05f);
            bool eclairage = segs.Exists(s => s.k == "lum" || s.k == "ciel" && MontageJson.Booleen(s.x, "eclaire", true));
            bool ciels = segs.Exists(s => s.k == "ciel");
            int nGaussiennes = Mathf.Clamp(segs.Count(s => s.k == "4d" || s.k == "3d"), 1, 4);

            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            RenderSettings.skybox = null;
            RenderSettings.fog = false;
            var racine = new GameObject("Montage " + nom);
            var tl = racine.AddComponent<MontageTimeline>();
            tl.inPt = inPt; tl.outPt = outPt; tl.temps = inPt;
            tl.racineProjet = Path.GetFullPath(".");
            tl.piloterAmbiante = eclairage;
            racine.AddComponent<Gaussian4DUnityLights>();
            var modele = ModeleGaussiennes(racine.transform);

            // caméra de la vue de départ (vue, sinon cam), champ vertical 50° comme le site
            var vue = MontageJson.Objet(doc, "vue") ?? MontageJson.Objet(doc, "cam");
            var camGo = new GameObject("Camera") { tag = "MainCamera" };
            var cam = camGo.AddComponent<Camera>();
            camGo.AddComponent<AudioListener>();
            cam.fieldOfView = 50; cam.nearClipPlane = 0.05f; cam.farClipPlane = 500;
            cam.clearFlags = CameraClearFlags.SolidColor; cam.backgroundColor = Color.black;
            var vp = Position(V3(MontageJson.Liste(vue, "p"))); var vc = Position(V3(MontageJson.Liste(vue, "c")));
            if (vue == null) { vp = new Vector3(0, 1.6f, 3); vc = new Vector3(0, 1, 0); }
            camGo.transform.position = vp;
            if ((vc - vp).sqrMagnitude > 1e-8f) camGo.transform.rotation = Quaternion.LookRotation(vc - vp, Vector3.up);

            var noms = new HashSet<string>();
            string Unique(string n) { var r = n; int i = 2; while (!noms.Add(r)) r = $"{n} ({i++})"; return r; }
            Color ambCiel = Color.black, ambSol = Color.black; bool hemi = false;
            bool ombresUrp = false;
            foreach (var s in segs)
            {
                string titre = s.k switch { "4d" => "4D", "3d" => "3DGS", "mod" => "Modèle", "son" => "Son", "ciel" => "Ciel", _ => s.g == "ambiante" ? "Ambiante" : "Lumière" };
                var go = new GameObject(Unique($"{titre} · {s.nom ?? s.prod ?? s.imp ?? s.id}"));
                go.transform.SetParent(racine.transform, false);
                var ms = go.AddComponent<MontageSegment>();
                ms.id = s.id; ms.a = s.a; ms.b = s.b; ms.srcA = s.srcA; ms.srcB = s.srcB; ms.ds = s.ds; ms.v = s.v;
                ms.fondus = s.fondus.ToList(); ms.enchainements = s.enchainements.ToList();
                ms.effets = (s.k == "4d" || s.k == "3d") ? s.effets.ToList() : new List<MontageEffet>();
                ms.projette = s.op; ms.recoit = s.or; ms.ombreAR = s.ombreAR;
                ms.regard = s.regard; ms.regardK = s.regardK; ms.regardImage = s.regardImage;
                if (s.k != "son" && s.k != "lum" && s.k != "ciel")
                {
                    go.transform.localPosition = Position(s.pos);
                    go.transform.localRotation = Rotation(s.rot);
                    go.transform.localScale = s.ech;
                }
                switch (s.k)
                {
                    case "4d":
                    case "3d":
                        ms.genre = s.k == "4d" ? MontageSegment.Genre.Video4D : MontageSegment.Genre.Scene3D;
                        ms.eclaire = s.lit ?? false;
                        Gaussiennes(ms, s, rendus, imports, modele, nGaussiennes);
                        break;
                    case "mod":
                        ms.genre = MontageSegment.Genre.Modele;
                        ms.eclaire = (s.lit ?? !s.unlit) && (eclairage || s.lit == true);
                        Modele(ms, s, imports, dossier);
                        break;
                    case "son":
                        ms.genre = MontageSegment.Genre.Son;
                        ms.volume = s.vol; ms.fi = s.fi; ms.fo = s.fo;
                        var x = imports.TryGetValue(s.imp ?? "", out var xi) ? xi as Dictionary<string, object> : null;
                        var clip = Clip(MontageJson.Texte(x, "ogg") ?? MontageJson.Texte(x, "m4a"));
                        if (clip) ms.sources = new[] { Source(go.transform, "Piste", clip) };
                        else Debug.LogWarning($"MONTAGE son absent : {s.imp}");
                        break;
                    case "lum":
                        ms.genre = MontageSegment.Genre.Lumiere;
                        ms.intensite = s.i; ms.douceur = s.douceur;
                        if (s.g == "ambiante")
                        {
                            ms.genre = MontageSegment.Genre.Ambiante;
                            ms.couleur = Couleur(s.couleur); ms.aSol = s.couleurSol != null; ms.couleurSol = s.couleurSol != null ? Couleur(s.couleurSol) : ms.couleur;
                            if (s.a <= inPt && inPt < s.b) { ambCiel += ms.couleur.linear * s.i; ambSol += ms.couleurSol.linear * s.i; hemi |= ms.aSol; }
                            break;
                        }
                        if (s.g != "point" && s.g != "spot" && s.g != "soleil") { Debug.LogWarning($"MONTAGE lumière inconnue « {s.g} » ignorée"); break; }
                        ms.genre = MontageSegment.Genre.Lumiere;
                        var l = go.AddComponent<Light>();
                        ms.lumiere = l;
                        l.type = s.g == "soleil" ? LightType.Directional : s.g == "point" ? LightType.Point : LightType.Spot;
                        l.color = Couleur(s.couleur);
                        l.intensity = s.i;
                        l.range = s.portee > 0 ? s.portee : 1000;
                        if (l.type == LightType.Spot) { l.spotAngle = 2 * s.angle; l.innerSpotAngle = 2 * s.angle * (1 - s.penombre); }
                        l.shadows = s.ombres ? (s.douceur > 0 ? LightShadows.Soft : LightShadows.Hard) : LightShadows.None;
                        l.shadowStrength = 1;
                        ombresUrp |= s.ombres;
                        go.transform.localPosition = l.type == LightType.Directional ? Vector3.zero : Position(s.pos);
                        var dir = Direction(s.rot);
                        go.transform.localRotation = Quaternion.LookRotation(dir, Mathf.Abs(dir.y) > 0.99f ? Vector3.forward : Vector3.up);
                        break;
                    case "ciel":
                        Ciel(ms, s);
                        break;
                }
            }
            if (ciels)
            {
                // ciel : composant de la racine, matériau de la scène (état au début), caméra en fond « Skybox »
                var mc = racine.AddComponent<MontageCiel>();
                mc.fond = cam.backgroundColor;
                mc.materiau = MateriauCiel(dossier);
                var tous = racine.GetComponentsInChildren<MontageSegment>(true);
                MontageCiel.Regler(mc.materiau, tous, inPt, mc.fond);
                EditorUtility.SetDirty(mc.materiau);
                MontageCiel.Lumieres(tous, inPt);
                if (MontageCiel.Ambiante(tous, inPt, out var cc, out var cs))
                {
                    ambCiel += cc; ambSol += cs; hemi = true;
                }
                RenderSettings.skybox = mc.materiau;
                cam.clearFlags = CameraClearFlags.Skybox;
                ombresUrp |= tous.Any(m => m.genre == MontageSegment.Genre.Ciel && m.lumiere && m.lumiere.shadows != LightShadows.None);
            }
            if (eclairage) MontageTimeline.AppliquerAmbiante(ambCiel, hemi ? ambSol : (Color?)null);
            else { RenderSettings.ambientMode = AmbientMode.Flat; RenderSettings.ambientLight = new Color(0.2f, 0.2f, 0.2f); }
            VerifierOmbres(ombresUrp);
            var chemin = $"{dossier}/{Slug(nom)}.unity";
            EditorSceneManager.SaveScene(scene, chemin);
            AssetDatabase.SaveAssets();
            return chemin;
        }

        // ciel du site (ciel.js : réglage absent = 0, comme Number(x) || 0 du site ; lum et vitN absents = 1) : réglages du segment ; Light directionnelle si le ciel a un astre
        static void Ciel(MontageSegment ms, Seg s)
        {
            var x = s.x;
            ms.genre = MontageSegment.Genre.Ciel;
            var C = CielsMontage.De(s.g);
            if (s.g == null || !CielsMontage.Ciels.ContainsKey(s.g)) Debug.LogWarning($"MONTAGE ciel inconnu « {s.g} » : « bleu », comme le site");
            ms.ciel = s.g != null && CielsMontage.Ciels.ContainsKey(s.g) ? s.g : "bleu";
            ms.cielLum = F(x, "lum", 1); if (ms.cielLum == 0) ms.cielLum = 1;        // Number(s.lum) || 1
            ms.cielRot = F(x, "rot");
            ms.nuages = Mathf.Clamp01(F(x, "nuages"));
            ms.vitN = F(x, "vitN", 1);
            ms.brume = Mathf.Clamp01(F(x, "brume"));
            ms.etoiles = Mathf.Max(0, F(x, "etoiles"));
            ms.teinte = CielsMontage.Hex(MontageJson.Texte(x, "teinte"), Color.white);
            ms.cielEclaire = MontageJson.Booleen(x, "eclaire", true);
            // réglages de lumière (20/12/2026) : absents ou null = comportement du ciel
            ms.astreI = MontageJson.A(x, "astreI") ? Mathf.Max(0, F(x, "astreI", 1)) : 1;
            ms.ambI = MontageJson.A(x, "ambI") ? Mathf.Max(0, F(x, "ambI", 1)) : 1;
            ms.douceurCiel = MontageJson.A(x, "douceur") ? Mathf.Clamp01(F(x, "douceur")) : -1;
            ms.ombresCiel = MontageJson.A(x, "ombres") ? (MontageJson.Booleen(x, "ombres", true) ? MontageSegment.Auto.Oui : MontageSegment.Auto.Non) : MontageSegment.Auto.Automatique;
            ms.hauteurReglee = MontageJson.A(x, "hauteur");
            ms.hauteur = ms.hauteurReglee ? F(x, "hauteur") : C.astre.e;
            ms.intensite = 1;
            if (!C.aAstre || C.astre.i <= 0) return;
            var l = ms.gameObject.AddComponent<Light>();
            l.type = LightType.Directional;
            l.shadowStrength = 1;
            ms.lumiere = l;
            ms.transform.localPosition = Vector3.zero;
        }

        /// <summary>Matériau de ciel du montage (Assets/…/Ciel.mat), recréé à chaque import.</summary>
        static Material MateriauCiel(string dossier)
        {
            var shader = AssetDatabase.LoadAssetAtPath<Shader>($"{Pkg}/Shaders/CielMontage.shader");
            if (!shader) throw new Exception($"shader de ciel introuvable : {Pkg}/Shaders/CielMontage.shader");
            var chemin = $"{dossier}/Ciel.mat";
            var m = AssetDatabase.LoadAssetAtPath<Material>(chemin);
            if (m) { m.shader = shader; return m; }
            m = new Material(shader) { name = "Ciel" };
            AssetDatabase.CreateAsset(m, chemin);
            return m;
        }

        // modèle des lecteurs de séquences (désactivé) : rendu des gaussiennes du package, réglé comme celui de l'application
        internal static Gaussian4DSplatRenderer ModeleGaussiennes(Transform parent)
        {
            var go = new GameObject("ModeleGaussiennes");
            go.transform.SetParent(parent, false);
            go.SetActive(false);
            var r = go.AddComponent<Gaussian4DSplatRenderer>();
            r.m_ShaderSplats = AssetDatabase.LoadAssetAtPath<Shader>($"{Pkg}/Shaders/RenderGaussianSplats.shader");
            r.m_ShaderComposite = AssetDatabase.LoadAssetAtPath<Shader>($"{Pkg}/Shaders/Gaussian4DComposite.shader");
            r.m_ShaderDebugPoints = AssetDatabase.LoadAssetAtPath<Shader>($"{Pkg}/Shaders/GaussianDebugRenderPoints.shader");
            r.m_ShaderDebugBoxes = AssetDatabase.LoadAssetAtPath<Shader>($"{Pkg}/Shaders/GaussianDebugRenderBoxes.shader");
            r.m_CSSplatUtilities = AssetDatabase.LoadAssetAtPath<ComputeShader>($"{Pkg}/Shaders/Splat4DUtilities.compute");
            r.m_ShaderOmbreUrp = AssetDatabase.LoadAssetAtPath<Shader>($"{Pkg}/Shaders/GaussiennesOmbreURP.shader");
            r.m_Is4D = 1; r.m_TemporalCutoff = 0; r.m_MinSplatOpacity = 0;
            var p = go.AddComponent<Gaussian4DPlayer>();
            p.temporalDataAsset = null; p.duration = 1; p.temporalCutoff = 0;
            return r;
        }

        static void Gaussiennes(MontageSegment ms, Seg s, Dictionary<string, object> rendus, Dictionary<string, object> imports, Gaussian4DSplatRenderer modele, int n)
        {
            var g = new GameObject("Gaussiennes");
            g.transform.SetParent(ms.transform, false);
            g.transform.localRotation = Quaternion.AngleAxis(180, Vector3.right);   // voir l'en-tête : −I = Rx(180°)·retournement x
            var pl = g.AddComponent<Gaussian4DSequencePlayer>();
            pl.template = modele;
            pl.userAgent = UserAgent;
            pl.loop = false; pl.mirrorX = true;
            pl.feetOnFloor = false; pl.centerOnOrigin = false; pl.centerOnPivot = true;
            pl.keepDownloads = true;
            pl.memoryBudgetMB = Mathf.Max(250, 2000f / n);
            ms.lecteur = pl;
            ms.titre = s.prod ?? s.imp;
            var rd = rendus.TryGetValue(s.prod ?? "", out var ro) ? ro as Dictionary<string, object> : null;
            if (s.k == "3d")
            {
                string url = null; object cadrage = null, colo = null;
                var x = imports.TryGetValue(s.imp ?? "", out var xo) ? xo as Dictionary<string, object> : null;
                if (x != null && MontageJson.Texte(x, "k") == "3d") url = MontageJson.Texte(x, "scene");
                if (url == null && rd != null && MontageJson.Texte(rd, "k") == "3d")
                {
                    var scenes = MontageJson.Objet(rd, "scenes");
                    if (scenes != null) { if (s.ply != null && scenes.TryGetValue(s.ply, out var u)) url = u as string; else foreach (var kv in scenes) { url = kv.Value as string; break; } }
                    rd.TryGetValue("cadrage", out cadrage); rd.TryGetValue("colorimetrie", out colo);
                }
                if (url == null) { Debug.LogWarning($"MONTAGE scène 3DGS absente : {s.prod ?? s.imp}"); return; }
                ms.total = 1; ms.fps = 30;
                ms.sequences = new[] { new Gaussian4DSequencePlayer.SequenceInfo { url = url, format = Format(url), premiere = 0, images = 1 } };
                ms.cadrageJson = cadrage is Dictionary<string, object> ? MontageJson.Ecrire(cadrage) : "";
                ms.colorimetrieJson = colo is Dictionary<string, object> ? MontageJson.Ecrire(colo) : "";
                ms.suppressionsJson = rd != null ? Suppressions(rd) : "";
                return;
            }
            if (rd == null || MontageJson.Texte(rd, "k") != "4d") { Debug.LogWarning($"MONTAGE rendu 4DGS absent : {s.prod}"); return; }
            var man = MontageJson.Lire(File.ReadAllText(MontageJson.Texte(rd, "manifeste")));
            var parts = MontageJson.Liste(man, "segments");
            var liens = MontageJson.Objet(rd, "sequences");
            var rigs = MontageJson.Objet(rd, "rig");
            int f0 = (int)MontageJson.Nombre(man, "first_frame");
            var seqs = new List<Gaussian4DSequencePlayer.SequenceInfo>();
            foreach (var q in parts ?? new List<object>())
            {
                var fichier = MontageJson.Texte(q, "file");
                if (fichier == null || liens == null || !liens.TryGetValue(fichier, out var u) || u is not string url) { Debug.LogWarning($"MONTAGE séquence absente {fichier} ({s.prod})"); return; }
                int ff = (int)MontageJson.Nombre(q, "first_frame");
                seqs.Add(new Gaussian4DSequencePlayer.SequenceInfo
                {
                    url = url, format = Format(url), premiere = ff - f0, images = (int)MontageJson.Nombre(q, "n_frames"),
                    trainPremiere = (int)MontageJson.Nombre(q, "train_first_frame", ff) - f0, trainImages = (int)MontageJson.Nombre(q, "train_n_frames"),
                    rig = rigs != null && rigs.TryGetValue(fichier, out var rr) && rr is string rs ? rs : "",
                    nom = fichier,
                });
            }
            ms.sequences = seqs.ToArray();
            ms.total = (int)MontageJson.Nombre(man, "n_frames");
            ms.fps = (float)MontageJson.Nombre(man, "fps", 30); if (ms.fps <= 0) ms.fps = 30;
            ms.cadrageJson = rd.TryGetValue("cadrage", out var cd) && cd is Dictionary<string, object> ? MontageJson.Ecrire(cd) : "";
            ms.colorimetrieJson = rd.TryGetValue("colorimetrie", out var cl) && cl is Dictionary<string, object> ? MontageJson.Ecrire(cl) : "";
            ms.suppressionsJson = Suppressions(rd);
            var sq = MontageJson.Texte(rd, "squelette");
            if (!string.IsNullOrEmpty(sq)) ms.squelette = AssetDatabase.LoadAssetAtPath<TextAsset>(sq);
            if (s.regard && !ms.squelette) Debug.LogWarning($"MONTAGE regard caméra sans squelette : {s.prod}");
            // pistes son du rendu, calées sur la première image de la prise
            ms.decalageSon = (float)(f0 / Math.Max(1, MontageJson.Nombre(man, "fps", 30)));
            var sources = new List<AudioSource>();
            if (s.son)
                foreach (var so in MontageJson.Liste(rd, "sons") ?? new List<object>())
                {
                    var clip = Clip(MontageJson.Texte(so, "ogg") ?? MontageJson.Texte(so, "m4a"));
                    if (clip) sources.Add(Source(ms.transform, "Son " + clip.name, clip));
                }
            ms.sources = sources.ToArray();
        }

        // liste de suppressions de gaussiennes du rendu (12/12/2026) : fichier local (copie téléchargée ou de l'archive),
        // gardée telle quelle dans le segment (comme la colorimétrie) ; absente ou illisible : aucune
        static string Suppressions(Dictionary<string, object> rd)
        {
            var c = MontageJson.Texte(rd, "suppressions");
            if (string.IsNullOrEmpty(c) || !File.Exists(c)) return "";
            try { var t = File.ReadAllText(c); return GaussianSplatting4D.Runtime.Utils.GaussianRemovals.Parse(t) != null ? t : ""; }
            catch (Exception) { return ""; }
        }

        static string Format(string url) => Path.GetExtension((url ?? "").Split('?')[0]).ToLowerInvariant() == ".trgz" ? "trgz" : "ftgsz";

        static AudioClip Clip(string chemin) => string.IsNullOrEmpty(chemin) ? null : AssetDatabase.LoadAssetAtPath<AudioClip>(chemin);

        static AudioSource Source(Transform parent, string nom, AudioClip clip)
        {
            var go = new GameObject(nom);
            go.transform.SetParent(parent, false);
            var a = go.AddComponent<AudioSource>();
            a.clip = clip; a.playOnAwake = false; a.spatialBlend = 0; a.loop = false;
            return a;
        }

        static void Modele(MontageSegment ms, Seg s, Dictionary<string, object> imports, string dossier)
        {
            var x = imports.TryGetValue(s.imp ?? "", out var xo) ? xo as Dictionary<string, object> : null;
            var glb = x != null && MontageJson.Texte(x, "k") == "mod" ? MontageJson.Texte(x, "glb") : null;
            var prefab = glb != null ? AssetDatabase.LoadAssetAtPath<GameObject>(glb) : null;
            if (!prefab) { Debug.LogWarning($"MONTAGE modèle absent ou illisible : {s.imp} ({glb})"); return; }
            // objet intermédiaire tourné de Ry(180°) (voir l'en-tête : M·diag(−1, 1, 1) = Ry(180°)) ; la transformation de la
            // racine du GLB importé (nœud racine du glTF : rotation, échelle) reste intacte
            var glbGo = new GameObject("GLB");
            glbGo.transform.SetParent(ms.transform, false);
            glbGo.transform.localRotation = Quaternion.AngleAxis(180, Vector3.up);
            var inst = (GameObject)PrefabUtility.InstantiatePrefab(prefab, glbGo.transform);
            ms.contenu = glbGo;
            foreach (var r in inst.GetComponentsInChildren<Renderer>(true))
            {
                r.shadowCastingMode = s.op ? ShadowCastingMode.On : ShadowCastingMode.Off;
                r.receiveShadows = ms.eclaire && s.or;
                // non éclairé (comme le site) : copie Unlit d'URP des matériaux glTFast (couleur et texture de base, ou
                // émission pour les modèles « tout en émission ») ; éclairé : matériaux PBR de glTFast pour URP
                if (!ms.eclaire)
                    r.sharedMaterials = r.sharedMaterials.Select(m => m ? Unlit(m, $"{dossier}/materiaux_unlit/{Path.GetFileNameWithoutExtension(glb)}") : m).ToArray();
            }
        }

        static readonly int kBaseTex = Shader.PropertyToID("baseColorTexture"), kBaseFac = Shader.PropertyToID("baseColorFactor"),
            kEmTex = Shader.PropertyToID("emissiveTexture"), kEmFac = Shader.PropertyToID("emissiveFactor");

        // dossier connu de l'AssetDatabase (créé dossier par dossier)
        static void DossierAsset(string chemin)
        {
            if (AssetDatabase.IsValidFolder(chemin)) return;
            var parent = Path.GetDirectoryName(chemin).Replace('\\', '/');
            DossierAsset(parent);
            AssetDatabase.CreateFolder(parent, Path.GetFileName(chemin));
        }

        static Material Unlit(Material src, string dossierMat)
        {
            DossierAsset(dossierMat);
            // un fichier par matériau source (nom du matériau glTF, peut être vide ou répété : identifiant local en suffixe)
            AssetDatabase.TryGetGUIDAndLocalFileIdentifier(src, out _, out long idLocal);
            var nomMat = string.IsNullOrEmpty(src.name) ? "materiau" : Propre(src.name);
            var chemin = $"{dossierMat}/{nomMat}_{(ulong)idLocal:x}.mat";
            var deja = AssetDatabase.LoadAssetAtPath<Material>(chemin);
            if (deja) return deja;
            var m = new Material(Shader.Find("Universal Render Pipeline/Unlit")) { name = src.name };
            Texture tex = src.HasProperty(kBaseTex) ? src.GetTexture(kBaseTex) : src.HasProperty("_BaseMap") ? src.GetTexture("_BaseMap") : null;
            Color c = src.HasProperty(kBaseFac) ? (Color)src.GetVector(kBaseFac) : src.HasProperty("_BaseColor") ? src.GetColor("_BaseColor") : Color.white;   // sRGB
            Vector4 st = src.HasProperty("baseColorTexture_ST") ? src.GetVector("baseColorTexture_ST") : new Vector4(1, 1, 0, 0);
            Color em = src.HasProperty(kEmFac) ? src.GetColor(kEmFac) : Color.black;                  // linéaire (glTF)
            Texture emTex = src.HasProperty(kEmTex) ? src.GetTexture(kEmTex) : null;
            bool baseNoire = Mathf.Max(c.r, c.g, c.b) < 0.01f || tex == null;
            if (baseNoire && Mathf.Max(em.r, em.g, em.b) > 0.01f && (emTex != null || tex == null))
            {
                tex = emTex;
                st = src.HasProperty("emissiveTexture_ST") ? src.GetVector("emissiveTexture_ST") : new Vector4(1, 1, 0, 0);
                var eg = em.gamma; c = new Color(eg.r, eg.g, eg.b, c.a);
            }
            if (st.x == 0 && st.y == 0) st = new Vector4(1, 1, 0, 0);
            m.SetTexture("_BaseMap", tex ? tex : Texture2D.whiteTexture);
            m.SetTextureScale("_BaseMap", new Vector2(st.x, st.y));
            m.SetTextureOffset("_BaseMap", new Vector2(st.z, st.w));
            m.SetColor("_BaseColor", c);
            bool transparent = src.renderQueue >= (int)RenderQueue.Transparent || src.IsKeywordEnabled("_SURFACE_TYPE_TRANSPARENT");
            if (transparent) MontageSegment.Transparent(m);
            if (src.IsKeywordEnabled("_ALPHATEST_ON") || (src.HasProperty("_AlphaClip") && src.GetFloat("_AlphaClip") > 0.5f))
            {
                m.SetFloat("_AlphaClip", 1); m.EnableKeyword("_ALPHATEST_ON");
                m.SetFloat("_Cutoff", src.HasProperty("alphaCutoff") ? src.GetFloat("alphaCutoff") : 0.5f);
            }
            if (src.HasProperty("_Cull")) m.SetFloat("_Cull", src.GetFloat("_Cull"));
            AssetDatabase.CreateAsset(m, chemin);
            return m;
        }

        // ---- asset URP de l'export (étape 2) : l'asset du projet (Assets/Etape0/Pipeline.asset, celui de l'APK Quest) n'est
        // plus modifié ; Assets/ITHACA/ExportURP.asset en est une copie avec les ombres des lumières additionnelles, les
        // ombres douces et 8 lumières par objet. Les scènes importées l'utilisent quand on le choisit (menu « ITHACA ▸
        // Utiliser l'asset URP de l'export », réglage de tout le projet) ; sinon l'importeur avertit si l'asset actif n'a
        // pas les ombres des lumières additionnelles.
        public const string AssetExport = "Assets/ITHACA/ExportURP.asset";
        public static string avertissement;

        static int Propriete(Object a, string nom) { var p = new SerializedObject(a).FindProperty(nom); return p != null ? p.intValue : -1; }

        public static RenderPipelineAsset PipelineExport()
        {
            var a = AssetDatabase.LoadAssetAtPath<RenderPipelineAsset>(AssetExport);
            if (!a)
            {
                var src = GraphicsSettings.defaultRenderPipeline;
                if (!src) return null;
                a = Object.Instantiate(src);
                a.name = "ExportURP";
                DossierAsset(Path.GetDirectoryName(AssetExport).Replace('\\', '/'));
                AssetDatabase.CreateAsset(a, AssetExport);
            }
            var so = new SerializedObject(a);
            void Regler(string p, int v) { var x = so.FindProperty(p); if (x != null) x.intValue = v; }
            Regler("m_AdditionalLightsPerObjectLimit", 8);
            Regler("m_MainLightShadowsSupported", 1);
            Regler("m_AdditionalLightShadowsSupported", 1);
            Regler("m_SoftShadowsSupported", 1);
            if (so.ApplyModifiedPropertiesWithoutUndo()) EditorUtility.SetDirty(a);
            AssetDatabase.SaveAssets();
            return a;
        }

        static void VerifierOmbres(bool ombres)
        {
            avertissement = null;
            PipelineExport();
            var actif = GraphicsSettings.currentRenderPipeline;
            if (!ombres || !actif || Propriete(actif, "m_AdditionalLightShadowsSupported") == 1) return;
            avertissement = $"L'asset URP actif ({actif.name}) n'a pas les ombres des lumières additionnelles : les spots et ponctuelles du montage n'auront pas d'ombre URP. Menu « ITHACA ▸ Utiliser l'asset URP de l'export » ({AssetExport}).";
            Debug.LogWarning("MONTAGE " + avertissement);
        }

        [MenuItem("ITHACA/Utiliser l'asset URP de l'export")]
        static void UtiliserPipelineExport()
        {
            if (!EditorUtility.DisplayDialog("Asset URP de l'export", $"{AssetExport} devient l'asset URP de tout le projet (Graphics et tous les niveaux de Quality), constructions comprises. Continuer ?", "Oui", "Non")) return;
            var a = PipelineExport();
            if (!a) return;
            GraphicsSettings.defaultRenderPipeline = a;
            for (int i = 0; i < QualitySettings.names.Length; i++) { QualitySettings.SetQualityLevel(i, false); QualitySettings.renderPipeline = a; }
            AssetDatabase.SaveAssets();
            Debug.Log($"MONTAGE asset URP du projet : {AssetExport}");
        }

        // ---- vérification du repère : même mise en place que MontagePlayer (miroir sur la racine) pour des valeurs au hasard
        public static float VerifierRepere()
        {
            var M = Matrix4x4.Scale(new Vector3(1, 1, -1));
            var rnd = new System.Random(7);
            float R(float a) => (float)(rnd.NextDouble() * 2 - 1) * a;
            float err = 0;
            for (int n = 0; n < 200; n++)
            {
                var p = new Vector3(R(5), R(5), R(5)); var rot = new Vector3(R(180), R(180), R(180)); var sc = new Vector3(0.2f + Math.Abs(R(2)), 0.2f + Math.Abs(R(2)), 0.2f + Math.Abs(R(2)));
                var Rmp = Quaternion.AngleAxis(rot.y, Vector3.up) * Quaternion.AngleAxis(rot.x, Vector3.right) * Quaternion.AngleAxis(rot.z, Vector3.forward);
                var seg = M * Matrix4x4.TRS(p, Rmp, sc);
                var moi = Matrix4x4.TRS(Position(p), Rotation(rot), sc);
                var g1 = seg * Matrix4x4.Rotate(Quaternion.AngleAxis(180, Vector3.forward));
                var g2 = moi * Matrix4x4.Rotate(Quaternion.AngleAxis(180, Vector3.right)) * Matrix4x4.Scale(new Vector3(-1, 1, 1));
                var m1 = seg * Matrix4x4.Scale(new Vector3(-1, 1, 1));
                var m2 = moi * Matrix4x4.Rotate(Quaternion.AngleAxis(180, Vector3.up));
                for (int i = 0; i < 4; i++)
                    for (int j = 0; j < 4; j++)
                        err = Mathf.Max(err, Mathf.Abs(g1[i, j] - g2[i, j]), Mathf.Abs(m1[i, j] - m2[i, j]));
                // lumière : direction du site dans le repère miroir = direction Unity
                var d1 = (Vector3)(M * (Quaternion.AngleAxis(rot.y, Vector3.up) * Quaternion.AngleAxis(rot.x, Vector3.right) * new Vector3(0, 0, -1)));
                err = Mathf.Max(err, (d1.normalized - Direction(new Vector3(rot.x, rot.y, 0))).magnitude);
            }
            Debug.Log($"REPERE écart maximal avec la mise en place de MontagePlayer : {err:E2}");
            return err;
        }

        // ---- essai en ligne de commande
        // Unity -batchmode -projectPath … -executeMethod GaussianSplatting4D.Editor.MontageImporter.Essai
        //   -jeton <code> [-partage-fichier <réponse du site déjà téléchargée>] [-captures 2,10] [-sortie TestOutput]
        //   [-sans-capture]
        public static void Essai()
        {
            try
            {
                var args = Environment.GetCommandLineArgs();
                string Arg(string nom, string defaut = null) { int i = Array.IndexOf(args, nom); return i >= 0 && i + 1 < args.Length ? args[i + 1] : defaut; }
                if (VerifierRepere() > 1e-4f) throw new Exception("repère : écart avec MontagePlayer");
                var fichier = Arg("-partage-fichier");
                var scene = Importer(Arg("-jeton"), false, fichier != null ? File.ReadAllText(fichier) : null);
                // aucun lien distant restant
                var dossier = Path.GetDirectoryName(scene).Replace('\\', '/');
                var local = File.ReadAllText($"{dossier}/partage.json");
                int distants = Regex.Matches(local, "\"https?://").Count;
                Debug.Log($"MONTAGE liens distants restants dans le partage local : {distants}");
                if (distants > 0) throw new Exception("liens distants restants");
                if (Array.IndexOf(args, "-sans-capture") >= 0) { EditorApplication.Exit(0); return; }
                MontageCaptureEssai.Lancer(scene, Arg("-captures", "2,10"), Path.GetFullPath(Arg("-sortie", "TestOutput")));
            }
            catch (Exception e) { Debug.LogError("MONTAGE essai : échec : " + e); EditorApplication.Exit(1); }
        }

        // reconstruction de la scène depuis les fichiers déjà téléchargés (sans le site) :
        // -executeMethod GaussianSplatting4D.Editor.MontageImporter.Reconstruire -dossier Assets/ITHACA/Montages/<nom>
        public static void Reconstruire()
        {
            try
            {
                var args = Environment.GetCommandLineArgs();
                int i = Array.IndexOf(args, "-dossier");
                var scene = ConstruireScene(args[i + 1]);
                Debug.Log("MONTAGE scène reconstruite : " + scene);
                i = Array.IndexOf(args, "-captures");
                if (i >= 0) { int s = Array.IndexOf(args, "-sortie"); MontageCaptureEssai.Lancer(scene, args[i + 1], Path.GetFullPath(s >= 0 ? args[s + 1] : "TestOutput")); }
                else EditorApplication.Exit(0);
            }
            catch (Exception e) { Debug.LogError("MONTAGE reconstruction : échec : " + e); EditorApplication.Exit(1); }
        }
    }
}
