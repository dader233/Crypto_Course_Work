namespace Messenger.Crypto;

public interface IBlockCipher
{
    int BlockSize { get; }

    byte[] EncryptBlock(ReadOnlySpan<byte> block);

    byte[] DecryptBlock(ReadOnlySpan<byte> block);
}
