// SPDX-License-Identifier: MIT
// Segment d'un montage « Mes Montages » exporté dans une scène Unity éditable (12/12/2026, export étape 1) : un objet
// par segment de la timeline du site (vidéo 4DGS, scène 3DGS, modèle GLB, son, lumière), placé par sa transformation ;
// ce composant garde les réglages du segment (temps, fondus, éclairage, regard caméra, sources locales) et, en lecture
// (Play), est piloté par MontageTimeline (ciels : MontageCiel, 20/12/2026) comme le lecteur de montages de l'application (MontagePlayer) et la page
// partagée du site :
//   - temps source = srcA + (t − a)·v ; hors de la source : image tenue ;
//   - fondus (entrée, sortie) et fondus enchaînés : opacité des gaussiennes (courbe d'épaisseur optique 5, comme
//     effets.js), des matériaux des modèles (linéaire) et intensité des lumières (linéaire) ;
//   - vidéos 4DGS ouvertes 6 s avant leur segment et fermées 4 s après (mémoire) ;
//   - sons : pistes du rendu 4DGS (calées sur first_frame / fps, à la vitesse du segment) et sons importés (volume,
//     fondus fi / fo), recalés sur l'horloge du montage (écart > 0,15 s).
// Les chemins des séquences (et des poids du rig) sont relatifs au projet (Assets/ITHACA/Montages/…) : rien ne dépend des
// liens signés du site.
using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.Rendering;

namespace GaussianSplatting4D.Runtime
{
    [AddComponentMenu("ITHACA/Montage Segment")]
    [ExecuteAlways]                       // OnDestroy en mode édition (aperçu : vidéos et matériaux de fondu libérés)
    public class MontageSegment : MonoBehaviour
    {
        public enum Genre { Video4D, Scene3D, Modele, Son, Lumiere, Ambiante, Ciel }

        [Serializable]
        public struct Fondu
        {
            public bool entree;
            public float duree;
        }

        // fondu enchaîné avec le segment voisin de la même piste : jonction j, durée d ; sortant = ce segment s'efface
        [Serializable]
        public struct Enchainement
        {
            public float jonction, duree;
            public bool sortant;
        }

        public Genre genre;
        [Tooltip("Identifiant du segment dans le montage du site")]
        public string id;

        [Header("Timeline (secondes du montage)")]
        public float a;
        public float b;
        [Tooltip("Début dans la source (s)")] public float srcA;
        [Tooltip("Fin dans la source (s) ; négatif : jusqu'au bout")] public float srcB = -1;
        [Tooltip("Durée de la source (s) ; au-delà : image tenue")] public float ds;
        [Tooltip("Vitesse de lecture de la source")] public float v = 1;
        public List<Fondu> fondus = new();
        public List<Enchainement> enchainements = new();
        [Tooltip("Effets visuels du site sur les gaussiennes (dissolution, téléportation, halo…), au plus 4 à la fois ; " +
                 "fenêtre : sens + d (bord du segment) ou a, b (depuis le début du segment) ; réglage NaN : défaut du site")]
        public List<MontageEffet> effets = new();

        [Header("Éclairage et ombres (comme le site)")]
        [Tooltip("« Éclairé » : gaussiennes éclairées par les lumières Unity de la scène (Gaussian4DUnityLights)")]
        public bool eclaire;
        [Tooltip("Projette des ombres (« op »)")] public bool projette;
        [Tooltip("Reçoit des ombres (« or »)")] public bool recoit;
        [Tooltip("Ombre au sol en AR (réglage du site, gardé pour les étapes suivantes)")] public bool ombreAR;

        [Header("Regard caméra (rendus 4DGS avec squelette 4D)")]
        public bool regard;
        [Range(0, 1)] public float regardK = 1;
        [Tooltip("Image de référence du regard (négatif : point fixé par l'acteur)")] public int regardImage = -1;
        public TextAsset squelette;

        [Header("Gaussiennes (vidéo 4DGS ou scène 3DGS)")]
        public Gaussian4DSequencePlayer lecteur;
        public string titre;
        public int total;
        public float fps = 30;
        [Tooltip("Séquences : url = chemin relatif au projet (Assets/ITHACA/Montages/…) ; rig = poids du rig automatique")]
        public Gaussian4DSequencePlayer.SequenceInfo[] sequences;
        [TextArea(1, 4)] public string cadrageJson;
        [TextArea(1, 4)] public string colorimetrieJson;
        [Tooltip("Liste de suppressions de gaussiennes du rendu (plateforme ITHACA), JSON ; vide : aucune")]
        [TextArea(1, 4)] public string suppressionsJson;

        [Header("Son (pistes du rendu 4DGS ou son importé)")]
        public AudioSource[] sources = Array.Empty<AudioSource>();
        [Tooltip("Secondes de son avant la première image du rendu (first_frame / fps)")] public float decalageSon;
        [Range(0, 2)] public float volume = 1;
        [Tooltip("Fondu d'entrée du son importé (s)")] public float fi;
        [Tooltip("Fondu de sortie du son importé (s)")] public float fo;

        [Header("Modèle 3D (GLB importé)")]
        public GameObject contenu;

        [Header("Lumière")]
        public Light lumiere;
        [Tooltip("Intensité du site (lumière Unity : même valeur, voir Gaussian4DUnityLights)")] public float intensite = 1;
        [Tooltip("Ambiante : couleur (ciel)")] public Color couleur = Color.white;
        [Tooltip("Ambiante : couleur du sol (dégradé ciel → sol)")] public Color couleurSol = Color.white;
        public bool aSol;
        [Tooltip("Douceur des ombres (0…1) : filtrage des ombres reçues par les gaussiennes")] [Range(0, 1)] public float douceur = 0.3f;

        [Header("Ciel (segments « ciel », MontageCiel)")]
        [Tooltip("Genre du ciel du site : bleu, nuageux, couvert, orage, brume, zenith, aube, couchant, etoiles, lune, voielactee, aurore")]
        public string ciel = "bleu";
        [Tooltip("Luminosité (« lum », 1 = neutre)")] public float cielLum = 1;
        [Tooltip("Rotation du ciel (degrés, « rot ») : astre, étoiles, nuages")] public float cielRot;
        [Tooltip("Couverture nuageuse (0–1)")] [Range(0, 1)] public float nuages;
        [Tooltip("Vitesse des nuages (« vitN », 1 = celle du site)")] public float vitN = 1;
        [Tooltip("Brume d'horizon (0–1)")] [Range(0, 1)] public float brume;
        [Tooltip("Étoiles (0–1)")] [Range(0, 1)] public float etoiles;
        [Tooltip("Teinte (blanc = neutre)")] public Color teinte = Color.white;
        [Tooltip("Le ciel éclaire la scène (« eclaire ») : ambiante ciel → sol et soleil ou lune (Light du segment), ombres comprises")]
        public bool cielEclaire = true;
        public enum Auto { Automatique, Oui, Non }
        [Tooltip("Intensité du soleil ou de la lune (« astreI », × 1 = celle du ciel)")] public float astreI = 1;
        [Tooltip("Intensité de l'ambiante du ciel (« ambI », × 1 = celle du ciel)")] public float ambI = 1;
        [Tooltip("Douceur des ombres de l'astre (« douceur », 0–1) ; négatif : automatique 0,2 + 0,6 × nuages")] public float douceurCiel = -1;
        [Tooltip("L'astre projette des ombres (« ombres ») ; automatique : si nuages < 0,85")] public Auto ombresCiel = Auto.Automatique;
        [Tooltip("Hauteur de l'astre imposée (« hauteur ») ; sinon celle du ciel")] public bool hauteurReglee;
        [Tooltip("Hauteur de l'astre (degrés) : direction de la lumière et astre dessiné")] public float hauteur;

        // ---- état de lecture (Play)
        [NonSerialized] public MontageTimeline timeline;
        [NonSerialized] public bool visible, pret, erreur, ouvert;
        [NonSerialized] public float attenteDepuis = -1;
        float m_Duree;
        float m_Opa = -1;
        Renderer[] m_Rendus;
        Material[][] m_Originaux, m_Fondus;
        bool m_EnFondu;

        public bool Gaussiennes => genre == Genre.Video4D || genre == Genre.Scene3D;

        // ---- temps (comme MontagePlayer : Etendue, Visible, Garder, Opacite)
        public (float avant, float apres) Etendue()
        {
            float av = 0, ap = 0;
            foreach (var e in enchainements) { if (e.sortant) ap = Mathf.Max(ap, e.duree / 2); else av = Mathf.Max(av, e.duree / 2); }
            return (av, ap);
        }

        public bool Visible(float t)
        {
            var e = Etendue();
            return a - e.avant <= t && t < b + e.apres;
        }

        public bool Garder(float t, float avance, float apres, float inPt, float outPt)
        {
            if (b <= inPt || a >= outPt) return false;
            var e = Etendue();
            float a0 = Mathf.Max(inPt, a - e.avant), b0 = Mathf.Min(outPt, b + e.apres);
            if (t >= a0 && t < b0) return true;
            float av = a0 >= t ? a0 - t : (outPt - t) + (a0 - inPt);
            float ap = t >= b0 ? t - b0 : (t - inPt) + (outPt - b0);
            return av <= avance || ap <= apres;
        }

        // courbe de transparence des gaussiennes (effets.js) : épaisseur optique 5
        static float Courbe(float w) => w >= 1 ? 1 : w <= 0 ? 0 : -Mathf.Log(1 - w * (1 - Mathf.Exp(-5))) / 5;

        public float Opacite(float t, bool lineaire)
        {
            float op = 1;
            foreach (var f in fondus)
            {
                if (f.duree <= 0) continue;
                op *= f.entree ? Mathf.Clamp01((t - a) / f.duree) : Mathf.Clamp01((b - t) / f.duree);
            }
            foreach (var e in enchainements)
            {
                float u = Mathf.Clamp01((t - (e.jonction - e.duree / 2)) / e.duree);
                op *= e.sortant ? 1 - u : u;
            }
            return lineaire ? op : Courbe(op);
        }

        // ---- gaussiennes : description du rendu pour le lecteur de séquences (chemins locaux)
        public Gaussian4DSequencePlayer.RenduInfo Description()
        {
            if (sequences == null || sequences.Length == 0) return null;
            var seqs = new Gaussian4DSequencePlayer.SequenceInfo[sequences.Length];
            for (int k = 0; k < seqs.Length; k++)
            {
                var s = sequences[k];
                seqs[k] = new Gaussian4DSequencePlayer.SequenceInfo
                {
                    url = MontageTimeline.Chemin(s.url), format = s.format, premiere = s.premiere, images = s.images,
                    trainPremiere = s.trainPremiere, trainImages = s.trainImages,
                    rig = string.IsNullOrEmpty(s.rig) ? null : MontageTimeline.Chemin(s.rig),
                    nom = s.nom,
                };
            }
            var info = new Gaussian4DSequencePlayer.RenduInfo { titre = string.IsNullOrEmpty(titre) ? id : titre, total = total, fps = fps > 0 ? fps : 30, sequences = seqs };
            if (!string.IsNullOrEmpty(cadrageJson))
                try { info.cadrage = JsonUtility.FromJson<Gaussian4DSequencePlayer.Cadrage>(cadrageJson); } catch (Exception) { info.cadrage = null; }
            if (!string.IsNullOrEmpty(colorimetrieJson))
                try { info.colorimetrie = JsonUtility.FromJson<Gaussian4DColorFilters.Colorimetrie>(colorimetrieJson); } catch (Exception) { info.colorimetrie = null; }
            if (!string.IsNullOrEmpty(suppressionsJson))          // liste de suppressions (12/12/2026)
                try { info.removals = Utils.GaussianRemovals.Parse(suppressionsJson); } catch (Exception) { info.removals = null; }
            if (info.total <= 0) foreach (var q in seqs) info.total = Math.Max(info.total, q.premiere + q.images);
            return info;
        }

        public void Ouvrir()
        {
            if (ouvert || !lecteur) return;
            ouvert = true; pret = false; erreur = false; attenteDepuis = -1;
            var info = Description();
            if (info == null) { erreur = true; Debug.LogWarning($"MONTAGE {name} : source absente"); return; }
            foreach (var s in info.sequences)
                if (!File.Exists(s.url)) { erreur = true; Debug.LogWarning($"MONTAGE {name} : séquence introuvable {s.url}"); return; }
            if (!Application.isEditor && !s_JournalChemin) { s_JournalChemin = true; Debug.Log($"MONTAGE séquences lues depuis {Path.GetDirectoryName(info.sequences[0].url)}"); }
            lecteur.Open(info);
            lecteur.Pause();
            m_Duree = info.total / Mathf.Max(info.fps, 1);
            if (regard && squelette) lecteur.SetSkeleton(squelette.text);
        }

        public void Fermer()
        {
            if (!ouvert) return;
            ouvert = false; pret = false;
            if (lecteur) lecteur.Close();
        }

        /// <summary>Temps source (s) au temps t du montage, borné à la source.</summary>
        public float TempsSource(float t)
        {
            float fpsR = Mathf.Max(lecteur && lecteur.rendu != null ? lecteur.rendu.fps : fps, 1);
            return Mathf.Clamp(srcA + (t - a) * v, 0, Mathf.Max(0, m_Duree - 1f / fpsR));
        }

        // ---- une image : état des lecteurs, temps source (Update) ; regard : caméra suivie (null : Camera.main)
        public void MettreAJour(float t, bool enMarche, Camera regard = null, bool sons = true)
        {
            visible = Visible(t);
            if (Gaussiennes && lecteur && ouvert && !erreur)
            {
                var pl = lecteur;
                pl.gazeCamera = regard;
                if (!pret && (pl.state == Gaussian4DSequencePlayer.State.Playing || pl.state == Gaussian4DSequencePlayer.State.Idle && pl.modelRadius > 0)) pret = true;
                if (pl.state == Gaussian4DSequencePlayer.State.Error) { erreur = true; Debug.LogWarning($"MONTAGE {name} : {pl.status}"); return; }
                if (genre == Genre.Scene3D) { if (!pl.paused) pl.Pause(); return; }
                pl.SetGaze(regard, regardK, regardImage);       // sans squelette : sans effet
                float fpsR = Mathf.Max(pl.rendu?.fps ?? 30, 1);
                float tl = srcA + (t - a) * v;
                float fin = m_Duree - 1f / fpsR;
                bool tenue = tl < 0 || (ds > 0 && tl > ds) || tl >= fin;
                float cible = Mathf.Clamp(tl, 0, Mathf.Max(0, fin));
                float actuel = pl.currentFrame / fpsR;
                if (!visible || !enMarche || tenue || Mathf.Abs(v - 1) > 1e-3f)
                {
                    if (!pl.paused) pl.Pause();
                    if (Mathf.Abs(actuel - cible) > 1e-3f) pl.Seek(cible);
                }
                else if (pl.paused) { pl.Seek(cible); pl.Play(); }
                else if (Mathf.Abs(actuel - cible) > 0.3f && pl.state != Gaussian4DSequencePlayer.State.Waiting) pl.Seek(cible);
            }
            if (genre == Genre.Modele) pret = true;
            Sons(t, enMarche && sons);
        }

        void Sons(float t, bool enMarche)
        {
            if (sources == null) return;
            foreach (var src in sources)
            {
                if (!src || !src.clip) continue;
                float pos = genre == Genre.Son ? srcA + (t - a) : srcA + (t - a) * v + decalageSon;
                bool dedans = enMarche && t >= a && t < b && pos >= 0 && pos < src.clip.length - 0.02f && (genre != Genre.Son || srcB < 0 || pos < srcB);
                if (!dedans) { if (src.isPlaying) src.Stop(); continue; }
                src.pitch = genre == Genre.Son ? 1 : v;
                src.volume = genre == Genre.Son ? volume * Mathf.Min(1, fi > 0 ? (t - a) / fi : 1, fo > 0 ? (b - t) / fo : 1) : 1;
                if (!src.isPlaying) { src.time = pos; src.Play(); }
                else if (Mathf.Abs(src.time - pos) > 0.15f) src.time = pos;
            }
        }

        // ---- opacités, visibilité, lumières (LateUpdate : après les lecteurs, qui remettent m_OpacityScale et suspended)
        public void Apparence(float t)
        {
            bool montre = visible && !erreur;
            if (Gaussiennes && lecteur)
            {
                float op = montre && pret ? Opacite(t, false) : 0;
                float base_ = lecteur.template ? lecteur.template.m_OpacityScale : 1;
                if (effets.Count > 0 && op > 0) MontageEffets.Etat(this, t, m_Fx); else m_Fx.Clear();
                foreach (var r in lecteur.GetComponentsInChildren<Gaussian4DSplatRenderer>(true))
                {
                    r.m_EffetsN = m_Fx.Count > 0 ? MontageEffets.Valeurs(m_Fx, r.transform.localToWorldMatrix, lecteur.boiteRobuste, r.m_Effets) : 0;
                    r.m_OpacityScale = base_ * op;
                    r.m_Lit = eclaire;
                    r.m_ReceiveShadows = eclaire && recoit;
                    r.m_CastUrpShadows = projette && op > 0;
                    if (op <= 0) r.suspended = true;
                    else if (projette && lecteur.modelRadius > 0)
                        Gaussian4DUnityLights.ProjetteGaussiennes(r, new Bounds(lecteur.transform.position, Vector3.one * (2 * lecteur.modelRadius * Mathf.Abs(lecteur.transform.lossyScale.x))));
                }
                if (op > 0 && lecteur.modelRadius > 0)
                    Gaussian4DUnityLights.DansScene(new Bounds(lecteur.transform.position, Vector3.one * (2 * lecteur.modelRadius * Mathf.Abs(lecteur.transform.lossyScale.x))));
            }
            else if (genre == Genre.Modele && contenu)
            {
                float op = montre ? Opacite(t, true) : 0;
                if (contenu.activeSelf != op > 0) contenu.SetActive(op > 0);
                if (op > 0)
                {
                    OpaciteModele(op);
                    foreach (var r in contenu.GetComponentsInChildren<Renderer>())
                    {
                        Gaussian4DUnityLights.DansScene(r.bounds);
                        if (projette) Gaussian4DUnityLights.ProjetteMaillage(r);
                    }
                }
            }
            else if (genre == Genre.Lumiere && lumiere)
            {
                float op = montre ? Opacite(t, true) : 0;
                // intensité changée à la main sur la Light (inspecteur) : devient l'intensité du segment
                if (m_IntensiteEcrite >= 0 && m_OpEcrite > 1e-3f && Mathf.Abs(lumiere.intensity - m_IntensiteEcrite) > 1e-4f)
                    intensite = lumiere.intensity / m_OpEcrite;
                lumiere.enabled = op > 0;
                lumiere.intensity = intensite * op;
                m_IntensiteEcrite = lumiere.intensity; m_OpEcrite = op;
            }
        }

        float m_IntensiteEcrite = -1, m_OpEcrite;
        readonly List<MontageEffets.Fx> m_Fx = new();
        static bool s_JournalChemin;

        /// <summary>État neutre, enregistrable : modèle visible, matériaux d'origine, lumière allumée à son intensité, sons arrêtés.</summary>
        public void Neutre()
        {
            if (m_EnFondu && m_Rendus != null) for (int i = 0; i < m_Rendus.Length; i++) if (m_Rendus[i]) m_Rendus[i].sharedMaterials = m_Originaux[i];
            m_EnFondu = false; m_Opa = -1;
            if (genre == Genre.Modele && contenu && !contenu.activeSelf) contenu.SetActive(true);
            if (genre == Genre.Lumiere && lumiere)
            {
                if (m_IntensiteEcrite >= 0 && m_OpEcrite > 1e-3f && Mathf.Abs(lumiere.intensity - m_IntensiteEcrite) > 1e-4f) intensite = lumiere.intensity / m_OpEcrite;
                lumiere.enabled = true; lumiere.intensity = intensite;
            }
            m_IntensiteEcrite = -1;
            if (sources != null) foreach (var src in sources) if (src && src.isPlaying) src.Stop();
        }

        // ---- fondus des modèles : copies transparentes des matériaux le temps du fondu (assets importés inchangés)
        static readonly int kBaseColor = Shader.PropertyToID("_BaseColor"), kGltfBase = Shader.PropertyToID("baseColorFactor");

        void OpaciteModele(float op)
        {
            if (Mathf.Abs(m_Opa - op) < 1e-3f) return;
            m_Opa = op;
            if (m_Rendus == null)
            {
                m_Rendus = contenu.GetComponentsInChildren<Renderer>(true);
                m_Originaux = new Material[m_Rendus.Length][];
                for (int i = 0; i < m_Rendus.Length; i++) m_Originaux[i] = m_Rendus[i].sharedMaterials;
            }
            if (op >= 0.999f)
            {
                if (m_EnFondu) for (int i = 0; i < m_Rendus.Length; i++) if (m_Rendus[i]) m_Rendus[i].sharedMaterials = m_Originaux[i];
                m_EnFondu = false;
                return;
            }
            if (m_Fondus == null)
            {
                m_Fondus = new Material[m_Rendus.Length][];
                for (int i = 0; i < m_Rendus.Length; i++)
                {
                    m_Fondus[i] = new Material[m_Originaux[i].Length];
                    for (int k = 0; k < m_Fondus[i].Length; k++)
                        if (m_Originaux[i][k]) { m_Fondus[i][k] = new Material(m_Originaux[i][k]) { name = m_Originaux[i][k].name + " (fondu)", hideFlags = HideFlags.DontSave }; Transparent(m_Fondus[i][k]); }
                }
            }
            for (int i = 0; i < m_Rendus.Length; i++)
            {
                if (!m_Rendus[i]) continue;
                for (int k = 0; k < m_Fondus[i].Length; k++)
                {
                    var m = m_Fondus[i][k]; var o = m_Originaux[i][k];
                    if (!m) continue;
                    if (o.HasProperty(kBaseColor)) { var c = o.GetColor(kBaseColor); c.a *= op; m.SetColor(kBaseColor, c); }
                    if (o.HasProperty(kGltfBase)) { var c = o.GetVector(kGltfBase); c.w *= op; m.SetVector(kGltfBase, c); }
                }
                if (!m_EnFondu) m_Rendus[i].sharedMaterials = m_Fondus[i];
            }
            m_EnFondu = true;
        }

        // surface transparente (URP Lit / Unlit, graphes de glTFast : mêmes propriétés et mots-clés)
        public static void Transparent(Material m)
        {
            m.SetFloat("_Surface", 1);
            m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            m.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
            m.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
            if (m.HasProperty("_SrcBlendAlpha")) { m.SetFloat("_SrcBlendAlpha", (float)BlendMode.One); m.SetFloat("_DstBlendAlpha", (float)BlendMode.OneMinusSrcAlpha); }
            if (m.HasProperty("_AlphaDstBlend")) m.SetFloat("_AlphaDstBlend", (float)BlendMode.OneMinusSrcAlpha);
            m.SetFloat("_ZWrite", 0);
            m.SetOverrideTag("RenderType", "Transparent");
            m.renderQueue = (int)RenderQueue.Transparent;
            m.SetShaderPassEnabled("DepthOnly", false);
        }

        void OnDestroy()
        {
            Fermer();
            if (m_Fondus != null) foreach (var l in m_Fondus) foreach (var m in l) if (m) { if (Application.isPlaying) Destroy(m); else DestroyImmediate(m); }
            m_Fondus = null;
        }
    }
}
