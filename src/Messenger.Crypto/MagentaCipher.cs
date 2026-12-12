namespace Messenger.Crypto;

public sealed class MagentaCipher : IBlockCipher
{
    private const int BlockSizeBytes = 16;
    private const int HalfSize = 8;

    private readonly MagentaKeySchedule _keySchedule;

    public MagentaCipher(ReadOnlySpan<byte> key)
    {
        _keySchedule = new MagentaKeySchedule(key);
    }

    public int BlockSize => BlockSizeBytes;

    public int KeySizeBytes => _keySchedule.KeySizeBytes;

    public int RoundCount => _keySchedule.RoundCount;

    public byte[] EncryptBlock(ReadOnlySpan<byte> block)
    {
        ValidateBlockLength(block);

        byte[] result = new byte[BlockSizeBytes];
        EncryptCore(block, result);
        return result;
    }

    public byte[] DecryptBlock(ReadOnlySpan<byte> block)
    {
        ValidateBlockLength(block);

        Span<byte> swappedInput = stackalloc byte[BlockSizeBytes];
        Span<byte> encrypted = stackalloc byte[BlockSizeBytes];
        byte[] result = new byte[BlockSizeBytes];

        SwapHalves(block, swappedInput);
        EncryptCore(swappedInput, encrypted);
        SwapHalves(encrypted, result);
        return result;
    }

    private void EncryptCore(ReadOnlySpan<byte> block, Span<byte> output)
    {
        Span<byte> current = stackalloc byte[BlockSizeBytes];
        Span<byte> next = stackalloc byte[BlockSizeBytes];
        Span<byte> roundInput = stackalloc byte[BlockSizeBytes];
        Span<byte> roundOutput = stackalloc byte[HalfSize];

        block.CopyTo(current);

        for (int round = 0; round < RoundCount; round++)
        {
            current[HalfSize..].CopyTo(roundInput);
            _keySchedule.GetRoundKey(round).CopyTo(roundInput[HalfSize..]);
            MagentaFunctions.E3(roundInput, roundOutput);

            current[HalfSize..].CopyTo(next);
            for (int index = 0; index < HalfSize; index++)
            {
                next[index + HalfSize] = (byte)(current[index] ^ roundOutput[index]);
            }

            next.CopyTo(current);
        }

        current.CopyTo(output);
    }

    private static void SwapHalves(ReadOnlySpan<byte> input, Span<byte> output)
    {
        input[HalfSize..].CopyTo(output);
        input[..HalfSize].CopyTo(output[HalfSize..]);
    }

    private static void ValidateBlockLength(ReadOnlySpan<byte> block)
    {
        if (block.Length != BlockSizeBytes)
        {
            throw new ArgumentException(
                $"Блок MAGENTA должен содержать ровно {BlockSizeBytes} байтов.",
                nameof(block));
        }
    }
}
