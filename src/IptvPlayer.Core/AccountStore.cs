using System.Security.Cryptography;
using System.Text.Json;
using IptvPlayer.Core.Xtream;

namespace IptvPlayer.Core;

/// <summary>
/// Remembers the login on this computer. The file is encrypted with Windows DPAPI for the
/// current Windows user, so copying it to another account or machine does not reveal the password.
/// </summary>
public sealed class AccountStore(string filePath)
{
    private static readonly byte[] Entropy = "IptvPlayer.conta.v1"u8.ToArray();

    public string FilePath { get; } = filePath;

    public void Save(XtreamAccount account)
    {
        var plain = JsonSerializer.SerializeToUtf8Bytes(account);
        var sealedBytes = ProtectedData.Protect(plain, Entropy, DataProtectionScope.CurrentUser);
        CryptographicOperations.ZeroMemory(plain);

        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        var tmp = FilePath + ".tmp";
        File.WriteAllBytes(tmp, sealedBytes);
        File.Move(tmp, FilePath, overwrite: true);
    }

    /// <summary>Null when there is nothing saved or the file cannot be read back.</summary>
    public XtreamAccount? Load()
    {
        if (!File.Exists(FilePath)) return null;
        try
        {
            var plain = ProtectedData.Unprotect(File.ReadAllBytes(FilePath), Entropy, DataProtectionScope.CurrentUser);
            var account = JsonSerializer.Deserialize<XtreamAccount>(plain);
            CryptographicOperations.ZeroMemory(plain);
            return account is { Server.Length: > 0, Username.Length: > 0 } ? account : null;
        }
        catch (Exception e) when (e is CryptographicException or JsonException or IOException)
        {
            Log.Warn("Não consegui ler o login salvo; vou pedir de novo.", e);
            return null;
        }
    }

    public void Delete()
    {
        try { File.Delete(FilePath); }
        catch (IOException) { }
    }
}
