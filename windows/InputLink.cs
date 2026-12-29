using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Channels;

namespace OneEar;

internal enum InputLinkState
{
    Connecting,
    NeedsPermissionOnMac,
    Ready
}

/// <summary>
/// An encrypted TCP connection for mouse and keyboard messages. Sound uses UDP because a lost packet is
/// harmless there, but a lost key release would leave a key stuck.
///
/// The PC sends a signed hello and the Mac answers with its nonce. After that, both sides send frames made of
/// a length (2 bytes, big endian), AES-GCM ciphertext and a tag. Each side numbers its own frames from 1.
/// </summary>
internal sealed class InputLink : IDisposable
{
    private const int ConnectTimeoutMilliseconds = 3000;
    private const int SilenceTimeoutMilliseconds = 3000;
    private const int RetryDelayMilliseconds = 1000;
    private const int MaximumBatchBytes = 1024;
    private const int LengthPrefixBytes = 2;

    private readonly IPAddress macAddress;
    private readonly string pairingCode;
    private readonly Channel<byte[]> outgoing = Channel.CreateUnbounded<byte[]>();
    private readonly CancellationTokenSource stopping = new();
    private readonly Task connectionTask;
    private readonly List<byte> incomingText = [];
    private volatile InputLinkState state = InputLinkState.Connecting;

    public InputLink(IPAddress macAddress, string pairingCode)
    {
        this.macAddress = macAddress;
        this.pairingCode = pairingCode;
        connectionTask = Task.Run(KeepConnectedAsync);
    }

    /// <summary>The pointer left the Mac's screen at this height.</summary>
    public event Action<ushort>? ControlReturned;

    public event Action? Disconnected;

    /// <summary>Text copied on the Mac arrived, with Windows line endings.</summary>
    public event Action<string>? ClipboardReceived;

    public IPAddress MacAddress => macAddress;

    public InputLinkState State => state;

    public void Send(byte[] message)
    {
        if (state == InputLinkState.Ready)
        {
            outgoing.Writer.TryWrite(message);
        }
    }

    /// <summary>Sends text for the Mac's clipboard. Text over the size limit is skipped.</summary>
    public void SendCopiedText(string text)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(text.Replace("\r\n", "\n"));

        if (bytes.Length > InputMessages.MaximumTextBytes)
        {
            return;
        }

        foreach (byte[] message in InputMessages.CopiedText(bytes))
        {
            Send(message);
        }
    }

    public void Dispose()
    {
        stopping.Cancel();
        connectionTask.Wait();
        stopping.Dispose();
    }

    private async Task KeepConnectedAsync()
    {
        while (!stopping.IsCancellationRequested)
        {
            try
            {
                await ConnectAndExchangeAsync();
            }
            catch (Exception error) when (error is IOException or SocketException or OperationCanceledException or AuthenticationTagMismatchException)
            {
                // The loop below reports the lost connection and tries again.
            }

            state = InputLinkState.Connecting;
            Disconnected?.Invoke();
            await Task.Delay(RetryDelayMilliseconds, stopping.Token).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    private async Task ConnectAndExchangeAsync()
    {
        using var client = new TcpClient(AddressFamily.InterNetwork) { NoDelay = true };
        using var session = CancellationTokenSource.CreateLinkedTokenSource(stopping.Token);
        byte[] clientNonce = RandomNumberGenerator.GetBytes(Protocol.NonceLength);
        byte[] serverNonce = new byte[Protocol.NonceLength];
        NetworkStream stream;

        using (var handshakeTimeout = CancellationTokenSource.CreateLinkedTokenSource(session.Token))
        {
            handshakeTimeout.CancelAfter(ConnectTimeoutMilliseconds);
            await client.ConnectAsync(macAddress, Protocol.Port, handshakeTimeout.Token);
            stream = client.GetStream();
            byte[] hello = Protocol.BuildClientMessage(Protocol.InputHelloType, clientNonce, Protocol.DeriveHelloKey(pairingCode));
            await stream.WriteAsync(hello, handshakeTimeout.Token);
            await stream.ReadExactlyAsync(serverNonce, handshakeTimeout.Token);
        }

        using var sendCipher = new AesGcm(Protocol.DeriveInputKey(pairingCode, clientNonce, serverNonce, "input-pc"), Protocol.TagLength);
        using var receiveCipher = new AesGcm(Protocol.DeriveInputKey(pairingCode, clientNonce, serverNonce, "input-mac"), Protocol.TagLength);

        DiscardUnsentMessages();
        incomingText.Clear();
        outgoing.Writer.TryWrite(InputMessages.Heartbeat);

        Task sending = SendFramesAsync(stream, sendCipher, session.Token);
        Task receiving = ReceiveFramesAsync(stream, receiveCipher, session.Token);
        await Task.WhenAny(sending, receiving);
        session.Cancel();
        await Task.WhenAll(sending, receiving);
    }

    private void DiscardUnsentMessages()
    {
        while (outgoing.Reader.TryRead(out _))
        {
        }
    }

    private async Task SendFramesAsync(NetworkStream stream, AesGcm cipher, CancellationToken cancellation)
    {
        ulong counter = 0;
        var batch = new List<byte>();

        while (await outgoing.Reader.WaitToReadAsync(cancellation))
        {
            batch.Clear();

            while (batch.Count < MaximumBatchBytes && outgoing.Reader.TryRead(out byte[]? message))
            {
                batch.AddRange(message);
            }

            counter++;
            await stream.WriteAsync(EncryptFrame(batch.ToArray(), counter, cipher), cancellation);
        }
    }

    private async Task ReceiveFramesAsync(NetworkStream stream, AesGcm cipher, CancellationToken cancellation)
    {
        ulong counter = 0;
        byte[] lengthPrefix = new byte[LengthPrefixBytes];

        while (true)
        {
            using var silenceTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            silenceTimeout.CancelAfter(SilenceTimeoutMilliseconds);
            await stream.ReadExactlyAsync(lengthPrefix, silenceTimeout.Token);

            int encryptedLength = BinaryPrimitives.ReadUInt16BigEndian(lengthPrefix);
            if (encryptedLength <= Protocol.TagLength)
            {
                throw new IOException("The Mac sent a frame that is too short.");
            }

            byte[] encrypted = new byte[encryptedLength];
            await stream.ReadExactlyAsync(encrypted, silenceTimeout.Token);
            counter++;
            HandleMessage(DecryptFrame(encrypted, counter, cipher));
        }
    }

    private void HandleMessage(byte[] message)
    {
        switch (message)
        {
            case [InputMessages.StatusType, byte isAllowed]:
                state = isAllowed == 1 ? InputLinkState.Ready : InputLinkState.NeedsPermissionOnMac;
                outgoing.Writer.TryWrite(InputMessages.Heartbeat);
                break;
            case [InputMessages.ControlReturnedType, _, _]:
                ControlReturned?.Invoke(BinaryPrimitives.ReadUInt16BigEndian(message.AsSpan(1)));
                break;
            case [InputMessages.TextFromMacType, byte isLastPart, ..]:
                CollectText(message.AsSpan(2), isLastPart == 1);
                break;
        }
    }

    private void CollectText(ReadOnlySpan<byte> part, bool isLastPart)
    {
        if (incomingText.Count + part.Length > InputMessages.MaximumTextBytes)
        {
            throw new IOException("The Mac sent more text than allowed.");
        }

        incomingText.AddRange(part);

        if (isLastPart)
        {
            string text = Encoding.UTF8.GetString(incomingText.ToArray());
            incomingText.Clear();
            ClipboardReceived?.Invoke(text.Replace("\r\n", "\n").Replace("\n", "\r\n"));
        }
    }

    private static byte[] EncryptFrame(byte[] content, ulong counter, AesGcm cipher)
    {
        int encryptedLength = content.Length + Protocol.TagLength;
        byte[] frame = new byte[LengthPrefixBytes + encryptedLength];
        BinaryPrimitives.WriteUInt16BigEndian(frame, (ushort)encryptedLength);
        Span<byte> ciphertext = frame.AsSpan(LengthPrefixBytes, content.Length);
        Span<byte> tag = frame.AsSpan(LengthPrefixBytes + content.Length);
        cipher.Encrypt(Protocol.BuildGcmNonce(counter), content, ciphertext, tag);
        return frame;
    }

    private static byte[] DecryptFrame(byte[] encrypted, ulong counter, AesGcm cipher)
    {
        byte[] content = new byte[encrypted.Length - Protocol.TagLength];
        ReadOnlySpan<byte> ciphertext = encrypted.AsSpan(0, content.Length);
        ReadOnlySpan<byte> tag = encrypted.AsSpan(content.Length);
        cipher.Decrypt(Protocol.BuildGcmNonce(counter), ciphertext, tag, content);
        return content;
    }
}
