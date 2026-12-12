// SPDX-License-Identifier: MIT
// Effets visuels des segments de montage (12/12/2026, export Unity étape 5), comme le site : effets.js (catalogue,
// fenêtres, etatEffets : état de chaque effet à l'instant t) et le lecteur JS 0.8.0 (render/effects.js, effectValues :
// valeurs du shader en repère objet). Le calcul sur chaque gaussienne est dans GaussianEffets.hlsl.
// Effets des gaussiennes (vidéos 4DGS, scènes 3DGS) : dissolution, evaporation, flammes, halo, hologramme, etincelles,
// glitch, teleportation, neon, projection ; au plus 4 à la fois (les premiers posés). « fondu » est l'opacité du segment
// (MontageSegment.fondus). Les modèles 3D n'ont que les fondus sur le site (jamais d'effets de particules).
// Réglage absent (NaN) : valeur par défaut, avec les mêmes règles que le site (réglage du catalogue ou valeur codée).
using System;
using System.Collections.Generic;
using UnityEngine;

namespace GaussianSplatting4D.Runtime
{
    [Serializable]
    public class MontageEffet
    {
        public string id, type, sens, couleur, direction;
        public float d = float.NaN, a = float.NaN, b = float.NaN;
        public float grain = float.NaN, vitesse = float.NaN, dispersion = float.NaN, hauteur = float.NaN, scintillement = float.NaN,
            intensite = float.NaN, pulsation = float.NaN, lignes = float.NaN, densite = float.NaN, amplitude = float.NaN,
            largeur = float.NaN, epaisseur = float.NaN, gresillement = float.NaN;
    }

    public static class MontageEffets
    {
        public const int Max = 4;
        static readonly Dictionary<string, int> Genres = new()
        {
            ["dissolve"] = 1, ["evaporate"] = 2, ["flames"] = 3, ["glow"] = 4, ["hologram"] = 5, ["sparkles"] = 6,
            ["glitch"] = 7, ["beam"] = 8, ["neon"] = 9, ["projection"] = 10,
        };

        // état d'un effet à l'instant (valeurs du lecteur JS)
        public class Fx
        {
            public string type;
            public float amount, grain, time, duration, speed, spread, height, flicker, strength = 1, intensity, pulse, lines, density,
                amplitude, progress, width, thickness, crackle;
            public Vector3 direction = Vector3.up;
            public Color color;
            public bool modeOut;
        }

        static float Borne(float x, float a, float b) => Mathf.Clamp(x, a, b);
        static float Lisse(float x) { x = Mathf.Clamp01(x); return x * x * (3 - 2 * x); }
        // courbe de transparence (épaisseur optique 5), comme MontageSegment
        static float Courbe(float w) => w >= 1 ? 1 : w <= 0 ? 0 : -Mathf.Log(1 - w * (1 - Mathf.Exp(-5))) / 5;
        static float Ou(float x, float d) => float.IsNaN(x) || x == 0 ? d : x;           // Number(x) || d
        static float Def(float x, float d) => float.IsNaN(x) ? d : x;                    // val() : réglage ou défaut du catalogue
        static Color Rgb(string hex, string def)
        {
            if (!Hex(hex, out var c) && !Hex(def, out c)) c = new Color(1, 0x7a / 255f, 0x1a / 255f);
            return c;
        }
        static bool Hex(string h, out Color c)
        {
            c = default;
            if (string.IsNullOrEmpty(h)) return false;
            h = h.TrimStart('#');
            if (h.Length != 6 || !int.TryParse(h, System.Globalization.NumberStyles.HexNumber, null, out int n)) return false;
            c = new Color((n >> 16) / 255f, ((n >> 8) & 255) / 255f, (n & 255) / 255f, 1);   // valeurs brutes 0…1, comme le site
            return true;
        }
        static readonly Dictionary<string, string> CouleurDefaut = new()
        {
            ["halo"] = "#59d8ff", ["hologramme"] = "#3fd0ff", ["etincelles"] = "#ffe28a", ["teleportation"] = "#6fe9ff",
            ["neon"] = "#ff4fd8", ["projection"] = "#5ab8ff", ["flammes"] = "#ff7a1a",
        };
        // directions de l'évaporation, repère du site (three.js) converti dans Unity (z opposé)
        static Vector3 Direction(string d) => d switch
        {
            "bas" => Vector3.down, "gauche" => Vector3.left, "droite" => Vector3.right, "avant" => Vector3.back, "arriere" => Vector3.forward,
            _ => Vector3.up,
        };

        /// <summary>Fenêtre [début, fin] (s, timeline) d'un effet du segment (effets.js, fenetre).</summary>
        public static (float a, float b) Fenetre(MontageSegment s, MontageEffet ef)
        {
            float len = Mathf.Max(0, s.b - s.a);
            if (!string.IsNullOrEmpty(ef.sens))
            {
                float d = Borne(Ou(ef.d, 0), 0, len);
                return ef.sens == "entree" ? (s.a, s.a + d) : (s.b - d, s.b);
            }
            float a = Borne(Ou(ef.a, 0), 0, len), b = Borne(float.IsNaN(ef.b) ? len : ef.b, a, len);
            return (s.a + a, s.a + b);
        }

        /// <summary>Effets actifs du segment à l'instant t (effets.js, etatEffets, sans les fondus) ; au plus 4.</summary>
        public static void Etat(MontageSegment s, float t, List<Fx> sortie)
        {
            sortie.Clear();
            foreach (var ef in s.effets)
            {
                if (ef == null || string.IsNullOrEmpty(ef.type)) continue;
                var (a, b) = Fenetre(s, ef);
                float d = b - a;
                switch (ef.type)
                {
                    case "dissolution":
                    {
                        float u = d > 0 ? Borne((t - a) / d, 0, 1) : 1;
                        float amount = ef.sens == "entree" ? 1 - u : u;
                        if (amount > 0) sortie.Add(new Fx { type = "dissolve", amount = 1 - Courbe(1 - amount), grain = 0.1f * Borne(Ou(ef.grain, 0), 0, 1) });
                        break;
                    }
                    case "evaporation":
                        if (t < a) break;
                        sortie.Add(new Fx { type = "evaporate", time = Mathf.Min(t, b) - a, duration = Mathf.Max(d, 0.05f), speed = Ou(ef.vitesse, 0.6f),
                                            direction = Direction(ef.direction), spread = Borne(Ou(ef.dispersion, 0), 0, 1) });
                        break;
                    case "flammes":
                    {
                        if (t < a || t > b) break;
                        float r = Mathf.Min(0.4f, d / 2), force = r > 0 ? Lisse(Mathf.Min(t - a, b - t) / r) : 1;
                        if (force > 0) sortie.Add(new Fx { type = "flames", time = t - a, height = Ou(ef.hauteur, 0.6f), color = Rgb(ef.couleur, "#ff7a1a"),
                                                           flicker = Borne(Ou(ef.scintillement, 0), 0, 1), strength = force });
                        break;
                    }
                    case "teleportation":
                    {
                        float u = d > 0 ? Borne((t - a) / d, 0, 1) : 1;
                        if (ef.sens == "entree" ? u < 1 : u > 0)
                            sortie.Add(new Fx { type = "beam", progress = u, modeOut = ef.sens != "entree", color = Rgb(ef.couleur, "#6fe9ff"),
                                                width = Borne(Def(ef.largeur, 0.15f), 0.05f, 0.5f), time = Mathf.Max(0, t - a) });
                        break;
                    }
                    case "halo": case "hologramme": case "etincelles": case "glitch": case "projection": case "neon":
                    {
                        if (t < a || t > b) break;
                        float r = Mathf.Min(0.3f, d / 2), force = r > 0 ? Lisse(Mathf.Min(t - a, b - t) / r) : 1;
                        if (force <= 0) break;
                        var fx = new Fx { time = t - a, strength = force, color = Rgb(ef.couleur, CouleurDefaut.TryGetValue(ef.type, out var cd) ? cd : null) };
                        switch (ef.type)
                        {
                            case "halo": fx.type = "glow"; fx.intensity = Borne(Def(ef.intensite, 0.6f), 0, 1); fx.pulse = Borne(Def(ef.pulsation, 0.3f), 0, 1); break;
                            case "hologramme": fx.type = "hologram"; fx.lines = Borne(Def(ef.lignes, 28), 5, 80); fx.speed = Borne(Def(ef.vitesse, 0.25f), 0, 2); fx.flicker = Borne(Def(ef.scintillement, 0.4f), 0, 1); break;
                            case "etincelles": fx.type = "sparkles"; fx.density = Borne(Def(ef.densite, 0.5f), 0, 1); fx.speed = Borne(Def(ef.vitesse, 0.35f), 0.05f, 1.5f); break;
                            case "glitch": fx.type = "glitch"; fx.intensity = Borne(Def(ef.intensite, 0.5f), 0, 1); fx.amplitude = Borne(Def(ef.amplitude, 0.08f), 0.01f, 0.4f); break;
                            case "projection": fx.type = "projection"; fx.crackle = Borne(Def(ef.gresillement, 0.5f), 0, 1); fx.lines = Borne(Def(ef.lignes, 60), 20, 120); break;
                            case "neon": fx.type = "neon"; fx.intensity = Borne(Def(ef.intensite, 0.7f), 0, 1); fx.thickness = Borne(Def(ef.epaisseur, 0.4f), 0, 1); break;
                        }
                        sortie.Add(fx);
                        break;
                    }
                }
            }
        }

        /// <summary>Valeurs du shader (16 float4) pour un rendu de matrice monde mw ; boîte : sujet en repère objet (taille
        /// nulle : inconnue). Rend le nombre d'effets écrits (effects.js, effectValues).</summary>
        public static int Valeurs(List<Fx> liste, Matrix4x4 mw, Bounds boite, Vector4[] sortie)
        {
            Array.Clear(sortie, 0, sortie.Length);
            if (liste == null || liste.Count == 0) return 0;
            var inv = mw.inverse;
            Vector3 VersObjet(Vector3 v) => inv.MultiplyVector(v);
            // axe objet ax tel que dot(p, ax) = projection monde de p sur la direction w (transposée de mw)
            Vector3 Axe(Vector3 w) => new Vector3(mw.m00 * w.x + mw.m10 * w.y + mw.m20 * w.z, mw.m01 * w.x + mw.m11 * w.y + mw.m21 * w.z, mw.m02 * w.x + mw.m12 * w.y + mw.m22 * w.z);
            float unit = VersObjet(Vector3.up).magnitude; if (unit <= 0) unit = 1;
            bool aBoite = boite.size.sqrMagnitude > 0;
            Vector3 pivot = boite.center; float rayon = boite.extents.magnitude;
            int n = 0;
            foreach (var fx in liste)
            {
                if (n >= Max) break;
                if (!Genres.TryGetValue(fx.type, out int kind)) continue;
                int o = n * 4;
                void Put(int k, float x, float y, float z, float w) => sortie[o + k] = new Vector4(x, y, z, w);
                float T = Mathf.Max(0, fx.time), S = Mathf.Clamp01(fx.strength);
                var c = fx.color;
                switch (kind)
                {
                    case 1:
                        Put(0, 1, Mathf.Clamp01(fx.amount), 0, 0);
                        Put(1, Mathf.Max(0, fx.grain) * unit, 0, 0, 0);
                        Put(3, unit, 0, 0, 0);
                        break;
                    case 2:
                    {
                        var w = fx.direction.sqrMagnitude < 1e-12f ? Vector3.up : fx.direction.normalized;
                        Put(0, 2, 0, Mathf.Max(0, fx.time), Mathf.Max(1e-3f, fx.duration));
                        var vel = VersObjet(w) * Mathf.Max(0, fx.speed);
                        Put(1, vel.x, vel.y, vel.z, Mathf.Clamp01(fx.spread));
                        var ax = Axe(w);
                        float mn = 0, iv = 0;
                        if (aBoite) { float cc = Vector3.Dot(pivot, ax), r = rayon * ax.magnitude; mn = cc - r; iv = r > 1e-9f ? 1 / (2 * r) : 0; }
                        Put(2, ax.x, ax.y, ax.z, mn);
                        Put(3, unit, iv, 0, 0);
                        break;
                    }
                    case 3:
                    {
                        Put(0, 3, 0, fx.time, Mathf.Clamp01(fx.strength));
                        var up = VersObjet(new Vector3(0, Mathf.Max(0, fx.height), 0));
                        Put(1, up.x, up.y, up.z, Mathf.Clamp01(fx.flicker));
                        Put(2, c.r, c.g, c.b, 0);
                        var sw = VersObjet(new Vector3(0.03f, 0, 0));
                        Put(3, unit, sw.x, sw.y, sw.z);
                        break;
                    }
                    case 4:
                    {
                        float I = Mathf.Clamp01(fx.intensity) * S * (1 - fx.pulse * 0.5f * (1 - Mathf.Cos(2 * Mathf.PI * 0.8f * T)));
                        Put(0, 4, I, T, 1.5f);
                        Put(1, c.r, c.g, c.b, 2.5f);
                        Put(3, unit, 0, 0, 0);
                        break;
                    }
                    case 5:
                    {
                        var ax = Axe(Vector3.up);
                        Put(0, 5, S, T, fx.speed);
                        Put(1, ax.x, ax.y, ax.z, Mathf.Max(0.5f, fx.lines));
                        Put(2, c.r, c.g, c.b, Mathf.Clamp01(fx.flicker));
                        Put(3, unit, 0, 0, 0);
                        break;
                    }
                    case 6:
                    {
                        var up = VersObjet(Vector3.up);
                        Put(0, 6, S, T, 0.02f + 0.13f * Mathf.Clamp01(fx.density));
                        Put(1, up.x, up.y, up.z, Mathf.Max(0, fx.speed));
                        Put(2, c.r, c.g, c.b, 0.004f * unit);
                        Put(3, unit, 0, 0, 0);
                        break;
                    }
                    case 7:
                    {
                        var ax = Axe(Vector3.up); var up = VersObjet(Vector3.up).normalized;
                        Put(0, 7, Mathf.Clamp01(fx.intensity) * S, T, Mathf.Max(0, fx.amplitude) * unit);
                        Put(1, ax.x, ax.y, ax.z, 0.06f);
                        Put(2, up.x, up.y, up.z, 0);
                        Put(3, unit, 0, 0, 0);
                        break;
                    }
                    case 8:
                    {
                        var ax = Axe(Vector3.up);
                        float mn = 0, iv = 0;
                        if (aBoite)
                        {
                            var h = boite.extents;
                            float r = Mathf.Abs(ax.x) * h.x + Mathf.Abs(ax.y) * h.y + Mathf.Abs(ax.z) * h.z;
                            mn = Vector3.Dot(boite.center, ax) - r; iv = r > 1e-9f ? 1 / (2 * r) : 0;
                        }
                        Put(0, 8, Mathf.Clamp01(fx.progress), T, fx.modeOut ? 1 : 0);
                        Put(1, ax.x, ax.y, ax.z, mn);
                        Put(2, c.r, c.g, c.b, Mathf.Clamp(fx.width, 0.01f, 1));
                        Put(3, unit, iv, 0, 0);
                        break;
                    }
                    case 10:
                    {
                        var ax = Axe(Vector3.up); float cr = Mathf.Clamp01(fx.crackle);
                        Put(0, 10, S, T, cr);
                        Put(1, ax.x, ax.y, ax.z, Mathf.Max(5, fx.lines));
                        Put(2, c.r, c.g, c.b, 0.04f * (0.5f + cr) * unit);
                        Put(3, unit, 0, 0, 0);
                        break;
                    }
                    default:
                    {
                        float th = Mathf.Clamp01(fx.thickness);
                        Put(0, 9, Mathf.Clamp01(fx.intensity) * S, T, 8 - 6.5f * th);
                        Put(1, c.r, c.g, c.b, 0);
                        Put(3, unit, 0, 0, 0);
                        break;
                    }
                }
                n++;
            }
            return n;
        }
    }
}
