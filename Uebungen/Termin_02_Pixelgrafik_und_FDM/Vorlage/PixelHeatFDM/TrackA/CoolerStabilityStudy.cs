using System;

namespace PixelHeatFDM.TrackA
{
    /// <summary>
    /// Experimentelle Stabilitätsstudie: dt wird schrittweise verdoppelt, danach wird der
    /// Übergang stabil -> explodiert per Bisektion eingegrenzt.
    /// </summary>
    public static class CoolerStabilityStudy
    {
        public const int MaxSteps = 20000;

        public sealed class Trial
        {
            public double Factor, Dt, Extreme;
            public bool Exploded;
            public long Steps;
        }

        public static Trial Run(double factor, int maxSteps = MaxSteps)
        {
            var g = new CoolerGrid();
            g.SetConvection(CoolerGrid.HFan);
            g.SetTimeStep(factor * CoolerGrid.DtCritAnalytic);
            double ext = CoolerGrid.TAmbient;
            for (long n = 1; n <= maxSteps; n++)
            {
                g.Step();
                if ((n < 64 || (n & 7) == 0) && g.IsExploded(out ext))
                    return new Trial { Factor = factor, Dt = g.Dt, Exploded = true, Steps = n, Extreme = ext };
            }
            return new Trial { Factor = factor, Dt = g.Dt, Exploded = false, Steps = maxSteps, Extreme = g.TMaxAll() };
        }

        public static void Run(IProgress<string> log)
        {
            double dtk = CoolerGrid.DtCritAnalytic;
            log.Report($"Analytisch: dt_krit = dx² / (4·a_max) = (2e-4 m)² / (4·1,15e-4 m²/s) = {dtk:E4} s  ({dtk * 1e6:F2} µs)");
            var g0 = new CoolerGrid();
            log.Report($"Gitterbasiert (max. Koeffizientensumme): dt_lim = {g0.DtLimitGrid:E4} s");
            log.Report($"Kriterium 'explodiert': NaN/Inf oder T > 3000 °C bzw. < -200 °C, Budget {MaxSteps} Schritte.");
            log.Report("");
            log.Report("--- Verdopplung ---");

            double lo = 0, hi = 0;
            for (double f = 0.25; f <= 64; f *= 2)
            {
                var t = Run(f);
                log.Report($"dt = {f,5:G4} · dt_krit = {t.Dt * 1e6,9:F2} µs : " +
                           (t.Exploded ? $"EXPLODIERT nach {t.Steps} Schritten (T≈{t.Extreme:E2})" : $"stabil, Tmax={t.Extreme:F1} °C"));
                if (!t.Exploded) lo = f;
                else { hi = f; break; }
            }
            if (hi == 0) { log.Report("Keine Instabilität gefunden."); return; }

            log.Report("");
            log.Report($"--- Bisektion zwischen {lo}× und {hi}× dt_krit ---");
            for (int k = 0; k < 10; k++)
            {
                double mid = 0.5 * (lo + hi);
                var t = Run(mid);
                log.Report($"{mid:F4}× ({t.Dt * 1e6:F3} µs): " +
                           (t.Exploded ? $"explodiert (Schritt {t.Steps})" : "stabil"));
                if (t.Exploded) hi = mid; else lo = mid;
            }
            log.Report("");
            log.Report($"ERGEBNIS: stabil bis {lo:F4}·dt_krit = {lo * dtk * 1e6:F3} µs, " +
                       $"explodiert ab {hi:F4}·dt_krit = {hi * dtk * 1e6:F3} µs.");
            log.Report("Hinweis: Die Explosion beginnt knapp über 1,00·dt_krit; der Spielraum (~1 %) kommt von der endlichen " +
                       "Kupferblockgröße (das Schachbrett-Mode erreicht den Grenzeigenwert nur asymptotisch). " +
                       "Direkt über der Grenze wächst die Störung nur langsam -> ein größeres Schrittbudget verschiebt den Punkt Richtung 1,00.");
        }
    }
}
