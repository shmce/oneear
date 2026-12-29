using System.Runtime.InteropServices;

namespace OneEar;

/// <summary>
/// Shares newly copied text with the Mac. Use it only from the window's thread, because Windows requires that
/// for clipboard access.
/// </summary>
internal sealed class ClipboardSync
{
    // Password managers and similar apps use these formats to keep copied content on this PC.
    private const string ExcludedFormat = "ExcludeClipboardContentFromMonitorProcessing";
    private static readonly string[] PermissionFormats = ["CanIncludeInClipboardHistory", "CanUploadToCloudClipboard"];

    private uint lastSeenChange = GetClipboardSequenceNumber();

    /// <summary>Call when the pointer reaches the Mac. Sends text copied since the last call.</summary>
    public void Share(InputLink link)
    {
        link.Send(InputMessages.ClipboardSharingOn);
        uint currentChange = GetClipboardSequenceNumber();

        if (currentChange == lastSeenChange)
        {
            return;
        }

        try
        {
            if (Clipboard.ContainsText() && !IsPrivate())
            {
                link.SendCopiedText(Clipboard.GetText());
            }

            lastSeenChange = currentChange;
        }
        catch (ExternalException)
        {
            // Another app is using the clipboard. The next crossing tries again.
        }
    }

    public void Receive(string text)
    {
        try
        {
            Clipboard.SetText(text);
            lastSeenChange = GetClipboardSequenceNumber();
        }
        catch (ExternalException)
        {
            // Another app is using the clipboard, so the PC keeps what it had.
        }
    }

    private static bool IsPrivate()
    {
        return Clipboard.ContainsData(ExcludedFormat) || PermissionFormats.Any(IsPermissionDenied);
    }

    private static bool IsPermissionDenied(string format)
    {
        return Clipboard.TryGetData(format, out MemoryStream? permission) && permission.ToArray().All(part => part == 0);
    }

    [DllImport("user32.dll")]
    private static extern uint GetClipboardSequenceNumber();
}
