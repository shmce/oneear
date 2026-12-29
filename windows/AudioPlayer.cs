using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace OneEar;

/// <summary>Plays received sound on the current Windows output device and follows changes to it.</summary>
internal sealed class AudioPlayer(IWaveProvider source) : IDisposable
{
    private const int OutputLatencyMilliseconds = 20;

    private readonly MMDeviceEnumerator deviceEnumerator = new();
    private WasapiOut? output;
    private string? outputDeviceId;

    /// <summary>Call regularly while connected. Restarts playback after an output device changes or fails.</summary>
    public void EnsurePlaying()
    {
        if (!deviceEnumerator.HasDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia))
        {
            Stop();
            return;
        }

        MMDevice device = deviceEnumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);

        if (output?.PlaybackState == PlaybackState.Playing && device.ID == outputDeviceId)
        {
            device.Dispose();
            return;
        }

        Stop();
        output = new WasapiOut(device, AudioClientShareMode.Shared, useEventSync: true, OutputLatencyMilliseconds);
        output.Init(source);
        output.Play();
        outputDeviceId = device.ID;
    }

    public void Stop()
    {
        output?.Dispose();
        output = null;
        outputDeviceId = null;
    }

    public void Dispose()
    {
        Stop();
        deviceEnumerator.Dispose();
    }
}
