using System.Security.Cryptography;

namespace Messenger.Crypto;

public sealed class CipherTransform
{
    private const int ParallelBlockThreshold = 32;

    private readonly IBlockCipher _cipher;
    private readonly byte[] _iv;
    private readonly byte[] _delta;
    private readonly byte[] _counterIncrement;
    private int _used;

    public CipherTransform(
        IBlockCipher cipher,
        CipherModeKind mode,
        PaddingKind padding,
        ReadOnlySpan<byte> iv,
        ReadOnlySpan<byte> delta)
    {
        ArgumentNullException.ThrowIfNull(cipher);

        if (!Enum.IsDefined(mode))
        {
            throw new ArgumentOutOfRangeException(nameof(mode), "Неизвестный режим шифрования.");
        }

        if (!Enum.IsDefined(padding))
        {
            throw new ArgumentOutOfRangeException(nameof(padding), "Неизвестный тип набивки.");
        }

        if (cipher.BlockSize is < 1 or > 255)
        {
            throw new ArgumentException(
                "Размер блока шифра должен быть от 1 до 255 байтов.",
                nameof(cipher));
        }

        _cipher = cipher;
        Mode = mode;
        Padding = padding;

        if (mode == CipherModeKind.Ecb)
        {
            if (!iv.IsEmpty)
            {
                throw new ArgumentException("Режим ECB не использует IV.", nameof(iv));
            }
        }
        else if (iv.Length != cipher.BlockSize)
        {
            throw new ArgumentException(
                "Длина IV должна совпадать с размером блока шифра.",
                nameof(iv));
        }

        if (mode == CipherModeKind.RandomDelta)
        {
            if (delta.Length != cipher.BlockSize)
            {
                throw new ArgumentException(
                    "Для Random Delta нужен delta длиной в один блок шифра.",
                    nameof(delta));
            }

            if (delta.IndexOfAnyExcept((byte)0) < 0)
            {
                throw new ArgumentException(
                    "Для Random Delta нужен ненулевой delta.",
                    nameof(delta));
            }
        }
        else if (!delta.IsEmpty)
        {
            throw new ArgumentException(
                "Дополнительный delta предусмотрен только для Random Delta.",
                nameof(delta));
        }

        _iv = iv.ToArray();
        _delta = delta.ToArray();

        if (mode == CipherModeKind.Ctr)
        {
            _counterIncrement = new byte[cipher.BlockSize];
            _counterIncrement[^1] = 1;
        }
        else
        {
            _counterIncrement = _delta;
        }
    }

    public CipherTransform(
        IBlockCipher cipher,
        CipherModeKind mode,
        PaddingKind padding)
        : this(cipher, mode, padding, ReadOnlySpan<byte>.Empty, ReadOnlySpan<byte>.Empty)
    {
    }

    public CipherModeKind Mode { get; }

    public PaddingKind Padding { get; }

    public int BlockSize => _cipher.BlockSize;

    public ReadOnlySpan<byte> IV => _iv;

    public ReadOnlySpan<byte> Delta => _delta;

    public static CipherTransform CreateWithRandomParameters(
        IBlockCipher cipher,
        CipherModeKind mode,
        PaddingKind padding)
    {
        ArgumentNullException.ThrowIfNull(cipher);

        if (!Enum.IsDefined(mode))
        {
            throw new ArgumentOutOfRangeException(nameof(mode), "Неизвестный режим шифрования.");
        }

        if (cipher.BlockSize is < 1 or > 255)
        {
            throw new ArgumentException(
                "Размер блока шифра должен быть от 1 до 255 байтов.",
                nameof(cipher));
        }

        byte[] iv = mode == CipherModeKind.Ecb
            ? []
            : RandomNumberGenerator.GetBytes(cipher.BlockSize);
        byte[] delta = [];

        if (mode == CipherModeKind.RandomDelta)
        {
            do
            {
                delta = RandomNumberGenerator.GetBytes(cipher.BlockSize);
            }
            while (delta.AsSpan().IndexOfAnyExcept((byte)0) < 0);
        }

        return new CipherTransform(cipher, mode, padding, iv, delta);
    }

    public byte[] Encrypt(ReadOnlySpan<byte> plaintext, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ReserveSingleUse();
        byte[] padded = Messenger.Crypto.Padding.Add(plaintext, BlockSize, Padding);
        return ProcessBlocks(padded, decrypt: false, cancellationToken);
    }

    public byte[] Decrypt(
        ReadOnlySpan<byte> ciphertext,
        int? originalLength = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ValidatePaddingRemoval(originalLength);

        if (ciphertext.Length % BlockSize != 0)
        {
            throw new ArgumentException(
                "Длина шифротекста должна быть кратна размеру блока.",
                nameof(ciphertext));
        }

        ReserveSingleUse();
        byte[] decrypted = ProcessBlocks(ciphertext.ToArray(), decrypt: true, cancellationToken);
        return Messenger.Crypto.Padding.Remove(
            decrypted,
            BlockSize,
            Padding,
            originalLength);
    }

    private void ReserveSingleUse()
    {
        if (Interlocked.Exchange(ref _used, 1) != 0)
        {
            throw new InvalidOperationException(
                "Экземпляр шифрования одноразовый. Для нового сообщения создайте новый CipherTransform с новым IV.");
        }
    }

    private byte[] ProcessBlocks(
        byte[] input,
        bool decrypt,
        CancellationToken cancellationToken)
    {
        if (input.Length == 0)
        {
            return [];
        }

        int blockCount = input.Length / BlockSize;
        byte[] output = new byte[input.Length];
        byte[] initialState = _iv.ToArray();
        bool independent = Mode is CipherModeKind.Ecb or CipherModeKind.Ctr or CipherModeKind.RandomDelta
            || (decrypt && Mode is CipherModeKind.Cbc or CipherModeKind.Cfb);

        if (independent)
        {
            if (blockCount >= ParallelBlockThreshold && !cancellationToken.IsCancellationRequested)
            {
                Parallel.For(
                    0,
                    blockCount,
                    new ParallelOptions { CancellationToken = cancellationToken },
                    index =>
                    {
                        byte[] block = ProcessIndependentBlock(input, index, decrypt, initialState);
                        block.CopyTo(output, index * BlockSize);
                    });
            }
            else
            {
                for (int index = 0; index < blockCount; index++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    byte[] block = ProcessIndependentBlock(input, index, decrypt, initialState);
                    block.CopyTo(output, index * BlockSize);
                }
            }

            return output;
        }

        byte[] feedback = initialState;
        for (int index = 0; index < blockCount; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            byte[] block = input.AsSpan(index * BlockSize, BlockSize).ToArray();
            byte[] result;

            switch (Mode)
            {
                case CipherModeKind.Cbc:
                    result = _cipher.EncryptBlock(Xor(block, feedback));
                    feedback = result;
                    break;
                case CipherModeKind.Pcbc:
                    result = decrypt
                        ? Xor(_cipher.DecryptBlock(block), feedback)
                        : _cipher.EncryptBlock(Xor(block, feedback));
                    feedback = Xor(block, result);
                    break;
                case CipherModeKind.Cfb:
                    result = Xor(block, _cipher.EncryptBlock(feedback));
                    feedback = result;
                    break;
                case CipherModeKind.Ofb:
                    feedback = _cipher.EncryptBlock(feedback);
                    result = Xor(block, feedback);
                    break;
                default:
                    throw new InvalidOperationException("Режим должен обрабатываться поблочно.");
            }

            result.CopyTo(output, index * BlockSize);
        }

        return output;
    }

    private byte[] ProcessIndependentBlock(
        byte[] input,
        int blockIndex,
        bool decrypt,
        byte[] initialState)
    {
        byte[] block = input.AsSpan(blockIndex * BlockSize, BlockSize).ToArray();

        return Mode switch
        {
            CipherModeKind.Ecb => decrypt
                ? _cipher.DecryptBlock(block)
                : _cipher.EncryptBlock(block),
            CipherModeKind.Cbc => Xor(
                _cipher.DecryptBlock(block),
                blockIndex == 0
                    ? initialState
                    : input.AsSpan((blockIndex - 1) * BlockSize, BlockSize)),
            CipherModeKind.Cfb => Xor(
                block,
                _cipher.EncryptBlock(
                    blockIndex == 0
                        ? initialState
                        : input.AsSpan((blockIndex - 1) * BlockSize, BlockSize))),
            CipherModeKind.Ctr or CipherModeKind.RandomDelta => Xor(
                block,
                _cipher.EncryptBlock(
                    AddCounter(initialState, _counterIncrement, blockIndex))),
            _ => throw new InvalidOperationException("Режим не поддерживает независимую обработку блоков.")
        };
    }

    private void ValidatePaddingRemoval(int? originalLength)
    {
        if (originalLength < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(originalLength),
                "Исходная длина не может быть отрицательной.");
        }

        if (Padding != PaddingKind.Zeros && originalLength.HasValue)
        {
            throw new ArgumentException(
                "Исходная длина используется только с набивкой Zeros.",
                nameof(originalLength));
        }
    }

    private static byte[] Xor(ReadOnlySpan<byte> left, ReadOnlySpan<byte> right)
    {
        byte[] result = new byte[left.Length];
        for (int index = 0; index < result.Length; index++)
        {
            result[index] = (byte)(left[index] ^ right[index]);
        }

        return result;
    }

    private static byte[] AddCounter(
        ReadOnlySpan<byte> initial,
        ReadOnlySpan<byte> increment,
        int blockIndex)
    {
        byte[] result = initial.ToArray();
        long carry = 0;

        for (int index = result.Length - 1; index >= 0; index--)
        {
            long part = (long)increment[index] * blockIndex + result[index] + carry;
            result[index] = (byte)part;
            carry = part >> 8;
        }

        return result;
    }
}
