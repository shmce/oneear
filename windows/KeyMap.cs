namespace OneEar;

/// <summary>
/// Translates physical PC keys to physical Mac keys. The Windows key acts as Command and Alt acts as Option.
/// Keys without a Mac equivalent, including the volume keys, keep working on the PC.
/// </summary>
internal static class KeyMap
{
    public const int LeftControl = 0x1D;
    public const int LeftAlt = 0x38;
    public const int Home = Extended | 0x47;

    private const int Extended = 0x100;

    private static readonly Dictionary<int, byte> MacKeyCodes = new()
    {
        // Number row
        [0x01] = 53, [0x02] = 18, [0x03] = 19, [0x04] = 20, [0x05] = 21, [0x06] = 23, [0x07] = 22,
        [0x08] = 26, [0x09] = 28, [0x0A] = 25, [0x0B] = 29, [0x0C] = 27, [0x0D] = 24, [0x0E] = 51,

        // Tab, Q to P, brackets and Return
        [0x0F] = 48, [0x10] = 12, [0x11] = 13, [0x12] = 14, [0x13] = 15, [0x14] = 17, [0x15] = 16,
        [0x16] = 32, [0x17] = 34, [0x18] = 31, [0x19] = 35, [0x1A] = 33, [0x1B] = 30, [0x1C] = 36,

        // A to L, semicolon, quote, backquote and backslash
        [0x1E] = 0, [0x1F] = 1, [0x20] = 2, [0x21] = 3, [0x22] = 5, [0x23] = 4, [0x24] = 38,
        [0x25] = 40, [0x26] = 37, [0x27] = 41, [0x28] = 39, [0x29] = 50, [0x2B] = 42,

        // Z to M, comma, period, slash and the extra key beside left Shift on some keyboards
        [0x2C] = 6, [0x2D] = 7, [0x2E] = 8, [0x2F] = 9, [0x30] = 11, [0x31] = 45, [0x32] = 46,
        [0x33] = 43, [0x34] = 47, [0x35] = 44, [0x56] = 10,

        // Modifiers, Space and Caps Lock. Windows can report right Shift with or without the extended mark.
        [LeftControl] = 59, [Extended | 0x1D] = 62, [0x2A] = 56, [0x36] = 60, [Extended | 0x36] = 60,
        [LeftAlt] = 58, [Extended | 0x38] = 61, [Extended | 0x5B] = 55, [Extended | 0x5C] = 54,
        [0x39] = 49, [0x3A] = 57,

        // F1 to F12
        [0x3B] = 122, [0x3C] = 120, [0x3D] = 99, [0x3E] = 118, [0x3F] = 96, [0x40] = 97,
        [0x41] = 98, [0x42] = 100, [0x43] = 101, [0x44] = 109, [0x57] = 103, [0x58] = 111,

        // Number pad
        [Extended | 0x45] = 71, [Extended | 0x35] = 75, [0x37] = 67, [0x4A] = 78, [0x4E] = 69, [Extended | 0x1C] = 76,
        [0x47] = 89, [0x48] = 91, [0x49] = 92, [0x4B] = 86, [0x4C] = 87, [0x4D] = 88,
        [0x4F] = 83, [0x50] = 84, [0x51] = 85, [0x52] = 82, [0x53] = 65,

        // Arrows and navigation
        [Extended | 0x4B] = 123, [Extended | 0x4D] = 124, [Extended | 0x50] = 125, [Extended | 0x48] = 126,
        [Home] = 115, [Extended | 0x4F] = 119, [Extended | 0x49] = 116, [Extended | 0x51] = 121,
        [Extended | 0x52] = 114, [Extended | 0x53] = 117
    };

    public static int GetPhysicalKey(uint scanCode, bool isExtended)
    {
        return (int)scanCode | (isExtended ? Extended : 0);
    }

    public static bool TryGetMacKeyCode(int physicalKey, out byte macKeyCode)
    {
        return MacKeyCodes.TryGetValue(physicalKey, out macKeyCode);
    }
}
