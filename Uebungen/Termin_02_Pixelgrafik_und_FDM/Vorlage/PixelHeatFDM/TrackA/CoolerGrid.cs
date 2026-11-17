using System;
using System.Threading.Tasks;

namespace PixelHeatFDM.TrackA
{
    public enum Material : byte { Air = 0, Silicon = 1, TIM = 2, Copper = 3, Aluminium = 4 }

    /// <summary>
    /// 2D-FDM/FV-Engine (explizit) für CPU-Package + Kühler.
    /// Gleichung:  rho*cp * dT/dt = div(lambda grad T) + q_v   mit rho*cp = lambda / a
    /// Gitter: 200x200 Zellen, dx = 0,2 mm. j=0 ist die PCB-Seite (unten), j=199 die Rippenspitze (oben).
    /// Intern mit Geisterrand (Padding 1) -> keine Randfallunterscheidung im Kernel.
    /// </summary>
    public sealed class CoolerGrid
    {
        public const int N = 200;
        public const int S = N + 2;               // Stride inkl. Geisterrand
        public const double Dx = 2e-4;            // m
        public const double Depth = 0.04;         // m, angenommene Tiefe (40 mm) zur Umrechnung P -> q_v
        public const double PLoss = 150.0;        // W
        public const double TAmbient = 25.0;      // °C
        public const double HFan = 250.0;         // W/m²K  Lüfter normal
        public const double HNoFan = 20.0;        // W/m²K  Lüfterausfall

        public const double AMaxCu = 1.15e-4;     // m²/s
        /// <summary>Analytisch: dt_krit = dx² / (4 a_max)</summary>
        public const double DtCritAnalytic = Dx * Dx / (4.0 * AMaxCu);   // ≈ 8,70e-5 s

        // Materialtabelle (Index = (int)Material)
        static readonly double[] LambdaTab = { 0, 148.0, 4.5, 398.0, 237.0 };
        static readonly double[] AlphaTab  = { 1, 8.9e-5, 2.5e-6, 1.15e-4, 9.7e-5 };

        // Matrizen (flach, gepaddet)
        readonly Material[] _mat = new Material[S * S];
        readonly double[] _lam = new double[S * S];     // lambda_ij
        readonly double[] _a = new double[S * S];       // a_ij  (Temperaturleitfähigkeit)
        readonly double[] _qv = new double[S * S];      // q_v,ij (W/m³)
        readonly bool[] _solid = new bool[S * S];

        // vorberechnete Koeffizienten (hängen von dt und h ab)
        readonly double[] _cE = new double[S * S], _cW = new double[S * S],
                          _cN = new double[S * S], _cS = new double[S * S],
                          _cR = new double[S * S], _cQ = new double[S * S];

        double[] _T = new double[S * S];
        double[] _Tn = new double[S * S];

        readonly int _blocks = Math.Max(1, Math.Min(Environment.ProcessorCount, 8));

        public double Dt { get; private set; }
        public double H { get; private set; }
        public double Time { get; private set; }
        public long Steps { get; private set; }
        /// <summary>Gitterbezogene Stabilitätsgrenze (aus max. Zeilensumme der Koeffizienten).</summary>
        public double DtLimitGrid { get; private set; }

        public CoolerGrid()
        {
            BuildGeometry();
            H = HFan;
            Dt = 0.9 * DtCritAnalytic;
            Rebuild();
            Reset();
        }

        static int Idx(int i, int j) => (j + 1) * S + (i + 1);

        void Fill(int x0, int x1, int y0, int y1, Material m)
        {
            for (int j = y0; j < y1; j++)
                for (int i = x0; i < x1; i++)
                {
                    int p = Idx(i, j);
                    _mat[p] = m;
                    _lam[p] = LambdaTab[(int)m];
                    _a[p] = AlphaTab[(int)m];
                    _solid[p] = m != Material.Air;
                }
        }

        void BuildGeometry()
        {
            Fill(0, N, 0, N, Material.Air);
            Fill(80, 120, 0, 10, Material.Silicon);      // Die 40x10 px, Mitte unten
            Fill(80, 120, 10, 12, Material.TIM);         // TIM 2 px direkt über Die
            Fill(40, 160, 12, 32, Material.Copper);      // Heatspreader 120x20 px
            for (int k = 0; k < 10; k++)                 // 10 Finnen, 8 px breit, 4 px Luftkanal
                Fill(42 + 12 * k, 50 + 12 * k, 32, N, Material.Aluminium);

            // Quellterm: 150 W gleichmäßig im Die (volumetrisch)
            double vDie = 40 * 10 * Dx * Dx * Depth;
            double qv = PLoss / vDie;
            for (int j = 0; j < 10; j++)
                for (int i = 80; i < 120; i++)
                    _qv[Idx(i, j)] = qv;
        }

        /// <summary>Koeffizienten neu berechnen (nach Änderung von dt oder h).</summary>
        void Rebuild()
        {
            double maxSum = 0;
            for (int j = 0; j < N; j++)
                for (int i = 0; i < N; i++)
                {
                    int p = Idx(i, j);
                    _cE[p] = _cW[p] = _cN[p] = _cS[p] = _cR[p] = _cQ[p] = 0;
                    if (!_solid[p]) continue;

                    double c = _lam[p] / _a[p];                // rho*cp
                    double f = Dt / (c * Dx * Dx);
                    bool conv = _mat[p] == Material.Copper || _mat[p] == Material.Aluminium;
                    // Robin: Serienwiderstand Halbzelle + Übergang  ->  h_eff
                    double hEff = 1.0 / (1.0 / H + Dx / (2.0 * _lam[p]));
                    double fR = Dt * hEff / (c * Dx);

                    double sum = 0;
                    // Ost, West, Nord(j+1), Süd(j-1)
                    sum += Face(p, p + 1, f, fR, conv, true, out _cE[p]);
                    sum += Face(p, p - 1, f, fR, conv, true, out _cW[p]);
                    sum += Face(p, p + S, f, fR, conv, true, out _cN[p]);
                    // Süd-Flächen (Unterseite des Spreaders im PCB-Hohlraum) -> adiabat
                    sum += Face(p, p - S, f, fR, conv, false, out _cS[p]);

                    // Robin-Anteil (Summe aller Luftflächen, Konvektion)
                    double r = 0;
                    if (conv)
                    {
                        if (!_solid[p + 1]) r += fR;
                        if (!_solid[p - 1]) r += fR;
                        if (!_solid[p + S]) r += fR;
                    }
                    _cR[p] = r;
                    sum += r;
                    _cQ[p] = Dt * _qv[p] / c;
                    if (sum > maxSum) maxSum = sum;
                }
            DtLimitGrid = maxSum > 0 ? Dt / maxSum : double.PositiveInfinity;
        }

        double Face(int p, int q, double f, double fR, bool conv, bool robinAllowed, out double coef)
        {
            coef = 0;
            if (!_solid[q]) return 0;
            double l = 2.0 * _lam[p] * _lam[q] / (_lam[p] + _lam[q]);   // harmonisches Mittel
            coef = f * l;
            return coef;
        }

        public void SetTimeStep(double dt) { Dt = dt; Rebuild(); }
        public void SetConvection(double h) { H = h; Rebuild(); }

        public void Reset()
        {
            Array.Clear(_T); Array.Clear(_Tn);
            for (int p = 0; p < _T.Length; p++)
                if (_solid[p]) { _T[p] = TAmbient; _Tn[p] = TAmbient; }
            Time = 0; Steps = 0;
        }

        /// <summary>Ein expliziter Zeitschritt (FTCS) für alle Feststoffzellen.</summary>
        public void Step()
        {
            var T = _T; var Tn = _Tn;
            Parallel.For(0, _blocks, b =>
            {
                int j0 = b * N / _blocks, j1 = (b + 1) * N / _blocks;
                for (int j = j0; j < j1; j++)
                {
                    int p = (j + 1) * S + 1;
                    for (int i = 0; i < N; i++, p++)
                    {
                        if (!_solid[p]) continue;
                        double t = T[p];
                        Tn[p] = t
                            + _cE[p] * (T[p + 1] - t)
                            + _cW[p] * (T[p - 1] - t)
                            + _cN[p] * (T[p + S] - t)
                            + _cS[p] * (T[p - S] - t)
                            + _cR[p] * (TAmbient - t)
                            + _cQ[p];
                    }
                }
            });
            _T = Tn; _Tn = T;
            Time += Dt; Steps++;
        }

        // ---------- Zugriff / Auswertung ----------
        public Material MaterialAt(int i, int j) => _mat[Idx(i, j)];
        public bool IsSolid(int i, int j) => _solid[Idx(i, j)];
        public double TempAt(int i, int j) => _T[Idx(i, j)];

        /// <summary>CPU-Maximaltemperatur T_max(t) (nur Die-Zellen).</summary>
        public double TMaxDie()
        {
            double m = double.NegativeInfinity;
            for (int j = 0; j < 10; j++)
                for (int i = 80; i < 120; i++)
                {
                    double t = _T[Idx(i, j)];
                    if (double.IsNaN(t)) return double.NaN;
                    if (t > m) m = t;
                }
            return m;
        }

        public double TMaxAll()
        {
            double m = TAmbient;
            for (int p = 0; p < _T.Length; p++)
                if (_solid[p] && _T[p] > m) m = _T[p];
            return m;
        }

        /// <summary>Numerisch explodiert: NaN/Inf oder unphysikalische Werte.</summary>
        public bool IsExploded(out double extreme)
        {
            extreme = TAmbient;
            for (int p = 0; p < _T.Length; p++)
            {
                if (!_solid[p]) continue;
                double t = _T[p];
                if (double.IsNaN(t) || double.IsInfinity(t)) { extreme = t; return true; }
                if (t > 3000 || t < -200) { extreme = t; return true; }
            }
            return false;
        }
    }
}
