// QR codes for the "Connect a tablet" window. Byte mode, error correction level M, versions 1 to 10 (up to 213 bytes).
// Follows ISO/IEC 18004; no dependencies.
using System;
using System.Collections.Generic;
using System.Text;

namespace LanTalk {

public static class Qr {
    // Per version (index 1..10), level M: error correction bytes per block, then (blocks, data bytes) for each group.
    static readonly int[][] Blocks = {
        null,
        new int[] { 10, 1, 16 }, new int[] { 16, 1, 28 }, new int[] { 26, 1, 44 }, new int[] { 18, 2, 32 }, new int[] { 24, 2, 43 },
        new int[] { 16, 4, 27 }, new int[] { 18, 4, 31 }, new int[] { 22, 2, 38, 2, 39 }, new int[] { 22, 3, 36, 2, 37 }, new int[] { 26, 4, 43, 1, 44 },
    };
    static readonly int[][] Align = {
        null, new int[0], new int[] { 6, 18 }, new int[] { 6, 22 }, new int[] { 6, 26 }, new int[] { 6, 30 }, new int[] { 6, 34 },
        new int[] { 6, 22, 38 }, new int[] { 6, 24, 42 }, new int[] { 6, 26, 46 }, new int[] { 6, 28, 50 },
    };
    public const int MaxBytes = 213;

    static int DataBytes(int v) { int[] b = Blocks[v]; int n = 0; for (int i = 1; i + 1 < b.Length; i += 2) n += b[i] * b[i + 1]; return n; }

    // True = dark. [row, column]; no quiet zone.
    public static bool[,] Encode(string text) {
        byte[] data = Encoding.UTF8.GetBytes(text);
        int v = 1;
        while (v <= 10 && 4 + (v < 10 ? 8 : 16) + data.Length * 8 > DataBytes(v) * 8) v++;
        if (v > 10) throw new ArgumentException("too long for a QR code here");
        byte[] cw = Interleave(v, Bits(v, data));
        int size = v * 4 + 17;
        bool[,] best = null; int bestScore = int.MaxValue;
        for (int mask = 0; mask < 8; mask++) {
            bool[,] m = new bool[size, size], fn = new bool[size, size];
            Functions(v, size, m, fn);
            Place(size, m, fn, cw);
            Mask(size, m, fn, mask);
            Format(size, m, fn, mask);
            int s = Penalty(size, m);
            if (s < bestScore) { bestScore = s; best = m; }
        }
        return best;
    }

    static byte[] Bits(int v, byte[] data) {
        int cap = DataBytes(v);
        List<bool> b = new List<bool>();
        Action<int, int> put = delegate (int val, int n) { for (int i = n - 1; i >= 0; i--) b.Add(((val >> i) & 1) != 0); };
        put(4, 4);                              // byte mode
        put(data.Length, v < 10 ? 8 : 16);
        foreach (byte x in data) put(x, 8);
        put(0, Math.Min(4, cap * 8 - b.Count)); // terminator
        while (b.Count % 8 != 0) b.Add(false);
        byte[] r = new byte[cap];
        for (int i = 0; i < b.Count; i++) if (b[i]) r[i >> 3] |= (byte)(0x80 >> (i & 7));
        for (int i = b.Count / 8, k = 0; i < cap; i++, k++) r[i] = (byte)(k % 2 == 0 ? 0xEC : 0x11);
        return r;
    }

    // Splits into blocks, adds Reed-Solomon bytes to each, and interleaves them.
    static byte[] Interleave(int v, byte[] data) {
        int[] t = Blocks[v]; int ec = t[0];
        List<byte[]> dat = new List<byte[]>(), eccs = new List<byte[]>();
        int at = 0;
        for (int g = 1; g + 1 < t.Length; g += 2)
            for (int i = 0; i < t[g]; i++) { byte[] d = new byte[t[g + 1]]; Array.Copy(data, at, d, 0, d.Length); at += d.Length; dat.Add(d); eccs.Add(Rs(d, ec)); }
        List<byte> r = new List<byte>();
        int longest = 0; foreach (byte[] d in dat) longest = Math.Max(longest, d.Length);
        for (int i = 0; i < longest; i++) foreach (byte[] d in dat) if (i < d.Length) r.Add(d[i]);
        for (int i = 0; i < ec; i++) foreach (byte[] e in eccs) r.Add(e[i]);
        return r.ToArray();
    }

    static int Mul(int a, int b) { // GF(256), polynomial 0x11D
        int r = 0;
        for (int i = 7; i >= 0; i--) { r = (r << 1) ^ ((r >> 7) * 0x11D); if (((b >> i) & 1) != 0) r ^= a; }
        return r;
    }
    public static byte[] Rs(byte[] data, int n) {
        int[] gen = new int[n]; gen[n - 1] = 1; int root = 1;
        for (int i = 0; i < n; i++) {
            for (int j = 0; j < n; j++) { gen[j] = Mul(gen[j], root); if (j + 1 < n) gen[j] ^= gen[j + 1]; }
            root = Mul(root, 2);
        }
        int[] rem = new int[n];
        foreach (byte d in data) {
            int f = d ^ rem[0];
            Array.Copy(rem, 1, rem, 0, n - 1); rem[n - 1] = 0;
            for (int j = 0; j < n; j++) rem[j] ^= Mul(gen[j], f);
        }
        byte[] r = new byte[n]; for (int i = 0; i < n; i++) r[i] = (byte)rem[i];
        return r;
    }

    static void Set(bool[,] m, bool[,] fn, int row, int col, bool dark) { m[row, col] = dark; fn[row, col] = true; }

    static void Functions(int v, int size, bool[,] m, bool[,] fn) {
        for (int i = 0; i < size; i++) { Set(m, fn, 6, i, i % 2 == 0); Set(m, fn, i, 6, i % 2 == 0); } // timing
        foreach (int[] c in new int[][] { new int[] { 3, 3 }, new int[] { 3, size - 4 }, new int[] { size - 4, 3 } })
            for (int dr = -4; dr <= 4; dr++) for (int dc = -4; dc <= 4; dc++) {
                int r = c[0] + dr, k = c[1] + dc;
                if (r < 0 || r >= size || k < 0 || k >= size) continue;
                int d = Math.Max(Math.Abs(dr), Math.Abs(dc));
                Set(m, fn, r, k, d != 2 && d != 4);
            }
        int[] a = Align[v];
        for (int i = 0; i < a.Length; i++) for (int j = 0; j < a.Length; j++) {
            if (i == 0 && j == 0 || i == 0 && j == a.Length - 1 || i == a.Length - 1 && j == 0) continue; // under the finders
            for (int dr = -2; dr <= 2; dr++) for (int dc = -2; dc <= 2; dc++) Set(m, fn, a[i] + dr, a[j] + dc, Math.Max(Math.Abs(dr), Math.Abs(dc)) != 1);
        }
        Format(size, m, fn, 0); // reserve; drawn for real after masking
        if (v >= 7) {
            int rem = v; for (int i = 0; i < 12; i++) rem = (rem << 1) ^ ((rem >> 11) * 0x1F25);
            int bits = v << 12 | rem;
            for (int i = 0; i < 18; i++) {
                bool bit = ((bits >> i) & 1) != 0; int p = size - 11 + i % 3, q = i / 3;
                Set(m, fn, q, p, bit); Set(m, fn, p, q, bit);
            }
        }
    }

    public static int FormatBits(int mask) { // level M is 00
        int data = 0 << 3 | mask, rem = data;
        for (int i = 0; i < 10; i++) rem = (rem << 1) ^ ((rem >> 9) * 0x537);
        return (data << 10 | rem) ^ 0x5412;
    }
    static void Format(int size, bool[,] m, bool[,] fn, int mask) {
        int bits = FormatBits(mask);
        Func<int, bool> bit = delegate (int i) { return ((bits >> i) & 1) != 0; };
        for (int i = 0; i <= 5; i++) Set(m, fn, i, 8, bit(i));
        Set(m, fn, 7, 8, bit(6)); Set(m, fn, 8, 8, bit(7)); Set(m, fn, 8, 7, bit(8));
        for (int i = 9; i < 15; i++) Set(m, fn, 8, 14 - i, bit(i));
        for (int i = 0; i < 8; i++) Set(m, fn, 8, size - 1 - i, bit(i));
        for (int i = 8; i < 15; i++) Set(m, fn, size - 15 + i, 8, bit(i));
        Set(m, fn, size - 8, 8, true); // always dark
    }

    static void Place(int size, bool[,] m, bool[,] fn, byte[] cw) {
        int i = 0;
        for (int right = size - 1; right >= 1; right -= 2) {
            if (right == 6) right = 5;
            for (int vert = 0; vert < size; vert++)
                for (int j = 0; j < 2; j++) {
                    int col = right - j, row = ((right + 1) & 2) == 0 ? size - 1 - vert : vert;
                    if (fn[row, col] || i >= cw.Length * 8) continue;
                    m[row, col] = ((cw[i >> 3] >> (7 - (i & 7))) & 1) != 0; i++;
                }
        }
    }

    public static bool MaskBit(int mask, int row, int col) {
        switch (mask) {
            case 0: return (row + col) % 2 == 0;
            case 1: return row % 2 == 0;
            case 2: return col % 3 == 0;
            case 3: return (row + col) % 3 == 0;
            case 4: return (row / 2 + col / 3) % 2 == 0;
            case 5: return row * col % 2 + row * col % 3 == 0;
            case 6: return (row * col % 2 + row * col % 3) % 2 == 0;
            default: return ((row + col) % 2 + row * col % 3) % 2 == 0;
        }
    }
    static void Mask(int size, bool[,] m, bool[,] fn, int mask) {
        for (int r = 0; r < size; r++) for (int c = 0; c < size; c++) if (!fn[r, c] && MaskBit(mask, r, c)) m[r, c] = !m[r, c];
    }

    static int Penalty(int size, bool[,] m) {
        int score = 0, dark = 0;
        for (int pass = 0; pass < 2; pass++)
            for (int a = 0; a < size; a++) {
                int run = 1;
                for (int b = 1; b <= size; b++) {
                    bool same = b < size && (pass == 0 ? m[a, b] == m[a, b - 1] : m[b, a] == m[b - 1, a]);
                    if (same) { run++; continue; }
                    if (run >= 5) score += run - 2;
                    run = 1;
                }
                for (int b = 0; b + 10 < size + 4; b++) { // 1:1:3:1:1 with four light modules on one side
                    Func<int, bool> at = delegate (int k) { int x = b + k - 4; if (x < 0 || x >= size) return false; return pass == 0 ? m[a, x] : m[x, a]; };
                    bool core = at(4) && !at(5) && at(6) && at(7) && at(8) && !at(9) && at(10);
                    if (core && (!at(0) && !at(1) && !at(2) && !at(3) || !at(11) && !at(12) && !at(13) && !at(14))) score += 40;
                }
            }
        for (int r = 0; r + 1 < size; r++) for (int c = 0; c + 1 < size; c++)
            if (m[r, c] == m[r, c + 1] && m[r, c] == m[r + 1, c] && m[r, c] == m[r + 1, c + 1]) score += 3;
        for (int r = 0; r < size; r++) for (int c = 0; c < size; c++) if (m[r, c]) dark++;
        score += Math.Abs(dark * 20 - size * size * 10) / (size * size) * 10;
        return score;
    }
}
}
