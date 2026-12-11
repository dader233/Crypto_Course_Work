using System.Buffers.Binary;
using System.Numerics;

namespace Messenger.Crypto;

public sealed class Rc5Cipher : IBlockCipher
{
    private readonly Rc5KeySchedule _keySchedule;

    public Rc5Cipher(ReadOnlySpan<byte> key, int rounds = Rc5KeySchedule.DefaultRounds)
    {
        _keySchedule = new Rc5KeySchedule(key, rounds);
    }

    public int BlockSize => 2 * Rc5KeySchedule.WordSizeBytes;

    public int Rounds => _keySchedule.Rounds;

    public byte[] EncryptBlock(ReadOnlySpan<byte> block)
    {
        ValidateBlockLength(block);

        ReadOnlySpan<uint> subkeys = _keySchedule.Subkeys;
        uint first = BinaryPrimitives.ReadUInt32LittleEndian(block[..4]);
        uint second = BinaryPrimitives.ReadUInt32LittleEndian(block[4..]);

        first = unchecked(first + subkeys[0]);
        second = unchecked(second + subkeys[1]);

        for (int round = 1; round <= Rounds; round++)
        {
            first = unchecked(
                BitOperations.RotateLeft(first ^ second, (int)second)
                + subkeys[2 * round]);
            second = unchecked(
                BitOperations.RotateLeft(second ^ first, (int)first)
                + subkeys[2 * round + 1]);
        }

        return CreateBlock(first, second);
    }

    public byte[] DecryptBlock(ReadOnlySpan<byte> block)
    {
        ValidateBlockLength(block);

        ReadOnlySpan<uint> subkeys = _keySchedule.Subkeys;
        uint first = BinaryPrimitives.ReadUInt32LittleEndian(block[..4]);
        uint second = BinaryPrimitives.ReadUInt32LittleEndian(block[4..]);

        for (int round = Rounds; round >= 1; round--)
        {
            second = BitOperations.RotateRight(
                unchecked(second - subkeys[2 * round + 1]),
                (int)first) ^ first;
            first = BitOperations.RotateRight(
                unchecked(first - subkeys[2 * round]),
                (int)second) ^ second;
        }

        first = unchecked(first - subkeys[0]);
        second = unchecked(second - subkeys[1]);

        return CreateBlock(first, second);
    }

    private void ValidateBlockLength(ReadOnlySpan<byte> block)
    {
        if (block.Length != BlockSize)
        {
            throw new ArgumentException(
                $"Блок RC5 должен содержать ровно {BlockSize} байтов.",
                nameof(block));
        }
    }

    private static byte[] CreateBlock(uint first, uint second)
    {
        byte[] block = new byte[2 * Rc5KeySchedule.WordSizeBytes];
        BinaryPrimitives.WriteUInt32LittleEndian(block.AsSpan(0, 4), first);
        BinaryPrimitives.WriteUInt32LittleEndian(block.AsSpan(4, 4), second);
        return block;
    }
}
