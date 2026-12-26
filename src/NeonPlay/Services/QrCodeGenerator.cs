using System.IO;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace NeonPlay.Services;

/// <summary>
/// Pure self-contained ISO/IEC 18004 QR Code encoder (Byte mode, ECC Level M, Versions 1..10)
/// with 8-mask penalty evaluation and sharp pixel-aligned WPF BitmapSource / PNG rendering.
/// </summary>
public static class QrCodeGenerator
{
    // ISO/IEC 18004 Table 9 for ECC Level M (format bits = 00), Versions 1..10:
    // (TotalCodewords, EccPerBlock, BlocksGroup1, DataPerBlockG1, BlocksGroup2, DataPerBlockG2)
    private static readonly (int Total, int EccPerBlock, int G1Blocks, int G1Data, int G2Blocks, int G2Data)[] s_eccM =
    [
        (0, 0, 0, 0, 0, 0),
        (26,  10, 1, 16, 0, 0),  // v1 (21x21)
        (44,  16, 1, 28, 0, 0),  // v2 (25x25)
        (70,  26, 1, 44, 0, 0),  // v3 (29x29)
        (100, 18, 2, 32, 0, 0),  // v4 (33x33)
        (134, 24, 2, 43, 0, 0),  // v5 (37x37)
        (172, 16, 4, 27, 0, 0),  // v6 (41x41)
        (196, 18, 4, 31, 0, 0),  // v7 (45x45)
        (242, 22, 2, 38, 2, 39), // v8 (49x49)
        (292, 22, 3, 36, 2, 37), // v9 (53x53)
        (346, 26, 4, 43, 1, 44), // v10 (57x57)
    ];

    private static readonly int[][] s_alignCenters =
    [
        [],
        [],
        [6, 18],
        [6, 22],
        [6, 26],
        [6, 30],
        [6, 34],
        [6, 22, 38],
        [6, 24, 42],
        [6, 26, 46],
        [6, 28, 50],
    ];

    public static bool[,] EncodeText(string text)
    {
        byte[] payload = Encoding.UTF8.GetBytes(text);

        int version = 0;
        for (int v = 1; v <= 10; v++)
        {
            var spec = s_eccM[v];
            int dataCapBytes = spec.G1Blocks * spec.G1Data + spec.G2Blocks * spec.G2Data;
            int headerBits = 4 + (v <= 9 ? 8 : 16); // Mode 0100 (4 bits) + char count (8 or 16 bits)
            if (headerBits + payload.Length * 8 <= dataCapBytes * 8)
            {
                version = v;
                break;
            }
        }
        if (version == 0)
            throw new ArgumentException("QR payload exceeds Version 10 capacity.");

        var vSpec = s_eccM[version];
        int totalDataBytes = vSpec.G1Blocks * vSpec.G1Data + vSpec.G2Blocks * vSpec.G2Data;

        // Build bit stream
        var bits = new List<bool>(totalDataBytes * 8);
        AppendBits(bits, 0b0100, 4); // Byte mode
        AppendBits(bits, payload.Length, version <= 9 ? 8 : 16);
        foreach (byte b in payload)
            AppendBits(bits, b, 8);

        // Terminator (up to 4 zero bits)
        int maxBits = totalDataBytes * 8;
        int term = Math.Min(4, maxBits - bits.Count);
        AppendBits(bits, 0, term);
        while (bits.Count % 8 != 0) bits.Add(false);

        byte[] dataCodewords = new byte[totalDataBytes];
        for (int i = 0; i < bits.Count / 8; i++)
        {
            int val = 0;
            for (int b = 0; b < 8; b++)
                val = (val << 1) | (bits[i * 8 + b] ? 1 : 0);
            dataCodewords[i] = (byte)val;
        }
        byte[] padBytes = [0xEC, 0x11];
        for (int i = bits.Count / 8, p = 0; i < totalDataBytes; i++, p ^= 1)
            dataCodewords[i] = padBytes[p];

        // Split into blocks, compute Reed-Solomon ECC, and interleave
        byte[] allCodewords = InterleaveWithEcc(dataCodewords, vSpec);

        int size = 17 + 4 * version;
        bool[,] baseModules = new bool[size, size];
        bool[,] isFunction = new bool[size, size];

        DrawFunctionPatterns(version, size, baseModules, isFunction);
        DrawCodewords(size, baseModules, isFunction, allCodewords);

        // Evaluate all 8 masks and pick lowest penalty
        bool[,]? bestGrid = null;
        int bestPenalty = int.MaxValue;

        for (int mask = 0; mask < 8; mask++)
        {
            bool[,] candidate = (bool[,])baseModules.Clone();
            bool[,] candFunc = (bool[,])isFunction.Clone();

            ApplyMask(size, candidate, candFunc, mask);
            DrawFormatBits(size, candidate, candFunc, mask);

            int penalty = ComputePenalty(size, candidate);
            if (penalty < bestPenalty)
            {
                bestPenalty = penalty;
                bestGrid = candidate;
            }
        }

        return bestGrid!;
    }

    public static BitmapSource RenderBitmap(string text, int pixelsPerModule = 8, int quietZoneModules = 4)
    {
        bool[,] qr = EncodeText(text);
        int n = qr.GetLength(0);
        int totalModules = n + quietZoneModules * 2;
        int imgSize = totalModules * pixelsPerModule;

        byte[] bgra = new byte[imgSize * imgSize * 4];
        // Fill crisp white background
        for (int i = 0; i < bgra.Length; i++) bgra[i] = 255;

        for (int my = 0; my < n; my++)
        {
            for (int mx = 0; mx < n; mx++)
            {
                if (!qr[mx, my]) continue;

                int startX = (mx + quietZoneModules) * pixelsPerModule;
                int startY = (my + quietZoneModules) * pixelsPerModule;

                for (int py = 0; py < pixelsPerModule; py++)
                {
                    int rowOffset = ((startY + py) * imgSize + startX) * 4;
                    for (int px = 0; px < pixelsPerModule; px++)
                    {
                        int idx = rowOffset + px * 4;
                        // Deep obsidian dark modules (#090D16) for ultra-clean scan contrast
                        bgra[idx + 0] = 0x16; // B
                        bgra[idx + 1] = 0x0D; // G
                        bgra[idx + 2] = 0x09; // R
                        bgra[idx + 3] = 0xFF; // A
                    }
                }
            }
        }

        var bmp = BitmapSource.Create(imgSize, imgSize, 96, 96, PixelFormats.Bgra32, null, bgra, imgSize * 4);
        bmp.Freeze();
        return bmp;
    }

    public static void SavePng(BitmapSource bitmap, string filePath)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var fs = File.Create(filePath);
        encoder.Save(fs);
    }

    private static void AppendBits(List<bool> list, int val, int bitCount)
    {
        for (int i = bitCount - 1; i >= 0; i--)
            list.Add(((val >> i) & 1) != 0);
    }

    private static byte[] InterleaveWithEcc(
        byte[] data,
        (int Total, int EccPerBlock, int G1Blocks, int G1Data, int G2Blocks, int G2Data) spec)
    {
        int totalBlocks = spec.G1Blocks + spec.G2Blocks;
        byte[][] dataBlocks = new byte[totalBlocks][];
        byte[][] eccBlocks = new byte[totalBlocks][];
        byte[] rsDivisor = ComputeReedSolomonDivisor(spec.EccPerBlock);

        int offset = 0;
        for (int b = 0; b < totalBlocks; b++)
        {
            int len = b < spec.G1Blocks ? spec.G1Data : spec.G2Data;
            dataBlocks[b] = new byte[len];
            Array.Copy(data, offset, dataBlocks[b], 0, len);
            offset += len;
            eccBlocks[b] = ComputeReedSolomonRemainder(dataBlocks[b], rsDivisor);
        }

        var result = new List<byte>(spec.Total);
        int maxDataLen = Math.Max(spec.G1Data, spec.G2Data);
        for (int i = 0; i < maxDataLen; i++)
        {
            for (int b = 0; b < totalBlocks; b++)
            {
                if (i < dataBlocks[b].Length)
                    result.Add(dataBlocks[b][i]);
            }
        }
        for (int i = 0; i < spec.EccPerBlock; i++)
        {
            for (int b = 0; b < totalBlocks; b++)
                result.Add(eccBlocks[b][i]);
        }

        return result.ToArray();
    }

    private static byte GfMultiply(byte x, byte y)
    {
        int z = 0;
        for (int i = 7; i >= 0; i--)
        {
            z = (z << 1) ^ ((z >> 7) * 0x11D);
            z ^= ((y >> i) & 1) * x;
        }
        return (byte)z;
    }

    private static byte[] ComputeReedSolomonDivisor(int degree)
    {
        byte[] result = new byte[degree];
        result[degree - 1] = 1;
        byte root = 1;
        for (int i = 0; i < degree; i++)
        {
            for (int j = 0; j < degree; j++)
            {
                result[j] = GfMultiply(result[j], root);
                if (j + 1 < degree)
                    result[j] ^= result[j + 1];
            }
            root = GfMultiply(root, 0x02);
        }
        return result;
    }

    private static byte[] ComputeReedSolomonRemainder(byte[] data, byte[] divisor)
    {
        byte[] result = new byte[divisor.Length];
        foreach (byte b in data)
        {
            byte factor = (byte)(b ^ result[0]);
            Array.Copy(result, 1, result, 0, result.Length - 1);
            result[^1] = 0;
            for (int i = 0; i < result.Length; i++)
                result[i] ^= GfMultiply(divisor[i], factor);
        }
        return result;
    }

    private static void SetFunctionModule(int size, bool[,] modules, bool[,] isFunc, int x, int y, bool dark)
    {
        if (x < 0 || y < 0 || x >= size || y >= size) return;
        modules[x, y] = dark;
        isFunc[x, y] = true;
    }

    private static void DrawFinderPattern(int size, bool[,] modules, bool[,] isFunc, int cx, int cy)
    {
        for (int dy = -4; dy <= 4; dy++)
        {
            for (int dx = -4; dx <= 4; dx++)
            {
                int dist = Math.Max(Math.Abs(dx), Math.Abs(dy));
                bool dark = dist != 2 && dist != 4;
                SetFunctionModule(size, modules, isFunc, cx + dx, cy + dy, dark);
            }
        }
    }

    private static void DrawAlignmentPattern(int size, bool[,] modules, bool[,] isFunc, int cx, int cy)
    {
        for (int dy = -2; dy <= 2; dy++)
        {
            for (int dx = -2; dx <= 2; dx++)
            {
                bool dark = Math.Max(Math.Abs(dx), Math.Abs(dy)) != 1;
                SetFunctionModule(size, modules, isFunc, cx + dx, cy + dy, dark);
            }
        }
    }

    private static void DrawFunctionPatterns(int version, int size, bool[,] modules, bool[,] isFunc)
    {
        // Timing patterns
        for (int i = 0; i < size; i++)
        {
            SetFunctionModule(size, modules, isFunc, 6, i, i % 2 == 0);
            SetFunctionModule(size, modules, isFunc, i, 6, i % 2 == 0);
        }

        // 3 Finder patterns
        DrawFinderPattern(size, modules, isFunc, 3, 3);
        DrawFinderPattern(size, modules, isFunc, size - 4, 3);
        DrawFinderPattern(size, modules, isFunc, 3, size - 4);

        // Alignment patterns
        int[] aligns = s_alignCenters[version];
        for (int i = 0; i < aligns.Length; i++)
        {
            for (int j = 0; j < aligns.Length; j++)
            {
                if ((i == 0 && j == 0) ||
                    (i == 0 && j == aligns.Length - 1) ||
                    (i == aligns.Length - 1 && j == 0))
                    continue;
                DrawAlignmentPattern(size, modules, isFunc, aligns[i], aligns[j]);
            }
        }

        // Reserve format info slots
        DrawFormatBits(size, modules, isFunc, 0);

        // Draw version info if version >= 7
        if (version >= 7)
        {
            int rem = version;
            for (int i = 0; i < 12; i++)
                rem = (rem << 1) ^ ((rem >> 11) * 0x1F25);
            int bits = (version << 12) | rem;
            for (int i = 0; i < 18; i++)
            {
                bool dark = ((bits >> i) & 1) != 0;
                int a = size - 11 + i % 3;
                int b = i / 3;
                SetFunctionModule(size, modules, isFunc, a, b, dark);
                SetFunctionModule(size, modules, isFunc, b, a, dark);
            }
        }
    }

    private static void DrawFormatBits(int size, bool[,] modules, bool[,] isFunc, int mask)
    {
        // ECC Level M format indicator bits = 00
        int data = (0b00 << 3) | mask;
        int rem = data;
        for (int i = 0; i < 10; i++)
            rem = (rem << 1) ^ ((rem >> 9) * 0x537);
        int bits = ((data << 10) | rem) ^ 0x5412;

        for (int i = 0; i <= 5; i++) SetFunctionModule(size, modules, isFunc, 8, i, ((bits >> i) & 1) != 0);
        SetFunctionModule(size, modules, isFunc, 8, 7, ((bits >> 6) & 1) != 0);
        SetFunctionModule(size, modules, isFunc, 8, 8, ((bits >> 7) & 1) != 0);
        SetFunctionModule(size, modules, isFunc, 7, 8, ((bits >> 8) & 1) != 0);
        for (int i = 9; i < 15; i++) SetFunctionModule(size, modules, isFunc, 14 - i, 8, ((bits >> i) & 1) != 0);

        for (int i = 0; i < 8; i++) SetFunctionModule(size, modules, isFunc, size - 1 - i, 8, ((bits >> i) & 1) != 0);
        for (int i = 8; i < 15; i++) SetFunctionModule(size, modules, isFunc, 8, size - 15 + i, ((bits >> i) & 1) != 0);
        SetFunctionModule(size, modules, isFunc, 8, size - 8, true); // Fixed dark module
    }

    private static void DrawCodewords(int size, bool[,] modules, bool[,] isFunc, byte[] codewords)
    {
        int bitIdx = 0;
        int totalBits = codewords.Length * 8;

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
                    if (!isFunc[x, y] && bitIdx < totalBits)
                    {
                        modules[x, y] = ((codewords[bitIdx >> 3] >> (7 - (bitIdx & 7))) & 1) != 0;
                        bitIdx++;
                    }
                }
            }
        }
    }

    private static void ApplyMask(int size, bool[,] modules, bool[,] isFunc, int mask)
    {
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                if (isFunc[x, y]) continue;
                bool invert = mask switch
                {
                    0 => (x + y) % 2 == 0,
                    1 => y % 2 == 0,
                    2 => x % 3 == 0,
                    3 => (x + y) % 3 == 0,
                    4 => (x / 3 + y / 2) % 2 == 0,
                    5 => x * y % 2 + x * y % 3 == 0,
                    6 => (x * y % 2 + x * y % 3) % 2 == 0,
                    7 => ((x + y) % 2 + x * y % 3) % 2 == 0,
                    _ => false
                };
                if (invert) modules[x, y] = !modules[x, y];
            }
        }
    }

    private static int ComputePenalty(int size, bool[,] modules)
    {
        int penalty = 0;

        // Adjacent runs in rows & columns
        for (int i = 0; i < size; i++)
        {
            int runRow = 1, runCol = 1;
            for (int j = 1; j < size; j++)
            {
                if (modules[j, i] == modules[j - 1, i])
                {
                    runRow++;
                    if (runRow == 5) penalty += 3;
                    else if (runRow > 5) penalty += 1;
                }
                else runRow = 1;

                if (modules[i, j] == modules[i, j - 1])
                {
                    runCol++;
                    if (runCol == 5) penalty += 3;
                    else if (runCol > 5) penalty += 1;
                }
                else runCol = 1;
            }
        }

        // 2x2 blocks
        for (int y = 0; y < size - 1; y++)
        {
            for (int x = 0; x < size - 1; x++)
            {
                bool c = modules[x, y];
                if (c == modules[x + 1, y] && c == modules[x, y + 1] && c == modules[x + 1, y + 1])
                    penalty += 3;
            }
        }

        // Dark balance
        int dark = 0;
        foreach (bool m in modules) if (m) dark++;
        int total = size * size;
        int k = Math.Abs(dark * 20 - total * 10) / total;
        penalty += k * 10;

        return penalty;
    }
}
