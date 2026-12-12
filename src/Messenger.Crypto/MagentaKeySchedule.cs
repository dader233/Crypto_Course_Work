namespace Messenger.Crypto;

public sealed class MagentaKeySchedule
{
    public const int SubkeySizeBytes = 8;
    public const int DefaultKeySizeBytes = 16;
    public const int Rounds128Key = 6;
    public const int Rounds192Key = 6;
    public const int Rounds256Key = 8;

    private static readonly int[] RoundIndexes128 = [0, 0, 1, 1, 0, 0];
    private static readonly int[] RoundIndexes192 = [0, 1, 2, 2, 1, 0];
    private static readonly int[] RoundIndexes256 = [0, 1, 2, 3, 3, 2, 1, 0];

    private readonly byte[][] _subkeys;
    private readonly int[] _roundIndexes;

    public MagentaKeySchedule(ReadOnlySpan<byte> key)
    {
        if (key.Length is not (16 or 24 or 32))
        {
            throw new ArgumentException(
                "Ключ MAGENTA должен содержать 16, 24 или 32 байта.",
                nameof(key));
        }

        KeySizeBytes = key.Length;
        int subkeyCount = key.Length / SubkeySizeBytes;
        _subkeys = new byte[subkeyCount][];
        for (int index = 0; index < subkeyCount; index++)
        {
            _subkeys[index] = key
                .Slice(index * SubkeySizeBytes, SubkeySizeBytes)
                .ToArray();
        }

        _roundIndexes = key.Length switch
        {
            16 => RoundIndexes128,
            24 => RoundIndexes192,
            _ => RoundIndexes256
        };
    }

    public int KeySizeBytes { get; }

    public int SubkeyCount => _subkeys.Length;

    public int RoundCount => _roundIndexes.Length;

    public ReadOnlySpan<byte> GetSubkey(int index) => _subkeys[index];

    public ReadOnlySpan<byte> GetRoundKey(int round) =>
        _subkeys[_roundIndexes[round]];
}
