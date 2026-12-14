using Messenger.Contracts.Rooms;

namespace Messenger.Client.ViewModels;

public sealed record RoomItem(
    Guid RoomId,
    string PeerLogin,
    RoomAlgorithm Algorithm,
    RoomCipherMode Mode,
    RoomPadding Padding,
    Guid CreatorId,
    bool IsCurrentUserConnected,
    bool CanClose)
{
    public string DisplayText =>
        $"@{PeerLogin} — {AlgorithmText(Algorithm)} / {ModeText(Mode)} / {PaddingText(Padding)} — "
        + (IsCurrentUserConnected ? "вы подключены" : "вы отключены");

    public static string PendingText(RoomResponse room, string peerLogin)
    {
        return $"@{peerLogin} — {AlgorithmText(room.Algorithm)} / "
            + $"{ModeText(room.Mode)} / {PaddingText(room.Padding)} — ожидает подключения";
    }

    private static string AlgorithmText(RoomAlgorithm algorithm)
    {
        return algorithm switch
        {
            RoomAlgorithm.Rc5 => "RC5",
            RoomAlgorithm.Magenta => "MAGENTA",
            _ => algorithm.ToString()
        };
    }

    private static string ModeText(RoomCipherMode mode)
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

    private static string PaddingText(RoomPadding padding)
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
}
