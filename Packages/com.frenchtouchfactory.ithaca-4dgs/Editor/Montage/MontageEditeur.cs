// SPDX-License-Identifier: MIT
// Aperçu des montages en mode édition (12/12/2026, export Unity étape 2) :
//   - MontageEditeur : à chaque mise à jour de l'éditeur, relance la boucle du jeu (Update / LateUpdate des scripts
//     ExecuteAlways, coroutines des lecteurs de séquences) tant qu'une horloge de montage en a besoin, et redessine les
//     vues ; caméra de la vue Scene donnée pour le regard caméra ; état neutre avant chaque enregistrement de scène ;
//     vidéos fermées avant l'entrée en Play et avant un rechargement des scripts (rien de temporaire ne passe en Play) ;
//   - inspecteur de MontageTimeline et fenêtre « ITHACA ▸ Montage » : curseur de temps, début, image précédente,
//     lecture / pause, image suivante, état du chargement.
using System.Linq;
using GaussianSplatting4D.Runtime;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEditorInternal;
using UnityEngine;

namespace GaussianSplatting4D.Editor
{
    [InitializeOnLoad]
    public static class MontageEditeur
    {
        static MontageEditeur()
        {
            EditorApplication.update += Tick;
            EditorSceneManager.sceneSaving += (scene, _) =>
            {
                foreach (var tl in MontageTimeline.actives.ToArray())
                    if (tl && tl.gameObject.scene == scene) foreach (var s in tl.segments) if (s) s.Neutre();
            };
            EditorSceneManager.sceneSaved += _ => EditorApplication.QueuePlayerLoopUpdate();
            EditorApplication.playModeStateChanged += etat =>
            {
                if (etat == PlayModeStateChange.ExitingEditMode) Arreter();
            };
            AssemblyReloadEvents.beforeAssemblyReload += Arreter;
            EditorApplication.quitting += () => { Arreter(); GaussianSplatRuntimeLoader.AttendrePreparations(20000); };
        }

        static void Arreter()
        {
            foreach (var tl in MontageTimeline.actives.ToArray()) if (tl && !Application.isPlaying) tl.Arreter();
            // préparations de séquences encore en cours : finies avant le rechargement des scripts (mémoire native rendue)
            if (GaussianSplatRuntimeLoader.preparationsEnCours > 0 && !GaussianSplatRuntimeLoader.AttendrePreparations(20000))
                Debug.LogWarning("MONTAGE préparations de séquences encore en cours au rechargement des scripts");
        }

        static double s_Repeinte;

        static void Tick()
        {
            if (Application.isPlaying || MontageTimeline.actives.Count == 0) return;
            bool besoin = false;
            var vue = SceneView.lastActiveSceneView;
            foreach (var tl in MontageTimeline.actives)
            {
                if (!tl) continue;
                tl.cameraRegardEdition = vue ? vue.camera : null;
                besoin |= tl.BesoinImages();
            }
            if (!besoin) return;
            EditorApplication.QueuePlayerLoopUpdate();
            // vues Scene et Game redessinées (au plus ~60 fois par seconde)
            double t = EditorApplication.timeSinceStartup;
            if (t - s_Repeinte > 1 / 60.0) { s_Repeinte = t; InternalEditorUtility.RepaintAllViews(); }
        }

        /// <summary>Commandes de lecture d'une horloge de montage (inspecteur et fenêtre).</summary>
        public static void Commandes(MontageTimeline tl)
        {
            if (!tl) return;
            bool jeu = Application.isPlaying;
            EditorGUILayout.Space(4);
            EditorGUILayout.LabelField(jeu ? "Lecture (Play)" : "Aperçu en mode édition", EditorStyles.boldLabel);
            if (!jeu && !tl.apercuEdition) EditorGUILayout.HelpBox("Aperçu désactivé (Aperçu Edition).", MessageType.None);
            float fin = Mathf.Max(tl.outPt, tl.inPt + 0.05f);
            EditorGUI.BeginChangeCheck();
            float t = EditorGUILayout.Slider("Temps (s)", tl.temps, 0, fin);
            if (EditorGUI.EndChangeCheck()) Aller(tl, t);
            float image = 1f / 30;
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("⏮ Début")) Aller(tl, tl.inPt);
                if (GUILayout.Button("◀ Image")) Aller(tl, tl.temps - image);
                bool lit = jeu ? tl.lecture : tl.lectureEdition;
                if (GUILayout.Button(lit ? "⏸ Pause" : "▶ Lecture", GUILayout.MinWidth(80)))
                {
                    if (jeu) tl.lecture = !lit; else tl.lectureEdition = !lit;
                    EditorApplication.QueuePlayerLoopUpdate();
                }
                if (GUILayout.Button("Image ▶")) Aller(tl, tl.temps + image);
            }
            int visibles = tl.segments.Count(s => s && s.Visible(tl.temps));
            string charge = tl.attente ? " · chargement…" : "";
            EditorGUILayout.LabelField($"{tl.temps:0.00} / {fin:0.00} s · {visibles} segment(s) visible(s) · {tl.Ouvertes()} vidéo(s) chargée(s){charge}", EditorStyles.miniLabel);
        }

        static void Aller(MontageTimeline tl, float t)
        {
            tl.temps = Mathf.Clamp(t, 0, Mathf.Max(tl.outPt, tl.inPt + 0.05f));
            EditorApplication.QueuePlayerLoopUpdate();
        }
    }

    [CustomEditor(typeof(MontageTimeline))]
    public class MontageTimelineEditor : UnityEditor.Editor
    {
        public override bool RequiresConstantRepaint() => target is MontageTimeline tl && (tl.lectureEdition || tl.attente || Application.isPlaying);

        public override void OnInspectorGUI()
        {
            MontageEditeur.Commandes((MontageTimeline)target);
            EditorGUILayout.Space(6);
            DrawDefaultInspector();
        }
    }

    public class MontageFenetre : EditorWindow
    {
        [MenuItem("ITHACA/Montage")]
        static void Ouvrir() => GetWindow<MontageFenetre>("Montage").minSize = new Vector2(380, 110);

        void OnInspectorUpdate() => Repaint();

        void OnGUI()
        {
            var tl = Selection.activeGameObject ? Selection.activeGameObject.GetComponentInParent<MontageTimeline>() : null;
            if (!tl) tl = FindFirstObjectByType<MontageTimeline>();
            if (!tl) { EditorGUILayout.HelpBox("Aucun montage dans la scène (ITHACA ▸ Importer un montage…).", MessageType.Info); return; }
            EditorGUILayout.LabelField(tl.name, EditorStyles.largeLabel);
            MontageEditeur.Commandes(tl);
        }
    }
}
