namespace IPTalker.Mobile.Services;

/// <summary>
/// Platform audio engine abstraction for 16kHz 16-bit Mono PCM capture and playback.
/// </summary>
public interface IMobileAudioEngine : IDisposable
{
    event Action<byte[]>? PcmCaptured;
    event Action<string>? AudioError;

    void StartPlayback();
    void StopPlayback();
    void EnqueuePcm16(byte[] pcm16Bytes);

    void StartCapture();
    void StopCapture();
}
