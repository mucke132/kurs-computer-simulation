using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using PixelHeatFDM.Rendering;
using PixelHeatFDM.Simulation;

namespace PixelHeatFDM;

public partial class MainWindow : Window
{
    private const int GridResolution = 128;
    private readonly HeatGrid _grid;
    private readonly BitmapHeatRenderer _renderer;
    private readonly DispatcherTimer _timer;

    private int _stepCount = 0;

    public MainWindow()
    {
        InitializeComponent();

        new PixelHeatFDM.TrackA.CoolerWindow().Show();

        _grid = new HeatGrid(GridResolution, GridResolution);
        _renderer = new BitmapHeatRenderer(GridResolution, GridResolution);

        HeatImage.Source = _renderer.Bitmap;

        // NEU: Maus-Events für interaktives Zeichnen abonnieren
        HeatImage.MouseDown += HeatImage_MouseDown;
        HeatImage.MouseMove += HeatImage_MouseMove;

        _timer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(33) // ca. 30 FPS
        };
        _timer.Tick += OnSimulationTick;

        UpdateUiFromParameters();
        _renderer.Render(_grid);
    }

    private void OnSimulationTick(object? sender, EventArgs e)
    {
        // Physikalischer FDM-Schritt
        _grid.Step();
        _stepCount++;

        // Visualisierung aktualisieren
        _renderer.Render(_grid);

        TxtStatus.Text = $"Schritte: {_stepCount} | s = {_grid.StabilityFactor:F4} | Status: {(_grid.IsStable ? "OK" : "INSTABIL")}";
    }

    // NEU: Reagiert auf den Klick
    private void HeatImage_MouseDown(object sender, MouseButtonEventArgs e)
    {
        HandleMousePaint(e);
    }

    // NEU: Reagiert auf das Ziehen mit gedrückter Maustaste
    private void HeatImage_MouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed || e.RightButton == MouseButtonState.Pressed)
        {
            HandleMousePaint(e);
        }
    }

    // NEU: Berechnet Gitterkoordinaten und zeichnet Hotspots bzw. Isolatoren
    private void HandleMousePaint(MouseEventArgs e)
    {
        if (HeatImage.ActualWidth <= 0 || HeatImage.ActualHeight <= 0) return;

        Point pos = e.GetPosition(HeatImage);

        // Umrechnen der Mausposition auf Gitterkoordinaten [0, Width-1] x [0, Height-1]
        int gx = (int)(pos.X / HeatImage.ActualWidth * _grid.Width);
        int gy = (int)(pos.Y / HeatImage.ActualHeight * _grid.Height);

        const int radius = 2; // Pinselradius von 2 Pixeln

        for (int dy = -radius; dy <= radius; dy++)
        {
            for (int dx = -radius; dx <= radius; dx++)
            {
                int px = gx + dx;
                int py = gy + dy;

                if (px >= 0 && px < _grid.Width && py >= 0 && py < _grid.Height)
                {
                    if (e.LeftButton == MouseButtonState.Pressed)
                    {
                        // Linksklick: 100 °C Hitzequelle einzeichnen
                        _grid.SetTemperature(px, py, 100.0f);
                    }
                    else if (e.RightButton == MouseButtonState.Pressed)
                    {
                        // Rechtsklick: Isolator-Wand (alpha = 0) einzeichnen
                        _grid.SetMaterialAlpha(px, py, 0.0f);
                    }
                }
            }
        }

        // Auch im pausierten Zustand sofort die Änderung rendern
        if (!_timer.IsEnabled)
        {
            _renderer.Render(_grid);
        }
    }

    private void Slider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_grid == null || TxtDtValue == null) return;

        _grid.Dt = (float)SliderDt.Value;
        _grid.Alpha = (float)SliderAlpha.Value;

        UpdateUiFromParameters();
    }

    private void UpdateUiFromParameters()
    {
        TxtDtValue.Text = $"{_grid.Dt:F4} s";
        TxtAlphaValue.Text = $"{_grid.Alpha:E2}";

        float s = _grid.StabilityFactor;
        TxtStabilityFactor.Text = $"s = {s:F4} (Grenze: 0.2500)";
        TxtCriticalDt.Text = $"dt_krit = {_grid.CriticalDt:F5} s";

        if (_grid.IsStable)
        {
            StabilityBadge.Background = new SolidColorBrush(Color.FromRgb(27, 77, 27));
            TxtStabilityFactor.Foreground = new SolidColorBrush(Color.FromRgb(152, 251, 152));
            TxtStabilityStatus.Text = "STABIL: Keine numerische Oszillation";
        }
        else
        {
            StabilityBadge.Background = new SolidColorBrush(Color.FromRgb(120, 20, 20));
            TxtStabilityFactor.Foreground = new SolidColorBrush(Color.FromRgb(255, 100, 100));
            TxtStabilityStatus.Text = "WARNUNG: s > 0.25! Gitter explodiert!";
        }
    }

    private void BtnStartStop_Click(object sender, RoutedEventArgs e)
    {
        if (_timer.IsEnabled)
        {
            _timer.Stop();
            BtnStartStop.Content = "Fortsetzen";
        }
        else
        {
            _timer.Start();
            BtnStartStop.Content = "Pause";
        }
    }

    private void BtnReset_Click(object sender, RoutedEventArgs e)
    {
        _timer.Stop();
        BtnStartStop.Content = "Start";
        _stepCount = 0;
        _grid.Reset();
        _renderer.Render(_grid);
        TxtStatus.Text = "Simulation zurückgesetzt.";
    }

    private void RbBoundary_Checked(object sender, RoutedEventArgs e)
    {
        if (_grid == null) return;

        if (RbNeumann?.IsChecked == true)
        {
            _grid.Boundary = BoundaryMode.NeumannAdiabatic;
        }
        else
        {
            _grid.Boundary = BoundaryMode.DirichletFixed;
        }
    }
}