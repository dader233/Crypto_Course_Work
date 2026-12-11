using System.Numerics;

namespace Messenger.Crypto;

public sealed class Rc5KeySchedule
{
    public const int WordSizeBits = 32;
    public const int WordSizeBytes = 4;
    public const int DefaultRounds = 12;
    public const int RecommendedKeySizeBytes = 16;
    public const uint P32 = 0xB7E15163;
    public const uint Q32 = 0x9E3779B9;

    private readonly uint[] _subkeys;

    public Rc5KeySchedule(ReadOnlySpan<byte> key, int rounds = DefaultRounds)
    {
        if (key.IsEmpty || key.Length > byte.MaxValue)
        {
            throw new ArgumentException(
                "Ключ RC5 должен содержать от 1 до 255 байтов.",
                nameof(key));
        }

        if (rounds is < 1 or > byte.MaxValue)
        {
            throw new ArgumentOutOfRangeException(
                nameof(rounds),
                "Число раундов RC5 должно быть от 1 до 255.");
        }

        Rounds = rounds;
        KeySizeBytes = key.Length;
        _subkeys = Expand(key, rounds);
    }

    public int Rounds { get; }

    public int KeySizeBytes { get; }

    public int SubkeyCount => _subkeys.Length;

    public uint GetSubkey(int index) => _subkeys[index];

    internal ReadOnlySpan<uint> Subkeys => _subkeys;

    private static uint[] Expand(ReadOnlySpan<byte> key, int rounds)
    {
        int wordsInKey = Math.Max(1, (key.Length + WordSizeBytes - 1) / WordSizeBytes);
        uint[] keyWords = new uint[wordsInKey];

        for (int i = 0; i < key.Length; i++)
        {
            keyWords[i / WordSizeBytes] |=
                (uint)key[i] << (8 * (i % WordSizeBytes));
        }

        int subkeyCount = 2 * (rounds + 1);
        uint[] subkeys = new uint[subkeyCount];
        subkeys[0] = P32;
        for (int i = 1; i < subkeys.Length; i++)
        {
            subkeys[i] = unchecked(subkeys[i - 1] + Q32);
        }

        uint first = 0;
        uint second = 0;
        int subkeyIndex = 0;
        int keyWordIndex = 0;
        int iterations = 3 * Math.Max(subkeys.Length, keyWords.Length);

        for (int iteration = 0; iteration < iterations; iteration++)
        {
            first = subkeys[subkeyIndex] = BitOperations.RotateLeft(
                unchecked(subkeys[subkeyIndex] + first + second),
                3);

            uint rotation = unchecked(first + second);
            second = keyWords[keyWordIndex] = BitOperations.RotateLeft(
                unchecked(keyWords[keyWordIndex] + first + second),
                (int)rotation);

            subkeyIndex = (subkeyIndex + 1) % subkeys.Length;
            keyWordIndex = (keyWordIndex + 1) % keyWords.Length;
        }

        return subkeys;
    }
}
