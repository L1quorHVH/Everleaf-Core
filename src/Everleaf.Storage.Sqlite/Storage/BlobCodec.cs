using System.Security.Cryptography;
using System.Text;
using ZstdSharp;

namespace Everleaf.Core.Storage;

internal static class BlobCodec
{
    internal static byte[] Compress(string text)
    {
        using var compressor = new Compressor(3);
        return compressor.Wrap(Encoding.UTF8.GetBytes(text)).ToArray();
    }

    internal static string Decompress(byte[] data)
    {
        using var decompressor = new Decompressor();
        return new UTF8Encoding(false, true).GetString(decompressor.Unwrap(data));
    }

    internal static string ReadBody(byte[] data, int rawLength, string expectedHash)
    {
        var text = Decompress(data);
        var bytes = Encoding.UTF8.GetBytes(text);
        if (bytes.Length != rawLength || Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant() != expectedHash)
            throw new InvalidDataException("历史正文 blob 的长度或哈希不一致。");
        return text;
    }
}
