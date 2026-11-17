using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using ScottPlot;
using ScottPlot.Plottables;
using ScottPlotTelemetry.Data;
using ScottPlotTelemetry.Statistics;

namespace ScottPlotTelemetry;

/// <summary>
/// Stufe A (In-Class Sprint): Zweikanaliger 50-Hz-Echtzeit-Leitstand.
///
/// Funktionen:
///   - Messsignal (verrauscht) und Referenzsignal y_ref(t) = 100 + 15·sin(2π·0,5·t) als DataStreamer
///   - Dynamisches ±3σ-Toleranzband über den Welford-Algorithmus (O(1), ohne Historie)
///   - Gleitende Fensterstatistik (Mittelwert, Min, Max der letzten 500 Samples = 10 s)
///     im Vergleich zum Langzeit-Mittelwert (Welford)
///   - Entprellte Anomalie-Erkennung: Haltezeit 25 Ticks (0,5 s) und Gesamtzähler
///
/// GC-Disziplin: Brushes sind statisch und eingefroren, Arrays sind vorallokiert.
/// Im Timer-Tick werden keine Datenstrukturen neu angelegt. Nur die gedrosselten
/// Text-Strings (jeden 5. Tick) erzeugen noch kleine Allokationen.
/// </summary>
public partial class MainWindow : Window
{
    // ------------------------------------------------------------------
    // Konstanten
    // ------------------------------------------------------------------
    private const int BufferCapacity = 500;     // 500 Samples bei 50 Hz = 10 s Fenster
    private const int AnomalyHoldTicks = 25;    // Haltezeit der Anomalie-Anzeige: 25 x 20 ms = 0,5 s
    private const int TextUpdateDivider = 5;    // Textfelder nur jeden 5. Tick (10 Hz) aktualisieren

    // ------------------------------------------------------------------
    // GC-Fix: Statische, eingefrorene Brushes
    // Statt in jedem Tick "new SolidColorBrush(...)" (50 Allokationen pro Sekunde) werden die
    // Brushes einmalig angelegt und per Freeze() unveränderlich (und damit thread-sicher
    // und billiger) gemacht. Im Tick werden nur noch Referenzen zugewiesen.
    // ------------------------------------------------------------------
    private static readonly SolidColorBrush BadgeOkBackground;
    private static readonly SolidColorBrush BadgeOkForeground;
    private static readonly SolidColorBrush BadgeAnomalyBackground;
    private static readonly SolidColorBrush BadgeAnomalyForeground;

    static MainWindow()
    {
        BadgeOkBackground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(27, 77, 27));
        BadgeOkForeground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(152, 251, 152));
        BadgeAnomalyBackground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(160, 30, 30));
        BadgeAnomalyForeground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(255, 120, 120));

        BadgeOkBackground.Freeze();
        BadgeOkForeground.Freeze();
        BadgeAnomalyBackground.Freeze();
        BadgeAnomalyForeground.Freeze();
    }

    // ------------------------------------------------------------------
    // Datenhaltung und Statistik
    // ------------------------------------------------------------------
    private readonly CircularBuffer<double> _buffer = new(BufferCapacity);  // gleitendes 10-s-Fenster
    private readonly WelfordStatistics _welford = new();                    // Langzeitstatistik, O(1)
    private readonly DispatcherTimer _timer;                                // 50-Hz-Takt
    private readonly Random _random = new(42);                              // fester Seed = reproduzierbar
    private readonly double[] _windowCopy = new double[BufferCapacity];     // vorallokiert: kein new im Tick ---------------------------

    // ------------------------------------------------------------------
    // ScottPlot-Elemente
    // ------------------------------------------------------------------
    private readonly DataStreamer _streamer;            // Kanal 1: Messsignal
    private readonly DataStreamer _referenceStreamer;   // Kanal 2: ungestörte Referenz
    private readonly HorizontalLine _meanLine;          // Welford-Mittelwert
    private readonly HorizontalLine _upperLine;         // Mittelwert + 3σ
    private readonly HorizontalLine _lowerLine;         // Mittelwert - 3σ

    // ------------------------------------------------------------------
    // Zustandsvariablen
    // ------------------------------------------------------------------
    private double _simTime = 0.0;                // Simulationszeit in Sekunden
    private bool _injectAnomalyFlag = false;      // wird vom Button gesetzt, im nächsten Tick verbraucht

    private int _anomalyCount = 0;                // Gesamtzahl erkannter Anomalie-Ereignisse
    private int _anomalyHoldCounter = 0;          // Restticks der Haltezeit (Entprellung)
    private bool _badgeShowsAnomaly = false;      // aktueller Zustand des Badges (nur bei Wechsel setzen)
    private int _tickCounter = 0;                 // für die Drosselung der Textausgabe

    // ==================================================================
    // Konstruktor: Plot konfigurieren und Timer starten
    // ==================================================================
    public MainWindow()
    {
        InitializeComponent();

        // --- Titel, Achsen und dunkles Design ---
        Plot1.Plot.Title("Echtzeit-Signaltelemetrie & Dynamisches 3-Sigma-Toleranzband");
        Plot1.Plot.Axes.Left.Label.Text = "Amplitude [Einheit]";
        Plot1.Plot.Axes.Bottom.Label.Text = "Abtastpunkte";

        Plot1.Plot.FigureBackground.Color = ScottPlot.Color.FromHex("#141414");
        Plot1.Plot.DataBackground.Color = ScottPlot.Color.FromHex("#1E1E1E");
        Plot1.Plot.Axes.Color(ScottPlot.Color.FromHex("#CCCCCC"));
        Plot1.Plot.Grid.MajorLineColor = ScottPlot.Color.FromHex("#2E2E2E");

        // --- Kanal 1: verrauschtes Messsignal ---
        // DataStreamer arbeitet intern mit einem Ringpuffer fester Größe (kein Neuallokieren).
        // ViewScrollLeft: neue Werte erscheinen rechts, alte laufen links hinaus.
        _streamer = Plot1.Plot.Add.DataStreamer(BufferCapacity);
        _streamer.ViewScrollLeft();
        _streamer.Color = ScottPlot.Color.FromHex("#00D2FF");
        _streamer.LegendText = "Messsignal";

        // --- Kanal 2: ungestörte Referenz (Sollwert-Spur) ---
        _referenceStreamer = Plot1.Plot.Add.DataStreamer(BufferCapacity);
        _referenceStreamer.ViewScrollLeft();
        _referenceStreamer.Color = ScottPlot.Color.FromHex("#FF9800");
        _referenceStreamer.LegendText = "Referenz y_ref(t)";

        // --- Toleranzband: Startwerte, werden im Tick über Welford aktualisiert ---
        _meanLine = Plot1.Plot.Add.HorizontalLine(100.0);
        _meanLine.Color = ScottPlot.Colors.Yellow;
        _meanLine.LineWidth = 1.5f;

        _upperLine = Plot1.Plot.Add.HorizontalLine(115.0);
        _upperLine.Color = ScottPlot.Colors.Red;
        _upperLine.LineWidth = 1.5f;
        _upperLine.LinePattern = LinePattern.Dashed;

        _lowerLine = Plot1.Plot.Add.HorizontalLine(85.0);
        _lowerLine.Color = ScottPlot.Colors.Red;
        _lowerLine.LineWidth = 1.5f;
        _lowerLine.LinePattern = LinePattern.Dashed;

        Plot1.Plot.Axes.SetLimitsY(50, 150);
        Plot1.Plot.ShowLegend();

        // --- 50-Hz-Timer (20 ms) ---
        _timer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(20)
        };
        _timer.Tick += OnTelemetryTick;
        _timer.Start();
    }

    // ==================================================================
    // Haupt-Loop: wird 50 Mal pro Sekunde aufgerufen
    // ==================================================================
    private void OnTelemetryTick(object? sender, EventArgs e)
    {
        _simTime += 0.02;   // Zeitschritt 20 ms
        _tickCounter++;

        // --- 1. Signale erzeugen ---
        // Referenz: y_ref(t) = 100 + 15 * sin(2π * 0,5 * t)  (Periode 2 s)
        // Messsignal: Referenz plus gleichverteiltes Rauschen von ±3
        double reference = 100.0 + 15.0 * Math.Sin(2.0 * Math.PI * 0.5 * _simTime);
        double noise = (_random.NextDouble() - 0.5) * 6.0;
        double signal = reference + noise;
        double signalClean = signal;   // Wert ohne künstlichen Peak, für die Welford-Statistik

        // Anomalie-Injektion: einmaliger Ausreißer auf Knopfdruck.
        // +60 statt +45, damit der Peak auch im Sinus-Minimum (ca. 85) sicher über der
        // 3σ-Grenze von ca. 132 liegt. Das Flag wird sofort wieder gelöscht.
        if (_injectAnomalyFlag)
        {
            signal += 60.0;
            _injectAnomalyFlag = false;
        }

        // --- 2. Datenablage ---
        _buffer.Add(signal);      // gleitendes Fenster (500 Werte), zeigt den Peak
                                  // Welford bekommt den UNGESTÖRTEN Wert. Würde der Peak einfließen, würde er σ aufblähen
                                  // und das Band verbreitern (Masking-Effekt): die Anomalie würde sich selbst verstecken.
        _welford.Add(signalClean);   // Langzeitstatistik in O(1)

        _streamer.Add(signal);               // Kanal 1 plotten (mit Peak)
        _referenceStreamer.Add(reference);   // Kanal 2 plotten

        // --- 3. Gleitende Fensterstatistik (letzte 500 Samples = 10 s) -------------------------------------------------------------
        // Ringpuffer chronologisch in vorallokiertes Array kopieren und per for-Schleife auswerten.
        _buffer.CopyTo(_windowCopy);
        int n = _buffer.Count;
        double wSum = 0.0;
        double wMin = double.PositiveInfinity;
        double wMax = double.NegativeInfinity;
        for (int i = 0; i < n; i++)
        {
            double v = _windowCopy[i];
            wSum += v;
            if (v < wMin) wMin = v;
            if (v > wMax) wMax = v;
        }
        double wMean = n > 0 ? wSum / n : 0.0;
        if (n == 0) { wMin = 0.0; wMax = 0.0; }   // Schutz vor ±∞ bei leerem Puffer

        // Textfelder nur jeden 5. Tick aktualisieren (10 Hz reichen dem Auge)
        bool updateText = (_tickCounter % TextUpdateDivider) == 0;

        // --- 4. Toleranzband und Anomalie-Erkennung (erst nach 10 Samples Einschwingphase) ---
        if (_welford.Count > 10)
        {
            // ±3σ-Band: Mittelwert ± 3 * Standardabweichung (Welford)
            _meanLine.Y = _welford.Mean;
            var (lower, upper) = _welford.GetToleranceBand(3.0);
            _upperLine.Y = upper;
            _lowerLine.Y = lower;

            // Rohe Anomalie: liegt der aktuelle Wert (MIT Peak) außerhalb des Bandes?
            bool rawAnomaly = _welford.IsAnomaly(signal, 3.0);
            if (rawAnomaly)
            {
                // Zählen nur beim Übergang "keine Anomalie -> Anomalie",
                // damit ein langer Ausreißer nicht mehrfach gezählt wird.
                if (_anomalyHoldCounter == 0)
                    _anomalyCount++;

                // Haltezeit neu starten (Entprellung)
                _anomalyHoldCounter = AnomalyHoldTicks;
            }
            else if (_anomalyHoldCounter > 0)
            {
                _anomalyHoldCounter--;   // Haltezeit läuft herunter
            }

            // Das Badge zeigt "Anomalie", solange die Haltezeit nicht abgelaufen ist.
            // Ohne Entprellung wäre ein 20-ms-Peak für das Auge unsichtbar.
            bool showAnomaly = _anomalyHoldCounter > 0;

            // Badge nur bei Zustandswechsel setzen (nur Referenzen, keine neuen Brushes)
            if (showAnomaly != _badgeShowsAnomaly)
            {
                _badgeShowsAnomaly = showAnomaly;
                if (showAnomaly)
                {
                    StatusBadge.Background = BadgeAnomalyBackground;
                    TxtStatusBadge.Foreground = BadgeAnomalyForeground;
                    TxtStatusBadge.Text = "! ANOMALIE ERKANNT (> 3 SIGMA) !";
                }
                else
                {
                    StatusBadge.Background = BadgeOkBackground;
                    TxtStatusBadge.Foreground = BadgeOkForeground;
                    TxtStatusBadge.Text = "SIGNAL IM NORMALBEREICH";
                }
            }

            if (updateText)
                TxtToleranceBand.Text = $"[{lower:F1} ... {upper:F1}]";
        }

        // --- 5. Textausgabe (gedrosselt) ---
        if (updateText)
        {
            TxtCount.Text = $"{_welford.Count:N0}";
            TxtCurrent.Text = $"{signal:F2}";
            TxtMean.Text = $"{_welford.Mean:F2}";
            TxtStdDev.Text = $"{_welford.StdDev:F2}";
            TxtVariance.Text = $"{_welford.Variance:F2}";

            // Vergleich: gleitendes Fenster (kurzfristig) vs. Welford (Langzeit)
            // 50 Samples entsprechen 1 s, daher n / 50.0 als Fensterlänge in Sekunden
            TxtFooter.Text =
                $"Fenster ({n / 50.0:F1} s): Ø {wMean:F2} | Min {wMin:F1} | Max {wMax:F1}   ||   " +
                $"Welford (gesamt): Ø {_welford.Mean:F2}   ||   Anomalien: {_anomalyCount}";
        }

        // --- 6. Plot neu zeichnen ---
        Plot1.Refresh();
    }

    // ==================================================================
    // Button-Handler
    // ==================================================================

    /// <summary>Pausiert bzw. setzt die Simulation fort.</summary>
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

    /// <summary>Setzt Puffer, Statistik, Plot-Linien, Zähler und Anzeigen vollständig zurück.</summary>
    private void BtnReset_Click(object sender, RoutedEventArgs e)
    {
        // Daten und Statistik
        _buffer.Clear();
        _welford.Reset();
        _streamer.Clear();
        _referenceStreamer.Clear();
        _simTime = 0.0;

        // Toleranzband auf die Startwerte aus dem Konstruktor zurücksetzen.
        // Sonst zeigen die Linien nach dem Reset noch die alte Statistik an.
        _meanLine.Y = 100.0;
        _upperLine.Y = 115.0;
        _lowerLine.Y = 85.0;
        _injectAnomalyFlag = false;   // einen noch nicht ausgelösten Ausreißer verwerfen

        // Anomalie-Logik
        _anomalyCount = 0;
        _anomalyHoldCounter = 0;
        _badgeShowsAnomaly = false;
        _tickCounter = 0;

        Plot1.Refresh();

        // Anzeigen auf Platzhalter setzen
        TxtCount.Text = "0";
        TxtCurrent.Text = "--.-";
        TxtMean.Text = "--.-";
        TxtStdDev.Text = "--.-";
        TxtVariance.Text = "--.-";
        TxtToleranceBand.Text = "[--.- ... --.-]";
        TxtFooter.Text = "Telemetrie zurückgesetzt.";

        StatusBadge.Background = BadgeOkBackground;
        TxtStatusBadge.Foreground = BadgeOkForeground;
        TxtStatusBadge.Text = "SIGNAL IM NORMALBEREICH";
    }

    /// <summary>Löst im nächsten Tick einmalig einen Ausreißer von +60 aus.</summary>
    private void BtnInjectAnomaly_Click(object sender, RoutedEventArgs e)
    {
        _injectAnomalyFlag = true;
    }

    /// <summary>Öffnet das Track-A-Fenster (Antriebsprüfstand-Leitstand).</summary>
    private void BtnOpenTrackA_Click(object sender, RoutedEventArgs e)
    {
        var trackA = new TrackAWindow();
        trackA.Show();
    }
}