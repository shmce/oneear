using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace OneEar;

/// <summary>Remembers the pairing code (encrypted for this Windows user) and the optional Mac address.</summary>
internal sealed record Settings(string PairingCode, string MacAddress)
{
    private static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OneEar", "settings.json");

    private sealed record StoredSettings(byte[] ProtectedPairingCode, string MacAddress);

    public static Settings Load()
    {
        try
        {
            StoredSettings stored = JsonSerializer.Deserialize<StoredSettings>(File.ReadAllText(FilePath))!;
            byte[] pairingCode = ProtectedData.Unprotect(stored.ProtectedPairingCode, null, DataProtectionScope.CurrentUser);
            return new Settings(Encoding.UTF8.GetString(pairingCode), stored.MacAddress);
        }
        catch (Exception error) when (error is IOException or JsonException or CryptographicException)
        {
            return new Settings("", "");
        }
    }

    public void Save()
    {
        byte[] protectedCode = ProtectedData.Protect(Encoding.UTF8.GetBytes(PairingCode), null, DataProtectionScope.CurrentUser);
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(new StoredSettings(protectedCode, MacAddress)));
    }
}
