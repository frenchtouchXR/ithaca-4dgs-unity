// SPDX-License-Identifier: MIT
// Horloge d'un montage « Mes Montages » exporté dans Unity (12/12/2026, export étape 1) : racine du montage ; un temps
// maître lu entre inPt et outPt pilote les MontageSegment enfants (activation, temps source des vidéos 4DGS, fondus,
// intensité des lumières, sons, ambiante), comme le lecteur de montages de l'application (MontagePlayer) : départ quand
// tout ce qui est visible au début est prêt, temps arrêté tant qu'une vidéo visible charge (au plus 30 s par objet).
// Choix d'un composant plutôt que d'une Timeline Unity : les vidéos 4DGS sont lues par Gaussian4DSequencePlayer
// (chargement en arrière-plan, attente des séquences), que seule une horloge capable d'attendre pilote proprement.
//
// Aperçu en mode édition (étape 2) : sans Play, le même pilotage au temps courant (curseur de l'inspecteur, fenêtre
// « ITHACA ▸ Montage », lecture / pause d'édition) ; seules les vidéos visibles à ±6 s / 4 s sont chargées ; la boucle du
// jeu est relancée à chaque mise à jour de l'éditeur tant qu'il y a du nouveau (chargement, lecture, temps changé).
// Avant un enregistrement de la scène, à l'entrée en Play et à la désactivation : état neutre (modèles visibles,
// lumières à leur intensité, matériaux d'origine) et vidéos fermées (mémoire GPU rendue, rien d'enregistré).
// Ciels (20/12/2026) : MontageCiel de la racine (skybox, soleil ou lune du ciel affiché) réglé à chaque image ; l'ambiante
// du ciel affiché s'ajoute à celle des segments « ambiante ».
using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.Rendering;

namespace GaussianSplatting4D.Runtime
{
    [AddComponentMenu("ITHACA/Montage Timeline")]
    [DisallowMultipleComponent]
    [ExecuteAlways]
    public class MontageTimeline : MonoBehaviour
    {
        const float kAvant = 6f, kApres = 4f, kAttenteMax = 30f;

        public enum CibleRegard { CameraDuMontage, VueScene }

        [Tooltip("Repère Début du montage (s)")] public float inPt;
        [Tooltip("Repère Fin du montage (s)")] public float outPt = 10;
        [Tooltip("Temps du montage (s) ; en lecture, avance tout seul")] public float temps;
        [Tooltip("Lecture au lancement (Play)")] public bool lecture = true;
        public bool boucle = true;
        [Tooltip("Temps arrêté tant qu'une vidéo visible charge (au plus 30 s)")] public bool attendreChargement = true;
        [Tooltip("Ambiante de la scène pilotée par les segments « ambiante » et les ciels du montage (RenderSettings)")] public bool piloterAmbiante;
        [Tooltip("Dossier du projet à l'import : chemins des fichiers retrouvés hors de l'éditeur (construction de test)")]
        public string racineProjet;

        [Header("Aperçu en mode édition")]
        [Tooltip("Vidéos 4DGS et scènes 3DGS dessinées sans Play, au temps courant")] public bool apercuEdition = true;
        [Tooltip("Regard caméra en mode édition : vers la caméra du montage (Camera.main) ou vers la vue Scene")]
        public CibleRegard regardEdition = CibleRegard.CameraDuMontage;
        [Tooltip("Sons joués pendant la lecture en mode édition")] public bool sonEdition;

        /// <summary>Temps imposé de l'extérieur (captures, outils) : l'horloge n'avance pas, les vidéos sont calées à l'arrêt.</summary>
        [NonSerialized] public bool pilotageExterne;
        /// <summary>Lecture en mode édition (boutons de l'inspecteur).</summary>
        [NonSerialized] public bool lectureEdition;
        public bool demarre { get; private set; }
        public bool attente { get; private set; }
        /// <summary>Caméra du regard en mode édition (vue Scene, donnée par l'éditeur ; null : Camera.main).</summary>
        [NonSerialized] public Camera cameraRegardEdition;

        readonly List<MontageSegment> m_Segs = new();
        MontageCiel m_Ciel;
        static MontageTimeline s_Actif;
        float m_TempsVu = float.NaN;
        double m_Reel, m_Activite;

        /// <summary>Horloges actives (l'éditeur relance la boucle du jeu pour elles, MontageEditeur).</summary>
        public static readonly HashSet<MontageTimeline> actives = new();

        /// <summary>Chemin local d'un fichier du montage (relatif au projet : Assets/ITHACA/Montages/…).</summary>
        public static string Chemin(string rel)
        {
            if (string.IsNullOrEmpty(rel) || Path.IsPathRooted(rel) || rel.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return rel;
            if (MontageCopie.Active) return MontageCopie.Local(rel);       // Android : copie locale des fichiers de l'APK
            if (Application.isEditor) return Path.GetFullPath(rel);
            // construction : StreamingAssets/<chemin>, puis dossier du projet d'origine (essais sur la même machine)
            var sa = Path.Combine(Application.streamingAssetsPath, rel);
            if (File.Exists(sa)) return sa;
            var racine = s_Actif ? s_Actif.racineProjet : null;
            if (!string.IsNullOrEmpty(racine)) { var p = Path.Combine(racine, rel); if (File.Exists(p)) return p; }
            return Path.GetFullPath(rel);
        }

        public IReadOnlyList<MontageSegment> segments => m_Segs;
        public bool Edition => !Application.isPlaying;
        bool Actif => Application.isPlaying || apercuEdition;

        void OnEnable()
        {
            s_Actif = this;
            actives.Add(this);
            Collecter();
            demarre = false;
            m_Reel = Time.realtimeSinceStartupAsDouble;
            m_Activite = m_Reel;
        }

        void OnDisable()
        {
            actives.Remove(this);
            Arreter();
            if (s_Actif == this) s_Actif = null;
        }

        void Start()
        {
            Collecter();
            temps = Mathf.Clamp(temps, inPt, outPt);
            if (Application.isPlaying) Debug.Log($"MONTAGE {name} : {m_Segs.Count} segments, {inPt:0.00}–{outPt:0.00} s");
            if (Application.isPlaying) MontageCaptureJoueur.SiDemande(this);
            // Android : fichiers des vidéos copiés depuis l'APK avant la lecture (MontageCopie)
            if (MontageCopie.Active)
            {
                var rels = new List<string>();
                foreach (var s in m_Segs)
                    if (s && s.sequences != null)
                        foreach (var q in s.sequences) { rels.Add(q.url); if (!string.IsNullOrEmpty(q.rig)) rels.Add(q.rig); }
                m_Copie = true;
                StartCoroutine(MontageCopie.Preparer(rels));
            }
        }

        void Collecter()
        {
            m_Segs.Clear();
            GetComponentsInChildren(true, m_Segs);
            m_Ciel = GetComponent<MontageCiel>();
            foreach (var s in m_Segs) s.timeline = this;
        }

        /// <summary>Vidéos fermées (mémoire GPU rendue) et scène à l'état neutre (enregistrement, entrée en Play, désactivation).</summary>
        public void Arreter()
        {
            lectureEdition = false;
            foreach (var s in m_Segs) if (s) { s.Fermer(); s.Neutre(); }
            if (m_Ciel) m_Ciel.Neutre();
            demarre = false;
        }

        float Longueur => Mathf.Max(0.05f, outPt - inPt);
        bool m_Copie;
        /// <summary>Copie des fichiers du montage (Android) : 0…1 ; message (erreur d'espace disque…).</summary>
        public float progressionCopie => m_Copie ? MontageCopie.progression : 1;
        public string statusCopie => m_Copie ? MontageCopie.status : "";

        [ContextMenu("Supprimer la copie locale des montages (Android)")]
        public void SupprimerCopie() => MontageCopie.Supprimer();

        /// <summary>Il se passe quelque chose (lecture, chargement, temps changé) : l'éditeur relance la boucle du jeu.</summary>
        public bool BesoinImages()
        {
            if (!Actif) return false;
            double r = Time.realtimeSinceStartupAsDouble;
            if (lectureEdition || attente || !demarre) return true;
            foreach (var s in m_Segs)
                if (s && s.ouvert && !s.erreur && (!s.pret || s.lecteur && (s.lecteur.state == Gaussian4DSequencePlayer.State.Loading || s.lecteur.state == Gaussian4DSequencePlayer.State.Waiting)))
                { m_Activite = r; return true; }
            return r - m_Activite < 2;      // quelques images de plus (tri, envois au GPU) après le dernier changement
        }

        void Update()
        {
            if (Edition)
            {
                if (!apercuEdition) { if (demarre || m_Segs.Exists(s => s && s.ouvert)) Arreter(); return; }
                if (m_Segs.Count == 0 || m_Segs.Exists(s => !s) || transform.childCount != m_NbEnfants) { Collecter(); m_NbEnfants = transform.childCount; }
            }
            // copie des fichiers en cours (ou impossible) : horloge arrêtée, rien n'est ouvert
            if (m_Copie && !MontageCopie.prete) { attente = true; demarre = false; return; }
            double reel = Time.realtimeSinceStartupAsDouble;
            float dt = Edition ? (float)Math.Min(reel - m_Reel, 0.1) : Mathf.Min(Time.unscaledDeltaTime, 0.1f);
            m_Reel = reel;
            temps = Mathf.Clamp(temps, Mathf.Min(inPt, outPt), outPt);
            if (!float.IsNaN(m_TempsVu) && Mathf.Abs(temps - m_TempsVu) > 1e-5f) m_Activite = reel;
            float t = temps;
            // vidéos : ouvertes avant leur tour, fermées après
            foreach (var s in m_Segs)
            {
                if (!s || !s.Gaussiennes) continue;
                bool garder = s.Garder(t, kAvant, kApres, inPt, outPt);
                if (garder && !s.ouvert) { s.Ouvrir(); m_Activite = reel; }
                else if (!garder && s.ouvert) s.Fermer();
            }
            // horloge : départ quand tout ce qui est visible est prêt ; attente quand une vidéo visible charge
            bool att = false;
            float r = (float)reel;
            foreach (var s in m_Segs)
            {
                if (!s || !s.Gaussiennes || s.erreur || !s.ouvert || !s.Visible(t)) { if (s) s.attenteDepuis = -1; continue; }
                bool charge = !s.pret || (s.lecteur && s.lecteur.state == Gaussian4DSequencePlayer.State.Waiting);
                if (!charge) { s.attenteDepuis = -1; continue; }
                if (s.attenteDepuis < 0) s.attenteDepuis = r;
                if (r - s.attenteDepuis < (demarre ? kAttenteMax : 4 * kAttenteMax)) att = true;
            }
            if (!attendreChargement) att = false;
            if (!demarre && !att) demarre = true;
            attente = att;
            bool lit = Edition ? lectureEdition : lecture;
            bool enMarche = demarre && !att && lit && !pilotageExterne;
            if (enMarche)
            {
                temps += dt;
                if (temps >= outPt)
                {
                    if (boucle) temps = inPt + (temps - outPt) % Longueur;
                    else { temps = outPt; if (Edition) lectureEdition = false; else lecture = false; }
                }
            }
            t = temps;
            m_TempsVu = t;
            Camera regard = Edition && regardEdition == CibleRegard.VueScene ? cameraRegardEdition : null;
            bool sons = !Edition || sonEdition;
            foreach (var s in m_Segs) if (s) s.MettreAJour(t, enMarche, regard, sons);
        }

        int m_NbEnfants = -1;

        void LateUpdate()
        {
            if (!Actif) return;
            float t = temps;
            foreach (var s in m_Segs) if (s) s.Apparence(t);
            if (m_Ciel && m_Ciel.isActiveAndEnabled) m_Ciel.Appliquer(m_Segs, t);
            if (piloterAmbiante) Ambiante(t);
        }

        // ambiante : somme des segments « ambiante » visibles (intensité × fondu), dégradé ciel → sol si l'un en a un ;
        // plus l'ambiante du ciel affiché (dégradé ciel → sol), comme lumieresA du site
        void Ambiante(float t)
        {
            Color ciel = Color.black, sol = Color.black;
            bool hemi = false;
            foreach (var s in m_Segs)
            {
                if (!s || s.genre != MontageSegment.Genre.Ambiante || !s.Visible(t)) continue;
                float i = s.intensite * s.Opacite(t, true);
                ciel += s.couleur.linear * i;
                sol += (s.aSol ? s.couleurSol : s.couleur).linear * i;
                hemi |= s.aSol;
            }
            if (m_Ciel && m_Ciel.isActiveAndEnabled && MontageCiel.Ambiante(m_Segs, t, out var cc, out var cs))
            {
                ciel += cc; sol += cs;          // sol des segments sans dégradé = leur couleur : la somme reste juste
                hemi = true;
            }
            AppliquerAmbiante(ciel, hemi ? sol : (Color?)null);
        }

        /// <summary>Ambiante de la scène (couleurs linéaires × intensité) : uniforme, ou dégradé ciel → sol (Trilight).</summary>
        public static void AppliquerAmbiante(Color cielLineaire, Color? solLineaire)
        {
            // sonde ambiante lue par les maillages URP (sans éclairage précalculé, elle ne suit pas toujours les couleurs) :
            // uniforme ; dégradé : moyenne ciel / sol (approximation)
            var sh = new SphericalHarmonicsL2();
            sh.AddAmbientLight(solLineaire.HasValue ? 0.5f * (cielLineaire + solLineaire.Value) : cielLineaire);
            RenderSettings.ambientProbe = sh;
            if (solLineaire.HasValue)
            {
                RenderSettings.ambientMode = AmbientMode.Trilight;
                RenderSettings.ambientSkyColor = cielLineaire.gamma;
                RenderSettings.ambientEquatorColor = (0.5f * (cielLineaire + solLineaire.Value)).gamma;
                RenderSettings.ambientGroundColor = solLineaire.Value.gamma;
            }
            else
            {
                RenderSettings.ambientMode = AmbientMode.Flat;
                RenderSettings.ambientLight = cielLineaire.gamma;
            }
        }

        /// <summary>Toutes les vidéos visibles au temps actuel sont prêtes et calées (captures).</summary>
        public bool ImageStable()
        {
            foreach (var s in m_Segs)
            {
                if (!s || !s.Gaussiennes || s.erreur || !s.Visible(temps)) continue;
                if (!s.ouvert || !s.pret || !s.lecteur) return false;
                var st = s.lecteur.state;
                if (st == Gaussian4DSequencePlayer.State.Waiting || st == Gaussian4DSequencePlayer.State.Loading) return false;
                float fps = Mathf.Max(s.lecteur.rendu?.fps ?? 30, 1);
                if (s.genre == MontageSegment.Genre.Video4D && Mathf.Abs(s.lecteur.currentFrame / fps - s.TempsSource(temps)) > 1.5f / fps) return false;
            }
            return true;
        }

        /// <summary>Nombre de vidéos ouvertes (chargées ou en chargement).</summary>
        public int Ouvertes() { int n = 0; foreach (var s in m_Segs) if (s && s.ouvert) n++; return n; }
    }
}
