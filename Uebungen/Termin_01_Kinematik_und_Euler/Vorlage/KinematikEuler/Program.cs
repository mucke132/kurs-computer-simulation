using KinematikEuler.Models;
using KinematikEuler.Solvers;

namespace KinematikEuler;

internal class Program
{
    private const double G = 9.81; // Erdbeschleunigung [m/s^2]

    public static void Main(string[] args)
    {
        Console.WriteLine("===============================================================");
        Console.WriteLine("  Termin 01: Kinematik, Zustandsraum & Expliziter Euler-Integrator");
        Console.WriteLine("  Kurs: Systemsimulation / Digitaler Zwilling (FH OÖ Campus Wels)");
        Console.WriteLine("===============================================================\n");

        Console.WriteLine("Wählen Sie einen Modus:");
        Console.WriteLine("  1: Stufe A (In-Class Sprint: Schiefer Wurf im Vakuum)");
        Console.WriteLine("  2: Stufe B (Track A: Hydraulikzylinder-Endlagendämpfung)");
        Console.WriteLine("  3: Stufe B (Track B: Artillery Duel mit Wind & Drag)");
        Console.Write("Auswahl [Standard: 1]: ");

        string? input = Console.ReadLine();
        char choice = string.IsNullOrWhiteSpace(input) ? '1' : input.Trim()[0];

        switch (choice)
        {
            case '2':
                RunTrackA_HydraulicCylinder();
                break;
            case '3':
                RunTrackB_ArtilleryGame();
                break;
            default:
                RunSprint_BallisticTrajectory();
                break;
        }
    }

    /// <summary>
    /// Stufe A: In-Class Sprint - Schiefer Wurf im Vakuum.
    /// Vergleich des expliziten Euler-Verfahrens mit der geschlossenen analytischen Lösung.
    /// </summary>
    public static void RunSprint_BallisticTrajectory()
    {
        Console.WriteLine("\n--- [Stufe A Sprint] Schiefer Wurf im Vakuum ---");

        // Physikalische Randbedingungen:
        double v0 = 150.0;             // Abgangsgeschwindigkeit [m/s]
        double alphaDeg = 45.0;        // Abschusswinkel [Grad]
        double alphaRad = alphaDeg * Math.PI / 180.0;

        double vx0 = v0 * Math.Cos(alphaRad);
        double vy0 = v0 * Math.Sin(alphaRad);

        // Analytische Vakuumlösung:
        double tAna = 2.0 * vy0 / G;
        double xAna = (v0 * v0 * Math.Sin(2.0 * alphaRad)) / G;
        double yMaxAna = (vy0 * vy0) / (2.0 * G);

        Console.WriteLine($"Parameter: v0 = {v0:F1} m/s, alpha = {alphaDeg:F1}°");
        Console.WriteLine($"Analytisch: t_Flug = {tAna:F3} s | x_Impact = {xAna:F2} m | y_Max = {yMaxAna:F2} m\n");

        double[] stepSizes = [0.1, 0.01];

        foreach (double dt in stepSizes)
        {
            var state = new KinematicState(Time: 0.0, X: 0.0, Y: 0.0, Vx: vx0, Vy: vy0);
            var previous = state;
            double yMaxNum = 0.0;

            while (state.Y >= 0.0)
            {
                if (state.Y > yMaxNum)
                    yMaxNum = state.Y;

                previous = state;
                state = EulerIntegrator.StepEuler(state, dt, s => (0.0, -G));
            }

            // Exakte Schnittpunkt-Interpolation bei Bodenberührung
            var impactState = EulerIntegrator.InterpolateGroundImpact(previous, state);
            double diffX = impactState.X - xAna;
            double diffT = impactState.Time - tAna;

            Console.WriteLine($"Euler (dt = {dt:F2}s):");
            Console.WriteLine($"  t_Impact = {impactState.Time:F3} s (Fehler: {diffT:+0.0000;-0.0000} s)");
            Console.WriteLine($"  x_Impact = {impactState.X:F2} m (Fehler: {diffX:+0.000;-0.000} m)");
            Console.WriteLine($"  y_Max    = {yMaxNum:F2} m (Fehler: {yMaxNum - yMaxAna:+0.000;-0.000} m)\n");
        }

        // Vergleich mit Heun (RK2) bei grober Schrittweite dt = 0.10 s:
        {
            double dt = 0.1;
            var state = new KinematicState(Time: 0.0, X: 0.0, Y: 0.0, Vx: vx0, Vy: vy0);
            var previous = state;
            double yMaxHeun = 0.0;
            while (state.Y >= 0.0)
            {
                if (state.Y > yMaxHeun) yMaxHeun = state.Y;
                previous = state;
                state = EulerIntegrator.StepHeun(state, dt, _ => (0.0, -G));
            }
            var impactHeun = EulerIntegrator.InterpolateGroundImpact(previous, state);
            Console.WriteLine($"Heun RK2 (dt = {dt:F2}s):");
            Console.WriteLine($"  t_Impact = {impactHeun.Time:F3} s (Fehler: {impactHeun.Time - tAna:+0.0000;-0.0000} s)");
            Console.WriteLine($"  x_Impact = {impactHeun.X:F2} m (Fehler: {impactHeun.X - xAna:+0.000;-0.000} m)\n");
        }

        Console.WriteLine("Erkenntnis: Expliziter Euler überschätzt y(t), landet dadurch um dt/2 zu spät");
        Console.WriteLine("und schießt in x_Impact um vx0 * (dt/2) über das Ziel hinaus! Heun (RK2) integriert Parabeln exakt.");
    }

    /// <summary>
    /// Stufe B: Track A - Parameterstudie zur Schrittweitenstabilität & CSV-Export.
    /// </summary>
    private static void RunTrackA_HydraulicCylinder()
    {
        // ---------- Überschrift ----------
        Console.WriteLine("\n==========================================================================");
        Console.WriteLine("  Track A: Hydraulikzylinder-Endlagendämpfung & Stabilitätsstudie");
        Console.WriteLine("==========================================================================");

        // ---------- Simulationsparameter ----------
        double tEnd = 0.10; // Simulationsdauer 100 ms laut Aufgabenblatt
        double[] dtValues = [10e-6, 100e-6, 500e-6, 2e-3]; // Schrittweiten: 10µs, 100µs, 500µs, 2ms

        // ---------- Tabellenkopf ----------
        Console.WriteLine("\nASCII-ÜBERSICHTSTABELLE: SPITZENWERTE & STABILITÄT (t_end = 0.10s)");
        Console.WriteLine("+-----------+------------+------------+---------------+---------------+");
        Console.WriteLine("| Solver    | dt         | x_max [m]  | a_min [m/s^2] | Status        |");
        Console.WriteLine("+-----------+------------+------------+---------------+---------------+");

        // 1. Parameterstudie über alle Schrittweiten für Euler und Heun
        //    -> 2 Solver x 4 Schrittweiten = 8 Simulationsläufe, je Lauf eine Tabellenzeile
        foreach (var solverName in new[] { "Euler", "Heun" })
        {
            foreach (double dt in dtValues)
            {
                // Startzustand: Kolben in Ruhe bei x = 0
                var state = new CylinderState(Time: 0.0, X: 0.0, V: 0.0);

                // Größen, die während des Laufs mitgeführt werden
                double xMax = 0.0;             // maximale Position [m]
                double aMin = double.MaxValue; // kleinste Beschleunigung = stärkste Verzögerung [m/s^2]
                bool isExploded = false;       // wird true, wenn die Rechnung instabil wird

                // Anzahl der Zeitschritte (aufgerundet, damit tEnd sicher erreicht wird)
                int steps = (int)Math.Ceiling(tEnd / dt);

                for (int i = 0; i < steps; i++)
                {
                    // Beschleunigung im aktuellen Zustand auswerten
                    // (die Ableitung der Position wird nicht gebraucht, daher "_")
                    var (_, a) = HydraulicCylinderModel.ComputeDerivatives(state.Time, state);

                    // Extremwerte mitführen
                    if (a < aMin) aMin = a;
                    if (state.X > xMax) xMax = state.X;

                    // Numerische Explosion / Instabilität abfangen (NaN oder astronomische Werte).
                    // Grenzen: Position > 10 m (Hub ist nur 0,8 m) oder Geschwindigkeit > 1000 m/s
                    // (erwartet sind etwa 30 m/s) sind physikalisch unmöglich.
                    if (double.IsNaN(state.X) || Math.Abs(state.X) > 10.0 || Math.Abs(state.V) > 1000.0)
                    {
                        isExploded = true;
                        break; // Lauf abbrechen, weiterrechnen wäre sinnlos
                    }

                    // Integrationsschritt mit dem gewählten Solver; der neue Zustand ersetzt den alten
                    state = (solverName == "Euler")
                        ? EulerSolver.Step(state, dt)
                        : HeunSolver.Step(state, dt);
                }

                // Schrittweite als lesbarer Text für die Tabelle
                string dtStr = dt switch
                {
                    10e-6 => "10 µs",
                    100e-6 => "100 µs",
                    500e-6 => "500 µs",
                    2e-3 => "2 ms",
                    _ => $"{dt:G} s" // Rückfallwert für unbekannte Schrittweiten
                };

                // Tabellenzeile ausgeben
                // Formatierung: ,-9 = linksbündig in 9 Zeichen | ,10:F4 = rechtsbündig, 10 Zeichen, 4 Nachkommastellen
                if (isExploded)
                {
                    // Instabiler Lauf: keine sinnvollen Werte vorhanden
                    Console.ForegroundColor = ConsoleColor.Red;
                    Console.WriteLine($"| {solverName,-9} | {dtStr,-10} | {'-',-10} | {'-',-13} | INSTABIL      |");
                    Console.ResetColor();
                }
                else
                {
                    // Stabiler Lauf: Spitzenwerte ausgeben
                    Console.WriteLine($"| {solverName,-9} | {dtStr,-10} | {xMax,10:F4} | {aMin,13:F1} | Stabil        |");
                }
            }

            // Trennlinie nach den vier Schrittweiten eines Solvers
            Console.WriteLine("+-----------+------------+------------+---------------+---------------+");
        }

 

        // 2. CSV-Export der Trajektoriedaten für den Referenzfall (Heun mit dt = 10 µs)
        string csvPath = "simulation_cylinder.csv";
        Console.WriteLine($"\nSchreibe Trajektoriendaten (Heun, dt = 10 µs) nach '{csvPath}'...");

        using (var writer = new StreamWriter(csvPath))
        {
            // Kopfzeile mit Semikolon passend zu den Daten
            writer.WriteLine("t;x;v;a;F_daempf");
            var state = new CylinderState(0.0, 0.0, 0.0);
            double dtCsv = 10e-6;
            int totalSteps = (int)Math.Ceiling(tEnd / dtCsv);

            for (int i = 0; i <= totalSteps; i++)
            {
                var (_, a) = HydraulicCylinderModel.ComputeDerivatives(state.Time, state);
                double fDaempf = HydraulicCylinderModel.CalculateDampingForce(state.X, state.V);

                // Deutsche Formatierung: Dezimalkomma und Semikolon als Trenner
                writer.WriteLine($"{state.Time:F6};{state.X:F6};{state.V:F6};{a:F4};{fDaempf:F2}");
                state = HeunSolver.Step(state, dtCsv);
            }
        }
    }

    /// <summary>
    /// Stufe B: Track B - Artillery Duel mit Newton-Drag & Wind (Gerüst).
    /// </summary>
    private static void RunTrackB_ArtilleryGame()
    {
        Console.WriteLine("\n--- [Stufe B Track B] Retro Artillery Duel ---");
        Console.WriteLine("// TODO: [Stufe B Track B] Implementieren Sie:");
        Console.WriteLine("   1. Quadratischen Newton-Luftwiderstand F_drag = 0.5 * rho * Cw * A * v_rel^2.");
        Console.WriteLine("   2. Stochastische Windböen v_wind(t).");
        Console.WriteLine("   3. Rundenbasiertes 2-Spieler-Konsolenspiel.");
    }
}
