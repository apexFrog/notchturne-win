using System.Runtime.InteropServices;

namespace NotchturneWin.Services;

/// <summary>
/// Zero-dependency real-time system audio spectrum analyzer via Windows WASAPI Loopback + Radix-2 FFT.
/// Captures desktop audio playback without requiring a microphone and automatically pauses capture when idle.
/// </summary>
public sealed class AudioSpectrumService : IDisposable
{
    public const int BandCount = 32;
    private const int FftSize = 1024;
    private const int FftBits = 10;

    private const int CLSCTX_ALL = 23;
    private const int ERender = 0;
    private const int EMultimedia = 1;
    private const int AUDCLNT_SHAREMODE_SHARED = 0;
    private const uint AUDCLNT_STREAMFLAGS_LOOPBACK = 0x00020000;
    private const uint AUDCLNT_BUFFERFLAGS_SILENT = 0x2;

    private static readonly Guid IID_IAudioClient = new("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2");
    private static readonly Guid IID_IAudioCaptureClient = new("C8ADBD64-E71E-48a0-A4DE-185C395CD317");
    private static readonly Guid KSDATAFORMAT_SUBTYPE_IEEE_FLOAT = new("00000003-0000-0010-8000-00aa00389b71");
    private static readonly Guid KSDATAFORMAT_SUBTYPE_PCM = new("00000001-0000-0010-8000-00aa00389b71");

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumeratorCom { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int dwStateMask, out IntPtr ppDevices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice ppEndpoint);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
    }

    [ComImport, Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioClient
    {
        [PreserveSig] int Initialize(int shareMode, uint streamFlags, long hnsBufferDuration, long hnsPeriodicity, IntPtr pFormat, IntPtr audioSessionGuid);
        [PreserveSig] int GetBufferSize(out uint pNumBufferFrames);
        [PreserveSig] int GetStreamLatency(out long phnsLatency);
        [PreserveSig] int GetCurrentPadding(out uint pNumPaddingFrames);
        [PreserveSig] int IsFormatSupported(int shareMode, IntPtr pFormat, out IntPtr ppClosestMatch);
        [PreserveSig] int GetMixFormat(out IntPtr ppDeviceFormat);
        [PreserveSig] int GetDevicePeriod(out long phnsDefaultDevicePeriod, out long phnsMinimumDevicePeriod);
        [PreserveSig] int Start();
        [PreserveSig] int Stop();
        [PreserveSig] int Reset();
        [PreserveSig] int SetEventHandle(IntPtr eventHandle);
        [PreserveSig] int GetService(ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object ppv);
    }

    [ComImport, Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioCaptureClient
    {
        [PreserveSig] int GetBuffer(out IntPtr ppData, out uint pNumFramesToRead, out uint pdwFlags, out ulong pu64DevicePosition, out ulong pu64QPCPosition);
        [PreserveSig] int ReleaseBuffer(uint numFramesRead);
        [PreserveSig] int GetNextPacketSize(out uint pNumFramesInNextPacket);
    }

    private readonly object _sync = new();
    private readonly float[] _ring = new float[FftSize];
    private int _ringPos;
    private float[] _floatScratch = new float[4096];
    private short[] _shortScratch = new short[4096];
    private readonly float[] _hann = new float[FftSize];
    private readonly float[] _re = new float[FftSize];
    private readonly float[] _im = new float[FftSize];

    private readonly float[] _smoothBands = new float[BandCount];
    private readonly float[] _publicBands = new float[BandCount];
    private float _publicBass;
    private float _publicMid;
    private float _publicOverall;
    private float _autoGain = 1.0f;
    private long _lastSignalTicks;

    private volatile bool _disposed;
    private volatile bool _wantCapture;
    private volatile float _sensitivity = 1.2f;
    private readonly ManualResetEventSlim _wakeEvent = new(false);
    private readonly Thread _worker;

    public AudioSpectrumService()
    {
        for (int i = 0; i < FftSize; i++)
            _hann[i] = 0.5f * (1f - MathF.Cos(2f * MathF.PI * i / (FftSize - 1)));

        _worker = new Thread(CaptureLoop)
        {
            Name = "NotchturneAudioFFT",
            IsBackground = true,
            Priority = ThreadPriority.BelowNormal
        };
        _worker.SetApartmentState(ApartmentState.MTA);
        _worker.Start();
    }

    public double Sensitivity
    {
        get => _sensitivity;
        set => _sensitivity = (float)Math.Clamp(value, 0.4, 2.5);
    }

    public void SetCaptureDesired(bool desired)
    {
        if (_disposed) return;
        bool prev = _wantCapture;
        _wantCapture = desired;
        if (desired && !prev)
            _wakeEvent.Set();
    }

    public bool CopySpectrum(float[] dest32, out float bass, out float mid, out float overall)
    {
        lock (_sync)
        {
            int n = Math.Min(dest32.Length, BandCount);
            Array.Copy(_publicBands, dest32, n);
            bass = _publicBass;
            mid = _publicMid;
            overall = _publicOverall;
            return (DateTime.UtcNow.Ticks - _lastSignalTicks) < TimeSpan.TicksPerMillisecond * 450;
        }
    }

    private void CaptureLoop()
    {
        while (!_disposed)
        {
            if (!_wantCapture)
            {
                DecayToZero();
                _wakeEvent.Reset();
                _wakeEvent.Wait(180);
                continue;
            }

            RunSessionUntilStoppedOrError();

            if (!_disposed && _wantCapture)
                Thread.Sleep(350); // Backoff before retrying after audio device switch
        }
    }

    private void RunSessionUntilStoppedOrError()
    {
        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? device = null;
        IAudioClient? client = null;
        IAudioCaptureClient? capture = null;
        IntPtr fmtPtr = IntPtr.Zero;

        try
        {
            enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
            int hr = enumerator.GetDefaultAudioEndpoint(ERender, EMultimedia, out device);
            if (hr < 0 || device == null) return;

            var iidClient = IID_IAudioClient;
            hr = device.Activate(ref iidClient, CLSCTX_ALL, IntPtr.Zero, out var clientObj);
            if (hr < 0 || clientObj is not IAudioClient ac) return;
            client = ac;

            hr = client.GetMixFormat(out fmtPtr);
            if (hr < 0 || fmtPtr == IntPtr.Zero) return;

            ushort formatTag = (ushort)Marshal.ReadInt16(fmtPtr, 0);
            ushort channels = (ushort)Marshal.ReadInt16(fmtPtr, 2);
            uint sampleRate = (uint)Marshal.ReadInt32(fmtPtr, 4);
            ushort bitsPerSample = (ushort)Marshal.ReadInt16(fmtPtr, 14);
            ushort cbSize = (ushort)Marshal.ReadInt16(fmtPtr, 16);

            bool isFloat = formatTag == 3;
            bool isPcm16 = formatTag == 1 && bitsPerSample == 16;
            if (formatTag == 0xFFFE && cbSize >= 22)
            {
                byte[] guidBytes = new byte[16];
                Marshal.Copy(IntPtr.Add(fmtPtr, 24), guidBytes, 0, 16);
                var sub = new Guid(guidBytes);
                isFloat = sub == KSDATAFORMAT_SUBTYPE_IEEE_FLOAT && bitsPerSample == 32;
                isPcm16 = sub == KSDATAFORMAT_SUBTYPE_PCM && bitsPerSample == 16;
            }

            if ((!isFloat && !isPcm16) || channels == 0 || sampleRate < 8000)
                return;

            // 50ms shared-mode loopback buffer
            long hnsDuration = 500_000;
            hr = client.Initialize(AUDCLNT_SHAREMODE_SHARED, AUDCLNT_STREAMFLAGS_LOOPBACK, hnsDuration, 0, fmtPtr, IntPtr.Zero);
            if (hr < 0) return;

            var iidCapture = IID_IAudioCaptureClient;
            hr = client.GetService(ref iidCapture, out var capObj);
            if (hr < 0 || capObj is not IAudioCaptureClient cc) return;
            capture = cc;

            hr = client.Start();
            if (hr < 0) return;

            int[] bandStart = new int[BandCount];
            int[] bandEnd = new int[BandCount];
            PrecomputeLogBands(sampleRate, bandStart, bandEnd);

            long lastFftTicks = 0;

            while (!_disposed && _wantCapture)
            {
                bool gotAudio = false;
                bool hadNonSilent = false;

                while (true)
                {
                    hr = capture.GetNextPacketSize(out uint packetFrames);
                    if (hr < 0) return; // Device invalidated / disconnected
                    if (packetFrames == 0) break;

                    hr = capture.GetBuffer(out IntPtr dataPtr, out uint numFrames, out uint flags, out _, out _);
                    if (hr < 0) return;

                    try
                    {
                        bool silent = (flags & AUDCLNT_BUFFERFLAGS_SILENT) != 0 || dataPtr == IntPtr.Zero;
                        if (silent)
                        {
                            for (int f = 0; f < numFrames; f++)
                            {
                                _ring[_ringPos] = 0f;
                                _ringPos = (_ringPos + 1) & (FftSize - 1);
                            }
                        }
                        else if (isFloat)
                        {
                            float peak = ReadFloatFrames(dataPtr, (int)numFrames, channels);
                            if (peak > 0.0004f) hadNonSilent = true;
                        }
                        else
                        {
                            float peak = ReadPcm16Frames(dataPtr, (int)numFrames, channels);
                            if (peak > 0.0004f) hadNonSilent = true;
                        }
                        gotAudio = true;
                    }
                    finally
                    {
                        capture.ReleaseBuffer(numFrames);
                    }
                }

                long now = DateTime.UtcNow.Ticks;
                if (now - lastFftTicks >= TimeSpan.TicksPerMillisecond * 25) // ~40 Hz spectrum updates
                {
                    lastFftTicks = now;
                    if (gotAudio && hadNonSilent)
                    {
                        ComputeSpectrum(bandStart, bandEnd, now);
                    }
                    else
                    {
                        // Gentle decay during brief silent packets
                        DecayStep(0.82f);
                    }
                }

                Thread.Sleep(15);
            }

            client.Stop();
        }
        catch
        {
            // Swallow transient COM/audio device errors and retry smoothly
        }
        finally
        {
            if (fmtPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(fmtPtr);
            if (capture != null) Marshal.ReleaseComObject(capture);
            if (client != null) Marshal.ReleaseComObject(client);
            if (device != null) Marshal.ReleaseComObject(device);
            if (enumerator != null) Marshal.ReleaseComObject(enumerator);
        }
    }

    private float ReadFloatFrames(IntPtr dataPtr, int numFrames, int channels)
    {
        int totalSamples = numFrames * channels;
        if (_floatScratch.Length < totalSamples)
            _floatScratch = new float[totalSamples];

        Marshal.Copy(dataPtr, _floatScratch, 0, totalSamples);
        float invCh = 1f / channels;
        float peak = 0f;

        for (int f = 0; f < numFrames; f++)
        {
            float sum = 0f;
            int baseIdx = f * channels;
            for (int c = 0; c < channels; c++)
                sum += _floatScratch[baseIdx + c];

            float mono = sum * invCh;
            float abs = MathF.Abs(mono);
            if (abs > peak) peak = abs;

            _ring[_ringPos] = mono;
            _ringPos = (_ringPos + 1) & (FftSize - 1);
        }

        return peak;
    }

    private float ReadPcm16Frames(IntPtr dataPtr, int numFrames, int channels)
    {
        int totalSamples = numFrames * channels;
        if (_shortScratch.Length < totalSamples)
            _shortScratch = new short[totalSamples];

        Marshal.Copy(dataPtr, _shortScratch, 0, totalSamples);
        float invScale = 1f / (32768f * channels);
        float peak = 0f;

        for (int f = 0; f < numFrames; f++)
        {
            float sum = 0f;
            int baseIdx = f * channels;
            for (int c = 0; c < channels; c++)
                sum += _shortScratch[baseIdx + c];

            float mono = sum * invScale;
            float abs = MathF.Abs(mono);
            if (abs > peak) peak = abs;

            _ring[_ringPos] = mono;
            _ringPos = (_ringPos + 1) & (FftSize - 1);
        }

        return peak;
    }

    private static void PrecomputeLogBands(uint sampleRate, int[] start, int[] end)
    {
        double minFreq = 38.0;
        double maxFreq = Math.Min(14500.0, sampleRate * 0.45);
        double binHz = sampleRate / (double)FftSize;
        int maxBin = FftSize / 2 - 1;

        for (int b = 0; b < BandCount; b++)
        {
            double f0 = minFreq * Math.Pow(maxFreq / minFreq, b / (double)BandCount);
            double f1 = minFreq * Math.Pow(maxFreq / minFreq, (b + 1) / (double)BandCount);
            int i0 = Math.Clamp((int)Math.Floor(f0 / binHz), 1, maxBin);
            int i1 = Math.Clamp((int)Math.Ceiling(f1 / binHz), i0, maxBin);
            start[b] = i0;
            end[b] = i1;
        }
    }

    private void ComputeSpectrum(int[] bandStart, int[] bandEnd, long nowTicks)
    {
        // Copy ring buffer in chronological order with Hann window
        int p = _ringPos;
        for (int i = 0; i < FftSize; i++)
        {
            _re[i] = _ring[p] * _hann[i];
            _im[i] = 0f;
            p = (p + 1) & (FftSize - 1);
        }

        FftInPlace(_re, _im);

        float sens = _sensitivity;
        float frameMax = 0f;
        float bassSum = 0f;
        float midSum = 0f;
        float totalSum = 0f;

        Span<float> rawBands = stackalloc float[BandCount];

        for (int b = 0; b < BandCount; b++)
        {
            int i0 = bandStart[b];
            int i1 = bandEnd[b];
            float magSum = 0f;
            float magPeak = 0f;
            int count = 0;

            for (int k = i0; k <= i1; k++)
            {
                float mag = MathF.Sqrt(_re[k] * _re[k] + _im[k] * _im[k]) / (FftSize * 0.25f);
                magSum += mag;
                if (mag > magPeak) magPeak = mag;
                count++;
            }

            float avg = count > 0 ? magSum / count : 0f;
            float energy = avg * 0.55f + magPeak * 0.45f;

            // Gentle perceptual tilt so highs & vocals look as lively as sub-bass
            float tilt = 0.78f + (b / (float)(BandCount - 1)) * 1.45f;
            float shaped = MathF.Log10(1f + energy * 18f * tilt) / 1.28f;
            rawBands[b] = shaped;
            if (shaped > frameMax) frameMax = shaped;
        }

        // Smooth dynamic auto-gain so both quiet acoustic tracks and loud EDM feel responsive
        float targetGain = frameMax > 0.04f ? Math.Clamp(0.82f / frameMax, 0.55f, 2.35f) : 1.0f;
        _autoGain += (targetGain - _autoGain) * (targetGain < _autoGain ? 0.14f : 0.025f);

        for (int b = 0; b < BandCount; b++)
        {
            float val = Math.Clamp(rawBands[b] * _autoGain * sens, 0f, 1f);
            // Snappy attack, musical release
            float prev = _smoothBands[b];
            float coeff = val > prev ? 0.52f : 0.24f;
            float next = prev + (val - prev) * coeff;
            _smoothBands[b] = next;

            if (b < 6) bassSum += next;
            else if (b < 18) midSum += next;
            totalSum += next;
        }

        // Subtle 3-tap spatial smoothing so adjacent bars flow cleanly
        lock (_sync)
        {
            for (int b = 0; b < BandCount; b++)
            {
                float left = b > 0 ? _smoothBands[b - 1] : _smoothBands[b];
                float right = b < BandCount - 1 ? _smoothBands[b + 1] : _smoothBands[b];
                _publicBands[b] = _smoothBands[b] * 0.72f + (left + right) * 0.14f;
            }
            _publicBass = Math.Clamp(bassSum / 6f, 0f, 1f);
            _publicMid = Math.Clamp(midSum / 12f, 0f, 1f);
            _publicOverall = Math.Clamp(totalSum / BandCount, 0f, 1f);
            if (_publicOverall > 0.015f)
                _lastSignalTicks = nowTicks;
        }
    }

    private void DecayStep(float factor)
    {
        lock (_sync)
        {
            float sum = 0f;
            for (int b = 0; b < BandCount; b++)
            {
                _smoothBands[b] *= factor;
                if (_smoothBands[b] < 0.002f) _smoothBands[b] = 0f;
                _publicBands[b] = _smoothBands[b];
                sum += _smoothBands[b];
            }
            _publicBass *= factor;
            _publicMid *= factor;
            _publicOverall = sum / BandCount;
        }
    }

    private void DecayToZero()
    {
        lock (_sync)
        {
            Array.Clear(_smoothBands);
            Array.Clear(_publicBands);
            _publicBass = 0f;
            _publicMid = 0f;
            _publicOverall = 0f;
        }
    }

    private static void FftInPlace(float[] re, float[] im)
    {
        // Bit-reversal permutation
        for (int i = 0; i < FftSize; i++)
        {
            int j = ReverseBits(i, FftBits);
            if (j > i)
            {
                (re[i], re[j]) = (re[j], re[i]);
                (im[i], im[j]) = (im[j], im[i]);
            }
        }

        for (int size = 2; size <= FftSize; size <<= 1)
        {
            int half = size >> 1;
            float angleStep = -2f * MathF.PI / size;
            float wStepRe = MathF.Cos(angleStep);
            float wStepIm = MathF.Sin(angleStep);

            for (int start = 0; start < FftSize; start += size)
            {
                float wRe = 1f;
                float wIm = 0f;
                for (int k = 0; k < half; k++)
                {
                    int even = start + k;
                    int odd = even + half;

                    float tRe = wRe * re[odd] - wIm * im[odd];
                    float tIm = wRe * im[odd] + wIm * re[odd];

                    re[odd] = re[even] - tRe;
                    im[odd] = im[even] - tIm;
                    re[even] += tRe;
                    im[even] += tIm;

                    float nextWRe = wRe * wStepRe - wIm * wStepIm;
                    wIm = wRe * wStepIm + wIm * wStepRe;
                    wRe = nextWRe;
                }
            }
        }
    }

    private static int ReverseBits(int v, int bits)
    {
        int r = 0;
        for (int i = 0; i < bits; i++)
        {
            r = (r << 1) | (v & 1);
            v >>= 1;
        }
        return r;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _wantCapture = false;
        _wakeEvent.Set();
        try { _worker.Join(300); } catch { }
        _wakeEvent.Dispose();
    }
}
