using Android.Media;
using IPTalker.Mobile.Services;

namespace IPTalker.Mobile.Platforms.Android;

public sealed class AndroidAudioEngine : IMobileAudioEngine
{
    private const int SampleRate = 16000;
    private const int ChunkBytes = 1280; // 40ms @ 16kHz 16-bit mono

    private readonly object _sync = new();
    private AudioTrack? _audioTrack;
    private AudioRecord? _audioRecord;
    private CancellationTokenSource? _captureCts;
    private Task? _captureTask;
    private bool _isPlaying;
    private bool _isCapturing;
    private bool _disposed;

    public event Action<byte[]>? PcmCaptured;
    public event Action<string>? AudioError;

    public void StartPlayback()
    {
        lock (_sync)
        {
            if (_isPlaying)
                return;

            try
            {
                int minBuf = AudioTrack.GetMinBufferSize(SampleRate, ChannelOut.Mono, Encoding.Pcm16bit);
                int bufSize = Math.Max(minBuf, ChunkBytes * 4);

                var attrs = new AudioAttributes.Builder()!
                    .SetUsage(AudioUsageKind.VoiceCommunication)!
                    .SetContentType(AudioContentType.Speech)!
                    .Build()!;

                var format = new AudioFormat.Builder()!
                    .SetSampleRate(SampleRate)!
                    .SetEncoding(Encoding.Pcm16bit)!
                    .SetChannelMask(ChannelOut.Mono)!
                    .Build()!;

                _audioTrack = new AudioTrack.Builder()!
                    .SetAudioAttributes(attrs)!
                    .SetAudioFormat(format)!
                    .SetBufferSizeInBytes(bufSize)!
                    .SetTransferMode(AudioTrackMode.Stream)!
                    .Build();

                _audioTrack.Play();
                _isPlaying = true;
            }
            catch (Exception ex)
            {
                AudioError?.Invoke($"Android hoparlör başlatılamadı: {ex.Message}");
            }
        }
    }

    public void StopPlayback()
    {
        lock (_sync)
        {
            _isPlaying = false;
            try { _audioTrack?.Stop(); } catch { }
            try { _audioTrack?.Release(); _audioTrack?.Dispose(); } catch { }
            _audioTrack = null;
        }
    }

    public void EnqueuePcm16(byte[] pcm16Bytes)
    {
        if (pcm16Bytes.Length == 0)
            return;

        lock (_sync)
        {
            if (!_isPlaying || _audioTrack is null)
                return;

            try
            {
                _audioTrack.Write(pcm16Bytes, 0, pcm16Bytes.Length, WriteMode.NonBlocking);
            }
            catch
            {
            }
        }
    }

    public void StartCapture()
    {
        lock (_sync)
        {
            if (_isCapturing)
                return;

            try
            {
                int minBuf = AudioRecord.GetMinBufferSize(SampleRate, ChannelIn.Mono, Encoding.Pcm16bit);
                int bufSize = Math.Max(minBuf, ChunkBytes * 4);

                _audioRecord = new AudioRecord(AudioSource.Mic, SampleRate, ChannelIn.Mono, Encoding.Pcm16bit, bufSize);
                if (_audioRecord.State != State.Initialized)
                {
                    _audioRecord.Release();
                    _audioRecord.Dispose();
                    _audioRecord = null;
                    AudioError?.Invoke("Android mikrofon başlatılamadı.");
                    return;
                }

                _audioRecord.StartRecording();
                _isCapturing = true;
                _captureCts = new CancellationTokenSource();
                var ct = _captureCts.Token;
                _captureTask = Task.Run(() => CaptureLoop(ct), ct);
            }
            catch (Exception ex)
            {
                AudioError?.Invoke($"Android mikrofon hatası: {ex.Message}");
            }
        }
    }

    public void StopCapture()
    {
        lock (_sync)
        {
            if (!_isCapturing)
                return;
            _isCapturing = false;
            try { _captureCts?.Cancel(); } catch { }
            try { _audioRecord?.Stop(); } catch { }
            try { _audioRecord?.Release(); _audioRecord?.Dispose(); } catch { }
            _audioRecord = null;
            _captureCts?.Dispose();
            _captureCts = null;
        }
    }

    private void CaptureLoop(CancellationToken ct)
    {
        var buffer = new byte[ChunkBytes];
        while (!ct.IsCancellationRequested)
        {
            AudioRecord? rec;
            lock (_sync)
            {
                if (!_isCapturing || _audioRecord is null)
                    break;
                rec = _audioRecord;
            }

            try
            {
                int read = rec.Read(buffer, 0, buffer.Length);
                if (read > 0)
                {
                    var frame = new byte[read];
                    Buffer.BlockCopy(buffer, 0, frame, 0, read);
                    PcmCaptured?.Invoke(frame);
                }
            }
            catch
            {
                break;
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        StopCapture();
        StopPlayback();
    }
}
