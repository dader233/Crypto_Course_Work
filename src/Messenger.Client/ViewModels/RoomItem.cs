using Messenger.Contracts.Rooms;

namespace Messenger.Client.ViewModels;

public sealed record RoomParameterOption<T>(T Value, string Title)
    where T : struct;

public sealed record RoomItem(
    Guid RoomId,
    string PeerLogin,
    RoomAlgorithm Algorithm,
    RoomCipherMode Mode,
    RoomPadding Padding,
    int KeySizeBytes,
    int? Rounds,
    Guid CreatorId,
    bool IsCurrentUserConnected,
    bool CanClose,
    bool HasSessionKey)
{
    public string DisplayText =>
        $"@{PeerLogin} — {RoomFormatting.AlgorithmText(Algorithm)} / "
        + $"{RoomFormatting.ModeText(Mode)} / {RoomFormatting.PaddingText(Padding)} — "
        + $"{RoomFormatting.CryptoParametersText(Algorithm, KeySizeBytes, Rounds)} · "
        + (IsCurrentUserConnected ? "вы подключены" : "вы отключены")
        + (HasSessionKey ? string.Empty : " · ключ отсутствует");
}

public sealed record PendingRoomItem(
    RoomResponse Room,
    string DisplayText);

public static class RoomFormatting
{
    public static string AlgorithmText(RoomAlgorithm algorithm)
    {
        return algorithm switch
        {
            RoomAlgorithm.Rc5 => "RC5",
            RoomAlgorithm.Magenta => "MAGENTA",
            _ => algorithm.ToString()
        };
    }

    public static string ModeText(RoomCipherMode mode)
    {
        return mode switch
        {
            RoomCipherMode.Ecb => "ECB",
            RoomCipherMode.Cbc => "CBC",
            RoomCipherMode.Pcbc => "PCBC",
            RoomCipherMode.Cfb => "CFB",
            RoomCipherMode.Ofb => "OFB",
            RoomCipherMode.Ctr => "CTR",
            RoomCipherMode.RandomDelta => "Random Delta",
            _ => mode.ToString()
        };
    }

    public static string PaddingText(RoomPadding padding)
    {
        return padding switch
        {
            RoomPadding.Zeros => "Zeros",
            RoomPadding.AnsiX923 => "ANSI X.923",
            RoomPadding.Pkcs7 => "PKCS7",
            RoomPadding.Iso10126 => "ISO 10126",
            _ => padding.ToString()
        };
    }

    public static string PendingText(RoomResponse room, string peerLogin)
    {
        return $"@{peerLogin} — {AlgorithmText(room.Algorithm)} / "
            + $"{ModeText(room.Mode)} / {PaddingText(room.Padding)} — "
            + $"{CryptoParametersText(room.Algorithm, room.KeySizeBytes, room.Rounds)} · "
            + "ожидает подключения";
    }

    public static string CryptoParametersText(
        RoomAlgorithm algorithm,
        int keySizeBytes,
        int? rounds)
    {
        return algorithm == RoomAlgorithm.Rc5 && rounds is not null
            ? $"ключ {keySizeBytes} Б, раунды {rounds.Value}"
            : $"ключ {keySizeBytes} Б";
    }
}
