using System.Runtime.CompilerServices;
using SkiaSharp;
using NulKastDeck.Audio;

namespace NulKastDeck.Visuals;

/// <summary>
/// Mode 6: Hyperdrive Vortex — High-velocity 3D kinetic audio tunnel with beat-driven
/// camera banking/recoil, velocity-warped plasma backdrop, frequency-sculpted flying
/// warp rings, whip-like stereo plasma ribbons, snare lightning arcs, shockwave rings,
/// and 360 hyperspace streak particles.
/// </summary>
public sealed class HyperdriveVortexEngine : IDisposable
{
    private const int RingCount = 28;
    private const int RingSegments = 48;
    private const int RailCount = 12;
    private const int ParticleCount = 360;
    private const int ShockwaveCount = 10;
    private const int RibbonHistoryLen = 22;
    private const int LightningBolts = 6;

    private struct WarpParticle
    {
        public float Angle;
        public float Radius;
        public float Z;       // 0.03 (near camera) .. 1.6 (far)
        public float PrevZ;
        public float Speed;
        public float Spin;
        public float ColorT;
        public float Size;
        public float Energy;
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

    // Projected ring screen-space cache for rails & fast vector rendering [RingCount, RingSegments]
    private readonly SKPoint[,] _ringPoints = new SKPoint[RingCount, RingSegments];
    private readonly float[] _ringDepths = new float[RingCount];
    private readonly float[] _ringAngles = new float[RingCount];
    private readonly float[] _ringEnergies = new float[RingCount];

    private readonly Random _rng = new(42077);
    private readonly float[] _spectrumCache = new float[AudioAnalysisSnapshot.BinCount];
    private readonly float[] _chromaSmooth = new float[12];

    // Scaled plasma backdrop bitmap (100% CPU-safe Parallel.For, zero SKRuntimeEffect)
    private SKBitmap? _fieldBitmap;
    private int _fieldW;
    private int _fieldH;

    // Reusable Skia objects (zero hot-loop GC)
    private readonly SKPath _ringPath = new();
    private readonly SKPath _ribbonPath = new();
    private readonly SKPath _boltPath = new();
    private readonly SKPaint _strokePaint = new() { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeCap = SKStrokeCap.Round, StrokeJoin = SKStrokeJoin.Round };
    private readonly SKPaint _fillPaint = new() { IsAntialias = true, Style = SKPaintStyle.Fill };
    private readonly SKPaint _blitPaint = new() { FilterQuality = SKFilterQuality.Medium, IsAntialias = false };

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
    private float _snareFlash;
    private float _hatSparkle;
    private float _ribbonPhase;
    private int _shockwaveCursor;
    private int _lightningCursor;

    public float CurrentWarpFactor => _warpSpeed;

    public HyperdriveVortexEngine()
    {
        for (int i = 0; i < ParticleCount; i++)
        {
            RespawnParticle(ref _particles[i], randomDepth: true);
        }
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

        UpdatePhysics(snap, beatFlashIntensity);

        float cx = width * 0.5f + _camOrbitX * width * 0.14f + _camShakeX;
        float cy = height * 0.5f + _camOrbitY * height * 0.14f + _camShakeY;
        float minDim = MathF.Min(width, height);

        // 1. Multithreaded velocity-warped plasma tunnel backdrop
        RenderPlasmaBackdrop(canvas, width, height, cx, cy, pal, snap, glowIntensity, beatFlashIntensity);

        // 2. Compute 3D perspective tunnel rings (sorted back-to-front)
        ComputeAndDrawTunnel(canvas, width, height, cx, cy, minDim, snap, pal, glowIntensity, bandCount);

        // 3. Expanding beat-driven 3D shockwave rings
        DrawShockwaves(canvas, cx, cy, minDim, pal, glowIntensity);

        // 4. Snare-triggered high-voltage plasma lightning arcs across tunnel walls
        DrawLightningArcs(canvas, cx, cy, minDim, pal, glowIntensity);

        // 5. Whip-like dual stereo kinetic plasma ribbons (+ optional mirror symmetry)
        DrawKineticRibbons(canvas, cx, cy, minDim, snap, pal, glowIntensity, showMirrorReflection);

        // 6. 360 high-velocity hyperspace streak particles
        DrawWarpParticles(canvas, width, height, cx, cy, minDim, pal, glowIntensity);

        // 7. Central kinetic reactor core / focal pulse
        DrawCentralPulseCore(canvas, cx, cy, minDim, snap, pal, glowIntensity, beatFlashIntensity);
    }

    private void UpdatePhysics(AudioAnalysisSnapshot snap, float beatFlash)
    {
        const float dt = 0.0167f;

        // Fast attack, fluid release energy followers
        _smoothBass = Lerp(_smoothBass, snap.BassEnergy, snap.BassEnergy > _smoothBass ? 0.45f : 0.14f);
        _smoothMid = Lerp(_smoothMid, snap.MidEnergy, snap.MidEnergy > _smoothMid ? 0.40f : 0.15f);
        _smoothHigh = Lerp(_smoothHigh, snap.HighEnergy, snap.HighEnergy > _smoothHigh ? 0.48f : 0.18f);

        for (int i = 0; i < _spectrumCache.Length; i++)
        {
            float target = snap.SmoothedSpectrum[i];
            _spectrumCache[i] = Lerp(_spectrumCache[i], target, target > _spectrumCache[i] ? 0.52f : 0.22f);
        }

        for (int c = 0; c < 12; c++)
        {
            _chromaSmooth[c] = Lerp(_chromaSmooth[c], snap.Chroma[c], 0.28f);
        }

        // Kick / Snare / Hat kinetic impulses
        if (snap.IsKickFrame)
        {
            _kickRecoil = MathF.Min(1.5f, _kickRecoil + 0.85f + snap.KickPulse * 0.55f);
            SpawnShockwave(0.85f + snap.BassEnergy * 0.45f, _time * 0.23f % 1f, sides: 0);

            // Surge particles forward on every kick
            for (int i = 0; i < ParticleCount; i++)
            {
                _particles[i].Energy = MathF.Min(1.6f, _particles[i].Energy + 0.45f);
            }
        }
        else
        {
            _kickRecoil *= 0.84f;
        }

        if (snap.IsSnareFrame)
        {
            _snareFlash = MathF.Min(1.4f, _snareFlash + 0.9f);
            SpawnShockwave(0.65f + snap.SnarePulse * 0.4f, (_time * 0.37f + 0.45f) % 1f, sides: 6);
            SpawnLightning(snap.SnarePulse);
            SpawnLightning(snap.SnarePulse * 0.85f);

            // Reverse or kick roll velocity for dramatic banking
            float dir = (_rng.NextDouble() > 0.5) ? 1f : -1f;
            _rollVelocity += dir * (1.25f + snap.SnarePulse * 1.4f);
        }
        else
        {
            _snareFlash *= 0.82f;
        }

        if (snap.IsHatFrame)
        {
            _hatSparkle = MathF.Min(1.2f, _hatSparkle + 0.65f);
        }
        else
        {
            _hatSparkle *= 0.85f;
        }

        // Hyper-responsive forward warp speed
        float targetWarp = 0.85f
            + _smoothBass * 3.4f
            + _smoothMid * 1.4f
            + snap.KickPulse * 2.6f
            + snap.BeatPulse * 1.6f * beatFlash;
        _warpSpeed = Lerp(_warpSpeed, targetWarp, targetWarp > _warpSpeed ? 0.35f : 0.08f);

        _time += dt * (1.0f + _smoothMid * 1.25f + _smoothBass * 0.85f);
        _tunnelZ += dt * (0.48f + _warpSpeed * 0.52f);

        // Dynamic camera banking & stereo-driven figure-8 swoop
        float stereoTilt = (snap.RightRms - snap.LeftRms) * 2.4f;
        float targetRollVel = MathF.Sin(_time * 0.72f) * (0.55f + _smoothMid * 1.4f) + stereoTilt * 1.1f;
        _rollVelocity = Lerp(_rollVelocity, targetRollVel, 0.08f);
        _rollVelocity = Math.Clamp(_rollVelocity, -3.6f, 3.6f);
        _rollAngle += _rollVelocity * dt;

        // Expressive camera orbit (curves through the tunnel like a roller coaster!)
        float orbitAmp = 0.38f + _smoothBass * 0.42f + snap.StereoWidth * 0.35f;
        float targetCamX = MathF.Sin(_time * 0.95f) * orbitAmp + stereoTilt * 0.35f;
        float targetCamY = MathF.Cos(_time * 1.32f) * orbitAmp * 0.82f + MathF.Sin(_time * 0.55f) * 0.22f;
        _camOrbitX = Lerp(_camOrbitX, targetCamX, 0.11f);
        _camOrbitY = Lerp(_camOrbitY, targetCamY, 0.11f);

        // Punchy camera shake on kick + snare hits
        float shakeMag = (_kickRecoil * 14f + _snareFlash * 9f) * (0.45f + beatFlash * 0.75f);
        _camShakeX = ((float)_rng.NextDouble() * 2f - 1f) * shakeMag;
        _camShakeY = ((float)_rng.NextDouble() * 2f - 1f) * shakeMag;

        // Advance shockwaves
        for (int i = 0; i < ShockwaveCount; i++)
        {
            if (!_shockwaves[i].Active) continue;
            _shockwaves[i].Z -= dt * _shockwaves[i].Speed * (0.7f + _warpSpeed * 0.42f);
            _shockwaves[i].Rotation += dt * (1.4f + _smoothMid * 1.8f);
            if (_shockwaves[i].Z <= 0.03f)
                _shockwaves[i].Active = false;
        }

        // Advance lightning bolts
        for (int i = 0; i < LightningBolts; i++)
        {
            if (_lightning[i].Life > 0f)
                _lightning[i].Life = MathF.Max(0f, _lightning[i].Life - dt * 5.2f);
        }

        // Advance 360 warp particles
        float pSpeedScale = dt * (0.45f + _warpSpeed * 0.58f);
        for (int i = 0; i < ParticleCount; i++)
        {
            ref var p = ref _particles[i];
            p.PrevZ = p.Z;
            p.Z -= p.Speed * pSpeedScale * (1.0f + p.Energy * 0.75f);
            p.Angle += (p.Spin + _rollVelocity * 0.32f) * dt;
            p.Energy *= 0.93f;
            if (p.Z <= 0.025f)
            {
                RespawnParticle(ref p, randomDepth: false);
            }
        }

        // Update whip-like stereo ribbon trails
        _ribbonPhase += dt * (2.6f + _smoothMid * 3.8f + _smoothHigh * 2.5f + snap.KickPulse * 2.0f);
        for (int i = RibbonHistoryLen - 1; i > 0; i--)
        {
            _ribbonLeft[i] = _ribbonLeft[i - 1];
            _ribbonRight[i] = _ribbonRight[i - 1];
        }

        float waveL = snap.WaveformLeft[0];
        float waveR = snap.WaveformRight[0];
        for (int k = 1; k < 16; k++)
        {
            waveL += snap.WaveformLeft[k * 16];
            waveR += snap.WaveformRight[k * 16];
        }
        waveL /= 16f;
        waveR /= 16f;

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

    private void RespawnParticle(ref WarpParticle p, bool randomDepth)
    {
        p.Angle = (float)(_rng.NextDouble() * Math.PI * 2.0);
        p.Radius = 0.18f + (float)_rng.NextDouble() * 0.95f;
        p.Z = randomDepth ? 0.08f + (float)_rng.NextDouble() * 1.45f : 1.15f + (float)_rng.NextDouble() * 0.45f;
        p.PrevZ = p.Z;
        p.Speed = 0.55f + (float)_rng.NextDouble() * 1.15f;
        p.Spin = ((float)_rng.NextDouble() - 0.5f) * 1.8f;
        p.ColorT = (float)_rng.NextDouble();
        p.Size = 1.2f + (float)_rng.NextDouble() * 2.4f;
        p.Energy = 0.2f;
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
        int fw = Math.Clamp(width / 4, 120, 320);
        int fh = Math.Clamp(height / 4, 72, 180);

        if (_fieldBitmap == null || _fieldW != fw || _fieldH != fh)
        {
            _fieldBitmap?.Dispose();
            _fieldBitmap = new SKBitmap(fw, fh, SKColorType.Bgra8888, SKAlphaType.Opaque);
            _fieldW = fw;
            _fieldH = fh;
        }

        // Pre-sample a 64-entry theme LUT for blazing-fast inner pixel loop
        Span<uint> lutR = stackalloc uint[64];
        Span<uint> lutG = stackalloc uint[64];
        Span<uint> lutB = stackalloc uint[64];
        for (int i = 0; i < 64; i++)
        {
            var c = pal.SampleSpectrum(i / 63f);
            lutR[i] = c.Red;
            lutG[i] = c.Green;
            lutB[i] = c.Blue;
        }

        uint[] lutRArr = lutR.ToArray();
        uint[] lutGArr = lutG.ToArray();
        uint[] lutBArr = lutB.ToArray();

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
        float glowBoost = 0.55f + glowIntensity * 0.75f;

        byte bgR = pal.BackgroundBottom.Red;
        byte bgG = pal.BackgroundBottom.Green;
        byte bgB = pal.BackgroundBottom.Blue;

        IntPtr pixelsPtr = _fieldBitmap.GetPixels();
        int rowBytes = _fieldBitmap.RowBytes;

        Parallel.For(0, fh, y =>
        {
            byte* row = (byte*)pixelsPtr + y * rowBytes;
            float dy = ((y + 0.5f) / fh) - ncy;

            for (int x = 0; x < fw; x++)
            {
                float dx = (((x + 0.5f) / fw) - ncx) * aspect;
                float distSq = dx * dx + dy * dy + 0.0018f;
                float dist = MathF.Sqrt(distSq);

                // Perspective tunnel depth coordinate (1 / r)
                float invR = 0.24f / (dist + 0.055f);
                float angle = MathF.Atan2(dy, dx) + roll + invR * (0.28f + mid * 0.45f);

                // Kinetic streaming plasma bands + radial speed streaks
                float stream = MathF.Sin(invR * 5.2f - tz * 2.2f);
                float spokes = MathF.Sin(angle * 6.0f + MathF.Sin(invR * 2.4f - t * 2.8f) * 1.4f);
                float harmonic = MathF.Cos(angle * 3.0f - invR * 3.5f + tz * 1.5f);

                float field = (stream * 0.45f + spokes * 0.35f + harmonic * 0.20f) * 0.5f + 0.5f;
                float energy = field * field * (0.34f + bass * 0.55f + high * 0.28f + flash * 0.45f) * glowBoost;

                // Bright vanishing-point core + subtle outer vignette
                float coreGlow = MathF.Exp(-dist * (3.8f - bass * 1.1f)) * (0.55f + _kickRecoil * 0.55f);
                float vig = Math.Clamp(1.15f - dist * 0.55f, 0.18f, 1.0f);
                float intensity = Math.Clamp((energy + coreGlow) * vig, 0f, 1.25f);

                int lutIdx = (int)((angle * 0.1591549f + invR * 0.12f + t * 0.18f) * 64f) & 63;
                float r = bgR + lutRArr[lutIdx] * intensity;
                float g = bgG + lutGArr[lutIdx] * intensity;
                float b = bgB + lutBArr[lutIdx] * intensity;

                int idx = x * 4;
                row[idx + 0] = (byte)Math.Clamp(b, 0f, 255f);
                row[idx + 1] = (byte)Math.Clamp(g, 0f, 255f);
                row[idx + 2] = (byte)Math.Clamp(r, 0f, 255f);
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
        AudioAnalysisSnapshot snap,
        ThemePalette pal,
        float glowIntensity,
        int bandCount)
    {
        float fov = minDim * (0.56f + _kickRecoil * 0.06f);
        float zFrac = _tunnelZ % 1.0f;

        // 1. Project all rings from far (index 0) to near (index RingCount - 1)
        for (int r = 0; r < RingCount; r++)
        {
            // Normalized depth: far = 1.05, near = 0.055
            float progress = (r + zFrac) / RingCount; // 0 (far) -> 1 (near)
            float z = MathF.Pow(1.0f - progress, 1.55f) * 1.18f + 0.052f;
            _ringDepths[r] = z;

            // Curved tunnel path (snakes dynamically through 3D space!)
            float curveX = MathF.Sin(_time * 1.25f + z * 2.8f) * z * width * 0.24f;
            float curveY = MathF.Cos(_time * 1.05f + z * 2.3f) * z * height * 0.20f;
            float ringCx = cx + curveX;
            float ringCy = cy + curveY;

            // Ring twist & audio energy
            float twist = _rollAngle + z * (1.85f + _smoothMid * 1.6f) + MathF.Sin(_time * 0.8f + z * 2.0f) * 0.45f;
            _ringAngles[r] = twist;

            int binSample = Math.Clamp((int)((1f - progress) * 48f), 0, AudioAnalysisSnapshot.BinCount - 1);
            float ringBassBoost = _spectrumCache[binSample] * 0.45f + _smoothBass * 0.35f;
            _ringEnergies[r] = ringBassBoost;

            float baseRadius = (0.34f + ringBassBoost * 0.22f + _kickRecoil * 0.08f) * fov / z;

            for (int s = 0; s < RingSegments; s++)
            {
                float frac = (float)s / RingSegments;
                float theta = frac * MathF.PI * 2f + twist;

                // Mirror-symmetrical spectrum lookup around the ring so the tunnel morphs organically
                float sym = frac < 0.5f ? frac * 2f : (1f - frac) * 2f;
                int specIdx = Math.Clamp((int)(sym * Math.Min(bandCount, AudioAnalysisSnapshot.BinCount - 1)), 0, AudioAnalysisSnapshot.BinCount - 1);
                float mag = _spectrumCache[specIdx];
                float side = snap.SideSpectrum[specIdx];

                // Harmonic flower/polygon morphing + spectrum spikes
                float morph = MathF.Sin(theta * 4f - _time * 3.2f) * (0.04f + _smoothMid * 0.11f)
                            + MathF.Cos(theta * 6f + _time * 2.4f) * (0.025f + _smoothHigh * 0.07f);
                float rad = baseRadius * (1.0f + morph + mag * 0.42f + side * 0.16f);

                _ringPoints[r, s] = new SKPoint(
                    ringCx + MathF.Cos(theta) * rad,
                    ringCy + MathF.Sin(theta) * rad);
            }
        }

        // 2. Draw longitudinal warp speed rails connecting far -> near rings
        _strokePaint.BlendMode = SKBlendMode.Plus;
        int segStep = RingSegments / RailCount;
        for (int rail = 0; rail < RailCount; rail++)
        {
            int s = rail * segStep;
            float colorT = ((float)rail / RailCount + _time * 0.14f) % 1.0f;
            SKColor railCol = pal.SampleSpectrum(colorT);

            _ringPath.Reset();
            _ringPath.MoveTo(_ringPoints[0, s]);
            for (int r = 1; r < RingCount; r++)
            {
                _ringPath.LineTo(_ringPoints[r, s]);
            }

            byte alpha = (byte)Math.Clamp(70 + (_smoothMid * 95f + _smoothHigh * 60f) * (0.5f + glowIntensity * 0.7f), 40, 210);
            _strokePaint.Color = railCol.WithAlpha(alpha);
            _strokePaint.StrokeWidth = 1.15f + _smoothBass * 1.4f;
            canvas.DrawPath(_ringPath, _strokePaint);
        }

        // 3. Draw depth-sorted tunnel rings with additive neon glow
        for (int r = 0; r < RingCount; r++)
        {
            float z = _ringDepths[r];
            float depthFade = Math.Clamp(1.18f - z * 0.88f, 0.06f, 1.0f);
            float colorT = ((1.0f - z * 0.75f) + _time * 0.18f) % 1.0f;
            if (colorT < 0f) colorT += 1f;

            SKColor ringColor = pal.SampleSpectrum(colorT);
            float ringBoost = 0.65f + _ringEnergies[r] * 1.1f + _kickRecoil * 0.35f;

            _ringPath.Reset();
            _ringPath.MoveTo(_ringPoints[r, 0]);
            for (int s = 1; s < RingSegments; s++)
            {
                _ringPath.LineTo(_ringPoints[r, s]);
            }
            _ringPath.Close();

            // Outer soft additive halo (only on closer/brighter rings to stay fast at 60 FPS)
            if (glowIntensity > 0.08f && depthFade > 0.22f)
            {
                byte haloAlpha = (byte)Math.Clamp(depthFade * 85f * glowIntensity * ringBoost, 10, 150);
                _strokePaint.Color = ringColor.WithAlpha(haloAlpha);
                _strokePaint.StrokeWidth = (4.5f + depthFade * 6.5f) * (0.6f + glowIntensity * 0.6f);
                canvas.DrawPath(_ringPath, _strokePaint);
            }

            // Crisp luminous core ring
            byte coreAlpha = (byte)Math.Clamp(depthFade * 235f * ringBoost, 18, 255);
            _strokePaint.Color = BlendToWhite(ringColor, depthFade * 0.35f + _snareFlash * 0.25f).WithAlpha(coreAlpha);
            _strokePaint.StrokeWidth = 1.2f + depthFade * 2.8f + _smoothBass * 1.2f;
            canvas.DrawPath(_ringPath, _strokePaint);
        }
    }

    private void DrawShockwaves(
        SKCanvas canvas,
        float cx,
        float cy,
        float minDim,
        ThemePalette pal,
        float glowIntensity)
    {
        float fov = minDim * 0.58f;
        _strokePaint.BlendMode = SKBlendMode.Plus;

        for (int i = 0; i < ShockwaveCount; i++)
        {
            ref readonly var s = ref _shockwaves[i];
            if (!s.Active) continue;

            float radius = 0.32f * fov / MathF.Max(0.04f, s.Z);
            float fade = Math.Clamp(1.0f - MathF.Abs(s.Z - 0.35f) * 1.25f, 0.05f, 1.0f) * s.Intensity;
            SKColor col = pal.SampleSpectrum(s.ColorT);

            if (s.Sides <= 0)
            {
                // Pure circular bass shockwave
                if (glowIntensity > 0.1f)
                {
                    _strokePaint.Color = col.WithAlpha((byte)Math.Clamp(fade * 110f * glowIntensity, 0, 200));
                    _strokePaint.StrokeWidth = 10f + (1f - s.Z) * 14f;
                    canvas.DrawCircle(cx, cy, radius, _strokePaint);
                }

                _strokePaint.Color = BlendToWhite(col, 0.55f).WithAlpha((byte)Math.Clamp(fade * 245f, 0, 255));
                _strokePaint.StrokeWidth = 2.5f + (1f - s.Z) * 4.5f;
                canvas.DrawCircle(cx, cy, radius, _strokePaint);
            }
            else
            {
                // Polygonal snare shockwave
                _ringPath.Reset();
                for (int k = 0; k < s.Sides; k++)
                {
                    float ang = s.Rotation + k * MathF.PI * 2f / s.Sides;
                    float px = cx + MathF.Cos(ang) * radius;
                    float py = cy + MathF.Sin(ang) * radius;
                    if (k == 0) _ringPath.MoveTo(px, py);
                    else _ringPath.LineTo(px, py);
                }
                _ringPath.Close();

                _strokePaint.Color = BlendToWhite(col, 0.65f).WithAlpha((byte)Math.Clamp(fade * 235f, 0, 255));
                _strokePaint.StrokeWidth = 2.8f + (1f - s.Z) * 4f;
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
            const int steps = 10;
            int seed = bolt.Seed;
            for (int k = 0; k <= steps; k++)
            {
                float t = (float)k / steps;
                float ang = Lerp(bolt.AngleA, bolt.AngleB, t) + _rollAngle;
                float jitter = (k == 0 || k == steps) ? 0f : (HashSigned(seed + k * 37) * 0.24f);
                float r = rad * (1.0f + jitter);
                float px = cx + MathF.Cos(ang) * r;
                float py = cy + MathF.Sin(ang) * r;
                if (k == 0) _boltPath.MoveTo(px, py);
                else _boltPath.LineTo(px, py);
            }

            if (glowIntensity > 0.1f)
            {
                _strokePaint.Color = col.WithAlpha((byte)Math.Clamp(bolt.Life * 140f * glowIntensity, 0, 220));
                _strokePaint.StrokeWidth = 7.5f * bolt.Life;
                canvas.DrawPath(_boltPath, _strokePaint);
            }

            _strokePaint.Color = BlendToWhite(col, 0.8f).WithAlpha((byte)Math.Clamp(bolt.Life * 255f, 0, 255));
            _strokePaint.StrokeWidth = 2.2f * bolt.Life;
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

        DrawSingleRibbon(canvas, cx, cy, minDim, _ribbonLeft, leftCol, glowIntensity, mirrorX: 1f, mirrorY: 1f);
        DrawSingleRibbon(canvas, cx, cy, minDim, _ribbonRight, rightCol, glowIntensity, mirrorX: 1f, mirrorY: 1f);

        if (showMirrorReflection)
        {
            DrawSingleRibbon(canvas, cx, cy, minDim, _ribbonLeft, pal.AccentGlow, glowIntensity * 0.7f, mirrorX: -1f, mirrorY: -1f);
            DrawSingleRibbon(canvas, cx, cy, minDim, _ribbonRight, pal.PeakCapColor, glowIntensity * 0.7f, mirrorX: -1f, mirrorY: -1f);
        }

        // High-energy orbiting waveform halo ring right around the focal center
        int waveSamples = 96;
        float waveBaseR = minDim * (0.14f + _smoothBass * 0.08f + _kickRecoil * 0.03f);
        _ribbonPath.Reset();
        for (int i = 0; i <= waveSamples; i++)
        {
            float frac = (float)i / waveSamples;
            int idx = (int)(frac * (snap.WaveformLeft.Length - 1));
            float wSample = (snap.WaveformLeft[idx] + snap.WaveformRight[idx]) * 0.5f;
            float ang = frac * MathF.PI * 2f - _rollAngle * 1.6f;
            float r = waveBaseR * (1.0f + wSample * (0.55f + _smoothMid * 0.55f));
            float px = cx + MathF.Cos(ang) * r;
            float py = cy + MathF.Sin(ang) * r;
            if (i == 0) _ribbonPath.MoveTo(px, py);
            else _ribbonPath.LineTo(px, py);
        }
        _ribbonPath.Close();

        SKColor waveCol = pal.SampleSpectrum((_time * 0.22f + snap.SpectralCentroid * 0.5f) % 1f);
        if (glowIntensity > 0.1f)
        {
            _strokePaint.Color = waveCol.WithAlpha((byte)Math.Clamp(115 * glowIntensity, 20, 180));
            _strokePaint.StrokeWidth = 6.5f;
            canvas.DrawPath(_ribbonPath, _strokePaint);
        }
        _strokePaint.Color = BlendToWhite(waveCol, 0.55f).WithAlpha(235);
        _strokePaint.StrokeWidth = 2.0f + _smoothHigh * 1.4f;
        canvas.DrawPath(_ribbonPath, _strokePaint);
    }

    private void DrawSingleRibbon(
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
        for (int i = 0; i < RibbonHistoryLen - 1; i++)
        {
            float fade = 1.0f - (float)i / RibbonHistoryLen;
            // Expand older trail points slightly outward so trails look like they rush past the camera!
            float expandA = 1.0f + i * 0.065f;
            float expandB = 1.0f + (i + 1) * 0.065f;

            float x1 = cx + pts[i].X * minDim * expandA * mirrorX;
            float y1 = cy + pts[i].Y * minDim * expandA * mirrorY;
            float x2 = cx + pts[i + 1].X * minDim * expandB * mirrorX;
            float y2 = cy + pts[i + 1].Y * minDim * expandB * mirrorY;

            float widthBase = (1.6f + pts[i].Energy * 4.5f) * fade;

            if (glowIntensity > 0.1f)
            {
                _strokePaint.Color = color.WithAlpha((byte)Math.Clamp(fade * 105f * glowIntensity, 0, 185));
                _strokePaint.StrokeWidth = widthBase * 2.8f;
                canvas.DrawLine(x1, y1, x2, y2, _strokePaint);
            }

            _strokePaint.Color = BlendToWhite(color, fade * 0.55f).WithAlpha((byte)Math.Clamp(fade * 245f, 0, 255));
            _strokePaint.StrokeWidth = widthBase;
            canvas.DrawLine(x1, y1, x2, y2, _strokePaint);
        }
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
        _strokePaint.BlendMode = SKBlendMode.Plus;

        for (int i = 0; i < ParticleCount; i++)
        {
            ref readonly var p = ref _particles[i];
            float invZ = fov / MathF.Max(0.025f, p.Z);
            // Stretch streak length dramatically with warp speed and kick energy
            float tailZ = p.PrevZ + (0.045f + _warpSpeed * 0.032f + p.Energy * 0.04f);
            float invPrevZ = fov / MathF.Max(0.03f, tailZ);

            float cos = MathF.Cos(p.Angle);
            float sin = MathF.Sin(p.Angle);

            float x1 = cx + cos * p.Radius * invZ;
            float y1 = cy + sin * p.Radius * invZ;
            float x2 = cx + cos * p.Radius * invPrevZ;
            float y2 = cy + sin * p.Radius * invPrevZ;

            if ((x1 < -40 || x1 > width + 40 || y1 < -40 || y1 > height + 40) &&
                (x2 < -40 || x2 > width + 40 || y2 < -40 || y2 > height + 40))
            {
                continue;
            }

            float proximity = Math.Clamp(1.15f - p.Z * 0.72f, 0.08f, 1.0f);
            SKColor col = pal.SampleSpectrum((p.ColorT + _time * 0.12f) % 1.0f);
            byte alpha = (byte)Math.Clamp(proximity * (195f + _hatSparkle * 60f) * (0.65f + glowIntensity * 0.45f), 20, 255);

            _strokePaint.Color = BlendToWhite(col, proximity * 0.55f + p.Energy * 0.35f).WithAlpha(alpha);
            _strokePaint.StrokeWidth = p.Size * (0.55f + proximity * 1.15f);
            canvas.DrawLine(x2, y2, x1, y1, _strokePaint);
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
        float coreR = minDim * (0.055f + _smoothBass * 0.075f + _kickRecoil * 0.045f);
        SKColor innerCol = BlendToWhite(pal.SampleSpectrum((_time * 0.25f) % 1f), 0.72f);
        SKColor outerCol = pal.AccentGlow;

        using var shader = SKShader.CreateRadialGradient(
            new SKPoint(cx, cy),
            coreR * 2.6f,
            new[]
            {
                innerCol.WithAlpha((byte)Math.Clamp(175 + snap.BeatPulse * beatFlash * 80f, 120, 255)),
                outerCol.WithAlpha((byte)Math.Clamp(95 * (0.5f + glowIntensity * 0.7f), 20, 175)),
                SKColors.Transparent
            },
            new[] { 0f, 0.42f, 1f },
            SKShaderTileMode.Clamp);

        _fillPaint.BlendMode = SKBlendMode.Plus;
        _fillPaint.Shader = shader;
        canvas.DrawCircle(cx, cy, coreR * 2.6f, _fillPaint);
        _fillPaint.Shader = null;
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
        _ribbonPath.Dispose();
        _boltPath.Dispose();
        _strokePaint.Dispose();
        _fillPaint.Dispose();
        _blitPaint.Dispose();
    }
}
