// Eclairage et ombres des gaussiennes (05/12/2026), comme la visionneuse du site (render/lighting.js, setLights) : l'hote
// decrit ses lumieres une fois par image (Regler) ; chaque rendu « eclaire » (Gaussian4DSplatRenderer.m_Lit) multiplie
// sa couleur captee par la lumiere recue (Splat4DUtilities.compute, LumiereSplat de Gaussian4DLighting.hlsl), et lit les
// ombres s'il « recoit » (m_ReceiveShadows). Les memes valeurs sont globales pour les maillages eclaires de l'hote
// (LumiereMaillage du meme fichier). Conventions des lumieres three.js du site : intensite 1 = couleur captee face a la
// lumiere ; ponctuelle et spot en 1 / d^2, coupure douce a la portee ; spot : smoothstep entre les deux cones.
// Ombres : atlas de profondeur rempli par des vues hors ecran en passe d'ombre (Gaussian4DSplatRenderer.OffscreenView,
// shadowPass ; gaussiennes tramees par opacite, maillages de l'hote par leur dessin « extra ») ; ReglerOmbres decrit ses vues.
using UnityEngine;
using UnityEngine.Rendering;

namespace GaussianSplatting4D.Runtime
{
    public static class Gaussian4DLighting
    {
        public enum Genre { Soleil = 1, Ponctuelle = 2, Spot = 3 }

        public struct Lumiere
        {
            public Genre genre;
            public Vector3 position;     // monde (ponctuelle, spot)
            public Vector3 direction;    // monde, sens dans lequel la lumiere eclaire (soleil, spot)
            public float portee;         // 0 : sans limite
            public Color couleur;        // lineaire, multipliee par l'intensite
            public float cosExterieur, cosInterieur;
            public int ombre;            // premiere vue d'ombre (ponctuelle : six vues +x -x +y -y +z -z), -1 : aucune
            public float filtrage;       // rayon du filtrage des ombres (texels de l'atlas)
            // ombres lues dans les cartes d'ombre d'URP (12/12/2026, export Unity étape 3) : 0 aucune (ou atlas, ombre),
            // 1 lumière principale d'URP (directionnelle), 2 lumière additionnelle d'URP (spot, ponctuelle ; retrouvée par
            // sa position)
            public int ombreUrp;
        }

        public const int Max = 8, MaxVues = 16;
        static readonly Vector4[] s_Data = new Vector4[Max * 4];
        static readonly Matrix4x4[] s_VP = new Matrix4x4[MaxVues];
        static readonly Vector4[] s_Rect = new Vector4[MaxVues];
        static int s_N;
        static bool s_On, s_Hemi, s_Urp;
        static Vector3 s_Ambiante = Vector3.one, s_Sol = Vector3.one;
        static Texture s_Atlas;
        static Vector4 s_AtlasInfo = new Vector4(1, 1, 1, 1);
        static Texture2D s_Vide;

        public static bool actif => s_On;
        // vrai pendant le dessin d'une carte d'ombre (passe hors ecran) : pas d'eclairage
        internal static bool sansEclairage;

        /// <summary>Lumieres de la scene (au plus 8) et ambiante (lineaire x intensite) ; sol : bas du degrade ciel -> sol
        /// (null : ambiante uniforme).</summary>
        public static void Regler(System.Collections.Generic.IList<Lumiere> lumieres, Color ambiante, Color? sol = null)
        {
            s_On = true;
            s_Ambiante = new Vector3(ambiante.r, ambiante.g, ambiante.b);
            s_Hemi = sol.HasValue;
            if (sol.HasValue) s_Sol = new Vector3(sol.Value.r, sol.Value.g, sol.Value.b);
            System.Array.Clear(s_Data, 0, s_Data.Length);
            s_N = 0;
            s_Urp = false;
            if (lumieres != null)
                foreach (var l in lumieres)
                {
                    if (s_N >= Max) break;
                    int o = s_N * 4;
                    s_Data[o] = new Vector4((int)l.genre, l.position.x, l.position.y, l.position.z);
                    var d = l.direction.sqrMagnitude > 0 ? l.direction.normalized : Vector3.down;
                    s_Data[o + 1] = new Vector4(d.x, d.y, d.z, l.genre == Genre.Soleil ? 0 : Mathf.Max(0, l.portee));
                    s_Data[o + 2] = new Vector4(l.couleur.r, l.couleur.g, l.couleur.b, l.ombre);
                    s_Data[o + 3] = new Vector4(l.cosExterieur, l.cosInterieur, Mathf.Max(1, l.filtrage), l.ombreUrp);
                    s_Urp |= l.ombreUrp > 0;
                    s_N++;
                }
            Globales();
        }

        /// <summary>Vues de l'atlas d'ombre : matrice monde -> clip (projection GPU d'une image), rectangle en pixels Unity
        /// (origine en bas a gauche ; largeur 0 = vue absente) ; atlas : profondeur (RFloat) ; echelle : taille de la scene
        /// (decalages contre l'ombre sur soi-meme).</summary>
        public static void ReglerOmbres(Matrix4x4[] vp, Rect[] rects, int n, Texture atlas, float echelle)
        {
            s_Atlas = atlas;
            float W = atlas ? atlas.width : 1, H = atlas ? atlas.height : 1;
            for (int i = 0; i < MaxVues; i++)
            {
                if (i < n && rects[i].width > 0)
                {
                    var r = rects[i];
                    float y = r.y;     // memes lignes qu'Unity (projection d'image retournee : ligne 0 = bas de la vue)
                    s_VP[i] = vp[i];
                    s_Rect[i] = new Vector4(r.x / W, y / H, r.width / W, r.height / H);
                }
                else { s_VP[i] = Matrix4x4.identity; s_Rect[i] = Vector4.zero; }
            }
            s_AtlasInfo = new Vector4(W, H, SystemInfo.usesReversedZBuffer ? 1 : 0, Mathf.Max(1e-4f, echelle));
            Globales();
        }

        /// <summary>Plus d'eclairage : toutes les gaussiennes gardent leur couleur captee.</summary>
        public static void Eteindre() { s_On = false; s_N = 0; s_Atlas = null; s_Urp = false; Globales(); }

        static Texture Atlas()
        {
            if (s_Atlas) return s_Atlas;
            if (!s_Vide) { s_Vide = new Texture2D(1, 1, TextureFormat.RFloat, false) { name = "AtlasOmbreVide" }; s_Vide.SetPixel(0, 0, Color.clear); s_Vide.Apply(); }
            return s_Vide;
        }

        static readonly int kOn = Shader.PropertyToID("_GLightOn"), kN = Shader.PropertyToID("_GLightN"), kHemi = Shader.PropertyToID("_GHemi"),
            kLit = Shader.PropertyToID("_SplatLit"), kRecv = Shader.PropertyToID("_SplatRecv"), kAmb = Shader.PropertyToID("_GAmbient"),
            kSol = Shader.PropertyToID("_GAmbientGround"), kLights = Shader.PropertyToID("_GLights"), kVP = Shader.PropertyToID("_GShadowVP"),
            kRect = Shader.PropertyToID("_GShadowRect"), kUrpMain = Shader.PropertyToID("_GUrpMainShadow"), kUrpAdd = Shader.PropertyToID("_GUrpAddShadow"), kInfo = Shader.PropertyToID("_GShadowAtlas"), kAtlas = Shader.PropertyToID("_GShadowDepth");

        // maillages de l'hote (shader ITHACA eclaire) : valeurs globales
        static void Globales()
        {
            Shader.SetGlobalInt(kOn, s_On ? 1 : 0);
            Shader.SetGlobalInt(kN, s_N);
            Shader.SetGlobalInt(kHemi, s_Hemi ? 1 : 0);
            Shader.SetGlobalVector(kAmb, s_Ambiante);
            Shader.SetGlobalVector(kSol, s_Sol);
            Shader.SetGlobalVectorArray(kLights, s_Data);
            Shader.SetGlobalMatrixArray(kVP, s_VP);
            Shader.SetGlobalVectorArray(kRect, s_Rect);
            Shader.SetGlobalVector(kInfo, s_AtlasInfo);
            Shader.SetGlobalTexture(kAtlas, Atlas());
        }

        // etat partage du compute shader : toujours pousse pour chaque rendu
        internal static void Pousser(CommandBuffer cmb, ComputeShader cs, int kernel, bool eclaire, bool recoit)
        {
            bool on = s_On && eclaire && !sansEclairage;
            cmb.SetComputeIntParam(cs, kOn, on ? 1 : 0);
            cmb.SetComputeIntParam(cs, kLit, on ? 1 : 0);
            cmb.SetComputeIntParam(cs, kRecv, on && recoit && (s_Atlas || s_Urp) ? 1 : 0);
            cmb.SetComputeTextureParam(cs, kernel, kAtlas, sansEclairage || !on ? Atlas0() : Atlas());
            // cartes d'ombre d'URP : textures de la caméra (globales, Gaussian4DURPFeature) seulement quand une lumière
            // les lit ; sinon une texture vide (une texture non liée empêche tout le calcul de vue)
            if (!(on && s_Urp)) { cmb.SetComputeTextureParam(cs, kernel, kUrpMain, Atlas0()); cmb.SetComputeTextureParam(cs, kernel, kUrpAdd, Atlas0()); }
            if (!on) return;
            cmb.SetComputeIntParam(cs, kN, s_N);
            cmb.SetComputeIntParam(cs, kHemi, s_Hemi ? 1 : 0);
            cmb.SetComputeVectorParam(cs, kAmb, s_Ambiante);
            cmb.SetComputeVectorParam(cs, kSol, s_Sol);
            cmb.SetComputeVectorArrayParam(cs, kLights, s_Data);
            cmb.SetComputeMatrixArrayParam(cs, kVP, s_VP);
            cmb.SetComputeVectorArrayParam(cs, kRect, s_Rect);
            cmb.SetComputeVectorParam(cs, kInfo, s_AtlasInfo);
        }

        /// <summary>Texture vide (1 × 1, profondeur 0) : cartes d'ombre absentes.</summary>
        public static Texture Vide => Atlas0();

        static Texture Atlas0() { var a = s_Atlas; s_Atlas = null; var t = Atlas(); s_Atlas = a; return t; }
    }
}
