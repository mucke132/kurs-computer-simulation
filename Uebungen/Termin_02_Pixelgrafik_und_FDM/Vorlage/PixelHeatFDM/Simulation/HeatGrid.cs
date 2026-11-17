using System;

namespace PixelHeatFDM.Simulation;

/// <summary>
/// Randbedingungs-Modus für das 2D-Temperaturgitter.
/// </summary>
public enum BoundaryMode
{
    /// <summary>Feste Randtemperatur (Dirichlet-Randbedingung, z.B. 20 °C)</summary>
    DirichletFixed,
    /// <summary>Vollkommen isolierter Rand ohne Wärmestrom (Neumann-Randbedingung dT/dn = 0)</summary>
    NeumannAdiabatic
}

/// <summary>
/// 2D-Temperaturgitter mit FDM-Laplace-Stern (5-Punkt-Schablone) zur Lösung
/// der instationären Wärmeleitungsgleichung dT/dt = alpha * Laplace(T).
/// </summary>
public class HeatGrid
{
    public int Width { get; }
    public int Height { get; }

    /// <summary>Gitterabstand Delta x = Delta y in Metern [m].</summary>
    public float Dx { get; set; } = 0.001f;

    /// <summary>Basis-Temperaturleitfähigkeit alpha = lambda / (rho * c_p) in [m^2/s].</summary>
    public float Alpha { get; set; } = 1.0e-4f;

    /// <summary>Zeitschrittweite Delta t in Sekunden [s].</summary>
    public float Dt { get; set; } = 0.002f;

    /// <summary>Aktuelle Randbedingung an den Außenkanten.</summary>
    public BoundaryMode Boundary { get; set; } = BoundaryMode.DirichletFixed;

    /// <summary>Festgelegte Randtemperatur für Dirichlet-Randbedingungen [°C].</summary>
    public float AmbientTemperature { get; set; } = 20.0f;

    /// <summary>Zentraler Hotspot aktiv halten (Dauer-Wärmequelle).</summary>
    public bool MaintainHotspot { get; set; } = true;

    private float[,] _tCurrent;
    private float[,] _tNext;

    // NEU: Ortsabhängiges 2D-Materialgitter (Temperaturleitfähigkeit alpha_xy pro Zelle)
    private readonly float[,] _alphaMap;

    /// <summary>
    /// Öffentlicher Zugriff auf die Materialkarte (z.B. für den Renderer zur Isolator-Erkennung).
    /// </summary>
    public float[,] AlphaMap => _alphaMap;

    /// <summary>
    /// Globale CFL-Diffusionszahl basierend auf Basis-Alpha: s = alpha * dt / (dx^2).
    /// Für ein stabiles 2D-Verfahren MUSS s <= 0.25 (1/4) gelten!
    /// </summary>
    public float StabilityFactor => (Alpha * Dt) / (Dx * Dx);

    /// <summary>
    /// Prüft das Von-Neumann / CFL-Stabilitätskriterium.
    /// </summary>
    public bool IsStable => StabilityFactor <= 0.25f;

    /// <summary>
    /// Maximale theoretische Zeitschrittweite dt_krit = dx^2 / (4 * alpha).
    /// </summary>
    public float CriticalDt => (Dx * Dx) / (4.0f * Math.Max(Alpha, 1e-12f));

    public HeatGrid(int width = 128, int height = 128)
    {
        Width = width;
        Height = height;
        _tCurrent = new float[width, height];
        _tNext = new float[width, height];

        // NEU: Initialisierung des Materialgitters mit der Standard-Temperaturleitfähigkeit Alpha
        _alphaMap = new float[width, height];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                _alphaMap[x, y] = Alpha;
            }
        }

        Reset();
    }

    /// <summary>
    /// Setzt das Gitter auf Umgebungstemperatur zurück und platziert den zentralen Hotspot.
    /// </summary>
    public void Reset()
    {
        for (int y = 0; y < Height; y++)
        {
            for (int x = 0; x < Width; x++)
            {
                _tCurrent[x, y] = AmbientTemperature;
                _tNext[x, y] = AmbientTemperature;
            }
        }

        if (MaintainHotspot)
        {
            ApplyHotspot(_tCurrent);
        }
    }

    /// <summary>
    /// Erzeugt eine Wärmequelle (z. B. 100 °C) in der Gittermitte.
    /// </summary>
    public void ApplyHotspot(float[,] grid, float temp = 100.0f)
    {
        int midX = Width / 2;
        int midY = Height / 2;
        int radius = Math.Max(2, Width / 16);

        for (int y = midY - radius; y <= midY + radius; y++)
        {
            for (int x = midX - radius; x <= midX + radius; x++)
            {
                if (x >= 0 && x < Width && y >= 0 && y < Height)
                {
                    // Nur erwärmen, wenn die Zelle kein Isolator ist
                    if (_alphaMap[x, y] > 0.0f)
                    {
                        grid[x, y] = temp;
                    }
                }
            }
        }
    }

    /// <summary>
    /// Führt einen FDM-Zeitschritt über den 5-Punkt-Differenzenstern aus.
    /// Berücksichtigt lokale Materialwerte s_xy und spiegelt adiabat an Isolator-Nachbarn.
    /// </summary>
    public void Step()
    {
        float dxSq = Dx * Dx;

        // FDM-Berechnung für innere Gitterpunkte (1 .. Width-2, 1 .. Height-2)
        for (int y = 1; y < Height - 1; y++)
        {
            for (int x = 1; x < Width - 1; x++)
            {
                // NEU: Wenn die Zelle selbst ein Isolator ist (alpha == 0), findet keine Wärmeleitung statt
                float alphaCurrent = _alphaMap[x, y];
                if (alphaCurrent <= 0.0f)
                {
                    _tNext[x, y] = _tCurrent[x, y];
                    continue;
                }

                // NEU: Lokale CFL-Diffusionszahl s_xy = (alpha_xy * dt) / (dx^2)
                float s_xy = (alphaCurrent * Dt) / dxSq;

                float tCenter = _tCurrent[x, y];

                // NEU: Lokale Neumann-Randbedingung (dT/dn = 0) an Isolator-Wänden:
                // Wenn ein Nachbar ein Isolator ist (_alphaMap == 0), wird tCenter gespiegelt,
                // damit kein Wärmestrom in die Wand abfließt.
                float tRight = _alphaMap[x + 1, y] == 0.0f ? tCenter : _tCurrent[x + 1, y];
                float tLeft = _alphaMap[x - 1, y] == 0.0f ? tCenter : _tCurrent[x - 1, y];
                float tUp = _alphaMap[x, y + 1] == 0.0f ? tCenter : _tCurrent[x, y + 1];
                float tDown = _alphaMap[x, y - 1] == 0.0f ? tCenter : _tCurrent[x, y - 1];

                // Laplace-Operator in 2D mit gespiegelten Nachbarn
                float laplace = (tRight + tLeft + tUp + tDown - 4.0f * tCenter);

                _tNext[x, y] = tCenter + s_xy * laplace;
            }
        }

        // Randbedingungen anwenden
        ApplyBoundaryConditions(_tNext);

        if (MaintainHotspot)
        {
            ApplyHotspot(_tNext);
        }

        // Puffer tauschen (Pointer-Swap, 0 GC-Allokationen)
        (_tCurrent, _tNext) = (_tNext, _tCurrent);
    }

    private void ApplyBoundaryConditions(float[,] grid)
    {
        if (Boundary == BoundaryMode.DirichletFixed)
        {
            for (int x = 0; x < Width; x++)
            {
                grid[x, 0] = AmbientTemperature;
                grid[x, Height - 1] = AmbientTemperature;
            }
            for (int y = 0; y < Height; y++)
            {
                grid[0, y] = AmbientTemperature;
                grid[Width - 1, y] = AmbientTemperature;
            }
        }
        else if (Boundary == BoundaryMode.NeumannAdiabatic)
        {
            for (int x = 0; x < Width; x++)
            {
                grid[x, 0] = grid[x, 1];
                grid[x, Height - 1] = grid[x, Height - 2];
            }
            for (int y = 0; y < Height; y++)
            {
                grid[0, y] = grid[1, y];
                grid[Width - 1, y] = grid[Width - 2, y];
            }
        }
    }

    public double CalculateTotalHeatSum()
    {
        double sum = 0.0;
        for (int y = 0; y < Height; y++)
        {
            for (int x = 0; x < Width; x++)
            {
                sum += _tCurrent[x, y];
            }
        }
        return sum;
    }

    public float GetTemperature(int x, int y) => _tCurrent[x, y];
    public void SetTemperature(int x, int y, float value) => _tCurrent[x, y] = value;

    // NEU: Methoden zum Setzen und Abfragen des Materialwerts (z. B. für Mausinteraktion)
    public void SetMaterialAlpha(int x, int y, float alphaValue)
    {
        if (x >= 0 && x < Width && y >= 0 && y < Height)
        {
            _alphaMap[x, y] = alphaValue;
        }
    }

    public float GetMaterialAlpha(int x, int y) => _alphaMap[x, y];

    public float[,] GetCurrentGrid() => _tCurrent;
}