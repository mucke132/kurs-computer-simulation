using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using ScottPlot;
using ScottPlot.Plottables;
using ScottPlotTelemetry.Data;
using ScottPlotTelemetry.Statistics;

// MSAGL: Automatic Graph Layout für die Anlagentopologie (Panel 4)
using Microsoft.Msagl.Drawing;
using Microsoft.Msagl.WpfGraphControl;

namespace ScottPlotTelemetry;

/// <summary>
/// Track A (Industrie): Leitstand für einen Elektromotor-Prüfstand (Condition Monitoring).
///
/// Dashboard-Architektur:
///   Panel 1 - Zeitbereich: Drehzahl n(t) und Drehmoment M(t) mit dynamischem ±3σ-Band (Welford)
///   Panel 2 - Phasenraum:  Arbeitspunkt im M-n-Kennfeld mit Leistungsgrenze P_max
///   Panel 3 - Histogramm:  Vibrationsamplituden (20 Bins) mit Gauß-Kurve aus Welford-Werten
///   Panel 4 - Topologie:   MSAGL-Graph des Antriebsstrangs (Sensorknoten Grün -> Rot)
///
/// Datenquelle: DispatcherTimer mit 50 Hz (20 ms), synthetische Signale mit Rauschen.
/// Ziel: 0 Byte Heap-Allokation pro Tick bei den Datenstrukturen (vorallokierte Arrays,
///       eingefrorene Brushes, Histogramm-Balken werden nur aktualisiert, nicht neu erzeugt).
/// </summary>
public partial class TrackAWindow : Window
{
    // ------------------------------------------------------------------
    // Konstanten
    // ------------------------------------------------------------------
    private const int BufferCapacity = 500;   // 500 Samples bei 50 Hz = 10 s Historie
    private const double Dt = 0.02;           // Zeitschritt pro Tick: 20 ms
    private const int HistBins = 20;          // Anzahl Histogramm-Klassen (laut Aufgabenblatt)
    private const double HistMin = -5.0;      // untere Grenze des Histogramm-Bereichs
    private const double HistMax = 5.0;       // obere Grenze des Histogramm-Bereichs
    private const double MaxPowerWatts = 45000.0; // thermische Leistungsgrenze P_max = 45 kW

    // ------------------------------------------------------------------
    // Statische, eingefrorene Brushes (GC-Fix):
    // Werden einmal angelegt und per Freeze() unveränderlich gemacht. Im Timer-Tick
    // werden nur diese Referenzen zugewiesen, es entstehen keine neuen Objekte.
    // ------------------------------------------------------------------
    private static readonly SolidColorBrush NormalBg = new(System.Windows.Media.Color.FromRgb(27, 77, 27));
    private static readonly SolidColorBrush NormalFg = new(System.Windows.Media.Color.FromRgb(152, 251, 152));
    private static readonly SolidColorBrush WarnBg = new(System.Windows.Media.Color.FromRgb(160, 30, 30));
    private static readonly SolidColorBrush WarnFg = new(System.Windows.Media.Color.FromRgb(255, 120, 120));

    static TrackAWindow()
    {
        NormalBg.Freeze();
        NormalFg.Freeze();
        WarnBg.Freeze();
        WarnFg.Freeze();
    }

    // ------------------------------------------------------------------
    // Simulation und Statistik
    // ------------------------------------------------------------------
    private readonly DispatcherTimer _timer;          // 50-Hz-Takt für die Datengenerierung
    private readonly Random _rand = new(42);          // fester Seed = reproduzierbare Daten
    private double _time = 0.0;                       // Simulationszeit in Sekunden
    private bool _injectSlip = false;                 // true = Schlupf-/Kavitationsfehler aktiv

    // Welford-Tracker: Online-Statistik in O(1), ohne Historie zu speichern
    private readonly WelfordStatistics _torqueWelford = new();  // für Drehmoment (Toleranzband)
    private readonly WelfordStatistics _vibWelford = new();     // für Vibration (Gauß-Kurve)

    // Ringpuffer + vorallokiertes Kopier-Array für die Histogramm-Auswertung
    private readonly CircularBuffer<double> _vibBuffer = new(BufferCapacity);
    private readonly double[] _vibCopy = new double[BufferCapacity];

    // ------------------------------------------------------------------
    // Panel 1: Zeitbereich
    // ------------------------------------------------------------------
    private DataStreamer _speedStreamer = null!;
    private DataStreamer _torqueStreamer = null!;
    private HorizontalLine _meanTorqueLine = null!;   // Welford-Mittelwert
    private HorizontalLine _upperTorqueLine = null!;  // Mittelwert + 3σ
    private HorizontalLine _lowerTorqueLine = null!;  // Mittelwert - 3σ
    private Marker _warnMarker = null!;               // magentafarbener Warn-Marker
    private int _consecutiveSlipTicks = 0;            // Zähler aufeinanderfolgender Verletzungen

    // ------------------------------------------------------------------
    // Panel 2: Phasenraum
    // ------------------------------------------------------------------
    private Marker _currentOperatingPoint = null!;

    // ------------------------------------------------------------------
    // Panel 3: Histogramm (einmal angelegt, danach nur noch aktualisiert)
    // ------------------------------------------------------------------
    private readonly ScottPlot.Bar[] _histBars = new ScottPlot.Bar[HistBins]; // 20 Balken
    private readonly int[] _histCounts = new int[HistBins];                   // Zähler pro Bin
    private Scatter _gaussCurve = null!;
    private readonly double[] _gaussX = new double[60];  // x-Stützstellen der Glockenkurve
    private readonly double[] _gaussY = new double[60];  // y-Werte, werden pro Tick überschrieben

    // ------------------------------------------------------------------
    // Panel 4: MSAGL-Topologie
    // ------------------------------------------------------------------
    private readonly GraphViewer _graphViewer = new();
    private readonly Microsoft.Msagl.Drawing.Graph _graph = new("Antriebsstrang");
    private bool _graphInitialized = false;
    private bool _lastSensorsFaulted = false;  // Graph nur bei Zustandswechsel neu zeichnen

    // Textfelder nur jeden 5. Tick aktualisieren (10 Hz reichen dem Auge, spart Strings)
    private const int TextUpdateDivider = 5;
    private int _tickCounter = 0;

    // ==================================================================
    // Konstruktor und Initialisierung
    // ==================================================================
    public TrackAWindow()
    {
        InitializeComponent();

        SetupPanel1_TimeDomain();
        SetupPanel2_PhaseSpace();
        SetupPanel3_Histogram();

        StatusBadge.Background = NormalBg;
        TxtStatusBadge.Foreground = NormalFg;

        // MSAGL benötigt ein fertig geladenes Fenster, daher Initialisierung erst in Loaded
        Loaded += OnWindowLoaded;

        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
        _timer.Tick += OnTelemetryTick;
        _timer.Start();

        // Timer beim Schließen stoppen, damit er nicht im Hintergrund weiterläuft
        Closed += (_, _) => _timer.Stop();
    }

    private void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        SetupPanel4_MSAGL();
    }

    // ------------------------------------------------------------------
    // Panel 1: Drehzahl und Drehmoment mit zwei Y-Achsen und ±3σ-Band
    // ------------------------------------------------------------------
    private void SetupPanel1_TimeDomain()
    {
        PlotTime.Plot.Title("A.1: Drehzahl n(t) & Drehmoment M(t)");
        ApplyDarkTheme(PlotTime.Plot);

        // Linke Y-Achse: Drehzahl
        PlotTime.Plot.Axes.Left.Label.Text = "Drehzahl n [U/min]";
        _speedStreamer = PlotTime.Plot.Add.DataStreamer(BufferCapacity);
        _speedStreamer.ViewScrollLeft();   // neue Daten erscheinen rechts, alte laufen links raus
        _speedStreamer.Color = ScottPlot.Color.FromHex("#00D2FF");
        _speedStreamer.LegendText = "Drehzahl n";
        _speedStreamer.Axes.YAxis = PlotTime.Plot.Axes.Left;
        PlotTime.Plot.Axes.SetLimitsY(0, 3500, PlotTime.Plot.Axes.Left);

        // Rechte Y-Achse: Drehmoment (eigener Wertebereich)
        var rightAxis = PlotTime.Plot.Axes.AddRightAxis();
        rightAxis.Label.Text = "Drehmoment M [Nm]";
        _torqueStreamer = PlotTime.Plot.Add.DataStreamer(BufferCapacity);
        _torqueStreamer.ViewScrollLeft();
        _torqueStreamer.Color = ScottPlot.Color.FromHex("#FFA500");
        _torqueStreamer.LegendText = "Drehmoment M";
        _torqueStreamer.Axes.YAxis = rightAxis;
        PlotTime.Plot.Axes.SetLimitsY(0, 250, rightAxis);

        // ApplyDarkTheme lief vor AddRightAxis(), deshalb die rechte Achse jetzt nachträglich
        // einfärben. Sonst sind Beschriftung und Ticks dunkelgrau auf dunklem Grund.
        PlotTime.Plot.Axes.Color(ScottPlot.Color.FromHex("#CCCCCC"));

        // Hüllkurven des Drehmoments: Startwerte, werden im Tick über Welford aktualisiert
        _meanTorqueLine = PlotTime.Plot.Add.HorizontalLine(150.0);
        _meanTorqueLine.Color = ScottPlot.Colors.Yellow;
        _meanTorqueLine.LineWidth = 2.0f;
        _meanTorqueLine.Axes.YAxis = rightAxis;

        _upperTorqueLine = PlotTime.Plot.Add.HorizontalLine(175.0);
        _upperTorqueLine.Color = ScottPlot.Colors.Red;
        _upperTorqueLine.LineWidth = 1.5f;
        _upperTorqueLine.LinePattern = LinePattern.Dashed;
        _upperTorqueLine.Axes.YAxis = rightAxis;

        _lowerTorqueLine = PlotTime.Plot.Add.HorizontalLine(125.0);
        _lowerTorqueLine.Color = ScottPlot.Colors.Red;
        _lowerTorqueLine.LineWidth = 1.5f;
        _lowerTorqueLine.LinePattern = LinePattern.Dashed;
        _lowerTorqueLine.Axes.YAxis = rightAxis;

        // Warn-Marker: anfangs unsichtbar, erscheint bei Schlupf am rechten Plot-Rand
        _warnMarker = PlotTime.Plot.Add.Marker(0, 0);
        _warnMarker.Shape = MarkerShape.FilledDiamond;
        _warnMarker.Size = 16;
        _warnMarker.Color = ScottPlot.Colors.Magenta;
        _warnMarker.IsVisible = false;
        _warnMarker.Axes.YAxis = rightAxis;

        PlotTime.Plot.ShowLegend(ScottPlot.Edge.Bottom);
    }

    // ------------------------------------------------------------------
    // Panel 2: Betriebskennfeld M über n mit thermischer Leistungsgrenze
    // ------------------------------------------------------------------
    private void SetupPanel2_PhaseSpace()
    {
        PlotPhase.Plot.Title("A.2: Phasenraum M vs. n (Kennfeld)");
        ApplyDarkTheme(PlotPhase.Plot);
        PlotPhase.Plot.Axes.Left.Label.Text = "Drehmoment M [Nm]";
        PlotPhase.Plot.Axes.Bottom.Label.Text = "Drehzahl n [U/min]";
        PlotPhase.Plot.Axes.SetLimits(0, 3500, 0, 300);

        // Leistungsgrenze: P = 2π·n·M ≤ P_max  =>  M_max = P_max / ω
        // Dabei wird n von U/min in rad/s umgerechnet (ω = 2π · n/60).
        double[] nCurve = new double[50];
        double[] mCurve = new double[50];
        for (int i = 0; i < 50; i++)
        {
            double speed = 500 + i * 60;
            nCurve[i] = speed;
            double omega = 2.0 * Math.PI * (speed / 60.0);
            mCurve[i] = MaxPowerWatts / omega;
        }
        var limitLine = PlotPhase.Plot.Add.Scatter(nCurve, mCurve);
        limitLine.Color = ScottPlot.Colors.Red;
        limitLine.LineWidth = 2;
        limitLine.LegendText = "P_max (45 kW)";

        // Aktueller Arbeitspunkt: wird pro Tick verschoben
        _currentOperatingPoint = PlotPhase.Plot.Add.Marker(1500, 150);
        _currentOperatingPoint.Shape = MarkerShape.FilledCircle;
        _currentOperatingPoint.Size = 12;
        _currentOperatingPoint.Color = ScottPlot.Colors.LimeGreen;
        _currentOperatingPoint.LegendText = "Arbeitspunkt";

        PlotPhase.Plot.ShowLegend(ScottPlot.Edge.Top);
    }

    // ------------------------------------------------------------------
    // Panel 3: Histogramm der Vibration plus Gauß-Kurve
    //
    // ALLOKATIONSFREI: Die 20 Balken werden hier EINMALIG erzeugt und dem Plot hinzugefügt.
    // Im Tick wird nur noch bar.Value überschrieben (kein new, kein Remove, kein Add).
    // ------------------------------------------------------------------
    private void SetupPanel3_Histogram()
    {
        PlotHist.Plot.Title("A.3: Vibrationsanalyse a_vib (Histogramm & Gauß)");
        ApplyDarkTheme(PlotHist.Plot);
        PlotHist.Plot.Axes.Left.Label.Text = "Relative Häufigkeit";
        PlotHist.Plot.Axes.Bottom.Label.Text = "Amplitude a_vib [mm/s²]";

        // Balken zuerst hinzufügen, damit die Gauß-Kurve darüber gezeichnet wird
        const double binWidth = (HistMax - HistMin) / HistBins;
        for (int i = 0; i < HistBins; i++)
        {
            _histBars[i] = new ScottPlot.Bar
            {
                Position = HistMin + (i + 0.5) * binWidth,  // Mitte des Bins
                Value = 0,                                  // wird im Tick aktualisiert
                Size = binWidth * 0.85,                     // kleine Lücke zwischen den Balken
                FillColor = ScottPlot.Color.FromHex("#3388FF")
            };
        }
        PlotHist.Plot.Add.Bars(_histBars);

        // x-Stützstellen der Glockenkurve gleichmäßig über -5 ... +5 verteilen
        for (int i = 0; i < _gaussX.Length; i++)
            _gaussX[i] = -5.0 + i * (10.0 / (_gaussX.Length - 1));

        // Scatter bekommt die Arrays per Referenz: Änderungen an _gaussY erscheinen automatisch
        _gaussCurve = PlotHist.Plot.Add.Scatter(_gaussX, _gaussY);
        _gaussCurve.Color = ScottPlot.Colors.Orange;
        _gaussCurve.LineWidth = 2.5f;
        _gaussCurve.LegendText = "Gauß-Fit (Welford)";

        PlotHist.Plot.Axes.SetLimits(-6, 6, 0, 0.6);
        PlotHist.Plot.ShowLegend(ScottPlot.Edge.Top);
    }

    // ------------------------------------------------------------------
    // Panel 4: MSAGL-Graph des Antriebsstrangs
    // ------------------------------------------------------------------
    private void SetupPanel4_MSAGL()
    {
        try
        {
            _graphViewer.BindToPanel(GraphPanel);

            // Gerichtete Kette: Umrichter -> E-Motor -> Kupplung -> Getriebe -> Lastbremse
            _graph.AddEdge("Umrichter", "E-Motor");
            _graph.AddEdge("E-Motor", "Kupplung");
            _graph.AddEdge("Kupplung", "Getriebe");
            _graph.AddEdge("Getriebe", "Lastbremse");

            // Alle Knoten und Kanten hell einfärben, damit sie auf dem dunklen
            // Hintergrund lesbar sind (Standard wäre schwarz auf dunkelgrau).
            foreach (var node in _graph.Nodes)
            {
                node.Attr.Color = Microsoft.Msagl.Drawing.Color.LightGray;       // Rahmen
                node.Label.FontColor = Microsoft.Msagl.Drawing.Color.LightGray;  // Schrift
                node.Attr.Shape = Microsoft.Msagl.Drawing.Shape.Box;
            }
            foreach (var edge in _graph.Edges)
                edge.Attr.Color = Microsoft.Msagl.Drawing.Color.LightGray;       // Linien und Pfeilspitzen

            // Die beiden überwachten Sensor-Knoten starten grün.
            // Ihre Schrift bleibt schwarz, weil der Füllton (Grün bzw. Rot) hell genug ist.
            var motorNode = _graph.FindNode("E-Motor");
            if (motorNode != null)
            {
                motorNode.Attr.FillColor = Microsoft.Msagl.Drawing.Color.PaleGreen;
                motorNode.Label.FontColor = Microsoft.Msagl.Drawing.Color.Black;
            }

            var kupplungNode = _graph.FindNode("Kupplung");
            if (kupplungNode != null)
            {
                kupplungNode.Attr.FillColor = Microsoft.Msagl.Drawing.Color.PaleGreen;
                kupplungNode.Label.FontColor = Microsoft.Msagl.Drawing.Color.Black;
            }

            _graph.Attr.BackgroundColor = new Microsoft.Msagl.Drawing.Color(255, 30, 30, 30);
            _graphViewer.Graph = _graph;
            _graphInitialized = true;
        }
        catch (Exception ex)
        {
            // Ein Fehler im Graph-Panel soll das restliche Dashboard nicht blockieren
            System.Diagnostics.Debug.WriteLine($"MSAGL Init-Fehler: {ex.Message}");
        }
    }

    // ==================================================================
    // Haupt-Loop: wird 50 Mal pro Sekunde aufgerufen
    // ==================================================================
    private void OnTelemetryTick(object? sender, EventArgs e)
    {
        _time += Dt;
        _tickCounter++;

        // --- 1. Signale erzeugen (Sinus + gleichverteiltes Rauschen) ---
        double speed = 2000.0 + 300.0 * Math.Sin(2.0 * Math.PI * 0.2 * _time) + (_rand.NextDouble() - 0.5) * 40.0;
        double torqueNormal = 150.0 + 15.0 * Math.Cos(2.0 * Math.PI * 0.2 * _time) + (_rand.NextDouble() - 0.5) * 6.0;

        // Vibration: Summe zweier Gleichverteilungen (näherungsweise Dreieck/Gauß-ähnlich)
        double vib = (_rand.NextDouble() - 0.5) * 2.0 + (_rand.NextDouble() - 0.5) * 2.0;

        // Schlupf-Fehler: Drehmoment bricht ein und die Vibration steigt.
        // Der Vibrationsoffset kommt VOR dem Add, sonst würde das Histogramm nie reagieren.
        double torque = torqueNormal;
        if (_injectSlip)
        {
            torque -= 75.0;
            vib += 3.5;
        }

        // --- 2. Online-Statistik (Welford) ---
        // Das Drehmoment-Band wird mit dem UNGESTÖRTEN Wert berechnet. Würde man den Schlupf
        // einrechnen, würde sich das Band mit anpassen und den Fehler selbst "wegmitteln".
        _torqueWelford.Add(torqueNormal);
        _vibWelford.Add(vib);
        _vibBuffer.Add(vib);

        // --- 3. Streams füttern ---
        _speedStreamer.Add(speed);
        _torqueStreamer.Add(torque);

        // --- 4. Dynamisches ±3σ-Toleranzband ---
        double meanM = _torqueWelford.Mean;
        double stdM = _torqueWelford.StdDev;
        double upperM = meanM + 3.0 * stdM;
        double lowerM = meanM - 3.0 * stdM;

        // Erst nach der Einschwingphase (mehr als 10 Samples) anzeigen
        if (_torqueWelford.Count > 10)
        {
            _meanTorqueLine.Y = meanM;
            _upperTorqueLine.Y = upperM;
            _lowerTorqueLine.Y = lowerM;
        }

        // --- 5. Schlupf-/Kavitationserkennung ---
        // Alarm erst bei mehr als 3 aufeinanderfolgenden Ticks außerhalb des Bandes,
        // damit ein einzelner Rausch-Ausreißer keinen Alarm auslöst (Entprellung).
        bool outOfBounds = (_torqueWelford.Count > 10) && (torque < lowerM || torque > upperM);
        if (outOfBounds) _consecutiveSlipTicks++;
        else _consecutiveSlipTicks = 0;

        bool slipAlarm = _consecutiveSlipTicks > 3;

        // Warn-Marker am rechten Rand (dort liegt der neueste Wert bei ViewScrollLeft)
        _warnMarker.IsVisible = slipAlarm;
        if (slipAlarm)
        {
            _warnMarker.X = BufferCapacity - 1;
            _warnMarker.Y = torque;
        }

        // --- 6. Phasenraum: Arbeitspunkt verschieben ---
        _currentOperatingPoint.X = speed;
        _currentOperatingPoint.Y = torque;

        // --- 7. Histogramm, Gauß-Kurve und Topologie aktualisieren ---
        UpdateHistogramAndGauss();
        UpdateTopologyColors(slipAlarm);

        // --- 8. Status-Badge: nur eingefrorene Brushes zuweisen (keine Allokation) ---
        if (slipAlarm)
        {
            StatusBadge.Background = WarnBg;
            TxtStatusBadge.Foreground = WarnFg;
            TxtStatusBadge.Text = "! SCHLUPF / KAVITATION DETEKTIERT !";
        }
        else
        {
            StatusBadge.Background = NormalBg;
            TxtStatusBadge.Foreground = NormalFg;
            TxtStatusBadge.Text = "SYSTEM NORMAL";
        }

        // Footer gedrosselt: String-Interpolation allokiert, daher nur jeden 5. Tick
        if (_tickCounter % TextUpdateDivider == 0)
        {
            TxtFooter.Text =
                $"Drehzahl: {speed:F0} U/min | M_mean: {meanM:F1} Nm (±{3 * stdM:F1}) | " +
                $"Vib_RMS: {_vibWelford.StdDev:F2} mm/s² | Schlupf-Ticks: {_consecutiveSlipTicks}";
        }

        // --- 9. Alle drei Plots neu zeichnen ---
        PlotTime.Refresh();
        PlotPhase.Refresh();
        PlotHist.Refresh();
    }

    // ==================================================================
    // Histogramm + Gauß-Kurve (allokationsfrei)
    // ==================================================================
    private void UpdateHistogramAndGauss()
    {
        // Erst ab 20 Samples ist ein Histogramm aussagekräftig
        if (_vibBuffer.Count < 20) return;

        // Ringpuffer chronologisch in vorallokiertes Array kopieren (kein new)
        _vibBuffer.CopyTo(_vibCopy);
        int n = _vibBuffer.Count;

        const double binWidth = (HistMax - HistMin) / HistBins;

        // Zähler nullen statt ein neues Array anzulegen
        Array.Clear(_histCounts, 0, HistBins);

        // Jeden Messwert in seinen Bin einsortieren: bin = floor((x - min) / Breite)
        for (int i = 0; i < n; i++)
        {
            double val = _vibCopy[i];
            if (val >= HistMin && val < HistMax)
            {
                int bin = (int)((val - HistMin) / binWidth);
                if (bin >= 0 && bin < HistBins) _histCounts[bin]++;
            }
        }

        // Normierung auf Dichte (Fläche = 1): so ist das Histogramm direkt mit der
        // theoretischen Gauß-Dichte vergleichbar.
        double norm = 1.0 / (n * binWidth);
        for (int i = 0; i < HistBins; i++)
            _histBars[i].Value = _histCounts[i] * norm;

        // Gauß-Dichte aus Welford-Mittelwert µ und Standardabweichung σ:
        // f(x) = 1 / (σ·√(2π)) · exp(-0.5 · ((x-µ)/σ)²)
        double mu = _vibWelford.Mean;
        double sigma = _vibWelford.StdDev;

        if (sigma > 0.001)  // Division durch ~0 vermeiden
        {
            double factor = 1.0 / (sigma * Math.Sqrt(2.0 * Math.PI));
            for (int i = 0; i < _gaussX.Length; i++)
            {
                double z = (_gaussX[i] - mu) / sigma;
                _gaussY[i] = factor * Math.Exp(-0.5 * z * z);
            }
        }
    }

    // ==================================================================
    // MSAGL: Sensorknoten färben (nur bei Zustandswechsel)
    // ==================================================================
    private void UpdateTopologyColors(bool fault)
    {
        // Das Neusetzen von Graph ist teuer (Layout-Berechnung), daher nur bei Änderung
        if (!_graphInitialized || fault == _lastSensorsFaulted) return;
        _lastSensorsFaulted = fault;

        var color = fault ? Microsoft.Msagl.Drawing.Color.Red : Microsoft.Msagl.Drawing.Color.PaleGreen;
        var motorNode = _graph.FindNode("E-Motor");
        var kupplungNode = _graph.FindNode("Kupplung");

        if (motorNode != null) motorNode.Attr.FillColor = color;
        if (kupplungNode != null) kupplungNode.Attr.FillColor = color;

        _graphViewer.Graph = _graph;  // Neuzeichnen anstoßen
    }

    // ==================================================================
    // Hilfsfunktion: einheitliches dunkles Design für alle Plots
    // ==================================================================
    private static void ApplyDarkTheme(ScottPlot.Plot plot)
    {
        plot.FigureBackground.Color = ScottPlot.Color.FromHex("#141414");
        plot.DataBackground.Color = ScottPlot.Color.FromHex("#1E1E1E");
        plot.Axes.Color(ScottPlot.Color.FromHex("#CCCCCC"));
        plot.Grid.MajorLineColor = ScottPlot.Color.FromHex("#2E2E2E");
    }

    // ==================================================================
    // Button-Handler
    // ==================================================================
    private void BtnStartStop_Click(object sender, RoutedEventArgs e)
    {
        if (_timer.IsEnabled) { _timer.Stop(); BtnStartStop.Content = "Fortsetzen"; }
        else { _timer.Start(); BtnStartStop.Content = "Pause"; }
    }

    /// <summary>
    /// Setzt Statistik, Puffer, Streams, Marker, Histogramm und Buttons vollständig zurück.
    /// </summary>
    private void BtnReset_Click(object sender, RoutedEventArgs e)
    {
        // Statistik und Puffer
        _torqueWelford.Reset();
        _vibWelford.Reset();
        _vibBuffer.Clear();
        _speedStreamer.Clear();
        _torqueStreamer.Clear();

        // Simulationszustand
        _time = 0.0;
        _tickCounter = 0;
        _consecutiveSlipTicks = 0;
        _injectSlip = false;
        BtnInjectSlip.Content = "Simuliere Schlupf";  // Button-Text passend zum Zustand

        // Anzeige-Elemente
        _warnMarker.IsVisible = false;
        for (int i = 0; i < HistBins; i++) _histBars[i].Value = 0;
        Array.Clear(_gaussY, 0, _gaussY.Length);

        // Statusanzeige und Topologie
        StatusBadge.Background = NormalBg;
        TxtStatusBadge.Foreground = NormalFg;
        TxtStatusBadge.Text = "SYSTEM NORMAL";
        UpdateTopologyColors(false);

        PlotTime.Refresh();
        PlotPhase.Refresh();
        PlotHist.Refresh();
    }

    /// <summary>
    /// Schaltet die Schlupf-Simulation um (Drehmomenteinbruch und erhöhte Vibration).
    /// </summary>
    private void BtnInjectSlip_Click(object sender, RoutedEventArgs e)
    {
        _injectSlip = !_injectSlip;
        BtnInjectSlip.Content = _injectSlip ? "Schlupf stoppen" : "Simuliere Schlupf";
    }
}