// SPDX-License-Identifier: MIT
// Lecture et écriture JSON minimales pour l'import des montages (copie de JsonSimple de l'application ITHACA :
// JsonUtility ne lit pas les objets à clés libres : rendus, imports, séquences d'un partage de montage).
// Valeurs : Dictionary<string, object>, List<object>, double, string, bool, null.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace GaussianSplatting4D.Editor
{
    internal static class MontageJson
    {
        public static object Lire(string json)
        {
            int i = 0;
            json = json.TrimStart('﻿');
            var v = Valeur(json, ref i);
            return v;
        }

        static void Blancs(string s, ref int i) { while (i < s.Length && char.IsWhiteSpace(s[i])) i++; }

        static object Valeur(string s, ref int i)
        {
            Blancs(s, ref i);
            if (i >= s.Length) throw new FormatException("JSON incomplet");
            char c = s[i];
            if (c == '{')
            {
                var d = new Dictionary<string, object>();
                i++;
                Blancs(s, ref i);
                if (s[i] == '}') { i++; return d; }
                while (true)
                {
                    Blancs(s, ref i);
                    string k = Chaine(s, ref i);
                    Blancs(s, ref i);
                    if (s[i] != ':') throw new FormatException("JSON : « : » attendu");
                    i++;
                    d[k] = Valeur(s, ref i);
                    Blancs(s, ref i);
                    if (s[i] == ',') { i++; continue; }
                    if (s[i] == '}') { i++; return d; }
                    throw new FormatException("JSON : « , » ou « } » attendu");
                }
            }
            if (c == '[')
            {
                var l = new List<object>();
                i++;
                Blancs(s, ref i);
                if (s[i] == ']') { i++; return l; }
                while (true)
                {
                    l.Add(Valeur(s, ref i));
                    Blancs(s, ref i);
                    if (s[i] == ',') { i++; continue; }
                    if (s[i] == ']') { i++; return l; }
                    throw new FormatException("JSON : « , » ou « ] » attendu");
                }
            }
            if (c == '"') return Chaine(s, ref i);
            if (s.Length - i >= 4 && string.CompareOrdinal(s, i, "true", 0, 4) == 0) { i += 4; return true; }
            if (s.Length - i >= 5 && string.CompareOrdinal(s, i, "false", 0, 5) == 0) { i += 5; return false; }
            if (s.Length - i >= 4 && string.CompareOrdinal(s, i, "null", 0, 4) == 0) { i += 4; return null; }
            int debut = i;
            while (i < s.Length && "+-0123456789.eE".IndexOf(s[i]) >= 0) i++;
            if (i == debut) throw new FormatException("JSON : valeur illisible");
            return double.Parse(s.Substring(debut, i - debut), NumberStyles.Float, CultureInfo.InvariantCulture);
        }

        static string Chaine(string s, ref int i)
        {
            if (s[i] != '"') throw new FormatException("JSON : chaîne attendue");
            i++;
            var sb = new StringBuilder();
            while (true)
            {
                char c = s[i++];
                if (c == '"') return sb.ToString();
                if (c != '\\') { sb.Append(c); continue; }
                char e = s[i++];
                switch (e)
                {
                    case 'n': sb.Append('\n'); break;
                    case 't': sb.Append('\t'); break;
                    case 'r': sb.Append('\r'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case 'u': sb.Append((char)Convert.ToInt32(s.Substring(i, 4), 16)); i += 4; break;
                    default: sb.Append(e); break;
                }
            }
        }

        public static string Ecrire(object v)
        {
            var sb = new StringBuilder();
            Ecrire(sb, v);
            return sb.ToString();
        }

        static void Ecrire(StringBuilder sb, object v)
        {
            switch (v)
            {
                case null: sb.Append("null"); break;
                case bool b: sb.Append(b ? "true" : "false"); break;
                case string s: EcrireTexte(sb, s); break;
                case double d: sb.Append(d.ToString("R", CultureInfo.InvariantCulture)); break;
                case float f: sb.Append(f.ToString("R", CultureInfo.InvariantCulture)); break;
                case int n: sb.Append(n.ToString(CultureInfo.InvariantCulture)); break;
                case long n: sb.Append(n.ToString(CultureInfo.InvariantCulture)); break;
                case IDictionary<string, object> d:
                    sb.Append('{');
                    bool premier = true;
                    foreach (var kv in d)
                    {
                        if (!premier) sb.Append(',');
                        premier = false;
                        EcrireTexte(sb, kv.Key);
                        sb.Append(':');
                        Ecrire(sb, kv.Value);
                    }
                    sb.Append('}');
                    break;
                case System.Collections.IEnumerable l:
                    sb.Append('[');
                    bool p = true;
                    foreach (var x in l) { if (!p) sb.Append(','); p = false; Ecrire(sb, x); }
                    sb.Append(']');
                    break;
                default: EcrireTexte(sb, Convert.ToString(v, CultureInfo.InvariantCulture)); break;
            }
        }

        static void EcrireTexte(StringBuilder sb, string s)
        {
            sb.Append('"');
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4")); else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
        }

        // ---- accès commodes
        public static Dictionary<string, object> Objet(object o, string cle) => o is Dictionary<string, object> d && d.TryGetValue(cle, out var v) ? v as Dictionary<string, object> : null;
        public static List<object> Liste(object o, string cle) => o is Dictionary<string, object> d && d.TryGetValue(cle, out var v) ? v as List<object> : null;
        public static string Texte(object o, string cle) => o is Dictionary<string, object> d && d.TryGetValue(cle, out var v) ? v as string : null;
        public static bool A(object o, string cle) => o is Dictionary<string, object> d && d.ContainsKey(cle) && d[cle] != null;
        public static double Nombre(object o, string cle, double defaut = 0) => o is Dictionary<string, object> d && d.TryGetValue(cle, out var v) && v is double x ? x : defaut;
        public static bool Booleen(object o, string cle, bool defaut) => o is Dictionary<string, object> d && d.TryGetValue(cle, out var v) && v is bool b ? b : defaut;
    }
}
