using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace OneEar;

/// <summary>Remembers the choices made in the window. The pairing code is encrypted for this Windows user.</summary>
internal sealed record Settings(string PairingCode, string MacAddress, bool ShareInput, bool MacIsOnRight, bool ShareClipboard)
{
    private static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OneEar", "settings.json");

    // The defaults apply to settings saved by versions that did not have these choices yet.
    private sealed record StoredSettings(
        byte[] ProtectedPairingCode, string MacAddress, bool ShareInput = false, bool MacIsOnRight = true, bool ShareClipboard = false);

    public static Settings Load()
    {
        try
        {
            StoredSettings stored = JsonSerializer.Deserialize<StoredSettings>(File.ReadAllText(FilePath))!;
            byte[] pairingCode = ProtectedData.Unprotect(stored.ProtectedPairingCode, null, DataProtectionScope.CurrentUser);
            return new Settings(
                Encoding.UTF8.GetString(pairingCode), stored.MacAddress, stored.ShareInput, stored.MacIsOnRight, stored.ShareClipboard);
        }
        catch (Exception error) when (error is IOException or JsonException or CryptographicException)
        {
            return new Settings("", "", ShareInput: false, MacIsOnRight: true, ShareClipboard: false);
        }
    }

    public void Save()
    {
        byte[] protectedCode = ProtectedData.Protect(Encoding.UTF8.GetBytes(PairingCode), null, DataProtectionScope.CurrentUser);
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        var stored = new StoredSettings(protectedCode, MacAddress, ShareInput, MacIsOnRight, ShareClipboard);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(stored));
    }
}
