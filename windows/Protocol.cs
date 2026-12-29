using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace OneEar;

/// <summary>
/// The message format shared with the Mac app (see mac/Sources/Protocol.swift).
///
/// Hello and goodbye, PC to Mac:
///   magic (4) | type (1) | client nonce (16) | HMAC-SHA256 of everything before it (32)
///
/// Audio, Mac to PC:
///   magic (4) | type (1) | server nonce (16) | counter (8, big endian) | AES-GCM ciphertext | tag (16)
///
/// Audio is 48 kHz, stereo, 16-bit little-endian PCM. An audio message without samples is a keep-alive.
/// </summary>
internal static class Protocol
{
    public const int Port = 24810;
    public const int SampleRate = 48_000;
    public const int BytesPerFrame = 4;
    public const int NonceLength = 16;
    public const int TagLength = 16;
    public const int AudioHeaderLength = 29;
    public const int PairingCodeLength = 16;

    public const byte HelloType = 1;
    public const byte AudioType = 2;
    public const byte GoodbyeType = 3;
    public const byte InputHelloType = 4;

    private const int KeyLength = 32;
    private const int TypeOffset = 4;
    private const int NonceOffset = 5;
    private const int CounterOffset = NonceOffset + NonceLength;

    private static readonly byte[] Magic = "1EAR"u8.ToArray();

    public static string NormalizePairingCode(string code)
    {
        return new string(code.Where(char.IsAsciiLetterOrDigit).Select(char.ToUpperInvariant).ToArray());
    }

    public static byte[] DeriveHelloKey(string pairingCode)
    {
        return DeriveKey(pairingCode, "oneear"u8.ToArray(), "hello"u8.ToArray());
    }

    public static byte[] DeriveAudioKey(string pairingCode, byte[] clientNonce, byte[] serverNonce)
    {
        byte[] salt = [.. clientNonce, .. serverNonce];
        return DeriveKey(pairingCode, salt, "audio"u8.ToArray());
    }

    public static byte[] BuildClientMessage(byte type, byte[] clientNonce, byte[] helloKey)
    {
        byte[] signedPart = [.. Magic, type, .. clientNonce];
        return [.. signedPart, .. HMACSHA256.HashData(helloKey, signedPart)];
    }

    /// <summary>Each direction has its own key, named "input-pc" or "input-mac" after the sender.</summary>
    public static byte[] DeriveInputKey(string pairingCode, byte[] clientNonce, byte[] serverNonce, string sender)
    {
        byte[] salt = [.. clientNonce, .. serverNonce];
        return DeriveKey(pairingCode, salt, Encoding.UTF8.GetBytes(sender));
    }

    public static byte[] BuildGcmNonce(ulong counter)
    {
        byte[] nonce = new byte[12];
        BinaryPrimitives.WriteUInt64BigEndian(nonce.AsSpan(4), counter);
        return nonce;
    }

    public static bool IsAudioPacket(ReadOnlySpan<byte> packet)
    {
        return packet.Length >= AudioHeaderLength + TagLength
            && packet.StartsWith(Magic)
            && packet[TypeOffset] == AudioType;
    }

    public static ReadOnlySpan<byte> ReadServerNonce(ReadOnlySpan<byte> packet)
    {
        return packet.Slice(NonceOffset, NonceLength);
    }

    public static ulong ReadCounter(ReadOnlySpan<byte> packet)
    {
        return BinaryPrimitives.ReadUInt64BigEndian(packet[CounterOffset..]);
    }

    /// <summary>Returns the decrypted samples, or null when the packet was not made with our pairing code.</summary>
    public static byte[]? DecryptAudio(ReadOnlySpan<byte> packet, AesGcm cipher)
    {
        byte[] gcmNonce = BuildGcmNonce(ReadCounter(packet));
        ReadOnlySpan<byte> header = packet[..AudioHeaderLength];
        ReadOnlySpan<byte> ciphertext = packet[AudioHeaderLength..^TagLength];
        ReadOnlySpan<byte> tag = packet[^TagLength..];
        byte[] samples = new byte[ciphertext.Length];

        try
        {
            cipher.Decrypt(gcmNonce, ciphertext, tag, samples, header);
            return samples;
        }
        catch (AuthenticationTagMismatchException)
        {
            return null;
        }
    }

    private static byte[] DeriveKey(string pairingCode, byte[] salt, byte[] info)
    {
        byte[] keyMaterial = Encoding.UTF8.GetBytes(pairingCode);
        return HKDF.DeriveKey(HashAlgorithmName.SHA256, keyMaterial, KeyLength, salt, info);
    }
}
