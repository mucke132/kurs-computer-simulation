# Technischer Bericht: Termin 01 – Kinematik, Zustandsraum & Expliziter Euler
**Studiengang:** B.Sc. Automatisierungstechnik, 5. Semester  
**Lehrveranstaltung:** Systemsimulation / Digitaler Zwilling  
**Institution:** FH OÖ Campus Wels  
**Track:** Track A (Industrie & Mechatronik: Hydraulikzylinder-Endlagendämpfung)

---

## 1. System- & Modellbeschreibung

Gegenstand der Untersuchung ist das dynamische Verhalten eines hydraulisch angetriebenen Kolbens (m = 80 kg) mit Endlagendämpfung und Festanschlag.

### 1.1 Zustandsraumdarstellung
Das mechanische System 2. Ordnung wird in ein System gekoppelter Differentialgleichungen 1. Ordnung überführt:

* **Zustandsvektor:** x = [x, v]^T
* **Systemableitung:** x_dot = [v, a(t, x, v)]^T

### 1.2 Bewegungsgleichung & Kräftebilanz
m * a = F_vor(x) - F_daempf(x, v) - F_anschlag(x, v)

1. **Vorantriebskraft:**
   * F_vor = 60 000 N für 0 <= x < 0.80 m
   * F_vor = 0 N für x >= 0.80 m

2. **Dämpfungscharakteristik:**
   * **Freilaufbereich (x < 0.65 m):** Reines viskoses Schmierfilm-Gleiten:  
     `F_daempf = d_lin * v` mit `d_lin = 250 N*s/m`
   * **Dämpfungsbereich (x >= 0.65 m):** Quadratische Blendenströmung:  
     `F_daempf = d_lin * v + c_blend * v * |v|` mit `c_blend = 15 000 N*s^2/m^2`

3. **Endanschlagfeder (x > 0.80 m):**
   * `F_anschlag = c_kontakt * (x - 0.80 m) + d_kontakt * v`  
     mit Federsteifigkeit `c_kontakt = 5 * 10^7 N/m` (50 MN/m) und Dämpfung `d_kontakt = 40 000 N*s/m`.
   * Für x <= 0.80 m ist `F_anschlag = 0 N`.

---

## 2. Ereignis- & Schnittpunktbehandlung (Kollisions-Interpolation)

Um unrealistisches Durchdringen (Tunneling) an Begrenzungsflächen numerisch auszuschließen, wird die lineare Schnittpunkt-Interpolation gemäß Abschnitt 2.4 des Aufgabenblatts angewendet:

### 2.1 Mathematische Formulierung
Tritt im diskreten Zeitschritt k -> k+1 eine unzulässige Penetration der Anschlagsgrenze (x > s_max mit s_max = 0.80 m) bzw. des Bodens auf, wird der exakte Auftreffzeitpunkt t* und Zustand x* linear interpoliert:

* `tau = (s_max - x_k) / (x_{k+1} - x_k)` mit `tau in [0, 1]`
* `t* = t_k + tau * dt`
* `x* = x_k + tau * (x_{k+1} - x_k)`

### 2.2 Relevanz im Zylinder-Modell
* **In Stufe A (Bodenaufprall):** Exakte Nullstellen-Interpolation verhindert Tunneling bei y = 0 m und liefert die exakte analytische Flugzeit und Wurfweite.
* **In Track A (Festanschlag):** Durch die massive Bremswirkung der quadratischen Blendenreibung im Bereich x >= 0.65 m dissipiert das System im Nominalbetrieb ausreichend kinetische Energie, sodass der Kolben bei x_max ca. 0.775 m zum Stillstand kommt und den mechanischen Festanschlag bei 0.80 m nicht berührt. Bei Ausfall der Dämpfung oder stark vergrößertem Druck verhindert die Schnittpunkt-Interpolation das Überschwingen in unphysikalische Tiefen der Anschlagfeder.

---

## 3. Parameterstudie & Stabilitätsanalyse

Die Simulation wurde bis t_end = 0.10 s für verschiedene Integrationsschrittweiten dt durchgeführt.

### 3.1 Numerische Ergebnisse (Konsolen-Messwerte)

| Solver | Schrittweite dt | x_max [m] | a_min [m/s^2] | Stabilitätsstatus |
| :--- | :--- | :--- | :--- | :--- |
| **Euler** | 10 µs | 0,7756 | -166 918,5 | **Stabil** |
| **Euler** | 100 µs | 0,7764 | -167 921,2 | **Stabil** |
| **Euler** | 500 µs | - | - | **INSTABIL (Explosion)** |
| **Euler** | 2 ms | - | - | **INSTABIL (Explosion)** |
| **Heun** | 10 µs | 0,7754 | -157 582,3 | **Stabil** |
| **Heun** | 100 µs | 0,7749 | -86 191,5 | **Stabil** |
| **Heun** | 500 µs | 0,7571 | -1 458,2 | **Stabil** |
| **Heun** | 2 ms | - | - | **INSTABIL (Explosion)** |

### 3.2 Analyse der Stabilitätsgrenze (dt_krit)
* **Expliziter Euler:** Das Verfahren 1. Ordnung wird im stark nichtlinearen, steifen Bereich ab ca. dt_krit = 200 µs bis 300 µs instabil. Bei dt = 500 µs schaukeln sich die Oszillationen exponentiell auf und die Simulation explodiert sofort.
* **Heun-Verfahren (RK2):** Dank des Prädiktor-Korrektor-Prinzips und der Mittelung der Steigungen über das Intervall besitzt Heun ein signifikant größeres Stabilitätsgebiet. Es fängt die steife Verzögerung auch bei dt = 500 µs noch stabil ab. Erst bei dt = 2 ms überschreitet die Schrittweite auch bei Heun das Stabilitätsgebiet.

---

## 4. Software-Architektur & Entkopplung

Das Projekt trennt Simulationslogik, Integration und Ein-/Ausgabe strikt:
1. **Model (`HydraulicCylinderModel`):** Berechnet die Kräfte und die Systemableitung x_dot = f(t, x). Vollkommen frei von I/O- oder Schleifenlogik.
2. **Solver (`EulerSolver`, `HeunSolver`):** Zustandslos implementierte Integrationsalgorithmen mit Einzelschritt-Schnittstelle.
3. **I/O (`Program`):** Steuert die Parameterstudie, die formatierte Konsolentabelle sowie den Export der Trajektoriendaten nach `simulation_cylinder.csv`.