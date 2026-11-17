using System;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace PixelHeatFDM.TrackA
{
    public partial class CoolerWindow : Window
    {
        CoolerGrid? _grid;
        CoolerRenderer? _renderer;
        readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
        bool _exploded;
        double _tScaleMax = 60;

        public CoolerWindow()
        {
            InitializeComponent();
            _grid = new CoolerGrid();
            _renderer = new CoolerRenderer();
            HeatImage.Source = _renderer.Bitmap;
            ApplyDt();
            _timer.Tick += OnTick;
            _timer.Start();
            RenderFrame();
        }

        void OnTick(object? sender, EventArgs e)
        {
            if (_grid == null || _exploded) return;
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 22)
                for (int k = 0; k < 10; k++) _grid.Step();

            if (_grid.IsExploded(out _))
            {
                _exploded = true;
                _timer.Stop();
                TxtStatus.Foreground = Brushes.OrangeRed;
                TxtStatus.Text = $"NUMERISCH EXPLODIERT bei t = {_grid.Time:F4} s (Schritt {_grid.Steps}).";
            }
            RenderFrame();
        }

        void RenderFrame()
        {
            if (_grid == null || _renderer == null) return;
            double tmax = _grid.TMaxDie();
            if (double.IsNaN(tmax) || double.IsInfinity(tmax)) TxtTmax.Text = "∞ / NaN";
            else
            {
                TxtTmax.Text = $"{tmax:F1} °C";
                TxtTmax.Foreground = tmax > 100 ? Brushes.OrangeRed : tmax > 80 ? Brushes.Gold : Brushes.LightGreen;
                double target = Math.Max(60, Math.Ceiling(_grid.TMaxAll() / 10) * 10);
                _tScaleMax += (target - _tScaleMax) * 0.2;
            }
            TxtTime.Text = $"t = {_grid.Time:F3} s   |   Skala {CoolerGrid.TAmbient:F0}…{_tScaleMax:F0} °C   |   h = {_grid.H:F0} W/m²K";
            _renderer.Render(_grid, CoolerGrid.TAmbient, _tScaleMax);
        }

        void ApplyDt()
        {
            if (_grid == null) return;
            double f = SlDt.Value;
            _grid.SetTimeStep(f * CoolerGrid.DtCritAnalytic);
            TxtDt.Text = $"Δt = {f:F1} · Δt_krit = {_grid.Dt * 1e6:F1} µs  (Δt_krit = {CoolerGrid.DtCritAnalytic * 1e6:F2} µs)";
        }

        void Cooling_Click(object sender, RoutedEventArgs e)
            => _grid?.SetConvection(RbFan.IsChecked == true ? CoolerGrid.HFan : CoolerGrid.HNoFan);

        void SlDt_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e) => ApplyDt();

        void BtnRun_Click(object sender, RoutedEventArgs e)
        {
            if (_exploded) return;
            if (_timer.IsEnabled) { _timer.Stop(); BtnRun.Content = "Start"; }
            else { _timer.Start(); BtnRun.Content = "Pause"; }
        }

        void BtnReset_Click(object sender, RoutedEventArgs e)
        {
            if (_grid == null) return;
            _grid.Reset();
            _exploded = false;
            TxtStatus.Text = "";
            _tScaleMax = 60;
            _timer.Start();
            BtnRun.Content = "Pause";
            RenderFrame();
        }

        async void BtnStudy_Click(object sender, RoutedEventArgs e)
        {
            BtnStudy.IsEnabled = false;
            _timer.Stop();
            LogBox.Clear();
            var progress = new Progress<string>(s => { LogBox.AppendText(s + "\n"); LogBox.ScrollToEnd(); });
            await Task.Run(() => CoolerStabilityStudy.Run(progress));
            BtnStudy.IsEnabled = true;
            if (!_exploded) { _timer.Start(); BtnRun.Content = "Pause"; }
        }

        void HeatImage_MouseMove(object sender, MouseEventArgs e)
        {
            if (_grid == null) return;
            var p = e.GetPosition(HeatImage);
            int i = (int)(p.X / 4), j = CoolerGrid.N - 1 - (int)(p.Y / 4);
            if (i < 0 || j < 0 || i >= CoolerGrid.N || j >= CoolerGrid.N) return;
            var m = _grid.MaterialAt(i, j);
            TxtProbe.Text = m == Material.Air
                ? $"({i},{j}) Luft"
                : $"({i},{j}) {m}: {_grid.TempAt(i, j):F1} °C";
        }
    }
}
