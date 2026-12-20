// SPDX-License-Identifier: MIT
// Ciels des montages « Mes Montages » dans Unity (20/12/2026, export Unity des ciels) : portage de
// orchestrateur/site/montages/ciel.js et des fonctions cielA / lumieresA de scene.js.
//   - segments « ciel » du site { k: "ciel", g, nom, a, b, p, lum, rot, nuages, vitN, brume, etoiles, teinte, eclaire } →
//     MontageSegment de genre Ciel (réglages dans le segment, fondus et fondus enchaînés comme les autres segments) ;
//   - ciels présents à t (cielA) : segments Ciel visibles (étendue des fondus enchaînés comprise), op = opacité linéaire
//     des fondus (etatEffets), triés par début ; les deux plus récents sont dessinés (skybox « ITHACA/Ciel Montage ») ;
//     le second apparaît pendant le chevauchement (passage d'un ciel à l'autre) ;
//   - lumières du ciel (lumieresCiel) : seul le ciel le plus récent éclaire (s'il a « eclaire ») : ambiante ciel → sol
//     (ajoutée aux segments « ambiante », MontageTimeline.Ambiante) et soleil ou lune = Light directionnelle du segment,
//     direction (rx = −e, ry = az + rot) avec la convention des lumières « soleil » de l'importeur, ombres si nuages < 0,85,
//     douceur 0,2 + 0,6 × nuages, intensité astre × (1 − 0,75 × nuages), ambiante × (1 + 0,25 × nuages) ; réglages de
//     lumière du segment (20/12/2026) : astreI, ambI (× intensités), douceur, ombres (automatiques si absents), hauteur
//     (remplace la hauteur du ciel pour la lumière ET l'astre dessiné) ; la Light est
//     décrite aux gaussiennes « éclairées » par Gaussian4DUnityLights comme les autres lumières importées.
// Composant de la racine du montage (à côté de MontageTimeline, qui l'appelle à chaque image : édition, Play,
// construction). Le matériau de la scène (asset Ciel.mat du montage, état au début) n'est jamais modifié : une copie
// non enregistrée est réglée à chaque image et mise dans RenderSettings.skybox ; l'asset revient à l'état neutre
// (enregistrement de la scène, arrêt).
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace GaussianSplatting4D.Runtime
{
    /// <summary>Les 12 ciels du site (CIELS de ciel.js, mêmes valeurs).</summary>
    public static class CielsMontage
    {
        public struct Astre
        {
            public bool lune;
            public float e, az, t, g, i;          // hauteur, direction (degrés, convention des lumières : ry), taille (degrés), éclat, intensité
            public string c;
        }

        public class Ciel
        {
            public bool jour;
            public string haut, hor, sol;
            public bool aAstre;
            public Astre astre;
            public float nuages, brume, etoiles, voie, aurore;
            public string nuagesC, ombreN;      // null : défaut du site (jour / nuit)
            public string ambC, ambSol;
            public float ambI;
        }

        static Ciel J(string haut, string hor, string sol, string k, float e, float az, string c, float t, float g, float i,
                      float nuages, float brume, string ambC, float ambI, string ambSol, string nuagesC = null, string ombreN = null) =>
            new Ciel
            {
                jour = true, haut = haut, hor = hor, sol = sol, aAstre = true,
                astre = new Astre { lune = k == "lune", e = e, az = az, c = c, t = t, g = g, i = i },
                nuages = nuages, brume = brume, nuagesC = nuagesC, ombreN = ombreN, ambC = ambC, ambI = ambI, ambSol = ambSol,
            };

        public static readonly Dictionary<string, Ciel> Ciels = new()
        {
            ["bleu"] = J("#3f78c8", "#b9d4ee", "#6d6a63", "soleil", 52, 35, "#fff6e6", 0.9f, 0.9f, 1.1f, 0.05f, 0.15f, "#c4d8ff", 0.55f, "#8a7b68"),
            ["nuageux"] = J("#4a80c4", "#c3d6ea", "#6d6a63", "soleil", 45, 40, "#fff3df", 0.9f, 0.8f, 1f, 0.42f, 0.2f, "#c8d6ea", 0.6f, "#857866"),
            ["couvert"] = J("#8e98a4", "#c4c8cc", "#5c5c5a", "soleil", 40, 30, "#f2f2f0", 0f, 0.15f, 0.35f, 0.92f, 0.45f, "#cfd3d8", 0.75f, "#6c6a66", "#c9ccd0", "#7c838c"),
            ["orage"] = J("#3a414c", "#6f7680", "#2e2f31", "soleil", 35, 30, "#d8dde4", 0f, 0.05f, 0.15f, 0.97f, 0.55f, "#7d8794", 0.5f, "#33322f", "#6e757e", "#2a2e35"),
            ["brume"] = J("#9fb4c8", "#e3e6e6", "#8a8d8a", "soleil", 14, 80, "#fff1d6", 1.1f, 0.6f, 0.6f, 0.15f, 0.95f, "#dfe4e8", 0.65f, "#90918c"),
            ["zenith"] = J("#2462c0", "#a7c9ee", "#7a7466", "soleil", 78, 10, "#fffaf0", 0.8f, 1f, 1.25f, 0.12f, 0.1f, "#bcd4ff", 0.6f, "#958670"),
            ["aube"] = J("#36508c", "#f4b8a0", "#4b3f3f", "soleil", 3, 95, "#ffc894", 1.3f, 1.2f, 0.75f, 0.25f, 0.4f, "#a5a6d6", 0.4f, "#4d3a36", "#ffd2c0", "#6a5a78"),
            ["couchant"] = J("#2b3a78", "#ff9a52", "#3e2c26", "soleil", 4, 255, "#ffae5e", 1.4f, 1.4f, 1.2f, 0.3f, 0.35f, "#7f8fd0", 0.42f, "#4a2f25", "#ffb37a", "#5d3a5c"),
            ["etoiles"] = new Ciel { jour = false, haut = "#03060f", hor = "#101c33", sol = "#05070b", etoiles = 1, brume = 0.1f, ambC = "#2c3f73", ambI = 0.22f, ambSol = "#0d1018" },
            ["lune"] = new Ciel
            {
                jour = false, haut = "#060c1c", hor = "#1c2a46", sol = "#07090d", aAstre = true,
                astre = new Astre { lune = true, e = 34, az = 210, c = "#e8eefc", t = 1.6f, g = 0.5f, i = 0.35f },
                etoiles = 0.55f, nuages = 0.12f, nuagesC = "#3b4660", ombreN = "#121826", brume = 0.12f, ambC = "#3a4f86", ambI = 0.3f, ambSol = "#10141d",
            },
            ["voielactee"] = new Ciel { jour = false, haut = "#02040b", hor = "#0c1426", sol = "#04050a", etoiles = 1, voie = 1, brume = 0.08f, ambC = "#26365f", ambI = 0.2f, ambSol = "#0b0e15" },
            ["aurore"] = new Ciel { jour = false, haut = "#020812", hor = "#0b1b2a", sol = "#04070a", etoiles = 0.8f, aurore = 1, brume = 0.08f, ambC = "#2b5a58", ambI = 0.25f, ambSol = "#0a1210" },
        };

        /// <summary>Ordre de la bibliothèque du site (NOMS_CIELS).</summary>
        public static readonly string[] Noms = { "bleu", "nuageux", "couvert", "orage", "brume", "zenith", "aube", "couchant", "etoiles", "lune", "voielactee", "aurore" };

        /// <summary>Ciel d'un genre ; inconnu : « bleu » (comme le site).</summary>
        public static Ciel De(string g) => g != null && Ciels.TryGetValue(g, out var c) ? c : Ciels["bleu"];

        /// <summary>Couleur #rrggbb (sRGB, comme la saisit le site) ; illisible : défaut.</summary>
        public static Color Hex(string h, Color defaut) => !string.IsNullOrEmpty(h) && ColorUtility.TryParseHtmlString(h, out var c) ? c : defaut;

        /// <summary>sRGB → linéaire exact (THREE.Color.set : SRGBToLinear).</summary>
        public static float Lin(float c) => c < 0.04045f ? c * 0.0773993808f : Mathf.Pow(c * 0.9478672986f + 0.0521327014f, 2.4f);
        public static Color Lin(Color c) => new Color(Lin(c.r), Lin(c.g), Lin(c.b), c.a);
        public static float Srgb(float c) => c < 0.0031308f ? c * 12.92f : 1.055f * Mathf.Pow(c, 0.41666f) - 0.055f;
        /// <summary>Linéaire → sRGB, borné comme getHexString (couleur d'une Light ou de l'ambiante).</summary>
        public static Color Srgb(Color c) => new Color(Srgb(Mathf.Clamp01(c.r)), Srgb(Mathf.Clamp01(c.g)), Srgb(Mathf.Clamp01(c.b)), 1);

        /// <summary>Direction visée d'une lumière du site ((0, 0, −1) tournée YXZ par rx, ry), dans Unity : même formule que
        /// l'importeur des lumières « soleil » (MontageImporter.Direction).</summary>
        public static Vector3 DirectionLumiere(float rx, float ry) => SiteVersUnity(Quaternion.AngleAxis(ry, Vector3.up) * Quaternion.AngleAxis(rx, Vector3.right) * new Vector3(0, 0, -1)).normalized;

        /// <summary>Direction VERS l'astre dans le repère du site (dirAstre de ciel.js).</summary>
        public static Vector3 DirectionAstreSite(float e, float az) => -(Quaternion.AngleAxis(az, Vector3.up) * Quaternion.AngleAxis(-e, Vector3.right) * new Vector3(0, 0, -1));

        public static Vector3 SiteVersUnity(Vector3 p) => new Vector3(p.x, p.y, -p.z);
    }

    [AddComponentMenu("ITHACA/Montage Ciel")]
    [DisallowMultipleComponent]
    [ExecuteAlways]
    public class MontageCiel : MonoBehaviour
    {
        [Tooltip("Matériau de ciel de la scène (skybox « ITHACA/Ciel Montage », état au début du montage) ; jamais modifié en lecture")]
        public Material materiau;
        [Tooltip("Couleur du fond sans ciel (fondus du ciel) ; le site : fond de la page")]
        public Color fond = Color.black;
        [Tooltip("Ciel masqué (AR : image de la caméra derrière) ; les lumières du ciel restent")]
        public bool masque;

        Material m_Copie;

        /// <summary>Ciel présent à t (cielA) : segment et opacité des fondus.</summary>
        public struct Present
        {
            public MontageSegment seg;
            public float op;
            public int rang;                    // ordre dans la scène (tri stable, comme Array.sort du site)
        }

        /// <summary>Ciels présents à t, du plus ancien au plus récent (cielA de scene.js).</summary>
        public static List<Present> Presents(IReadOnlyList<MontageSegment> segs, float t, List<Present> res = null)
        {
            res ??= new List<Present>();
            res.Clear();
            foreach (var s in segs)
                if (s && s.genre == MontageSegment.Genre.Ciel && s.isActiveAndEnabled && s.Visible(t))
                    res.Add(new Present { seg = s, op = s.Opacite(t, true), rang = res.Count });
            res.Sort((x, y) => x.seg.a != y.seg.a ? x.seg.a.CompareTo(y.seg.a) : x.rang.CompareTo(y.rang));
            return res;
        }

        /// <summary>Calques dessinés (les deux plus récents) et leur opacité (fondus × passage pendant le chevauchement).</summary>
        public static void Calques(List<Present> ls, float t, out Present? a, out float opA, out Present? b, out float opB)
        {
            int n = ls.Count;
            a = null; b = null; opA = 0; opB = 0;
            if (n == 0) return;
            var z0 = ls[Mathf.Max(0, n - 2)];
            a = z0; opA = z0.op;
            if (n < 2) return;
            var z1 = ls[n - 1];
            b = z1;
            float fin = Mathf.Min(z0.seg.b, z1.seg.b);
            opB = z1.op * (fin > z1.seg.a ? Mathf.Clamp01((t - z1.seg.a) / Mathf.Max(0.001f, fin - z1.seg.a)) : 1);
        }

        // ---- matériau
        static readonly string[] kSuffixes = { "A", "B" };
        static readonly int kTemps = Shader.PropertyToID("_Temps"), kFond = Shader.PropertyToID("_Fond");

        /// <summary>Réglages d'un calque du matériau (A ou B) d'après un segment ciel ; op : opacité du calque.</summary>
        public static void Regler(Material m, int calque, MontageSegment z, float op)
        {
            string x = kSuffixes[calque];
            m.SetFloat("_Op" + x, z ? Mathf.Clamp01(op) : 0);
            if (!z) return;
            var C = CielsMontage.De(z.ciel);
            var a = C.astre;
            Vector4 L(string h, Color d) { var c = CielsMontage.Lin(CielsMontage.Hex(h, d)); return new Vector4(c.r, c.g, c.b, 0); }
            m.SetVector("_Haut" + x, L(C.haut, Color.black));
            m.SetVector("_Hor" + x, L(C.hor, Color.black));
            m.SetVector("_Sol" + x, L(C.sol, Color.black));
            m.SetVector("_AstreC" + x, C.aAstre ? L(a.c, Color.black) : Vector4.zero);
            Vector3 d = C.aAstre ? CielsMontage.DirectionAstreSite(Hauteur(z), a.az + z.cielRot) : new Vector3(0, -1, 0);
            m.SetVector("_AstreD" + x, new Vector4(d.x, d.y, d.z, 0));
            m.SetVector("_NuagesC" + x, L(C.nuagesC ?? (C.jour ? "#f4f6f8" : "#2d3548"), Color.white));
            m.SetVector("_OmbreN" + x, L(C.ombreN ?? (C.jour ? "#a9b3c0" : "#11151f"), Color.gray));
            var te = CielsMontage.Lin(z.teinte);
            m.SetVector("_Teinte" + x, new Vector4(te.r, te.g, te.b, 0));
            m.SetVector("_P1" + x, new Vector4(C.aAstre ? a.t : 0, C.aAstre ? a.g : 0, C.aAstre && a.lune ? 1 : 0, Mathf.Max(0, z.etoiles)));
            m.SetVector("_P2" + x, new Vector4(C.voie, C.aurore, Mathf.Clamp01(z.nuages), Mathf.Clamp01(z.brume)));
            m.SetVector("_P3" + x, new Vector4(z.cielLum != 0 ? z.cielLum : 1, z.vitN, z.cielRot * Mathf.Deg2Rad, C.jour ? 1 : 0));
        }

        /// <summary>Matériau réglé pour l'instant t (deux calques, temps, fond).</summary>
        public static void Regler(Material m, IReadOnlyList<MontageSegment> segs, float t, Color fond, bool masque = false)
        {
            var ls = Presents(segs, t);
            Calques(ls, t, out var a, out var opA, out var b, out var opB);
            if (masque) { opA = 0; opB = 0; }
            Regler(m, 0, a?.seg, opA);
            Regler(m, 1, b?.seg, opB);
            m.SetFloat(kTemps, t);
            m.SetVector(kFond, new Vector4(fond.r, fond.g, fond.b, 1));    // valeur affichée (#rrggbb du fond), sans conversion
        }

        /// <summary>Hauteur de l'astre (degrés) : réglage « hauteur » du segment, sinon celle du ciel.</summary>
        public static float Hauteur(MontageSegment z) => z.hauteurReglee ? z.hauteur : CielsMontage.De(z.ciel).astre.e;

        /// <summary>Douceur des ombres de l'astre : réglage « douceur » (0–1), sinon automatique 0,2 + 0,6 × nuages.</summary>
        public static float Douceur(MontageSegment z) => z.douceurCiel >= 0 ? Mathf.Clamp01(z.douceurCiel) : 0.2f + 0.6f * Mathf.Clamp01(z.nuages);

        /// <summary>L'astre projette des ombres : réglage « ombres », sinon automatique (nuages < 0,85).</summary>
        public static bool Ombres(MontageSegment z) => z.ombresCiel == MontageSegment.Auto.Automatique ? Mathf.Clamp01(z.nuages) < 0.85f : z.ombresCiel == MontageSegment.Auto.Oui;

        // ---- lumières du ciel le plus récent (lumieresCiel)
        /// <summary>Ambiante du ciel affiché (couleurs linéaires × intensité) ; false : pas de ciel qui éclaire.</summary>
        public static bool Ambiante(IReadOnlyList<MontageSegment> segs, float t, out Color cielLin, out Color solLin)
        {
            cielLin = Color.black; solLin = Color.black;
            var ls = Presents(segs, t);
            if (ls.Count == 0) return false;
            var z = ls[ls.Count - 1];
            if (!z.seg.cielEclaire) return false;
            var C = CielsMontage.De(z.seg.ciel);
            float k = (z.seg.cielLum != 0 ? z.seg.cielLum : 1) * z.op, couvre = Mathf.Clamp01(z.seg.nuages);
            var te = CielsMontage.Lin(z.seg.teinte);
            float i = C.ambI * k * (1 + 0.25f * couvre) * z.seg.ambI;
            // teinter : couleur linéaire × teinte, repassée en #rrggbb (bornée) comme le site, puis relue en linéaire
            cielLin = CielsMontage.Lin(CielsMontage.Srgb(CielsMontage.Lin(CielsMontage.Hex(C.ambC, Color.white)) * te)) * i;
            solLin = CielsMontage.Lin(CielsMontage.Srgb(CielsMontage.Lin(CielsMontage.Hex(C.ambSol, Color.white)) * te)) * i;
            cielLin.a = 1; solLin.a = 1;
            return true;
        }

        /// <summary>Lights des segments ciel : seule celle du ciel le plus récent est allumée (intensité, couleur, direction, ombres).</summary>
        public static void Lumieres(IReadOnlyList<MontageSegment> segs, float t)
        {
            var ls = Presents(segs, t);
            var dernier = ls.Count > 0 ? ls[ls.Count - 1] : (Present?)null;
            foreach (var s in segs)
            {
                if (!s || s.genre != MontageSegment.Genre.Ciel || !s.lumiere) continue;
                var l = s.lumiere;
                var C = CielsMontage.De(s.ciel);
                bool allume = dernier.HasValue && dernier.Value.seg == s && s.cielEclaire && C.aAstre && C.astre.i > 0;
                float op = allume ? dernier.Value.op : 0;
                float couvre = Mathf.Clamp01(s.nuages);
                float i = allume ? C.astre.i * (s.cielLum != 0 ? s.cielLum : 1) * op * (1 - 0.75f * couvre) * s.astreI : 0;
                l.type = LightType.Directional;
                l.enabled = allume && i > 0;
                l.intensity = i;
                if (C.aAstre)
                {
                    l.color = CielsMontage.Srgb(CielsMontage.Lin(CielsMontage.Hex(C.astre.c, Color.white)) * CielsMontage.Lin(s.teinte));
                    var dir = CielsMontage.DirectionLumiere(-Hauteur(s), C.astre.az + s.cielRot);
                    var rot = Quaternion.LookRotation(dir, Mathf.Abs(dir.y) > 0.99f ? Vector3.forward : Vector3.up);
                    if (Quaternion.Angle(l.transform.rotation, rot) > 1e-3f) l.transform.rotation = rot;
                }
                bool ombres = Ombres(s);
                s.douceur = Douceur(s);
                var mode = ombres ? (s.douceur > 0 ? LightShadows.Soft : LightShadows.Hard) : LightShadows.None;
                if (l.shadows != mode) l.shadows = mode;
                l.shadowStrength = 1;
            }
        }

        // ---- une image (MontageTimeline.LateUpdate)
        public void Appliquer(IReadOnlyList<MontageSegment> segs, float t)
        {
            Lumieres(segs, t);
            if (!materiau) return;
            if (!m_Copie || m_Copie.shader != materiau.shader)
            {
                if (m_Copie) Detruire(m_Copie);
                m_Copie = new Material(materiau) { name = materiau.name + " (lecture)", hideFlags = HideFlags.DontSave };
            }
            Regler(m_Copie, segs, t, fond, masque);
            if (RenderSettings.skybox != m_Copie) RenderSettings.skybox = m_Copie;
        }

        /// <summary>État neutre, enregistrable : le matériau de la scène redevient le ciel de RenderSettings.</summary>
        public void Neutre()
        {
            if (RenderSettings.skybox == m_Copie && materiau) RenderSettings.skybox = materiau;
        }

        void OnDisable()
        {
            Neutre();
            if (m_Copie) Detruire(m_Copie);
            m_Copie = null;
        }

        static void Detruire(UnityEngine.Object o) { if (Application.isPlaying) Destroy(o); else DestroyImmediate(o); }
    }
}
