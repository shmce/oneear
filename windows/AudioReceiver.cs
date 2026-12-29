using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace OneEar;

/// <summary>
/// Finds the Mac, keeps the connection alive and feeds received sound into the jitter buffer.
/// The PC always speaks first, so Windows Firewall treats the Mac's sound as a reply.
/// </summary>
internal sealed class AudioReceiver : IDisposable
{
    private const int HelloIntervalMilliseconds = 1000;
    private const int ConnectionTimeoutMilliseconds = 4000;
    private const int PollMicroseconds = 100_000;
    private const int RetryDelayMilliseconds = 1000;
    private const int LargestGapToFill = 20;

    // Stops Windows from reporting "nobody is listening" replies as errors on our socket.
    private const int DisableConnectionResetControlCode = unchecked((int)0x9800000C);

    private readonly string pairingCode;
    private readonly IPAddress? manualMacAddress;
    private readonly JitterBuffer jitterBuffer;
    private readonly byte[] helloKey;
    private readonly Thread thread;
    private volatile bool isStopping;
    private volatile IPEndPoint? connectedMac;
    private volatile string? lastError;

    private byte[] clientNonce = RandomNumberGenerator.GetBytes(Protocol.NonceLength);
    private byte[] serverNonce = [];
    private AesGcm? cipher;
    private ulong lastCounter;
    private int lastSampleByteCount;
    private long lastPacketAt;

    public AudioReceiver(string pairingCode, IPAddress? manualMacAddress, JitterBuffer jitterBuffer)
    {
        this.pairingCode = pairingCode;
        this.manualMacAddress = manualMacAddress;
        this.jitterBuffer = jitterBuffer;
        helloKey = Protocol.DeriveHelloKey(pairingCode);
        thread = new Thread(Run) { IsBackground = true, Name = "OneEar network" };
        thread.Start();
    }

    public IPEndPoint? ConnectedMac => connectedMac;

    public string? LastError => lastError;

    public void Dispose()
    {
        isStopping = true;
        thread.Join();
        cipher?.Dispose();
    }

    private void Run()
    {
        while (!isStopping)
        {
            try
            {
                using Socket socket = CreateSocket();
                ExchangeMessages(socket);
            }
            catch (SocketException error)
            {
                lastError = error.Message;
                Disconnect();
                Thread.Sleep(RetryDelayMilliseconds);
            }
        }
    }

    private static Socket CreateSocket()
    {
        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp)
        {
            EnableBroadcast = true,
            ReceiveBufferSize = 256 * 1024
        };
        socket.IOControl(DisableConnectionResetControlCode, [0, 0, 0, 0], null);
        socket.Bind(new IPEndPoint(IPAddress.Any, 0));
        return socket;
    }

    private void ExchangeMessages(Socket socket)
    {
        byte[] packet = new byte[2048];
        long nextHelloAt = 0;

        while (!isStopping)
        {
            long now = Environment.TickCount64;

            if (connectedMac != null && now - lastPacketAt > ConnectionTimeoutMilliseconds)
            {
                Disconnect();
            }

            if (now >= nextHelloAt)
            {
                SendToMac(socket, Protocol.HelloType);
                nextHelloAt = now + HelloIntervalMilliseconds;
            }

            if (socket.Poll(PollMicroseconds, SelectMode.SelectRead))
            {
                EndPoint sender = new IPEndPoint(IPAddress.Any, 0);
                int length = socket.ReceiveFrom(packet, ref sender);
                HandlePacket(packet.AsSpan(0, length), (IPEndPoint)sender);
            }
        }

        if (connectedMac != null)
        {
            SendToMac(socket, Protocol.GoodbyeType);
        }
    }

    private void SendToMac(Socket socket, byte messageType)
    {
        byte[] message = Protocol.BuildClientMessage(messageType, clientNonce, helloKey);

        foreach (IPAddress address in GetDestinations())
        {
            try
            {
                socket.SendTo(message, new IPEndPoint(address, Protocol.Port));
                lastError = null;
            }
            catch (SocketException error)
            {
                // One unusable network adapter must not stop the search on the others.
                lastError = error.Message;
            }
        }
    }

    private IEnumerable<IPAddress> GetDestinations()
    {
        if (connectedMac is IPEndPoint mac)
        {
            return [mac.Address];
        }

        if (manualMacAddress != null)
        {
            return [manualMacAddress];
        }

        return NetworkInterface.GetAllNetworkInterfaces()
            .Where(adapter => adapter.OperationalStatus == OperationalStatus.Up)
            .Where(adapter => adapter.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .SelectMany(adapter => adapter.GetIPProperties().UnicastAddresses)
            .Where(address => address.Address.AddressFamily == AddressFamily.InterNetwork)
            .Select(GetBroadcastAddress)
            .Distinct()
            .ToList();
    }

    private static IPAddress GetBroadcastAddress(UnicastIPAddressInformation address)
    {
        byte[] addressBytes = address.Address.GetAddressBytes();
        byte[] maskBytes = address.IPv4Mask.GetAddressBytes();
        return new IPAddress(addressBytes.Zip(maskBytes, (part, mask) => (byte)(part | ~mask)).ToArray());
    }

    private void HandlePacket(ReadOnlySpan<byte> packet, IPEndPoint sender)
    {
        if (!Protocol.IsAudioPacket(packet))
        {
            return;
        }

        bool isNewSession = !Protocol.ReadServerNonce(packet).SequenceEqual(serverNonce);
        byte[]? samples = isNewSession ? TryStartSession(packet) : Protocol.DecryptAudio(packet, cipher!);
        ulong counter = Protocol.ReadCounter(packet);

        if (samples == null || (!isNewSession && counter <= lastCounter))
        {
            return;
        }

        if (!isNewSession)
        {
            FillGap(counter - lastCounter - 1);
        }

        lastCounter = counter;
        lastPacketAt = Environment.TickCount64;
        connectedMac = sender;

        if (samples.Length > 0)
        {
            lastSampleByteCount = samples.Length;
            jitterBuffer.Write(samples);
        }
    }

    private byte[]? TryStartSession(ReadOnlySpan<byte> packet)
    {
        byte[] newServerNonce = Protocol.ReadServerNonce(packet).ToArray();
        var newCipher = new AesGcm(Protocol.DeriveAudioKey(pairingCode, clientNonce, newServerNonce), Protocol.TagLength);
        byte[]? samples = Protocol.DecryptAudio(packet, newCipher);

        if (samples == null)
        {
            newCipher.Dispose();
            return null;
        }

        cipher?.Dispose();
        cipher = newCipher;
        serverNonce = newServerNonce;
        lastSampleByteCount = 0;
        jitterBuffer.Reset();
        return samples;
    }

    /// <summary>Replaces lost packets with silence of the same length so that timing stays correct.</summary>
    private void FillGap(ulong lostPacketCount)
    {
        if (lostPacketCount is 0 or > LargestGapToFill || lastSampleByteCount == 0)
        {
            return;
        }

        jitterBuffer.Write(new byte[(int)lostPacketCount * lastSampleByteCount]);
    }

    private void Disconnect()
    {
        connectedMac = null;
        serverNonce = [];
        clientNonce = RandomNumberGenerator.GetBytes(Protocol.NonceLength);
    }
}
