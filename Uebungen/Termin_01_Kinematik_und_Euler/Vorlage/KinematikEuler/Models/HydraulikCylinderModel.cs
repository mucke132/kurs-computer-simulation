using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace KinematikEuler.Models;

/// <summary>
/// Mechatronisches Modell der Hydraulikzylinder-Endlagendämpfung.
/// </summary>
public class HydraulicCylinderModel
{
    // ---------- Parameter ----------
    public const double Mass = 80.0;                 // [kg]       bewegte Masse
    public const double F_Vor = 60_000.0;            // [N]        Vorantriebskraft (Hydraulikdruck)
    public const double X_Daempf = 0.65;             // [m]        Beginn Dämpfungsbuchse
    public const double X_Anschlag = 0.80;           // [m]        Mechanischer Anschlag
    public const double D_Lin = 250.0;               // [N*s/m]    Lineare Dämpfung (Kraft ~ v)
    public const double C_Blend = 15_000.0;          // [N*s^2/m^2] Blendenkonstante (Kraft ~ v²)
    public const double C_Kontakt = 5.0e7;           // [N/m]      Federsteifigkeit Anschlag (50 MN/m)
    public const double D_Kontakt = 40_000.0;        // [N*s/m]    Dämpfung Anschlag

    /// <summary>
    /// Berechnet die aktuelle Dämpfungskraft F_daempf(x, v).
    /// </summary>
    public static double CalculateDampingForce(double x, double v)
    {
        // Lineare Grunddämpfung, über den gesamten Hub aktiv
        double f = D_Lin * v;

        // Ab der Dämpfungsbuchse kommt der Blendenanteil (~ v²) dazu.
        // v * |v| statt v², damit die Kraft immer gegen die Bewegung wirkt.
        if (x >= X_Daempf)
        {
            f += C_Blend * v * Math.Abs(v);
        }
        return f;
    }

    /// <summary>
    /// Berechnet die Kontaktkraft am Festanschlag F_anschlag(x, v).
    /// </summary>
    public static double CalculateContactForce(double x, double v)
    {
        // Kontakt nur, wenn der Kolben über den Anschlag hinausgeht
        if (x > X_Anschlag)
        {
            // Feder (Eindringtiefe * Steifigkeit) + Dämpfer (Geschwindigkeit * Dämpfung)
            return C_Kontakt * (x - X_Anschlag) + D_Kontakt * v;
        }

        // Kein Kontakt -> keine Kraft
        return 0.0;
    }

    /// <summary>
    /// Berechnet die Vorantriebskraft F_vor(x).
    /// </summary>
    public static double CalculateDriveForce(double x)
    {
        // Konstante Kraft bis zum Anschlag, danach 0
        return (x < X_Anschlag) ? F_Vor : 0.0;
    }

    /// <summary>
    /// Berechnet die Systemableitung [x_dot, v_dot] = [v, a].
    /// </summary>
    public static (double dx, double dv) ComputeDerivatives(double t, CylinderState state)
    {
        // Aktuellen Zustand auslesen
        double x = state.X;     // Position [m]
        double v = state.V;     // Geschwindigkeit [m/s]

        // Einzelkräfte berechnen
        double fVor = CalculateDriveForce(x);            // treibend
        double fDaempf = CalculateDampingForce(x, v);    // bremsend
        double fAnschlag = CalculateContactForce(x, v);  // bremsend am Anschlag

        // Newton: a = Summe der Kräfte / Masse
        double a = (fVor - fDaempf - fAnschlag) / Mass;

        // dx/dt = v, dv/dt = a
        return (v, a);
    }
}