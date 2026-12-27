using System;
using System.Collections.Generic;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AirBridge.Services;

/// <summary>
/// Pure C# ISO/IEC 18004 QR Code encoder (Byte mode, Error Correction Level M, Versions 1-10).
/// Zero third-party dependencies.
/// </summary>
public static class QrCodeGenerator
{
    public sealed record VersionSpec(
        int Version,
        int TotalDataCodewords,
        int EcCodewordsPerBlock,
        int Group1Blocks,
        int Group1DataCodewords,
        int Group2Blocks,
        int Group2DataCodewords,
        int[] AlignmentCenters);

    // ISO/IEC 18004 Table 9 (Error Correction Level M) & Annex E alignment coordinates
    public static readonly VersionSpec[] VersionSpecs =
    {
        new(1,  16, 10, 1, 16, 0,  0, Array.Empty<int>()),
        new(2,  28, 16, 1, 28, 0,  0, new[] { 6, 18 }),
        new(3,  44, 26, 1, 44, 0,  0, new[] { 6, 22 }),
        new(4,  64, 18, 2, 32, 0,  0, new[] { 6, 26 }),
        new(5,  86, 24, 2, 43, 0,  0, new[] { 6, 30 }),
        new(6, 108, 16, 4, 27, 0,  0, new[] { 6, 34 }),
        new(7, 124, 18, 4, 31, 0,  0, new[] { 6, 22, 38 }),
        new(8, 154, 22, 2, 38, 2, 39, new[] { 6, 24, 42 }),
        new(9, 182, 22, 3, 36, 2, 37, new[] { 6, 26, 46 }),
        new(10,216, 26, 4, 43, 1, 44, new[] { 6, 28, 50 }),
    };

    private static readonly byte[] GfExp = new byte[512];
    private static readonly byte[] GfLog = new byte[256];

    static QrCodeGenerator()
    {
        int x = 1;
        for (int i = 0; i < 255; i++)
        {
            GfExp[i] = (byte)x;
            GfLog[x] = (byte)i;
            x <<= 1;
            if ((x & 0x100) != 0)
            {
                x ^= 0x11D; // Primitive polynomial x^8 + x^4 + x^3 + x^2 + 1
            }
        }
        for (int i = 255; i < 512; i++)
        {
            GfExp[i] = GfExp[i - 255];
        }
    }

    public static bool[,] Encode(string text)
    {
        byte[] payload = Encoding.UTF8.GetBytes(text);
        VersionSpec spec = SelectVersion(payload.Length);
        byte[] dataCodewords = BuildDataCodewords(payload, spec);
        byte[] finalCodewords = BuildInterleavedCodewords(dataCodewords, spec);

        int size = 21 + 4 * (spec.Version - 1);
        var isFunction = new bool[size, size];
        var baseMatrix = new bool[size, size];

        PlaceFunctionPatterns(baseMatrix, isFunction, spec);
        PlaceDataBits(baseMatrix, isFunction, finalCodewords);

        int bestMask = 0;
        int bestPenalty = int.MaxValue;
        bool[,]? bestMatrix = null;

        for (int mask = 0; mask < 8; mask++)
        {
            var candidate = (bool[,])baseMatrix.Clone();
            ApplyMask(candidate, isFunction, mask);
            PlaceFormatInfo(candidate, mask);
            if (spec.Version >= 7)
            {
                PlaceVersionInfo(candidate, spec.Version);
            }

            int penalty = ComputePenalty(candidate);
            if (penalty < bestPenalty)
            {
                bestPenalty = penalty;
                bestMask = mask;
                bestMatrix = candidate;
            }
        }

        _ = bestMask;
        return bestMatrix!;
    }

    public static BitmapSource CreateWpfBitmap(string text, int pixelsPerModule = 10, int quietZoneModules = 4)
    {
        bool[,] matrix = Encode(text);
        int modules = matrix.GetLength(0);
        int totalModules = modules + quietZoneModules * 2;
        int imgSize = totalModules * pixelsPerModule;

        int stride = imgSize * 4;
        byte[] pixels = new byte[stride * imgSize];

        // Fill crisp white background (BGRA)
        Array.Fill(pixels, (byte)255);

        for (int r = 0; r < modules; r++)
        {
            for (int c = 0; c < modules; c++)
            {
                if (!matrix[r, c]) continue;

                int startY = (r + quietZoneModules) * pixelsPerModule;
                int startX = (c + quietZoneModules) * pixelsPerModule;

                for (int dy = 0; dy < pixelsPerModule; dy++)
                {
                    int rowOffset = (startY + dy) * stride;
                    for (int dx = 0; dx < pixelsPerModule; dx++)
                    {
                        int idx = rowOffset + (startX + dx) * 4;
                        pixels[idx] = 24;     // B (#111418 deep dark ink for sleek scan contrast)
                        pixels[idx + 1] = 20; // G
                        pixels[idx + 2] = 17; // R
                        pixels[idx + 3] = 255;
                    }
                }
            }
        }

        var bitmap = BitmapSource.Create(
            imgSize, imgSize, 96, 96,
            PixelFormats.Bgra32, null, pixels, stride);
        bitmap.Freeze();
        return bitmap;
    }

    public static string CreateSvg(string text, int quietZoneModules = 4)
    {
        bool[,] matrix = Encode(text);
        int modules = matrix.GetLength(0);
        int total = modules + quietZoneModules * 2;

        var sb = new StringBuilder(modules * modules * 8);
        sb.Append($"<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 {total} {total}\" shape-rendering=\"crispEdges\">");
        sb.Append($"<rect width=\"{total}\" height=\"{total}\" fill=\"#FFFFFF\"/>");
        sb.Append("<path fill=\"#111418\" d=\"");
        for (int r = 0; r < modules; r++)
        {
            for (int c = 0; c < modules; c++)
            {
                if (matrix[r, c])
                {
                    sb.Append($"M{c + quietZoneModules},{r + quietZoneModules}h1v1h-1z");
                }
            }
        }
        sb.Append("\"/></svg>");
        return sb.ToString();
    }

    private static VersionSpec SelectVersion(int byteLength)
    {
        foreach (VersionSpec spec in VersionSpecs)
        {
            int countBits = spec.Version <= 9 ? 8 : 16;
            int requiredBits = 4 + countBits + byteLength * 8;
            if (requiredBits <= spec.TotalDataCodewords * 8)
            {
                return spec;
            }
        }
        throw new ArgumentException($"QR payload too long ({byteLength} bytes); maximum supported is 213 bytes.");
    }

    private static byte[] BuildDataCodewords(byte[] payload, VersionSpec spec)
    {
        var bits = new List<bool>(spec.TotalDataCodewords * 8);

        // Mode indicator: Byte mode = 0100
        AppendBits(bits, 0b0100, 4);

        // Character count indicator
        int countBits = spec.Version <= 9 ? 8 : 16;
        AppendBits(bits, payload.Length, countBits);

        // Payload bytes
        foreach (byte b in payload)
        {
            AppendBits(bits, b, 8);
        }

        int capacityBits = spec.TotalDataCodewords * 8;
        int terminator = Math.Min(4, capacityBits - bits.Count);
        AppendBits(bits, 0, terminator);

        // Pad to byte boundary
        while (bits.Count % 8 != 0)
        {
            bits.Add(false);
        }

        var codewords = new byte[spec.TotalDataCodewords];
        int byteIndex = 0;
        for (int i = 0; i < bits.Count; i += 8)
        {
            byte val = 0;
            for (int b = 0; b < 8; b++)
            {
                val = (byte)((val << 1) | (bits[i + b] ? 1 : 0));
            }
            codewords[byteIndex++] = val;
        }

        // Pad codewords alternating 0xEC and 0x11
        byte[] padBytes = { 0xEC, 0x11 };
        int padIdx = 0;
        while (byteIndex < codewords.Length)
        {
            codewords[byteIndex++] = padBytes[padIdx & 1];
            padIdx++;
        }

        return codewords;
    }

    private static byte[] BuildInterleavedCodewords(byte[] dataCodewords, VersionSpec spec)
    {
        var dataBlocks = new List<byte[]>();
        var ecBlocks = new List<byte[]>();
        byte[] generator = BuildRsGenerator(spec.EcCodewordsPerBlock);

        int offset = 0;
        for (int i = 0; i < spec.Group1Blocks; i++)
        {
            byte[] block = new byte[spec.Group1DataCodewords];
            Array.Copy(dataCodewords, offset, block, 0, block.Length);
            offset += block.Length;
            dataBlocks.Add(block);
            ecBlocks.Add(ComputeRsRemainder(block, generator));
        }

        for (int i = 0; i < spec.Group2Blocks; i++)
        {
            byte[] block = new byte[spec.Group2DataCodewords];
            Array.Copy(dataCodewords, offset, block, 0, block.Length);
            offset += block.Length;
            dataBlocks.Add(block);
            ecBlocks.Add(ComputeRsRemainder(block, generator));
        }

        int totalBlocks = dataBlocks.Count;
        int maxDataLen = Math.Max(spec.Group1DataCodewords, spec.Group2DataCodewords);
        var output = new List<byte>(spec.TotalDataCodewords + totalBlocks * spec.EcCodewordsPerBlock);

        for (int col = 0; col < maxDataLen; col++)
        {
            for (int b = 0; b < totalBlocks; b++)
            {
                if (col < dataBlocks[b].Length)
                {
                    output.Add(dataBlocks[b][col]);
                }
            }
        }

        for (int col = 0; col < spec.EcCodewordsPerBlock; col++)
        {
            for (int b = 0; b < totalBlocks; b++)
            {
                output.Add(ecBlocks[b][col]);
            }
        }

        return output.ToArray();
    }

    internal static byte GfMul(byte a, byte b)
    {
        if (a == 0 || b == 0) return 0;
        return GfExp[GfLog[a] + GfLog[b]];
    }

    private static byte[] BuildRsGenerator(int degree)
    {
        // Coefficients from highest power (index 0 = 1) to lowest (index degree)
        byte[] poly = { 1 };
        for (int i = 0; i < degree; i++)
        {
            byte root = GfExp[i];
            byte[] next = new byte[poly.Length + 1];
            for (int j = 0; j < poly.Length; j++)
            {
                next[j] ^= poly[j];
                next[j + 1] ^= GfMul(poly[j], root);
            }
            poly = next;
        }
        return poly;
    }

    private static byte[] ComputeRsRemainder(byte[] data, byte[] generator)
    {
        int ecLen = generator.Length - 1;
        byte[] rem = new byte[ecLen];

        foreach (byte d in data)
        {
            byte factor = (byte)(d ^ rem[0]);
            Array.Copy(rem, 1, rem, 0, ecLen - 1);
            rem[ecLen - 1] = 0;

            if (factor != 0)
            {
                for (int j = 0; j < ecLen; j++)
                {
                    rem[j] ^= GfMul(generator[j + 1], factor);
                }
            }
        }

        return rem;
    }

    private static void PlaceFunctionPatterns(bool[,] matrix, bool[,] isFunction, VersionSpec spec)
    {
        int size = matrix.GetLength(0);

        // 3 Finder patterns + separators
        PlaceFinder(matrix, isFunction, 0, 0);
        PlaceFinder(matrix, isFunction, 0, size - 7);
        PlaceFinder(matrix, isFunction, size - 7, 0);

        // Timing patterns
        for (int i = 8; i < size - 8; i++)
        {
            bool dark = (i % 2) == 0;
            SetFunctionModule(matrix, isFunction, 6, i, dark);
            SetFunctionModule(matrix, isFunction, i, 6, dark);
        }

        // Alignment patterns
        int[] centers = spec.AlignmentCenters;
        foreach (int r in centers)
        {
            foreach (int c in centers)
            {
                if ((r <= 8 && c <= 8) ||
                    (r <= 8 && c >= size - 9) ||
                    (r >= size - 9 && c <= 8))
                {
                    continue;
                }
                PlaceAlignment(matrix, isFunction, r, c);
            }
        }

        // Reserve format information areas + fixed dark module
        for (int i = 0; i < 9; i++)
        {
            if (i != 6)
            {
                SetFunctionModule(matrix, isFunction, 8, i, false);
                SetFunctionModule(matrix, isFunction, i, 8, false);
            }
        }
        for (int i = size - 8; i < size; i++)
        {
            SetFunctionModule(matrix, isFunction, 8, i, false);
            SetFunctionModule(matrix, isFunction, i, 8, false);
        }
        // Always-dark module at (4*version + 9, 8) == (size - 8, 8)
        SetFunctionModule(matrix, isFunction, size - 8, 8, true);

        // Reserve version info areas for V7+
        if (spec.Version >= 7)
        {
            for (int i = 0; i < 6; i++)
            {
                for (int j = 0; j < 3; j++)
                {
                    SetFunctionModule(matrix, isFunction, size - 11 + j, i, false);
                    SetFunctionModule(matrix, isFunction, i, size - 11 + j, false);
                }
            }
        }
    }

    private static void PlaceFinder(bool[,] matrix, bool[,] isFunction, int topRow, int leftCol)
    {
        int size = matrix.GetLength(0);
        for (int dr = -1; dr <= 7; dr++)
        {
            for (int dc = -1; dc <= 7; dc++)
            {
                int r = topRow + dr;
                int c = leftCol + dc;
                if (r < 0 || r >= size || c < 0 || c >= size) continue;

                int dist = Math.Max(Math.Abs(dr - 3), Math.Abs(dc - 3));
                bool dark = dist != 2 && dist != 4;
                SetFunctionModule(matrix, isFunction, r, c, dark);
            }
        }
    }

    private static void PlaceAlignment(bool[,] matrix, bool[,] isFunction, int centerRow, int centerCol)
    {
        for (int dr = -2; dr <= 2; dr++)
        {
            for (int dc = -2; dc <= 2; dc++)
            {
                int dist = Math.Max(Math.Abs(dr), Math.Abs(dc));
                bool dark = dist != 1;
                SetFunctionModule(matrix, isFunction, centerRow + dr, centerCol + dc, dark);
            }
        }
    }

    private static void SetFunctionModule(bool[,] matrix, bool[,] isFunction, int r, int c, bool dark)
    {
        matrix[r, c] = dark;
        isFunction[r, c] = true;
    }

    private static void PlaceDataBits(bool[,] matrix, bool[,] isFunction, byte[] codewords)
    {
        int size = matrix.GetLength(0);
        int bitIndex = 0;
        int totalBits = codewords.Length * 8;
        bool goingUp = true;

        for (int rightCol = size - 1; rightCol >= 1; rightCol -= 2)
        {
            if (rightCol == 6) rightCol = 5; // Skip vertical timing column

            for (int step = 0; step < size; step++)
            {
                int r = goingUp ? (size - 1 - step) : step;
                for (int dx = 0; dx < 2; dx++)
                {
                    int c = rightCol - dx;
                    if (isFunction[r, c]) continue;

                    bool bit = false;
                    if (bitIndex < totalBits)
                    {
                        bit = ((codewords[bitIndex >> 3] >> (7 - (bitIndex & 7))) & 1) != 0;
                        bitIndex++;
                    }
                    matrix[r, c] = bit;
                }
            }

            goingUp = !goingUp;
        }
    }

    private static void ApplyMask(bool[,] matrix, bool[,] isFunction, int mask)
    {
        int size = matrix.GetLength(0);
        for (int r = 0; r < size; r++)
        {
            for (int c = 0; c < size; c++)
            {
                if (isFunction[r, c]) continue;
                if (ShouldInvert(mask, r, c))
                {
                    matrix[r, c] = !matrix[r, c];
                }
            }
        }
    }

    internal static bool ShouldInvert(int mask, int r, int c) => mask switch
    {
        0 => (r + c) % 2 == 0,
        1 => r % 2 == 0,
        2 => c % 3 == 0,
        3 => (r + c) % 3 == 0,
        4 => ((r / 2) + (c / 3)) % 2 == 0,
        5 => ((r * c) % 2) + ((r * c) % 3) == 0,
        6 => (((r * c) % 2) + ((r * c) % 3)) % 2 == 0,
        7 => (((r + c) % 2) + ((r * c) % 3)) % 2 == 0,
        _ => false
    };

    private static void PlaceFormatInfo(bool[,] matrix, int mask)
    {
        int size = matrix.GetLength(0);
        // EC Level M indicator = 00
        int data5 = (0b00 << 3) | (mask & 0b111);
        int rem = data5 << 10;
        for (int i = 4; i >= 0; i--)
        {
            if ((rem & (1 << (i + 10))) != 0)
            {
                rem ^= 0x537 << i;
            }
        }
        int bits = ((data5 << 10) | rem) ^ 0x5412;

        bool Bit(int k) => ((bits >> k) & 1) != 0;

        // Copy 1 (top-left): bit 14 -> (8,0) ... bit 9 -> (8,5), bit 8 -> (8,7), bit 7 -> (8,8), bit 6 -> (7,8), bit 5..0 -> (5..0,8)
        matrix[8, 0] = Bit(14);
        matrix[8, 1] = Bit(13);
        matrix[8, 2] = Bit(12);
        matrix[8, 3] = Bit(11);
        matrix[8, 4] = Bit(10);
        matrix[8, 5] = Bit(9);
        matrix[8, 7] = Bit(8);
        matrix[8, 8] = Bit(7);
        matrix[7, 8] = Bit(6);
        matrix[5, 8] = Bit(5);
        matrix[4, 8] = Bit(4);
        matrix[3, 8] = Bit(3);
        matrix[2, 8] = Bit(2);
        matrix[1, 8] = Bit(1);
        matrix[0, 8] = Bit(0);

        // Copy 2 (bottom-left vertical & top-right horizontal)
        matrix[size - 1, 8] = Bit(14);
        matrix[size - 2, 8] = Bit(13);
        matrix[size - 3, 8] = Bit(12);
        matrix[size - 4, 8] = Bit(11);
        matrix[size - 5, 8] = Bit(10);
        matrix[size - 6, 8] = Bit(9);
        matrix[size - 7, 8] = Bit(8);

        matrix[8, size - 8] = Bit(7);
        matrix[8, size - 7] = Bit(6);
        matrix[8, size - 6] = Bit(5);
        matrix[8, size - 5] = Bit(4);
        matrix[8, size - 4] = Bit(3);
        matrix[8, size - 3] = Bit(2);
        matrix[8, size - 2] = Bit(1);
        matrix[8, size - 1] = Bit(0);
    }

    private static void PlaceVersionInfo(bool[,] matrix, int version)
    {
        int size = matrix.GetLength(0);
        int rem = version << 12;
        for (int i = 5; i >= 0; i--)
        {
            if ((rem & (1 << (i + 12))) != 0)
            {
                rem ^= 0x1F25 << i;
            }
        }
        int bits = (version << 12) | rem;

        for (int i = 0; i < 18; i++)
        {
            bool dark = ((bits >> i) & 1) != 0;
            int row = size - 11 + (i % 3);
            int col = i / 3;
            matrix[row, col] = dark; // Bottom-left
            matrix[col, row] = dark; // Top-right
        }
    }

    private static int ComputePenalty(bool[,] matrix)
    {
        int size = matrix.GetLength(0);
        int penalty = 0;

        // N1: 5+ consecutive same-color modules in rows/cols
        for (int r = 0; r < size; r++)
        {
            int runRow = 1;
            int runCol = 1;
            for (int c = 1; c < size; c++)
            {
                if (matrix[r, c] == matrix[r, c - 1])
                {
                    runRow++;
                }
                else
                {
                    if (runRow >= 5) penalty += 3 + (runRow - 5);
                    runRow = 1;
                }

                if (matrix[c, r] == matrix[c - 1, r])
                {
                    runCol++;
                }
                else
                {
                    if (runCol >= 5) penalty += 3 + (runCol - 5);
                    runCol = 1;
                }
            }
            if (runRow >= 5) penalty += 3 + (runRow - 5);
            if (runCol >= 5) penalty += 3 + (runCol - 5);
        }

        // N2: 2x2 same-color blocks
        for (int r = 0; r < size - 1; r++)
        {
            for (int c = 0; c < size - 1; c++)
            {
                bool v = matrix[r, c];
                if (matrix[r, c + 1] == v && matrix[r + 1, c] == v && matrix[r + 1, c + 1] == v)
                {
                    penalty += 3;
                }
            }
        }

        // N3: Finder-like 1:1:3:1:1 patterns preceded or followed by 4 light modules
        for (int r = 0; r < size; r++)
        {
            for (int c = 0; c <= size - 11; c++)
            {
                if (MatchesFinderLikeRow(matrix, r, c)) penalty += 40;
                if (MatchesFinderLikeCol(matrix, c, r)) penalty += 40;
            }
        }

        // N4: Dark module balance
        int darkCount = 0;
        for (int r = 0; r < size; r++)
        {
            for (int c = 0; c < size; c++)
            {
                if (matrix[r, c]) darkCount++;
            }
        }
        int total = size * size;
        int k = Math.Abs(darkCount * 20 - total * 10) / total;
        penalty += k * 10;

        return penalty;
    }

    private static bool MatchesFinderLikeRow(bool[,] m, int r, int c)
    {
        bool a = m[r, c] && !m[r, c + 1] && m[r, c + 2] && m[r, c + 3] && m[r, c + 4] && !m[r, c + 5] && m[r, c + 6]
                 && !m[r, c + 7] && !m[r, c + 8] && !m[r, c + 9] && !m[r, c + 10];
        bool b = !m[r, c] && !m[r, c + 1] && !m[r, c + 2] && !m[r, c + 3]
                 && m[r, c + 4] && !m[r, c + 5] && m[r, c + 6] && m[r, c + 7] && m[r, c + 8] && !m[r, c + 9] && m[r, c + 10];
        return a || b;
    }

    private static bool MatchesFinderLikeCol(bool[,] m, int r, int c)
    {
        bool a = m[r, c] && !m[r + 1, c] && m[r + 2, c] && m[r + 3, c] && m[r + 4, c] && !m[r + 5, c] && m[r + 6, c]
                 && !m[r + 7, c] && !m[r + 8, c] && !m[r + 9, c] && !m[r + 10, c];
        bool b = !m[r, c] && !m[r + 1, c] && !m[r + 2, c] && !m[r + 3, c]
                 && m[r + 4, c] && !m[r + 5, c] && m[r + 6, c] && m[r + 7, c] && m[r + 8, c] && !m[r + 9, c] && m[r + 10, c];
        return a || b;
    }

    private static void AppendBits(List<bool> bits, int value, int bitCount)
    {
        for (int i = bitCount - 1; i >= 0; i--)
        {
            bits.Add(((value >> i) & 1) != 0);
        }
    }
}
