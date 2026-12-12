// SPDX-License-Identifier: MIT
// Essai d'une construction (12/12/2026, export Unity étape 4) : lancée avec -montage-capture <png> <instant>, l'application
// cale le montage sur l'instant, attend que les vidéos visibles soient prêtes, rend la caméra du montage dans une image
// (deux rendus : ombres des gaussiennes) et l'enregistre, puis se ferme. Ajouté par MontageTimeline hors de l'éditeur.
using System;
using System.Collections;
using System.IO;
using UnityEngine;

namespace GaussianSplatting4D.Runtime
{
    public class MontageCaptureJoueur : MonoBehaviour
    {
        public string fichier;
        public float instant;

        public static void SiDemande(MontageTimeline tl)
        {
            if (Application.isEditor) return;
            var args = Environment.GetCommandLineArgs();
            int i = Array.IndexOf(args, "-montage-capture");
            if (i < 0 || i + 2 >= args.Length) return;
            var c = tl.gameObject.AddComponent<MontageCaptureJoueur>();
            c.fichier = args[i + 1];
            c.instant = float.Parse(args[i + 2], System.Globalization.CultureInfo.InvariantCulture);
        }

        IEnumerator Start()
        {
            var tl = GetComponent<MontageTimeline>();
            tl.pilotageExterne = true;
            tl.temps = instant;
            float debut = Time.realtimeSinceStartup;
            int stables = 0;
            while (stables < 60 && Time.realtimeSinceStartup - debut < 240)
            {
                tl.temps = instant;
                stables = tl.ImageStable() ? stables + 1 : 0;
                yield return null;
            }
            var cam = Camera.main;
            var rt = new RenderTexture(1280, 720, 24, RenderTextureFormat.ARGB32);
            cam.targetTexture = rt;
            cam.Render(); cam.Render();
            cam.targetTexture = null;
            RenderTexture.active = rt;
            var tex = new Texture2D(1280, 720, TextureFormat.RGB24, false);
            tex.ReadPixels(new Rect(0, 0, 1280, 720), 0, 0);
            tex.Apply();
            RenderTexture.active = null;
            File.WriteAllBytes(fichier, tex.EncodeToPNG());
            Debug.Log($"MONTAGE construction : capture t = {instant} s → {fichier} (stable {stables >= 60}, {Time.realtimeSinceStartup - debut:0.0} s)");
            Application.Quit(0);
        }
    }
}
