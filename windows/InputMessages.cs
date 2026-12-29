using System.Buffers.Binary;

namespace OneEar;

/// <summary>Mouse and keyboard messages. Numbers are big endian. Heights run from 0 (top) to 65535 (bottom).</summary>
internal static class InputMessages
{
    public const byte StatusType = 20;
    public const byte ControlReturnedType = 21;
    public const byte TextFromMacType = 22;
    public const int MaximumTextBytes = 1_000_000;

    private const byte EnterType = 10;
    private const byte MoveType = 11;
    private const byte ButtonType = 12;
    private const byte ScrollType = 13;
    private const byte KeyType = 14;
    private const byte LeaveType = 15;
    private const byte HeartbeatType = 16;
    private const byte TextFromPcType = 17;
    private const byte ClipboardSharingOnType = 18;
    private const int TextPartBytes = 2048;

    public static byte[] Heartbeat { get; } = [HeartbeatType];

    public static byte[] Leave { get; } = [LeaveType];

    /// <summary>Lets the Mac send text back during this connection.</summary>
    public static byte[] ClipboardSharingOn { get; } = [ClipboardSharingOnType];

    public static byte[] Enter(bool macIsOnRight, ushort height)
    {
        byte[] message = [EnterType, ToByte(macIsOnRight), 0, 0];
        BinaryPrimitives.WriteUInt16BigEndian(message.AsSpan(2), height);
        return message;
    }

    public static byte[] Move(int horizontal, int vertical)
    {
        return BuildPair(MoveType, horizontal, vertical);
    }

    public static byte[] Scroll(int horizontal, int vertical)
    {
        return BuildPair(ScrollType, horizontal, vertical);
    }

    public static byte[] Button(byte button, bool isDown)
    {
        return [ButtonType, button, ToByte(isDown)];
    }

    public static byte[] Key(byte macKeyCode, bool isDown, bool isRepeat)
    {
        return [KeyType, macKeyCode, ToByte(isDown), ToByte(isRepeat)];
    }

    /// <summary>Splits text into parts: type | is last part | length (2) | UTF-8 bytes.</summary>
    public static IEnumerable<byte[]> CopiedText(byte[] text)
    {
        for (int start = 0; start < text.Length; start += TextPartBytes)
        {
            int length = Math.Min(TextPartBytes, text.Length - start);
            byte[] message = [TextFromPcType, ToByte(start + length == text.Length), 0, 0, .. text.AsSpan(start, length)];
            BinaryPrimitives.WriteUInt16BigEndian(message.AsSpan(2), (ushort)length);
            yield return message;
        }
    }

    private static byte[] BuildPair(byte type, int first, int second)
    {
        byte[] message = [type, 0, 0, 0, 0];
        BinaryPrimitives.WriteInt16BigEndian(message.AsSpan(1), ClampToShort(first));
        BinaryPrimitives.WriteInt16BigEndian(message.AsSpan(3), ClampToShort(second));
        return message;
    }

    private static short ClampToShort(int value)
    {
        return (short)Math.Clamp(value, short.MinValue, short.MaxValue);
    }

    private static byte ToByte(bool value)
    {
        return value ? (byte)1 : (byte)0;
    }
}
