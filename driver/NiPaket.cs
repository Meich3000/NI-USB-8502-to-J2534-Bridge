// Holt einzelne Dateien aus NI-Paketen (.nipkg = ar -> data.tar.gz -> .cab mit MSZIP). Erkannt wird nur ueber SHA-256.
// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;

public static class NiPaket
{
    public static string Hash(Stream s) { using (SHA256 h = SHA256.Create()) return Hex(h.ComputeHash(s)); }
    static string Hex(byte[] b) { var t = new StringBuilder(); foreach (byte x in b) t.Append(x.ToString("x2")); return t.ToString(); }

    public static void Download(string url, string file, Action<int> prozent)
    {
        ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        var q = (HttpWebRequest)WebRequest.Create(url);
        q.Timeout = 30000; q.ReadWriteTimeout = 60000;
        using (WebResponse r = q.GetResponse())
        using (Stream i = r.GetResponseStream())
        using (FileStream o = File.Create(file))
        {
            var b = new byte[1 << 17]; long sum = 0; int n, alt = -1;
            while ((n = i.Read(b, 0, b.Length)) > 0)
            {
                o.Write(b, 0, n); sum += n;
                int p = r.ContentLength > 0 ? (int)(sum * 100 / r.ContentLength) : 0;
                if (p != alt) { alt = p; if (prozent != null) prozent(p); }
            }
            if (r.ContentLength >= 0 && sum != r.ContentLength) throw new IOException("Download unvollstaendig");
        }
    }

    static void Voll(Stream s, byte[] b, int n) { int o = 0, k; while (o < n) { k = s.Read(b, o, n - o); if (k <= 0) throw new EndOfStreamException(); o += k; } }

    // Uebergibt jede Datei aus data.tar.gz an f(name, inhalt)
    public static void Lesen(string nipkg, Func<string, bool> will, Action<string, byte[]> f)
    {
        using (FileStream s = File.OpenRead(nipkg))
        {
            var h = new byte[60]; Voll(s, h, 8);
            if (Encoding.ASCII.GetString(h, 0, 8) != "!<arch>\n") throw new InvalidDataException("kein NI-Paket");
            while (s.Position + 60 <= s.Length)
            {
                Voll(s, h, 60);
                string name = Encoding.ASCII.GetString(h, 0, 16).Trim().TrimEnd('/');
                long len = long.Parse(Encoding.ASCII.GetString(h, 48, 10).Trim()), next = s.Position + len + (len & 1);
                if (name == "data.tar.gz") { using (var g = new GZipStream(s, CompressionMode.Decompress, true)) Tar(g, will, f); return; }
                s.Position = next;
            }
        }
        throw new InvalidDataException("data.tar.gz fehlt");
    }
    static void Tar(Stream s, Func<string, bool> will, Action<string, byte[]> f)
    {
        var h = new byte[512]; var skip = new byte[1 << 16]; string lang = null;
        while (true)
        {
            Voll(s, h, 512);
            if (h[0] == 0) return;
            string name = Encoding.UTF8.GetString(h, 0, 100).Split('\0')[0];
            long len = 0;
            if ((h[124] & 0x80) != 0) for (int i = 125; i < 136; i++) len = len << 8 | h[i];
            else len = Convert.ToInt64("0" + Encoding.ASCII.GetString(h, 124, 12).Trim('\0', ' '), 8);
            char typ = (char)h[156];
            if (lang != null) { name = lang; lang = null; }
            bool datei = typ == '0' || typ == '\0', l = typ == 'L';
            long rest = (512 - len % 512) % 512;
            if (l || datei && will(name))
            {
                var b = new byte[len]; Voll(s, b, (int)len);
                if (l) lang = Encoding.UTF8.GetString(b).TrimEnd('\0'); else f(name, b);
            }
            else rest += len;
            while (rest > 0) { int n = (int)Math.Min(rest, skip.Length); Voll(s, skip, n); rest -= n; }
        }
    }

    static uint U4(byte[] b, int o) { return BitConverter.ToUInt32(b, o); }
    static int U2(byte[] b, int o) { return BitConverter.ToUInt16(b, o); }
    static string Z(byte[] b, ref int o) { int a = o; while (b[o] != 0) o++; return Encoding.UTF8.GetString(b, a, o++ - a); }

    // Sucht im CAB nach Dateien mit den gesuchten Pruefsummen: gefunden(sha256, inhalt). Nur MSZIP und ungepackt.
    public static void Cab(byte[] b, Dictionary<string, bool> gesucht, Dictionary<long, bool> groessen, Action<string, byte[]> gefunden)
    {
        if (b.Length < 36 || U4(b, 0) != 0x4643534D) throw new InvalidDataException("kein CAB");
        int nf = U2(b, 26), n = U2(b, 28), fl = U2(b, 30), o = 36, rh = 0, rf = 0, rd = 0, of = (int)U4(b, 16);
        if ((fl & 4) != 0) { rh = U2(b, 36); rf = b[38]; rd = b[39]; o += 4 + rh; }
        if ((fl & 1) != 0) { Z(b, ref o); Z(b, ref o); }
        if ((fl & 2) != 0) { Z(b, ref o); Z(b, ref o); }
        for (int k = 0; k < nf; k++, o += 8 + rf)
        {
            var teile = new List<KeyValuePair<long, int>>(); long ende = 0; int p = of;
            for (int i = 0; i < n; i++)
            {
                int len = (int)U4(b, p); long pos = U4(b, p + 4); int ordner = U2(b, p + 8); p += 16; Z(b, ref p);
                if (ordner == k && groessen.ContainsKey(len)) { teile.Add(new KeyValuePair<long, int>(pos, len)); ende = Math.Max(ende, pos + len); }
            }
            if (teile.Count == 0) continue;
            int d = (int)U4(b, o), nd = U2(b, o + 4), art = U2(b, o + 6) & 15;
            if (art > 1) throw new InvalidDataException("CAB-Verfahren " + art + " nicht unterstuetzt");
            var aus = new byte[ende + 65536]; int w = 0;
            for (int i = 0; i < nd && w < ende; i++)
            {
                int cl = U2(b, d + 4), ul = U2(b, d + 6), q = d + 8 + rd, w0 = w;
                if (art == 0) { Buffer.BlockCopy(b, q, aus, w, cl); w += cl; }
                else { if (b[q] != 'C' || b[q + 1] != 'K') throw new InvalidDataException("CAB-Block"); w = new Inflate(b, q + 2, q + cl, aus, w).Run(); }
                if (w - w0 != ul) throw new InvalidDataException("CAB-Blocklaenge");
                d = q + cl;
            }
            if (w < ende) throw new InvalidDataException("CAB unvollstaendig");
            foreach (var t in teile)
            {
                var x = new byte[t.Value]; Buffer.BlockCopy(aus, (int)t.Key, x, 0, x.Length);
                string h = Hash(new MemoryStream(x));
                if (gesucht.ContainsKey(h)) gefunden(h, x);
            }
        }
    }

    // RFC 1951. Eigener Entpacker, weil MSZIP-Bloecke auf die vorigen 32 KB zurueckgreifen (kann DeflateStream nicht).
    class Inflate
    {
        static readonly int[] LB = { 3, 4, 5, 6, 7, 8, 9, 10, 11, 13, 15, 17, 19, 23, 27, 31, 35, 43, 51, 59, 67, 83, 99, 115, 131, 163, 195, 227, 258 };
        static readonly int[] LX = { 0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 2, 2, 2, 2, 3, 3, 3, 3, 4, 4, 4, 4, 5, 5, 5, 5, 0 };
        static readonly int[] DB = { 1, 2, 3, 4, 5, 7, 9, 13, 17, 25, 33, 49, 65, 97, 129, 193, 257, 385, 513, 769, 1025, 1537, 2049, 3073, 4097, 6145, 8193, 12289, 16385, 24577 };
        static readonly int[] DX = { 0, 0, 0, 0, 1, 1, 2, 2, 3, 3, 4, 4, 5, 5, 6, 6, 7, 7, 8, 8, 9, 9, 10, 10, 11, 11, 12, 12, 13, 13 };
        static readonly int[] CO = { 16, 17, 18, 0, 8, 7, 9, 6, 10, 5, 11, 4, 12, 3, 13, 2, 14, 1, 15 };
        readonly byte[] b, o; int p, w; readonly int e; uint acc; int cnt;
        public Inflate(byte[] ein, int von, int bis, byte[] aus, int ab) { b = ein; p = von; e = bis; o = aus; w = ab; }
        int Bits(int n)
        {
            while (cnt < n) { if (p >= e) throw new EndOfStreamException(); acc |= (uint)b[p++] << cnt; cnt += 8; }
            int v = (int)(acc & ((1u << n) - 1)); acc >>= n; cnt -= n; return v;
        }
        // Tabelle: Index = 15 Bits (umgedreht), Wert = Symbol << 4 | Laenge
        static int[] Baum(int[] l, int a, int n)
        {
            var t = new int[32768]; int code = 0;
            for (int len = 1; len < 16; len++, code <<= 1)
                for (int s = 0; s < n; s++)
                    if (l[a + s] == len)
                    {
                        int r = 0; for (int i = 0; i < len; i++) r |= (code >> i & 1) << len - 1 - i;
                        for (int i = r; i < 32768; i += 1 << len) t[i] = s << 4 | len;
                        code++;
                    }
            return t;
        }
        int Sym(int[] t)
        {
            while (cnt < 15 && p < e) { acc |= (uint)b[p++] << cnt; cnt += 8; }
            int v = t[acc & 32767], n = v & 15;
            if (n == 0 || n > cnt) throw new InvalidDataException("Huffman");
            acc >>= n; cnt -= n; return v >> 4;
        }
        public int Run()
        {
            int letzter;
            do
            {
                letzter = Bits(1); int typ = Bits(2);
                if (typ == 0)
                {
                    p -= cnt / 8; acc = 0; cnt = 0; int len = b[p] | b[p + 1] << 8; p += 4;
                    if (p + len > e) throw new EndOfStreamException();
                    Buffer.BlockCopy(b, p, o, w, len); p += len; w += len; continue;
                }
                int[] L, D;
                if (typ == 1)
                {
                    var l = new int[320];
                    for (int i = 0; i < 288; i++) l[i] = i < 144 ? 8 : i < 256 ? 9 : i < 280 ? 7 : 8;
                    for (int i = 288; i < 320; i++) l[i] = 5;
                    L = Baum(l, 0, 288); D = Baum(l, 288, 32);
                }
                else if (typ == 2)
                {
                    int nl = Bits(5) + 257, nd = Bits(5) + 1, nc = Bits(4) + 4; var c = new int[19]; var l = new int[nl + nd];
                    for (int i = 0; i < nc; i++) c[CO[i]] = Bits(3);
                    int[] C = Baum(c, 0, 19);
                    for (int i = 0; i < l.Length;)
                    {
                        int s = Sym(C), r, v = 0;
                        if (s < 16) { l[i++] = s; continue; }
                        if (s == 16) { v = l[i - 1]; r = 3 + Bits(2); } else r = s == 17 ? 3 + Bits(3) : 11 + Bits(7);
                        while (r-- > 0) l[i++] = v;
                    }
                    L = Baum(l, 0, nl); D = Baum(l, nl, nd);
                }
                else throw new InvalidDataException("Blocktyp");
                while (true)
                {
                    int s = Sym(L);
                    if (s < 256) { o[w++] = (byte)s; continue; }
                    if (s == 256) break;
                    int len = LB[s - 257] + Bits(LX[s - 257]); s = Sym(D);
                    int q = w - DB[s] - Bits(DX[s]);
                    if (q < 0) throw new InvalidDataException("Abstand");
                    while (len-- > 0) o[w++] = o[q++];
                }
            } while (letzter == 0);
            return w;
        }
    }
}
