using System;
using System.Collections.Generic;
using System.Text;

namespace BiliDanmaku
{
    /// <summary>
    /// 最小 QR 编码器：字节模式、纠错等级 L、版本 1-7。
    /// 只为了显示登录二维码，够用即可。
    /// </summary>
    public static class QrCode
    {
        // 版本 1-7 在纠错等级 L 下的参数
        static readonly int[] DataCodewords = { 19, 34, 55, 80, 108, 136, 156 };
        static readonly int[] EccPerBlock = { 7, 10, 15, 20, 26, 18, 20 };
        static readonly int[] BlockCount = { 1, 1, 1, 1, 1, 2, 2 };
        static readonly int[][] Align =
        {
            null,
            new int[] { 6, 18 },
            new int[] { 6, 22 },
            new int[] { 6, 26 },
            new int[] { 6, 30 },
            new int[] { 6, 34 },
            new int[] { 6, 22, 38 }
        };

        public static bool[,] Encode(string text)
        {
            return Encode(text, -1);
        }

        /// <summary>mask = -1 时自动挑最优掩码，否则用指定掩码（调试用）</summary>
        public static bool[,] Encode(string text, int forcedMask)
        {
            byte[] data = Encoding.UTF8.GetBytes(text);
            int version = 0;
            for (int v = 1; v <= 7; v++)
            {
                if (data.Length + 2 <= DataCodewords[v - 1]) { version = v; break; }
            }
            if (version == 0) throw new Exception("二维码内容过长（上限 154 字节）");

            byte[] codewords = BuildCodewords(data, version);
            int size = 17 + version * 4;
            bool[,] mod = new bool[size, size];
            bool[,] func = new bool[size, size];

            DrawFunctionPatterns(mod, func, version, size);
            PlaceData(mod, func, codewords, size);

            int bestMask = 0;
            if (forcedMask >= 0)
            {
                bestMask = forcedMask;
            }
            else
            {
                int bestScore = int.MaxValue;
                for (int m = 0; m < 8; m++)
                {
                    bool[,] trial = (bool[,])mod.Clone();
                    ApplyMask(trial, func, m, size);
                    DrawFormat(trial, func, size, m);
                    int score = Penalty(trial, size);
                    if (score < bestScore) { bestScore = score; bestMask = m; }
                }
            }

            ApplyMask(mod, func, bestMask, size);
            DrawFormat(mod, func, size, bestMask);
            Mask = bestMask;
            Version = version;
            return mod;
        }

        public static int Mask;
        public static int Version;

        // ---------------- 码字 ----------------

        static byte[] BuildCodewords(byte[] data, int version)
        {
            int totalData = DataCodewords[version - 1];
            var bits = new List<bool>();
            Put(bits, 4, 4);                 // 字节模式
            Put(bits, data.Length, 8);       // 长度（版本 1-9 用 8 位）
            foreach (byte b in data) Put(bits, b, 8);

            int capacityBits = totalData * 8;
            if (bits.Count > capacityBits) throw new Exception("数据溢出");
            Put(bits, 0, Math.Min(4, capacityBits - bits.Count));
            while (bits.Count % 8 != 0) bits.Add(false);

            var bytes = new List<byte>();
            for (int i = 0; i < bits.Count; i += 8)
            {
                int v = 0;
                for (int j = 0; j < 8; j++) v = (v << 1) | (bits[i + j] ? 1 : 0);
                bytes.Add((byte)v);
            }
            bool toggle = true;
            while (bytes.Count < totalData) { bytes.Add(toggle ? (byte)0xEC : (byte)0x11); toggle = !toggle; }

            int blocks = BlockCount[version - 1];
            int eccLen = EccPerBlock[version - 1];
            int perBlock = totalData / blocks;

            var dataBlocks = new byte[blocks][];
            var eccBlocks = new byte[blocks][];
            for (int i = 0; i < blocks; i++)
            {
                var blk = new byte[perBlock];
                Array.Copy(bytes.ToArray(), i * perBlock, blk, 0, perBlock);
                dataBlocks[i] = blk;
                eccBlocks[i] = ReedSolomon(blk, eccLen);
            }

            var result = new List<byte>(totalData + blocks * eccLen);
            for (int i = 0; i < perBlock; i++)
                for (int b = 0; b < blocks; b++) result.Add(dataBlocks[b][i]);
            for (int i = 0; i < eccLen; i++)
                for (int b = 0; b < blocks; b++) result.Add(eccBlocks[b][i]);

            return result.ToArray();
        }

        static void Put(List<bool> bits, int value, int len)
        {
            for (int i = len - 1; i >= 0; i--) bits.Add(((value >> i) & 1) != 0);
        }

        static byte[] ReedSolomon(byte[] data, int eccLen)
        {
            byte[] gen = RsGenerator(eccLen);
            var res = new byte[eccLen];
            foreach (byte b in data)
            {
                int factor = b ^ res[0];
                Array.Copy(res, 1, res, 0, eccLen - 1);
                res[eccLen - 1] = 0;
                for (int i = 0; i < eccLen; i++)
                    res[i] ^= (byte)GfMul(gen[i], factor);
            }
            return res;
        }

        static byte[] RsGenerator(int degree)
        {
            var result = new byte[degree];
            result[degree - 1] = 1;
            int root = 1;
            for (int i = 0; i < degree; i++)
            {
                for (int j = 0; j < degree; j++)
                {
                    result[j] = (byte)GfMul(result[j], root);
                    if (j + 1 < degree) result[j] ^= result[j + 1];
                }
                root = GfMul(root, 0x02);
            }
            return result;
        }

        static int GfMul(int x, int y)
        {
            int z = 0;
            for (int i = 7; i >= 0; i--)
            {
                z = (z << 1) ^ ((z >> 7) * 0x11D);
                z ^= ((y >> i) & 1) * x;
            }
            return z & 0xFF;
        }

        // ---------------- 图形 ----------------

        static void DrawFunctionPatterns(bool[,] m, bool[,] f, int version, int size)
        {
            for (int i = 0; i < size; i++)
            {
                SetF(m, f, 6, i, i % 2 == 0);
                SetF(m, f, i, 6, i % 2 == 0);
            }

            DrawFinder(m, f, 3, 3);
            DrawFinder(m, f, size - 4, 3);
            DrawFinder(m, f, 3, size - 4);

            if (version >= 2)
            {
                int[] pos = Align[version - 1];
                int n = pos.Length;
                for (int i = 0; i < n; i++)
                {
                    for (int j = 0; j < n; j++)
                    {
                        if ((i == 0 && j == 0) || (i == 0 && j == n - 1) || (i == n - 1 && j == 0)) continue;
                        DrawAlign(m, f, pos[i], pos[j]);
                    }
                }
            }

            DrawFormat(m, f, size, 0);
        }

        static void DrawFinder(bool[,] m, bool[,] f, int cx, int cy)
        {
            int size = m.GetLength(0);
            for (int dy = -4; dy <= 4; dy++)
            {
                for (int dx = -4; dx <= 4; dx++)
                {
                    int x = cx + dx, y = cy + dy;
                    if (x < 0 || x >= size || y < 0 || y >= size) continue;
                    int dist = Math.Max(Math.Abs(dx), Math.Abs(dy));
                    SetF(m, f, x, y, dist != 2 && dist != 4);
                }
            }
        }

        static void DrawAlign(bool[,] m, bool[,] f, int cx, int cy)
        {
            for (int dy = -2; dy <= 2; dy++)
                for (int dx = -2; dx <= 2; dx++)
                    SetF(m, f, cx + dx, cy + dy, Math.Max(Math.Abs(dx), Math.Abs(dy)) != 1);
        }

        static void SetF(bool[,] m, bool[,] f, int x, int y, bool dark)
        {
            if (x < 0 || y < 0 || x >= m.GetLength(0) || y >= m.GetLength(1)) return;
            m[y, x] = dark;
            f[y, x] = true;
        }

        static void PlaceData(bool[,] m, bool[,] f, byte[] data, int size)
        {
            int i = 0;
            for (int right = size - 1; right >= 1; right -= 2)
            {
                if (right == 6) right = 5;
                for (int vert = 0; vert < size; vert++)
                {
                    for (int j = 0; j < 2; j++)
                    {
                        int x = right - j;
                        bool upward = ((right + 1) & 2) == 0;
                        int y = upward ? size - 1 - vert : vert;
                        if (!f[y, x] && i < data.Length * 8)
                        {
                            m[y, x] = ((data[i >> 3] >> (7 - (i & 7))) & 1) != 0;
                            i++;
                        }
                    }
                }
            }
        }

        static void ApplyMask(bool[,] m, bool[,] f, int mask, int size)
        {
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    if (f[y, x]) continue;
                    bool inv;
                    switch (mask)
                    {
                        case 0: inv = (x + y) % 2 == 0; break;
                        case 1: inv = y % 2 == 0; break;
                        case 2: inv = x % 3 == 0; break;
                        case 3: inv = (x + y) % 3 == 0; break;
                        case 4: inv = (x / 3 + y / 2) % 2 == 0; break;
                        case 5: inv = x * y % 2 + x * y % 3 == 0; break;
                        case 6: inv = (x * y % 2 + x * y % 3) % 2 == 0; break;
                        default: inv = ((x + y) % 2 + x * y % 3) % 2 == 0; break;
                    }
                    if (inv) m[y, x] = !m[y, x];
                }
            }
        }

        static void DrawFormat(bool[,] m, bool[,] f, int size, int mask)
        {
            int data = (1 << 3) | mask;   // 纠错等级 L 的指示位是 01
            int rem = data;
            for (int i = 0; i < 10; i++) rem = (rem << 1) ^ ((rem >> 9) * 0x537);
            int bits = ((data << 10) | rem) ^ 0x5412;

            for (int i = 0; i <= 5; i++) SetF(m, f, 8, i, Bit(bits, i));
            SetF(m, f, 8, 7, Bit(bits, 6));
            SetF(m, f, 8, 8, Bit(bits, 7));
            SetF(m, f, 7, 8, Bit(bits, 8));
            for (int i = 9; i < 15; i++) SetF(m, f, 14 - i, 8, Bit(bits, i));

            for (int i = 0; i < 8; i++) SetF(m, f, size - 1 - i, 8, Bit(bits, i));
            for (int i = 8; i < 15; i++) SetF(m, f, 8, size - 15 + i, Bit(bits, i));
            SetF(m, f, 8, size - 8, true);
        }

        static bool Bit(int v, int i) { return ((v >> i) & 1) != 0; }

        // ---------------- 掩码评分 ----------------

        static int Penalty(bool[,] m, int size)
        {
            int score = 0;

            // 规则 1：连续同色 5 个以上
            for (int y = 0; y < size; y++)
            {
                int run = 1;
                for (int x = 1; x < size; x++)
                {
                    if (m[y, x] == m[y, x - 1]) { run++; if (run == 5) score += 3; else if (run > 5) score++; }
                    else run = 1;
                }
            }
            for (int x = 0; x < size; x++)
            {
                int run = 1;
                for (int y = 1; y < size; y++)
                {
                    if (m[y, x] == m[y - 1, x]) { run++; if (run == 5) score += 3; else if (run > 5) score++; }
                    else run = 1;
                }
            }

            // 规则 2：2x2 同色块
            for (int y = 0; y < size - 1; y++)
                for (int x = 0; x < size - 1; x++)
                {
                    bool c = m[y, x];
                    if (c == m[y, x + 1] && c == m[y + 1, x] && c == m[y + 1, x + 1]) score += 3;
                }

            // 规则 3：类似定位图形的 1011101 组合
            for (int y = 0; y < size; y++)
                for (int x = 0; x + 6 < size; x++)
                    if (Pat(m, x, y, 1, 0)) score += 40;
            for (int x = 0; x < size; x++)
                for (int y = 0; y + 6 < size; y++)
                    if (Pat(m, x, y, 0, 1)) score += 40;

            // 规则 4：黑白比例偏离
            int dark = 0;
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++) if (m[y, x]) dark++;
            int total = size * size;
            int k = Math.Abs(dark * 20 - total * 10) / total;
            score += k * 10;

            return score;
        }

        static bool Pat(bool[,] m, int x, int y, int dx, int dy)
        {
            int[] p = { 1, 0, 1, 1, 1, 0, 1 };
            for (int i = 0; i < 7; i++)
                if (m[y + dy * i, x + dx * i] != (p[i] == 1)) return false;
            return true;
        }
    }
}
