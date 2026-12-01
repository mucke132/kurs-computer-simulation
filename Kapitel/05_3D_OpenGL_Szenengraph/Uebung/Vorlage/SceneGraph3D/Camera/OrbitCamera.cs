using SharpGL;

namespace SceneGraph3D.Camera;

/// <summary>
/// Kugelkoordinaten-Orbit-Kamera für interaktive 3D-Szenen.
/// Rechnet Azimut, Elevation und Distanz in kartesische Weltkoordinaten um.
/// Verhindert Gimbal Lock durch striktes Clamping der Elevation auf [-85°, +85°].
/// </summary>
public class OrbitCamera
{
    private double _azimuthDeg = 45.0;
    private double _elevationDeg = 30.0;
    private double _distance = 8.0;

    /// <summary>Azimutwinkel theta um die vertikale Y-Achse in Grad [°].</summary>
    public double AzimuthDeg
    {
        get => _azimuthDeg;
        set => _azimuthDeg = (value % 360.0 + 360.0) % 360.0;
    }

    /// <summary>
    /// Elevationswinkel phi über dem Horizont in Grad [°].
    /// Zur Vermeidung von Singularitäten (Gimbal Lock) auf [-85°, +85°] begrenzt!
    /// </summary>
    public double ElevationDeg
    {
        get => _elevationDeg;
        set => _elevationDeg = Math.Clamp(value, -85.0, 85.0);
    }

    /// <summary>Abstand der Kamera zum Zielpunkt (LookAt).</summary>
    public double Distance
    {
        get => _distance;
        set => _distance = Math.Clamp(value, 1.0, 100.0);
    }

    public double LookAtX { get; set; } = 0.0;
    public double LookAtY { get; set; } = 0.5;
    public double LookAtZ { get; set; } = 0.0;

    /// <summary>
    /// Berechnet die kartesischen Koordinaten des Augenpunktes (Eye-Position)
    /// aus den aktuellen Kugelkoordinaten (r, theta, phi).
    /// </summary>
    public (double EyeX, double EyeY, double EyeZ) GetEyePosition()
    {
        double thetaRad = _azimuthDeg * Math.PI / 180.0;
        double phiRad = _elevationDeg * Math.PI / 180.0;

        double eyeX = LookAtX + _distance * Math.Cos(phiRad) * Math.Sin(thetaRad);
        double eyeY = LookAtY + _distance * Math.Sin(phiRad);
        double eyeZ = LookAtZ + _distance * Math.Cos(phiRad) * Math.Cos(thetaRad);

        return (eyeX, eyeY, eyeZ);
    }

    /// <summary>
    /// Wendet die Sichtmatrix auf den aktuellen OpenGL-Matrix-Stack an.
    /// </summary>
    public void Apply(OpenGL gl)
    {
        var (eyeX, eyeY, eyeZ) = GetEyePosition();
        gl.LookAt(eyeX, eyeY, eyeZ, LookAtX, LookAtY, LookAtZ, 0.0, 1.0, 0.0);
    }

    /// <summary>
    /// Dreht die Kamera relativ zur aktuellen Ausrichtung.
    /// </summary>
    public void Rotate(double deltaAzimuthDeg, double deltaElevationDeg)
    {
        AzimuthDeg += deltaAzimuthDeg;
        ElevationDeg += deltaElevationDeg;
    }

    /// <summary>
    /// Ändert die Distanz der Kamera (Zoom).
    /// </summary>
    public void Zoom(double deltaDistance)
    {
        Distance += deltaDistance;
    }

    /// <summary>
    /// Verschiebt den Kamerazielpunkt (LookAtX, LookAtY, LookAtZ) quer zur aktuellen
    /// horizontalen Blickrichtung (AzimuthDeg) und vertikal entlang der Y-Achse.
    /// </summary>
    public void Pan(double deltaRight, double deltaUp)
    {
        // ===================== NEU [Stufe 1.2] – START =====================
        // (ersetzt den TODO-Kommentar der Vorlage)
        // Horizontale Blickrichtung theta (Azimut) in Radiant
        double thetaRad = _azimuthDeg * Math.PI / 180.0;

        // Seitwärts-Verschiebung quer zur Blickrichtung in der X/Z-Ebene:
        // Der "Rechts"-Vektor der Kamera ist (cos θ, 0, -sin θ) -> Zielpunkt entgegen verschieben,
        // damit sich die Szene beim Ziehen mit der Maus "mitbewegt" (Grab-Gefühl).
        //   Δx_look = -Δright · cos θ
        //   Δz_look = +Δright · sin θ
        LookAtX -= deltaRight * Math.Cos(thetaRad);
        LookAtZ += deltaRight * Math.Sin(thetaRad);

        // Vertikale Verschiebung entlang der Welt-Y-Achse: Δy_look = Δup
        LookAtY += deltaUp;

        // Hinweis: Die Kamera (Eye) wird in GetEyePosition() relativ zum LookAt-Punkt berechnet
        // und wandert dadurch automatisch mit – Azimut, Elevation und Distanz bleiben unverändert.
        // ===================== NEU [Stufe 1.2] – ENDE ======================
    }
}
