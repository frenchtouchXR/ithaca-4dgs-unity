// SPDX-License-Identifier: MIT

using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;
using Unity.Profiling;
using Unity.Profiling.LowLevel;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.XR;

namespace GaussianSplatting4D.Runtime
{
    // Un oeil du casque (deux yeux en une passe) : matrice de vue, projection GPU (GL.GetGPUProjectionMatrix) et position
    public struct EyeView
    {
        public Matrix4x4 view;
        public Matrix4x4 gpuProjection;
        public Vector3 position;
        public Vector2 screenSize;      // taille de l'image de cette vue (pixels) ; 0 = celle de la camera ou de l'oeil
    }

    class Gaussian4DSplatRenderSystem
    {
        // ReSharper disable MemberCanBePrivate.Global - used by HDRP/URP features that are not always compiled
        internal static readonly ProfilerMarker s_ProfDraw = new(ProfilerCategory.Render, "GaussianSplat.Draw", MarkerFlags.SampleGPU);
        internal static readonly ProfilerMarker s_ProfCompose = new(ProfilerCategory.Render, "GaussianSplat.Compose", MarkerFlags.SampleGPU);
        internal static readonly ProfilerMarker s_ProfCalcView = new(ProfilerCategory.Render, "GaussianSplat.CalcView", MarkerFlags.SampleGPU);
        // ReSharper restore MemberCanBePrivate.Global

        public static Gaussian4DSplatRenderSystem instance => ms_Instance ??= new Gaussian4DSplatRenderSystem();
        static Gaussian4DSplatRenderSystem ms_Instance;

        readonly Dictionary<Gaussian4DSplatRenderer, MaterialPropertyBlock> m_Splats = new();
        readonly HashSet<Camera> m_CameraCommandBuffersDone = new();
        readonly List<(Gaussian4DSplatRenderer, MaterialPropertyBlock)> m_ActiveSplats = new();

        CommandBuffer m_CommandBuffer;

        public void RegisterSplat(Gaussian4DSplatRenderer r)
        {
            if (m_Splats.Count == 0)
            {
                if (GraphicsSettings.currentRenderPipeline == null)
                    Camera.onPreCull += OnPreCullCamera;
            }

            m_Splats.Add(r, new MaterialPropertyBlock());
        }

        public void UnregisterSplat(Gaussian4DSplatRenderer r)
        {
            if (!m_Splats.ContainsKey(r))
                return;
            m_Splats.Remove(r);
            if (m_Splats.Count == 0)
            {
                if (m_CameraCommandBuffersDone != null)
                {
                    if (m_CommandBuffer != null)
                    {
                        foreach (var cam in m_CameraCommandBuffersDone)
                        {
                            if (cam)
                                cam.RemoveCommandBuffer(CameraEvent.BeforeForwardAlpha, m_CommandBuffer);
                        }
                    }
                    m_CameraCommandBuffersDone.Clear();
                }

                m_ActiveSplats.Clear();
                m_CommandBuffer?.Dispose();
                m_CommandBuffer = null;
                Camera.onPreCull -= OnPreCullCamera;
            }
        }

        // ReSharper disable once MemberCanBePrivate.Global - used by HDRP/URP features that are not always compiled
        public bool GatherSplatsForCamera(Camera cam)
        {
            if (cam.cameraType == CameraType.Preview)
                return false;
            // gather all active & valid splat objects
            m_ActiveSplats.Clear();
            foreach (var kvp in m_Splats)
            {
                var gs = kvp.Key;
                if (gs == null || !gs.isActiveAndEnabled || !gs.HasValidAsset || !gs.HasValidRenderSetup || gs.suspended)
                    continue;
                m_ActiveSplats.Add((kvp.Key, kvp.Value));
            }
            if (m_ActiveSplats.Count == 0)
                return false;

            // sort them by order and depth from camera
            var camTr = cam.transform;
            m_ActiveSplats.Sort((a, b) =>
            {
                var orderA = a.Item1.m_RenderOrder;
                var orderB = b.Item1.m_RenderOrder;
                if (orderA != orderB)
                    return orderB.CompareTo(orderA);
                var trA = a.Item1.transform;
                var trB = b.Item1.transform;
                var posA = camTr.InverseTransformPoint(trA.position);
                var posB = camTr.InverseTransformPoint(trB.position);
                return posA.z.CompareTo(posB.z);
            });

            return true;
        }

        // ReSharper disable once MemberCanBePrivate.Global - used by HDRP/URP features that are not always compiled
        static readonly int s_CompositeGamma = Shader.PropertyToID("_CompositeGamma");

        // Composition par groupes : les objets actifs (tries du plus proche au plus loin) sont regroupes en suites
        // consecutives de meme m_SRGBBlending ; chaque groupe est dessine dans la texture intermediaire puis compose
        // avec son propre mode, les groupes du plus lointain au plus proche. Un seul groupe (cas habituel : tous les
        // objets avec le meme reglage) = une seule composition, exactement comme avant.
        readonly List<(int start, int end)> m_CompositeGroups = new();

        public List<(int start, int end)> CompositeGroups()
        {
            m_CompositeGroups.Clear();
            int n = m_ActiveSplats.Count;
            for (int start = 0; start < n;)
            {
                bool mode = m_ActiveSplats[start].Item1.m_SRGBBlending;
                int end = start + 1;
                while (end < n && m_ActiveSplats[end].Item1.m_SRGBBlending == mode)
                    ++end;
                m_CompositeGroups.Add((start, end));
                start = end;
            }
            return m_CompositeGroups;
        }

        internal int ActiveSplatCount => m_ActiveSplats.Count;

        public Material SortAndRenderSplats(Camera cam, CommandBuffer cmb)
        {
            return SortAndRenderSplats(cam, cmb, 0, m_ActiveSplats.Count);
        }

        // Dessine les objets actifs [start, end) ; renvoie le materiau de composition, regle sur le mode du groupe
        // eye : matrices de la vue (passe URP) ; null = matrices globales de la camera (pipeline integre)
        public Material SortAndRenderSplats(Camera cam, CommandBuffer cmb, int start, int end, EyeView? eye = null)
        {
            Material matComposite = null;
            for (int i = start; i < end; ++i)
                matComposite = RenderSplatObject(i, cam, cmb, true, true, eye) ?? matComposite;
            return matComposite;
        }

        // Casque, deux yeux en une passe : tri unique des objets [start, end) depuis la camera (entre les deux yeux,
        // l'ordre de profondeur est le meme a l'echelle des gaussiennes), avant les dessins par oeil (DrawSplatsForEye)
        public Material SortSplats(Camera cam, CommandBuffer cmb, int start, int end)
        {
            Material matComposite = null;
            for (int i = start; i < end; ++i)
                matComposite = RenderSplatObject(i, cam, cmb, true, false, null) ?? matComposite;
            return matComposite;
        }

        // Calcul de vue avec les matrices de l'oeil puis dessin, dans la cible en place (la tranche de cet oeil)
        public void DrawSplatsForEye(Camera cam, CommandBuffer cmb, int start, int end, EyeView eye, System.Func<Gaussian4DSplatRenderer, bool> filter = null)
        {
            for (int i = start; i < end; ++i)
                if (filter == null || filter(m_ActiveSplats[i].Item1))
                    RenderSplatObject(i, cam, cmb, false, true, eye);
        }

        Material RenderSplatObject(int i, Camera cam, CommandBuffer cmb, bool sort, bool draw, EyeView? eye)
        {
            Material matComposite = null;
            {
                var kvp = m_ActiveSplats[i];
                var gs = kvp.Item1;
                gs.EnsureMaterials();
                matComposite = gs.m_MatComposite;
                if (matComposite != null)
                {
                    matComposite.SetFloat(s_CompositeGamma, gs.m_SRGBBlending ? 1f : 0f);
                }
                var mpb = kvp.Item2;

                // sort
                var matrix = gs.transform.localToWorldMatrix;
                if (sort && !Gaussian4DSplatRenderer.coverageOnlyCameras.Contains(cam))
                {
                    if (gs.m_FrameCounter % gs.m_SortNthFrame == 0)
                    {
                        // objet qui n'etait pas dessine a l'image precedente (sequence qui prend la releve, reprise) :
                        // positions a l'instant courant AVANT le tri ; sinon le tri utilise des positions perimees (jamais
                        // calculees ou d'un autre instant) et l'ordre de dessin est faux une image : clignotement a
                        // chaque changement de sequence (03/12/2026)
                        if (gs.m_Is4D > 0.5f && gs.m_DerniereImageTriee < Time.frameCount - 1)
                        {
                            gs.CalcViewData(cmb, cam, eye);
                            ++Gaussian4DSplatRenderer.vuesAvantTri;
                        }
                        gs.m_DerniereImageTriee = Time.frameCount;
                        gs.SortPoints(cmb, cam, matrix);
                    }
                    ++gs.m_FrameCounter;
                }
                if (!draw)
                    return matComposite;
                // cache view
                kvp.Item2.Clear();
                Material displayMat = gs.m_RenderMode switch
                {
                    Gaussian4DSplatRenderer.RenderMode.DebugPoints => gs.m_MatDebugPoints,
                    Gaussian4DSplatRenderer.RenderMode.DebugPointIndices => gs.m_MatDebugPoints,
                    Gaussian4DSplatRenderer.RenderMode.DebugBoxes => gs.m_MatDebugBoxes,
                    Gaussian4DSplatRenderer.RenderMode.DebugChunkBounds => gs.m_MatDebugBoxes,
                    _ => gs.m_MatSplats
                };
                // carte d'ombre (05/12/2026) : shader « Render Splats Shadow » (materiau fourni par l'hote)
                if (Gaussian4DLighting.sansEclairage && Gaussian4DSplatRenderer.shadowMaterial != null)
                    displayMat = Gaussian4DSplatRenderer.shadowMaterial;
                if (displayMat == null)
                    return matComposite;

                gs.SetAssetDataOnMaterial(mpb);
                mpb.SetBuffer(Gaussian4DSplatRenderer.Props.SplatChunks, gs.m_GpuChunks);

                mpb.SetBuffer(Gaussian4DSplatRenderer.Props.SplatViewData, gs.m_GpuView);

                mpb.SetBuffer(Gaussian4DSplatRenderer.Props.OrderBuffer, gs.m_GpuSortKeys);
                mpb.SetFloat(Gaussian4DSplatRenderer.Props.SplatScale, gs.m_SplatScale);
                mpb.SetFloat(Gaussian4DSplatRenderer.Props.SplatOpacityScale, gs.m_OpacityScale);
                mpb.SetFloat(Gaussian4DSplatRenderer.Props.SplatSize, gs.m_PointDisplaySize);
                mpb.SetInteger(Gaussian4DSplatRenderer.Props.SHOrder, gs.m_SHOrder);
                mpb.SetInteger(Gaussian4DSplatRenderer.Props.SHOnly, gs.m_SHOnly ? 1 : 0);
                mpb.SetInteger(Gaussian4DSplatRenderer.Props.DisplayIndex, gs.m_RenderMode == Gaussian4DSplatRenderer.RenderMode.DebugPointIndices ? 1 : 0);
                mpb.SetInteger(Gaussian4DSplatRenderer.Props.DisplayChunks, gs.m_RenderMode == Gaussian4DSplatRenderer.RenderMode.DebugChunkBounds ? 1 : 0);

                cmb.BeginSample(s_ProfCalcView);
                gs.CalcViewData(cmb, cam, eye);
                cmb.EndSample(s_ProfCalcView);

                // draw
                int indexCount = 6;
                int instanceCount = gs.splatCount;
                MeshTopology topology = MeshTopology.Triangles;
                if (gs.m_RenderMode is Gaussian4DSplatRenderer.RenderMode.DebugBoxes or Gaussian4DSplatRenderer.RenderMode.DebugChunkBounds)
                    indexCount = 36;
                if (gs.m_RenderMode == Gaussian4DSplatRenderer.RenderMode.DebugChunkBounds)
                    instanceCount = gs.m_GpuChunksValid ? gs.m_GpuChunks.count : 0;

                cmb.BeginSample(s_ProfDraw);
                cmb.DrawProcedural(gs.m_GpuIndexBuffer, matrix, displayMat, 0, topology, indexCount, instanceCount, mpb);
                cmb.EndSample(s_ProfDraw);
            }
            return matComposite;
        }

        // ReSharper disable once MemberCanBePrivate.Global - used by HDRP/URP features that are not always compiled
        // ReSharper disable once UnusedMethodReturnValue.Global - used by HDRP/URP features that are not always compiled
        public CommandBuffer InitialClearCmdBuffer(Camera cam)
        {
            m_CommandBuffer ??= new CommandBuffer {name = "RenderGaussianSplats"};
            if (GraphicsSettings.currentRenderPipeline == null && cam != null && !m_CameraCommandBuffersDone.Contains(cam))
            {
                cam.AddCommandBuffer(CameraEvent.BeforeForwardAlpha, m_CommandBuffer);
                m_CameraCommandBuffersDone.Add(cam);
            }

            // get render target for all splats
            m_CommandBuffer.Clear();
            return m_CommandBuffer;
        }

        void OnPreCullCamera(Camera cam)
        {
            if (!GatherSplatsForCamera(cam))
                return;

            InitialClearCmdBuffer(cam);

            m_CommandBuffer.GetTemporaryRT(Gaussian4DSplatRenderer.Props.GaussianSplatRT, -1, -1, 0, FilterMode.Point, GraphicsFormat.R16G16B16A16_SFloat);
            m_CommandBuffer.SetRenderTarget(Gaussian4DSplatRenderer.Props.GaussianSplatRT, BuiltinRenderTextureType.CurrentActive);
            m_CommandBuffer.ClearRenderTarget(RTClearFlags.Color, new Color(0, 0, 0, 0), 0, 0);

            // We only need this to determine whether we're rendering into backbuffer or not. However, detection this
            // way only works in BiRP so only do it here.
            m_CommandBuffer.SetGlobalTexture(Gaussian4DSplatRenderer.Props.CameraTargetTexture, BuiltinRenderTextureType.CameraTarget);

            // une composition par groupe de meme mode de melange, du plus lointain au plus proche
            var groups = CompositeGroups();
            for (int g = groups.Count - 1; g >= 0; --g)
            {
                if (g != groups.Count - 1)
                {
                    m_CommandBuffer.SetRenderTarget(Gaussian4DSplatRenderer.Props.GaussianSplatRT, BuiltinRenderTextureType.CurrentActive);
                    m_CommandBuffer.ClearRenderTarget(RTClearFlags.Color, new Color(0, 0, 0, 0), 0, 0);
                }
                // add sorting, view calc and drawing commands for each splat object
                Material matComposite = SortAndRenderSplats(cam, m_CommandBuffer, groups[g].start, groups[g].end);

                // compose
                m_CommandBuffer.BeginSample(s_ProfCompose);
                m_CommandBuffer.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);
                m_CommandBuffer.DrawProcedural(Matrix4x4.identity, matComposite, 0, MeshTopology.Triangles, 3, 1);
                m_CommandBuffer.EndSample(s_ProfCompose);
            }
            m_CommandBuffer.ReleaseTemporaryRT(Gaussian4DSplatRenderer.Props.GaussianSplatRT);
        }
    }

    [ExecuteInEditMode]
    public class Gaussian4DSplatRenderer : MonoBehaviour
    {
        // derniere passe URP 4D (diagnostic) : vue(s), tailles, cible, retournement
        public static string lastPassInfo = "";

        // donnees sur le GPU mais rien de dessine (ni tri, ni calcul de vue) : sequence suivante preparee d'avance par
        // Gaussian4DSequencePlayer, montree a sa premiere image
        [System.NonSerialized] public bool suspended;
        // derniere image ou cet objet a ete trie ; positions calculees avant le tri si ce n'etait pas l'image precedente
        [System.NonSerialized] internal int m_DerniereImageTriee = -10;
        public static int vuesAvantTri;
        // fondu enchaine (Gaussian4DSequencePlayer, 24/11/2026) : gaussiennes [0, junctionSplit) du cote 1, les suivantes
        // du cote 2 ; opacite de chaque cote ponderee a densite constante, a' = 1 - (1 - a)^w (junctionWeights.x, .y) ;
        // 0 : aucune ponderation (rendu inchange) ; int.MaxValue : tout le modele avec junctionWeights.x
        [System.NonSerialized] public int junctionSplit;
        [System.NonSerialized] public Vector2 junctionWeights = Vector2.one;

        // Vues hors ecran (passe URP 4D) : images supplementaires des gaussiennes, dessinees dans le rendu de la camera
        // principale avant ses objets opaques, sans tri (couverture : l'alpha accumule ne depend pas de l'ordre), une
        // fois par image ; par exemple la silhouette vue du dessus d'une ombre au sol, sans deuxieme camera.
        public class OffscreenView
        {
            public bool enabled = true;
            public RenderTexture target;            // couleur (alpha = couverture) et profondeur ; ARGBHalf conseille
            public Matrix4x4 view, projection;      // matrices de la vue (projection non convertie pour le GPU)
            public System.Action<CommandBuffer> after;   // traitement de l'image juste apres (flou...)
            public System.Func<Gaussian4DSplatRenderer, bool> filter;   // rendus dessines (null : tous) ; 05/12/2026
            public System.Action<CommandBuffer> extra;   // dessins ajoutes apres les gaussiennes, avant after (maillages...)
            // cartes d'ombre (05/12/2026, Gaussian4DLighting) : seconde cible gardee (sinon temporaire), rectangle en pixels
            // (Unity : origine en bas a gauche ; vide = toute l'image), effacement, passe d'ombre (gaussiennes tramees)
            public RenderTexture depthTarget;
            public Rect viewport;
            public bool clear = true;
            public bool shadowPass;
        }
        public static readonly System.Collections.Generic.List<OffscreenView> offscreenViews = new();
        // materiau des cartes d'ombre (shader « Gaussian Splatting/Render Splats Shadow »), fourni par l'hote ; sans lui,
        // les vues en passe d'ombre dessinent les gaussiennes comme d'habitude
        public static Material shadowMaterial;

        // Casque (deux yeux en une passe) : taille de l'image des gaussiennes par rapport a celle de l'oeil (1 = meme
        // taille). En dessous, les gaussiennes sont dessinees dans une image plus petite puis agrandies avec lissage a la
        // composition : moins de pixels a remplir (le Quest 3 ralentit avec la place du modele a l'ecran), modele un peu
        // plus doux. Sans effet hors casque.
        public static float stereoResolutionScale = 1f;

        // cameras qui n'ont besoin que de la couverture (alpha) des gaussiennes, par exemple la silhouette d'une ombre :
        // dessinees sans tri. L'alpha accumule (1 - produit des 1 - a) ne depend pas de l'ordre, seule la couleur en
        // depend : meme silhouette, sans le tri par camera.
        public static readonly System.Collections.Generic.HashSet<Camera> coverageOnlyCameras = new();
        public enum RenderMode
        {
            Splats,
            DebugPoints,
            DebugPointIndices,
            DebugBoxes,
            DebugChunkBounds,
        }
        // eclairage (05/12/2026, Gaussian4DLighting) : couleur captee x lumieres de la scene ; non eclaire par defaut
        [System.NonSerialized] public bool m_Lit;
        // ombres recues (05/12/2026, atlas de Gaussian4DLighting) ; seulement si eclaire
        [System.NonSerialized] public bool m_ReceiveShadows;
        public GaussianSplatAsset m_Asset;

        [Tooltip("Rendering order compared to other splats. Within same order splats are sorted by distance. Higher order splats render 'on top of' lower order splats.")]
        public int m_RenderOrder;
        [Range(0.1f, 2.0f)] [Tooltip("Additional scaling factor for the splats")]
        public float m_SplatScale = 1.0f;
        public float m_MaxSplatSize = 0f;
        [HideInInspector] public float m_MinSplatOpacity = 0f;
        [HideInInspector] public float m_TemporalCutoff = 0.05f;
        public float m_Is4D = 0f;
        bool m_CSInstanced = false;
        [Range(0.05f, 20.0f)]
        [Tooltip("Additional scaling factor for opacity")]
        public float m_OpacityScale = 1.0f;
        [Range(0, 3)] [Tooltip("Spherical Harmonics order to use")]
        public int m_SHOrder = 3;
        [Tooltip("Show only Spherical Harmonics contribution, using gray color")]
        public bool m_SHOnly;
        [Range(1,30)] [Tooltip("Sort splats only every N frames")]
        public int m_SortNthFrame = 1;
        [Tooltip("4D : tri evite quand l'instant dessine n'a pas change et que la camera a peu bouge (moins de 1 % du rayon du modele vu) : pause, image tenue, mise en memoire. En lecture l'instant change a chaque image : tri a chaque image comme avant")]
        public bool m_SkipStillSorts = true;
        // tris evites (tous les objets, depuis le lancement ; diagnostic)
        public static int sortsSkipped;
        [Tooltip("Melange des splats en sRGB, comme a l'entrainement et dans le lecteur navigateur (contours et zones translucides fideles). Decoche : melange lineaire d'origine (aras-p), qui eclaircit les zones translucides.")]
        public bool m_SRGBBlending = true;

        public RenderMode m_RenderMode = RenderMode.Splats;
        [Range(1.0f,15.0f)] public float m_PointDisplaySize = 3.0f;

        public GaussianCutout[] m_Cutouts;
        [Tooltip("Filtres de couleur (colorimetrie, filtre HSV) ; vide = le Gaussian4DColorFilters d'un parent, s'il y en a un")]
        public Gaussian4DColorFilters m_ColorFilters;
        Gaussian4DColorFilters m_FiltresParent;
        int m_FiltresImage = -1;

        // filtres de couleur appliques a ce modele : ceux donnes, sinon ceux d'un parent (cherches une fois par image)
        Gaussian4DColorFilters FiltresCouleur()
        {
            if (m_ColorFilters) return m_ColorFilters;
            if (m_FiltresImage != Time.frameCount)
            {
                m_FiltresImage = Time.frameCount;
                m_FiltresParent = GetComponentInParent<Gaussian4DColorFilters>();
            }
            return m_FiltresParent;
        }

        public Shader m_ShaderSplats;
        public Shader m_ShaderComposite;
        public Shader m_ShaderDebugPoints;
        public Shader m_ShaderDebugBoxes;
        [Tooltip("Gaussian splatting compute shader")]
        public ComputeShader m_CSSplatUtilities;
        [Tooltip("Ombre des gaussiennes dans les cartes d'ombre d'URP (Hidden/ITHACA/GaussiennesOmbreURP)")]
        public Shader m_ShaderOmbreUrp;
        // projette son ombre dans les cartes d'ombre d'URP (12/12/2026, export Unity étape 3 ; réglé à chaque image par
        // l'hôte, ex. MontageSegment « op ») : centre, taille et opacité de chaque gaussienne écrits par le calcul de vue
        [System.NonSerialized] public bool m_CastUrpShadows;
        // effets visuels des montages (12/12/2026, étape 5 ; GaussianEffets.hlsl) : 4 effets × 4 float4 en repère objet,
        // réglés à chaque image par l'hôte (MontageSegment, MontageEffets.Valeurs) ; m_EffetsN = 0 : aucun
        [System.NonSerialized] public readonly Vector4[] m_Effets = new Vector4[16];
        [System.NonSerialized] public int m_EffetsN;
        static readonly int s_FxId = Shader.PropertyToID("_Fx"), s_FxNId = Shader.PropertyToID("_FxN");
        GraphicsBuffer m_GpuOmbre;
        static GraphicsBuffer s_OmbreVide;
        Gaussian4DOmbreUrp m_OmbreUrp;
        static readonly int s_OmbreId = Shader.PropertyToID("_SplatOmbre"), s_OmbreOnId = Shader.PropertyToID("_SplatOmbreOn");

        int m_SplatCount; // initially same as asset splat count, but editing can change this
        GraphicsBuffer m_GpuSortDistances;
        internal GraphicsBuffer m_GpuSortKeys;
        GraphicsBuffer m_GpuPosDisplaced;
        int m_PosDisplacedReady;
        float m_PosDisplacedTime;            // instant des positions deplacees (dernier calcul de vue)
        // dernier tri (28/11/2026, tri evite) : camera, matrice objet -> vue, instant des positions triees
        bool m_TriValide;
        int m_TriCamera;
        Matrix4x4 m_TriMV;
        float m_TriTemps;
        GraphicsBuffer m_GpuPosData;
        GraphicsBuffer m_GpuOtherData;
        GraphicsBuffer m_GpuSHData;
        Texture m_GpuColorData;
        internal GraphicsBuffer m_GpuChunks;
        internal bool m_GpuChunksValid;
        internal GraphicsBuffer m_GpuView;
        public GraphicsBuffer m_GpuTemporalDummy;
        [HideInInspector] public float m_TemporalCurrentTime = 0f;

        // Format du buffer temporel pour Splat4DUtilities.compute (_TemporalMode) : 0 = 4C4D, 1 = FreeTimeGS.
        // Lu sur l'asset : les assets crees avant FreeTimeGS valent 0 (comportement inchange).
        // 2 = HD 4DGS (.trgz, 21/11/2026)
        float TemporalMode => m_Asset == null ? 0f : m_Asset.temporalFormat == GaussianSplatAsset.TemporalFormat.FreeTimeGS ? 1f
            : m_Asset.temporalFormat == GaussianSplatAsset.TemporalFormat.Trigs ? 2f : 0f;
        internal GraphicsBuffer m_GpuIndexBuffer;

        // these buffers are only for splat editing, and are lazily created
        GraphicsBuffer m_GpuEditCutouts;
        GraphicsBuffer m_GpuEditCountsBounds;
        GraphicsBuffer m_GpuEditSelected;
        GraphicsBuffer m_GpuEditDeleted;
        GraphicsBuffer m_GpuEditSelectedMouseDown; // selection state at start of operation
        GraphicsBuffer m_GpuEditPosMouseDown; // position state at start of operation
        GraphicsBuffer m_GpuEditOtherMouseDown; // rotation/scale state at start of operation

        GpuSorting m_Sorter;
        GpuSorting.Args m_SorterArgs;

        internal Material m_MatSplats;
        internal Material m_MatComposite;
        internal Material m_MatDebugPoints;
        internal Material m_MatDebugBoxes;

        internal int m_FrameCounter;
        GaussianSplatAsset m_PrevAsset;
        Hash128 m_PrevHash;
        bool m_Registered;

        static readonly ProfilerMarker s_ProfSort = new(ProfilerCategory.Render, "GaussianSplat.Sort", MarkerFlags.SampleGPU);

        internal static class Props
        {
            public static readonly int SplatPos = Shader.PropertyToID("_SplatPos");
            public static readonly int SplatOther = Shader.PropertyToID("_SplatOther");
            public static readonly int SplatSH = Shader.PropertyToID("_SplatSH");
            public static readonly int SplatColor = Shader.PropertyToID("_SplatColor");
            public static readonly int SplatSelectedBits = Shader.PropertyToID("_SplatSelectedBits");
            public static readonly int SplatDeletedBits = Shader.PropertyToID("_SplatDeletedBits");
            public static readonly int SplatBitsValid = Shader.PropertyToID("_SplatBitsValid");
            public static readonly int SplatFormat = Shader.PropertyToID("_SplatFormat");
            public static readonly int SplatChunks = Shader.PropertyToID("_SplatChunks");
            public static readonly int SplatChunkCount = Shader.PropertyToID("_SplatChunkCount");
            public static readonly int SplatViewData = Shader.PropertyToID("_SplatViewData");
            public static readonly int OrderBuffer = Shader.PropertyToID("_OrderBuffer");
            public static readonly int SplatScale = Shader.PropertyToID("_SplatScale");
            public static readonly int MaxSplatSize = Shader.PropertyToID("_MaxSplatSize");
            public static readonly int MinSplatOpacity = Shader.PropertyToID("_MinSplatOpacity");
            public static readonly int TemporalCutoff = Shader.PropertyToID("_TemporalCutoff");
            public static readonly int Is4D = Shader.PropertyToID("_Is4D");
            public static readonly int TemporalMode = Shader.PropertyToID("_TemporalMode");
            public static readonly int SplatOpacityScale = Shader.PropertyToID("_SplatOpacityScale");
            public static readonly int JunctionSplit = Shader.PropertyToID("_JunctionSplit");
            public static readonly int JunctionWeights = Shader.PropertyToID("_JunctionWeights");
            public static readonly int SplatSize = Shader.PropertyToID("_SplatSize");
            public static readonly int SplatCount = Shader.PropertyToID("_SplatCount");
            public static readonly int SHOrder = Shader.PropertyToID("_SHOrder");
            public static readonly int SHOnly = Shader.PropertyToID("_SHOnly");
            public static readonly int DisplayIndex = Shader.PropertyToID("_DisplayIndex");
            public static readonly int DisplayChunks = Shader.PropertyToID("_DisplayChunks");
            public static readonly int GaussianSplatRT = Shader.PropertyToID("_GaussianSplatRT");
            public static readonly int SplatSortKeys = Shader.PropertyToID("_SplatSortKeys");
            public static readonly int SplatSortDistances = Shader.PropertyToID("_SplatSortDistances");
            public static readonly int SplatPosDisplaced = Shader.PropertyToID("_SplatPosDisplaced");
            public static readonly int PosDisplacedReady = Shader.PropertyToID("_PosDisplacedReady");
            public static readonly int SrcBuffer = Shader.PropertyToID("_SrcBuffer");
            public static readonly int DstBuffer = Shader.PropertyToID("_DstBuffer");
            public static readonly int BufferSize = Shader.PropertyToID("_BufferSize");
            public static readonly int MatrixMV = Shader.PropertyToID("_MatrixMV");
            public static readonly int MatrixVPEye = Shader.PropertyToID("_MatrixVPEye");
            public static readonly int MatrixPEye = Shader.PropertyToID("_MatrixPEye");
            public static readonly int UseEyeMatrices = Shader.PropertyToID("_UseEyeMatrices");
            public static readonly int MatrixObjectToWorld = Shader.PropertyToID("_MatrixObjectToWorld");
            public static readonly int MatrixWorldToObject = Shader.PropertyToID("_MatrixWorldToObject");
            public static readonly int VecScreenParams = Shader.PropertyToID("_VecScreenParams");
            public static readonly int VecWorldSpaceCameraPos = Shader.PropertyToID("_VecWorldSpaceCameraPos");
            public static readonly int CameraTargetTexture = Shader.PropertyToID("_CameraTargetTexture");
            public static readonly int SelectionCenter = Shader.PropertyToID("_SelectionCenter");
            public static readonly int SelectionDelta = Shader.PropertyToID("_SelectionDelta");
            public static readonly int SelectionDeltaRot = Shader.PropertyToID("_SelectionDeltaRot");
            public static readonly int SplatCutoutsCount = Shader.PropertyToID("_SplatCutoutsCount");
            public static readonly int SplatCutouts = Shader.PropertyToID("_SplatCutouts");
            public static readonly int SelectionMode = Shader.PropertyToID("_SelectionMode");
            public static readonly int SplatPosMouseDown = Shader.PropertyToID("_SplatPosMouseDown");
            public static readonly int SplatOtherMouseDown = Shader.PropertyToID("_SplatOtherMouseDown");
        }

        [field: NonSerialized] public bool editModified { get; private set; }
        [field: NonSerialized] public uint editSelectedSplats { get; private set; }
        [field: NonSerialized] public uint editDeletedSplats { get; private set; }
        [field: NonSerialized] public uint editCutSplats { get; private set; }
        [field: NonSerialized] public Bounds editSelectedBounds { get; private set; }

        public GaussianSplatAsset asset => m_Asset;
        public int splatCount => m_SplatCount;

        enum KernelIndices
        {
            SetIndices,
            CalcDistances,
            CalcViewData,
            UpdateEditData,
            InitEditData,
            ClearBuffer,
            InvertSelection,
            SelectAll,
            OrBuffers,
            SelectionUpdate,
            TranslateSelection,
            RotateSelection,
            ScaleSelection,
            ExportData,
            CopySplats,
        }

        public bool HasValidAsset =>
            m_Asset != null &&
            m_Asset.splatCount > 0 &&
            m_Asset.formatVersion == GaussianSplatAsset.kCurrentVersion &&
            (m_Asset.gpuData != null ||
             (m_Asset.posData != null &&
              m_Asset.otherData != null &&
              m_Asset.shData != null &&
              m_Asset.colorData != null));
        public bool HasValidRenderSetup => m_GpuPosData != null && m_GpuOtherData != null && m_GpuChunks != null;

        const int kGpuViewDataSize = 40;

        void CreateResourcesForAsset()
        {
            if (!HasValidAsset)
                return;

            m_Is4D = 0f; // reset, le player 4D le remet a 1 si present
            m_SplatCount = asset.splatCount;
            if (asset.gpuData != null)
            {
                // modele deja sur le GPU (envoye par morceaux) : adopte sans copie ; il reste a l'asset
                var g = asset.gpuData;
                if (!g.complete) { g.Upload(long.MaxValue); ++GaussianSplatGpuData.forcedUploads; }
                m_GpuPosData = g.pos; m_GpuOtherData = g.other; m_GpuSHData = g.sh; m_GpuColorData = g.color;
                m_GpuChunks = g.chunks; m_GpuChunksValid = g.chunksValid;
            }
            else
            {
            m_GpuPosData = new GraphicsBuffer(GraphicsBuffer.Target.Raw | GraphicsBuffer.Target.CopySource, (int) (asset.posData.dataSize / 4), 4) { name = "GaussianPosData" };
            m_GpuPosData.SetData(asset.posData.GetData<uint>());
            m_GpuOtherData = new GraphicsBuffer(GraphicsBuffer.Target.Raw | GraphicsBuffer.Target.CopySource, (int) (asset.otherData.dataSize / 4), 4) { name = "GaussianOtherData" };
            m_GpuOtherData.SetData(asset.otherData.GetData<uint>());
            m_GpuSHData = new GraphicsBuffer(GraphicsBuffer.Target.Raw, (int) (asset.shData.dataSize / 4), 4) { name = "GaussianSHData" };
            m_GpuSHData.SetData(asset.shData.GetData<uint>());
            var (texWidth, texHeight) = GaussianSplatAsset.CalcTextureSize(asset.splatCount);
            var texFormat = GaussianSplatAsset.ColorFormatToGraphics(asset.colorFormat);
            var tex = new Texture2D(texWidth, texHeight, texFormat, TextureCreationFlags.DontInitializePixels | TextureCreationFlags.IgnoreMipmapLimit | TextureCreationFlags.DontUploadUponCreate) { name = "GaussianColorData" };
            tex.SetPixelData(asset.colorData.GetData<byte>(), 0);
            tex.Apply(false, true);
            m_GpuColorData = tex;
            if (asset.chunkData != null && asset.chunkData.dataSize != 0)
            {
                m_GpuChunks = new GraphicsBuffer(GraphicsBuffer.Target.Structured,
                    (int) (asset.chunkData.dataSize / UnsafeUtility.SizeOf<GaussianSplatAsset.ChunkInfo>()),
                    UnsafeUtility.SizeOf<GaussianSplatAsset.ChunkInfo>()) {name = "GaussianChunkData"};
                m_GpuChunks.SetData(asset.chunkData.GetData<GaussianSplatAsset.ChunkInfo>());
                m_GpuChunksValid = true;
            }
            else
            {
                // just a dummy chunk buffer
                m_GpuChunks = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1,
                    UnsafeUtility.SizeOf<GaussianSplatAsset.ChunkInfo>()) {name = "GaussianChunkData"};
                m_GpuChunksValid = false;
            }
            }

            m_GpuView = new GraphicsBuffer(GraphicsBuffer.Target.Structured, m_Asset.splatCount, kGpuViewDataSize);
            // Dummy temporal buffer (replaced by Gaussian4DPlayer at runtime)
            m_GpuTemporalDummy = new GraphicsBuffer(GraphicsBuffer.Target.Raw, 6, 4) { name = "GaussianTemporalDummy" };
            m_GpuTemporalDummy.SetData(new uint[6]);
            m_GpuIndexBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Index, 36, 2);
            // cube indices, most often we use only the first quad
            m_GpuIndexBuffer.SetData(new ushort[]
            {
                0, 1, 2, 1, 3, 2,
                4, 6, 5, 5, 6, 7,
                0, 2, 4, 4, 2, 6,
                1, 5, 3, 5, 7, 3,
                0, 4, 1, 4, 5, 1,
                2, 3, 6, 3, 7, 6
            });

            InitSortBuffers(splatCount);
        }

        void InitSortBuffers(int count)
        {
            m_GpuSortDistances?.Dispose();
            m_GpuSortKeys?.Dispose();
            m_GpuPosDisplaced?.Dispose();
            m_PosDisplacedReady = 0;
            m_TriValide = false;
            m_SorterArgs.resources.Dispose();

            EnsureSorterAndRegister();

            m_GpuSortDistances = new GraphicsBuffer(GraphicsBuffer.Target.Structured, count, 4) { name = "GaussianSplatSortDistances" };
            m_GpuSortKeys = new GraphicsBuffer(GraphicsBuffer.Target.Structured, count, 4) { name = "GaussianSplatSortIndices" };
            m_GpuPosDisplaced = new GraphicsBuffer(GraphicsBuffer.Target.Structured, count, 12) { name = "GaussianSplatPosDisplaced" };

            // init keys buffer to splat indices - via CommandBuffer local pour garantir binding+dispatch atomique
            // (sinon, CS partage entre plusieurs renderers => course sur le buffer de sort => streaks/non-deterministe)
            m_CSSplatUtilities.GetKernelThreadGroupSizes((int)KernelIndices.SetIndices, out uint gsX, out _, out _);
            {
                var initCmb = new CommandBuffer { name = "GaussianInitSortKeys" };
                initCmb.SetComputeBufferParam(m_CSSplatUtilities, (int)KernelIndices.SetIndices, Props.SplatSortKeys, m_GpuSortKeys);
                initCmb.SetComputeIntParam(m_CSSplatUtilities, Props.SplatCount, m_GpuSortDistances.count);
                initCmb.DispatchCompute(m_CSSplatUtilities, (int)KernelIndices.SetIndices, (m_GpuSortDistances.count + (int)gsX - 1)/(int)gsX, 1, 1);
                Graphics.ExecuteCommandBuffer(initCmb);
                initCmb.Release();
            }

            m_SorterArgs.inputKeys = m_GpuSortDistances;
            m_SorterArgs.inputValues = m_GpuSortKeys;
            m_SorterArgs.count = (uint)count;
            if (m_Sorter.Valid)
                m_SorterArgs.resources = GpuSorting.SupportResources.Load((uint)count);
        }

        bool resourcesAreSetUp => m_ShaderSplats != null && m_ShaderComposite != null && m_ShaderDebugPoints != null &&
                                  m_ShaderDebugBoxes != null && m_CSSplatUtilities != null && SystemInfo.supportsComputeShaders;

        public void EnsureMaterials()
        {
            if (m_MatSplats == null && resourcesAreSetUp)
            {
                m_MatSplats = new Material(m_ShaderSplats) {name = "GaussianSplats"};
                m_MatComposite = new Material(m_ShaderComposite) {name = "GaussianClearDstAlpha"};
                m_MatDebugPoints = new Material(m_ShaderDebugPoints) {name = "GaussianDebugPoints"};
                m_MatDebugBoxes = new Material(m_ShaderDebugBoxes) {name = "GaussianDebugBoxes"};
            }
        }

        public void EnsureSorterAndRegister()
        {
            if (m_Sorter == null && resourcesAreSetUp)
            {
                m_Sorter = new GpuSorting(m_CSSplatUtilities);
            }

            if (!m_Registered && resourcesAreSetUp)
            {
                Gaussian4DSplatRenderSystem.instance.RegisterSplat(this);
                m_Registered = true;
            }
        }

        void Reset()
        {
#if UNITY_EDITOR
            m_ShaderSplats = FindAssetByName<Shader>("RenderGaussianSplats");
            m_ShaderComposite = FindAssetByName<Shader>("GaussianComposite");
            m_ShaderDebugPoints = FindAssetByName<Shader>("GaussianDebugRenderPoints");
            m_ShaderDebugBoxes = FindAssetByName<Shader>("GaussianDebugRenderBoxes");
            m_CSSplatUtilities = FindAssetByName<ComputeShader>("Splat4DUtilities");
            m_ShaderOmbreUrp = FindAssetByName<Shader>("GaussiennesOmbreURP");
#endif
        }

#if UNITY_EDITOR
        // Auto-assignation des ressources (shaders + compute shader) a l'ajout du composant,
        // par recherche de nom dans AssetDatabase -- evite l'assignation manuelle des 5 champs
        // a chaque nouvelle installation du package (gain de temps).
        static T FindAssetByName<T>(string name) where T : UnityEngine.Object
        {
            var guids = UnityEditor.AssetDatabase.FindAssets($"{name} t:{typeof(T).Name}");
            if (guids.Length == 0) return null;
            var path = UnityEditor.AssetDatabase.GUIDToAssetPath(guids[0]);
            return UnityEditor.AssetDatabase.LoadAssetAtPath<T>(path);
        }
#endif

        public void OnEnable()
        {
            m_FrameCounter = 0;
            if (!resourcesAreSetUp)
                return;

            EnsureMaterials();
            EnsureSorterAndRegister();

            CreateResourcesForAsset();
            // m_PrevAsset/m_PrevHash ne sont normalement mis a jour que dans Update() lui-meme (pour
            // detecter un changement d'asset EN COURS DE ROUTE) -- sans cette initialisation ici, le
            // tout premier Update() apres CHAQUE OnEnable() les trouve encore a leur valeur par defaut,
            // differente de l'asset reel, et redeclenche a tort un second Dispose+CreateResourcesForAsset
            // qui reset m_Is4D et peut invalider un buffer temporel deja assigne par Gaussian4DPlayer.
            m_PrevAsset = m_Asset;
            m_PrevHash = m_Asset ? m_Asset.dataHash : new Hash128();
        }

        // Garantit que _SplatTemporal ne soit jamais bind sur une reference null : au tout
        // premier frame de Play, Gaussian4DPlayer.OnEnable() peut s'executer avant ou apres
        // Renderer.OnEnable() selon l'ordre de script Unity (non garanti sans configuration
        // explicite) -- dans le pire cas, m_GpuTemporalDummy pourrait etre momentanement null
        // entre la creation des ressources et la premiere reassignation par le player. On
        // recree ici un petit buffer factice de secours (identique a celui de
        // CreateResourcesForAsset()) plutot que de laisser Unity logger une erreur de binding.
        GraphicsBuffer EnsureTemporalBuffer()
        {
            if (m_GpuTemporalDummy == null)
            {
                m_GpuTemporalDummy = new GraphicsBuffer(GraphicsBuffer.Target.Raw, 6, 4) { name = "GaussianTemporalDummy" };
                m_GpuTemporalDummy.SetData(new uint[6]);
            }
            return m_GpuTemporalDummy;
        }

        /// <summary>Regard caméra (06/12/2026) : valeurs de Gaussian4DGaze.Step pour l'image en cours ; null = coupé.</summary>
        [System.NonSerialized] public Vector4[] gaze;
        static readonly int s_GzId = Shader.PropertyToID("_Gz");
        // poids du rig automatique (07/12/2026, Gaussian4DSequencePlayer) : 16 bits par gaussienne, ordre de l'asset ; null :
        // rig estime dans le shader
        [System.NonSerialized] public GraphicsBuffer gazeRig;
        static GraphicsBuffer s_RigVide;
        static readonly int s_GzRigId = Shader.PropertyToID("_GzRig"), s_GzRigOnId = Shader.PropertyToID("_GzRigOn");

        void SetAssetDataOnCS(CommandBuffer cmb, KernelIndices kernel)
        {
            ComputeShader cs = m_CSSplatUtilities;
            int kernelIndex = (int) kernel;
            cmb.SetComputeBufferParam(cs, kernelIndex, Props.SplatPos, m_GpuPosData);
            cmb.SetComputeBufferParam(cs, kernelIndex, Props.SplatChunks, m_GpuChunks);
            cmb.SetComputeBufferParam(cs, kernelIndex, Props.SplatOther, m_GpuOtherData);
            cmb.SetComputeBufferParam(cs, kernelIndex, Props.SplatSH, m_GpuSHData);
            cmb.SetComputeBufferParam(cs, kernelIndex, Shader.PropertyToID("_SplatTemporal"), EnsureTemporalBuffer());
            cmb.SetComputeFloatParam(cs, Shader.PropertyToID("_SplatCurrentTime"), m_TemporalCurrentTime);
            cmb.SetComputeTextureParam(cs, kernelIndex, Props.SplatColor, m_GpuColorData);
            cmb.SetComputeBufferParam(cs, kernelIndex, Props.SplatSelectedBits, m_GpuEditSelected ?? m_GpuPosData);
            cmb.SetComputeBufferParam(cs, kernelIndex, Props.SplatDeletedBits, m_GpuEditDeleted ?? m_GpuPosData);
            cmb.SetComputeBufferParam(cs, kernelIndex, Props.SplatViewData, m_GpuView);
            cmb.SetComputeBufferParam(cs, kernelIndex, Props.OrderBuffer, m_GpuSortKeys);

            cmb.SetComputeIntParam(cs, Props.SplatBitsValid, m_GpuEditSelected != null && m_GpuEditDeleted != null ? 1 : 0);
            uint format = (uint)m_Asset.posFormat | ((uint)m_Asset.scaleFormat << 8) | ((uint)m_Asset.shFormat << 16);
            cmb.SetComputeIntParam(cs, Props.SplatFormat, (int)format);
            cmb.SetComputeIntParam(cs, Props.SplatCount, m_SplatCount);
            cmb.SetComputeIntParam(cs, Props.SplatChunkCount, m_GpuChunksValid ? m_GpuChunks.count : 0);

            UpdateCutoutsBuffer();
            cmb.SetComputeIntParam(cs, Props.SplatCutoutsCount, m_Cutouts?.Length ?? 0);
            cmb.SetComputeBufferParam(cs, kernelIndex, Props.SplatCutouts, m_GpuEditCutouts);
        }

        internal void SetAssetDataOnMaterial(MaterialPropertyBlock mat)
        {
            mat.SetBuffer(Props.SplatPos, m_GpuPosData);
            mat.SetBuffer(Props.SplatOther, m_GpuOtherData);
            mat.SetBuffer(Props.SplatSH, m_GpuSHData);
            mat.SetBuffer(Shader.PropertyToID("_SplatTemporal"), EnsureTemporalBuffer());
            mat.SetFloat(Shader.PropertyToID("_SplatCurrentTime"), m_TemporalCurrentTime);
            mat.SetTexture(Props.SplatColor, m_GpuColorData);
            mat.SetBuffer(Props.SplatSelectedBits, m_GpuEditSelected ?? m_GpuPosData);
            mat.SetBuffer(Props.SplatDeletedBits, m_GpuEditDeleted ?? m_GpuPosData);
            mat.SetInt(Props.SplatBitsValid, m_GpuEditSelected != null && m_GpuEditDeleted != null ? 1 : 0);
            uint format = (uint)m_Asset.posFormat | ((uint)m_Asset.scaleFormat << 8) | ((uint)m_Asset.shFormat << 16);
            mat.SetInteger(Props.SplatFormat, (int)format);
            mat.SetInteger(Props.SplatCount, m_SplatCount);
            mat.SetInteger(Props.SplatChunkCount, m_GpuChunksValid ? m_GpuChunks.count : 0);
        }

        // les buffers d'un modele envoye par morceaux (GaussianSplatGpuData) restent a leur asset
        static void DisposeBuffer(ref GraphicsBuffer buf)
        {
            if (!GaussianSplatGpuData.Owns(buf)) buf?.Dispose();
            buf = null;
        }

        void DisposeResourcesForAsset()
        {
            if (!GaussianSplatGpuData.Owns(m_GpuColorData)) DestroyImmediate(m_GpuColorData);
            m_GpuColorData = null;

            DisposeBuffer(ref m_GpuPosData);
            DisposeBuffer(ref m_GpuOtherData);
            DisposeBuffer(ref m_GpuSHData);
            DisposeBuffer(ref m_GpuChunks);

            DisposeBuffer(ref m_GpuView);
            DisposeBuffer(ref m_GpuTemporalDummy);
            DisposeBuffer(ref m_GpuIndexBuffer);
            DisposeBuffer(ref m_GpuSortDistances);
            DisposeBuffer(ref m_GpuSortKeys);
            DisposeBuffer(ref m_GpuPosDisplaced);
            m_OmbrePrete = false;
            m_OmbreUrp?.Maj(false, null, null, 0, default, 0);
            m_GpuOmbre?.Dispose(); m_GpuOmbre = null;

            DisposeBuffer(ref m_GpuEditSelectedMouseDown);
            DisposeBuffer(ref m_GpuEditPosMouseDown);
            DisposeBuffer(ref m_GpuEditOtherMouseDown);
            DisposeBuffer(ref m_GpuEditSelected);
            DisposeBuffer(ref m_GpuEditDeleted);
            DisposeBuffer(ref m_GpuEditCountsBounds);
            DisposeBuffer(ref m_GpuEditCutouts);

            m_SorterArgs.resources.Dispose();

            m_SplatCount = 0;
            m_GpuChunksValid = false;
            m_PosDisplacedReady = 0;
            m_TriValide = false;

            editSelectedSplats = 0;
            editDeletedSplats = 0;
            editCutSplats = 0;
            editModified = false;
            editSelectedBounds = default;
        }

        public void OnDisable()
        {
            m_OmbreUrp?.Liberer();
            DisposeResourcesForAsset();
            Gaussian4DSplatRenderSystem.instance.UnregisterSplat(this);
            m_Registered = false;

            DestroyImmediate(m_MatSplats);
            DestroyImmediate(m_MatComposite);
            DestroyImmediate(m_MatDebugPoints);
            DestroyImmediate(m_MatDebugBoxes);
        }

        internal void CalcViewData(CommandBuffer cmb, Camera cam) => CalcViewData(cmb, cam, null);

        // eye : matrices d'un oeil du casque (deux yeux en une passe) ; null = celles de la camera
        internal void CalcViewData(CommandBuffer cmb, Camera cam, EyeView? eye)
        {
            if (cam.cameraType == CameraType.Preview)
                return;

            var tr = transform;

            Matrix4x4 matView = eye?.view ?? cam.worldToCameraMatrix;
            Matrix4x4 matO2W = tr.localToWorldMatrix;
            Matrix4x4 matW2O = tr.worldToLocalMatrix;
            int screenW = cam.pixelWidth, screenH = cam.pixelHeight;
            int eyeW = XRSettings.eyeTextureWidth, eyeH = XRSettings.eyeTextureHeight;
            Vector4 screenPar = new Vector4(eyeW != 0 ? eyeW : screenW, eyeH != 0 ? eyeH : screenH, 0, 0);
            // taille de l'image de la vue (une camera ordinaire, ex. vue du dessus, dans une application avec casque n'a
            // pas la taille d'un oeil)
            if (eye.HasValue && eye.Value.screenSize.x > 0) screenPar = new Vector4(eye.Value.screenSize.x, eye.Value.screenSize.y, 0, 0);
            Vector4 camPos = eye?.position ?? cam.transform.position;

            // calculate view dependent data for each splat
            SetAssetDataOnCS(cmb, KernelIndices.CalcViewData);

            cmb.SetComputeFloatParam(m_CSSplatUtilities, Props.UseEyeMatrices, eye.HasValue ? 1f : 0f);
            if (eye.HasValue)
            {
                cmb.SetComputeMatrixParam(m_CSSplatUtilities, Props.MatrixVPEye, eye.Value.gpuProjection * eye.Value.view);
                cmb.SetComputeMatrixParam(m_CSSplatUtilities, Props.MatrixPEye, eye.Value.gpuProjection);
            }

            cmb.SetComputeMatrixParam(m_CSSplatUtilities, Props.MatrixMV, matView * matO2W);
            cmb.SetComputeMatrixParam(m_CSSplatUtilities, Props.MatrixObjectToWorld, matO2W);
            cmb.SetComputeMatrixParam(m_CSSplatUtilities, Props.MatrixWorldToObject, matW2O);

            cmb.SetComputeVectorParam(m_CSSplatUtilities, Props.VecScreenParams, screenPar);
            cmb.SetComputeVectorParam(m_CSSplatUtilities, Props.VecWorldSpaceCameraPos, camPos);
            cmb.SetComputeFloatParam(m_CSSplatUtilities, Props.SplatScale, m_SplatScale);
            cmb.SetComputeFloatParam(m_CSSplatUtilities, Props.MaxSplatSize, m_MaxSplatSize);
            cmb.SetComputeFloatParam(m_CSSplatUtilities, Props.MinSplatOpacity, m_MinSplatOpacity);
            cmb.SetComputeFloatParam(m_CSSplatUtilities, Props.TemporalCutoff, m_TemporalCutoff);
            cmb.SetComputeFloatParam(m_CSSplatUtilities, Props.Is4D, m_Is4D);
            cmb.SetComputeFloatParam(m_CSSplatUtilities, Props.SplatOpacityScale, m_OpacityScale);
            cmb.SetComputeIntParam(m_CSSplatUtilities, Props.JunctionSplit, junctionSplit);
            cmb.SetComputeVectorParam(m_CSSplatUtilities, Props.JunctionWeights, junctionWeights);
            cmb.SetComputeIntParam(m_CSSplatUtilities, Props.SHOrder, m_SHOrder);
            cmb.SetComputeIntParam(m_CSSplatUtilities, Props.SHOnly, m_SHOnly ? 1 : 0);
            Gaussian4DColorFilters.Pousser(FiltresCouleur(), cmb, m_CSSplatUtilities, matO2W);
            Gaussian4DLighting.Pousser(cmb, m_CSSplatUtilities, (int)KernelIndices.CalcViewData, m_Lit, m_ReceiveShadows);
            // regard caméra (06/12/2026, Gaussian4DGaze) : valeurs de l'image en cours, sinon rig coupé
            cmb.SetComputeVectorArrayParam(m_CSSplatUtilities, s_GzId, gaze ?? Gaussian4DGaze.Off);
            bool rig = gazeRig != null && gazeRig.IsValid();
            if (!rig && s_RigVide == null) s_RigVide = new GraphicsBuffer(GraphicsBuffer.Target.Raw, 1, 4) { name = "GzRigVide" };
            cmb.SetComputeBufferParam(m_CSSplatUtilities, (int)KernelIndices.CalcViewData, s_GzRigId, rig ? gazeRig : s_RigVide);
            cmb.SetComputeIntParam(m_CSSplatUtilities, s_GzRigOnId, rig ? 1 : 0);
            // effets des montages (état partagé du compute : toujours poussé)
            cmb.SetComputeIntParam(m_CSSplatUtilities, s_FxNId, m_EffetsN);
            if (m_EffetsN > 0) cmb.SetComputeVectorArrayParam(m_CSSplatUtilities, s_FxId, m_Effets);
            // ombre URP : centre, taille, opacité de chaque gaussienne
            bool ombre = m_CastUrpShadows && m_SplatCount > 0;
            if (ombre) EnsureOmbre();
            s_OmbreVide ??= new GraphicsBuffer(GraphicsBuffer.Target.Structured, 3, 16) { name = "GaussianSplatOmbreVide" };
            cmb.SetComputeBufferParam(m_CSSplatUtilities, (int)KernelIndices.CalcViewData, s_OmbreId, ombre ? m_GpuOmbre : s_OmbreVide);
            cmb.SetComputeIntParam(m_CSSplatUtilities, s_OmbreOnId, ombre ? 1 : 0);

            // re-pousser SplatCount + Is4D + temps JUSTE avant le dispatch (etat global du CS partage,
            // peut avoir ete change par le sort/un autre objet entre SetAssetDataOnCS et ici)
            cmb.SetComputeIntParam(m_CSSplatUtilities, Props.SplatCount, m_SplatCount);
            cmb.SetComputeFloatParam(m_CSSplatUtilities, Props.Is4D, m_Is4D);
            cmb.SetComputeFloatParam(m_CSSplatUtilities, Props.TemporalMode, TemporalMode);
            cmb.SetComputeFloatParam(m_CSSplatUtilities, Shader.PropertyToID("_SplatCurrentTime"), m_TemporalCurrentTime);
            // re-bind du buffer temporel JUSTE avant le dispatch : il differe entre 4D (vrai buffer) et 3D (dummy),
            // et le binding sur le kernel partage est ecrase par l'autre objet (cause du telescopage 4D-vs-3D)
            cmb.SetComputeBufferParam(m_CSSplatUtilities, (int)KernelIndices.CalcViewData, Shader.PropertyToID("_SplatTemporal"), EnsureTemporalBuffer());
            cmb.SetComputeBufferParam(m_CSSplatUtilities, (int)KernelIndices.CalcViewData, Props.SplatPosDisplaced, m_GpuPosDisplaced);
            m_CSSplatUtilities.GetKernelThreadGroupSizes((int)KernelIndices.CalcViewData, out uint gsX, out _, out _);
            cmb.DispatchCompute(m_CSSplatUtilities, (int)KernelIndices.CalcViewData, (m_GpuView.count + (int)gsX - 1)/(int)gsX, 1, 1);
            m_PosDisplacedReady = 1;
            m_PosDisplacedTime = m_TemporalCurrentTime;
        }

        // Tri evite (28/11/2026, comme la visionneuse du site) : la vue n'a "pas bouge" si, pour tout point de la sphere
        // englobante du modele (centre c, rayon r, repere objet), la profondeur et la place a l'ecran (lignes x, y, z de
        // la matrice objet -> vue) changent de moins de 1 % du rayon du modele vu : seules des gaussiennes a moins de 1 %
        // du rayon l'une derriere l'autre pourraient echanger leur place, ecart invisible au melange.
        bool VuePareille(Matrix4x4 A, Matrix4x4 B)
        {
            if (m_Asset == null) return false;
            Vector3 c = (m_Asset.boundsMin + m_Asset.boundsMax) * 0.5f;
            float r = Mathf.Max(1e-6f, (m_Asset.boundsMax - m_Asset.boundsMin).magnitude * 0.5f);
            float vu = new Vector3(B.m20, B.m21, B.m22).magnitude * r;
            for (int l = 0; l < 3; l++)
            {
                float da = B[l, 0] - A[l, 0], db = B[l, 1] - A[l, 1], dc = B[l, 2] - A[l, 2], dd = B[l, 3] - A[l, 3];
                if (Mathf.Abs(da * c.x + db * c.y + dc * c.z + dd) + Mathf.Sqrt(da * da + db * db + dc * dc) * r > 0.01f * vu) return false;
            }
            return true;
        }

        internal void SortPoints(CommandBuffer cmd, Camera cam, Matrix4x4 matrix)
        {
            if (cam.cameraType == CameraType.Preview)
                return;

            Matrix4x4 worldToCamMatrix = cam.worldToCameraMatrix;
            worldToCamMatrix.m20 *= -1;
            worldToCamMatrix.m21 *= -1;
            worldToCamMatrix.m22 *= -1;

            // tri evite (4D) : memes positions (instant du dernier calcul de vue = celui du dernier tri), meme camera, vue
            // pareille ; l'ordre du dernier tri reste dans m_GpuSortKeys
            Matrix4x4 mv = worldToCamMatrix * matrix;
            int camId = cam.GetInstanceID();
            if (m_SkipStillSorts && m_TriValide && m_Is4D > 0.5f && m_PosDisplacedReady == 1 && camId == m_TriCamera
                && m_PosDisplacedTime == m_TriTemps && VuePareille(m_TriMV, mv))
            {
                ++sortsSkipped;
                return;
            }
            m_TriValide = m_PosDisplacedReady == 1;
            m_TriCamera = camId;
            m_TriMV = mv;
            m_TriTemps = m_PosDisplacedTime;

            // calculate distance to the camera for each splat
            cmd.BeginSample(s_ProfSort);
            cmd.SetComputeBufferParam(m_CSSplatUtilities, (int)KernelIndices.CalcDistances, Props.SplatSortDistances, m_GpuSortDistances);
            cmd.SetComputeBufferParam(m_CSSplatUtilities, (int)KernelIndices.CalcDistances, Props.SplatSortKeys, m_GpuSortKeys);
            cmd.SetComputeBufferParam(m_CSSplatUtilities, (int)KernelIndices.CalcDistances, Props.SplatChunks, m_GpuChunks);
            cmd.SetComputeBufferParam(m_CSSplatUtilities, (int)KernelIndices.CalcDistances, Props.SplatPos, m_GpuPosData);
            cmd.SetComputeBufferParam(m_CSSplatUtilities, (int)KernelIndices.CalcDistances, Props.SplatPosDisplaced, m_GpuPosDisplaced);
            cmd.SetComputeFloatParam(m_CSSplatUtilities, Props.Is4D, m_Is4D);
            cmd.SetComputeFloatParam(m_CSSplatUtilities, Props.PosDisplacedReady, m_PosDisplacedReady);
            cmd.SetComputeIntParam(m_CSSplatUtilities, Props.SplatFormat, (int)m_Asset.posFormat);
            cmd.SetComputeMatrixParam(m_CSSplatUtilities, Props.MatrixMV, worldToCamMatrix * matrix);
            cmd.SetComputeIntParam(m_CSSplatUtilities, Props.SplatCount, m_SplatCount);
            cmd.SetComputeIntParam(m_CSSplatUtilities, Props.SplatChunkCount, m_GpuChunksValid ? m_GpuChunks.count : 0);
            m_CSSplatUtilities.GetKernelThreadGroupSizes((int)KernelIndices.CalcDistances, out uint gsX, out _, out _);
            cmd.DispatchCompute(m_CSSplatUtilities, (int)KernelIndices.CalcDistances, (m_GpuSortDistances.count + (int)gsX - 1)/(int)gsX, 1, 1);

            // sort the splats
            EnsureSorterAndRegister();
            m_Sorter.Dispatch(cmd, m_SorterArgs);
            cmd.EndSample(s_ProfSort);
        }

        bool m_OmbrePrete;

        // buffer de l'ombre URP (mis à zéro à la création : rien n'ombre avant le premier calcul de vue)
        void EnsureOmbre()
        {
            if (m_GpuOmbre != null && m_GpuOmbre.count == m_SplatCount * 3) return;
            m_GpuOmbre?.Dispose();
            m_GpuOmbre = new GraphicsBuffer(GraphicsBuffer.Target.Structured, m_SplatCount * 3, 16) { name = "GaussianSplatOmbreUrp" };   // centre et opacité, A1, A2
            m_GpuOmbre.SetData(new Vector4[m_SplatCount * 3]);
            m_OmbrePrete = true;
        }
        /// <summary>Diagnostic : état de l'ombre URP (demandée, données calculées, buffer).</summary>
        public string etatOmbreUrp => $"demandée {m_CastUrpShadows}, calculée {m_OmbrePrete}, buffer {(m_GpuOmbre != null)}, suspendu {suspended}, opacité {m_OpacityScale:0.##}, mises à jour {m_MajOmbre}, objet {(m_OmbreUrp != null ? m_OmbreUrp.Etat : "aucun")}";
        int m_MajOmbre;

        // ombre URP : objet « ombres seules » à jour (boîte du modèle, buffer), caché sinon
        void LateUpdate()
        {
            m_MajOmbre++;
            bool actif = m_CastUrpShadows && m_OmbrePrete && !suspended && m_OpacityScale > 0 && m_GpuOmbre != null && m_Asset != null && isActiveAndEnabled;
            if (m_CastUrpShadows && m_SplatCount > 0 && m_Asset != null) EnsureOmbre();
            if (!actif && m_OmbreUrp == null) return;
            m_OmbreUrp ??= new Gaussian4DOmbreUrp();
            Bounds b = default;
            if (actif)
            {
                var m = transform.localToWorldMatrix;
                Vector3 lo = m_Asset.boundsMin, hi = m_Asset.boundsMax;
                b = new Bounds(m.MultiplyPoint3x4(lo), Vector3.zero);
                for (int i = 1; i < 8; i++) b.Encapsulate(m.MultiplyPoint3x4(new Vector3((i & 1) != 0 ? hi.x : lo.x, (i & 2) != 0 ? hi.y : lo.y, (i & 4) != 0 ? hi.z : lo.z)));
            }
            m_OmbreUrp.Maj(actif, m_ShaderOmbreUrp, m_GpuOmbre, m_SplatCount, b, gameObject.layer);
        }

        public void Update()
        {
            var curHash = m_Asset ? m_Asset.dataHash : new Hash128();
            if (m_PrevAsset != m_Asset || m_PrevHash != curHash)
            {
                m_PrevAsset = m_Asset;
                m_PrevHash = curHash;
                if (resourcesAreSetUp)
                {
                    DisposeResourcesForAsset();
                    CreateResourcesForAsset();
                }
                else
                {
                    Debug.LogError($"{nameof(Gaussian4DSplatRenderer)} component is not set up correctly (Resource references are missing), or platform does not support compute shaders");
                }
            }
        }

        public void ActivateCamera(int index)
        {
            Camera mainCam = Camera.main;
            if (!mainCam)
                return;
            if (!m_Asset || m_Asset.cameras == null)
                return;

            var selfTr = transform;
            var camTr = mainCam.transform;
            var prevParent = camTr.parent;
            var cam = m_Asset.cameras[index];
            camTr.parent = selfTr;
            camTr.localPosition = cam.pos;
            camTr.localRotation = Quaternion.LookRotation(cam.axisZ, cam.axisY);
            camTr.parent = prevParent;
            camTr.localScale = Vector3.one;
#if UNITY_EDITOR
            UnityEditor.EditorUtility.SetDirty(camTr);
#endif
        }

        void ClearGraphicsBuffer(GraphicsBuffer buf)
        {
            m_CSSplatUtilities.SetBuffer((int)KernelIndices.ClearBuffer, Props.DstBuffer, buf);
            m_CSSplatUtilities.SetInt(Props.BufferSize, buf.count);
            m_CSSplatUtilities.GetKernelThreadGroupSizes((int)KernelIndices.ClearBuffer, out uint gsX, out _, out _);
            m_CSSplatUtilities.Dispatch((int)KernelIndices.ClearBuffer, (int)((buf.count+gsX-1)/gsX), 1, 1);
        }

        void UnionGraphicsBuffers(GraphicsBuffer dst, GraphicsBuffer src)
        {
            m_CSSplatUtilities.SetBuffer((int)KernelIndices.OrBuffers, Props.SrcBuffer, src);
            m_CSSplatUtilities.SetBuffer((int)KernelIndices.OrBuffers, Props.DstBuffer, dst);
            m_CSSplatUtilities.SetInt(Props.BufferSize, dst.count);
            m_CSSplatUtilities.GetKernelThreadGroupSizes((int)KernelIndices.OrBuffers, out uint gsX, out _, out _);
            m_CSSplatUtilities.Dispatch((int)KernelIndices.OrBuffers, (int)((dst.count+gsX-1)/gsX), 1, 1);
        }

        static float SortableUintToFloat(uint v)
        {
            uint mask = ((v >> 31) - 1) | 0x80000000u;
            return math.asfloat(v ^ mask);
        }

        public void UpdateEditCountsAndBounds()
        {
            if (m_GpuEditSelected == null)
            {
                editSelectedSplats = 0;
                editDeletedSplats = 0;
                editCutSplats = 0;
                editModified = false;
                editSelectedBounds = default;
                return;
            }

            m_CSSplatUtilities.SetBuffer((int)KernelIndices.InitEditData, Props.DstBuffer, m_GpuEditCountsBounds);
            m_CSSplatUtilities.Dispatch((int)KernelIndices.InitEditData, 1, 1, 1);

            using CommandBuffer cmb = new CommandBuffer();
            SetAssetDataOnCS(cmb, KernelIndices.UpdateEditData);
            cmb.SetComputeBufferParam(m_CSSplatUtilities, (int)KernelIndices.UpdateEditData, Props.DstBuffer, m_GpuEditCountsBounds);
            cmb.SetComputeIntParam(m_CSSplatUtilities, Props.BufferSize, m_GpuEditSelected.count);
            m_CSSplatUtilities.GetKernelThreadGroupSizes((int)KernelIndices.UpdateEditData, out uint gsX, out _, out _);
            cmb.DispatchCompute(m_CSSplatUtilities, (int)KernelIndices.UpdateEditData, (int)((m_GpuEditSelected.count+gsX-1)/gsX), 1, 1);
            Graphics.ExecuteCommandBuffer(cmb);

            uint[] res = new uint[m_GpuEditCountsBounds.count];
            m_GpuEditCountsBounds.GetData(res);
            editSelectedSplats = res[0];
            editDeletedSplats = res[1];
            editCutSplats = res[2];
            Vector3 min = new Vector3(SortableUintToFloat(res[3]), SortableUintToFloat(res[4]), SortableUintToFloat(res[5]));
            Vector3 max = new Vector3(SortableUintToFloat(res[6]), SortableUintToFloat(res[7]), SortableUintToFloat(res[8]));
            Bounds bounds = default;
            bounds.SetMinMax(min, max);
            if (bounds.extents.sqrMagnitude < 0.01)
                bounds.extents = new Vector3(0.1f,0.1f,0.1f);
            editSelectedBounds = bounds;
        }

        void UpdateCutoutsBuffer()
        {
            int bufferSize = m_Cutouts?.Length ?? 0;
            if (bufferSize == 0)
                bufferSize = 1;
            if (m_GpuEditCutouts == null || m_GpuEditCutouts.count != bufferSize)
            {
                m_GpuEditCutouts?.Dispose();
                m_GpuEditCutouts = new GraphicsBuffer(GraphicsBuffer.Target.Structured, bufferSize, UnsafeUtility.SizeOf<GaussianCutout.ShaderData>()) { name = "GaussianCutouts" };
            }

            NativeArray<GaussianCutout.ShaderData> data = new(bufferSize, Allocator.Temp);
            if (m_Cutouts != null)
            {
                var matrix = transform.localToWorldMatrix;
                for (var i = 0; i < m_Cutouts.Length; ++i)
                {
                    data[i] = GaussianCutout.GetShaderData(m_Cutouts[i], matrix);
                }
            }

            m_GpuEditCutouts.SetData(data);
            data.Dispose();
        }

        bool EnsureEditingBuffers()
        {
            if (!HasValidAsset || !HasValidRenderSetup)
                return false;

            if (m_GpuEditSelected == null)
            {
                var target = GraphicsBuffer.Target.Raw | GraphicsBuffer.Target.CopySource |
                             GraphicsBuffer.Target.CopyDestination;
                var size = (m_SplatCount + 31) / 32;
                m_GpuEditSelected = new GraphicsBuffer(target, size, 4) {name = "GaussianSplatSelected"};
                m_GpuEditSelectedMouseDown = new GraphicsBuffer(target, size, 4) {name = "GaussianSplatSelectedInit"};
                m_GpuEditDeleted = new GraphicsBuffer(target, size, 4) {name = "GaussianSplatDeleted"};
                m_GpuEditCountsBounds = new GraphicsBuffer(target, 3 + 6, 4) {name = "GaussianSplatEditData"}; // selected count, deleted bound, cut count, float3 min, float3 max
                ClearGraphicsBuffer(m_GpuEditSelected);
                ClearGraphicsBuffer(m_GpuEditSelectedMouseDown);
                ClearGraphicsBuffer(m_GpuEditDeleted);
            }
            return m_GpuEditSelected != null;
        }

        public void EditStoreSelectionMouseDown()
        {
            if (!EnsureEditingBuffers()) return;
            Graphics.CopyBuffer(m_GpuEditSelected, m_GpuEditSelectedMouseDown);
        }

        public void EditStorePosMouseDown()
        {
            if (m_GpuEditPosMouseDown == null)
            {
                m_GpuEditPosMouseDown = new GraphicsBuffer(m_GpuPosData.target | GraphicsBuffer.Target.CopyDestination, m_GpuPosData.count, m_GpuPosData.stride) {name = "GaussianSplatEditPosMouseDown"};
            }
            Graphics.CopyBuffer(m_GpuPosData, m_GpuEditPosMouseDown);
        }
        public void EditStoreOtherMouseDown()
        {
            if (m_GpuEditOtherMouseDown == null)
            {
                m_GpuEditOtherMouseDown = new GraphicsBuffer(m_GpuOtherData.target | GraphicsBuffer.Target.CopyDestination, m_GpuOtherData.count, m_GpuOtherData.stride) {name = "GaussianSplatEditOtherMouseDown"};
            }
            Graphics.CopyBuffer(m_GpuOtherData, m_GpuEditOtherMouseDown);
        }

        public void EditUpdateSelection(Vector2 rectMin, Vector2 rectMax, Camera cam, bool subtract)
        {
            if (!EnsureEditingBuffers()) return;

            Graphics.CopyBuffer(m_GpuEditSelectedMouseDown, m_GpuEditSelected);

            var tr = transform;
            Matrix4x4 matView = cam.worldToCameraMatrix;
            Matrix4x4 matO2W = tr.localToWorldMatrix;
            Matrix4x4 matW2O = tr.worldToLocalMatrix;
            int screenW = cam.pixelWidth, screenH = cam.pixelHeight;
            Vector4 screenPar = new Vector4(screenW, screenH, 0, 0);
            Vector4 camPos = cam.transform.position;

            using var cmb = new CommandBuffer { name = "SplatSelectionUpdate" };
            SetAssetDataOnCS(cmb, KernelIndices.SelectionUpdate);

            cmb.SetComputeMatrixParam(m_CSSplatUtilities, Props.MatrixMV, matView * matO2W);
            cmb.SetComputeMatrixParam(m_CSSplatUtilities, Props.MatrixObjectToWorld, matO2W);
            cmb.SetComputeMatrixParam(m_CSSplatUtilities, Props.MatrixWorldToObject, matW2O);

            cmb.SetComputeVectorParam(m_CSSplatUtilities, Props.VecScreenParams, screenPar);
            cmb.SetComputeVectorParam(m_CSSplatUtilities, Props.VecWorldSpaceCameraPos, camPos);

            cmb.SetComputeVectorParam(m_CSSplatUtilities, "_SelectionRect", new Vector4(rectMin.x, rectMax.y, rectMax.x, rectMin.y));
            cmb.SetComputeIntParam(m_CSSplatUtilities, Props.SelectionMode, subtract ? 0 : 1);

            DispatchUtilsAndExecute(cmb, KernelIndices.SelectionUpdate, m_SplatCount);
            UpdateEditCountsAndBounds();
        }

        public void EditTranslateSelection(Vector3 localSpacePosDelta)
        {
            if (!EnsureEditingBuffers()) return;

            using var cmb = new CommandBuffer { name = "SplatTranslateSelection" };
            SetAssetDataOnCS(cmb, KernelIndices.TranslateSelection);

            cmb.SetComputeVectorParam(m_CSSplatUtilities, Props.SelectionDelta, localSpacePosDelta);

            DispatchUtilsAndExecute(cmb, KernelIndices.TranslateSelection, m_SplatCount);
            UpdateEditCountsAndBounds();
            editModified = true;
        }

        public void EditRotateSelection(Vector3 localSpaceCenter, Matrix4x4 localToWorld, Matrix4x4 worldToLocal, Quaternion rotation)
        {
            if (!EnsureEditingBuffers()) return;
            if (m_GpuEditPosMouseDown == null || m_GpuEditOtherMouseDown == null) return; // should have captured initial state

            using var cmb = new CommandBuffer { name = "SplatRotateSelection" };
            SetAssetDataOnCS(cmb, KernelIndices.RotateSelection);

            cmb.SetComputeBufferParam(m_CSSplatUtilities, (int)KernelIndices.RotateSelection, Props.SplatPosMouseDown, m_GpuEditPosMouseDown);
            cmb.SetComputeBufferParam(m_CSSplatUtilities, (int)KernelIndices.RotateSelection, Props.SplatOtherMouseDown, m_GpuEditOtherMouseDown);
            cmb.SetComputeVectorParam(m_CSSplatUtilities, Props.SelectionCenter, localSpaceCenter);
            cmb.SetComputeMatrixParam(m_CSSplatUtilities, Props.MatrixObjectToWorld, localToWorld);
            cmb.SetComputeMatrixParam(m_CSSplatUtilities, Props.MatrixWorldToObject, worldToLocal);
            cmb.SetComputeVectorParam(m_CSSplatUtilities, Props.SelectionDeltaRot, new Vector4(rotation.x, rotation.y, rotation.z, rotation.w));

            DispatchUtilsAndExecute(cmb, KernelIndices.RotateSelection, m_SplatCount);
            UpdateEditCountsAndBounds();
            editModified = true;
        }


        public void EditScaleSelection(Vector3 localSpaceCenter, Matrix4x4 localToWorld, Matrix4x4 worldToLocal, Vector3 scale)
        {
            if (!EnsureEditingBuffers()) return;
            if (m_GpuEditPosMouseDown == null) return; // should have captured initial state

            using var cmb = new CommandBuffer { name = "SplatScaleSelection" };
            SetAssetDataOnCS(cmb, KernelIndices.ScaleSelection);

            cmb.SetComputeBufferParam(m_CSSplatUtilities, (int)KernelIndices.ScaleSelection, Props.SplatPosMouseDown, m_GpuEditPosMouseDown);
            cmb.SetComputeVectorParam(m_CSSplatUtilities, Props.SelectionCenter, localSpaceCenter);
            cmb.SetComputeMatrixParam(m_CSSplatUtilities, Props.MatrixObjectToWorld, localToWorld);
            cmb.SetComputeMatrixParam(m_CSSplatUtilities, Props.MatrixWorldToObject, worldToLocal);
            cmb.SetComputeVectorParam(m_CSSplatUtilities, Props.SelectionDelta, scale);

            DispatchUtilsAndExecute(cmb, KernelIndices.ScaleSelection, m_SplatCount);
            UpdateEditCountsAndBounds();
            editModified = true;
        }

        public void EditDeleteSelected()
        {
            if (!EnsureEditingBuffers()) return;
            UnionGraphicsBuffers(m_GpuEditDeleted, m_GpuEditSelected);
            EditDeselectAll();
            UpdateEditCountsAndBounds();
            if (editDeletedSplats != 0)
                editModified = true;
        }

        public void EditSelectAll()
        {
            if (!EnsureEditingBuffers()) return;
            using var cmb = new CommandBuffer { name = "SplatSelectAll" };
            SetAssetDataOnCS(cmb, KernelIndices.SelectAll);
            cmb.SetComputeBufferParam(m_CSSplatUtilities, (int)KernelIndices.SelectAll, Props.DstBuffer, m_GpuEditSelected);
            cmb.SetComputeIntParam(m_CSSplatUtilities, Props.BufferSize, m_GpuEditSelected.count);
            DispatchUtilsAndExecute(cmb, KernelIndices.SelectAll, m_GpuEditSelected.count);
            UpdateEditCountsAndBounds();
        }

        public void EditDeselectAll()
        {
            if (!EnsureEditingBuffers()) return;
            ClearGraphicsBuffer(m_GpuEditSelected);
            UpdateEditCountsAndBounds();
        }

        public void EditInvertSelection()
        {
            if (!EnsureEditingBuffers()) return;

            using var cmb = new CommandBuffer { name = "SplatInvertSelection" };
            SetAssetDataOnCS(cmb, KernelIndices.InvertSelection);
            cmb.SetComputeBufferParam(m_CSSplatUtilities, (int)KernelIndices.InvertSelection, Props.DstBuffer, m_GpuEditSelected);
            cmb.SetComputeIntParam(m_CSSplatUtilities, Props.BufferSize, m_GpuEditSelected.count);
            DispatchUtilsAndExecute(cmb, KernelIndices.InvertSelection, m_GpuEditSelected.count);
            UpdateEditCountsAndBounds();
        }

        public bool EditExportData(GraphicsBuffer dstData, bool bakeTransform)
        {
            if (!EnsureEditingBuffers()) return false;

            int flags = 0;
            var tr = transform;
            Quaternion bakeRot = tr.localRotation;
            Vector3 bakeScale = tr.localScale;

            if (bakeTransform)
                flags = 1;

            using var cmb = new CommandBuffer { name = "SplatExportData" };
            SetAssetDataOnCS(cmb, KernelIndices.ExportData);
            cmb.SetComputeIntParam(m_CSSplatUtilities, "_ExportTransformFlags", flags);
            cmb.SetComputeVectorParam(m_CSSplatUtilities, "_ExportTransformRotation", new Vector4(bakeRot.x, bakeRot.y, bakeRot.z, bakeRot.w));
            cmb.SetComputeVectorParam(m_CSSplatUtilities, "_ExportTransformScale", bakeScale);
            cmb.SetComputeMatrixParam(m_CSSplatUtilities, Props.MatrixObjectToWorld, tr.localToWorldMatrix);
            cmb.SetComputeBufferParam(m_CSSplatUtilities, (int)KernelIndices.ExportData, "_ExportBuffer", dstData);

            DispatchUtilsAndExecute(cmb, KernelIndices.ExportData, m_SplatCount);
            return true;
        }

        public void EditSetSplatCount(int newSplatCount)
        {
            if (newSplatCount <= 0 || newSplatCount > GaussianSplatAsset.kMaxSplats)
            {
                Debug.LogError($"Invalid new splat count: {newSplatCount}");
                return;
            }
            if (asset.chunkData != null)
            {
                Debug.LogError("Only splats with VeryHigh quality can be resized");
                return;
            }
            if (newSplatCount == splatCount)
                return;

            int posStride = (int)(asset.posData.dataSize / asset.splatCount);
            int otherStride = (int)(asset.otherData.dataSize / asset.splatCount);
            int shStride = (int) (asset.shData.dataSize / asset.splatCount);

            // create new GPU buffers
            var newPosData = new GraphicsBuffer(GraphicsBuffer.Target.Raw | GraphicsBuffer.Target.CopySource, newSplatCount * posStride / 4, 4) { name = "GaussianPosData" };
            var newOtherData = new GraphicsBuffer(GraphicsBuffer.Target.Raw | GraphicsBuffer.Target.CopySource, newSplatCount * otherStride / 4, 4) { name = "GaussianOtherData" };
            var newSHData = new GraphicsBuffer(GraphicsBuffer.Target.Raw, newSplatCount * shStride / 4, 4) { name = "GaussianSHData" };

            // new texture is a RenderTexture so we can write to it from a compute shader
            var (texWidth, texHeight) = GaussianSplatAsset.CalcTextureSize(newSplatCount);
            var texFormat = GaussianSplatAsset.ColorFormatToGraphics(asset.colorFormat);
            var newColorData = new RenderTexture(texWidth, texHeight, texFormat, GraphicsFormat.None) { name = "GaussianColorData", enableRandomWrite = true };
            newColorData.Create();

            // selected/deleted buffers
            var selTarget = GraphicsBuffer.Target.Raw | GraphicsBuffer.Target.CopySource | GraphicsBuffer.Target.CopyDestination;
            var selSize = (newSplatCount + 31) / 32;
            var newEditSelected = new GraphicsBuffer(selTarget, selSize, 4) {name = "GaussianSplatSelected"};
            var newEditSelectedMouseDown = new GraphicsBuffer(selTarget, selSize, 4) {name = "GaussianSplatSelectedInit"};
            var newEditDeleted = new GraphicsBuffer(selTarget, selSize, 4) {name = "GaussianSplatDeleted"};
            ClearGraphicsBuffer(newEditSelected);
            ClearGraphicsBuffer(newEditSelectedMouseDown);
            ClearGraphicsBuffer(newEditDeleted);

            var newGpuView = new GraphicsBuffer(GraphicsBuffer.Target.Structured, newSplatCount, kGpuViewDataSize);
            InitSortBuffers(newSplatCount);

            // copy existing data over into new buffers
            EditCopySplats(transform, newPosData, newOtherData, newSHData, newColorData, newEditDeleted, newSplatCount, 0, 0, m_SplatCount);

            // use the new buffers and the new splat count
            m_GpuPosData.Dispose();
            m_GpuOtherData.Dispose();
            m_GpuSHData.Dispose();
            DestroyImmediate(m_GpuColorData);
            m_GpuView.Dispose();

            m_GpuEditSelected?.Dispose();
            m_GpuEditSelectedMouseDown?.Dispose();
            m_GpuEditDeleted?.Dispose();

            m_GpuPosData = newPosData;
            m_GpuOtherData = newOtherData;
            m_GpuSHData = newSHData;
            m_GpuColorData = newColorData;
            m_GpuView = newGpuView;
            m_GpuEditSelected = newEditSelected;
            m_GpuEditSelectedMouseDown = newEditSelectedMouseDown;
            m_GpuEditDeleted = newEditDeleted;

            DisposeBuffer(ref m_GpuEditPosMouseDown);
            DisposeBuffer(ref m_GpuEditOtherMouseDown);

            m_SplatCount = newSplatCount;
            editModified = true;
        }

        public void EditCopySplatsInto(Gaussian4DSplatRenderer dst, int copySrcStartIndex, int copyDstStartIndex, int copyCount)
        {
            EditCopySplats(
                dst.transform,
                dst.m_GpuPosData, dst.m_GpuOtherData, dst.m_GpuSHData, dst.m_GpuColorData, dst.m_GpuEditDeleted,
                dst.splatCount,
                copySrcStartIndex, copyDstStartIndex, copyCount);
            dst.editModified = true;
        }

        public void EditCopySplats(
            Transform dstTransform,
            GraphicsBuffer dstPos, GraphicsBuffer dstOther, GraphicsBuffer dstSH, Texture dstColor,
            GraphicsBuffer dstEditDeleted,
            int dstSize,
            int copySrcStartIndex, int copyDstStartIndex, int copyCount)
        {
            if (!EnsureEditingBuffers()) return;

            Matrix4x4 copyMatrix = dstTransform.worldToLocalMatrix * transform.localToWorldMatrix;
            Quaternion copyRot = copyMatrix.rotation;
            Vector3 copyScale = copyMatrix.lossyScale;

            using var cmb = new CommandBuffer { name = "SplatCopy" };
            SetAssetDataOnCS(cmb, KernelIndices.CopySplats);

            cmb.SetComputeBufferParam(m_CSSplatUtilities, (int)KernelIndices.CopySplats, "_CopyDstPos", dstPos);
            cmb.SetComputeBufferParam(m_CSSplatUtilities, (int)KernelIndices.CopySplats, "_CopyDstOther", dstOther);
            cmb.SetComputeBufferParam(m_CSSplatUtilities, (int)KernelIndices.CopySplats, "_CopyDstSH", dstSH);
            cmb.SetComputeTextureParam(m_CSSplatUtilities, (int)KernelIndices.CopySplats, "_CopyDstColor", dstColor);
            cmb.SetComputeBufferParam(m_CSSplatUtilities, (int)KernelIndices.CopySplats, "_CopyDstEditDeleted", dstEditDeleted);

            cmb.SetComputeIntParam(m_CSSplatUtilities, "_CopyDstSize", dstSize);
            cmb.SetComputeIntParam(m_CSSplatUtilities, "_CopySrcStartIndex", copySrcStartIndex);
            cmb.SetComputeIntParam(m_CSSplatUtilities, "_CopyDstStartIndex", copyDstStartIndex);
            cmb.SetComputeIntParam(m_CSSplatUtilities, "_CopyCount", copyCount);

            cmb.SetComputeVectorParam(m_CSSplatUtilities, "_CopyTransformRotation", new Vector4(copyRot.x, copyRot.y, copyRot.z, copyRot.w));
            cmb.SetComputeVectorParam(m_CSSplatUtilities, "_CopyTransformScale", copyScale);
            cmb.SetComputeMatrixParam(m_CSSplatUtilities, "_CopyTransformMatrix", copyMatrix);

            DispatchUtilsAndExecute(cmb, KernelIndices.CopySplats, copyCount);
        }

        void DispatchUtilsAndExecute(CommandBuffer cmb, KernelIndices kernel, int count)
        {
            m_CSSplatUtilities.GetKernelThreadGroupSizes((int)kernel, out uint gsX, out _, out _);
            cmb.DispatchCompute(m_CSSplatUtilities, (int)kernel, (int)((count + gsX - 1)/gsX), 1, 1);
            Graphics.ExecuteCommandBuffer(cmb);
        }

        public GraphicsBuffer GpuEditDeleted => m_GpuEditDeleted;
    }
}