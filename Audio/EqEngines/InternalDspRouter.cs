using System.Diagnostics;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NulKastDeck.Audio.Dsp;

namespace NulKastDeck.Audio.EqEngines;

public class AudioDeviceItem
{
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public bool IsLoopback { get; init; }
    public bool IsDefault { get; init; }

    public override string ToString() => Name;
}

/// <summary>
/// Cross-platform C# real-time DSP audio router and procedural test synth.
/// - Windows: NAudio WASAPI Capture/Loopback -> BiquadEqChain -> WasapiOut
/// - Linux: PipeWire/PulseAudio parec -> BiquadEqChain -> pacat (+ direct visual tap fallback)
/// </summary>
public class InternalDspRouter : IDisposable
{
    private readonly BiquadEqChain _eqChain;
    private IWaveIn? _capture;
    private WasapiOut? _waveOut;
    private BufferedWaveProvider? _bufferedProvider;

    private WasapiOut? _synthOut;
    private SynthGrooveProvider? _synthProvider;

    // Linux PipeWire/PulseAudio pipe state
    private Process? _linuxInProc;
    private Process? _linuxOutProc;
    private CancellationTokenSource? _linuxRouteCts;
    private Process? _linuxSynthOutProc;
    private CancellationTokenSource? _linuxSynthCts;

    public InternalDspRouter(BiquadEqChain eqChain)
    {
        _eqChain = eqChain;
    }

    /// <summary>
    /// Optional real-time PCM tap (interleaved stereo float[], floatCount, sampleRate)
    /// so Linux systems without a PulseAudio monitor still visualize the built-in Test Synth at 60 FPS.
    /// </summary>
    public Action<float[], int, int>? OnAudioTap { get; set; }

    public bool IsRouting { get; private set; }
    public bool IsTestSynthPlaying { get; private set; }
    public string StatusText { get; private set; } = "Internal DSP Ready";

    public void StartRouting(MMDevice inputDevice, bool isLoopbackInput, MMDevice outputDevice, int latencyMs = 25)
    {
        StopRouting();

        if (!OperatingSystem.IsWindows())
            return;

        try
        {
            if (isLoopbackInput && inputDevice.ID == outputDevice.ID)
            {
                StatusText = "Select different Input & Output devices to prevent feedback loop.";
                return;
            }

            _capture = isLoopbackInput
                ? new WasapiLoopbackCapture(inputDevice)
                : new WasapiCapture(inputDevice, true, latencyMs);

            WaveFormat fmt = _capture.WaveFormat;
            _bufferedProvider = new BufferedWaveProvider(fmt)
            {
                DiscardOnBufferOverflow = true,
                BufferDuration = TimeSpan.FromMilliseconds(Math.Max(120, latencyMs * 5))
            };

            var dspSampleProvider = new DspFilteredSampleProvider(_bufferedProvider.ToSampleProvider(), _eqChain);

            _capture.DataAvailable += (_, e) =>
            {
                if (e.BytesRecorded > 0)
                {
                    _bufferedProvider.AddSamples(e.Buffer, 0, e.BytesRecorded);
                }
            };

            _waveOut = new WasapiOut(outputDevice, AudioClientShareMode.Shared, true, latencyMs);
            _waveOut.Init(dspSampleProvider);
            _capture.StartRecording();
            _waveOut.Play();

            IsRouting = true;
            StatusText = $"Routing: {inputDevice.FriendlyName} -> DSP EQ -> {outputDevice.FriendlyName}";
        }
        catch (Exception ex)
        {
            StopRouting();
            StatusText = $"DSP Route Error: {ex.Message}";
        }
    }

    public void StartLinuxRouting(string inputSourceId, string outputSinkId)
    {
        StopRouting();
        if (!OperatingSystem.IsLinux())
            return;

        try
        {
            var cts = new CancellationTokenSource();
            _linuxRouteCts = cts;

            _linuxInProc = Process.Start(new ProcessStartInfo
            {
                FileName = "parec",
                Arguments = $"--format=float32le --rate=48000 --channels=2 --latency-msec=20 -d {inputSourceId}",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            });

            _linuxOutProc = Process.Start(new ProcessStartInfo
            {
                FileName = "pacat",
                Arguments = $"--playback --format=float32le --rate=48000 --channels=2 --latency-msec=25 --client-name=NulKast-Deck -d {outputSinkId}",
                RedirectStandardInput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            });

            if (_linuxInProc == null || _linuxOutProc == null)
            {
                StopRouting();
                StatusText = "Linux DSP routing requires 'parec' and 'pacat' (pulseaudio-utils / pipewire-pulse).";
                return;
            }

            IsRouting = true;
            StatusText = $"Linux DSP Route: {inputSourceId} -> BiQuad EQ -> {outputSinkId}";

            var inStream = _linuxInProc.StandardOutput.BaseStream;
            var outStream = _linuxOutProc.StandardInput.BaseStream;
            _ = Task.Run(() =>
            {
                byte[] buf = new byte[4096];
                float[] samples = new float[1024];
                try
                {
                    while (!cts.IsCancellationRequested)
                    {
                        int read = inStream.Read(buf, 0, buf.Length);
                        if (read <= 0) break;
                        int floatCount = (read / 8) * 2;
                        if (floatCount <= 0) continue;
                        Buffer.BlockCopy(buf, 0, samples, 0, floatCount * 4);
                        _eqChain.ProcessStereoBuffer(samples.AsSpan(0, floatCount), 2);
                        OnAudioTap?.Invoke(samples, floatCount, 48000);
                        Buffer.BlockCopy(samples, 0, buf, 0, floatCount * 4);
                        outStream.Write(buf, 0, floatCount * 4);
                    }
                }
                catch { }
            }, cts.Token);
        }
        catch (Exception ex)
        {
            StopRouting();
            StatusText = $"Linux DSP Route Error: {ex.Message}";
        }
    }

    public void StopRouting()
    {
        if (_linuxRouteCts != null)
        {
            try { _linuxRouteCts.Cancel(); _linuxRouteCts.Dispose(); } catch { }
            _linuxRouteCts = null;
        }
        if (_linuxInProc != null)
        {
            try { if (!_linuxInProc.HasExited) _linuxInProc.Kill(true); _linuxInProc.Dispose(); } catch { }
            _linuxInProc = null;
        }
        if (_linuxOutProc != null)
        {
            try { if (!_linuxOutProc.HasExited) _linuxOutProc.Kill(true); _linuxOutProc.Dispose(); } catch { }
            _linuxOutProc = null;
        }

        try { _capture?.StopRecording(); _capture?.Dispose(); } catch { }
        _capture = null;

        try { _waveOut?.Stop(); _waveOut?.Dispose(); } catch { }
        _waveOut = null;
        _bufferedProvider = null;
        IsRouting = false;
        if (!IsTestSynthPlaying)
            StatusText = "Internal DSP Standby";
    }

    public void ToggleTestSynth(MMDevice? outputDevice = null, string? linuxSinkId = null)
    {
        if (IsTestSynthPlaying)
            StopTestSynth();
        else
            StartTestSynth(outputDevice, linuxSinkId);
    }

    public void StartTestSynth(MMDevice? outputDevice = null, string? linuxSinkId = null)
    {
        StopTestSynth();

        if (OperatingSystem.IsWindows())
        {
            try
            {
                using var enumerator = new MMDeviceEnumerator();
                MMDevice target = outputDevice ?? enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);

                _synthProvider = new SynthGrooveProvider(48000, _eqChain);
                _synthOut = new WasapiOut(target, AudioClientShareMode.Shared, true, 25);
                _synthOut.Init(_synthProvider);
                _synthOut.Play();

                IsTestSynthPlaying = true;
                StatusText = $"Internal C# DSP Synth Active -> {target.FriendlyName}";
            }
            catch (Exception ex)
            {
                StopTestSynth();
                StatusText = $"Synth Error: {ex.Message}";
            }
            return;
        }

        // Linux: stream procedural 118 BPM synth into pacat (if installed) + live visual tap
        var cts = new CancellationTokenSource();
        _linuxSynthCts = cts;
        var synth = new SynthGrooveProvider(48000, _eqChain);
        _synthProvider = synth;

        Stream? outStream = null;
        try
        {
            string sinkArg = string.IsNullOrWhiteSpace(linuxSinkId) || linuxSinkId == "@DEFAULT_SINK@"
                ? ""
                : $" -d {linuxSinkId}";
            _linuxSynthOutProc = Process.Start(new ProcessStartInfo
            {
                FileName = "pacat",
                Arguments = $"--playback --format=float32le --rate=48000 --channels=2 --latency-msec=25 --client-name=NulKast-Deck{sinkArg}",
                RedirectStandardInput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            });
            outStream = _linuxSynthOutProc?.StandardInput.BaseStream;
        }
        catch
        {
            _linuxSynthOutProc = null;
        }

        IsTestSynthPlaying = true;
        StatusText = outStream != null
            ? "Internal C# DSP Synth Active (PipeWire/PulseAudio)"
            : "Internal C# DSP Synth Active (Visual Tap Mode — install pulseaudio-utils for audio out)";

        _ = Task.Run(async () =>
        {
            const int framesPerChunk = 960; // 20ms @ 48kHz
            float[] floatBuf = new float[framesPerChunk * 2];
            byte[] byteBuf = new byte[floatBuf.Length * 4];
            var sw = Stopwatch.StartNew();
            long chunksSent = 0;

            try
            {
                while (!cts.IsCancellationRequested)
                {
                    synth.Read(floatBuf, 0, floatBuf.Length);
                    OnAudioTap?.Invoke(floatBuf, floatBuf.Length, 48000);

                    if (outStream != null)
                    {
                        try
                        {
                            Buffer.BlockCopy(floatBuf, 0, byteBuf, 0, byteBuf.Length);
                            outStream.Write(byteBuf, 0, byteBuf.Length);
                        }
                        catch
                        {
                            outStream = null;
                        }
                    }

                    chunksSent++;
                    double targetMs = chunksSent * 20.0;
                    int delay = (int)(targetMs - sw.Elapsed.TotalMilliseconds);
                    if (delay > 1)
                        await Task.Delay(delay, cts.Token);
                }
            }
            catch { }
        }, cts.Token);
    }

    public void StopTestSynth()
    {
        if (_linuxSynthCts != null)
        {
            try { _linuxSynthCts.Cancel(); _linuxSynthCts.Dispose(); } catch { }
            _linuxSynthCts = null;
        }
        if (_linuxSynthOutProc != null)
        {
            try { if (!_linuxSynthOutProc.HasExited) _linuxSynthOutProc.Kill(true); _linuxSynthOutProc.Dispose(); } catch { }
            _linuxSynthOutProc = null;
        }

        try { _synthOut?.Stop(); _synthOut?.Dispose(); } catch { }
        _synthOut = null;
        _synthProvider = null;
        IsTestSynthPlaying = false;
        if (!IsRouting)
            StatusText = "Internal DSP Standby";
    }

    public void Dispose()
    {
        StopRouting();
        StopTestSynth();
    }

    private sealed class DspFilteredSampleProvider : ISampleProvider
    {
        private readonly ISampleProvider _source;
        private readonly BiquadEqChain _eq;

        public DspFilteredSampleProvider(ISampleProvider source, BiquadEqChain eq)
        {
            _source = source;
            _eq = eq;
            WaveFormat = source.WaveFormat;
        }

        public WaveFormat WaveFormat { get; }

        public int Read(float[] buffer, int offset, int count)
        {
            int read = _source.Read(buffer, offset, count);
            if (read > 0)
            {
                _eq.ProcessStereoBuffer(buffer.AsSpan(offset, read), WaveFormat.Channels);
            }
            return read;
        }
    }

    private sealed class SynthGrooveProvider : ISampleProvider
    {
        private readonly BiquadEqChain _eq;
        private readonly Random _rng = new(42);
        private long _sampleIndex;
        private double _kickPhase;
        private double _bassPhase;
        private double _leadPhase;
        private double _padPhase1, _padPhase2, _padPhase3;

        private static readonly double[] BassNotes =
        {
            55.0, 55.0, 110.0, 55.0,  65.41, 65.41, 130.81, 65.41,
            73.42, 73.42, 146.83, 73.42,  61.74, 61.74, 123.47, 82.41
        };

        private static readonly double[] ArpNotes =
        {
            220.0, 261.63, 329.63, 440.0,  261.63, 329.63, 392.0, 523.25,
            293.66, 349.23, 440.0, 587.33, 246.94, 329.63, 392.0, 493.88
        };

        public SynthGrooveProvider(int sampleRate, BiquadEqChain eq)
        {
            WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, 2);
            _eq = eq;
        }

        public WaveFormat WaveFormat { get; }

        public int Read(float[] buffer, int offset, int count)
        {
            int sr = WaveFormat.SampleRate;
            double samplesPerSixteenth = sr * (60.0 / 118.0) / 4.0;

            for (int i = 0; i < count; i += 2)
            {
                double stepPos = _sampleIndex / samplesPerSixteenth;
                int step = (int)stepPos % 16;
                double stepFrac = stepPos - Math.Floor(stepPos);

                int beatStep = step % 4;
                double beatFrac = (stepPos % 4.0) / 4.0;
                double kick = 0.0;
                if (beatStep == 0 || (step == 14 && stepFrac < 0.5))
                {
                    double kEnv = Math.Exp(-beatFrac * 18.0);
                    double kFreq = 44.0 + 135.0 * Math.Exp(-beatFrac * 42.0);
                    _kickPhase += 2.0 * Math.PI * kFreq / sr;
                    kick = Math.Sin(_kickPhase) * kEnv * 0.55;
                }

                double noise = _rng.NextDouble() * 2.0 - 1.0;
                double hatEnv = Math.Exp(-stepFrac * (step % 2 == 1 ? 14.0 : 32.0));
                double hat = noise * hatEnv * (step % 2 == 1 ? 0.14 : 0.07);

                double snare = 0.0;
                if (step == 4 || step == 12)
                {
                    double sEnv = Math.Exp(-stepFrac * 10.0);
                    snare = (noise * 0.8 + Math.Sin(_kickPhase * 2.3) * 0.3) * sEnv * 0.28;
                }

                double bassFreq = BassNotes[step];
                _bassPhase = (_bassPhase + bassFreq / sr) % 1.0;
                double rawSaw = 2.0 * _bassPhase - 1.0;
                double bassEnv = Math.Exp(-stepFrac * 5.5);
                double bass = Math.Tanh(rawSaw * 1.8) * bassEnv * 0.26;

                double arpFreq = ArpNotes[step];
                _leadPhase += 2.0 * Math.PI * arpFreq / sr;
                double arpEnv = Math.Exp(-stepFrac * 8.0);
                double arpL = Math.Sin(_leadPhase) * arpEnv * 0.14;
                double arpR = Math.Sin(_leadPhase * 1.003 + 0.6) * arpEnv * 0.14;

                _padPhase1 += 2.0 * Math.PI * 220.0 / sr;
                _padPhase2 += 2.0 * Math.PI * 329.63 / sr;
                _padPhase3 += 2.0 * Math.PI * 659.25 / sr;
                double pad = (Math.Sin(_padPhase1) + Math.Sin(_padPhase2) * 0.7 + Math.Sin(_padPhase3) * 0.4) * 0.05;

                float left = (float)((kick + bass + snare + pad + arpL + hat * 0.85) * 0.65);
                float right = (float)((kick + bass + snare + pad + arpR + hat * 1.15) * 0.65);

                buffer[offset + i] = left;
                if (i + 1 < count)
                    buffer[offset + i + 1] = right;

                _sampleIndex++;
            }

            _eq.ProcessStereoBuffer(buffer.AsSpan(offset, count), 2);
            return count;
        }
    }
}
