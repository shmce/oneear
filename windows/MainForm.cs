using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace OneEar;

internal sealed class MainForm : Form
{
    private readonly TextBox pairingCodeBox = new() { Dock = DockStyle.Fill, CharacterCasing = CharacterCasing.Upper };
    private readonly TextBox macAddressBox = new() { Dock = DockStyle.Fill, PlaceholderText = "Leave empty to find it automatically" };
    private readonly Button connectButton = new() { Text = "Connect", AutoSize = true, Padding = new Padding(12, 4, 12, 4) };
    private readonly Label statusLabel = new() { AutoSize = true, MaximumSize = new Size(380, 0) };
    private readonly NotifyIcon trayIcon = new() { Icon = SystemIcons.Application, Visible = true };
    private readonly System.Windows.Forms.Timer refreshTimer = new() { Interval = 500 };
    private readonly JitterBuffer jitterBuffer = new();
    private readonly AudioPlayer player;
    private AudioReceiver? receiver;
    private bool isQuitting;

    public MainForm()
    {
        player = new AudioPlayer(jitterBuffer);
        BuildLayout();

        Settings settings = Settings.Load();
        pairingCodeBox.Text = settings.PairingCode;
        macAddressBox.Text = settings.MacAddress;

        connectButton.Click += (_, _) => ToggleConnection();
        refreshTimer.Tick += (_, _) => RefreshState();
        refreshTimer.Start();

        if (settings.PairingCode.Length > 0)
        {
            ToggleConnection();
        }

        RefreshState();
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
            receiver?.Dispose();
            player.Dispose();
            trayIcon.Dispose();
        }

        base.Dispose(disposing);
    }

    private void BuildLayout()
    {
        Text = "OneEar";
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
        layout.Controls.Add(connectButton);
        layout.Controls.Add(statusLabel);
        connectButton.Margin = new Padding(3, 14, 3, 10);
        Controls.Add(layout);

        var trayMenu = new ContextMenuStrip();
        trayMenu.Items.Add("Open", null, (_, _) => ShowWindow());
        trayMenu.Items.Add("Quit", null, (_, _) => Quit());
        trayIcon.ContextMenuStrip = trayMenu;
        trayIcon.DoubleClick += (_, _) => ShowWindow();
    }

    private void ToggleConnection()
    {
        if (receiver != null)
        {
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

        new Settings(pairingCode, macAddressText).Save();
        receiver = new AudioReceiver(pairingCode, macAddress, jitterBuffer);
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

        statusLabel.Text = status;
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

    private void ShowWindow()
    {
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
