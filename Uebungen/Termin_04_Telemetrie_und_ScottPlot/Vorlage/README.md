# ScottPlotTelemetry: Echtzeit-Telemetrie mit ScottPlot 5 und Welford-Statistik

**Lehrveranstaltung:** Systemsimulation / Digitaler Zwilling
**Studiengang:** B.Sc. Automatisierungstechnik, 5. Semester, FH OÖ Campus Wels
**Aufgabenblatt:** 04 – Telemetrie, ScottPlot 5 & Welford-Statistik
**Gewählter Track:** Track A (Industrie): Antriebsprüfstand und Schwingungs-Leitstand
**Technologie:** C# 12, .NET 8, WPF, ScottPlot.WPF 5.x, Microsoft.Msagl.WpfGraphControl

---

## 1. Überblick

Die Anwendung besteht aus zwei Fenstern:

| Fenster | Inhalt | Aufgabenteil |
|---|---|---|
| `MainWindow` | Zweikanaliger 50-Hz-Leitstand mit ±3σ-Toleranzband, Fensterstatistik und Anomalie-Zähler | Stufe A (In-Class Sprint) |
| `TrackAWindow` | Prüfstand-Dashboard mit 3 ScottPlot-Panels und MSAGL-Topologie | Stufe B, Track A |

Beide Fenster werden über einen `DispatcherTimer` mit 20 ms Intervall (50 Hz) getaktet. Die Daten sind synthetisch (Sinus mit Rauschen), sie werden im Timer-Tick erzeugt.

### Projektstruktur

```
ScottPlotTelemetry/
├── Data/
│   └── CircularBuffer.cs        Ringpuffer fester Größe, allokationsfrei
├── Statistics/
│   └── WelfordStatistics.cs     Online-Mittelwert und -Varianz nach Welford
├── MainWindow.xaml(.cs)         Stufe A: zweikanaliger Leitstand
├── TrackAWindow.xaml(.cs)       Stufe B / Track A: Antriebsprüfstand
└── TelemetryTests/              Unit-Tests (xUnit, `dotnet test`)
```

### Starten

1. `ScottPlotTelemetry.sln` in Visual Studio öffnen und `ScottPlotTelemetry` als Startprojekt setzen.
2. Mit F5 starten. Das `MainWindow` öffnet sich.
3. Über den Button **Track A öffnen** startet das Prüfstand-Dashboard.
4. Tests: `dotnet test` im Projektordner.

---

## 2. Mathematische Grundlage: Welford-Algorithmus

Die Lehrbuchformel der Stichprobenvarianz

```
s² = 1/(k-1) · ( Σ xᵢ² − (1/k)·(Σ xᵢ)² )
```

subtrahiert zwei große, fast gleiche Zahlen. Bei großen Messwerten mit kleiner Streuung (z. B. Netzfrequenz 50,001 Hz) führt das zu katastrophaler Auslöschung und im Extremfall zu negativen Varianzen.

Der Welford-Algorithmus (1962) aktualisiert pro Messwert nur Mittelwert und die Summe der quadratischen Abweichungen M2:

```
delta   = x_k − mean_{k-1}
mean_k  = mean_{k-1} + delta / k
delta2  = x_k − mean_k
M2_k    = M2_{k-1} + delta · delta2

s² = M2 / (k−1)       σ = √s²
```

Daraus ergibt sich das dynamische Toleranzband `mean ± 3σ`. Bei Normalverteilung liegen 99,73 % aller Werte darin.

**Eigenschaften der Umsetzung** (`WelfordStatistics.cs`):

- O(1) Zeit und O(1) Speicher pro Messwert, es wird keine Historie gespeichert.
- Die zweite Differenz `delta2` nutzt den **neuen** Mittelwert, das ist für die Korrektheit wichtig.
- Zusätzlich laufen `Min` und `Max` online mit.
- Kein LINQ, keine Arrays, keine Allokationen.

---

## 3. Stufe A: MainWindow

### 3.1 Funktionen

- **Zwei Kanäle:** Das verrauschte Messsignal (cyan) und die ungestörte Referenz `y_ref(t) = 100 + 15·sin(2π·0,5·t)` (orange) laufen als `DataStreamer` mit 500 Samples (10 s).
- **Toleranzband:** Mittelwert (gelb) und ±3σ (rot gestrichelt) werden pro Tick aus der Welford-Statistik aktualisiert, sobald mehr als 10 Samples vorliegen.
- **Fensterstatistik:** Mittelwert, Min und Max der letzten 10 s stehen im Footer neben dem Welford-Langzeitmittelwert.
- **Entprellte Anomalie-Erkennung:** Ein Peak hält das Badge 25 Ticks (0,5 s) rot, und ein Gesamtzähler zählt die Ereignisse.

### 3.2 Behobener GC-Leak

In der Vorlage wurde bei jedem Tick (50 Mal pro Sekunde) ein neues `SolidColorBrush` für das Status-Badge angelegt. Die Lösung:

- Vier `static readonly SolidColorBrush`-Felder, einmalig im statischen Konstruktor angelegt und mit `Freeze()` unveränderlich gemacht.
- Im Tick werden nur diese Referenzen zugewiesen, und nur dann, wenn sich der Zustand des Badges ändert.

### 3.3 Gleitendes Fenster ohne Allokation

`_buffer.CopyTo(_windowCopy)` kopiert den Ringpuffer in ein einmalig angelegtes Array. Mittelwert, Min und Max werden in einer einfachen `for`-Schleife berechnet. Es wird bewusst kein LINQ (`Average()`, `Min()`) verwendet, weil das Iteratoren und Delegates allokiert.

### 3.4 Entprellung und Zählung

```
Anomalie erkannt ─► Haltezähler = 25
                    wenn Haltezähler vorher 0 war: Anomalie-Zähler++
keine Anomalie   ─► Haltezähler-- (bis 0)
Badge rot        ⇔  Haltezähler > 0
```

Der Zähler erhöht sich nur beim Übergang von 0 auf aktiv. So wird ein einzelnes Ereignis genau einmal gezählt, auch wenn mehrere Ticks hintereinander außerhalb liegen.

![MainWindow mit injizierten Peaks](images/mainwindow_anomalien.png)

*Abbildung 3: MainWindow nach mehreren injizierten Peaks. Das Messsignal (cyan) folgt der Referenz (orange), die Peaks liegen deutlich über der oberen 3σ-Grenze. Nach 10 215 Messwerten liegen Mittelwert bei 100,00 und σ bei 10,73, das Toleranzband bleibt mit [67,8 ... 132,2] stabil und wird von den Peaks nicht aufgeweitet. Der Footer stellt den gleitenden 10-s-Mittelwert (100,88) dem Welford-Langzeitmittelwert (100,00) gegenüber. Der Zähler steht auf 1, obwohl mehrere Peaks sichtbar sind: Die Peaks lagen jeweils weniger als 25 Ticks (0,5 s) auseinander, die Haltezeit wurde laufend verlängert, und das Ganze zählt als ein zusammenhängendes Ereignis. Das Badge ist inzwischen wieder grün, weil der letzte Peak länger als 0,5 s zurückliegt.*

### 3.4a Masking-Effekt (Designentscheidung)

Der per Knopfdruck eingespeiste Peak (+60) geht **nur** in den Plot, den Fensterpuffer und die Anomalie-Prüfung ein. Welford wird mit dem ungestörten Wert gefüttert. Fließt der Peak in die Statistik ein, bläht er σ auf (in einem Test stieg σ von ca. 10,8 auf 14,1), das Band wird breiter, und folgende Peaks werden nicht mehr zuverlässig erkannt. Dieses Phänomen heißt Masking: Die Anomalie versteckt sich selbst.

In einem realen System ist nicht bekannt, welcher Wert gestört ist. Dort würden robuste Verfahren (Median/MAD) oder ein Aktualisieren der Statistik nur bei unauffälligen Werten eingesetzt.

---

## 4. Stufe B, Track A: Antriebsprüfstand

### 4.1 Dashboard-Architektur

```
┌───────────────────────────┬───────────────────────────┐
│ Panel 1: Zeitbereich      │ Panel 2: Phasenraum       │
│ n(t), M(t), ±3σ-Band,     │ Arbeitspunkt im M-n-      │
│ Warn-Marker               │ Kennfeld, P_max-Grenze    │
├───────────────────────────┼───────────────────────────┤
│ Panel 3: Histogramm       │ Panel 4: MSAGL-Topologie  │
│ a_vib in 20 Bins,         │ Umrichter → E-Motor →     │
│ Gauß-Kurve                │ Kupplung → Getriebe →     │
│                           │ Lastbremse                │
└───────────────────────────┴───────────────────────────┘
```

![Track A Dashboard im Normalbetrieb](images/trackA_normalbetrieb.png)

*Abbildung 1: Track-A-Dashboard im Normalbetrieb. Panel 1 zeigt Drehzahl und Drehmoment innerhalb des ±3σ-Bandes, Panel 2 den Arbeitspunkt unterhalb der P_max-Kurve, Panel 3 das Vibrations-Histogramm mit der darüberliegenden Gauß-Kurve, Panel 4 den Antriebsstrang mit grünen Sensorknoten. Der Footer zeigt Drehzahl, Drehmoment-Mittelwert mit 3σ-Bandbreite, Vibrations-RMS und Schlupf-Ticks.*

### 4.2 Panel 1: Zeitbereich

- Zwei Y-Achsen: links die Drehzahl in U/min, rechts das Drehmoment in Nm.
- Das ±3σ-Band des Drehmoments kommt aus einer eigenen Welford-Instanz.
- **Schlupf-/Kavitationserkennung:** Ein magentafarbener Marker erscheint, wenn das Drehmoment für **mehr als 3 aufeinanderfolgende Ticks** außerhalb des Bandes liegt. Dadurch löst ein einzelner Rausch-Ausreißer keinen Alarm aus.
- Wie in Abschnitt 3.4a wird Welford mit dem ungestörten Drehmoment gefüttert. Das Band passt sich dem simulierten Fehler nicht an.

![Track A bei aktivem Schlupf](images/trackA_schlupf.png)

*Abbildung 2: Track A bei aktivem Schlupf. Das Drehmoment bricht um 75 Nm ein und verlässt das ±3σ-Band. Nach mehr als 3 aufeinanderfolgenden Verletzungen erscheint der magentafarbene Marker am rechten Rand von Panel 1, das Badge wird rot, und E-Motor und Kupplung im Graphen färben sich rot. Das Band selbst bleibt stabil, weil Welford mit dem ungestörten Drehmoment gefüttert wird. Im Histogramm erscheinen die erhöhten Vibrationswerte bei 3 bis 4,5 mm/s². Der Footer zeigt 79 Schlupf-Ticks.*

### 4.3 Panel 2: Phasenraum

Der aktuelle Arbeitspunkt (n, M) wird als Marker im Kennfeld angezeigt. Die thermische Leistungsgrenze folgt aus

```
P = 2π · n · M ≤ P_max   ⇒   M_max = P_max / ω,   ω = 2π · n/60
```

wobei die Drehzahl von U/min in rad/s umgerechnet wird. Mit `P_max = 45 kW` entsteht die rote Grenzkurve.

### 4.4 Panel 3: Histogramm und Gauß-Kurve

- 20 Bins im Bereich von −5 bis +5 mm/s² über die letzten 500 Vibrationswerte.
- Die Balkenhöhen sind auf eine Dichte normiert (`Anzahl / (n · Binbreite)`), damit sie direkt mit der theoretischen Gauß-Dichte vergleichbar sind.
- Die Gauß-Kurve nutzt Mittelwert und Standardabweichung der Welford-Statistik.

**Allokationsfrei:** Die 20 `Bar`-Objekte und das Zählarray werden einmal beim Start angelegt und dem Plot hinzugefügt. Pro Tick wird nur `Array.Clear` aufgerufen und `Bar.Value` überschrieben. Ein erster Entwurf legte pro Tick `new int[]`, `new Bar[]` und 20 neue `Bar`-Objekte an und tauschte das `BarPlot` aus. Das wurde ersetzt.

### 4.5 Panel 4: MSAGL-Topologie

Der gerichtete Graph bildet den Antriebsstrang ab. Die überwachten Knoten E-Motor und Kupplung sind im Normalbetrieb grün und werden bei Schlupf rot. Das Neusetzen von `_graphViewer.Graph` löst eine Layoutberechnung aus, deshalb geschieht es nur bei einem Zustandswechsel und nicht in jedem Tick.

### 4.6 Bedienung

| Button | Funktion |
|---|---|
| Pause / Fortsetzen | Timer anhalten bzw. fortsetzen |
| Reset | Statistik, Puffer, Streams, Marker, Histogramm, Zähler und Anzeigen zurücksetzen |
| Simuliere Schlupf / Schlupf stoppen | Drehmoment −75 Nm und Vibration +3,5 mm/s² ein- bzw. ausschalten |

---

## 5. Allokationsfreiheit: Maßnahmen

| Maßnahme | Ort |
|---|---|
| Eingefrorene statische Brushes statt `new SolidColorBrush` im Tick | `MainWindow`, `TrackAWindow` |
| Ringpuffer `CircularBuffer<T>` mit fester Kapazität | `Data/CircularBuffer.cs` |
| Vorallokierte Kopier-Arrays (`_windowCopy`, `_vibCopy`) | beide Fenster |
| Histogramm-Balken einmalig anlegen, nur `Value` aktualisieren | `TrackAWindow` |
| Gauß-Arrays `_gaussX`/`_gaussY` in place überschreiben | `TrackAWindow` |
| Graph und Badge nur bei Zustandswechsel aktualisieren | beide Fenster |
| Welford statt Fenster-Neuberechnung der Statistik | `WelfordStatistics` |
| Kein LINQ im Tick | beide Fenster |

**Einschränkung:** Die Textfelder werden über String-Interpolation gebaut, und das allokiert kleine Strings. Deshalb werden sie im `MainWindow` nur jeden 5. Tick (10 Hz) aktualisiert. Die Datenstrukturen selbst (Puffer, Statistik, Plot-Daten, Brushes) sind allokationsfrei, die Textausgabe ist es nicht vollständig.

**Messung:** Die Heap-Entwicklung wurde in Visual Studio mit den Diagnostic Tools (*Debug → Windows → Show Diagnostic Tools*) über einen Lauf von ca. 1 Minute aufgezeichnet.

![Diagnostic Tools: Process Memory und CPU](images/memory_usage.png)

*Abbildung 4: Diagnostic Tools über eine Sitzung von ca. 1 Minute. Der Process Memory steigt in den ersten Sekunden beim Laden von WPF, ScottPlot und MSAGL und beim Anlegen der Puffer auf ca. 170 MB und bleibt danach flach, mit einer leichten Abnahme gegen Ende. Ein kontinuierlicher Anstieg ist nicht zu erkennen. Die gelben GC-Markierungen erscheinen nach dem Start ungefähr alle 10 s, der Garbage Collector läuft also nur selten und räumt jeweils wieder auf. Die CPU-Last liegt im Streaming-Betrieb meist im niedrigen einstelligen Prozentbereich.*

**Bewertung:** Der Verlauf ist mit einem Streaming ohne wachsende Heap-Allokation vereinbar. Ein Speicherleck (kontinuierlich steigende Kurve) liegt nicht vor. Die Messung zeigt allerdings nur den Gesamtspeicher des Prozesses und keine Allokationsrate pro Frame. Die seltenen GC-Läufe stammen von den verbleibenden kleinen Allokationen (Textfelder, ScottPlot-Rendering), die in der Einschränkung oben beschrieben sind.

---

## 6. Tests

```
dotnet test
```

Das Projekt `TelemetryTests` enthält vier Unit-Tests:

| Test | Prüft |
|---|---|
| `Test_CircularBuffer_OverwriteBehavior` | Der Ringpuffer überschreibt bei voller Kapazität das älteste Element |
| `Test_Welford_MatchesStandardSampleVariance` | Welford-Varianz stimmt mit der Standardformel der Stichprobenvarianz überein |
| `Test_Welford_CatastrophicCancellation_Resistance` | Numerische Stabilität bei großem Offset und kleiner Streuung |
| `Test_Welford_3SigmaAnomalyDetection` | Erkennung von Ausreißern außerhalb des ±3σ-Bandes |

![Test Explorer: 4 von 4 Tests bestanden](images/test_explorer.png)

*Abbildung 5: Test Explorer in Visual Studio. Alle 4 Tests bestehen (0 fehlgeschlagen), die Gesamtdauer beträgt 79 ms.*

**Testergebnis:** 4 bestanden, 0 fehlgeschlagen.

---

## 7. Bekannte Einschränkungen

- Die Gauß-Kurve nutzt die kumulative Welford-Statistik über die gesamte Laufzeit, das Histogramm zeigt nur die letzten 10 s. Nach einem Schlupf weichen beide deutlich voneinander ab (zweigipflige Verteilung), und das Normalverteilungsmodell passt dann nicht mehr. Das ist erwartetes Verhalten.
- Die Signale sind synthetisch. Rauschen ist gleichverteilt (nicht normalverteilt), deshalb sind die 99,73 % der Drei-Sigma-Regel nur eine Näherung.
- Der Zufallsgenerator hat einen festen Seed (42), die Läufe sind also reproduzierbar.
- Die Alarmlogik ist eine einfache Schwellwertprüfung. Eine echte Zustandsüberwachung würde robustere Verfahren nutzen.

---

## 8. Quellen

- ScottPlot 5 Dokumentation und Cookbook: https://scottplot.net/cookbook/5/
- Microsoft MSAGL: https://github.com/microsoft/automatic-graph-layout
- Welford, B. P. (1962): *Note on a Method for Calculating Corrected Sums of Squares and Products*, Technometrics 4(3).
- Wikipedia: *Algorithms for calculating variance*
