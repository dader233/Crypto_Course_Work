namespace Messenger.Crypto;

internal static class MagentaFunctions
{
    private const int StateSize = 16;
    private const int HalfSize = 8;
    private static readonly byte[] FTable = CreateFTable();

    internal static ReadOnlySpan<byte> F => FTable;

    internal static byte A(byte x, byte y) => FTable[x ^ FTable[y]];

    internal static void PE(byte x, byte y, Span<byte> output)
    {
        output[0] = A(x, y);
        output[1] = A(y, x);
    }

    internal static void Permute(ReadOnlySpan<byte> input, Span<byte> output)
    {
        for (int index = 0; index < HalfSize; index++)
        {
            output[2 * index] = A(input[index], input[index + HalfSize]);
            output[2 * index + 1] = A(input[index + HalfSize], input[index]);
        }
    }

    internal static void ApplyT(ReadOnlySpan<byte> input, Span<byte> output)
    {
        Span<byte> current = stackalloc byte[StateSize];
        Span<byte> next = stackalloc byte[StateSize];
        input.CopyTo(current);

        for (int pass = 0; pass < 4; pass++)
        {
            Permute(current, next);
            next.CopyTo(current);
        }

        current.CopyTo(output);
    }

    internal static void Shuffle(ReadOnlySpan<byte> input, Span<byte> output)
    {
        for (int index = 0; index < HalfSize; index++)
        {
            output[index] = input[2 * index];
            output[index + HalfSize] = input[2 * index + 1];
        }
    }

    internal static void ApplyC(
        int rounds,
        ReadOnlySpan<byte> input,
        Span<byte> output)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(rounds, 1);

        Span<byte> current = stackalloc byte[StateSize];
        Span<byte> shuffled = stackalloc byte[StateSize];
        Span<byte> mixed = stackalloc byte[StateSize];
        Span<byte> next = stackalloc byte[StateSize];

        ApplyT(input, current);
        for (int level = 1; level < rounds; level++)
        {
            Shuffle(current, shuffled);
            for (int index = 0; index < StateSize; index++)
            {
                mixed[index] = (byte)(input[index] ^ shuffled[index]);
            }

            ApplyT(mixed, next);
            next.CopyTo(current);
        }

        current.CopyTo(output);
    }

    internal static void E3(ReadOnlySpan<byte> input, Span<byte> output)
    {
        Span<byte> transformed = stackalloc byte[StateSize];
        ApplyC(3, input, transformed);

        for (int index = 0; index < HalfSize; index++)
        {
            output[index] = transformed[2 * index];
        }
    }

    private static byte[] CreateFTable()
    {
        byte[] table = new byte[256];
        int value = 1;

        for (int exponent = 0; exponent < 255; exponent++)
        {
            table[exponent] = (byte)value;
            value <<= 1;
            if ((value & 0x100) != 0)
            {
                value = (value & 0xFF) ^ 0x65;
            }
        }

        table[255] = 0;
        return table;
    }
}
