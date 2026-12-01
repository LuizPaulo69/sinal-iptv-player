namespace IptvPlayer.Core;

internal static class JsonBytes
{
    private static ReadOnlySpan<byte> Bom => [0xEF, 0xBB, 0xBF];

    /// <summary>
    /// The file without the UTF-8 mark some editors put at the start (Notepad, for one). The JSON reader
    /// refuses it, and a profile or settings file edited by hand would be thrown away.
    /// </summary>
    public static ReadOnlySpan<byte> WithoutBom(byte[] bytes) =>
        bytes.AsSpan().StartsWith(Bom) ? bytes.AsSpan(Bom.Length) : bytes;
}
