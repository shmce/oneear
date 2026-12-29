using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace OneEar;

internal sealed class MainForm : Form
{
    private readonly TextBox pairingCodeBox = new() { Dock = DockStyle.Fill, CharacterCasing = CharacterCasing.Upper };
    private readonly TextBox macAddressBox = new() { Dock = DockStyle.Fill, PlaceholderText = "Leave empty to find it automatically" };
    private readonly Button connectButton = new() { Text = "Connect", AutoSize = true, Padding = new Padding(12, 4, 12, 4) };
    private readonly CheckBox shareInputBox = new() { Text = "Use this PC's mouse and keyboard on the Mac", AutoSize = true };
    private readonly ComboBox macSideBox = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 220 };
    private readonly CheckBox shareClipboardBox = new() { Text = "Copy and paste text between the computers", AutoSize = true };
    private readonly CheckBox startWithWindowsBox = new() { Text = "Start OneEar when I sign in to Windows", AutoSize = true };
    private readonly Label statusLabel = new() { AutoSize = true, MaximumSize = new Size(380, 0) };
    private readonly NotifyIcon trayIcon = new();
    private readonly System.Windows.Forms.Timer refreshTimer = new() { Interval = 500 };
    private readonly JitterBuffer jitterBuffer = new();
    private readonly AudioPlayer player;
    private Settings settings = Settings.Load();
    private AudioReceiver? receiver;
    private InputLink? inputLink;
    private InputController? inputController;
    private ClipboardSync clipboardSync = new();
    private bool isQuitting;
    private bool staysHidden;

    public MainForm(bool startInBackground)
    {
        staysHidden = startInBackground;
        player = new AudioPlayer(jitterBuffer);
        BuildLayout();

        pairingCodeBox.Text = settings.PairingCode;
        macAddressBox.Text = settings.MacAddress;
        shareInputBox.Checked = settings.ShareInput;
        macSideBox.Items.AddRange(["The Mac is on the left", "The Mac is on the right"]);
        macSideBox.SelectedIndex = settings.MacIsOnRight ? 1 : 0;
        shareClipboardBox.Checked = settings.ShareClipboard;

        if (StartupRegistration.IsEnabled)
        {
            StartupRegistration.Set(isEnabled: true);
            startWithWindowsBox.Checked = true;
        }

        connectButton.Click += (_, _) => ToggleConnection();
        shareInputBox.CheckedChanged += (_, _) => ChangeInputSharing();
        macSideBox.SelectedIndexChanged += (_, _) => ChangeInputSharing();
        shareClipboardBox.CheckedChanged += (_, _) => ChangeInputSharing();
        startWithWindowsBox.CheckedChanged += (_, _) => StartupRegistration.Set(startWithWindowsBox.Checked);
        refreshTimer.Tick += (_, _) => RefreshState();
        refreshTimer.Start();

        if (settings.PairingCode.Length > 0)
        {
            ToggleConnection();
        }

        RefreshState();
    }

    protected override void SetVisibleCore(bool value)
    {
        // Windows Forms always shows the main window at launch, so a background start has to hold it back here.
        if (staysHidden && !IsHandleCreated)
        {
            CreateHandle();
        }

        base.SetVisibleCore(value && !staysHidden);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing && !isQuitting)
        {
            e.Cancel = true;
            Hide();
        }

        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            refreshTimer.Dispose();
            StopInputSharing();
            receiver?.Dispose();
            player.Dispose();
            trayIcon.Dispose();
        }

        base.Dispose(disposing);
    }

    private void BuildLayout()
    {
        Text = "OneEar";
        Icon = LoadAppIcon();
        Font = new Font("Segoe UI", 10);
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        AcceptButton = connectButton;

        var layout = new TableLayoutPanel { AutoSize = true, ColumnCount = 1, Padding = new Padding(16), MinimumSize = new Size(420, 0) };
        layout.Controls.Add(new Label { Text = "Pairing code from the Mac", AutoSize = true });
        layout.Controls.Add(pairingCodeBox);
        layout.Controls.Add(new Label { Text = "Mac's network address (optional)", AutoSize = true, Margin = new Padding(3, 12, 3, 0) });
        layout.Controls.Add(macAddressBox);
        layout.Controls.Add(shareInputBox);
        layout.Controls.Add(macSideBox);
        layout.Controls.Add(shareClipboardBox);
        layout.Controls.Add(startWithWindowsBox);
        layout.Controls.Add(connectButton);
        layout.Controls.Add(statusLabel);
        shareInputBox.Margin = new Padding(3, 14, 3, 3);
        startWithWindowsBox.Margin = new Padding(3, 14, 3, 3);
        connectButton.Margin = new Padding(3, 14, 3, 10);
        Controls.Add(layout);

        var trayMenu = new ContextMenuStrip();
        trayMenu.Items.Add("Open", null, (_, _) => ShowWindow());
        trayMenu.Items.Add("Quit", null, (_, _) => Quit());
        trayIcon.ContextMenuStrip = trayMenu;
        trayIcon.DoubleClick += (_, _) => ShowWindow();
        trayIcon.Icon = new Icon(Icon, SystemInformation.SmallIconSize);
        trayIcon.Visible = true;
    }

    private static Icon LoadAppIcon()
    {
        using Stream iconFile = typeof(MainForm).Assembly.GetManifestResourceStream("OneEar.ico")!;
        return new Icon(iconFile);
    }

    private void ToggleConnection()
    {
        if (receiver != null)
        {
            StopInputSharing();
            receiver.Dispose();
            receiver = null;
            RefreshState();
            return;
        }

        string pairingCode = Protocol.NormalizePairingCode(pairingCodeBox.Text);
        string macAddressText = macAddressBox.Text.Trim();
        IPAddress? macAddress = null;

        if (pairingCode.Length != Protocol.PairingCodeLength)
        {
            MessageBox.Show(this, "The pairing code has 16 letters and numbers. You can find it in the OneEar menu on the Mac.", "Check the pairing code");
            return;
        }

        if (macAddressText.Length > 0
            && (!IPAddress.TryParse(macAddressText, out macAddress) || macAddress.AddressFamily != AddressFamily.InterNetwork))
        {
            MessageBox.Show(this, "The address should look like 192.168.1.20. You can also leave it empty.", "Check the Mac's address");
            return;
        }

        settings = settings with { PairingCode = pairingCode, MacAddress = macAddressText };
        settings.Save();
        receiver = new AudioReceiver(pairingCode, macAddress, jitterBuffer);
        RefreshState();
    }

    private void ChangeInputSharing()
    {
        settings = settings with
        {
            ShareInput = shareInputBox.Checked,
            MacIsOnRight = macSideBox.SelectedIndex == 1,
            ShareClipboard = shareClipboardBox.Checked
        };
        settings.Save();
        StopInputSharing();

        // Starting over means that only text copied from now on is shared.
        clipboardSync = new ClipboardSync();

        if (settings.ShareInput && Process.GetProcessesByName("deskflow-core").Length > 0)
        {
            MessageBox.Show(this, "Deskflow is running. Stop it on this PC first, because both apps would try to move the pointer between screens.", "OneEar");
        }

        RefreshState();
    }

    private void RefreshState()
    {
        string status = receiver switch
        {
            null => "Not connected",
            { ConnectedMac: IPEndPoint mac } => $"Connected to {mac.Address}. Sound reserve is {jitterBuffer.ReserveMilliseconds} ms.",
            { LastError: string error } => $"Looking for the Mac. Windows reported: {error}",
            _ => "Looking for the Mac. Check that OneEar is open there and that the pairing code matches."
        };

        try
        {
            UpdatePlayback();
        }
        catch (COMException error)
        {
            player.Stop();
            status = $"Windows could not play sound: {error.Message}";
        }

        UpdateInputSharing();
        statusLabel.Text = status + DescribeInputSharing();
        macSideBox.Enabled = shareInputBox.Checked;
        shareClipboardBox.Enabled = shareInputBox.Checked;
        connectButton.Text = receiver == null ? "Connect" : "Disconnect";
        pairingCodeBox.Enabled = receiver == null;
        macAddressBox.Enabled = receiver == null;
        trayIcon.Text = receiver?.ConnectedMac == null ? "OneEar: not connected" : "OneEar: connected";
    }

    private void UpdatePlayback()
    {
        if (receiver?.ConnectedMac == null)
        {
            player.Stop();
            return;
        }

        player.EnsurePlaying();
    }

    private void UpdateInputSharing()
    {
        IPAddress? macAddress = settings.ShareInput ? receiver?.ConnectedMac?.Address : null;

        if (Equals(macAddress, inputLink?.MacAddress))
        {
            return;
        }

        StopInputSharing();

        if (macAddress != null)
        {
            var link = new InputLink(macAddress, settings.PairingCode);
            inputLink = link;
            inputController = new InputController(link, settings.MacIsOnRight);

            if (settings.ShareClipboard)
            {
                inputController.EnteredMac += () => BeginInvoke(() => clipboardSync.Share(link));
                link.ClipboardReceived += text => BeginInvoke(() => clipboardSync.Receive(text));
            }
        }
    }

    private void StopInputSharing()
    {
        inputController?.Dispose();
        inputController = null;
        inputLink?.Dispose();
        inputLink = null;
    }

    private string DescribeInputSharing()
    {
        return inputLink?.State switch
        {
            null => "",
            InputLinkState.Ready => "\nMouse and keyboard are ready. Push the pointer past the edge to reach the Mac, and press Ctrl+Alt+Home to come back at any time.",
            InputLinkState.NeedsPermissionOnMac => "\nTo share the mouse and keyboard, allow OneEar on the Mac in System Settings, Privacy & Security, Accessibility.",
            _ => "\nConnecting the mouse and keyboard. This needs the newest OneEar on the Mac."
        };
    }

    private void ShowWindow()
    {
        staysHidden = false;
        Show();
        WindowState = FormWindowState.Normal;
        Activate();
    }

    private void Quit()
    {
        isQuitting = true;
        Close();
    }
}
