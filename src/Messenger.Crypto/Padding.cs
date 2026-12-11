using System.Security.Cryptography;

namespace Messenger.Crypto;

public static class Padding
{
    public static byte[] Add(ReadOnlySpan<byte> data, int blockSize, PaddingKind kind)
    {
        ValidateBlockSize(blockSize);
        ValidateKind(kind);

        int count = blockSize - data.Length % blockSize;

        if (kind == PaddingKind.Zeros && count == blockSize)
        {
            count = 0;
        }

        byte[] output = new byte[data.Length + count];
        data.CopyTo(output);
        if (count == 0)
        {
            return output;
        }

        if (kind == PaddingKind.Iso10126 && count > 1)
        {
            RandomNumberGenerator.Fill(output.AsSpan(data.Length, count - 1));
        }

        if (kind == PaddingKind.Pkcs7)
        {
            output.AsSpan(data.Length).Fill((byte)count);
        }
        else if (kind != PaddingKind.Zeros)
        {
            output[^1] = (byte)count;
        }

        return output;
    }

    public static byte[] Remove(
        ReadOnlySpan<byte> data,
        int blockSize,
        PaddingKind kind,
        int? originalLength = null)
    {
        ValidateBlockSize(blockSize);
        ValidateKind(kind);

        if (originalLength < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(originalLength),
                "Исходная длина не может быть отрицательной.");
        }

        if (kind != PaddingKind.Zeros && originalLength.HasValue)
        {
            throw new ArgumentException(
                "Исходная длина используется только с набивкой Zeros.",
                nameof(originalLength));
        }

        if (data.Length % blockSize != 0)
        {
            throw new ArgumentException(
                "Длина данных после набивки должна быть кратна размеру блока.",
                nameof(data));
        }

        if (kind == PaddingKind.Zeros)
        {
            return RemoveZeros(data, originalLength);
        }

        if (data.Length == 0)
        {
            throw new ArgumentException("Набивка отсутствует.", nameof(data));
        }

        int count = data[^1];
        if (count < 1 || count > blockSize || count > data.Length)
        {
            throw new ArgumentException("Некорректная длина набивки.", nameof(data));
        }

        if (kind == PaddingKind.Pkcs7
            && data[^count..].IndexOfAnyExcept((byte)count) >= 0)
        {
            throw new ArgumentException("Повреждена набивка PKCS7.", nameof(data));
        }

        if (kind == PaddingKind.AnsiX923
            && data.Slice(data.Length - count, count - 1).IndexOfAnyExcept((byte)0) >= 0)
        {
            throw new ArgumentException("Повреждена набивка ANSI X.923.", nameof(data));
        }

        return data[..^count].ToArray();
    }

    private static byte[] RemoveZeros(ReadOnlySpan<byte> data, int? originalLength)
    {
        if (originalLength.HasValue)
        {
            int length = originalLength.Value;
            if (length > data.Length
                || data[length..].IndexOfAnyExcept((byte)0) >= 0)
            {
                throw new ArgumentException(
                    "Указана неверная исходная длина или после неё есть ненулевые байты.",
                    nameof(originalLength));
            }

            return data[..length].ToArray();
        }

        int end = data.Length;
        while (end > 0 && data[end - 1] == 0)
        {
            end--;
        }

        // Без исходной длины полностью нулевой непустой блок сохраняет один байт.
        if (end == 0 && data.Length > 0)
        {
            end = 1;
        }

        return data[..end].ToArray();
    }

    private static void ValidateBlockSize(int blockSize)
    {
        if (blockSize is < 1 or > 255)
        {
            throw new ArgumentOutOfRangeException(
                nameof(blockSize),
                "Размер блока должен быть от 1 до 255 байтов.");
        }
    }

    private static void ValidateKind(PaddingKind kind)
    {
        if (!Enum.IsDefined(kind))
        {
            throw new ArgumentOutOfRangeException(nameof(kind), "Неизвестный тип набивки.");
        }
    }
}
