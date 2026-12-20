// SPDX-License-Identifier: MIT
// Essai des ciels des montages (20/12/2026, export Unity des ciels), en batch (sans -nographics pour les captures) :
//   Unity -batchmode -projectPath … -executeMethod GaussianSplatting4D.Editor.MontageEssaiCiel.Lancer
//     [-sortie TestOutput/ciels] [-sans-capture]
// 1. Écrit un petit montage (Assets/ITHACA/Essais/ciel/{partage,montage}.json : quatre ciels, sans vidéo) et l'importe
//    (MontageImporter.ConstruireScene) :
//      bleu     0–6 s,  fondu d'entrée 1 s, piste c1 ;
//      couchant 4–10 s, rotation 20°, teinte, piste c2 (chevauche bleu de 4 à 6 s : passage d'un ciel à l'autre) ;
//      orage    10–14 s, nuages 0,97 (pas d'ombres), piste c3 ;
//      lune     14–18 s, n'éclaire pas, fondu de sortie 2 s, piste c3, fondu enchaîné orage → lune de 1 s ;
//      couvert  18–22 s, nuages 0,92 avec les 5 réglages de lumière : astreI 2, ambI 0,5, douceur 0,1, ombres oui
//               (automatique : non), hauteur 60° (au lieu de 40°).
// 2. Vérifie à plusieurs instants, contre les formules de ciel.js / scene.js recalculées ici : ciels présents, calques et
//    opacités (mélange), Light allumée, intensité, ombres, douceur, direction, ambiante ; puis la même chose par
//    l'horloge du montage (aperçu en mode édition : RenderSettings.skybox = copie réglée du matériau).
// 3. Captures (sauf -sans-capture) : une image par ciel (<sortie>/ciel_<nom>.png, caméra tournée vers l'astre, sol et
//    cube URP Lit éclairés par le ciel) et trois images du montage (fondu, passage, fondu enchaîné).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using GaussianSplatting4D.Runtime;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

namespace GaussianSplatting4D.Editor
{
    [InitializeOnLoad]
    public static class MontageEssaiCiel
    {
        const string Cle = "ITHACA_MONTAGE_CIEL";
        const string Dossier = "Assets/ITHACA/Essais/ciel";

        static MontageEssaiCiel() { if (!string.IsNullOrEmpty(SessionState.GetString(Cle, ""))) EditorApplication.update += Etape; }

        static int s_Erreurs;
        static void Verifier(bool ok, string quoi)
        {
            if (!ok) s_Erreurs++;
            Debug.Log($"CIEL {(ok ? "OK " : "ÉCHEC")} {quoi}");
        }
        static bool Proche(float a, float b, float tol = 1e-4f) => Mathf.Abs(a - b) <= tol;
        static string N(float x) => x.ToString("0.####", CultureInfo.InvariantCulture);

        const string Montage = @"{
  ""version"": 1, ""nom"": ""Essai ciel"", ""inPt"": 0, ""outPt"": 22,
  ""vue"": { ""p"": [0, 1.6, 4], ""c"": [0, 1.2, 0] },
  ""segs"": [
    { ""id"": ""c_bleu"", ""k"": ""ciel"", ""g"": ""bleu"", ""nom"": ""Bleu"", ""a"": 0, ""b"": 6, ""p"": ""c1"", ""lum"": 1, ""rot"": 0, ""nuages"": 0.05, ""vitN"": 1,
      ""brume"": 0.15, ""etoiles"": 0, ""teinte"": ""#ffffff"", ""eclaire"": true, ""effets"": [ { ""id"": ""f1"", ""type"": ""fondu"", ""sens"": ""entree"", ""d"": 1 } ] },
    { ""id"": ""c_couchant"", ""k"": ""ciel"", ""g"": ""couchant"", ""nom"": ""Couchant"", ""a"": 4, ""b"": 10, ""p"": ""c2"", ""lum"": 1.2, ""rot"": 20, ""nuages"": 0.3,
      ""vitN"": 2, ""brume"": 0.35, ""etoiles"": 0, ""teinte"": ""#ffe8d0"", ""eclaire"": true },
    { ""id"": ""c_orage"", ""k"": ""ciel"", ""g"": ""orage"", ""nom"": ""Orage"", ""a"": 10, ""b"": 14, ""p"": ""c3"", ""lum"": 1, ""rot"": 0, ""nuages"": 0.97, ""vitN"": 1,
      ""brume"": 0.55, ""etoiles"": 0, ""teinte"": ""#ffffff"", ""eclaire"": true },
    { ""id"": ""c_lune"", ""k"": ""ciel"", ""g"": ""lune"", ""nom"": ""Lune"", ""a"": 14, ""b"": 18, ""p"": ""c3"", ""lum"": 1, ""rot"": 0, ""nuages"": 0.12, ""vitN"": 1,
      ""brume"": 0.12, ""etoiles"": 0.55, ""teinte"": ""#ffffff"", ""eclaire"": false, ""effets"": [ { ""id"": ""f2"", ""type"": ""fondu"", ""sens"": ""sortie"", ""d"": 2 } ] },
    { ""id"": ""c_couvert"", ""k"": ""ciel"", ""g"": ""couvert"", ""nom"": ""Couvert réglé"", ""a"": 18, ""b"": 22, ""p"": ""c4"", ""lum"": 1, ""rot"": 0, ""nuages"": 0.92, ""vitN"": 1,
      ""brume"": 0.45, ""etoiles"": 0, ""teinte"": ""#ffffff"", ""eclaire"": true, ""astreI"": 2, ""ambI"": 0.5, ""douceur"": 0.1, ""ombres"": true, ""hauteur"": 60 }
  ],
  ""enchaines"": [ { ""de"": ""c_orage"", ""vers"": ""c_lune"", ""d"": 1 } ]
}";
        const string Partage = @"{ ""genre"": ""montage"", ""titre"": ""Essai ciel"", ""montage"": ""montage.json"", ""rendus"": {}, ""imports"": {} }";

        public static void Lancer()
        {
            try
            {
                s_Erreurs = 0;
                var args = Environment.GetCommandLineArgs();
                string Arg(string n, string d = null) { int i = Array.IndexOf(args, n); return i >= 0 && i + 1 < args.Length ? args[i + 1] : d; }
                var sortie = Path.GetFullPath(Arg("-sortie", "TestOutput/ciels"));
                bool captures = Array.IndexOf(args, "-sans-capture") < 0;
                Directory.CreateDirectory(sortie);
                MontageEssaiOmbres.PipelineSiDemande();

                Repere();
                Directory.CreateDirectory(Dossier);
                File.WriteAllText($"{Dossier}/montage.json", Montage);
                File.WriteAllText($"{Dossier}/partage.json", Partage);
                AssetDatabase.Refresh();
                var chemin = MontageImporter.ConstruireScene(Dossier);
                Debug.Log("CIEL scène importée : " + chemin);
                EditorSceneManager.OpenScene(chemin);
                var tl = UnityEngine.Object.FindFirstObjectByType<MontageTimeline>();
                var mc = tl ? tl.GetComponent<MontageCiel>() : null;
                var segs = tl.GetComponentsInChildren<MontageSegment>(true);
                Import(tl, mc, segs);
                Instants(segs);

                // sol et cube (URP Lit, ou Standard) éclairés par le ciel, pour les captures et l'essai de l'horloge
                var shader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
                var sol = GameObject.CreatePrimitive(PrimitiveType.Plane); sol.name = "Sol"; sol.transform.localScale = new Vector3(2, 1, 2);
                var mSol = new Material(shader); mSol.SetColor(mSol.HasProperty("_BaseColor") ? "_BaseColor" : "_Color", new Color(0.7f, 0.7f, 0.68f));
                sol.GetComponent<MeshRenderer>().sharedMaterial = mSol;
                var cube = GameObject.CreatePrimitive(PrimitiveType.Cube); cube.name = "Cube"; cube.transform.position = new Vector3(0, 0.5f, 0);
                var mCube = new Material(shader); mCube.SetColor(mCube.HasProperty("_BaseColor") ? "_BaseColor" : "_Color", new Color(0.8f, 0.3f, 0.2f));
                cube.GetComponent<MeshRenderer>().sharedMaterial = mCube;
                EditorSceneManager.SaveScene(EditorSceneManager.GetActiveScene(), $"{Dossier}/essai_ciel_sol.unity");

                tl.apercuEdition = true; tl.lectureEdition = false; tl.pilotageExterne = true;
                // étapes de l'horloge (mode édition) : instants du montage, puis un ciel par image
                var etapes = new List<string> { "t:0.5", "t:5", "t:12", "t:14", "t:17.5", "t:20" };
                if (captures) foreach (var n in CielsMontage.Noms) etapes.Add("p:" + n);
                SessionState.SetString(Cle, string.Join("|", sortie, string.Join(",", etapes), "0", s_Erreurs.ToString(), captures ? "1" : "0"));
                s_Images = 0;
                EditorApplication.update -= Etape;
                EditorApplication.update += Etape;
            }
            catch (Exception e) { Debug.LogError("CIEL essai : échec : " + e); EditorApplication.Exit(1); }
        }

        // ---- 1. conventions de repère : direction du soleil d'un ciel = celle d'une lumière « soleil » (rx = −e, ry = az)
        static void Repere()
        {
            float err = 0, errAstre = 0;
            foreach (var (e, az) in new[] { (52f, 35f), (3f, 95f), (4f, 255f), (78f, 10f), (34f, 210f), (40f, -30f) })
            {
                err = Mathf.Max(err, (CielsMontage.DirectionLumiere(-e, az) - MontageImporter.Direction(new Vector3(-e, az, 0))).magnitude);
                // vers l'astre (repère du site, shader) = −(direction de la lumière), repassée dans Unity
                errAstre = Mathf.Max(errAstre, (CielsMontage.SiteVersUnity(CielsMontage.DirectionAstreSite(e, az)) + CielsMontage.DirectionLumiere(-e, az)).magnitude);
            }
            Verifier(err < 1e-5f, $"direction des lumières du ciel = convention « soleil » de l'importeur (écart {err:E1})");
            Verifier(errAstre < 1e-5f, $"astre dessiné à l'opposé de la direction de sa lumière (écart {errAstre:E1})");
            // hauteur : un soleil à e = 52° est à 52° au-dessus de l'horizon
            var d = CielsMontage.DirectionAstreSite(52, 35);
            Verifier(Proche(Mathf.Asin(d.y) * Mathf.Rad2Deg, 52, 1e-3f), $"hauteur du soleil « bleu » {N(Mathf.Asin(d.y) * Mathf.Rad2Deg)}°");
            Verifier(CielsMontage.Ciels.Count == 12 && CielsMontage.Noms.All(CielsMontage.Ciels.ContainsKey), "12 ciels, mêmes noms que NOMS_CIELS");
        }

        // ---- import
        static void Import(MontageTimeline tl, MontageCiel mc, MontageSegment[] segs)
        {
            var ciels = segs.Where(s => s.genre == MontageSegment.Genre.Ciel).ToArray();
            Verifier(tl && mc && mc.materiau && mc.materiau.shader.name == "ITHACA/Ciel Montage", "racine : MontageCiel et matériau « ITHACA/Ciel Montage »");
            Verifier(ciels.Length == 5, $"5 segments ciel importés ({ciels.Length})");
            Verifier(tl.piloterAmbiante, "ambiante pilotée (ciels qui éclairent)");
            Verifier(Proche(tl.outPt, 22), $"outPt {N(tl.outPt)}");
            Verifier(Camera.main && Camera.main.clearFlags == CameraClearFlags.Skybox, "caméra en fond Skybox");
            Verifier(RenderSettings.skybox == mc.materiau, "RenderSettings.skybox = Ciel.mat dans la scène enregistrée");
            Verifier(ciels.Count(s => s.lumiere) == 5, $"une Light par ciel qui a un astre (bleu, couchant, orage, lune, couvert) : {ciels.Count(s => s.lumiere)}");
            var cv = ciels.First(s => s.id == "c_couvert");
            Verifier(Proche(cv.astreI, 2) && Proche(cv.ambI, 0.5f) && Proche(cv.douceurCiel, 0.1f) && cv.ombresCiel == MontageSegment.Auto.Oui && cv.hauteurReglee && Proche(cv.hauteur, 60),
                     "réglages de lumière du couvert lus (astreI 2, ambI 0,5, douceur 0,1, ombres oui, hauteur 60°)");
            Verifier(ciels.Where(s => s.id != "c_couvert").All(s => s.astreI == 1 && s.ambI == 1 && s.douceurCiel < 0 && s.ombresCiel == MontageSegment.Auto.Automatique && !s.hauteurReglee),
                     "ciels sans réglages de lumière : valeurs automatiques (comportement inchangé)");
            var c = ciels.First(s => s.id == "c_couchant");
            Verifier(c.ciel == "couchant" && Proche(c.cielLum, 1.2f) && Proche(c.cielRot, 20) && Proche(c.vitN, 2) && Proche(c.nuages, 0.3f)
                     && ColorUtility.ToHtmlStringRGB(c.teinte) == "FFE8D0", "réglages du segment couchant lus (lum, rot, vitN, nuages, teinte)");
            var b = ciels.First(s => s.id == "c_bleu");
            Verifier(b.fondus.Count == 1 && b.fondus[0].entree && Proche(b.fondus[0].duree, 1), "fondu d'entrée du ciel bleu");
            var o = ciels.First(s => s.id == "c_orage"); var l = ciels.First(s => s.id == "c_lune");
            Verifier(o.enchainements.Count == 1 && l.enchainements.Count == 1 && !l.cielEclaire, "fondu enchaîné orage → lune ; lune n'éclaire pas");
            // matériau de la scène : état au début (bleu, fondu à 0)
            Verifier(Proche(mc.materiau.GetFloat("_OpA"), 0) && Proche(mc.materiau.GetFloat("_OpB"), 0), "Ciel.mat à t = 0 : opacités 0 (début du fondu d'entrée)");
        }

        // ---- 2. instants (fonctions de MontageCiel, contre les formules du site)
        static void Instants(MontageSegment[] segs)
        {
            void Un(float t, string[] attendus, float opA, float opB, string allume, float intensite, LightShadows ombres, float douceur, float ambI)
            {
                var ls = MontageCiel.Presents(segs, t);
                MontageCiel.Calques(ls, t, out var a, out var oa, out var b, out var ob);
                MontageCiel.Lumieres(segs, t);
                string noms = string.Join(",", ls.Select(x => x.seg.ciel));
                Verifier(noms == string.Join(",", attendus), $"t = {N(t)} : ciels présents [{noms}]");
                Verifier(Proche(oa, opA) && Proche(ob, opB), $"t = {N(t)} : opacités calque A {N(oa)} (attendu {N(opA)}), calque B {N(ob)} (attendu {N(opB)})");
                var allumees = segs.Where(s => s.genre == MontageSegment.Genre.Ciel && s.lumiere && s.lumiere.enabled).ToArray();
                if (allume == null) Verifier(allumees.Length == 0, $"t = {N(t)} : aucune lumière de ciel allumée ({allumees.Length})");
                else
                {
                    var s = allumees.Length == 1 ? allumees[0] : null;
                    Verifier(s && s.ciel == allume, $"t = {N(t)} : seule la lumière du ciel {allume} est allumée ({string.Join(",", allumees.Select(x => x.ciel))})");
                    if (s)
                    {
                        Verifier(Proche(s.lumiere.intensity, intensite), $"t = {N(t)} : intensité {N(s.lumiere.intensity)} (attendu {N(intensite)})");
                        Verifier(s.lumiere.shadows == ombres && Proche(s.douceur, douceur), $"t = {N(t)} : ombres {s.lumiere.shadows} (attendu {ombres}), douceur {N(s.douceur)} (attendu {N(douceur)})");
                        var C = CielsMontage.De(s.ciel);
                        float e = s.hauteurReglee ? s.hauteur : C.astre.e;
                        var vers = CielsMontage.DirectionLumiere(-e, C.astre.az + s.cielRot);
                        Verifier(Vector3.Angle(s.lumiere.transform.forward, vers) < 0.01f, $"t = {N(t)} : direction de la Light (rx = −{N(e)}, ry = {N(C.astre.az + s.cielRot)})");
                        float hl = Mathf.Asin(-s.lumiere.transform.forward.y) * Mathf.Rad2Deg;
                        Verifier(Proche(hl, e, 0.01f), $"t = {N(t)} : hauteur de la lumière {N(hl)}° (attendu {N(e)}°)");
                    }
                }
                bool amb = MontageCiel.Ambiante(segs, t, out var cc, out var cs);
                if (float.IsNaN(ambI)) Verifier(amb, $"t = {N(t)} : ambiante du ciel présente");
                else if (ambI <= 0) Verifier(!amb, $"t = {N(t)} : pas d'ambiante de ciel");
                else
                {
                    var C = CielsMontage.De(ls[ls.Count - 1].seg.ciel);
                    // intensité retrouvée sur la composante la plus forte de la couleur (teinte blanche dans ces cas)
                    var ref_ = CielsMontage.Lin(CielsMontage.Hex(C.ambC, Color.white));
                    float i = cc.maxColorComponent / ref_.maxColorComponent;
                    Verifier(amb && Proche(i, ambI, 2e-3f), $"t = {N(t)} : ambiante du ciel × {N(i)} (attendu {N(ambI)})");
                }
            }
            // bleu : fondu d'entrée à moitié ; nuages 0,05
            Un(0.5f, new[] { "bleu" }, 0.5f, 0, "bleu", 1.1f * 0.5f * (1 - 0.75f * 0.05f), LightShadows.Soft, 0.2f + 0.6f * 0.05f, 0.55f * 0.5f * (1 + 0.25f * 0.05f));
            // passage bleu → couchant : (5 − 4) / (min(6, 10) − 4) = 0,5 ; lumière du couchant (plus récent) seule, lum 1,2
            Un(5f, new[] { "bleu", "couchant" }, 1, 0.5f, "couchant", 1.2f * 1.2f * (1 - 0.75f * 0.3f), LightShadows.Soft, 0.2f + 0.6f * 0.3f, float.NaN);
            // orage : nuages 0,97 ≥ 0,85 → pas d'ombres, astre × (1 − 0,75 × 0,97)
            Un(12f, new[] { "orage" }, 1, 0, "orage", 0.15f * (1 - 0.75f * 0.97f), LightShadows.None, 0.2f + 0.6f * 0.97f, 0.5f * (1 + 0.25f * 0.97f));
            // fondu enchaîné (jonction 14 s, 1 s) : orage 0,5, lune 0,5 (lune commence à 14 : pas de passage en plus) ; lune n'éclaire pas
            Un(14f, new[] { "orage", "lune" }, 0.5f, 0.5f, null, 0, LightShadows.None, 0, -1);
            // lune, fondu de sortie de 2 s : (18 − 17,5) / 2 = 0,25
            Un(17.5f, new[] { "lune" }, 0.25f, 0, null, 0, LightShadows.None, 0, -1);
            // couvert réglé : astre 0,35 × (1 − 0,75 × 0,92) × 2 ; ombres imposées (auto : non), douceur 0,1 ; ambiante 0,75 × (1 + 0,25 × 0,92) × 0,5
            Un(20f, new[] { "couvert" }, 1, 0, "couvert", 0.35f * (1 - 0.75f * 0.92f) * 2, LightShadows.Soft, 0.1f, 0.75f * (1 + 0.25f * 0.92f) * 0.5f);
            // astre dessiné à la hauteur réglée : direction du matériau = −(direction de la Light)
            var cvs = segs.First(s => s.id == "c_couvert");
            var m = new Material(Shader.Find("ITHACA/Ciel Montage"));
            MontageCiel.Regler(m, segs, 20f, Color.black);
            Vector3 dA = m.GetVector("_AstreDA");
            float hA = Mathf.Asin(dA.y) * Mathf.Rad2Deg;
            Verifier(Proche(hA, 60, 0.01f) && (CielsMontage.SiteVersUnity(dA) + cvs.lumiere.transform.forward).magnitude < 1e-4f,
                     $"t = 20 : astre dessiné à {N(hA)}° (réglage 60°), à l'opposé de la Light");
            UnityEngine.Object.DestroyImmediate(m);
        }

        // ---- 3. horloge du montage (mode édition) et captures
        static int s_Images;

        static void Etape()
        {
            try { EtapeSure(); }
            catch (Exception x)
            {
                Debug.LogError("CIEL essai : échec : " + x);
                SessionState.EraseString(Cle);
                EditorApplication.update -= Etape;
                EditorApplication.Exit(1);
            }
        }

        static void EtapeSure()
        {
            var e = SessionState.GetString(Cle, "").Split('|');
            if (e.Length < 5) { EditorApplication.update -= Etape; return; }
            var tl = UnityEngine.Object.FindFirstObjectByType<MontageTimeline>();
            if (!tl) return;
            var etapes = e[1].Split(',');
            int index = int.Parse(e[2]);
            s_Erreurs = int.Parse(e[3]);
            bool captures = e[4] == "1";
            var etape = etapes[index];
            var segs = tl.GetComponentsInChildren<MontageSegment>(true);
            var bleu = segs.First(s => s.id == "c_bleu");
            float t;
            if (etape.StartsWith("t:")) t = float.Parse(etape.Substring(2), CultureInfo.InvariantCulture);
            else
            {
                // un ciel par image : le segment « bleu » prend le genre et les réglages par défaut du ciel (cielNeuf)
                var nom = etape.Substring(2); var C = CielsMontage.De(nom);
                bleu.ciel = nom; bleu.nuages = C.nuages; bleu.brume = C.brume; bleu.etoiles = C.etoiles; bleu.cielRot = 0; bleu.cielLum = 1; bleu.teinte = Color.white;
                bleu.astreI = 1; bleu.ambI = 1; bleu.douceurCiel = -1; bleu.ombresCiel = MontageSegment.Auto.Automatique; bleu.hauteurReglee = false;
                t = 3;
            }
            tl.apercuEdition = true; tl.lectureEdition = false; tl.pilotageExterne = true;
            tl.temps = t;
            Cadrer(tl, etape, segs);
            EditorApplication.QueuePlayerLoopUpdate();
            if (++s_Images < 4) return;          // quelques images de l'éditeur : LateUpdate de l'horloge passé
            s_Images = 0;

            var mc = tl.GetComponent<MontageCiel>();
            var sky = RenderSettings.skybox;
            if (etape.StartsWith("t:"))
            {
                MontageCiel.Calques(MontageCiel.Presents(segs, t), t, out _, out var oa, out _, out var ob);
                Verifier(sky && sky != mc.materiau && Proche(sky.GetFloat("_OpA"), oa) && Proche(sky.GetFloat("_OpB"), ob) && Proche(sky.GetFloat("_Temps"), t),
                         $"horloge t = {N(t)} : skybox = copie réglée (_OpA {N(sky ? sky.GetFloat("_OpA") : -1)}, _OpB {N(sky ? sky.GetFloat("_OpB") : -1)})");
                bool amb = MontageCiel.Ambiante(segs, t, out var cc, out _);
                if (amb) Verifier(RenderSettings.ambientMode == AmbientMode.Trilight && RenderSettings.ambientSkyColor.maxColorComponent > 0,
                                  $"horloge t = {N(t)} : ambiante Trilight {RenderSettings.ambientSkyColor}");
                if (captures && (t == 0.5f || t == 5f || t == 14f || t == 20f)) MontageCaptureEssai.Capturer(tl, "montage_ciel", e[0], t, "");
            }
            else
            {
                var nom = etape.Substring(2);
                Verifier(sky && sky.GetVector("_P1A").z == (CielsMontage.De(nom).aAstre && CielsMontage.De(nom).astre.lune ? 1 : 0), $"ciel {nom} : matériau réglé");
                MontageCaptureEssai.Capturer(tl, "ciel_" + nom, e[0], t, "");
            }
            index++;
            e[2] = index.ToString(); e[3] = s_Erreurs.ToString();
            SessionState.SetString(Cle, string.Join("|", e));
            if (index >= etapes.Length)
            {
                // état neutre : le matériau de la scène redevient le ciel de RenderSettings
                tl.Arreter();
                Verifier(RenderSettings.skybox == mc.materiau, "arrêt : RenderSettings.skybox = Ciel.mat (rien de temporaire enregistré)");
                SessionState.EraseString(Cle);
                EditorApplication.update -= Etape;
                Debug.Log($"CIEL essai : fin, {s_Erreurs} échec(s)");
                EditorApplication.Exit(s_Erreurs == 0 ? 0 : 1);
            }
        }

        // caméra : vers l'astre du ciel affiché (horizontale), levée pour voir le ciel et le sol
        static void Cadrer(MontageTimeline tl, string etape, MontageSegment[] segs)
        {
            var cam = Camera.main; if (!cam) return;
            cam.fieldOfView = 70;
            float az = 35, e = 25;
            var ls = MontageCiel.Presents(segs, tl.temps);
            if (ls.Count > 0)
            {
                var z = ls[ls.Count - 1].seg; var C = CielsMontage.De(z.ciel);
                if (C.aAstre) { az = C.astre.az + z.cielRot; e = MontageCiel.Hauteur(z); }
            }
            var vers = -CielsMontage.DirectionLumiere(-e, az);
            var horiz = new Vector3(vers.x, 0, vers.z).normalized;
            float tangage = Mathf.Clamp(e * 0.6f, 8, 30);
            var dir = Quaternion.AngleAxis(-tangage, Vector3.Cross(Vector3.up, horiz)) * horiz;
            cam.transform.position = -horiz * 6 + new Vector3(0, 1.6f, 0);
            cam.transform.rotation = Quaternion.LookRotation(dir, Vector3.up);
        }
    }
}
