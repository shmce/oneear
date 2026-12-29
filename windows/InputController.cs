using System.ComponentModel;
using System.Runtime.InteropServices;

namespace OneEar;

/// <summary>
/// Watches the PC's mouse and keyboard. When the pointer is pushed past the edge where the Mac sits,
/// input goes to the Mac until the pointer comes back or Ctrl+Alt+Home is pressed.
/// </summary>
internal sealed class InputController : IDisposable
{
    private const int MouseHookType = 14;
    private const int KeyboardHookType = 13;
    private const int ExtendedKeyFlag = 0x01;
    private const int KeyReleasedFlag = 0x80;
    private const uint LargestRealScanCode = 0xFF;

    private const int MouseMove = 0x0200;
    private const int LeftDown = 0x0201;
    private const int LeftUp = 0x0202;
    private const int RightDown = 0x0204;
    private const int RightUp = 0x0205;
    private const int MiddleDown = 0x0207;
    private const int MiddleUp = 0x0208;
    private const int VerticalWheel = 0x020A;
    private const int SideButtonDown = 0x020B;
    private const int SideButtonUp = 0x020C;
    private const int HorizontalWheel = 0x020E;

    private const byte LeftButton = 0;
    private const byte RightButton = 1;
    private const byte MiddleButton = 2;

    private readonly InputLink link;
    private readonly bool macIsOnRight;
    private readonly HookCallback mouseCallback;
    private readonly HookCallback keyboardCallback;
    private readonly Thread hookThread;
    private readonly ManualResetEventSlim hooksInstalled = new();
    private readonly HashSet<byte> buttonsHeldOnPc = [];
    private readonly HashSet<byte> buttonsHeldOnMac = [];
    private readonly HashSet<int> keysHeldOnPc = [];
    private readonly HashSet<int> keysHeldOnMac = [];
    private CursorCover? cursorCover;
    private Win32Exception? startupError;
    private bool isControllingMac;

    public InputController(InputLink link, bool macIsOnRight)
    {
        this.link = link;
        this.macIsOnRight = macIsOnRight;
        mouseCallback = OnMouseEvent;
        keyboardCallback = OnKeyboardEvent;

        // Windows calls the hooks on this thread, so it must stay free of slow work.
        hookThread = new Thread(RunHooks) { IsBackground = true, Name = "OneEar input" };
        hookThread.SetApartmentState(ApartmentState.STA);
        hookThread.Start();
        hooksInstalled.Wait();

        if (startupError != null)
        {
            throw startupError;
        }

        link.ControlReturned += OnControlReturned;
        link.Disconnected += OnDisconnected;
    }

    /// <summary>The pointer reached the Mac. Raised on the hook thread, so handlers must return immediately.</summary>
    public event Action? EnteredMac;

    public void Dispose()
    {
        link.ControlReturned -= OnControlReturned;
        link.Disconnected -= OnDisconnected;
        cursorCover?.BeginInvoke(() =>
        {
            TakeControlBack();
            Application.ExitThread();
        });
        hookThread.Join();
        hooksInstalled.Dispose();
    }

    private void RunHooks()
    {
        using var cover = new CursorCover();
        _ = cover.Handle;
        cursorCover = cover;

        nint module = GetModuleHandle(null);
        nint mouseHook = SetWindowsHookEx(MouseHookType, mouseCallback, module, 0);
        nint keyboardHook = SetWindowsHookEx(KeyboardHookType, keyboardCallback, module, 0);

        if (mouseHook == 0 || keyboardHook == 0)
        {
            startupError = new Win32Exception();
            hooksInstalled.Set();
        }
        else
        {
            hooksInstalled.Set();
            Application.Run();
        }

        UnhookWindowsHookEx(mouseHook);
        UnhookWindowsHookEx(keyboardHook);
    }

    private nint OnMouseEvent(int code, nint message, nint data)
    {
        bool isHandled = code >= 0 && HandleMouse((int)message, Marshal.PtrToStructure<MouseHookData>(data));
        return isHandled ? 1 : CallNextHookEx(0, code, message, data);
    }

    private nint OnKeyboardEvent(int code, nint message, nint data)
    {
        bool isHandled = code >= 0 && HandleKey(Marshal.PtrToStructure<KeyboardHookData>(data));
        return isHandled ? 1 : CallNextHookEx(0, code, message, data);
    }

    /// <summary>Returns true when the event belongs to the Mac and Windows should ignore it.</summary>
    private bool HandleMouse(int message, MouseHookData mouse)
    {
        short wheelOrSideButton = (short)(mouse.Data >> 16);
        byte sideButton = (byte)(MiddleButton + wheelOrSideButton);

        return message switch
        {
            MouseMove => isControllingMac ? ForwardMove(mouse.Position) : TryEnterMac(mouse.Position),
            LeftDown => HandleButton(LeftButton, isDown: true),
            LeftUp => HandleButton(LeftButton, isDown: false),
            RightDown => HandleButton(RightButton, isDown: true),
            RightUp => HandleButton(RightButton, isDown: false),
            MiddleDown => HandleButton(MiddleButton, isDown: true),
            MiddleUp => HandleButton(MiddleButton, isDown: false),
            SideButtonDown => HandleButton(sideButton, isDown: true),
            SideButtonUp => HandleButton(sideButton, isDown: false),
            VerticalWheel => ForwardScroll(horizontal: 0, vertical: wheelOrSideButton),
            HorizontalWheel => ForwardScroll(horizontal: wheelOrSideButton, vertical: 0),
            _ => false
        };
    }

    private bool TryEnterMac(Point position)
    {
        // Windows reports where the pointer would go, so pushing against the edge gives a position outside the screen.
        Rectangle screen = SystemInformation.VirtualScreen;
        bool isPastEdge = macIsOnRight ? position.X >= screen.Right : position.X < screen.Left;

        if (!isPastEdge || link.State != InputLinkState.Ready || buttonsHeldOnPc.Count > 0)
        {
            return false;
        }

        int row = Math.Clamp(position.Y - screen.Top, 0, screen.Height - 1);
        ushort height = (ushort)(row * ushort.MaxValue / (screen.Height - 1));
        Rectangle primaryScreen = Screen.PrimaryScreen!.Bounds;
        var parkingSpot = new Point(primaryScreen.Left + primaryScreen.Width / 2, primaryScreen.Top + primaryScreen.Height / 2);

        isControllingMac = true;
        cursorCover!.ShowAround(parkingSpot);
        SetCursorPos(parkingSpot.X, parkingSpot.Y);
        link.Send(InputMessages.Enter(macIsOnRight, height));
        EnteredMac?.Invoke();
        return true;
    }

    private bool ForwardMove(Point position)
    {
        // The real pointer stays parked, so its distance to the reported position is the hand movement.
        GetCursorPos(out Point parkedPosition);
        link.Send(InputMessages.Move(position.X - parkedPosition.X, position.Y - parkedPosition.Y));
        return true;
    }

    private bool ForwardScroll(int horizontal, int vertical)
    {
        if (!isControllingMac)
        {
            return false;
        }

        link.Send(InputMessages.Scroll(horizontal, vertical));
        return true;
    }

    /// <summary>A button is always released on the computer where it was pressed, so it cannot get stuck.</summary>
    private bool HandleButton(byte button, bool isDown)
    {
        bool belongsToMac = isDown ? isControllingMac : buttonsHeldOnMac.Contains(button);
        UpdateHeld(belongsToMac ? buttonsHeldOnMac : buttonsHeldOnPc, button, isDown);

        if (belongsToMac)
        {
            link.Send(InputMessages.Button(button, isDown));
        }

        return belongsToMac;
    }

    /// <summary>A key is always released on the computer where it was pressed, so it cannot get stuck.</summary>
    private bool HandleKey(KeyboardHookData keyboard)
    {
        int key = KeyMap.GetPhysicalKey(keyboard.ScanCode, (keyboard.Flags & ExtendedKeyFlag) != 0);

        if (keyboard.ScanCode > LargestRealScanCode || !KeyMap.TryGetMacKeyCode(key, out byte macKeyCode))
        {
            return false;
        }

        bool isDown = (keyboard.Flags & KeyReleasedFlag) == 0;

        if (isDown && isControllingMac && IsReturnShortcut(key))
        {
            link.Send(InputMessages.Leave);
            TakeControlBack();
            return true;
        }

        bool wasHeldOnMac = keysHeldOnMac.Contains(key);
        bool belongsToMac = isDown ? isControllingMac && !keysHeldOnPc.Contains(key) : wasHeldOnMac;
        UpdateHeld(belongsToMac ? keysHeldOnMac : keysHeldOnPc, key, isDown);

        if (belongsToMac)
        {
            link.Send(InputMessages.Key(macKeyCode, isDown, isRepeat: isDown && wasHeldOnMac));
        }

        return belongsToMac;
    }

    private bool IsReturnShortcut(int key)
    {
        return key == KeyMap.Home && keysHeldOnMac.Contains(KeyMap.LeftControl) && keysHeldOnMac.Contains(KeyMap.LeftAlt);
    }

    private static void UpdateHeld<T>(HashSet<T> held, T item, bool isDown)
    {
        if (isDown)
        {
            held.Add(item);
        }
        else
        {
            held.Remove(item);
        }
    }

    private void OnControlReturned(ushort height)
    {
        cursorCover!.BeginInvoke(() =>
        {
            if (!isControllingMac)
            {
                return;
            }

            TakeControlBack();
            Rectangle screen = SystemInformation.VirtualScreen;
            int column = macIsOnRight ? screen.Right - 2 : screen.Left + 1;
            int row = screen.Top + height * (screen.Height - 1) / ushort.MaxValue;
            SetCursorPos(column, row);
        });
    }

    private void OnDisconnected()
    {
        cursorCover!.BeginInvoke(TakeControlBack);
    }

    private void TakeControlBack()
    {
        isControllingMac = false;
        cursorCover!.Hide();
    }

    private delegate nint HookCallback(int code, nint message, nint data);

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseHookData
    {
        public Point Position;
        public uint Data;
        public uint Flags;
        public uint Time;
        public nuint ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardHookData
    {
        public uint VirtualKey;
        public uint ScanCode;
        public uint Flags;
        public uint Time;
        public nuint ExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint SetWindowsHookEx(int hookType, HookCallback callback, nint module, uint threadId);

    [DllImport("user32.dll")]
    private static extern bool UnhookWindowsHookEx(nint hook);

    [DllImport("user32.dll")]
    private static extern nint CallNextHookEx(nint hook, int code, nint message, nint data);

    [DllImport("user32.dll")]
    private static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out Point position);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern nint GetModuleHandle(string? moduleName);
}
