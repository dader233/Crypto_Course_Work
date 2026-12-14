using Messenger.Contracts.Delivery;
using Messenger.Contracts.Rooms;
using Messenger.Server.Rooms;

namespace Messenger.Server.Delivery;

public static class EncryptedChunkValidator
{
    public const int MaximumCiphertextBytes = 1024 * 1024;
    public const int MaximumFragmentCount = 1_000_000;

    public static bool TryValidate(
        PublishEncryptedChunkRequest? request,
        Room? room,
        out string error)
    {
        error = string.Empty;
        if (request is null || room is null)
        {
            error = "Некорректный запрос публикации.";
            return false;
        }

        if (request.MessageId == Guid.Empty
            || !Enum.IsDefined(request.Kind)
            || request.Ciphertext is null
            || request.Ciphertext.Length == 0
            || request.Ciphertext.Length > MaximumCiphertextBytes
            || request.InitializationVector is null)
        {
            error = "Некорректный идентификатор, тип или размер шифротекста.";
            return false;
        }

        if (!ValidateFragmentRange(request))
        {
            error = "Некорректные идентификатор, номер или количество фрагментов.";
            return false;
        }

        int blockSize = room.Algorithm switch
        {
            RoomAlgorithm.Rc5 => 8,
            RoomAlgorithm.Magenta => 16,
            _ => 0
        };
        if (blockSize == 0 || request.Ciphertext.Length % blockSize != 0)
        {
            error = "Длина шифротекста не соответствует размеру блока алгоритма.";
            return false;
        }

        if (room.Mode == RoomCipherMode.Ecb)
        {
            if (request.InitializationVector.Length != 0 || !IsEmpty(request.Delta))
            {
                error = "Режим ECB не использует IV и delta.";
                return false;
            }

            return true;
        }

        if (request.InitializationVector.Length != blockSize)
        {
            error = "Длина IV не соответствует размеру блока алгоритма.";
            return false;
        }

        if (room.Mode == RoomCipherMode.RandomDelta)
        {
            if (request.Delta is null
                || request.Delta.Length != blockSize
                || request.Delta.AsSpan().IndexOfAnyExcept((byte)0) < 0)
            {
                error = "Для Random Delta нужен ненулевой delta размером с блок.";
                return false;
            }

            return true;
        }

        if (!IsEmpty(request.Delta))
        {
            error = "Delta предусмотрен только для Random Delta.";
            return false;
        }

        return true;
    }

    private static bool ValidateFragmentRange(PublishEncryptedChunkRequest request)
    {
        if (request.Kind == EncryptedPayloadKind.Text)
        {
            return request.TransferId is null
                && request.FragmentIndex == 0
                && request.FragmentCount == 1;
        }

        return request.TransferId is { } transferId
            && transferId != Guid.Empty
            && request.FragmentCount is >= 1 and <= MaximumFragmentCount
            && request.FragmentIndex >= 0
            && request.FragmentIndex < request.FragmentCount;
    }

    private static bool IsEmpty(byte[]? value)
    {
        return value is null || value.Length == 0;
    }
}
