# Übung 05 – 3D-SCARA-Fertigungszelle mit hierarchischem Szenengraph (Track A)

**Lehrveranstaltung:** Systemsimulation / Digitaler Zwilling – FH OÖ Campus Wels
**Team:** _Name 1, Name 2_
**Technologie:** C# 12 / .NET 8, WPF, SharpGL (OpenGL 2.1 Fixed-Function-Pipeline)

![Screenshot der Anwendung](screenshot.png)

Die Anwendung simuliert eine **4-Achs-SCARA-Pick-and-Place-Zelle** in 3D. Der Roboter ist als
**hierarchischer Szenengraph** aufgebaut: Jedes Glied wird in seinem lokalen Koordinatensystem
gezeichnet, die Gesamtlage entsteht durch den OpenGL-Matrix-Stack (`glPushMatrix` / `glPopMatrix`).
Ein Werkstück kann per Teach-In-Bahnsteuerung von Station A nach Station B transportiert werden.

---

## 1. Starten & Testen

```powershell
cd Kapitel\05_3D_OpenGL_Szenengraph\Uebung\Vorlage
dotnet run --project SceneGraph3D     # Anwendung starten
dotnet test                           # 5 Unit-Tests (SceneGraph3D.Tests)
```

---

## 2. Kinematik-Schema

### 2.1 Szenengraph (Knotenhierarchie)

```
Root (Welt, Ursprung auf dem Hallenboden)
 ├── Base ................ Sockel-Zylinder (statisch)
 │    └── UpperArm ....... Achse 1: Ty = H_base,  Ry = θ1      (Schulter, Drehung um Y)
 │         └── ForeArm ... Achse 2: Tx = L1,      Ry = θ2      (Ellenbogen, Drehung um Y)
 │              └── Pinole Achse 3: Tx = L2,      Ty = −d3     (Vertikalhub, Translation)
 │                   └── Wrist ....... Achse 4: Ry = θ4         (Handgelenk, Drehung um Y) = TCP
 │                        ├── LeftFinger ... Tz = −g_width/2    (Greiferbacke links)
 │                        ├── RightFinger .. Tz = +g_width/2    (Greiferbacke rechts)
 │                        ├── StatusLamp ... Statusleuchte (Orange / Grün / Blau)
 │                        └── [Workpiece] .. nur solange gegriffen (Reparenting)
 ├── StationA ............ Aufnahmestation (1,10 | 0 | −0,40) m
 ├── StationB ............ Ablagestation (aus Teach-Pose B berechnet)
 └── Workpiece ........... Würfel 0,12 m (liegt hier, solange nicht gegriffen)
```

Jeder Kindknoten folgt automatisch allen Elternbewegungen:
`M_Welt(Kind) = M_lokal(Kind) · M_Welt(Eltern)`.
Es werden **keine Weltkoordinaten von Hand berechnet** – Zeichnen (`_rootNode.Render(gl)`) und
TCP-Berechnung (`GetWorldPosition()`) verwenden dieselben Knotentransformationen.

### 2.2 Seitenansicht der Kette

```
        θ1 (um Y)          θ2 (um Y)
   ┌──────●═══════════════════●══════════════════┐
   │      │       L1 = 1,0 m        L2 = 0,8 m   │
   │ Base │ H_base = 0,5 m                       ║  d3 (Hub nach unten)
   │      │                                      ║
 ──┴──────┴──────────────────────────────────  ┌─╨─┐ θ4 (um Y)
   Hallenboden (y = 0)                         │▌ ▐│ Parallelgreifer, Öffnung g_width
                                                 ● TCP
```

### 2.3 Gelenke

| Achse | Typ | Variable | Bereich | Knoten |
|:---:|:---|:---:|:---:|:---|
| 1 | Rotation um Y (Schulter) | θ1 | −150° … +150° | `_arm1Node.Ry` |
| 2 | Rotation um Y (Ellenbogen) | θ2 | −150° … +150° | `_arm2Node.Ry` |
| 3 | Translation in −Y (Pinole) | d3 | 0 … 0,5 m | `_pinoleNode.Ty = −d3` |
| 4 | Rotation um Y (Handgelenk) | θ4 | −180° … +180° | `_wristNode.Ry` |
| G | Parallelgreifer (symmetrisch) | g_width | 0,02 … 0,16 m | `_left/_rightFingerNode.Tz = ∓g/2` |

### 2.4 Analytische Vorwärtskinematik (TCP)

Mit L1 = 1,0 m, L2 = 0,8 m, H_base = 0,5 m:

$$x_{TCP} = L_1 \cos\theta_1 + L_2 \cos(\theta_1 + \theta_2)$$
$$z_{TCP} = -\big(L_1 \sin\theta_1 + L_2 \sin(\theta_1 + \theta_2)\big)$$
$$y_{TCP} = H_{base} - d_3$$
$$\psi_{Greifer} = \theta_1 + \theta_2 + \theta_4$$

(Das Minus bei z kommt daher, dass eine positive Drehung um die Y-Achse die X-Achse in Richtung −Z dreht.)
Die gelbe Kugel zeigt den analytisch berechneten TCP; in der Sidebar wird er mit dem TCP aus dem
Szenengraphen verglichen (**Deckungsfehler Δ = 0,000 mm**).

---

## 3. Bedienung

| Eingabe | Funktion |
|:---|:---|
| Linke Maustaste ziehen | Orbit-Kamera drehen (Azimut θ, Elevation φ auf ±85° begrenzt → kein Gimbal Lock) |
| Rechte Maustaste ziehen | Zielpunkt verschieben (Panning) |
| Mausrad | Zoom (Distanz r) |
| Slider θ1, θ2, d3, θ4, g_width | Gelenke von Hand verfahren |
| Teach-In: „Teachen“ / „Anfahren“ | Pose Home / A / B speichern bzw. flüssig anfahren |
| „Pick & Place Zyklus starten“ | kompletter Transport A → B → Home |
| „Werkstück zurücksetzen“ | Würfel wieder auf Station A |
| Checkbox „Spotlight“ | Arbeitszellen-Spotlight `GL_LIGHT1` ein/aus |

---

## 4. Umsetzung

### Stufe 1 – Basisaufgabe
- **1.1 Szenengraph-Rendering:** Zeichenlogik je Knoten in `RenderCustomGeometry`; `RenderRobot()` ruft nur noch `_rootNode.Render(gl)` auf. Skalierungen bleiben lokal (Push/Pop), damit Kindknoten nicht verzerrt werden.
- **1.2 Panning:** `OrbitCamera.Pan()` verschiebt den Zielpunkt quer zur Blickrichtung: Δx = −Δright·cos θ, Δz = +Δright·sin θ, Δy = Δup.
- **1.3 Werkstück:** Würfel (0,12 m) bei (1,10 | 0,06 | −0,40) m; 3D-Abstand d = ‖p_TCP − p_Werkstück‖ in der Statusleiste, grün bei d < 0,12 m.
- **1.4 Tests:** `dotnet test` → 5/5 grün.

### Track A – Industrie
- **A.1 Achse 4 & Parallelgreifer:** `_wristNode` (θ4) mit `_leftFingerNode` / `_rightFingerNode` als Kindknoten. Der Knotenursprung liegt auf der Backen-Innenfläche → g_width ist exakt die lichte Weite.
- **A.2 Teach-In:** `DispatcherTimer` (60 Hz) interpoliert alle 5 Gelenke synchron (PTP) mit kubischem Profil s(t) = 3t² − 2t³ (ruckfrei an Start und Ziel). Die Fahrdauer ergibt sich aus Weg und maximaler Gelenkgeschwindigkeit; die Zeit wird mit einer `Stopwatch` gemessen. Ziele laufen über eine Warteschlange.
- **A.3 Pick-and-Place:** Greifen bei g_width ≤ 0,125 m und d < 0,12 m durch **Reparenting** (`_wristNode.AddChild(_workpieceNode)`, lokale Koordinaten → 0). Loslassen bei g_width > 0,13 m (Hysterese): über Station B exakt auf B, sonst auf den Boden. Gegriffen schließen die Backen nicht enger als der Würfel.
- **A.4 Spotlight & Status:** `GL_LIGHT1` als warmweißer Deckenstrahler (Cutoff 32°). `GL_POSITION` / `GL_SPOT_DIRECTION` werden **nach** `_camera.Apply(gl)` gesetzt → raumfest. Fein gekachelter Boden macht den Lichtkegel sichtbar (Fixed-Function-Licht wird nur an Eckpunkten berechnet). Statusleuchte am Handgelenk: **Orange** = bereit, **Grün** = gegriffen, **Blau** = auf B abgelegt.

### Beleuchtung & Normalen
Phong-Modell mit `GL_LIGHT0` (Hauptlicht) und `GL_LIGHT1` (Spot), Materialglanz `GL_SHININESS = 64`,
`GL_NORMALIZE` für skalierte Körper. Alle Primitive (Würfel, Kugel, Zylinder inkl. Deckelflächen,
Boden) setzen eigene Normalenvektoren mit `gl.Normal(...)`.

---

## 5. Projektstruktur

```
Vorlage/
├── SceneGraph3D/
│   ├── Camera/OrbitCamera.cs     Orbit-Kamera (Kugelkoordinaten, Clamping, Pan, Zoom)
│   ├── Scene/SceneNode.cs        Szenengraph-Knoten (Render rekursiv, Welt-/Lokalmatrizen)
│   ├── MainWindow.xaml           Oberfläche (Viewport + Sidebar)
│   └── MainWindow.xaml.cs        Szenenaufbau, Kinematik, Teach-In, Pick-and-Place, Licht
├── SceneGraph3D.Tests/           MSTest-Unit-Tests
└── README.md
```

 
 
