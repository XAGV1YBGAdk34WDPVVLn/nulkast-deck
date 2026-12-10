using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using SkiaSharp;
using NulKastDeck.Audio;
using NulKastDeck.Audio.Dsp;
using NulKastDeck.Models;
using NulKastDeck.Visuals;

namespace NulKastDeck;

public partial class VisualizerPopoutWindow : Window
{
    private readonly SkiaVisualizerRenderer _renderer;
    private readonly AudioAnalysisSnapshot _snapshot;
    private readonly BiquadEqChain _eqChain;
    private readonly IReadOnlyList<EqBand> _bands;
    private readonly Action _onEqChanged;

    private readonly DispatcherTimer _hudHideTimer;
    private bool _isFullscreen;
    private bool _isSyncing;
    private int _draggingBandIndex = -1;
    private DateTime _lastClickTime = DateTime.MinValue;

    public VisualizerPopoutWindow(
        SkiaVisualizerRenderer renderer,
        AudioAnalysisSnapshot snapshot,
        BiquadEqChain eqChain,
        IReadOnlyList<EqBand> bands,
        Action onEqChanged,
        bool startFullscreen = false)
    {
        _renderer = renderer;
        _snapshot = snapshot;
        _eqChain = eqChain;
        _bands = bands;
        _onEqChanged = onEqChanged;

        InitializeComponent();
        try { Icon = AppIconGenerator.CreateWindowIcon(); } catch { }

        PopoutSkiaCanvas.RenderSurface += (canvas, w, h) =>
            _renderer.Render(canvas, w, h, _snapshot, _eqChain, _bands);

        _isSyncing = true;
        CmbPopoutMode.ItemsSource = VisualizerPalettes.ModeItems;
        CmbPopoutMode.SelectedItem = VisualizerPalettes.ModeItems.FirstOrDefault(m => m.Mode == _renderer.Mode);

        CmbPopoutRtaStyle.ItemsSource = VisualizerPalettes.RtaStyleItems;
        CmbPopoutRtaStyle.SelectedItem = VisualizerPalettes.RtaStyleItems.FirstOrDefault(s => s.Style == _renderer.RtaStyle);
        UpdatePopoutRtaEnabledState(_renderer.Mode == VisualizerMode.StudioRtaEq);

        CmbPopoutTheme.ItemsSource = VisualizerPalettes.ThemeItems;
        CmbPopoutTheme.SelectedItem = VisualizerPalettes.ThemeItems.FirstOrDefault(t => t.Theme == _renderer.Theme);

        ChkPopoutEqOverlay.IsChecked = _renderer.ShowEqCurveOverlay;
        _isSyncing = false;

        _hudHideTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(2.6)
        };
        _hudHideTimer.Tick += (_, _) =>
        {
            if (_isFullscreen && !HudBar.IsPointerOver)
            {
                HudBar.IsVisible = false;
            }
            _hudHideTimer.Stop();
        };

        Closed += (_, _) => _hudHideTimer.Stop();

        if (startFullscreen)
        {
            Opened += (_, _) => EnterFullscreen();
        }
    }

    public bool IsFullscreen => _isFullscreen;

    public void InvalidateVisualizer()
    {
        PopoutSkiaCanvas.InvalidateVisual();
    }

    public void EnterFullscreen()
    {
        if (_isFullscreen) return;
        _isFullscreen = true;
        SystemDecorations = SystemDecorations.None;
        WindowState = WindowState.FullScreen;
        BtnToggleFullscreen.Content = "❐ Windowed (F11)";
        ShowHudTemporarily();
    }

    public void ExitFullscreen()
    {
        if (!_isFullscreen) return;
        _isFullscreen = false;
        WindowState = WindowState.Normal;
        SystemDecorations = SystemDecorations.Full;
        BtnToggleFullscreen.Content = "⛶ Fullscreen (F11)";
        HudBar.IsVisible = true;
        _hudHideTimer.Stop();
    }

    public void ToggleFullscreen()
    {
        if (_isFullscreen) ExitFullscreen();
        else EnterFullscreen();
    }

    private void ShowHudTemporarily()
    {
        HudBar.IsVisible = true;
        if (_isFullscreen)
        {
            _hudHideTimer.Stop();
            _hudHideTimer.Start();
        }
    }

    private void Window_PointerMoved(object? sender, PointerEventArgs e)
    {
        if (_isFullscreen) ShowHudTemporarily();
    }

    private void Window_KeyDown(object? sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape:
                if (_isFullscreen) ExitFullscreen();
                else Close();
                e.Handled = true;
                break;

            case Key.F11:
            case Key.F:
                ToggleFullscreen();
                e.Handled = true;
                break;

            case Key.D1:
            case Key.NumPad1:
                SelectMode(VisualizerMode.StudioRtaEq);
                break;
            case Key.D2:
            case Key.NumPad2:
                SelectMode(VisualizerMode.WinampClassicLed);
                break;
            case Key.D3:
            case Key.NumPad3:
                SelectMode(VisualizerMode.HarmonicOscilloscope);
                break;
            case Key.D4:
            case Key.NumPad4:
                SelectMode(VisualizerMode.CymaticSingularity);
                break;
            case Key.D5:
            case Key.NumPad5:
                SelectMode(VisualizerMode.EventHorizon);
                break;
            case Key.D6:
            case Key.NumPad6:
                SelectMode(VisualizerMode.HyperdriveVortex);
                break;

            case Key.T:
                int count = VisualizerPalettes.ThemeItems.Count;
                CmbPopoutTheme.SelectedIndex = (CmbPopoutTheme.SelectedIndex + 1) % count;
                ShowHudTemporarily();
                e.Handled = true;
                break;
        }
    }

    private void SelectMode(VisualizerMode mode)
    {
        _renderer.Mode = mode;
        CmbPopoutMode.SelectedItem = VisualizerPalettes.ModeItems.FirstOrDefault(m => m.Mode == mode);
        UpdatePopoutRtaEnabledState(mode == VisualizerMode.StudioRtaEq);
    }

    private void UpdatePopoutRtaEnabledState(bool isRta)
    {
        LblPopoutRtaStyle.Opacity = isRta ? 1.0 : 0.35;
        CmbPopoutRtaStyle.IsEnabled = isRta;
    }

    // ======================= INTERACTIVE 2D EQ DRAGGING ON POPOUT CANVAS =======================

    private SKRect GetPlotRect()
    {
        double scale = PopoutSkiaCanvas.CurrentScale;
        float w = (float)(PopoutSkiaCanvas.Bounds.Width * scale);
        float h = (float)(PopoutSkiaCanvas.Bounds.Height * scale);
        return new SKRect(48f, 32f, w - 24f, h - 34f);
    }

    private Point ToSkiaPoint(PointerEventArgs e)
    {
        Point pt = e.GetPosition(PopoutSkiaCanvas);
        double scale = PopoutSkiaCanvas.CurrentScale;
        return new Point(pt.X * scale, pt.Y * scale);
    }

    private int FindNearestBandNode(Point skPt, SKRect rect, out double distance)
    {
        distance = double.MaxValue;
        int best = -1;
        float zeroDbY = rect.MidY;
        const float dbRange = 18.0f;

        for (int i = 0; i < _bands.Count; i++)
        {
            float bx = SkiaVisualizerRenderer.FreqToX(_bands[i].Frequency, rect);
            double db = Math.Clamp(_eqChain.EvaluateResponseDb(_bands[i].Frequency), -dbRange, dbRange);
            float by = zeroDbY - (float)(db / dbRange) * (rect.Height * 0.5f);

            double dx = skPt.X - bx;
            double dy = skPt.Y - by;
            double d = Math.Sqrt(dx * dx + dy * dy);
            if (d < distance)
            {
                distance = d;
                best = i;
            }
        }
        return best;
    }

    private void PopoutSkiaCanvas_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        SKRect rect = GetPlotRect();
        Point pt = ToSkiaPoint(e);
        var props = e.GetCurrentPoint(PopoutSkiaCanvas).Properties;

        if (_renderer.ShowEqCurveOverlay)
        {
            int idx = FindNearestBandNode(pt, rect, out double dist);
            if (idx >= 0 && dist <= 28.0)
            {
                if (props.IsRightButtonPressed)
                {
                    _bands[idx].ResetToDefault();
                    _onEqChanged();
                    return;
                }

                _draggingBandIndex = idx;
                _renderer.HoveredBandIndex = idx;
                e.Pointer.Capture(PopoutSkiaCanvas);
                UpdateDraggedBand2D(pt, rect, e.KeyModifiers);
                return;
            }
        }

        if (props.IsLeftButtonPressed)
        {
            if ((DateTime.UtcNow - _lastClickTime).TotalMilliseconds < 320)
            {
                ToggleFullscreen();
                _lastClickTime = DateTime.MinValue;
            }
            else
            {
                _lastClickTime = DateTime.UtcNow;
            }
        }
    }

    private void PopoutSkiaCanvas_PointerMoved(object? sender, PointerEventArgs e)
    {
        SKRect rect = GetPlotRect();
        Point pt = ToSkiaPoint(e);
        _renderer.CursorSkiaPoint = new SKPoint((float)pt.X, (float)pt.Y);

        var props = e.GetCurrentPoint(PopoutSkiaCanvas).Properties;
        if (_draggingBandIndex >= 0 && props.IsLeftButtonPressed)
        {
            UpdateDraggedBand2D(pt, rect, e.KeyModifiers);
        }
        else if (_renderer.ShowEqCurveOverlay)
        {
            int idx = FindNearestBandNode(pt, rect, out double dist);
            _renderer.HoveredBandIndex = dist <= 26.0 ? idx : -1;
        }
    }

    private void PopoutSkiaCanvas_PointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_draggingBandIndex >= 0)
        {
            _draggingBandIndex = -1;
            _eqChain.SetSoloBand(-1);
            e.Pointer.Capture(null);
            _onEqChanged();
        }
    }

    private void PopoutSkiaCanvas_PointerWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        if (!_renderer.ShowEqCurveOverlay) return;

        SKRect rect = GetPlotRect();
        Point pt = ToSkiaPoint(e);
        int idx = _draggingBandIndex >= 0
            ? _draggingBandIndex
            : FindNearestBandNode(pt, rect, out double dist) is var best && dist <= 32.0 ? best : -1;

        if (idx >= 0)
        {
            double step = e.Delta.Y > 0 ? 0.18 : -0.18;
            _bands[idx].QFactor = Math.Clamp(_bands[idx].QFactor + step, 0.30, 8.00);
            _renderer.HoveredBandIndex = idx;
            _onEqChanged();
            e.Handled = true;
        }
    }

    private void PopoutSkiaCanvas_PointerExited(object? sender, PointerEventArgs e)
    {
        _renderer.CursorSkiaPoint = null;
        if (_draggingBandIndex < 0)
            _renderer.HoveredBandIndex = -1;
    }

    private void UpdateDraggedBand2D(Point skPt, SKRect rect, KeyModifiers modifiers)
    {
        if (_draggingBandIndex < 0 || _draggingBandIndex >= _bands.Count)
            return;

        var band = _bands[_draggingBandIndex];
        float zeroDbY = rect.MidY;
        const double dbRange = 18.0;
        double normalizedY = (zeroDbY - skPt.Y) / (rect.Height * 0.5);
        band.GainDb = Math.Clamp(normalizedY * dbRange, -15.0, 15.0);

        double minFreq = _draggingBandIndex == 0 ? 22.0 : _bands[_draggingBandIndex - 1].Frequency * 1.12;
        double maxFreq = _draggingBandIndex == _bands.Count - 1 ? 19000.0 : _bands[_draggingBandIndex + 1].Frequency * 0.88;
        band.Frequency = Math.Clamp(SkiaVisualizerRenderer.XToFreq((float)skPt.X, rect), minFreq, maxFreq);

        if (modifiers.HasFlag(KeyModifiers.Shift))
        {
            _eqChain.SetSoloBand(_draggingBandIndex, band.Frequency, band.QFactor);
        }
        else
        {
            _eqChain.SetSoloBand(-1);
        }
    }

    // ======================= HUD BAR HANDLERS =======================

    private void CmbPopoutMode_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_isSyncing) return;
        if (CmbPopoutMode.SelectedItem is VisualizerModeItem item)
        {
            _renderer.Mode = item.Mode;
            UpdatePopoutRtaEnabledState(item.Mode == VisualizerMode.StudioRtaEq);
        }
    }

    private void CmbPopoutRtaStyle_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_isSyncing) return;
        if (CmbPopoutRtaStyle.SelectedItem is RtaStyleItem item)
            _renderer.RtaStyle = item.Style;
    }

    private void CmbPopoutTheme_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_isSyncing) return;
        if (CmbPopoutTheme.SelectedItem is VisualizerThemeItem item)
            _renderer.Theme = item.Theme;
    }

    private void ChkPopoutEqOverlay_Changed(object? sender, RoutedEventArgs e)
    {
        if (_isSyncing) return;
        _renderer.ShowEqCurveOverlay = ChkPopoutEqOverlay.IsChecked == true;
    }

    private void BtnToggleFullscreen_Click(object? sender, RoutedEventArgs e) => ToggleFullscreen();
    private void BtnDockBack_Click(object? sender, RoutedEventArgs e) => Close();
}
