using System.Diagnostics;
using NAudio.CoreAudioApi;
using NAudio.Dsp;
using NAudio.Wave;
using NulKastDeck.Audio.Dsp;

namespace NulKastDeck.Audio;

public class AudioAnalysisSnapshot
{
    public const int WaterfallRows = 42;
    public const int BinCount = 128;

    public float[] RawSpectrum { get; init; } = new float[BinCount];
    public float[] PostEqSpectrum { get; init; } = new float[BinCount];
    public float[] SmoothedSpectrum { get; init; } = new float[BinCount];
    public float[] SideSpectrum { get; init; } = new float[BinCount];
    public float[] PeakHoldSpectrum { get; init; } = new float[BinCount];
    public double[] BinFrequencies { get; init; } = new double[BinCount];

    // Rolling 2D Waterfall Spectrogram History [row 0 = newest, row WaterfallRows-1 = oldest]
    public float[,] WaterfallHistory { get; init; } = new float[WaterfallRows, BinCount];

    public float[] WaveformLeft { get; init; } = new float[512];
    public float[] WaveformRight { get; init; } = new float[512];

    public float LeftRms { get; set; }
    public float RightRms { get; set; }
    public float LeftPeak { get; set; }
    public float RightPeak { get; set; }

    public float BassEnergy { get; set; }
    public float MidEnergy { get; set; }
    public float HighEnergy { get; set; }
    public float BeatPulse { get; set; }
    public bool IsBeatFrame { get; set; }

    // Dominant Pitch & Peak Frequency Callout
    public int DominantBinIndex { get; set; }
    public double DominantFrequencyHz { get; set; }
    public float DominantLevel { get; set; }
    public string DominantMusicalNote { get; set; } = "--";

    // 12-Semitone Chromagram (0=C, 1=C#, 2=D, ..., 11=B)
    public float[] Chroma { get; init; } = new float[12];
    public string DetectedChordLabel { get; set; } = "";

    // 3-Band Spectral Flux Onsets (Kick / Snare / Hi-Hat)
    public float KickPulse { get; set; }
    public bool IsKickFrame { get; set; }
    public float SnarePulse { get; set; }
    public bool IsSnareFrame { get; set; }
    public float HatPulse { get; set; }
    public bool IsHatFrame { get; set; }

    // Timbral & Spatial Descriptors
    public float SpectralCentroid { get; set; } // 0 = dark sub-heavy, 1 = bright crystalline
    public float StereoWidth { get; set; }      // 0 = pure mono, 1 = ultra-wide stereo
    public float HarmonicModeM { get; set; } = 3f;
    public float HarmonicModeN { get; set; } = 5f;
}

public class AudioAnalysisEngine : IDisposable
{
    private const int FftLength = 4096; // 2^12
    private const int FftM = 12;
    private const int NumBins = AudioAnalysisSnapshot.BinCount;
    private const int WaveLength = 512;

    private static readonly string[] NoteNames =
        { "C", "C#", "D", "D#", "E", "F", "F#", "G", "G#", "A", "A#", "B" };

    private readonly BiquadEqChain _eqChain;
    private readonly Complex[] _fftMidBuffer = new Complex[FftLength];
    private readonly Complex[] _fftSideBuffer = new Complex[FftLength];
    private readonly float[] _ringLeft = new float[FftLength];
    private readonly float[] _ringRight = new float[FftLength];
    private readonly float[] _window = new float[FftLength];
    private readonly double[] _binFreqs = new double[NumBins];
    private readonly object _dataLock = new();

    private WasapiLoopbackCapture? _loopback;
    private Process? _linuxParecProc;
    private CancellationTokenSource? _linuxCaptureCts;
    private int _ringWritePos;
    private int _sampleRate = 48000;

    // Live computed buffers
    private readonly float[] _latestRawBins = new float[NumBins];
    private readonly float[] _latestPostEqBins = new float[NumBins];
    private readonly float[] _smoothedBins = new float[NumBins];
    private readonly float[] _smoothedSideBins = new float[NumBins];
    private readonly float[] _peakBins = new float[NumBins];
    private readonly float[] _waveL = new float[WaveLength];
    private readonly float[] _waveR = new float[WaveLength];

    private float _leftRms, _rightRms, _leftPeak, _rightPeak;
    private float _bassEnergy, _midEnergy, _highEnergy;
    private float _rollingBassAvg = 0.05f;
    private float _beatPulse;
    private DateTime _lastBeatTime = DateTime.MinValue;
    private double _smoothedDomFreq = 100.0;

    // Extended musical & transient analysis state
    private readonly float[] _prevLinearBins = new float[NumBins];
    private readonly float[] _smoothedChroma = new float[12];
    private readonly float[] _rawChroma = new float[12];
    private float _rollingKickFlux = 0.02f;
    private float _rollingSnareFlux = 0.02f;
    private float _rollingHatFlux = 0.02f;
    private float _prevRawSub;
    private float _slowRawSub = 0.005f;
    private float _kickPulse, _snarePulse, _hatPulse;
    private DateTime _lastKickTime = DateTime.MinValue;
    private DateTime _lastSnareTime = DateTime.MinValue;
    private DateTime _lastHatTime = DateTime.MinValue;
    private float _smoothedCentroid = 0.35f;
    private float _smoothedStereoWidth = 0.25f;
    private float _harmonicModeM = 3.0f;
    private float _harmonicModeN = 5.0f;

    // Precomputed FFT bin index & Chromagram LUTs (rebuilt only when sample rate changes)
    private int _cachedLutSampleRate = -1;
    private readonly int[] _binIdxLow = new int[NumBins];
    private readonly int[] _binIdxHigh = new int[NumBins];
    private readonly int[] _chromaBinP0 = new int[NumBins];
    private readonly int[] _chromaBinP1 = new int[NumBins];
    private readonly float[] _chromaWeight0 = new float[NumBins];
    private readonly float[] _chromaWeight1 = new float[NumBins];
    private readonly bool[] _binInChroma = new bool[NumBins];

    public AudioAnalysisEngine(BiquadEqChain eqChain)
    {
        _eqChain = eqChain;

        for (int i = 0; i < FftLength; i++)
        {
            _window[i] = (float)(0.5 * (1.0 - Math.Cos(2.0 * Math.PI * i / (FftLength - 1))));
        }

        double minLog = Math.Log10(22.0);
        double maxLog = Math.Log10(19500.0);
        for (int b = 0; b < NumBins; b++)
        {
            double t = (double)b / (NumBins - 1);
            _binFreqs[b] = Math.Pow(10.0, minLog + t * (maxLog - minLog));
        }
    }

    public int SampleRate => _sampleRate;
    public double[] BinFrequencies => _binFreqs;
    public bool ApplyEqToVisuals { get; set; } = true;

    public static string FrequencyToMusicalNote(double freqHz)
    {
        if (freqHz < 16.0 || double.IsNaN(freqHz) || double.IsInfinity(freqHz))
            return "--";

        double midi = 69.0 + 12.0 * Math.Log2(freqHz / 440.0);
        int midiRounded = (int)Math.Round(midi);
        if (midiRounded < 12 || midiRounded > 127)
            return "--";

        int noteIdx = ((midiRounded % 12) + 12) % 12;
        int octave = (midiRounded / 12) - 1;
        return $"{NoteNames[noteIdx]}{octave}";
    }

    public void StartLoopback(MMDevice? device = null)
    {
        StopLoopback();

        if (!OperatingSystem.IsWindows())
        {
            StartLinuxLoopback(null);
            return;
        }

        try
        {
            _loopback = device != null
                ? new WasapiLoopbackCapture(device)
                : new WasapiLoopbackCapture();

            _sampleRate = _loopback.WaveFormat.SampleRate;
            _loopback.DataAvailable += OnDataAvailable;
            _loopback.StartRecording();
        }
        catch { }
    }

    public void StartLinuxLoopback(string? monitorSourceName = null)
    {
        StopLoopback();
        if (!OperatingSystem.IsLinux())
            return;

        string source = string.IsNullOrWhiteSpace(monitorSourceName)
            ? "@DEFAULT_MONITOR@"
            : (monitorSourceName.EndsWith(".monitor", StringComparison.Ordinal) || monitorSourceName.StartsWith("@", StringComparison.Ordinal)
                ? monitorSourceName
                : monitorSourceName + ".monitor");

        var cts = new CancellationTokenSource();
        _linuxCaptureCts = cts;

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "parec",
                Arguments = $"--format=float32le --rate=48000 --channels=2 --latency-msec=20 -d {source}",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            var proc = Process.Start(psi);
            if (proc == null)
                return;

            _linuxParecProc = proc;
            _sampleRate = 48000;

            _ = Task.Run(() =>
            {
                byte[] buf = new byte[4096];
                float[] samples = new float[1024];
                var stream = proc.StandardOutput.BaseStream;
                try
                {
                    while (!cts.IsCancellationRequested && !proc.HasExited)
                    {
                        int read = stream.Read(buf, 0, buf.Length);
                        if (read <= 0) break;
                        int floatCount = (read / 8) * 2; // stereo float32 frames
                        if (floatCount <= 0) continue;
                        Buffer.BlockCopy(buf, 0, samples, 0, floatCount * 4);
                        FeedInterleavedStereo(samples, floatCount, 48000);
                    }
                }
                catch { }
            }, cts.Token);
        }
        catch { }
    }

    public void FeedInterleavedStereo(float[] interleavedStereo, int floatCount, int sampleRate)
    {
        int frameCount = floatCount / 2;
        if (frameCount <= 0) return;

        _sampleRate = sampleRate;
        float sumSqL = 0f, sumSqR = 0f;
        float maxL = 0f, maxR = 0f;

        lock (_dataLock)
        {
            for (int f = 0; f < frameCount; f++)
            {
                float l = interleavedStereo[f * 2];
                float r = interleavedStereo[f * 2 + 1];

                _ringLeft[_ringWritePos] = l;
                _ringRight[_ringWritePos] = r;
                _ringWritePos = (_ringWritePos + 1) & (FftLength - 1);

                sumSqL += l * l;
                sumSqR += r * r;
                float absL = Math.Abs(l);
                float absR = Math.Abs(r);
                if (absL > maxL) maxL = absL;
                if (absR > maxR) maxR = absR;
            }

            _leftRms = (float)Math.Sqrt(sumSqL / frameCount);
            _rightRms = (float)Math.Sqrt(sumSqR / frameCount);
            _leftPeak = Math.Max(maxL, _leftPeak * 0.88f);
            _rightPeak = Math.Max(maxR, _rightPeak * 0.88f);
        }
    }

    public void StopLoopback()
    {
        if (_linuxCaptureCts != null)
        {
            try { _linuxCaptureCts.Cancel(); _linuxCaptureCts.Dispose(); } catch { }
            _linuxCaptureCts = null;
        }
        if (_linuxParecProc != null)
        {
            try { if (!_linuxParecProc.HasExited) _linuxParecProc.Kill(true); _linuxParecProc.Dispose(); } catch { }
            _linuxParecProc = null;
        }
        if (_loopback != null)
        {
            try
            {
                _loopback.DataAvailable -= OnDataAvailable;
                _loopback.StopRecording();
                _loopback.Dispose();
            }
            catch { }
            _loopback = null;
        }
    }

    private void OnDataAvailable(object? sender, WaveInEventArgs e)
    {
        if (e.BytesRecorded <= 0 || _loopback == null)
            return;

        WaveFormat fmt = _loopback.WaveFormat;
        int channels = Math.Max(1, fmt.Channels);
        int bytesPerSample = fmt.BitsPerSample / 8;
        if (bytesPerSample <= 0) return;

        int frameCount = e.BytesRecorded / (bytesPerSample * channels);
        if (frameCount <= 0) return;

        float sumSqL = 0f, sumSqR = 0f;
        float maxL = 0f, maxR = 0f;

        lock (_dataLock)
        {
            for (int f = 0; f < frameCount; f++)
            {
                int byteIndex = f * channels * bytesPerSample;
                float l = ReadSample(e.Buffer, byteIndex, fmt);
                float r = channels > 1 ? ReadSample(e.Buffer, byteIndex + bytesPerSample, fmt) : l;

                _ringLeft[_ringWritePos] = l;
                _ringRight[_ringWritePos] = r;
                _ringWritePos = (_ringWritePos + 1) & (FftLength - 1);

                sumSqL += l * l;
                sumSqR += r * r;
                float absL = Math.Abs(l);
                float absR = Math.Abs(r);
                if (absL > maxL) maxL = absL;
                if (absR > maxR) maxR = absR;
            }

            _leftRms = (float)Math.Sqrt(sumSqL / frameCount);
            _rightRms = (float)Math.Sqrt(sumSqR / frameCount);
            _leftPeak = Math.Max(maxL, _leftPeak * 0.88f);
            _rightPeak = Math.Max(maxR, _rightPeak * 0.88f);
        }
    }

    private static float ReadSample(byte[] buffer, int offset, WaveFormat fmt)
    {
        if (fmt.Encoding == WaveFormatEncoding.IeeeFloat || fmt.BitsPerSample == 32)
            return BitConverter.ToSingle(buffer, offset);
        if (fmt.BitsPerSample == 16)
            return BitConverter.ToInt16(buffer, offset) / 32768f;
        return 0f;
    }

    public void ComputeFrame(
        AudioAnalysisSnapshot target,
        float smoothing,
        float gravity,
        float gain,
        float tiltDbPerOctave,
        float beatSensitivity)
    {
        lock (_dataLock)
        {
            int pos = _ringWritePos;
            for (int i = 0; i < FftLength; i++)
            {
                int idx = (pos + i) & (FftLength - 1);
                float l = _ringLeft[idx];
                float r = _ringRight[idx];
                float mid = 0.5f * (l + r);
                float side = 0.5f * (l - r);

                _fftMidBuffer[i].X = mid * _window[i];
                _fftMidBuffer[i].Y = 0f;
                _fftSideBuffer[i].X = side * _window[i];
                _fftSideBuffer[i].Y = 0f;
            }

            for (int i = 0; i < WaveLength; i++)
            {
                int idx = (pos + FftLength - WaveLength + i) & (FftLength - 1);
                _waveL[i] = _ringLeft[idx];
                _waveR[i] = _ringRight[idx];
            }

            _leftRms *= 0.92f;
            _rightRms *= 0.92f;
            _leftPeak *= 0.92f;
            _rightPeak *= 0.92f;
        }

        FastFourierTransform.FFT(true, FftM, _fftMidBuffer);
        FastFourierTransform.FFT(true, FftM, _fftSideBuffer);

        int halfFft = FftLength / 2;
        if (_cachedLutSampleRate != _sampleRate)
        {
            _cachedLutSampleRate = _sampleRate;
            double binHzStep = (double)_sampleRate / FftLength;
            for (int b = 0; b < NumBins; b++)
            {
                double fCenter = _binFreqs[b];
                double fLow = b == 0 ? 18.0 : Math.Sqrt(_binFreqs[b - 1] * fCenter);
                double fHigh = b == NumBins - 1 ? 20500.0 : Math.Sqrt(fCenter * _binFreqs[b + 1]);
                _binIdxLow[b] = Math.Clamp((int)Math.Floor(fLow / binHzStep), 1, halfFft - 1);
                _binIdxHigh[b] = Math.Clamp((int)Math.Ceiling(fHigh / binHzStep), _binIdxLow[b], halfFft - 1);

                if (fCenter >= 55.0 && fCenter <= 4200.0)
                {
                    double midi = 69.0 + 12.0 * Math.Log2(fCenter / 440.0);
                    double pitchPos = ((midi % 12.0) + 12.0) % 12.0;
                    int p0 = ((int)Math.Floor(pitchPos)) % 12;
                    float frac = (float)(pitchPos - Math.Floor(pitchPos));
                    float octaveWeight = fCenter < 110.0 ? 0.65f : (fCenter > 2200.0 ? 0.55f : 1.0f);
                    _binInChroma[b] = true;
                    _chromaBinP0[b] = p0;
                    _chromaBinP1[b] = (p0 + 1) % 12;
                    _chromaWeight0[b] = octaveWeight * (1f - frac);
                    _chromaWeight1[b] = octaveWeight * frac;
                }
                else
                {
                    _binInChroma[b] = false;
                }
            }
        }

        float bassSum = 0f, midSum = 0f, highSum = 0f;
        int bassCount = 0, midCount = 0, highCount = 0;

        float rawSubSum = 0f, rawMidSum = 0f;
        int rawSubCount = 0, rawMidCount = 0;
        float kickFluxSum = 0f, snareFluxSum = 0f, hatFluxSum = 0f;
        int kickFluxCount = 0, snareFluxCount = 0, hatFluxCount = 0;
        float centroidNum = 0f, centroidDen = 0f;
        float midTotalSum = 0f, sideTotalSum = 0f;

        Array.Clear(_rawChroma, 0, 12);

        int domBin = 0;
        float domLevel = 0f;

        for (int b = 0; b < NumBins; b++)
        {
            double fCenter = _binFreqs[b];
            int idxLow = _binIdxLow[b];
            int idxHigh = _binIdxHigh[b];

            float maxMidMag = 0f;
            float maxSideMag = 0f;
            for (int k = idxLow; k <= idxHigh; k++)
            {
                float reM = _fftMidBuffer[k].X;
                float imM = _fftMidBuffer[k].Y;
                float magM = (float)Math.Sqrt(reM * reM + imM * imM);
                if (magM > maxMidMag) maxMidMag = magM;

                float reS = _fftSideBuffer[k].X;
                float imS = _fftSideBuffer[k].Y;
                float magS = (float)Math.Sqrt(reS * reS + imS * imS);
                if (magS > maxSideMag) maxSideMag = magS;
            }

            double octavesFrom100Hz = Math.Log2(Math.Max(20.0, fCenter) / 100.0);
            double tiltLinear = Math.Pow(10.0, (octavesFrom100Hz * tiltDbPerOctave) / 20.0);

            float scaledRaw = maxMidMag * (float)tiltLinear * gain * 18.0f;
            float dbRaw = 20f * (float)Math.Log10(Math.Max(1e-5f, scaledRaw));
            float normRaw = Math.Clamp((dbRaw + 52f) / 52f, 0f, 1.25f);

            double eqLinear = _eqChain.EvaluateFilterOnlyLinear(fCenter);
            float scaledPost = scaledRaw * (float)eqLinear;
            float dbPost = 20f * (float)Math.Log10(Math.Max(1e-5f, scaledPost));
            float normPost = Math.Clamp((dbPost + 52f) / 52f, 0f, 1.25f);

            float scaledSide = maxSideMag * (float)tiltLinear * (float)eqLinear * gain * 22.0f;
            float dbSide = 20f * (float)Math.Log10(Math.Max(1e-5f, scaledSide));
            float normSide = Math.Clamp((dbSide + 52f) / 52f, 0f, 1.20f);

            _latestRawBins[b] = normRaw;
            _latestPostEqBins[b] = normPost;

            float activeVal = ApplyEqToVisuals ? normPost : normRaw;

            // Pure PRE-EQ, UN-GAINED raw sub-kick (35-85 Hz) vs raw mids (220-2400 Hz)
            // Completely immune to EQ presets, Visual Gain slider, and broadband vocal/chord swells!
            if (fCenter >= 35.0 && fCenter <= 85.0)
            {
                rawSubSum += maxMidMag;
                rawSubCount++;
            }
            else if (fCenter >= 220.0 && fCenter <= 2400.0)
            {
                rawMidSum += maxMidMag;
                rawMidCount++;
            }

            // Linear perceptual amplitude (uncompressed, unlike dB RTA) for true musical energy & snare/hat detection
            float linBase = maxMidMag * (ApplyEqToVisuals ? (float)eqLinear : 1f) * gain;
            float bandBoost = fCenter <= 135.0 ? 15.0f : (fCenter <= 2800.0 ? 26.0f : 42.0f);
            float linearVal = Math.Clamp(linBase * bandBoost, 0f, 1.8f);

            // Half-wave rectified LINEAR spectral flux for crisp percussive Kick / Snare / Hi-Hat onsets
            float linDiff = linearVal - _prevLinearBins[b];
            _prevLinearBins[b] = linearVal;
            if (linDiff > 0f)
            {
                if (fCenter >= 35.0 && fCenter <= 105.0) { kickFluxSum += linDiff; kickFluxCount++; }
                else if (fCenter >= 220.0 && fCenter <= 2600.0) { snareFluxSum += linDiff; snareFluxCount++; }
                else if (fCenter >= 5800.0) { hatFluxSum += linDiff; hatFluxCount++; }
            }

            float prev = _smoothedBins[b];
            float alpha = activeVal > prev
                ? Math.Clamp(1.0f - smoothing * 0.65f, 0.12f, 0.95f)
                : Math.Clamp((1.0f - smoothing) * 0.45f, 0.04f, 0.60f);
            float smoothed = prev + (activeVal - prev) * alpha;
            _smoothedBins[b] = smoothed;

            float prevSide = _smoothedSideBins[b];
            float smoothedSide = prevSide + (normSide - prevSide) * alpha;
            _smoothedSideBins[b] = smoothedSide;

            if (smoothed >= _peakBins[b])
                _peakBins[b] = smoothed;
            else
                _peakBins[b] = Math.Max(0f, _peakBins[b] - gravity * 0.018f);

            if (smoothed > domLevel)
            {
                domLevel = smoothed;
                domBin = b;
            }

            // Use linear amplitude (not compressed dB!) for Bass/Mid/High energy so quiet pads don't read 70% Bass
            if (fCenter <= 135.0) { bassSum += linearVal; bassCount++; }
            else if (fCenter <= 2800.0) { midSum += linearVal; midCount++; }
            else { highSum += linearVal; highCount++; }

            // Spectral centroid & stereo width accumulators
            float bNorm = (float)b / (NumBins - 1);
            centroidNum += bNorm * smoothed * smoothed;
            centroidDen += smoothed * smoothed;
            midTotalSum += smoothed;
            sideTotalSum += smoothedSide;

            // 12-semitone Chromagram projection using precomputed LUTs
            if (_binInChroma[b] && smoothed > 0.03f)
            {
                float e2 = smoothed * smoothed;
                _rawChroma[_chromaBinP0[b]] += e2 * _chromaWeight0[b];
                _rawChroma[_chromaBinP1[b]] += e2 * _chromaWeight1[b];
            }
        }

        float rawBass = bassCount > 0 ? Math.Clamp(bassSum / bassCount, 0f, 1.2f) : 0f;
        float rawMid = midCount > 0 ? Math.Clamp(midSum / midCount, 0f, 1.2f) : 0f;
        float rawHigh = highCount > 0 ? Math.Clamp(highSum / highCount, 0f, 1.2f) : 0f;
        _bassEnergy = _bassEnergy + (rawBass - _bassEnergy) * (rawBass > _bassEnergy ? 0.65f : 0.22f);
        _midEnergy = _midEnergy + (rawMid - _midEnergy) * (rawMid > _midEnergy ? 0.60f : 0.22f);
        _highEnergy = _highEnergy + (rawHigh - _highEnergy) * (rawHigh > _highEnergy ? 0.65f : 0.25f);

        // Normalize & smooth 12-semitone Chromagram
        float maxChroma = 0.001f;
        for (int c = 0; c < 12; c++)
            if (_rawChroma[c] > maxChroma) maxChroma = _rawChroma[c];

        float chromaScale = maxChroma > 0.08f ? (1f / maxChroma) : (1f / 0.08f);
        for (int c = 0; c < 12; c++)
        {
            float targetC = Math.Clamp(_rawChroma[c] * chromaScale * Math.Clamp(domLevel * 1.15f, 0f, 1.1f), 0f, 1f);
            float prevC = _smoothedChroma[c];
            float cAlpha = targetC > prevC ? 0.34f : 0.14f;
            _smoothedChroma[c] = prevC + (targetC - prevC) * cAlpha;
        }

        // Smooth Spectral Centroid & Stereo Width
        float rawCentroid = centroidDen > 1e-4f ? Math.Clamp(centroidNum / centroidDen, 0f, 1f) : 0.32f;
        _smoothedCentroid += (rawCentroid - _smoothedCentroid) * 0.14f;

        float rawStereo = (midTotalSum + sideTotalSum) > 0.05f
            ? Math.Clamp((sideTotalSum / Math.Max(0.05f, midTotalSum + sideTotalSum)) * 1.85f, 0f, 1f)
            : 0.15f;
        _smoothedStereoWidth += (rawStereo - _smoothedStereoWidth) * 0.16f;

        // Pure PRE-EQ, UN-GAINED Hard-Kick Detector (35-85 Hz + sub-over-mid dominance):
        // Immune to EQ Bass Boost presets, Visual Gain slider, ambient noise, and broadband vocal/chord hits!
        DateTime nowUtc = DateTime.UtcNow;
        float rawSub = rawSubCount > 0 ? rawSubSum / rawSubCount : 0f;
        float rawMidUnscaled = rawMidCount > 0 ? rawMidSum / rawMidCount : 0f;
        float rawSubJump = Math.Max(0f, rawSub - _prevRawSub);
        _prevRawSub = rawSub;
        _slowRawSub = _slowRawSub * 0.94f + rawSub * 0.06f;

        float kickRatioThresh = Math.Clamp(2.25f - beatSensitivity * 0.48f, 1.40f, 2.15f);
        bool isKick = false;
        if (rawSub >= 0.024f &&
            rawSubJump >= 0.0095f &&
            rawSub > rawMidUnscaled * 1.15f &&
            rawSub > Math.Max(0.024f, _slowRawSub * kickRatioThresh) &&
            (nowUtc - _lastKickTime).TotalMilliseconds > 175)
        {
            isKick = true;
            _lastKickTime = nowUtc;
            _kickPulse = Math.Clamp(0.60f + (rawSubJump / 0.016f) * 0.55f * beatSensitivity, 0.60f, 1.40f);
        }
        else
        {
            _kickPulse *= 0.78f;
        }

        // Snare & Hi-Hat Linear Spectral Flux Onset Detection
        float kickFlux = kickFluxCount > 0 ? kickFluxSum / kickFluxCount : 0f;
        float snareFlux = snareFluxCount > 0 ? snareFluxSum / snareFluxCount : 0f;
        float hatFlux = hatFluxCount > 0 ? hatFluxSum / hatFluxCount : 0f;

        _rollingKickFlux = _rollingKickFlux * 0.90f + kickFlux * 0.10f;
        _rollingSnareFlux = _rollingSnareFlux * 0.90f + snareFlux * 0.10f;
        _rollingHatFlux = _rollingHatFlux * 0.88f + hatFlux * 0.12f;

        float sensFactor = Math.Clamp(2.25f - beatSensitivity * 0.55f, 1.35f, 2.20f);

        bool isSnare = false;
        if (snareFlux > Math.Max(0.025f, _rollingSnareFlux * (sensFactor + 0.10f)) &&
            rawMid > 0.08f &&
            (nowUtc - _lastSnareTime).TotalMilliseconds > 125)
        {
            isSnare = true;
            _lastSnareTime = nowUtc;
            _snarePulse = Math.Clamp(0.42f + snareFlux * 4.2f * beatSensitivity, 0.42f, 1.30f);
        }
        else
        {
            _snarePulse *= 0.78f;
        }

        bool isHat = false;
        if (hatFlux > Math.Max(0.018f, _rollingHatFlux * (sensFactor + 0.06f)) &&
            rawHigh > 0.05f &&
            (nowUtc - _lastHatTime).TotalMilliseconds > 80)
        {
            isHat = true;
            _lastHatTime = nowUtc;
            _hatPulse = Math.Clamp(0.35f + hatFlux * 4.5f * beatSensitivity, 0.35f, 1.25f);
        }
        else
        {
            _hatPulse *= 0.76f;
        }

        // Beat state mirrors verified pre-EQ hard kicks (no secondary false triggers from ambient pads)
        _rollingBassAvg = _rollingBassAvg * 0.93f + rawBass * 0.07f;
        bool isBeat = isKick;
        if (isBeat)
        {
            _lastBeatTime = nowUtc;
            _beatPulse = _kickPulse;
        }
        else
        {
            _beatPulse *= 0.78f;
        }

        // Derive smooth Chladni standing-wave harmonic modes (m, n) from top 2 active pitch classes
        int topNote1 = 0, topNote2 = 7;
        float topVal1 = 0f, topVal2 = 0f;
        for (int c = 0; c < 12; c++)
        {
            float v = _smoothedChroma[c];
            if (v > topVal1)
            {
                topVal2 = topVal1; topNote2 = topNote1;
                topVal1 = v; topNote1 = c;
            }
            else if (v > topVal2)
            {
                topVal2 = v; topNote2 = c;
            }
        }

        // Map top pitch classes + spectral brightness into rich, non-degenerate Chladni mode numbers
        float targetM = 2.0f + (topNote1 % 5) + _smoothedCentroid * 2.2f;
        int interval = Math.Abs(topNote2 - topNote1);
        if (interval > 6) interval = 12 - interval;
        float targetN = 3.0f + ((topNote2 + interval) % 6) + _highEnergy * 1.8f;
        if (Math.Abs(targetM - targetN) < 0.85f)
            targetN += 1.6f;

        _harmonicModeM += (targetM - _harmonicModeM) * 0.045f;
        _harmonicModeN += (targetN - _harmonicModeN) * 0.045f;

        // Lightweight musical chord label from top chroma triad
        string chordLabel = "";
        if (topVal1 > 0.35f)
        {
            int root = topNote1;
            float maj3 = _smoothedChroma[(root + 4) % 12];
            float min3 = _smoothedChroma[(root + 3) % 12];
            float fifth = _smoothedChroma[(root + 7) % 12];
            if (maj3 > 0.36f && fifth > 0.32f && maj3 >= min3)
                chordLabel = $"{NoteNames[root]} maj";
            else if (min3 > 0.36f && fifth > 0.32f)
                chordLabel = $"{NoteNames[root]} min";
            else if (fifth > 0.42f)
                chordLabel = $"{NoteNames[root]}5";
            else
                chordLabel = NoteNames[root];
        }

        // Scroll Waterfall Spectrogram History down 1 row and insert newest spectrum at row 0
        int rows = AudioAnalysisSnapshot.WaterfallRows;
        for (int r = rows - 1; r > 0; r--)
        {
            for (int b = 0; b < NumBins; b++)
            {
                target.WaterfallHistory[r, b] = target.WaterfallHistory[r - 1, b];
            }
        }
        for (int b = 0; b < NumBins; b++)
        {
            target.WaterfallHistory[0, b] = _smoothedBins[b];
        }

        // Dominant frequency & musical note tracking
        if (domLevel > 0.08f)
        {
            double rawDomHz = _binFreqs[domBin];
            _smoothedDomFreq = _smoothedDomFreq * 0.72 + rawDomHz * 0.28;
            target.DominantBinIndex = domBin;
            target.DominantFrequencyHz = rawDomHz;
            target.DominantLevel = domLevel;
            target.DominantMusicalNote = FrequencyToMusicalNote(rawDomHz);
        }
        else
        {
            target.DominantLevel = 0f;
            target.DominantMusicalNote = "--";
        }

        Array.Copy(_latestRawBins, target.RawSpectrum, NumBins);
        Array.Copy(_latestPostEqBins, target.PostEqSpectrum, NumBins);
        Array.Copy(_smoothedBins, target.SmoothedSpectrum, NumBins);
        Array.Copy(_smoothedSideBins, target.SideSpectrum, NumBins);
        Array.Copy(_peakBins, target.PeakHoldSpectrum, NumBins);
        Array.Copy(_binFreqs, target.BinFrequencies, NumBins);
        Array.Copy(_waveL, target.WaveformLeft, WaveLength);
        Array.Copy(_waveR, target.WaveformRight, WaveLength);
        Array.Copy(_smoothedChroma, target.Chroma, 12);

        target.LeftRms = _leftRms;
        target.RightRms = _rightRms;
        target.LeftPeak = _leftPeak;
        target.RightPeak = _rightPeak;
        target.BassEnergy = _bassEnergy;
        target.MidEnergy = _midEnergy;
        target.HighEnergy = _highEnergy;
        target.BeatPulse = _beatPulse;
        target.IsBeatFrame = isBeat;

        target.DetectedChordLabel = chordLabel;
        target.KickPulse = _kickPulse;
        target.IsKickFrame = isKick;
        target.SnarePulse = _snarePulse;
        target.IsSnareFrame = isSnare;
        target.HatPulse = _hatPulse;
        target.IsHatFrame = isHat;
        target.SpectralCentroid = _smoothedCentroid;
        target.StereoWidth = _smoothedStereoWidth;
        target.HarmonicModeM = _harmonicModeM;
        target.HarmonicModeN = _harmonicModeN;
    }

    public void Dispose()
    {
        StopLoopback();
    }
}
