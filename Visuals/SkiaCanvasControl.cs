using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using SkiaSharp;

namespace NulKastDeck.Visuals;

/// <summary>
/// Cross-platform (Linux X11/Wayland + Windows) 60 FPS SkiaSharp drawing surface for Avalonia 11.
/// Uses ISkiaSharpApiLeaseFeature to render directly onto Avalonia's native SKCanvas with zero copies.
/// </summary>
public sealed class SkiaCanvasControl : Control
{
    public event Action<SKCanvas, int, int>? RenderSurface;

    public double CurrentScale { get; private set; } = 1.0;

    public override void Render(DrawingContext context)
    {
        base.Render(context);

        if (Bounds.Width <= 1 || Bounds.Height <= 1)
            return;

        double scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1.0;
        CurrentScale = scale;

        context.Custom(new SkiaDrawOp(
            new Rect(0, 0, Bounds.Width, Bounds.Height),
            scale,
            RenderSurface));
    }

    private sealed class SkiaDrawOp : ICustomDrawOperation
    {
        private readonly double _scale;
        private readonly Action<SKCanvas, int, int>? _renderAction;

        public SkiaDrawOp(Rect bounds, double scale, Action<SKCanvas, int, int>? renderAction)
        {
            Bounds = bounds;
            _scale = scale;
            _renderAction = renderAction;
        }

        public Rect Bounds { get; }

        public void Dispose() { }

        public bool HitTest(Point p) => Bounds.Contains(p);

        public bool Equals(ICustomDrawOperation? other) => false;

        public void Render(ImmediateDrawingContext context)
        {
            if (_renderAction == null)
                return;

            var leaseFeature = context.TryGetFeature<ISkiaSharpApiLeaseFeature>();
            if (leaseFeature == null)
                return;

            using var lease = leaseFeature.Lease();
            var canvas = lease.SkCanvas;

            int pixelW = Math.Max(1, (int)Math.Round(Bounds.Width * _scale));
            int pixelH = Math.Max(1, (int)Math.Round(Bounds.Height * _scale));

            canvas.Save();
            // Avalonia's ImmediateDrawingContext is already scaled by RenderScaling,
            // so divide by _scale so our renderer draws in crisp 1:1 physical pixels.
            if (_scale > 0.01 && Math.Abs(_scale - 1.0) > 0.001)
            {
                float inv = (float)(1.0 / _scale);
                canvas.Scale(inv, inv);
            }

            canvas.ClipRect(new SKRect(0, 0, pixelW, pixelH));
            _renderAction(canvas, pixelW, pixelH);
            canvas.Restore();
        }
    }
}
