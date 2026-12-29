using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace OneEar;

/// <summary>Remembers the choices made in the window. The pairing code is encrypted for this Windows user.</summary>
internal sealed record Settings(string PairingCode, string MacAddress, bool ShareInput, bool MacIsOnRight)
{
    private static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OneEar", "settings.json");

    // The defaults apply to settings saved before mouse and keyboard sharing existed.
    private sealed record StoredSettings(byte[] ProtectedPairingCode, string MacAddress, bool ShareInput = false, bool MacIsOnRight = true);

    public static Settings Load()
    {
        try
        {
            StoredSettings stored = JsonSerializer.Deserialize<StoredSettings>(File.ReadAllText(FilePath))!;
            byte[] pairingCode = ProtectedData.Unprotect(stored.ProtectedPairingCode, null, DataProtectionScope.CurrentUser);
            return new Settings(Encoding.UTF8.GetString(pairingCode), stored.MacAddress, stored.ShareInput, stored.MacIsOnRight);
        }
        catch (Exception error) when (error is IOException or JsonException or CryptographicException)
        {
            return new Settings("", "", ShareInput: false, MacIsOnRight: true);
        }
    }

    public void Save()
    {
        byte[] protectedCode = ProtectedData.Protect(Encoding.UTF8.GetBytes(PairingCode), null, DataProtectionScope.CurrentUser);
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(new StoredSettings(protectedCode, MacAddress, ShareInput, MacIsOnRight)));
    }
}
