using System.Runtime.CompilerServices;

namespace OneFont.Unicode;

/// <summary>
/// Phrase boundaries for Japanese text (the units CSS Text Level 4 <c>word-break: auto-phrase</c> keeps together: a content word with the
/// particles and auxiliaries attached to it).
/// <para>
/// The candidates are the UAX #29 word boundaries. At a candidate whose neighbours are Japanese characters (and not white space) a small linear
/// model decides whether it stays: it sums integer weights of hashed features of the six characters around the position and keeps the boundary
/// when the sum is above zero. Every other candidate stays, so text outside Japanese runs segments as UAX #29 says. The work is a constant
/// number of table reads per candidate; nothing is allocated. <c>tools/phrases/train.py</c> trains the weights and is the written
/// specification of the features and the hash.
/// </para>
/// </summary>
internal static class PhraseBreaker
{
    // Character classes; the same numbers as tools/phrases/train.py.
    private const int Other = 0, Hira = 1, Kata = 2, Han = 3, Latin = 4, Digit = 5, Open = 6, Close = 7, Stop = 8, Space = 9, Edge = 10, MiddleDot = 11, Sym = 12;

    private const uint FnvPrime = 16777619;
    private const uint FnvBasis = 2166136261;

    /// <summary>Marks the phrase starts of <paramref name="text"/> in <paramref name="starts"/> (<c>text.Length + 1</c> entries, all written).</summary>
    internal static void Fill(ReadOnlySpan<char> text, Span<byte> starts)
    {
        int n = text.Length;
        starts[..(n + 1)].Clear();
        starts[n] = 1;
        if (n == 0)
        {
            return;
        }

        sbyte[] weights = PhraseModel.Weights;
        Span<int> window = stackalloc int[6];
        starts[0] = 1;
        int i = WordBreaker.Next(text, 0);
        while (i < n)
        {
            // A UAX #29 word boundary: it stays unless the model says the two sides belong to one phrase.
            starts[i] = Decide(text, i, weights, window) ? (byte)1 : (byte)0;
            i = WordBreaker.Next(text, i);
        }
    }

    /// <summary>
    /// Removes the allowed (not mandatory) line break opportunities that fall inside a Japanese run and are not phrase starts. Opportunities
    /// elsewhere are left as they are.
    /// </summary>
    internal static void RestrictLineBreaks(ReadOnlySpan<char> text, Span<byte> opportunities)
    {
        sbyte[] weights = PhraseModel.Weights;
        Span<int> window = stackalloc int[6];
        for (int i = 1; i < text.Length; i++)
        {
            if (opportunities[i] == 1 && !Decide(text, i, weights, window, katakanaIsOneWord: true))
            {
                opportunities[i] = 0;
            }
        }
    }

    private static bool Decide(ReadOnlySpan<char> text, int at, sbyte[] weights, Span<int> w, bool katakanaIsOneWord = false)
    {
        // The window: three code points before the position, the one at it and two after; 0 where the text ends.
        int p = at;
        for (int k = 2; k >= 0; k--)
        {
            w[k] = ReadBackward(text, ref p);
        }

        p = at;
        for (int k = 3; k < 6; k++)
        {
            if (p < text.Length)
            {
                w[k] = UnicodeProps.ReadForward(text, p, out int len);
                p += len;
            }
            else
            {
                w[k] = 0;
            }
        }

        int a = w[2];
        int b = w[3];
        int ca = Classify(a);
        int cb = Classify(b);
        if (katakanaIsOneWord && ca == Kata && cb == Kata)
        {
            // UAX #14 allows a break between katakana letters; UAX #29 WB13 keeps them in one word, so there is no phrase start.
            return false;
        }

        if (ca is Space or Edge || cb is Space or Edge || (ca == Kata && cb == Kata) || !(JapaneseContext(a, ca) || JapaneseContext(b, cb)))
        {
            return true;
        }

        Span<int> c = stackalloc int[6];
        for (int k = 0; k < 6; k++)
        {
            c[k] = Classify(w[k]);
        }

        int sum = 0;
        for (int k = 0; k < 6; k++)
        {
            sum += weights[Bucket(Mix(Seed(k), w[k]))];
        }

        for (int k = 0; k < 5; k++)
        {
            sum += weights[Bucket(Mix(Mix(Seed(6 + k), w[k]), w[k + 1]))];
        }

        for (int k = 0; k < 4; k++)
        {
            sum += weights[Bucket(Mix(Mix(Mix(Seed(11 + k), w[k]), w[k + 1]), w[k + 2]))];
        }

        sum += weights[Bucket(Mix(Mix(Mix(Mix(Seed(15), w[1]), w[2]), w[3]), w[4]))];
        for (int k = 0; k < 3; k++)
        {
            sum += weights[Bucket(Mix(Mix(Seed(16 + k), c[1 + k]), c[2 + k]))];
        }

        sum += weights[Bucket(Mix(Mix(Mix(Mix(Seed(19), c[1]), c[2]), c[3]), c[4]))];
        sum += weights[Bucket(Mix(Mix(Mix(Mix(Mix(Mix(Seed(20), c[0]), c[1]), c[2]), c[3]), c[4]), c[5]))];
        sum += weights[Bucket(Mix(Mix(Seed(21), c[2]), w[3]))];
        sum += weights[Bucket(Mix(Mix(Seed(22), w[2]), c[3]))];
        sum += weights[Bucket(Seed(23))];
        return sum > 0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint Seed(int type) => unchecked((FnvBasis ^ (uint)type) * FnvPrime);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint Mix(uint h, int v) => unchecked((h ^ (uint)v) * FnvPrime);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Bucket(uint h) => (int)((h ^ (h >> 15)) & ((1u << PhraseData.HashBits) - 1));

    /// <summary>Reads the code point that ends at <paramref name="index"/> and moves the index before it; 0 at the start of the text.</summary>
    private static int ReadBackward(ReadOnlySpan<char> text, ref int index)
    {
        if (index <= 0)
        {
            return 0;
        }

        char c = text[index - 1];
        if (char.IsLowSurrogate(c) && index >= 2 && char.IsHighSurrogate(text[index - 2]))
        {
            index -= 2;
            return char.ConvertToUtf32(text[index], c);
        }

        index--;
        return c;
    }

    private static bool JapaneseContext(int cp, int cls) => cls is Hira or Kata or Han || (cls is Open or Close or Stop or MiddleDot or Sym && cp >= 0x3000);

    /// <summary>Character class of a code point; 0 (no character) is <see cref="Edge"/>.</summary>
    internal static int Classify(int cp)
    {
        if (cp == 0)
        {
            return Edge;
        }

        if (cp <= 0x20 || (cp >= 0x7F && cp <= 0xA0) || (cp >= 0x2000 && cp <= 0x200A) || cp is 0xAD or 0x1680 or (>= 0x200B and <= 0x200D) or 0x2028 or 0x2029 or 0x202F or 0x205F or 0x2060 or 0x3000 or 0xFEFF)
        {
            return Space;
        }

        switch (cp)
        {
            case 0x28 or 0x5B or 0x7B or 0x3008 or 0x300A or 0x300C or 0x300E or 0x3010 or 0x3014 or 0x3016 or 0x3018 or 0x301A or 0x301D
                or 0xFF08 or 0xFF3B or 0xFF5B or 0xFF5F or 0xFF62 or 0x2018 or 0x201C or 0xAB or 0x2039:
                return Open;
            case 0x29 or 0x5D or 0x7D or 0x3009 or 0x300B or 0x300D or 0x300F or 0x3011 or 0x3015 or 0x3017 or 0x3019 or 0x301B or 0x301E or 0x301F
                or 0xFF09 or 0xFF3D or 0xFF5D or 0xFF60 or 0xFF63 or 0x2019 or 0x201D or 0xBB or 0x203A:
                return Close;
            case 0x3001 or 0x3002 or 0xFF0C or 0xFF0E or 0xFF61 or 0xFF64:
                return Stop;
            case 0x30FB or 0xFF65 or 0xB7:
                return MiddleDot;
        }

        if ((cp >= 0x3041 && cp <= 0x309F) || (cp >= 0x1B001 && cp <= 0x1B16F) || cp == 0x1F200)
        {
            return Hira;
        }

        if ((cp >= 0x30A1 && cp <= 0x30FA) || (cp >= 0x30FC && cp <= 0x30FF) || (cp >= 0x31F0 && cp <= 0x31FF) || (cp >= 0xFF66 && cp <= 0xFF9F) || (cp >= 0x32D0 && cp <= 0x32FE))
        {
            return Kata;
        }

        if ((cp >= 0x2E80 && cp <= 0x2FDF) || (cp >= 0x3005 && cp <= 0x3007) || (cp >= 0x3021 && cp <= 0x3029) || (cp >= 0x3038 && cp <= 0x303B)
            || (cp >= 0x3400 && cp <= 0x4DBF) || (cp >= 0x4E00 && cp <= 0x9FFF) || (cp >= 0xF900 && cp <= 0xFAFF) || (cp >= 0x20000 && cp <= 0x323AF))
        {
            return Han;
        }

        if ((cp >= 0x30 && cp <= 0x39) || (cp >= 0xFF10 && cp <= 0xFF19))
        {
            return Digit;
        }

        if ((cp >= 0x41 && cp <= 0x5A) || (cp >= 0x61 && cp <= 0x7A) || (cp >= 0xC0 && cp <= 0x24F && cp != 0xD7 && cp != 0xF7) || (cp >= 0x1E00 && cp <= 0x1EFF)
            || (cp >= 0xFF21 && cp <= 0xFF3A) || (cp >= 0xFF41 && cp <= 0xFF5A))
        {
            return Latin;
        }

        if ((cp >= 0x21 && cp <= 0x7E) || (cp >= 0xA1 && cp <= 0xBF) || (cp >= 0x2010 && cp <= 0x2BFF) || (cp >= 0x3000 && cp <= 0x303F) || cp == 0x30A0
            || (cp >= 0xFF00 && cp <= 0xFFEF))
        {
            return Sym;
        }

        return Other;
    }
}

/// <summary>The trained weights, expanded from <see cref="PhraseData"/> on first use.</summary>
internal static class PhraseModel
{
    internal static readonly sbyte[] Weights = Decode();

    private static sbyte[] Decode()
    {
        var weights = new sbyte[1 << PhraseData.HashBits];
        ReadOnlySpan<byte> data = PhraseData.Packed;
        int pos = 0;
        int index = 0;
        while (pos < data.Length)
        {
            int delta = 0;
            int shift = 0;
            while (true)
            {
                byte b = data[pos++];
                delta |= (b & 0x7F) << shift;
                shift += 7;
                if (b < 0x80)
                {
                    break;
                }
            }

            index += delta;
            weights[index] = unchecked((sbyte)data[pos++]);
        }

        return weights;
    }
}
