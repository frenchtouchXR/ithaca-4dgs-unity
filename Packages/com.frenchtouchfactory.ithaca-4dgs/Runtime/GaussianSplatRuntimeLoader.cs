// SPDX-License-Identifier: MIT

using System;
using System.IO;
using System.Threading.Tasks;
using GaussianSplatting4D.Runtime.Utils;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;

namespace GaussianSplatting4D.Runtime
{
    // Chargement d'un modele (.ftgsz, .ply, .spz ; 3DGS, 4C4D ou FreeTimeGS) pendant l'execution, sans passer par
    // l'editeur : memes etapes et memes octets que le createur d'assets (GaussianSplatAssetBuilder), qualites sans
    // regroupement des SH ni compression BC7 (reservees a l'editeur).
    //   Prepare  : lecture, ordre de Morton, encodage ; utilisable sur un fil d'arriere-plan (PrepareAsync).
    //   CreateAsset : GaussianSplatAsset et ses donnees (TextAsset) ; fil principal.
    public static class GaussianSplatRuntimeLoader
    {
        public enum Quality { VeryHigh, High, Medium }

        public sealed class Prepared
        {
            public string name;
            public int splatCount;
            public GaussianSplatAsset.VectorFormat formatPos, formatScale;
            public GaussianSplatAsset.ColorFormat formatColor;
            public GaussianSplatAsset.SHFormat formatSH;
            public Vector3 boundsMin, boundsMax;
            public Vector3 robustMin, robustMax;   // centiles 1 et 99 % des positions (comme le lecteur du site)
            public GaussianSplatAsset.TemporalFormat temporalFormat;
            public int temporalFrames, temporalFirstFrame, temporalSegments;
            public bool isTemporal;
            public int[] order;                    // numero dans le fichier de chaque gaussienne de l'asset (rig automatique)
            public int removed;                    // gaussiennes ignorees par la liste de suppressions (GaussianRemovals)
            public Hash128 dataHash;
            public byte[] chunk, pos, other, color, sh, temporal;
            // plage de lecture (fenetre des sequences, FreeTimeGS et HD 4DGS ; -1 : aucune), ComputePlayWindow
            public float playStart, playEnd = -1f;
        }

        // memes formats que les qualites du createur de l'editeur
        public static void GetFormats(Quality q, out GaussianSplatAsset.VectorFormat pos, out GaussianSplatAsset.VectorFormat scale,
            out GaussianSplatAsset.ColorFormat color, out GaussianSplatAsset.SHFormat sh)
        {
            switch (q)
            {
                case Quality.Medium:
                    pos = GaussianSplatAsset.VectorFormat.Norm11; scale = GaussianSplatAsset.VectorFormat.Norm11;
                    color = GaussianSplatAsset.ColorFormat.Norm8x4; sh = GaussianSplatAsset.SHFormat.Norm6;
                    break;
                case Quality.High:
                    pos = GaussianSplatAsset.VectorFormat.Norm16; scale = GaussianSplatAsset.VectorFormat.Norm16;
                    color = GaussianSplatAsset.ColorFormat.Float16x4; sh = GaussianSplatAsset.SHFormat.Norm11;
                    break;
                default:
                    pos = GaussianSplatAsset.VectorFormat.Float32; scale = GaussianSplatAsset.VectorFormat.Float32;
                    color = GaussianSplatAsset.ColorFormat.Float32x4; sh = GaussianSplatAsset.SHFormat.Float32;
                    break;
            }
        }

        // a appeler sur le fil principal : chemins de Unity lus ici, la preparation tourne ensuite en arriere-plan
        public static Task<Prepared> PrepareAsync(string filePath, Quality quality) => PrepareAsync(filePath, quality, null);

        // after : traitement des donnees preparees, sur le meme fil d'arriere-plan (ex. recalage temporel) ;
        // maxSHDegree < 3 : les flux de couleurs au-dela de ce degre ne sont ni decompresses ni decodes (.ftgsz, .trgz ;
        // coefficients laisses a 0, a n'utiliser que si le rendu ne les dessine pas : m_SHOrder <= maxSHDegree)
        // removed (12/12/2026, liste de suppressions de la plateforme, Utils/GaussianRemovals.cs) : un octet par gaussienne du
        // FICHIER, 1 = ignoree ; retirees avant l'ordre de Morton (order garde le numero dans le fichier)
        public static Task<Prepared> PrepareAsync(string filePath, Quality quality, Action<Prepared> after, int maxSHDegree = 3, byte[] removed = null)
        {
            if (!Application.isEditor)
                FtgszFileReader.runtimeCacheDir ??= Path.Combine(Application.temporaryCachePath, "Ftgsz");
            System.Threading.Interlocked.Increment(ref s_EnCours);
            return Task.Run(() =>
            {
                try
                {
                    var p = Prepare(filePath, quality, true, maxSHDegree, removed);
                    after?.Invoke(p);
                    return p;
                }
                finally { System.Threading.Interlocked.Decrement(ref s_EnCours); }
            });
        }

        static int s_EnCours;
        /// <summary>Préparations en cours sur les fils d'arrière-plan.</summary>
        public static int preparationsEnCours => System.Threading.Volatile.Read(ref s_EnCours);

        /// <summary>Attend la fin des préparations en cours (au plus ms millisecondes) ; à appeler avant un rechargement des
        /// scripts dans l'éditeur (une préparation interrompue laisse sa mémoire native allouée). Vrai si toutes sont finies.</summary>
        public static bool AttendrePreparations(int ms)
        {
            var chrono = System.Diagnostics.Stopwatch.StartNew();
            while (preparationsEnCours > 0 && chrono.ElapsedMilliseconds < ms) System.Threading.Thread.Sleep(5);
            return preparationsEnCours == 0;
        }

        // onCurrentThread : sans le systeme de jobs (obligatoire hors du fil principal)
        public static Prepared Prepare(string filePath, Quality quality, bool onCurrentThread) => Prepare(filePath, quality, onCurrentThread, 3);

        public static Prepared Prepare(string filePath, Quality quality, bool onCurrentThread, int maxSHDegree, byte[] removed = null)
        {
            Prepared r = null;
            if (onCurrentThread)
                GaussianSplatAssetBuilder.RunOnCurrentThread(() => r = PrepareCore(filePath, quality, maxSHDegree, removed));
            else
                r = PrepareCore(filePath, quality, maxSHDegree, removed);
            return r;
        }

        // plage de lecture d'un modele FreeTimeGS / HD 4DGS : fenetres de sequence (win_start / win_end) de toutes ses
        // gaussiennes, bornees a [0, 1] ; meme regle que Gaussian4DPlayer. N'importe quel fil.
        public static void ComputePlayWindow(Prepared p)
        {
            p.playStart = 0f; p.playEnd = -1f;
            bool trigs = p.temporalFormat == GaussianSplatAsset.TemporalFormat.Trigs, ftgs = p.temporalFormat == GaussianSplatAsset.TemporalFormat.FreeTimeGS;
            if (p.temporal == null || !(trigs || ftgs)) return;
            int stride = trigs ? GaussianSplatAsset.kTemporalStrideTrigs : GaussianSplatAsset.kTemporalStrideFTGS, ow = trigs ? 92 : 20;
            int n = p.temporal.Length / stride;
            if (n == 0) return;
            float a = float.MaxValue, b = float.MinValue;
            var f = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(new Span<byte>(p.temporal, 0, n * stride));
            int fs = stride / 4, fo = ow / 4;
            for (int i = 0; i < n; i++)
            {
                a = Mathf.Min(a, f[i * fs + fo]);
                b = Mathf.Max(b, f[i * fs + fo + 1]);
            }
            a = Mathf.Max(a, 0f); b = Mathf.Min(b, 1f);
            if (b > a && (a > 0f || b < 1f)) { p.playStart = a; p.playEnd = b; }
        }

        static Prepared PrepareCore(string filePath, Quality quality, int maxSHDegree, byte[] removed = null)
        {
            GaussianFileReader.ReadFile(filePath, out NativeArray<InputSplatData> splats, out TemporalKind kind, out FtgsHeaderInfo ftgs, maxSHDegree);
            // liste de suppressions : gaussiennes du fichier retirees avant tout le reste (bornes, Morton, encodage)
            int retirees = RemoveSplats(ref splats, removed, kind, out int[] origine);
            try
            {
                var r = new Prepared { name = Path.GetFileNameWithoutExtension(filePath), splatCount = splats.Length, removed = retirees };
                GetFormats(quality, out r.formatPos, out r.formatScale, out r.formatColor, out r.formatSH);
                RobustBounds(splats, out r.robustMin, out r.robustMax);
                GaussianSplatAssetBuilder.CalcBounds(splats, out float3 bMin, out float3 bMax);
                r.boundsMin = bMin; r.boundsMax = bMax;
                for (int i = 0; i < splats.Length; ++i) { var x = splats[i]; x.ithaca_index = (uint)(origine != null ? origine[i] : i); splats[i] = x; }
                GaussianSplatAssetBuilder.ReorderMorton(splats, bMin, bMax);
                r.order = new int[splats.Length];
                for (int i = 0; i < splats.Length; ++i) r.order[i] = (int)splats[i].ithaca_index;

                var hash = new Hash128((uint)splats.Length, (uint)GaussianSplatAsset.kCurrentVersion, 0, 0);
                // donnees temporelles avant les morceaux (qui reecrivent les echelles en place), comme le createur
                r.isTemporal = kind != TemporalKind.None;
                if (kind == TemporalKind.Trigs)                           // HD 4DGS (.trgz)
                {
                    r.temporal = Emit(s => GaussianSplatAssetBuilder.CreateTemporalDataTrigs(splats, s, ref hash, ftgs), (long)splats.Length * GaussianSplatAsset.kTemporalStrideTrigs);
                    r.temporalFormat = GaussianSplatAsset.TemporalFormat.Trigs;
                    r.temporalFrames = ftgs.nFrames; r.temporalFirstFrame = 0; r.temporalSegments = 1;
                }
                else if (kind == TemporalKind.FreeTimeGS)
                {
                    r.temporal = Emit(s => GaussianSplatAssetBuilder.CreateTemporalDataFTGS(splats, s, ref hash, ftgs), (long)splats.Length * GaussianSplatAsset.kTemporalStrideFTGS);
                    r.temporalFormat = GaussianSplatAsset.TemporalFormat.FreeTimeGS;
                    r.temporalFrames = ftgs.nFrames; r.temporalFirstFrame = ftgs.firstFrame; r.temporalSegments = ftgs.segments;
                }
                // scene 3DGS fixe (03/12/2026) : aucun tampon temporel, rendu 3D statique (m_Is4D = 0, Gaussian4DPlayer) ;
                // avec le tampon 4C4D par defaut du createur, le calcul 4D rendait les gaussiennes invisibles
                else if (kind == TemporalKind.FourC4D)
                    r.temporal = Emit(s => GaussianSplatAssetBuilder.CreateTemporalData(splats, s, ref hash), (long)splats.Length * GaussianSplatAsset.kTemporalStride4C4D);
                if (GaussianSplatAssetBuilder.UsesChunks(r.formatPos, r.formatScale, r.formatColor, r.formatSH))
                    r.chunk = Emit(s => GaussianSplatAssetBuilder.CreateChunkData(splats, s, ref hash), GaussianSplatAsset.CalcChunkDataSize(splats.Length));
                int n = splats.Length;
                r.pos = Emit(s => GaussianSplatAssetBuilder.CreatePositionsData(splats, r.formatPos, s, ref hash), Multiple8(GaussianSplatAsset.CalcPosDataSize(n, r.formatPos)));
                r.other = Emit(s => GaussianSplatAssetBuilder.CreateOtherData(splats, r.formatScale, s, ref hash, default), Multiple8(GaussianSplatAsset.CalcOtherDataSize(n, r.formatScale)));
                r.color = Emit(s => GaussianSplatAssetBuilder.CreateColorData(splats, r.formatColor, s, ref hash), GaussianSplatAsset.CalcColorDataSize(n, r.formatColor));
                r.sh = Emit(s => GaussianSplatAssetBuilder.CreateSHData(splats, r.formatSH, s, ref hash, default), GaussianSplatAsset.CalcSHDataSize(n, r.formatSH));
                r.dataHash = hash;
                return r;
            }
            finally
            {
                splats.Dispose();
            }
        }

        /// <summary>Liste de suppressions (Utils.GaussianRemovals.Decode : un octet par gaussienne du fichier, 1 = retiree)
        /// appliquee aux gaussiennes lues d'un fichier : splats remplace par les gaussiennes gardees (l'ancien tableau est
        /// libere), origin = rang dans le fichier de chacune (null si rien n'est retire). Sans effet si la liste n'a pas
        /// la taille du fichier ou pour une sequence 4C4D (Low Quality). Rend le nombre de gaussiennes retirees. Sert au
        /// chargement pendant l'execution et au createur d'assets de l'editeur.</summary>
        public static int RemoveSplats(ref NativeArray<InputSplatData> splats, byte[] removed, TemporalKind kind, out int[] origin)
        {
            origin = null;
            if (removed == null || !splats.IsCreated || removed.Length != splats.Length || kind == TemporalKind.FourC4D) return 0;
            int garde = 0;
            for (int i = 0; i < removed.Length; ++i) if (removed[i] == 0) ++garde;
            if (garde == splats.Length) return 0;
            var g = new NativeArray<InputSplatData>(garde, Allocator.Persistent);
            origin = new int[garde];
            for (int i = 0, j = 0; i < splats.Length; ++i)
                if (removed[i] == 0) { g[j] = splats[i]; origin[j++] = i; }
            int retirees = splats.Length - garde;
            splats.Dispose();
            splats = g;
            return retirees;
        }

        // boundsForModel du lecteur du site (ftgs.js) : centiles 1 et 99 % sur au plus 8192 gaussiennes
        static void RobustBounds(NativeArray<InputSplatData> splats, out Vector3 lo, out Vector3 hi)
        {
            int n = splats.Length, pas = Math.Max(1, n / 8192), m = (n + pas - 1) / pas;
            lo = hi = Vector3.zero;
            if (n == 0) return;
            var v = new float[m];
            for (int axe = 0; axe < 3; ++axe)
            {
                for (int i = 0, k = 0; i < n; i += pas, ++k) v[k] = splats[i].pos[axe];
                Array.Sort(v);
                lo[axe] = v[(int)((m - 1) * 0.01)];
                hi[axe] = v[(int)Math.Ceiling((m - 1) * 0.99)];
            }
        }

        static long Multiple8(long v) => (v + 7) / 8 * 8;

        // taille attendue connue : tableau final alloue une fois (sans agrandissements ni copie finale)
        static byte[] Emit(Action<Stream> write, long attendu = 0)
        {
            using var ms = attendu > 0 && attendu < int.MaxValue ? new MemoryStream((int)attendu) : new MemoryStream();
            write(ms);
            if (ms.Length == ms.Capacity && ms.TryGetBuffer(out var seg) && seg.Offset == 0 && seg.Array.Length == ms.Length) return seg.Array;
            return ms.ToArray();
        }

        static TextAsset Data(byte[] b, string name) => b == null ? null : new TextAsset(new ReadOnlySpan<byte>(b)) { name = name };

        // Fil principal. Les TextAsset sont des sous-objets a detruire avec l'asset (DestroyAsset).
        public static GaussianSplatAsset CreateAsset(Prepared p)
        {
            var asset = ScriptableObject.CreateInstance<GaussianSplatAsset>();
            asset.name = p.name;
            if (!Application.isPlaying) asset.hideFlags = HideFlags.DontSave;   // mode edition : jamais dechargé ni enregistre
            asset.Initialize(p.splatCount, p.formatPos, p.formatScale, p.formatColor, p.formatSH, p.boundsMin, p.boundsMax, null);
            if (p.temporalFormat == GaussianSplatAsset.TemporalFormat.FreeTimeGS || p.temporalFormat == GaussianSplatAsset.TemporalFormat.Trigs)
                asset.SetTemporalInfo(p.temporalFormat, p.temporalFrames, p.temporalFirstFrame, p.temporalSegments);
            asset.SetDataHash(p.dataHash);
            asset.SetAssetFiles(Data(p.chunk, p.name + "_chk"), Data(p.pos, p.name + "_pos"), Data(p.other, p.name + "_oth"),
                Data(p.color, p.name + "_col"), Data(p.sh, p.name + "_shs"), Data(p.temporal, p.name + "_tmp"));
            return asset;
        }

        // Fil principal : asset dont les donnees sont envoyees au GPU par morceaux (asset.gpuData.Upload a chaque image,
        // jusqu'a complete) au lieu d'etre copiees dans des TextAsset puis envoyees d'un bloc a l'activation du rendu.
        // Les tableaux de p sont lus jusqu'a la fin des envois.
        public static GaussianSplatAsset CreateAssetGpu(Prepared p)
        {
            var asset = ScriptableObject.CreateInstance<GaussianSplatAsset>();
            asset.name = p.name;
            if (!Application.isPlaying) asset.hideFlags = HideFlags.DontSave;   // mode edition : jamais dechargé ni enregistre
            asset.Initialize(p.splatCount, p.formatPos, p.formatScale, p.formatColor, p.formatSH, p.boundsMin, p.boundsMax, null);
            if (p.temporalFormat == GaussianSplatAsset.TemporalFormat.FreeTimeGS || p.temporalFormat == GaussianSplatAsset.TemporalFormat.Trigs)
                asset.SetTemporalInfo(p.temporalFormat, p.temporalFrames, p.temporalFirstFrame, p.temporalSegments);
            asset.SetDataHash(p.dataHash);
            asset.gpuData = GaussianSplatGpuData.Create(p);
            asset.gpuData.playStart = p.playStart;
            asset.gpuData.playEnd = p.playEnd;
            return asset;
        }

        public static void DestroyAsset(GaussianSplatAsset asset)
        {
            if (asset == null) return;
            asset.gpuData?.Dispose();
            asset.gpuData = null;
            foreach (var t in new[] { asset.chunkData, asset.posData, asset.otherData, asset.colorData, asset.shData, asset.temporalData })
                if (t != null) Detruire(t);
            Detruire(asset);
        }

        // mode edition (apercu des montages) : destruction immediate
        static void Detruire(UnityEngine.Object o)
        {
            if (Application.isPlaying) UnityEngine.Object.Destroy(o);
            else UnityEngine.Object.DestroyImmediate(o);
        }
    }
}
