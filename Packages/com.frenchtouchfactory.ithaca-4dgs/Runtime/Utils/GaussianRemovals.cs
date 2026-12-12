// SPDX-License-Identifier: MIT
// Copyright (c) 2026 French Touch Factory / ITHACA
//
// Liste de suppressions de gaussiennes de la plateforme ITHACA (12/12/2026, « sélecteur de gaussiennes » de la rubrique
// Cadrer de Mes données) : réglage NON destructif, comme le cadrage et la colorimétrie. Les fichiers du rendu ne changent
// pas ; la liste dit quelles gaussiennes de chaque fichier de séquence ignorer au chargement. Même format partout
// (visionneuse du site, partages, montages, index du .4dgs, lecteur JS, ce package) :
//   { "v": 1, "sequences": { <clé>: { "n": gaussiennes du fichier, "octets": taille du fichier, "empreinte": FNV-1a 32 bits
//     des 65 536 premiers octets (8 chiffres hexadécimaux), "nombre": gaussiennes supprimées, "plages": base64 } } }
//   clé : nom du fichier de la séquence ; dans un .4dgs (séquences sans nom), et à défaut de nom, l'entrée d'une séquence
//   est celle dont n, octets et empreinte correspondent à son fichier. Indices : rang de la gaussienne DANS LE FICHIER
//   (avant l'ordre de Morton de GaussianSplatRuntimeLoader). Entrée qui ne correspond plus au fichier : ignorée.
//   plages : par plage, entier LEB128 (écart depuis la fin de la précédente) puis entier LEB128 (longueur ≥ 1), le tout
//   en DEFLATE brut (sans en-tête zlib) puis base64.

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace GaussianSplatting4D.Runtime.Utils
{
    public sealed class GaussianRemovals
    {
        public sealed class Entry
        {
            public int n;
            public long octets;
            public string empreinte;
            public int nombre;
            public string plages;
        }

        public const int Version = 1;
        public const int HashBytes = 65536;
        public readonly Dictionary<string, Entry> sequences = new Dictionary<string, Entry>();

        /// <summary>Liste lue d'un texte JSON (fichier de la plateforme ou index .4dgs entier) ; null si absente ou illisible.</summary>
        public static GaussianRemovals Parse(string json)
        {
            if (string.IsNullOrEmpty(json)) return null;
            var o = json.TrimStart('﻿').FromJson<object>() as Dictionary<string, object>;
            if (o == null) return null;
            // index d'un .4dgs : liste dans le champ « suppressions »
            if (!o.ContainsKey("sequences") || o.ContainsKey("format")) o = o.TryGetValue("suppressions", out var s) ? s as Dictionary<string, object> : null;
            return FromObject(o);
        }

        public static GaussianRemovals FromObject(Dictionary<string, object> o)
        {
            if (o == null || !o.TryGetValue("v", out var v) || Convert.ToInt32(v) != Version) return null;
            if (!(o.TryGetValue("sequences", out var so) && so is Dictionary<string, object> seqs)) return null;
            var r = new GaussianRemovals();
            foreach (var kv in seqs)
            {
                if (!(kv.Value is Dictionary<string, object> e)) continue;
                try
                {
                    r.sequences[kv.Key] = new Entry
                    {
                        n = Convert.ToInt32(e["n"]), octets = Convert.ToInt64(e["octets"]), empreinte = e["empreinte"] as string,
                        nombre = Convert.ToInt32(e["nombre"]), plages = e["plages"] as string,
                    };
                }
                catch (Exception) { /* entrée illisible : ignorée */ }
            }
            return r.sequences.Count > 0 ? r : null;
        }

        /// <summary>FNV-1a 32 bits des 65 536 premiers octets du fichier.</summary>
        public static string Fingerprint(string path)
        {
            var b = new byte[HashBytes];
            int lu;
            using (var f = File.OpenRead(path)) lu = f.Read(b, 0, b.Length);
            uint h = 0x811c9dc5;
            for (int i = 0; i < lu; i++) h = unchecked((h ^ b[i]) * 0x01000193);
            return h.ToString("x8");
        }

        /// <summary>Gaussiennes d'un fichier .ftgsz / .trgz (en-tête JSON) ou PLY (element vertex) ; -1 si illisible.</summary>
        public static int FileGaussians(string path)
        {
            var b = new byte[HashBytes];
            int lu;
            using (var f = File.OpenRead(path)) lu = f.Read(b, 0, b.Length);
            var sig = lu >= 8 ? Encoding.ASCII.GetString(b, 0, 8) : "";
            if (sig == "FTGSZ002" || sig == "TRGSZ001")
            {
                int lg = BitConverter.ToInt32(b, 8);
                if (12 + lg > lu) return -1;
                var h = Encoding.UTF8.GetString(b, 12, lg).FromJson<object>() as Dictionary<string, object>;
                return h != null && h.TryGetValue("gaussiennes", out var g) ? Convert.ToInt32(g) : -1;
            }
            var t = Encoding.ASCII.GetString(b, 0, lu);
            int k = t.IndexOf("element vertex ", StringComparison.Ordinal);
            if (k < 0) return -1;
            int e = t.IndexOfAny(new[] { '\n', '\r' }, k);
            return int.TryParse(t.Substring(k + 15, (e < 0 ? t.Length : e) - k - 15).Trim(), out int n) ? n : -1;
        }

        /// <summary>Entrée de la séquence (par son nom, sinon celle qui correspond au fichier) ; null si aucune ou si l'entrée
        /// nommée ne correspond plus au fichier.</summary>
        public Entry Find(string name, string path)
        {
            int n = FileGaussians(path);
            long octets = new FileInfo(path).Length;
            string emp = Fingerprint(path);
            bool Va(Entry e) => e.n == n && e.octets == octets && e.empreinte == emp;
            if (!string.IsNullOrEmpty(name) && sequences.TryGetValue(name, out var en)) return Va(en) ? en : null;
            foreach (var e in sequences.Values) if (Va(e)) return e;
            return null;
        }

        /// <summary>Entrée → drapeaux (un octet par gaussienne du fichier, 1 = supprimée).</summary>
        public static byte[] Decode(Entry e)
        {
            byte[] o;
            using (var src = new MemoryStream(Convert.FromBase64String(e.plages)))
            using (var dz = new DeflateStream(src, CompressionMode.Decompress))
            using (var dst = new MemoryStream())
            {
                dz.CopyTo(dst);
                o = dst.ToArray();
            }
            var bits = new byte[e.n];
            int p = 0;
            long fin = 0;
            long Leb()
            {
                long v = 0; int s = 0; byte b;
                do
                {
                    if (p >= o.Length) throw new InvalidDataException("suppressions : plages tronquées");
                    b = o[p++]; v |= (long)(b & 127) << s; s += 7;
                } while ((b & 128) != 0);
                return v;
            }
            while (p < o.Length)
            {
                long debut = fin + Leb(), lg = Leb();
                if (lg < 1 || debut + lg > e.n) throw new InvalidDataException("suppressions : plage hors du fichier");
                for (long i = debut; i < debut + lg; i++) bits[i] = 1;
                fin = debut + lg;
            }
            return bits;
        }
    }
}
