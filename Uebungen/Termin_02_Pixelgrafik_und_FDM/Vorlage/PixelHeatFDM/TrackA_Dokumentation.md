# Track A – CPU-Kühlkörper-Optimizer (FDM-Simulation)

Zusammenfassung von Funktion, Modell und Code des Moduls `TrackA` im Projekt `PixelHeatFDM`.

---

## 1. Was das Programm macht

Das Programm simuliert den **Querschnitt eines CPU-Packages mit Kühler** (2D, 200 × 200 Zellen, Δx = 0,2 mm, also 40 × 40 mm) und zeigt die Temperaturverteilung live als Farbbild. Es dient dazu,

- die Wärmeausbreitung von Die → TIM → Kupfer-Heatspreader → Aluminium-Finnen → Umgebungsluft zu beobachten,
- den **Lüfterausfall** (h = 250 → 20 W/m²K) live umzuschalten und die Folgen auf die CPU-Temperatur zu sehen,
- die **numerische Stabilitätsgrenze** des expliziten Verfahrens experimentell zu bestimmen.

Das Modul läuft als **zusätzliches Fenster** neben dem bestehenden Programm und teilt keine Klassen mit ihm (eigener Namespace `PixelHeatFDM.TrackA`).

---

## 2. Physikalisches Modell

### Gleichung

$$\rho c_p \frac{\partial T}{\partial t} = \nabla\cdot(\lambda \nabla T) + \dot q_v \qquad\text{mit}\qquad \rho c_p = \frac{\lambda}{a}$$

### Geometrie (Pixelkoordinaten, y = 0 ist die PCB-Seite unten)

| Zone | Material | Pixelbereich | Größe |
|---|---|---|---|
| CPU-Die | Silizium | x 80–119, y 0–9 | 40 × 10 |
| Wärmeleitpaste (TIM) | TIM | x 80–119, y 10–11 | 40 × 2 |
| Heatspreader | Kupfer | x 40–159, y 12–31 | 120 × 20 |
| 10 Kühlfinnen | Aluminium | je 8 Pixel breit, 4 Pixel Luftkanal, y 32–199 | 10 × (8 × 168) |
| Rest | Luft | – | nicht simuliert |

### Materialwerte

| Material | λ (W/m·K) | a (m²/s) |
|---|---|---|
| Silizium | 148 | 8,9·10⁻⁵ |
| TIM | 4,5 | 2,5·10⁻⁶ |
| Kupfer | 398 | 1,15·10⁻⁴ |
| Aluminium | 237 | 9,7·10⁻⁵ |

### Quellterm

150 W gleichmäßig im Die: q̇ᵥ = P / V_Die. Für das Volumen wird eine **Tiefe von 40 mm** angenommen (Annahme, die Aufgabe gibt keine vor).

### Randbedingungen

- **PCB-Unterseite, Die-Seitenflächen, Spreader-Unterseite:** adiabat (Neumann, ∂T/∂n = 0).
- **Kühlflächen (Aluminium und Kupfer gegen Luft):** Robin-Randbedingung  −λ ∂T/∂n = h (T − T∞) mit T∞ = 25 °C.
  - Normalbetrieb: h = 250 W/m²K
  - Lüfterausfall: h = 20 W/m²K

> **Annahme:** Konvektion wirkt nicht nur an den Finnen, sondern an allen freien Kupfer- und Aluminiumflächen (außer Unterseite). Strenger Aufgabenwortlaut (nur Finnen) lässt sich in `CoolerGrid.Rebuild()` über die Variable `conv` einstellen.

---

## 3. Numerisches Verfahren

Explizites Zeitschrittverfahren (FTCS) in Finite-Volumen-Form mit 5-Punkt-Stern:

$$T_{ij}^{n+1}=T_{ij}^n+\sum_{\text{Nachbarn}} c_k\,(T_k-T_{ij})^n + c_R\,(T_\infty-T_{ij})^n + c_Q$$

mit den vorberechneten Koeffizienten

- Leitung: $c_k = \dfrac{\Delta t\,\lambda_{face}}{\rho c_p\,\Delta x^2}$, wobei $\lambda_{face}=\dfrac{2\lambda_1\lambda_2}{\lambda_1+\lambda_2}$ (harmonisches Mittel an Materialgrenzen)
- Robin: $c_R=\dfrac{\Delta t\,h_{eff}}{\rho c_p\,\Delta x}$, mit $h_{eff}=\dfrac{1}{1/h+\Delta x/(2\lambda)}$ (Halbzellen-Leitungswiderstand eingerechnet)
- Quelle: $c_Q=\dfrac{\Delta t\,\dot q_v}{\rho c_p}$

Die Matrizen für λᵢⱼ, aᵢⱼ und q̇ᵢⱼ sind flach gespeichert; um das Gitter liegt ein Geisterrand aus Luftzellen, damit der Rechenkern keine Randfälle braucht. Der Zeitschritt läuft parallel über Zeilenblöcke (`Parallel.For`) mit Doppelpuffer.

---

## 4. Stabilitätsstudie (Aufgabe 4)

### Analytisch

$$\Delta t_{krit}=\frac{\Delta x^2}{4\,a_{max}}=\frac{(2\cdot10^{-4}\,\text{m})^2}{4\cdot 1{,}15\cdot10^{-4}\,\text{m}^2/\text{s}}\approx 8{,}70\cdot10^{-5}\,\text{s}\;(86{,}96\ \mu\text{s})$$

Die gitterbasierte Grenze (größte Koeffizientensumme) liefert denselben Wert.

### Experiment (Knopf „Stabilitätsstudie“)

1. Δt wird ausgehend von 0,25 · Δt_krit schrittweise verdoppelt.
2. Beim ersten Explodieren wird der Übergang per **Bisektion** (10 Halbierungen) eingegrenzt.
3. „Explodiert“ heißt: NaN/Inf oder T > 3000 °C bzw. < −200 °C, Budget 20 000 Schritte pro Versuch.

### Gemessene Ergebnisse (Auszug aus dem Protokoll)

| Δt / Δt_krit | Δt | Ergebnis |
|---|---|---|
| 0,25 | 21,74 µs | stabil |
| 0,5 | 43,48 µs | stabil |
| 1,0 | 86,96 µs | stabil |
| 2,0 | 173,91 µs | **explodiert nach 31 Schritten** |
| 1,5 | 130,4 µs | explodiert nach 51 Schritten |
| 1,25 | 108,7 µs | explodiert nach 96 Schritten |
| 1,125 | 97,8 µs | explodiert nach 168 Schritten |
| 1,0625 | 92,4 µs | explodiert nach 328 Schritten |
| 1,03125 | 89,7 µs | explodiert nach 680 Schritten |
| 1,015625 | 88,3 µs | explodiert nach 1512 Schritten |
| 1,0078 | 87,6 µs | explodiert nach 4128 Schritten |

### Interpretation

- Stabil bis Δt_krit, instabil oberhalb davon. Die Theorie stimmt mit dem Experiment überein.
- Die Schrittzahl bis zur Explosion verdoppelt sich ungefähr mit jeder Halbierung des Abstands zur Grenze: Der Verstärkungsfaktor pro Schritt liegt knapp über 1, und je näher man an Δt_krit kommt, desto langsamer wächst die Störung.
- Direkt an der Grenze hängt der gefundene Kipppunkt vom Schrittbudget ab. Mit mehr Schritten rückt er weiter an 1,00 · Δt_krit heran.

---

## 5. Bedienung

| Element | Funktion |
|---|---|
| **T_max (groß)** | Live-Maximaltemperatur im Die (grün < 80 °C, gelb, rot > 100 °C) |
| **Lüfter normal / Lüfterausfall** | schaltet h = 250 ↔ 20 W/m²K, live und ohne Reset |
| **Δt-Slider** | Faktor × Δt_krit (0,1–2,5); über 1,0 explodiert das Gitter |
| **Pause / Reset** | Simulation anhalten bzw. auf 25 °C zurücksetzen |
| **Stabilitätsstudie** | startet die Verdopplung + Bisektion im Hintergrund, Protokoll im Textfeld |
| **Maus über Bild** | zeigt Material und Temperatur der Zelle |

Beim Explodieren stoppt die Simulation, das Bild wird magenta und es erscheint „NUMERISCH EXPLODIERT“.

---

## 6. Dateiübersicht

| Datei | Aufgabe |
|---|---|
| `CoolerGrid.cs` | Physik: Geometrie, Materialmatrizen, Koeffizienten, Zeitschritt, Randbedingungen, Auswertung |
| `CoolerRenderer.cs` | Temperaturfeld → Farbbild (`WriteableBitmap`, Jet-Colormap) |
| `CoolerStabilityStudy.cs` | Automatische Stabilitätsstudie |
| `CoolerWindow.xaml` | Oberfläche (Bild, Anzeige, Umschalter, Slider, Log) |
| `CoolerWindow.xaml.cs` | Steuerung: Timer, Simulationsschleife, Ereignisse |

### Fenster öffnen

```csharp
new PixelHeatFDM.TrackA.CoolerWindow().Show();
```

---

## 7. Annahmen und Grenzen

- 2D-Modell mit angenommener Tiefe von 40 mm (bestimmt die Höhe der Temperaturen).
- Luft wird nicht simuliert, nur als Randbedingung (Robin) berücksichtigt.
- Konvektion an allen freien Kupfer- und Aluminiumflächen außer der Unterseite.
- Wärmeübergangszahl h ist konstant (keine Temperaturabhängigkeit, keine Strahlung).
- Die angezeigten Temperaturen sind Momentanwerte der laufenden Simulation. Der stationäre Zustand wird erst nach einigen Sekunden Simulationszeit erreicht.
