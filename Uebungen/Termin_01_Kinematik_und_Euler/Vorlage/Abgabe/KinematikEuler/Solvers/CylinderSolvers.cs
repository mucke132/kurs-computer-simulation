using KinematikEuler.Models;

namespace KinematikEuler.Solvers;

public static class EulerSolver
{
    /// <summary>
    /// Expliziter Euler-Schritt: x_{k+1} = x_k + dt * f(t_k, x_k)
    /// </summary>
    public static CylinderState Step(CylinderState current, double dt)
    {
        // Steigung am Intervallanfang: dx = Geschwindigkeit, dv = Beschleunigung
        var (dx, dv) = HydraulicCylinderModel.ComputeDerivatives(current.Time, current);

        // Zustand um einen Zeitschritt weiterrechnen.
        // Die Steigung wird dabei über den ganzen Schritt als konstant angenommen.
        double nextTime = current.Time + dt;
        double nextX = current.X + dt * dx;   // neue Position = alte Position + v * dt
        double nextV = current.V + dt * dv;   // neue Geschwindigkeit = alte Geschwindigkeit + a * dt

        // Neuen Zustand zurückgeben (der alte Zustand bleibt unverändert)
        return new CylinderState(nextTime, nextX, nextV);
    }
}

public static class HeunSolver
{
    /// <summary>
    /// Heun-Verfahren (Runge-Kutta 2. Ordnung, Prädiktor-Korrektor):
    /// 1. Prädiktor:   x_tilde = x_k + dt * f(t_k, x_k)
    /// 2. Korrektor:   x_{k+1} = x_k + (dt / 2) * [ f(t_k, x_k) + f(t_k + dt, x_tilde) ]
    /// </summary>
    public static CylinderState Step(CylinderState current, double dt)
    {
        // 1. Steigung am Intervallanfang (identisch zum Euler-Verfahren)
        var (dx1, dv1) = HydraulicCylinderModel.ComputeDerivatives(current.Time, current);

        // Prädiktor: Vorläufiger Euler-Schritt ans Intervallende.
        // Das Ergebnis ist nur eine Schätzung und dient ausschließlich der zweiten Steigung.
        var predictorState = new CylinderState(
            current.Time + dt,
            current.X + dt * dx1,
            current.V + dt * dv1);

        // 2. Steigung am Intervallende, ausgewertet am vorhergesagten Zustand
        var (dx2, dv2) = HydraulicCylinderModel.ComputeDerivatives(predictorState.Time, predictorState);

        // Korrektor: Mit dem Mittelwert beider Steigungen vom ursprünglichen Zustand aus weiterrechnen.
        // Das ist genauer als Euler, weil die Änderung der Steigung innerhalb des Schritts berücksichtigt wird.
        double nextTime = current.Time + dt;
        double nextX = current.X + (dt / 2.0) * (dx1 + dx2);
        double nextV = current.V + (dt / 2.0) * (dv1 + dv2);

        // Neuen Zustand zurückgeben
        return new CylinderState(nextTime, nextX, nextV);
    }
}