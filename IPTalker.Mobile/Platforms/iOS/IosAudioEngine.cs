using System.Runtime.InteropServices;
using AVFoundation;
using Foundation;
using IPTalker.Mobile.Services;

namespace IPTalker.Mobile.Platforms.iOS;

public sealed class IosAudioEngine : IMobileAudioEngine
{
    private const int TargetSampleRate = 16000;
    private const int ChunkBytes = 1280; // 40ms @ 16kHz 16-bit mono

    private readonly object _sync = new();
    private readonly List<byte> _captureAccumulator = new(ChunkBytes * 2);

    private AVAudioEngine? _engine;
    private AVAudioPlayerNode? _playerNode;
    private AVAudioFormat? _monoFloat16kFormat;
    private AVAudioConverter? _inputConverter;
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
                ConfigureAudioSession();
                EnsureEngineStarted();
                _playerNode?.Play();
                _isPlaying = true;
            }
            catch (Exception ex)
            {
                AudioError?.Invoke($"iOS ses çıkışı başlatılamadı: {ex.Message}");
            }
        }
    }

    public void StopPlayback()
    {
        lock (_sync)
        {
            _isPlaying = false;
            try { _playerNode?.Stop(); } catch { }
        }
    }

    public void EnqueuePcm16(byte[] pcm16Bytes)
    {
        if (pcm16Bytes.Length < 2)
            return;

        lock (_sync)
        {
            if (!_isPlaying || _playerNode is null || _monoFloat16kFormat is null)
                return;

            int frameCount = pcm16Bytes.Length / 2;
            var floats = new float[frameCount];
            for (int i = 0; i < frameCount; i++)
            {
                short s = (short)(pcm16Bytes[i * 2] | (pcm16Bytes[i * 2 + 1] << 8));
                floats[i] = s / 32768f;
            }

            using var buffer = new AVAudioPcmBuffer(_monoFloat16kFormat, (uint)frameCount);
            buffer.FrameLength = (uint)frameCount;
            IntPtr channelDataPtr = Marshal.ReadIntPtr(buffer.FloatChannelData, 0);
            Marshal.Copy(floats, 0, channelDataPtr, frameCount);

            _playerNode.ScheduleBuffer(buffer, null);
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
                ConfigureAudioSession();
                EnsureEngineStarted();
                if (_engine is null || _monoFloat16kFormat is null)
                    return;

                var inputNode = _engine.InputNode;
                var hwFormat = inputNode.GetBusOutputFormat(0);
                _inputConverter?.Dispose();
                _inputConverter = new AVAudioConverter(hwFormat, _monoFloat16kFormat);

                _captureAccumulator.Clear();
                inputNode.RemoveTapOnBus(0);
                inputNode.InstallTapOnBus(0, 1024, hwFormat, (AVAudioPcmBuffer inBuffer, AVAudioTime _) =>
                {
                    ProcessCapturedBuffer(inBuffer, hwFormat);
                });

                if (!_engine.Running)
                    _engine.StartAndReturnError(out _);

                _isCapturing = true;
            }
            catch (Exception ex)
            {
                AudioError?.Invoke($"iOS mikrofon başlatılamadı: {ex.Message}");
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
            try { _engine?.InputNode.RemoveTapOnBus(0); } catch { }
            _captureAccumulator.Clear();
        }
    }

    private void ProcessCapturedBuffer(AVAudioPcmBuffer inBuffer, AVAudioFormat hwFormat)
    {
        if (!_isCapturing || _inputConverter is null || _monoFloat16kFormat is null || inBuffer.FrameLength == 0)
            return;

        uint outCapacity = (uint)Math.Ceiling(inBuffer.FrameLength * (TargetSampleRate / Math.Max(8000.0, hwFormat.SampleRate))) + 32;
        using var outBuffer = new AVAudioPcmBuffer(_monoFloat16kFormat, outCapacity);

        bool consumed = false;
        _inputConverter.ConvertToBuffer(outBuffer, out NSError? _, (uint _, out AVAudioConverterInputStatus status) =>
        {
            if (!consumed)
            {
                consumed = true;
                status = AVAudioConverterInputStatus.HaveData;
                return inBuffer;
            }
            status = AVAudioConverterInputStatus.NoDataNow;
            return null;
        });

        int frames = (int)outBuffer.FrameLength;
        if (frames <= 0)
            return;

        var floats = new float[frames];
        IntPtr channelPtr = Marshal.ReadIntPtr(outBuffer.FloatChannelData, 0);
        Marshal.Copy(channelPtr, floats, 0, frames);

        var chunkList = new List<byte[]>();
        lock (_sync)
        {
            for (int i = 0; i < frames; i++)
            {
                int val = (int)Math.Round(floats[i] * 32767f);
                short s = (short)Math.Clamp(val, short.MinValue, short.MaxValue);
                _captureAccumulator.Add((byte)(s & 0xFF));
                _captureAccumulator.Add((byte)((s >> 8) & 0xFF));
            }

            while (_captureAccumulator.Count >= ChunkBytes)
            {
                var chunk = _captureAccumulator.GetRange(0, ChunkBytes).ToArray();
                _captureAccumulator.RemoveRange(0, ChunkBytes);
                chunkList.Add(chunk);
            }
        }

        foreach (var chunk in chunkList)
        {
            PcmCaptured?.Invoke(chunk);
        }
    }

    private static void ConfigureAudioSession()
    {
        var session = AVAudioSession.SharedInstance();
        session.SetCategory(
            AVAudioSessionCategory.PlayAndRecord,
            AVAudioSessionCategoryOptions.DefaultToSpeaker | AVAudioSessionCategoryOptions.AllowBluetooth,
            out _);
        session.SetPreferredSampleRate(TargetSampleRate, out _);
        session.SetPreferredIOBufferDuration(0.04, out _);
        session.SetActive(true, out _);
    }

    private void EnsureEngineStarted()
    {
        if (_engine is not null)
        {
            if (!_engine.Running)
                _engine.StartAndReturnError(out _);
            return;
        }

        _monoFloat16kFormat = new AVAudioFormat(AVAudioCommonFormat.PCMFloat32, TargetSampleRate, 1, interleaved: false);
        _engine = new AVAudioEngine();
        _playerNode = new AVAudioPlayerNode();
        _engine.AttachNode(_playerNode);
        _engine.Connect(_playerNode, _engine.MainMixerNode, _monoFloat16kFormat);
        _engine.Prepare();
        _engine.StartAndReturnError(out NSError? err);
        if (err is not null)
            throw new InvalidOperationException(err.LocalizedDescription);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        StopCapture();
        StopPlayback();
        try { _inputConverter?.Dispose(); } catch { }
        try { _engine?.Stop(); _engine?.Dispose(); } catch { }
        try { _playerNode?.Dispose(); } catch { }
        try { _monoFloat16kFormat?.Dispose(); } catch { }
    }
}
