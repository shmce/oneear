using NAudio.Wave;

namespace OneEar;

/// <summary>
/// Holds a short reserve of sound so that uneven network delivery does not cause gaps.
/// The reserve grows each time the network briefly fails to keep up, and shrinks again while part of it goes unused.
/// </summary>
internal sealed class JitterBuffer : IWaveProvider
{
    private const int BytesPerMillisecond = Protocol.SampleRate * Protocol.BytesPerFrame / 1000;
    private const int CapacityBytes = 1000 * BytesPerMillisecond;
    private const int InitialReserveBytes = 40 * BytesPerMillisecond;
    private const int ReserveStepBytes = 20 * BytesPerMillisecond;
    private const int MaximumReserveBytes = 200 * BytesPerMillisecond;
    private const int ShrinkStepBytes = 10 * BytesPerMillisecond;
    private const int UnusedBytesBeforeShrinking = 2 * ShrinkStepBytes;
    private const int ShrinkCheckIntervalBytes = 30_000 * BytesPerMillisecond;
    private const int MaximumExcessBytes = 150 * BytesPerMillisecond;
    private const int DriftToleranceBytes = 15 * BytesPerMillisecond;
    private const int NetworkStallMilliseconds = 500;
    private const double AverageWeight = 1.0 / 64;

    private readonly object gate = new();
    private readonly byte[] ring = new byte[CapacityBytes];
    private int readPosition;
    private int availableBytes;
    private int reserveBytes = InitialReserveBytes;
    private double averageAvailableBytes;
    private int lowestAvailableBytes = int.MaxValue;
    private int bytesPlayedSinceShrinkCheck;
    private bool isFilling = true;
    private long? ranDryAt;

    public WaveFormat WaveFormat { get; } = new(Protocol.SampleRate, 16, 2);

    public int ReserveMilliseconds
    {
        get
        {
            lock (gate)
            {
                return reserveBytes / BytesPerMillisecond;
            }
        }
    }

    public void Reset()
    {
        lock (gate)
        {
            readPosition = 0;
            availableBytes = 0;
            reserveBytes = InitialReserveBytes;
            isFilling = true;
            ranDryAt = null;
            RestartShrinkCheck();
        }
    }

    public void Write(ReadOnlySpan<byte> samples)
    {
        lock (gate)
        {
            GrowReserveAfterNetworkStall();

            int writePosition = (readPosition + availableBytes) % CapacityBytes;
            int firstPart = Math.Min(samples.Length, CapacityBytes - writePosition);
            samples[..firstPart].CopyTo(ring.AsSpan(writePosition));
            samples[firstPart..].CopyTo(ring);
            availableBytes += samples.Length;

            if (availableBytes > reserveBytes + MaximumExcessBytes)
            {
                Skip(availableBytes - reserveBytes);
                averageAvailableBytes = availableBytes;
            }
        }
    }

    public int Read(byte[] buffer, int offset, int count)
    {
        lock (gate)
        {
            Span<byte> output = buffer.AsSpan(offset, count);
            output.Clear();

            if (isFilling && availableBytes < reserveBytes)
            {
                return count;
            }

            if (isFilling)
            {
                isFilling = false;
                averageAvailableBytes = reserveBytes;
            }

            int bytesToRead = Math.Min(count, availableBytes);
            int firstPart = Math.Min(bytesToRead, CapacityBytes - readPosition);
            ring.AsSpan(readPosition, firstPart).CopyTo(output);
            ring.AsSpan(0, bytesToRead - firstPart).CopyTo(output[firstPart..]);
            Skip(bytesToRead);

            if (bytesToRead < count)
            {
                isFilling = true;
                ranDryAt = Environment.TickCount64;
                RestartShrinkCheck();
            }
            else
            {
                CorrectClockDrift();
                ShrinkUnusedReserve(count);
            }

            return count;
        }
    }

    private void GrowReserveAfterNetworkStall()
    {
        // A long gap means the Mac stopped sending on purpose, so only short gaps count as network trouble.
        if (ranDryAt is long dryTime && Environment.TickCount64 - dryTime < NetworkStallMilliseconds)
        {
            reserveBytes = Math.Min(reserveBytes + ReserveStepBytes, MaximumReserveBytes);
        }

        ranDryAt = null;
    }

    /// <summary>
    /// Lowers the delay when even the worst moment of the last 30 seconds left sound to spare.
    /// The clock drift correction then removes the extra sound gradually.
    /// </summary>
    private void ShrinkUnusedReserve(int bytesPlayed)
    {
        lowestAvailableBytes = Math.Min(lowestAvailableBytes, availableBytes);
        bytesPlayedSinceShrinkCheck += bytesPlayed;

        if (bytesPlayedSinceShrinkCheck < ShrinkCheckIntervalBytes)
        {
            return;
        }

        if (lowestAvailableBytes > UnusedBytesBeforeShrinking)
        {
            reserveBytes = Math.Max(reserveBytes - ShrinkStepBytes, InitialReserveBytes);
        }

        RestartShrinkCheck();
    }

    private void RestartShrinkCheck()
    {
        lowestAvailableBytes = int.MaxValue;
        bytesPlayedSinceShrinkCheck = 0;
    }

    /// <summary>
    /// The two computers' audio clocks run at very slightly different speeds. Skipping or repeating
    /// a single frame now and then keeps the delay steady without an audible jump.
    /// </summary>
    private void CorrectClockDrift()
    {
        averageAvailableBytes += (availableBytes - averageAvailableBytes) * AverageWeight;

        if (averageAvailableBytes > reserveBytes + DriftToleranceBytes && availableBytes >= Protocol.BytesPerFrame)
        {
            Skip(Protocol.BytesPerFrame);
        }
        else if (averageAvailableBytes < reserveBytes - DriftToleranceBytes)
        {
            readPosition = (readPosition - Protocol.BytesPerFrame + CapacityBytes) % CapacityBytes;
            availableBytes += Protocol.BytesPerFrame;
        }
    }

    private void Skip(int byteCount)
    {
        readPosition = (readPosition + byteCount) % CapacityBytes;
        availableBytes -= byteCount;
    }
}
