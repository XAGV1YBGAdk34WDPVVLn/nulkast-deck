using System.Runtime.CompilerServices;
using SkiaSharp;
using NulKastDeck.Audio;

namespace NulKastDeck.Visuals;

/// <summary>
/// Mode 6: Hyperdrive Vortex — Audio-Born 3D Kinetic Spectrum Echo & Live Stereo Plasma Engine.
/// Every single visual element is 1:1 sculpted by real audio data (zero fake autonomous motion):
/// - 18-layer receding 3D perspective echoes of the actual live FFT spectrum rushing toward the viewer
/// - Mirrored 360-degree kinetic frequency crown reacting directly to bass, vocals/mids, and hi-hats
/// - Dual live stereo time-domain plasma waveforms carving across the center
/// - Energy-gated warp sparks launched directly from live spectral peaks
/// </summary>
public sealed class HyperdriveVortexEngine : IDisposable
{
    private const int EchoLayers = 18;
    private const int CrownPoints = 72;
    private const int SparkCount = 180;
    private const int SparkBuckets = 4;

    private struct SpectrumEcho
    {
        public float Z; // 1.0 (spawn at horizon) -> 0.08 (rushes past viewer)
        public float Rotation;
        public float BassLevel;
        public float MidLevel;
        public float HighLevel;
        public float ColorT;
        public float[] Bins; // CrownPoints mirrored magnitudes
    }

    private struct EnergySpark
    {
        public float X; // normalized -1..1
        public float Y;
        public float Vx;
        public float Vy;
        public float Life;
        public float MaxLife;
        public int Bucket;
    }

    private readonly SpectrumEcho[] _echoes = new SpectrumEcho[EchoLayers];
    private readonly EnergySpark[] _sparks = new EnergySpark[SparkCount];
    private readonly float[] _liveCrown = new float[CrownPoints];
    private readonly Random _rng = new(1337);

    // Reusable Skia objects (zero hot-loop GC)
    private readonly SKPath _path = new();
    private readonly SKPath _wavePathL = new();
    private readonly SKPath _wavePathR = new();
    private readonly SKPath[] _sparkPaths = new SKPath[SparkBuckets];
    private readonly SKPaint _strokePaint = new() { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeCap = SKStrokeCap.Round, StrokeJoin = SKStrokeJoin.Round };
    private readonly SKPaint _fastPaint = new() { IsAntialias = false, Style = SKPaintStyle.Stroke, StrokeCap = SKStrokeCap.Round };
    private readonly SKPaint _fillPaint = new() { IsAntialias = true, Style = SKPaintStyle.Fill };

    private float _phase;
    private float _colorCycle;
    private float _rollAngle;
    private float _spawnAccum;
    private int _sparkCursor;
    private float _warpFactor = 1.0f;
    private float _smoothEnergy;

    public float CurrentWarpFactor => _warpFactor;

    public HyperdriveVortexEngine()
    {
        for (int i = 0; i < EchoLayers; i++)
        {
            _echoes[i] = new SpectrumEcho
            {
                Z = 0.12f + (float)i / EchoLayers * 0.92f,
                Rotation = 0f,
                ColorT = (float)i / EchoLayers,
                Bins = new float[CrownPoints]
            };
        }

        for (int b = 0; b < SparkBuckets; b++)
            _sparkPaths[b] = new SKPath();
    }

    public void Render(
        SKCanvas canvas,
        int width,
        int height,
        AudioAnalysisSnapshot snap,
        ThemePalette pal,
        float glowIntensity,
        float beatFlashIntensity,
        int bandCount,
        bool showMirrorReflection)
    {
        if (width <= 16 || height <= 16)
            return;

        UpdateFromAudio(snap, beatFlashIntensity, bandCount);

        float cx = width * 0.5f;
        float cy = height * 0.5f;
        float minDim = MathF.Min(width, height);

        // 1. Deep dark studio backdrop with subtle audio-reactive ambient vignette
        DrawBackdrop(canvas, width, height, cx, cy, minDim, snap, pal, glowIntensity, beatFlashIntensity);

        // 2. 18-layer 3D perspective Spectrum Echo Tunnel (actual snapshots of the music rushing past you!)
        DrawSpectrumEchoTunnel(canvas, width, height, cx, cy, minDim, pal, glowIntensity);

        // 3. Live Foreground 360-degree Sculpted Spectrum Crown (1:1 instant response to every frequency)
        DrawLiveSpectrumCrown(canvas, cx, cy, minDim, snap, pal, glowIntensity, showMirrorReflection);

        // 4. Dual Live Stereo Time-Domain Plasma Waveforms (vocals, guitars, transients in crisp 1:1 motion)
        DrawStereoPlasmaWaveforms(canvas, width, height, cy, snap, pal, glowIntensity, showMirrorReflection);

        // 5. Audio-Spawned Kinetic Energy Sparks (4 batched draw calls)
        DrawEnergySparks(canvas, width, height, cx, cy, minDim, pal, glowIntensity);
    }

    private void UpdateFromAudio(AudioAnalysisSnapshot snap, float beatFlash, int bandCount)
    {
        const float dt = 0.0167f;

        // Build mirrored 360-degree live crown directly from the real FFT spectrum
        // Low frequencies at top/bottom, vocals/mids on sides, highs shimmering on diagonals
        int maxBin = Math.Clamp(Math.Min(bandCount, AudioAnalysisSnapshot.BinCount - 1), 16, AudioAnalysisSnapshot.BinCount - 1);
        float maxSpec = 0f;
        for (int i = 0; i < CrownPoints; i++)
        {
            float frac = (float)i / CrownPoints;
            // Symmetrical mirror: 0 -> 1 -> 0 so left & right halves are balanced and organic
            float sym = frac < 0.5f ? frac * 2f : (1f - frac) * 2f;
            // Log-compressed lookup so bass & mids both have rich visual presence
            int bin = Math.Clamp((int)(MathF.Pow(sym, 1.25f) * maxBin), 0, AudioAnalysisSnapshot.BinCount - 1);
            float raw = snap.SmoothedSpectrum[bin];
            // Soft noise-floor gate so true silence stays flat
            float gated = raw > 0.04f ? (raw - 0.04f) / 0.96f : 0f;
            _liveCrown[i] = Lerp(_liveCrown[i], gated, gated > _liveCrown[i] ? 0.80f : 0.35f);
            if (_liveCrown[i] > maxSpec) maxSpec = _liveCrown[i];
        }

        float instantEnergy = Math.Clamp(
            snap.BassEnergy * 0.50f + snap.MidEnergy * 0.32f + snap.HighEnergy * 0.18f,
            0f, 1.3f);
        _smoothEnergy = Lerp(_smoothEnergy, instantEnergy, instantEnergy > _smoothEnergy ? 0.65f : 0.18f);

        // Speed is directly proportional to real music energy (calm drift when quiet, hyperdrive when loud)
        float targetWarp = 0.18f + _smoothEnergy * 3.2f + snap.KickPulse * 1.9f * beatFlash + snap.SnarePulse * 0.8f;
        _warpFactor = Lerp(_warpFactor, targetWarp, targetWarp > _warpFactor ? 0.55f : 0.14f);

        _phase += dt * (0.25f + _smoothEnergy * 2.2f);
        _colorCycle = (_colorCycle + dt * (0.04f + _smoothEnergy * 0.18f + snap.KickPulse * 0.08f)) % 1.0f;

        // Gentle stereo-driven tilt/rotation (zero random wandering)
        float stereoSpin = (snap.RightRms - snap.LeftRms) * 1.8f;
        _rollAngle += dt * (stereoSpin + snap.MidEnergy * 0.35f);

        // Advance all 18 3D spectrum echoes toward the camera
        float zStep = dt * (0.14f + _warpFactor * 0.42f);
        _spawnAccum += zStep;

        for (int i = 0; i < EchoLayers; i++)
        {
            _echoes[i].Z -= zStep;
            if (_echoes[i].Z <= 0.06f)
            {
                // Recycle at the horizon with a fresh snapshot of the EXACT live music right now!
                _echoes[i].Z += 1.02f;
                _echoes[i].Rotation = _rollAngle;
                _echoes[i].BassLevel = snap.BassEnergy;
                _echoes[i].MidLevel = snap.MidEnergy;
                _echoes[i].HighLevel = snap.HighEnergy;
                _echoes[i].ColorT = _colorCycle;
                Array.Copy(_liveCrown, _echoes[i].Bins, CrownPoints);
            }
        }

        // Spawn sparks ONLY when there is real musical energy (proportional to sound!)
        int spawnCount = (int)(_smoothEnergy * 5.0f + (snap.IsKickFrame ? 10 : 0) + (snap.IsSnareFrame ? 7 : 0) + (snap.IsHatFrame ? 4 : 0));
        spawnCount = Math.Clamp(spawnCount, 0, 14);
        for (int s = 0; s < spawnCount; s++)
        {
            int idx = _rng.Next(0, CrownPoints);
            float mag = _liveCrown[idx];
            if (mag < 0.08f) continue;

            float angle = ((float)idx / CrownPoints) * MathF.PI * 2f + _rollAngle;
            float baseR = 0.22f + mag * 0.32f;
            float speed = 0.28f + mag * 0.95f + snap.KickPulse * 0.65f;

            ref var sp = ref _sparks[_sparkCursor];
            _sparkCursor = (_sparkCursor + 1) % SparkCount;
            sp.X = MathF.Cos(angle) * baseR;
            sp.Y = MathF.Sin(angle) * baseR;
            sp.Vx = MathF.Cos(angle) * speed;
            sp.Vy = MathF.Sin(angle) * speed;
            sp.MaxLife = 0.45f + (float)_rng.NextDouble() * 0.55f;
            sp.Life = sp.MaxLife;
            sp.Bucket = (int)((float)idx / CrownPoints * SparkBuckets) % SparkBuckets;
        }

        // Advance active sparks
        for (int i = 0; i < SparkCount; i++)
        {
            if (_sparks[i].Life <= 0f) continue;
            _sparks[i].X += _sparks[i].Vx * dt;
            _sparks[i].Y += _sparks[i].Vy * dt;
            _sparks[i].Vx *= 1.02f; // subtle perspective acceleration as they fly outward
            _sparks[i].Vy *= 1.02f;
            _sparks[i].Life -= dt;
        }
    }

    private void DrawBackdrop(
        SKCanvas canvas,
        int width,
        int height,
        float cx,
        float cy,
        float minDim,
        AudioAnalysisSnapshot snap,
        ThemePalette pal,
        float glowIntensity,
        float beatFlash)
    {
        canvas.Clear(pal.BackgroundBottom);

        // Subtle ambient center glow that breathes gently with real musical energy (zero blinding slam)
        float glowR = minDim * (0.48f + _smoothEnergy * 0.28f + snap.KickPulse * 0.10f * beatFlash);
        byte alpha = (byte)Math.Clamp((22f + _smoothEnergy * 55f + snap.KickPulse * 35f * beatFlash) * (0.5f + glowIntensity * 0.6f), 10, 120);
        SKColor glowCol = pal.SampleSpectrum(_colorCycle).WithAlpha(alpha);

        using var shader = SKShader.CreateRadialGradient(
            new SKPoint(cx, cy),
            glowR,
            new[] { glowCol, pal.BackgroundTop.WithAlpha(45), SKColors.Transparent },
            new[] { 0f, 0.55f, 1f },
            SKShaderTileMode.Clamp);

        _fillPaint.BlendMode = SKBlendMode.SrcOver;
        _fillPaint.Shader = shader;
        canvas.DrawRect(0, 0, width, height, _fillPaint);
        _fillPaint.Shader = null;
    }

    private void DrawSpectrumEchoTunnel(
        SKCanvas canvas,
        int width,
        int height,
        float cx,
        float cy,
        float minDim,
        ThemePalette pal,
        float glowIntensity)
    {
        float fov = minDim * 0.34f;
        float maxDiag = MathF.Sqrt(width * width + height * height) * 0.68f;
        _strokePaint.BlendMode = SKBlendMode.Plus;

        // Draw far -> near by simple depth ordering pass (18 layers is tiny!)
        for (int pass = 0; pass < EchoLayers; pass++)
        {
            ref readonly var echo = ref _echoes[pass];
            float z = echo.Z;
            float invZ = fov / MathF.Max(0.08f, z);
            if (invZ > maxDiag) continue; // cull offscreen near-camera rings

            float depthFade = Math.Clamp((1.05f - z) * Math.Clamp(z * 4.5f, 0f, 1f), 0.04f, 1.0f);
            float echoEnergy = echo.BassLevel * 0.5f + echo.MidLevel * 0.35f + echo.HighLevel * 0.15f;

            _path.Reset();
            for (int i = 0; i < CrownPoints; i++)
            {
                float angle = ((float)i / CrownPoints) * MathF.PI * 2f + echo.Rotation;
                // Sculpt the ring directly with the recorded FFT snapshot from that moment in the song!
                float r = invZ * (0.52f + echo.Bins[i] * 0.95f);
                float px = cx + MathF.Cos(angle) * r;
                float py = cy + MathF.Sin(angle) * r;
                if (i == 0) _path.MoveTo(px, py);
                else _path.LineTo(px, py);
            }
            _path.Close();

            SKColor col = pal.SampleSpectrum((echo.ColorT + (1f - z) * 0.35f) % 1.0f);
            byte alpha = (byte)Math.Clamp(depthFade * (65f + echoEnergy * 175f) * (0.55f + glowIntensity * 0.65f), 14, 220);

            _strokePaint.Color = col.WithAlpha(alpha);
            _strokePaint.StrokeWidth = 1.1f + (1f - z) * 2.2f + echo.BassLevel * 1.1f;
            canvas.DrawPath(_path, _strokePaint);
        }
    }

    private void DrawLiveSpectrumCrown(
        SKCanvas canvas,
        float cx,
        float cy,
        float minDim,
        AudioAnalysisSnapshot snap,
        ThemePalette pal,
        float glowIntensity,
        bool showMirrorReflection)
    {
        float baseR = minDim * (0.16f + snap.BassEnergy * 0.05f);
        float maxSpike = minDim * 0.24f;

        _path.Reset();
        for (int i = 0; i < CrownPoints; i++)
        {
            float angle = ((float)i / CrownPoints) * MathF.PI * 2f + _rollAngle;
            float r = baseR + _liveCrown[i] * maxSpike;
            float px = cx + MathF.Cos(angle) * r;
            float py = cy + MathF.Sin(angle) * r;
            if (i == 0) _path.MoveTo(px, py);
            else _path.LineTo(px, py);
        }
        _path.Close();

        SKColor mainCol = pal.SampleSpectrum(_colorCycle);
        _strokePaint.BlendMode = SKBlendMode.Plus;

        if (glowIntensity > 0.1f)
        {
            _strokePaint.Color = mainCol.WithAlpha((byte)Math.Clamp(95 * glowIntensity, 15, 145));
            _strokePaint.StrokeWidth = 6.5f;
            canvas.DrawPath(_path, _strokePaint);
        }

        _strokePaint.Color = BlendToWhite(mainCol, 0.5f).WithAlpha(245);
        _strokePaint.StrokeWidth = 2.2f + snap.BassEnergy * 1.4f;
        canvas.DrawPath(_path, _strokePaint);

        // Optional inner inverted mirror crown
        if (showMirrorReflection)
        {
            _path.Reset();
            for (int i = 0; i < CrownPoints; i++)
            {
                float angle = ((float)i / CrownPoints) * MathF.PI * 2f + _rollAngle;
                float r = MathF.Max(minDim * 0.03f, baseR - _liveCrown[i] * maxSpike * 0.42f);
                float px = cx + MathF.Cos(angle) * r;
                float py = cy + MathF.Sin(angle) * r;
                if (i == 0) _path.MoveTo(px, py);
                else _path.LineTo(px, py);
            }
            _path.Close();

            SKColor mirrorCol = pal.SampleSpectrum((_colorCycle + 0.5f) % 1f);
            _strokePaint.Color = mirrorCol.WithAlpha(165);
            _strokePaint.StrokeWidth = 1.6f;
            canvas.DrawPath(_path, _strokePaint);
        }
    }

    private void DrawStereoPlasmaWaveforms(
        SKCanvas canvas,
        int width,
        int height,
        float cy,
        AudioAnalysisSnapshot snap,
        ThemePalette pal,
        float glowIntensity,
        bool showMirrorReflection)
    {
        int len = snap.WaveformLeft.Length;
        int windowLen = len / 2;

        // Rising zero-crossing trigger so the stereo plasma ribbons lock onto the musical pitch!
        int trigger = 0;
        float bestSlope = 0.002f;
        for (int i = 1; i < windowLen; i++)
        {
            float p = snap.WaveformLeft[i - 1];
            float c = snap.WaveformLeft[i];
            if (p <= 0f && c > 0f && (c - p) > bestSlope)
            {
                bestSlope = c - p;
                trigger = i;
            }
        }

        float amp = height * 0.28f;
        float padX = 24f;
        float spanW = width - padX * 2f;

        _wavePathL.Reset();
        _wavePathR.Reset();

        for (int i = 0; i < windowLen; i += 2)
        {
            float t = (float)i / (windowLen - 1);
            // Smooth Hann taper at left/right edges so ribbons flow seamlessly into the frame
            float edgeTaper = MathF.Sin(t * MathF.PI);
            float x = padX + t * spanW;

            float sL = Math.Clamp(snap.WaveformLeft[trigger + i], -1.1f, 1.1f) * edgeTaper;
            float sR = Math.Clamp(snap.WaveformRight[trigger + i], -1.1f, 1.1f) * edgeTaper;

            float yL = cy - sL * amp;
            float yR = cy + (showMirrorReflection ? sR * amp * 0.85f : -sR * amp * 0.85f);

            if (i == 0)
            {
                _wavePathL.MoveTo(x, yL);
                _wavePathR.MoveTo(x, yR);
            }
            else
            {
                _wavePathL.LineTo(x, yL);
                _wavePathR.LineTo(x, yR);
            }
        }

        SKColor colL = pal.SampleSpectrum((_colorCycle + 0.15f) % 1f);
        SKColor colR = pal.SampleSpectrum((_colorCycle + 0.65f) % 1f);

        _strokePaint.BlendMode = SKBlendMode.Plus;

        if (glowIntensity > 0.1f)
        {
            _strokePaint.Color = colL.WithAlpha((byte)Math.Clamp(95 * glowIntensity, 15, 150));
            _strokePaint.StrokeWidth = 6.5f;
            canvas.DrawPath(_wavePathL, _strokePaint);

            _strokePaint.Color = colR.WithAlpha((byte)Math.Clamp(85 * glowIntensity, 15, 135));
            _strokePaint.StrokeWidth = 5.5f;
            canvas.DrawPath(_wavePathR, _strokePaint);
        }

        _strokePaint.Color = BlendToWhite(colL, 0.65f).WithAlpha(245);
        _strokePaint.StrokeWidth = 2.2f;
        canvas.DrawPath(_wavePathL, _strokePaint);

        _strokePaint.Color = BlendToWhite(colR, 0.5f).WithAlpha(220);
        _strokePaint.StrokeWidth = 1.8f;
        canvas.DrawPath(_wavePathR, _strokePaint);
    }

    private void DrawEnergySparks(
        SKCanvas canvas,
        int width,
        int height,
        float cx,
        float cy,
        float minDim,
        ThemePalette pal,
        float glowIntensity)
    {
        for (int b = 0; b < SparkBuckets; b++)
            _sparkPaths[b].Reset();

        float scale = minDim * 0.85f;
        for (int i = 0; i < SparkCount; i++)
        {
            ref readonly var sp = ref _sparks[i];
            if (sp.Life <= 0f) continue;

            float x1 = cx + sp.X * scale;
            float y1 = cy + sp.Y * scale;
            float x2 = cx + (sp.X - sp.Vx * 0.032f) * scale;
            float y2 = cy + (sp.Y - sp.Vy * 0.032f) * scale;

            if (x1 < -20 || x1 > width + 20 || y1 < -20 || y1 > height + 20)
                continue;

            var path = _sparkPaths[sp.Bucket];
            path.MoveTo(x2, y2);
            path.LineTo(x1, y1);
        }

        _fastPaint.BlendMode = SKBlendMode.Plus;
        byte alpha = (byte)Math.Clamp((150f + _smoothEnergy * 105f) * (0.65f + glowIntensity * 0.4f), 70, 255);
        for (int b = 0; b < SparkBuckets; b++)
        {
            SKColor col = pal.SampleSpectrum(((float)b / SparkBuckets + _colorCycle) % 1f);
            _fastPaint.Color = BlendToWhite(col, 0.55f).WithAlpha(alpha);
            _fastPaint.StrokeWidth = 1.8f + (b * 0.35f);
            canvas.DrawPath(_sparkPaths[b], _fastPaint);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float Lerp(float a, float b, float t) => a + (b - a) * t;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static SKColor BlendToWhite(SKColor c, float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        return new SKColor(
            (byte)(c.Red + (255 - c.Red) * t),
            (byte)(c.Green + (255 - c.Green) * t),
            (byte)(c.Blue + (255 - c.Blue) * t),
            c.Alpha);
    }

    public void Dispose()
    {
        _path.Dispose();
        _wavePathL.Dispose();
        _wavePathR.Dispose();
        for (int b = 0; b < SparkBuckets; b++)
            _sparkPaths[b].Dispose();
        _strokePaint.Dispose();
        _fastPaint.Dispose();
        _fillPaint.Dispose();
    }
}
