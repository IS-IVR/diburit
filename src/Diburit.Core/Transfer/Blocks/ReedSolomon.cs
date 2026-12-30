namespace Diburit.Core.Transfer.Blocks;

/// <summary>
/// Systematic Reed-Solomon over GF(256): field polynomial 0x11D, generator element 2, first
/// consecutive root 2^0. Byte 0 of a codeword is its highest-degree coefficient, so a shortened
/// codeword is simply a shorter array. Corrects up to parity/2 wrong bytes.
/// </summary>
internal static class ReedSolomon
{
    private static readonly byte[] Exp = new byte[510];
    private static readonly int[] Log = new int[256];

    static ReedSolomon()
    {
        var value = 1;
        for (var power = 0; power < 255; power++)
        {
            Exp[power] = Exp[power + 255] = (byte)value;
            Log[value] = power;
            value <<= 1;
            if (value > 0xFF)
                value ^= 0x11D;
        }
    }

    /// <summary>Returns <paramref name="data"/> followed by <paramref name="parity"/> check bytes.</summary>
    public static byte[] Encode(ReadOnlySpan<byte> data, int parity)
    {
        if (parity < 2 || data.Length + parity > 255)
            throw new ArgumentOutOfRangeException(nameof(parity));

        var generator = new byte[] { 1 }; // highest degree first
        for (var root = 0; root < parity; root++)
        {
            var next = new byte[generator.Length + 1];
            for (var index = 0; index < generator.Length; index++)
            {
                next[index] ^= generator[index];
                next[index + 1] ^= Multiply(generator[index], Power(root));
            }

            generator = next;
        }

        var remainder = new byte[data.Length + parity];
        data.CopyTo(remainder);
        for (var index = 0; index < data.Length; index++)
        {
            var factor = remainder[index];
            for (var term = 1; term <= parity; term++)
                remainder[index + term] ^= Multiply(generator[term], factor);
        }

        data.CopyTo(remainder);
        return remainder;
    }

    /// <summary>Corrects the codeword in place. False when it has more errors than can be fixed.</summary>
    public static bool TryCorrect(Span<byte> codeword, int parity, out int correctedBytes)
    {
        correctedBytes = 0;
        var syndromes = new byte[parity];
        if (!ComputeSyndromes(codeword, syndromes))
            return true;

        // Berlekamp-Massey. From here on polynomials are stored lowest degree first.
        var locator = new byte[parity + 1];
        var previous = new byte[parity + 1];
        locator[0] = previous[0] = 1;
        int length = 0, shift = 1;
        byte previousDiscrepancy = 1;

        for (var step = 0; step < parity; step++)
        {
            var discrepancy = syndromes[step];
            for (var index = 1; index <= length; index++)
                discrepancy ^= Multiply(locator[index], syndromes[step - index]);

            if (discrepancy == 0)
            {
                shift++;
                continue;
            }

            var scale = Divide(discrepancy, previousDiscrepancy);
            var snapshot = (byte[])locator.Clone();
            for (var index = 0; index + shift <= parity; index++)
                locator[index + shift] ^= Multiply(scale, previous[index]);

            if (2 * length <= step)
            {
                length = step + 1 - length;
                previous = snapshot;
                previousDiscrepancy = discrepancy;
                shift = 1;
            }
            else
            {
                shift++;
            }
        }

        if (length > parity / 2)
            return false;

        // Chien search
        var positions = new List<int>(length);
        for (var position = 0; position < codeword.Length; position++)
        {
            if (Evaluate(locator, Power(-(codeword.Length - 1 - position))) == 0)
                positions.Add(position);
        }

        if (positions.Count != length)
            return false;

        // Forney: error value = X * omega(1/X) / locator'(1/X)
        var evaluator = new byte[parity];
        for (var degree = 0; degree < parity; degree++)
        {
            for (var index = 0; index <= Math.Min(degree, length); index++)
                evaluator[degree] ^= Multiply(locator[index], syndromes[degree - index]);
        }

        foreach (var position in positions)
        {
            var degree = codeword.Length - 1 - position;
            var inverse = Power(-degree);
            byte derivative = 0;
            for (var index = 1; index <= length; index += 2)
                derivative ^= Multiply(locator[index], Power(-degree * (index - 1)));

            if (derivative == 0)
                return false;

            codeword[position] ^= Multiply(Power(degree), Divide(Evaluate(evaluator, inverse), derivative));
        }

        correctedBytes = positions.Count;
        return !ComputeSyndromes(codeword, syndromes);
    }

    /// <summary>True when any syndrome is non-zero, i.e. the codeword is damaged.</summary>
    private static bool ComputeSyndromes(ReadOnlySpan<byte> codeword, byte[] syndromes)
    {
        var damaged = false;
        for (var root = 0; root < syndromes.Length; root++)
        {
            byte value = 0;
            foreach (var coefficient in codeword)
                value = (byte)(Multiply(value, Power(root)) ^ coefficient);

            syndromes[root] = value;
            damaged |= value != 0;
        }

        return damaged;
    }

    private static byte Evaluate(byte[] lowestFirst, byte x)
    {
        byte value = 0;
        for (var index = lowestFirst.Length - 1; index >= 0; index--)
            value = (byte)(Multiply(value, x) ^ lowestFirst[index]);

        return value;
    }

    private static byte Power(int exponent) => Exp[((exponent % 255) + 255) % 255];

    private static byte Multiply(byte a, byte b) => a == 0 || b == 0 ? (byte)0 : Exp[Log[a] + Log[b]];

    private static byte Divide(byte a, byte b) => a == 0 ? (byte)0 : Exp[Log[a] + 255 - Log[b]];
}
