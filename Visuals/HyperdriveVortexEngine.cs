using System.Runtime.CompilerServices;
using SkiaSharp;
using NulKastDeck.Audio;

namespace NulKastDeck.Visuals;

/// <summary>
/// Mode 6: Hyperdrive Vortex — High-velocity 3D kinetic audio tunnel with beat-driven
/// camera banking/recoil, fast SIMD-friendly plasma backdrop, frequency-sculpted flying
/// warp rings, whip-like stereo plasma ribbons, snare lightning arcs, shockwave rings,
/// and batched hyperspace streak particles — optimized to stay locked at 60 FPS even in 4K fullscreen.
/// </summary>
public sealed class HyperdriveVortexEngine : IDisposable
{
    private const int RingCount = 20;
    private const int RingSegments = 36;
    private const int RailCount = 12;
    private const int ParticleCount = 220;
    private const int ParticleBuckets = 4;
    private const int ShockwaveCount = 8;
    private const int RibbonHistoryLen = 18;
    private const int LightningBolts = 6;
    private const int SinLutSize = 1024;
    private const int SinLutMask = SinLutSize - 1;
    private const float RadToLut = SinLutSize / (MathF.PI * 2f);

    private static readonly float[] SinLut = BuildSinLut();

    private struct WarpParticle
    {
        public float Angle;
        public float Radius;
        public float Z;
        public float PrevZ;
        public float Speed;
        public float Spin;
        public float ColorT;
        public float Energy;
        public int Bucket;
    }

    private struct Shockwave
    {
        public bool Active;
        public float Z;
        public float Speed;
        public float Intensity;
        public float ColorT;
        public float Rotation;
        public int Sides;
    }

    private struct RibbonPoint
    {
        public float X;
        public float Y;
        public float Energy;
    }

    private struct LightningArc
    {
        public float Life;
        public float AngleA;
        public float AngleB;
        public float Z;
        public int Seed;
        public float ColorT;
    }

    private readonly WarpParticle[] _particles = new WarpParticle[ParticleCount];
    private readonly Shockwave[] _shockwaves = new Shockwave[ShockwaveCount];
    private readonly LightningArc[] _lightning = new LightningArc[LightningBolts];
    private readonly RibbonPoint[] _ribbonLeft = new RibbonPoint[RibbonHistoryLen];
    private readonly RibbonPoint[] _ribbonRight = new RibbonPoint[RibbonHistoryLen];

    private readonly SKPoint[,] _ringPoints = new SKPoint[RingCount, RingSegments];
    private readonly float[] _ringDepths = new float[RingCount];
    private readonly float[] _ringEnergies = new float[RingCount];
    private readonly bool[] _ringVisible = new bool[RingCount];

    private readonly Random _rng = new(42077);
    private readonly float[] _spectrumCache = new float[AudioAnalysisSnapshot.BinCount];
    private readonly uint[] _lutR = new uint[64];
    private readonly uint[] _lutG = new uint[64];
    private readonly uint[] _lutB = new uint[64];

    private SKBitmap? _fieldBitmap;
    private int _fieldW;
    private int _fieldH;

    // Reusable Skia objects (zero per-frame heap allocations)
    private readonly SKPath _ringPath = new();
    private readonly SKPath _railPath = new();
    private readonly SKPath _ribbonPath = new();
    private readonly SKPath _boltPath = new();
    private readonly SKPath[] _particlePaths = new SKPath[ParticleBuckets];
    private readonly SKPaint _strokePaint = new() { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeCap = SKStrokeCap.Round, StrokeJoin = SKStrokeJoin.Round };
    private readonly SKPaint _fastStrokePaint = new() { IsAntialias = false, Style = SKPaintStyle.Stroke, StrokeCap = SKStrokeCap.Butt };
    private readonly SKPaint _fillPaint = new() { IsAntialias = true, Style = SKPaintStyle.Fill };
    private readonly SKPaint _blitPaint = new() { FilterQuality = SKFilterQuality.Low, IsAntialias = false };

    // Continuous kinetic state
    private float _time;
    private float _tunnelZ;
    private float _rollAngle;
    private float _rollVelocity;
    private float _camOrbitX;
    private float _camOrbitY;
    private float _camShakeX;
    private float _camShakeY;
    private float _warpSpeed = 1.0f;
    private float _smoothBass;
    private float _smoothMid;
    private float _smoothHigh;
    private float _kickRecoil;
    private float _ballSlam;
    private float _snareFlash;
    private float _hatSparkle;
    private float _ribbonPhase;
    private int _shockwaveCursor;
    private int _lightningCursor;

    public float CurrentWarpFactor => _warpSpeed;

    public HyperdriveVortexEngine()
    {
        for (int b = 0; b < ParticleBuckets; b++)
            _particlePaths[b] = new SKPath();

        for (int i = 0; i < ParticleCount; i++)
            RespawnParticle(ref _particles[i], randomDepth: true, bucket: i % ParticleBuckets);
    }

    private static float[] BuildSinLut()
    {
        var lut = new float[SinLutSize];
        for (int i = 0; i < SinLutSize; i++)
            lut[i] = MathF.Sin(i * (MathF.PI * 2f / SinLutSize));
        return lut;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float FastSin(float rad) => SinLut[(int)(rad * RadToLut) & SinLutMask];

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float FastCos(float rad) => SinLut[((int)(rad * RadToLut) + (SinLutSize / 4)) & SinLutMask];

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

        UpdatePhysics(snap, beatFlashIntensity);

        float cx = width * 0.5f + _camOrbitX * width * 0.14f + _camShakeX;
        float cy = height * 0.5f + _camOrbitY * height * 0.14f + _camShakeY;
        float minDim = MathF.Min(width, height);
        float maxDiag = MathF.Sqrt(width * width + height * height);

        // 1. Blazing-fast LUT-accelerated plasma backdrop (192x108 max + bilinear upscale)
        RenderPlasmaBackdrop(canvas, width, height, cx, cy, pal, snap, glowIntensity, beatFlashIntensity);

        // 2. 3D perspective tunnel rings + batched longitudinal warp rails (with offscreen culling)
        ComputeAndDrawTunnel(canvas, width, height, cx, cy, minDim, maxDiag, snap, pal, glowIntensity, bandCount);

        // 3. Expanding beat-driven 3D shockwave rings
        DrawShockwaves(canvas, cx, cy, minDim, maxDiag, pal, glowIntensity);

        // 4. Snare-triggered high-voltage plasma lightning arcs
        DrawLightningArcs(canvas, cx, cy, minDim, pal, glowIntensity);

        // 5. Batched whip-like stereo kinetic plasma ribbons + waveform halo
        DrawKineticRibbons(canvas, cx, cy, minDim, snap, pal, glowIntensity, showMirrorReflection);

        // 6. Batched 220 high-velocity hyperspace streak particles (4 draw calls total!)
        DrawWarpParticles(canvas, width, height, cx, cy, minDim, pal, glowIntensity);

        // 7. Zero-alloc central kinetic reactor core
        DrawCentralPulseCore(canvas, cx, cy, minDim, snap, pal, glowIntensity, beatFlashIntensity);
    }

    private void UpdatePhysics(AudioAnalysisSnapshot snap, float beatFlash)
    {
        const float dt = 0.0167f;

        // Ultra-snappy attack (0.72) so every bass hit & transient snaps right on the beat!
        _smoothBass = Lerp(_smoothBass, snap.BassEnergy, snap.BassEnergy > _smoothBass ? 0.72f : 0.18f);
        _smoothMid = Lerp(_smoothMid, snap.MidEnergy, snap.MidEnergy > _smoothMid ? 0.65f : 0.18f);
        _smoothHigh = Lerp(_smoothHigh, snap.HighEnergy, snap.HighEnergy > _smoothHigh ? 0.70f : 0.22f);

        for (int i = 0; i < _spectrumCache.Length; i++)
        {
            float target = snap.SmoothedSpectrum[i];
            _spectrumCache[i] = Lerp(_spectrumCache[i], target, target > _spectrumCache[i] ? 0.76f : 0.26f);
        }

        // True musical energy gate (near 0 during silence/breaks -> instant explosion on drops!)
        float musicEnergy = Math.Clamp(_smoothBass * 0.55f + _smoothMid * 0.30f + _smoothHigh * 0.15f, 0f, 1.35f);
        float activeGate = Math.Clamp((musicEnergy - 0.02f) * 3.5f, 0f, 1f);

        bool beatHit = snap.IsKickFrame || snap.IsBeatFrame;
        if (beatHit)
        {
            float punch = MathF.Max(snap.KickPulse, snap.BeatPulse);
            _kickRecoil = MathF.Min(1.5f, 0.65f + punch * 0.65f);
            // Physical forward tunnel lunge locked directly to the kick/beat!
            _tunnelZ += 0.11f + punch * 0.12f;
            SpawnShockwave(0.80f + _smoothBass * 0.55f, _time * 0.23f % 1f, sides: 0);

            // Hard-beat-only gate for the center ball: ignores soft intros/pads, slams ONLY on real hard beats
            if (snap.IsKickFrame && punch >= 0.62f && snap.BassEnergy >= 0.20f)
            {
                _ballSlam = Math.Clamp(0.65f + (punch - 0.55f) * 0.95f, 0.65f, 1.45f);
            }
            else
            {
                _ballSlam *= 0.78f;
            }

            for (int i = 0; i < ParticleCount; i++)
                _particles[i].Energy = MathF.Min(1.8f, _particles[i].Energy + 0.55f);
        }
        else
        {
            _kickRecoil *= 0.80f;
            _ballSlam *= 0.78f;
        }

        if (snap.IsSnareFrame)
        {
            _snareFlash = MathF.Min(1.4f, 0.65f + snap.SnarePulse * 0.65f);
            SpawnShockwave(0.65f + snap.SnarePulse * 0.45f, (_time * 0.37f + 0.45f) % 1f, sides: 6);
            SpawnLightning(snap.SnarePulse);
            SpawnLightning(snap.SnarePulse * 0.85f);

            // Clean directional bank snap on snare hits
            float dir = ((int)(_time * 7f) & 1) == 0 ? 1f : -1f;
            _rollVelocity += dir * (1.1f + snap.SnarePulse * 1.2f);
        }
        else
        {
            _snareFlash *= 0.78f;
        }

        if (snap.IsHatFrame)
            _hatSparkle = MathF.Min(1.2f, _hatSparkle + 0.65f);
        else
            _hatSparkle *= 0.82f;

        // Audio-locked warp speed: gentle 0.12x hover in silence, 5x+ hyperdrive on drops!
        float targetWarp = 0.12f
            + _smoothBass * 3.8f
            + _smoothMid * 1.3f
            + snap.KickPulse * 2.8f
            + snap.BeatPulse * 1.6f * beatFlash;
        _warpSpeed = Lerp(_warpSpeed, targetWarp, targetWarp > _warpSpeed ? 0.58f : 0.12f);

        // Time & tunnel advance ONLY in proportion to real musical energy
        _time += dt * (0.15f + musicEnergy * 2.2f + snap.KickPulse * 0.85f);
        _tunnelZ += dt * (0.08f + _warpSpeed * 0.56f);

        // Stereo-locked banking & camera orbit (calms smoothly during quiet passages)
        float stereoTilt = (snap.RightRms - snap.LeftRms) * 2.6f;
        float targetRollVel = (MathF.Sin(_time * 0.85f) * (0.25f + _smoothMid * 1.45f) + stereoTilt * 1.25f) * activeGate;
        _rollVelocity = Math.Clamp(Lerp(_rollVelocity, targetRollVel, 0.12f), -3.2f, 3.2f);
        _rollAngle += _rollVelocity * dt;

        float orbitAmp = (0.14f + _smoothBass * 0.34f + snap.StereoWidth * 0.28f) * activeGate;
        _camOrbitX = Lerp(_camOrbitX, MathF.Sin(_time * 0.95f) * orbitAmp + stereoTilt * 0.32f, 0.14f);
        _camOrbitY = Lerp(_camOrbitY, MathF.Cos(_time * 1.25f) * orbitAmp * 0.78f, 0.14f);

        // Smooth directional kick-punch recoil (no disconnected random noise jitter!)
        float recoilAngle = _rollAngle * 1.5f;
        float punchPx = (_kickRecoil * 7.5f + _snareFlash * 4.5f) * (0.35f + beatFlash * 0.65f) * activeGate;
        _camShakeX = Lerp(_camShakeX, MathF.Cos(recoilAngle) * punchPx, 0.45f);
        _camShakeY = Lerp(_camShakeY, MathF.Sin(recoilAngle) * punchPx, 0.45f);

        for (int i = 0; i < ShockwaveCount; i++)
        {
            if (!_shockwaves[i].Active) continue;
            _shockwaves[i].Z -= dt * _shockwaves[i].Speed * (0.7f + _warpSpeed * 0.42f);
            _shockwaves[i].Rotation += dt * (1.4f + _smoothMid * 1.8f);
            if (_shockwaves[i].Z <= 0.04f)
                _shockwaves[i].Active = false;
        }

        for (int i = 0; i < LightningBolts; i++)
        {
            if (_lightning[i].Life > 0f)
                _lightning[i].Life = MathF.Max(0f, _lightning[i].Life - dt * 5.2f);
        }

        float pSpeedScale = dt * (0.06f + _warpSpeed * 0.62f);
        for (int i = 0; i < ParticleCount; i++)
        {
            ref var p = ref _particles[i];
            p.PrevZ = p.Z;
            p.Z -= p.Speed * pSpeedScale * (1.0f + p.Energy * 0.85f);
            p.Angle += (p.Spin * (0.15f + activeGate * 0.85f) + _rollVelocity * 0.32f) * dt;
            p.Energy *= 0.90f;
            if (p.Z <= 0.03f)
                RespawnParticle(ref p, randomDepth: false, bucket: p.Bucket);
        }

        _ribbonPhase += dt * (0.35f + _smoothMid * 4.2f + _smoothHigh * 2.8f + snap.KickPulse * 2.4f);
        for (int i = RibbonHistoryLen - 1; i > 0; i--)
        {
            _ribbonLeft[i] = _ribbonLeft[i - 1];
            _ribbonRight[i] = _ribbonRight[i - 1];
        }

        float waveL = 0f, waveR = 0f;
        for (int k = 0; k < 16; k++)
        {
            waveL += snap.WaveformLeft[k * 16];
            waveR += snap.WaveformRight[k * 16];
        }
        waveL *= 0.0625f;
        waveR *= 0.0625f;

        float ribbonRadL = 0.20f + _smoothBass * 0.24f + MathF.Abs(waveL) * 0.36f + snap.LeftPeak * 0.14f;
        float ribbonRadR = 0.20f + _smoothBass * 0.24f + MathF.Abs(waveR) * 0.36f + snap.RightPeak * 0.14f;
        float angleL = _ribbonPhase + MathF.Sin(_time * 1.7f) * 1.1f;
        float angleR = -_ribbonPhase * 1.15f + MathF.PI + MathF.Cos(_time * 1.4f) * 1.1f;

        _ribbonLeft[0] = new RibbonPoint
        {
            X = MathF.Cos(angleL) * ribbonRadL,
            Y = MathF.Sin(angleL) * ribbonRadL,
            Energy = Math.Clamp(_smoothBass * 0.6f + snap.LeftPeak * 0.8f + _snareFlash * 0.4f, 0.15f, 1.4f)
        };
        _ribbonRight[0] = new RibbonPoint
        {
            X = MathF.Cos(angleR) * ribbonRadR,
            Y = MathF.Sin(angleR) * ribbonRadR,
            Energy = Math.Clamp(_smoothHigh * 0.6f + snap.RightPeak * 0.8f + _hatSparkle * 0.4f, 0.15f, 1.4f)
        };
    }

    private void RespawnParticle(ref WarpParticle p, bool randomDepth, int bucket)
    {
        p.Angle = (float)(_rng.NextDouble() * Math.PI * 2.0);
        p.Radius = 0.18f + (float)_rng.NextDouble() * 0.95f;
        p.Z = randomDepth ? 0.08f + (float)_rng.NextDouble() * 1.45f : 1.15f + (float)_rng.NextDouble() * 0.45f;
        p.PrevZ = p.Z;
        p.Speed = 0.55f + (float)_rng.NextDouble() * 1.15f;
        p.Spin = ((float)_rng.NextDouble() - 0.5f) * 1.8f;
        p.ColorT = (float)_rng.NextDouble();
        p.Energy = 0.2f;
        p.Bucket = bucket;
    }

    private void SpawnShockwave(float intensity, float colorT, int sides)
    {
        ref var s = ref _shockwaves[_shockwaveCursor];
        _shockwaveCursor = (_shockwaveCursor + 1) % ShockwaveCount;
        s.Active = true;
        s.Z = 1.05f;
        s.Speed = 1.55f + intensity * 0.7f;
        s.Intensity = Math.Clamp(intensity, 0.35f, 1.4f);
        s.ColorT = colorT;
        s.Rotation = _rollAngle;
        s.Sides = sides;
    }

    private void SpawnLightning(float intensity)
    {
        ref var bolt = ref _lightning[_lightningCursor];
        _lightningCursor = (_lightningCursor + 1) % LightningBolts;
        bolt.Life = Math.Clamp(0.65f + intensity * 0.55f, 0.5f, 1.2f);
        bolt.AngleA = (float)(_rng.NextDouble() * Math.PI * 2.0);
        bolt.AngleB = bolt.AngleA + 0.55f + (float)_rng.NextDouble() * 1.4f;
        bolt.Z = 0.16f + (float)_rng.NextDouble() * 0.52f;
        bolt.Seed = _rng.Next(1, 99999);
        bolt.ColorT = (float)_rng.NextDouble();
    }

    private unsafe void RenderPlasmaBackdrop(
        SKCanvas canvas,
        int width,
        int height,
        float cx,
        float cy,
        ThemePalette pal,
        AudioAnalysisSnapshot snap,
        float glowIntensity,
        float beatFlash)
    {
        // Compact scaled resolution keeps plasma backdrop under ~0.7ms even at 4K fullscreen
        int fw = Math.Clamp(width / 8, 96, 192);
        int fh = Math.Clamp(height / 8, 54, 108);

        if (_fieldBitmap == null || _fieldW != fw || _fieldH != fh)
        {
            _fieldBitmap?.Dispose();
            _fieldBitmap = new SKBitmap(fw, fh, SKColorType.Bgra8888, SKAlphaType.Opaque);
            _fieldW = fw;
            _fieldH = fh;
        }

        for (int i = 0; i < 64; i++)
        {
            var c = pal.SampleSpectrum(i / 63f);
            _lutR[i] = c.Red;
            _lutG[i] = c.Green;
            _lutB[i] = c.Blue;
        }

        uint[] lutR = _lutR;
        uint[] lutG = _lutG;
        uint[] lutB = _lutB;

        float ncx = cx / width;
        float ncy = cy / height;
        float aspect = (float)width / height;
        float t = _time;
        float tz = _tunnelZ * 3.8f;
        float roll = _rollAngle;
        float bass = _smoothBass;
        float mid = _smoothMid;
        float high = _smoothHigh;
        float flash = (snap.BeatPulse * beatFlash * 0.35f) + (_kickRecoil * 0.22f) + (_snareFlash * 0.16f);
        float energyScale = (0.34f + bass * 0.55f + high * 0.28f + flash * 0.45f) * (0.55f + glowIntensity * 0.75f);
        float coreScale = 0.55f + _kickRecoil * 0.55f;
        float twistFactor = 0.28f + mid * 0.45f;

        byte bgR = pal.BackgroundBottom.Red;
        byte bgG = pal.BackgroundBottom.Green;
        byte bgB = pal.BackgroundBottom.Blue;

        IntPtr pixelsPtr = _fieldBitmap.GetPixels();
        int rowBytes = _fieldBitmap.RowBytes;
        float invFw = 1f / fw;
        float invFh = 1f / fh;

        Parallel.For(0, fh, y =>
        {
            byte* row = (byte*)pixelsPtr + y * rowBytes;
            float dy = (y + 0.5f) * invFh - ncy;
            float dy2 = dy * dy + 0.0018f;

            for (int x = 0; x < fw; x++)
            {
                float dx = ((x + 0.5f) * invFw - ncx) * aspect;
                float distSq = dx * dx + dy2;
                float dist = MathF.Sqrt(distSq);

                float invR = 0.24f / (dist + 0.055f);
                float angle = MathF.Atan2(dy, dx) + roll + invR * twistFactor;

                float stream = FastSin(invR * 5.2f - tz * 2.2f);
                float spokes = FastSin(angle * 6.0f + FastSin(invR * 2.4f - t * 2.8f) * 1.4f);
                float harmonic = FastCos(angle * 3.0f - invR * 3.5f + tz * 1.5f);

                float field = (stream * 0.45f + spokes * 0.35f + harmonic * 0.20f) * 0.5f + 0.5f;
                float energy = field * field * energyScale;

                // Fast rational core glow instead of expensive MathF.Exp
                float coreGlow = coreScale / (1.0f + distSq * 14.0f);
                float vig = Math.Clamp(1.15f - dist * 0.55f, 0.18f, 1.0f);
                float intensity = Math.Clamp((energy + coreGlow) * vig, 0f, 1.25f);

                int lutIdx = (int)((angle * 0.1591549f + invR * 0.12f + t * 0.18f) * 64f) & 63;
                float r = bgR + lutR[lutIdx] * intensity;
                float g = bgG + lutG[lutIdx] * intensity;
                float b = bgB + lutB[lutIdx] * intensity;

                int idx = x * 4;
                row[idx + 0] = (byte)(b > 255f ? 255 : (int)b);
                row[idx + 1] = (byte)(g > 255f ? 255 : (int)g);
                row[idx + 2] = (byte)(r > 255f ? 255 : (int)r);
                row[idx + 3] = 255;
            }
        });

        canvas.DrawBitmap(_fieldBitmap, new SKRect(0, 0, width, height), _blitPaint);
    }

    private void ComputeAndDrawTunnel(
        SKCanvas canvas,
        int width,
        int height,
        float cx,
        float cy,
        float minDim,
        float maxDiag,
        AudioAnalysisSnapshot snap,
        ThemePalette pal,
        float glowIntensity,
        int bandCount)
    {
        float fov = minDim * (0.56f + _kickRecoil * 0.06f);
        float zFrac = _tunnelZ % 1.0f;
        float maxVisibleRadius = maxDiag * 0.72f;
        int maxSpecIdx = Math.Min(bandCount, AudioAnalysisSnapshot.BinCount - 1);

        // 1. Project rings far -> near with offscreen culling
        for (int r = 0; r < RingCount; r++)
        {
            float progress = (r + zFrac) / RingCount;
            float z = MathF.Pow(1.0f - progress, 1.55f) * 1.18f + 0.065f;
            _ringDepths[r] = z;

            float curveX = FastSin(_time * 1.25f + z * 2.8f) * z * width * 0.24f;
            float curveY = FastCos(_time * 1.05f + z * 2.3f) * z * height * 0.20f;
            float ringCx = cx + curveX;
            float ringCy = cy + curveY;

            float twist = _rollAngle + z * (1.85f + _smoothMid * 1.6f) + FastSin(_time * 0.8f + z * 2.0f) * 0.45f;
            int binSample = Math.Clamp((int)((1f - progress) * 48f), 0, AudioAnalysisSnapshot.BinCount - 1);
            float ringBassBoost = _spectrumCache[binSample] * 0.45f + _smoothBass * 0.35f;
            _ringEnergies[r] = ringBassBoost;

            float baseRadius = (0.34f + ringBassBoost * 0.22f + _kickRecoil * 0.08f) * fov / z;
            _ringVisible[r] = baseRadius < maxVisibleRadius;

            for (int s = 0; s < RingSegments; s++)
            {
                float frac = (float)s / RingSegments;
                float theta = frac * MathF.PI * 2f + twist;

                float sym = frac < 0.5f ? frac * 2f : (1f - frac) * 2f;
                int specIdx = (int)(sym * maxSpecIdx);
                float mag = _spectrumCache[specIdx];
                float side = snap.SideSpectrum[specIdx];

                float morph = FastSin(theta * 4f - _time * 3.2f) * (0.04f + _smoothMid * 0.11f)
                            + FastCos(theta * 6f + _time * 2.4f) * (0.025f + _smoothHigh * 0.07f);
                float rad = baseRadius * (1.0f + morph + mag * 0.42f + side * 0.16f);

                _ringPoints[r, s] = new SKPoint(
                    ringCx + FastCos(theta) * rad,
                    ringCy + FastSin(theta) * rad);
            }
        }

        // 2. Batch all 12 longitudinal speed rails into 2 fast paths (even/odd colors)
        _fastStrokePaint.BlendMode = SKBlendMode.Plus;
        int segStep = RingSegments / RailCount;
        byte railAlpha = (byte)Math.Clamp(75 + (_smoothMid * 95f + _smoothHigh * 60f) * (0.5f + glowIntensity * 0.7f), 45, 200);
        _fastStrokePaint.StrokeWidth = 1.25f + _smoothBass * 1.3f;

        for (int parity = 0; parity < 2; parity++)
        {
            _railPath.Reset();
            for (int rail = parity; rail < RailCount; rail += 2)
            {
                int s = rail * segStep;
                _railPath.MoveTo(_ringPoints[0, s]);
                for (int r = 1; r < RingCount; r++)
                    _railPath.LineTo(_ringPoints[r, s]);
            }
            SKColor railCol = pal.SampleSpectrum((parity * 0.48f + _time * 0.14f) % 1.0f);
            _fastStrokePaint.Color = railCol.WithAlpha(railAlpha);
            canvas.DrawPath(_railPath, _fastStrokePaint);
        }

        // 3. Draw visible tunnel rings (culling giant offscreen rings!)
        _strokePaint.BlendMode = SKBlendMode.Plus;
        for (int r = 0; r < RingCount; r++)
        {
            if (!_ringVisible[r]) continue;

            float z = _ringDepths[r];
            float depthFade = Math.Clamp(1.18f - z * 0.88f, 0.08f, 1.0f);
            float colorT = ((1.0f - z * 0.75f) + _time * 0.18f) % 1.0f;
            if (colorT < 0f) colorT += 1f;

            SKColor ringColor = pal.SampleSpectrum(colorT);
            float ringBoost = 0.65f + _ringEnergies[r] * 1.1f + _kickRecoil * 0.35f;

            _ringPath.Reset();
            _ringPath.MoveTo(_ringPoints[r, 0]);
            for (int s = 1; s < RingSegments; s++)
                _ringPath.LineTo(_ringPoints[r, s]);
            _ringPath.Close();

            // Halo only on the closest/brightest rings (keeps fullscreen raster cost tiny)
            if (glowIntensity > 0.12f && r >= RingCount - 6)
            {
                byte haloAlpha = (byte)Math.Clamp(depthFade * 75f * glowIntensity * ringBoost, 10, 125);
                _strokePaint.Color = ringColor.WithAlpha(haloAlpha);
                _strokePaint.StrokeWidth = 5.5f + depthFade * 3.5f;
                canvas.DrawPath(_ringPath, _strokePaint);
            }

            byte coreAlpha = (byte)Math.Clamp(depthFade * 235f * ringBoost, 18, 255);
            _strokePaint.Color = BlendToWhite(ringColor, depthFade * 0.35f + _snareFlash * 0.25f).WithAlpha(coreAlpha);
            _strokePaint.StrokeWidth = 1.3f + depthFade * 2.2f + _smoothBass * 1.0f;
            canvas.DrawPath(_ringPath, _strokePaint);
        }
    }

    private void DrawShockwaves(
        SKCanvas canvas,
        float cx,
        float cy,
        float minDim,
        float maxDiag,
        ThemePalette pal,
        float glowIntensity)
    {
        float fov = minDim * 0.58f;
        float maxR = maxDiag * 0.65f;
        _strokePaint.BlendMode = SKBlendMode.Plus;

        for (int i = 0; i < ShockwaveCount; i++)
        {
            ref readonly var s = ref _shockwaves[i];
            if (!s.Active) continue;

            float radius = 0.32f * fov / MathF.Max(0.05f, s.Z);
            if (radius > maxR) continue;

            float fade = Math.Clamp(1.0f - MathF.Abs(s.Z - 0.35f) * 1.25f, 0.05f, 1.0f) * s.Intensity;
            SKColor col = pal.SampleSpectrum(s.ColorT);

            if (s.Sides <= 0)
            {
                if (glowIntensity > 0.15f)
                {
                    _strokePaint.Color = col.WithAlpha((byte)Math.Clamp(fade * 95f * glowIntensity, 0, 160));
                    _strokePaint.StrokeWidth = 6.5f + (1f - s.Z) * 4f;
                    canvas.DrawCircle(cx, cy, radius, _strokePaint);
                }

                _strokePaint.Color = BlendToWhite(col, 0.55f).WithAlpha((byte)Math.Clamp(fade * 240f, 0, 255));
                _strokePaint.StrokeWidth = 2.2f + (1f - s.Z) * 2.5f;
                canvas.DrawCircle(cx, cy, radius, _strokePaint);
            }
            else
            {
                _ringPath.Reset();
                for (int k = 0; k < s.Sides; k++)
                {
                    float ang = s.Rotation + k * MathF.PI * 2f / s.Sides;
                    float px = cx + FastCos(ang) * radius;
                    float py = cy + FastSin(ang) * radius;
                    if (k == 0) _ringPath.MoveTo(px, py);
                    else _ringPath.LineTo(px, py);
                }
                _ringPath.Close();

                _strokePaint.Color = BlendToWhite(col, 0.65f).WithAlpha((byte)Math.Clamp(fade * 235f, 0, 255));
                _strokePaint.StrokeWidth = 2.5f + (1f - s.Z) * 2.5f;
                canvas.DrawPath(_ringPath, _strokePaint);
            }
        }
    }

    private void DrawLightningArcs(
        SKCanvas canvas,
        float cx,
        float cy,
        float minDim,
        ThemePalette pal,
        float glowIntensity)
    {
        float fov = minDim * 0.56f;
        _strokePaint.BlendMode = SKBlendMode.Plus;

        for (int i = 0; i < LightningBolts; i++)
        {
            ref readonly var bolt = ref _lightning[i];
            if (bolt.Life <= 0.01f) continue;

            float rad = 0.34f * fov / MathF.Max(0.08f, bolt.Z);
            SKColor col = pal.SampleSpectrum(bolt.ColorT);

            _boltPath.Reset();
            const int steps = 8;
            int seed = bolt.Seed;
            for (int k = 0; k <= steps; k++)
            {
                float t = (float)k / steps;
                float ang = Lerp(bolt.AngleA, bolt.AngleB, t) + _rollAngle;
                float jitter = (k == 0 || k == steps) ? 0f : (HashSigned(seed + k * 37) * 0.24f);
                float r = rad * (1.0f + jitter);
                float px = cx + FastCos(ang) * r;
                float py = cy + FastSin(ang) * r;
                if (k == 0) _boltPath.MoveTo(px, py);
                else _boltPath.LineTo(px, py);
            }

            if (glowIntensity > 0.15f)
            {
                _strokePaint.Color = col.WithAlpha((byte)Math.Clamp(bolt.Life * 125f * glowIntensity, 0, 190));
                _strokePaint.StrokeWidth = 5.5f * bolt.Life;
                canvas.DrawPath(_boltPath, _strokePaint);
            }

            _strokePaint.Color = BlendToWhite(col, 0.8f).WithAlpha((byte)Math.Clamp(bolt.Life * 255f, 0, 255));
            _strokePaint.StrokeWidth = 2.0f * bolt.Life;
            canvas.DrawPath(_boltPath, _strokePaint);
        }
    }

    private void DrawKineticRibbons(
        SKCanvas canvas,
        float cx,
        float cy,
        float minDim,
        AudioAnalysisSnapshot snap,
        ThemePalette pal,
        float glowIntensity,
        bool showMirrorReflection)
    {
        _strokePaint.BlendMode = SKBlendMode.Plus;

        SKColor leftCol = pal.SampleSpectrum((0.18f + _time * 0.11f) % 1f);
        SKColor rightCol = pal.SampleSpectrum((0.72f + _time * 0.11f) % 1f);

        DrawBatchedRibbon(canvas, cx, cy, minDim, _ribbonLeft, leftCol, glowIntensity, 1f, 1f);
        DrawBatchedRibbon(canvas, cx, cy, minDim, _ribbonRight, rightCol, glowIntensity, 1f, 1f);

        if (showMirrorReflection)
        {
            DrawBatchedRibbon(canvas, cx, cy, minDim, _ribbonLeft, pal.AccentGlow, glowIntensity * 0.65f, -1f, -1f);
            DrawBatchedRibbon(canvas, cx, cy, minDim, _ribbonRight, pal.PeakCapColor, glowIntensity * 0.65f, -1f, -1f);
        }

        // Orbiting waveform halo ring
        const int waveSamples = 64;
        float waveBaseR = minDim * (0.14f + _smoothBass * 0.08f + _kickRecoil * 0.03f);
        _ribbonPath.Reset();
        for (int i = 0; i <= waveSamples; i++)
        {
            float frac = (float)i / waveSamples;
            int idx = (int)(frac * (snap.WaveformLeft.Length - 1));
            float wSample = (snap.WaveformLeft[idx] + snap.WaveformRight[idx]) * 0.5f;
            float ang = frac * MathF.PI * 2f - _rollAngle * 1.6f;
            float r = waveBaseR * (1.0f + wSample * (0.55f + _smoothMid * 0.55f));
            float px = cx + FastCos(ang) * r;
            float py = cy + FastSin(ang) * r;
            if (i == 0) _ribbonPath.MoveTo(px, py);
            else _ribbonPath.LineTo(px, py);
        }
        _ribbonPath.Close();

        SKColor waveCol = pal.SampleSpectrum((_time * 0.22f + snap.SpectralCentroid * 0.5f) % 1f);
        if (glowIntensity > 0.15f)
        {
            _strokePaint.Color = waveCol.WithAlpha((byte)Math.Clamp(100 * glowIntensity, 20, 155));
            _strokePaint.StrokeWidth = 5.5f;
            canvas.DrawPath(_ribbonPath, _strokePaint);
        }
        _strokePaint.Color = BlendToWhite(waveCol, 0.55f).WithAlpha(235);
        _strokePaint.StrokeWidth = 2.0f + _smoothHigh * 1.2f;
        canvas.DrawPath(_ribbonPath, _strokePaint);
    }

    private void DrawBatchedRibbon(
        SKCanvas canvas,
        float cx,
        float cy,
        float minDim,
        RibbonPoint[] pts,
        SKColor color,
        float glowIntensity,
        float mirrorX,
        float mirrorY)
    {
        _ribbonPath.Reset();
        for (int i = 0; i < RibbonHistoryLen; i++)
        {
            float expand = 1.0f + i * 0.068f;
            float px = cx + pts[i].X * minDim * expand * mirrorX;
            float py = cy + pts[i].Y * minDim * expand * mirrorY;
            if (i == 0) _ribbonPath.MoveTo(px, py);
            else _ribbonPath.LineTo(px, py);
        }

        float w = 2.2f + pts[0].Energy * 2.6f;
        if (glowIntensity > 0.15f)
        {
            _strokePaint.Color = color.WithAlpha((byte)Math.Clamp(95f * glowIntensity, 15, 145));
            _strokePaint.StrokeWidth = w * 2.4f;
            canvas.DrawPath(_ribbonPath, _strokePaint);
        }

        _strokePaint.Color = BlendToWhite(color, 0.45f).WithAlpha(230);
        _strokePaint.StrokeWidth = w;
        canvas.DrawPath(_ribbonPath, _strokePaint);
    }

    private void DrawWarpParticles(
        SKCanvas canvas,
        int width,
        int height,
        float cx,
        float cy,
        float minDim,
        ThemePalette pal,
        float glowIntensity)
    {
        float fov = minDim * 0.58f;
        for (int b = 0; b < ParticleBuckets; b++)
            _particlePaths[b].Reset();

        for (int i = 0; i < ParticleCount; i++)
        {
            ref readonly var p = ref _particles[i];
            float invZ = fov / MathF.Max(0.03f, p.Z);
            float tailZ = p.PrevZ + (0.045f + _warpSpeed * 0.032f + p.Energy * 0.04f);
            float invPrevZ = fov / MathF.Max(0.035f, tailZ);

            float cos = FastCos(p.Angle);
            float sin = FastSin(p.Angle);

            float x1 = cx + cos * p.Radius * invZ;
            float y1 = cy + sin * p.Radius * invZ;
            float x2 = cx + cos * p.Radius * invPrevZ;
            float y2 = cy + sin * p.Radius * invPrevZ;

            if ((x1 < -30 || x1 > width + 30 || y1 < -30 || y1 > height + 30) &&
                (x2 < -30 || x2 > width + 30 || y2 < -30 || y2 > height + 30))
            {
                continue;
            }

            var path = _particlePaths[p.Bucket];
            path.MoveTo(x2, y2);
            path.LineTo(x1, y1);
        }

        _fastStrokePaint.BlendMode = SKBlendMode.Plus;
        byte alpha = (byte)Math.Clamp((185f + _hatSparkle * 65f) * (0.65f + glowIntensity * 0.45f), 80, 255);
        for (int b = 0; b < ParticleBuckets; b++)
        {
            SKColor col = pal.SampleSpectrum(((float)b / ParticleBuckets + _time * 0.14f) % 1.0f);
            _fastStrokePaint.Color = BlendToWhite(col, 0.45f).WithAlpha(alpha);
            _fastStrokePaint.StrokeWidth = 1.6f + (b * 0.45f) + _smoothBass * 0.6f;
            canvas.DrawPath(_particlePaths[b], _fastStrokePaint);
        }
    }

    private void DrawCentralPulseCore(
        SKCanvas canvas,
        float cx,
        float cy,
        float minDim,
        AudioAnalysisSnapshot snap,
        ThemePalette pal,
        float glowIntensity,
        float beatFlash)
    {
        // Stays completely steady on soft/ambient parts; slams ONLY on hard bass/kick beats!
        float beatDrive = Math.Clamp(_ballSlam * (0.45f + beatFlash * 0.65f), 0f, 1.5f);
        float coreR = minDim * (0.028f + beatDrive * 0.068f);
        SKColor innerCol = BlendToWhite(pal.SampleSpectrum((_time * 0.25f) % 1f), 0.78f);
        SKColor outerCol = pal.AccentGlow;

        _fillPaint.BlendMode = SKBlendMode.Plus;
        _fillPaint.Color = outerCol.WithAlpha((byte)Math.Clamp((48 + beatDrive * 110f) * (0.5f + glowIntensity * 0.7f), 20, 185));
        canvas.DrawCircle(cx, cy, coreR * 2.1f, _fillPaint);

        _fillPaint.Color = innerCol.WithAlpha((byte)Math.Clamp(140 + beatDrive * 115f, 120, 255));
        canvas.DrawCircle(cx, cy, coreR * 0.88f, _fillPaint);

        // Crisp rim ring only lights up on actual hard beat hits
        if (beatDrive > 0.08f)
        {
            _strokePaint.BlendMode = SKBlendMode.Plus;
            _strokePaint.Color = BlendToWhite(outerCol, 0.65f).WithAlpha((byte)Math.Clamp(beatDrive * 220f, 0, 255));
            _strokePaint.StrokeWidth = 1.5f + beatDrive * 2.5f;
            canvas.DrawCircle(cx, cy, coreR * 1.12f, _strokePaint);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float Lerp(float a, float b, float t) => a + (b - a) * t;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float HashSigned(int x)
    {
        x = (x << 13) ^ x;
        int n = (x * (x * x * 15731 + 789221) + 1376312589) & 0x7fffffff;
        return 1.0f - n / 1073741824.0f;
    }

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
        _fieldBitmap?.Dispose();
        _fieldBitmap = null;
        _ringPath.Dispose();
        _railPath.Dispose();
        _ribbonPath.Dispose();
        _boltPath.Dispose();
        for (int b = 0; b < ParticleBuckets; b++)
            _particlePaths[b].Dispose();
        _strokePaint.Dispose();
        _fastStrokePaint.Dispose();
        _fillPaint.Dispose();
        _blitPaint.Dispose();
    }
}
