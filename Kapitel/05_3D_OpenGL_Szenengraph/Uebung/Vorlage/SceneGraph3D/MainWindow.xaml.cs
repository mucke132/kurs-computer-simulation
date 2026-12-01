// ===================== NEU [Track A – A.2] – START =====================
using System.Diagnostics;            // Stopwatch: exakte Zeitmessung für die Bahninterpolation
using System.Windows.Threading;      // DispatcherTimer: Takt für die Animation im UI-Thread
// ===================== NEU [Track A – A.2] – ENDE ======================
using System.Windows;
using System.Windows.Input;
using SceneGraph3D.Camera;
using SceneGraph3D.Scene;
using SharpGL;
using SharpGL.WPF;

namespace SceneGraph3D;

public partial class MainWindow : Window
{
    private readonly OrbitCamera _camera = new();
    private bool _isDragging = false;
    private Point _lastMousePos;

    // SCARA Geometrie-Konstanten
    private const float HBase = 0.5f;
    private const float L1 = 1.0f;
    private const float L2 = 0.8f;

    // Gelenkvariablen
    private float _theta1Deg = 30.0f;
    private float _theta2Deg = -45.0f;
    private float _d3 = 0.15f;

    // ===================== NEU [Track A – A.1] – START =====================
    // Achse 4: Handgelenks-Rotation theta4 um die vertikale Pinolenachse (Y) [°], Bereich [-180°, +180°]
    private float _theta4Deg = 0.0f;

    // Greiferöffnung g_width = lichte Weite zwischen den Backen-Innenflächen [m], Bereich [0,02; 0,16] m
    private float _gripWidth = 0.14f;

    // Greifer-Geometrie [m]
    private const float FingerThickness = 0.02f;  // Backendicke quer zur Greifrichtung (lokale Z-Achse)
    private const float FingerDepth = 0.05f;      // Backenbreite entlang lokaler X-Achse
    private const float FingerHeight = 0.14f;     // Backenhöhe (Y), zentriert um den TCP
    private const float TraverseY = 0.06f;        // Höhe der Querbalken-Traverse über dem TCP
    // ===================== NEU [Track A – A.1] – ENDE ======================

    // Szenengraph-Knoten
    private readonly SceneNode _rootNode = new("Root");
    private readonly SceneNode _baseNode = new("Base");
    private readonly SceneNode _arm1Node = new("UpperArm");
    private readonly SceneNode _arm2Node = new("ForeArm");
    private readonly SceneNode _pinoleNode = new("Pinole");

    // ===================== NEU [Track A – A.1] – START =====================
    // Erweiterung der Kinematikkette: Pinole -> Handgelenk (Achse 4) -> 2 Greiferbacken
    private readonly SceneNode _wristNode = new("Wrist");
    private readonly SceneNode _leftFingerNode = new("LeftFinger");
    private readonly SceneNode _rightFingerNode = new("RightFinger");
    // ===================== NEU [Track A – A.1] – ENDE ======================

    // ===================== NEU [Track A – A.2] – START =====================
    /// <summary>
    /// Eine Roboterpose = Satz aller 5 Gelenkwerte (theta1, theta2, d3, theta4, g_width).
    /// "readonly record struct": unveränderlicher Wertetyp -> Posen können gefahrlos kopiert und gespeichert werden.
    /// </summary>
    private readonly record struct JointPose(float Theta1Deg, float Theta2Deg, float D3, float Theta4Deg, float GripWidth)
    {
        /// <summary>
        /// Lineare Interpolation zwischen zwei Posen: s = 0 -> Start a, s = 1 -> Ziel b.
        /// Jedes Gelenk wird unabhängig interpoliert: q(s) = q_a + s · (q_b - q_a).
        /// </summary>
        public static JointPose Lerp(JointPose a, JointPose b, float s) => new(
            a.Theta1Deg + s * (b.Theta1Deg - a.Theta1Deg),   // Schulter
            a.Theta2Deg + s * (b.Theta2Deg - a.Theta2Deg),   // Ellenbogen
            a.D3        + s * (b.D3        - a.D3),          // Vertikalhub
            a.Theta4Deg + s * (b.Theta4Deg - a.Theta4Deg),   // Handgelenk
            a.GripWidth + s * (b.GripWidth - a.GripWidth));  // Greiferöffnung
    }

    // Gespeicherte Teach-In-Posen (Schlüssel = Tag der Buttons im XAML: "Home", "A", "B").
    // Vorbelegung, damit man sofort testen kann – per "Teachen"-Button jederzeit überschreibbar:
    //  - Home: gestreckter Arm, Pinole oben, Greifer offen
    //  - A:    über dem Werkstück (Selbsttest-Pose aus 1.3), theta4 = 38° -> Greifer in Welt achsparallel
    //          (Weltorientierung theta1 + theta2 + theta4 = 62° - 100° + 38° = 0°), Greifer offen
    //  - B:    Ablageposition, ebenfalls achsparallel (-40° + 60° - 20° = 0°)
    private readonly Dictionary<string, JointPose> _teachPoses = new()
    {
        ["Home"] = new JointPose(0.0f, 0.0f, 0.0f, 0.0f, 0.14f),
        ["A"]    = new JointPose(62.0f, -100.0f, 0.44f, 38.0f, 0.14f),
        ["B"]    = new JointPose(-40.0f, 60.0f, 0.44f, -20.0f, 0.14f),
    };

    // Bahnsteuerung: Warteschlange von Zielposen, die nacheinander abgefahren werden
    // (A.3 kann hier später einen ganzen Pick-and-Place-Zyklus einreihen).
    private readonly Queue<(string Name, JointPose Target)> _motionQueue = new();
    private readonly DispatcherTimer _motionTimer = new() { Interval = TimeSpan.FromSeconds(1.0 / 60.0) };   // ca. 60 Hz
    private readonly Stopwatch _motionClock = new();   // misst die echte Zeit seit Start des aktuellen Segments
    private bool _segmentActive = false;               // läuft gerade ein Fahrsegment?
    private JointPose _segmentStart;                   // Pose beim Start des Segments
    private JointPose _segmentTarget;                  // Zielpose des Segments
    private double _segmentDuration;                   // Dauer des Segments [s]
    private string _segmentName = "";                  // Name der Zielpose (für die Anzeige)
    private bool _suppressSliderEvents = false;        // verhindert 5 Einzel-Updates, wenn die Animation alle Slider setzt

    // Maximale Gelenkgeschwindigkeiten -> bestimmen die Fahrdauer (das langsamste Gelenk gibt den Takt vor)
    private const double MaxRotSpeedDegPerSec = 90.0;   // Drehachsen theta1, theta2, theta4 [°/s]
    private const double MaxLinSpeedMPerSec = 0.25;     // Vertikalhub d3 [m/s]
    private const double MaxGripSpeedMPerSec = 0.10;    // Greiferbacken g_width [m/s]
    private const double MinSegmentDuration = 0.3;      // Mindestdauer, damit auch kleine Wege sichtbar gefahren werden [s]
    // ===================== NEU [Track A – A.2] – ENDE ======================

    // ===================== NEU [Stufe 1.3] – START =====================
    // 3D-Werkstück auf dem Hallenboden (direktes Kind von _rootNode, NICHT Teil der Roboterkette)
    private readonly SceneNode _workpieceNode = new("Workpiece");

    // Werkstück-Geometrie & Greifdistanz [m]
    private const float WorkpieceSize = 0.12f;   // Kantenlänge des Würfels
    private const float GripDistance = 0.12f;    // TCP gilt ab d < 0,12 m als "in Greifdistanz"

    // Ergebnis der Distanzprüfung (wird in UpdateTcpCalculations() gesetzt, beim Rendern für die Farbe gelesen)
    private bool _workpieceInReach = false;
    // ===================== NEU [Stufe 1.3] – ENDE ======================

    // ===================== NEU [Track A – A.3] – START =====================
    /// <summary>Zustand des Werkstücks im Pick-and-Place-Ablauf (steuert Greiflogik und Farbe).</summary>
    private enum WorkpieceState
    {
        Ready,      // liegt frei auf dem Boden / auf Station A und kann gegriffen werden
        Gripped,    // hängt im Szenengraphen unter dem Handgelenk und fährt mit
        PlacedAtB,  // wurde auf Ablagestation B abgesetzt
    }
    private WorkpieceState _workpieceState = WorkpieceState.Ready;   // Startzustand: Werkstück liegt auf Station A

    // Greifschwellen [m]: Greifer gilt als "geschlossen", wenn g_width <= GripCloseWidth (knapp über 0,12-m-Würfel).
    // Zum Loslassen muss er weiter als GripReleaseWidth öffnen -> kleine Hysterese verhindert Flackern Greifen/Loslassen.
    private const float GripCloseWidth = 0.125f;
    private const float GripReleaseWidth = 0.13f;
    private const float PlaceRadius = 0.12f;          // max. horizontaler Abstand TCP <-> Station B, damit "auf B abgelegt" gilt

    // Stationen auf dem Hallenboden (eigene Szenenknoten direkt unter _rootNode)
    private const float StationAX = 1.10f;            // Aufnahmestation A = Startposition des Werkstücks (aus 1.3)
    private const float StationAZ = -0.40f;
    private float _stationBX;                         // Ablagestation B: wird beim Aufbau aus der Teach-Pose B berechnet
    private float _stationBZ;
    private const float StationSize = 0.24f;          // Kantenlänge der quadratischen Stationsplatten
    private readonly SceneNode _stationANode = new("StationA");
    private readonly SceneNode _stationBNode = new("StationB");
    // ===================== NEU [Track A – A.3] – ENDE ======================

    // ===================== NEU [Track A – A.4] – START =====================
    // Arbeitszellen-Spotlight GL_LIGHT1: hängt raumfest über der Zelle und strahlt senkrecht nach unten
    private const float SpotX = 1.0f;          // Position über der Mitte von Roboter, Station A und Station B [m]
    private const float SpotY = 3.0f;          // Deckenhöhe [m]
    private const float SpotZ = 0.0f;
    private bool _spotlightEnabled = true;     // per Checkbox in der Sidebar schaltbar (Vorher/Nachher-Vergleich)

    // Statusleuchte am Handgelenk: eigener Kindknoten -> fährt automatisch mit allen 4 Achsen mit
    private readonly SceneNode _statusLampNode = new("StatusLamp");
    // ===================== NEU [Track A – A.4] – ENDE ======================

    public MainWindow()
    {
        InitializeComponent();
        BuildSceneGraph();
        UpdateTcpCalculations();

        // ===================== NEU [Track A – A.2] – START =====================
        _motionTimer.Tick += MotionTimer_Tick;   // bei jedem Timer-Takt (60 Hz) wird ein Interpolationsschritt gerechnet
        UpdatePoseLabels();                      // vorbelegte Teach-In-Posen in der Sidebar anzeigen
        // ===================== NEU [Track A – A.2] – ENDE ======================
    }

    private void BuildSceneGraph()
    {
        // Hierarchie: Root -> Base -> Arm1 -> Arm2 -> Pinole
        _rootNode.AddChild(_baseNode);
        _baseNode.AddChild(_arm1Node);
        _arm1Node.AddChild(_arm2Node);
        _arm2Node.AddChild(_pinoleNode);

        // ===================== NEU [Track A – A.1] – START =====================
        // Erweiterte Hierarchie: ... -> Pinole -> Wrist (theta4) -> LeftFinger / RightFinger (±g_width/2)
        // Die Backen sind Kinder des Handgelenks und drehen/verfahren dadurch automatisch mit
        // theta1, theta2, d3 und theta4 mit – ohne jede manuelle Weltkoordinaten-Rechnung.
        _pinoleNode.AddChild(_wristNode);   // Handgelenk an die Pinolenspitze (TCP) hängen
        _wristNode.AddChild(_leftFingerNode);   // linke Backe ans Handgelenk hängen
        _wristNode.AddChild(_rightFingerNode);   // rechte Backe ans Handgelenk hängen
        // ===================== NEU [Track A – A.4] – START =====================
        _wristNode.AddChild(_statusLampNode);    // Statusleuchte ans Handgelenk hängen (neben dem Flansch auf der Traverse)
        // ===================== NEU [Track A – A.4] – ENDE ======================
        // ===================== NEU [Track A – A.1] – ENDE ======================

        // ===================== NEU [Stufe 1.1] – START =====================
        // (ersetzt den TODO-Kommentar der Vorlage)
        // [Stufe 1 - Aufgabe 1.1]: Lokale Zeichenlogik je Knoten.
        // Die Gelenk-Transformationen (Translate/Rotate) übernimmt SceneNode.Render() über Tx/Ty/Tz/Ry,
        // hier wird nur noch die Geometrie im lokalen Koordinatensystem des Knotens gezeichnet.

        // Basis (statischer Zylinder im Ursprung)
        _baseNode.RenderCustomGeometry = gl =>
        {
            gl.Color(0.4f, 0.45f, 0.5f);
            DrawCylinder(gl, 0.22f, HBase, 24);
        };

        // Arm 1: Schultergehäuse + Segment der Länge L1
        // Skalierung bewusst lokal (Push/Pop), NICHT über _arm1Node.Sx, sonst würden alle Kindknoten mitverzerrt!
        _arm1Node.RenderCustomGeometry = gl =>
        {
            gl.Color(0.2f, 0.6f, 0.9f);
            DrawSphere(gl, 0.18f);

            gl.PushMatrix();
            gl.Translate(L1 / 2.0f, 0.0f, 0.0f);
            gl.Scale(L1, 0.14f, 0.18f);
            DrawCube(gl);
            gl.PopMatrix();
        };

        // Arm 2: Ellenbogengelenk + Segment der Länge L2
        _arm2Node.RenderCustomGeometry = gl =>
        {
            gl.Color(0.2f, 0.8f, 0.4f);
            DrawSphere(gl, 0.15f);

            gl.PushMatrix();
            gl.Translate(L2 / 2.0f, 0.0f, 0.0f);
            gl.Scale(L2, 0.12f, 0.15f);
            DrawCube(gl);
            gl.PopMatrix();
        };

        // Pinole: vertikaler Schaft
        _pinoleNode.RenderCustomGeometry = gl =>
        {
            gl.Color(0.85f, 0.85f, 0.85f);
            gl.PushMatrix();
            gl.Translate(0.0f, 0.15f, 0.0f);
            DrawCylinder(gl, 0.035f, 0.35f, 16);
            gl.PopMatrix();

            // ===================== NEU [Track A – A.1] – START =====================
            // Rote Platzhalter-Kugel (r = 0,07 m) der Vorlage entfernt -> ersetzt durch Handgelenk + Parallelgreifer
            // ===================== NEU [Track A – A.1] – ENDE ======================
        };
        // ===================== NEU [Stufe 1.1] – ENDE ======================

        // ===================== NEU [Stufe 1.3] – START =====================
        // (ersetzt den TODO-Kommentar der Vorlage)
        // Werkstück als eigener Ast direkt unter _rootNode -> bleibt fest auf dem Boden stehen,
        // unabhängig von den Gelenkbewegungen des Roboters.
        // Position (1,10 | 0,06 | -0,40) m: Mittelpunkt bei y = 0,06 m = halbe Kantenlänge
        // -> die Unterseite des 0,12-m-Würfels liegt exakt auf dem Boden y = 0.
        _workpieceNode.Tx = 1.10f;
        _workpieceNode.Ty = WorkpieceSize / 2.0f;
        _workpieceNode.Tz = -0.40f;
        _rootNode.AddChild(_workpieceNode);

        // ===================== NEU [Track A – A.3] – START =====================
        // Ablagestation B genau unter den TCP der (vorbelegten) Teach-Pose B legen -> Pose B trifft die Station exakt
        var (bx, _, bz) = ForwardKinematics(_teachPoses["B"]);   // analytische Vorwärtskinematik der Pose B
        _stationBX = bx;
        _stationBZ = bz;

        // Stationen als eigene Knoten unter _rootNode: feste Position auf dem Boden
        _stationANode.Tx = StationAX;   _stationANode.Tz = StationAZ;   // Aufnahmestation A unter dem Werkstück
        _stationBNode.Tx = _stationBX;  _stationBNode.Tz = _stationBZ;  // Ablagestation B
        _rootNode.AddChild(_stationANode);
        _rootNode.AddChild(_stationBNode);

        // Stationsplatten: Oberseite bündig mit dem Boden (y = 0), damit das Werkstück auf beiden bei y = 0,06 m liegt
        _stationANode.RenderCustomGeometry = gl => DrawStationPlate(gl, 0.45f, 0.30f, 0.15f);   // dunkles Orange = Aufnahme
        _stationBNode.RenderCustomGeometry = gl => DrawStationPlate(gl, 0.15f, 0.30f, 0.50f);   // dunkles Blau   = Ablage
        // ===================== NEU [Track A – A.3] – ENDE ======================

        _workpieceNode.RenderCustomGeometry = gl =>
        {
            // ===================== NEU [Track A – A.3] – START =====================
            // (ersetzt die reine Distanz-Färbung aus 1.3 – die bleibt im Zustand "Ready" erhalten)
            // Farbe nach Pick-and-Place-Zustand:
            if (_workpieceState == WorkpieceState.Gripped)
                gl.Color(0.2f, 0.9f, 0.3f);       // Grün  = gegriffen / Transport aktiv
            else if (_workpieceState == WorkpieceState.PlacedAtB)
                gl.Color(0.2f, 0.5f, 1.0f);       // Blau  = auf Station B abgelegt
            else if (_workpieceInReach)
                gl.Color(0.2f, 0.9f, 0.3f);       // Grün  = bereit UND TCP in Greifdistanz (Anforderung 1.3)
            else
                gl.Color(1.0f, 0.55f, 0.1f);      // Orange = bereit, außer Reichweite
            // ===================== NEU [Track A – A.3] – ENDE ======================

            // DrawCube() zeichnet einen Einheitswürfel (Kantenlänge 1,0 m) -> lokal auf 0,12 m skalieren.
            // Skalierung bewusst innerhalb Push/Pop statt über _workpieceNode.Sx/Sy/Sz,
            // damit später beim Greifen (Reparenting) keine Kindknoten mitverzerrt werden.
            gl.PushMatrix();
            gl.Scale(WorkpieceSize, WorkpieceSize, WorkpieceSize);
            DrawCube(gl);
            gl.PopMatrix();
        };
        // ===================== NEU [Stufe 1.3] – ENDE ======================

        // ===================== NEU [Track A – A.1] – START =====================
        // Handgelenk (Achse 4): Ursprung = TCP (y = 0 im Pinolensystem), dreht um Y mit theta4.
        // Zeichnet Flansch (Verbindung zum Pinolenschaft) + horizontale Traverse (Querbalken entlang lokaler Z-Achse).
        _wristNode.RenderCustomGeometry = gl =>
        {
            // Flansch: kurzer Zylinder von der Traverse hinauf bis zum Pinolenschaft (y = 0,15 m)
            gl.Color(0.55f, 0.55f, 0.6f);   // Farbe: helles Stahlgrau
            gl.PushMatrix();   // aktuelle Matrix sichern (lokaler Versatz soll nicht auf Kinder wirken)
            gl.Translate(0.0f, TraverseY, 0.0f);   // Startpunkt: Höhe der Traverse (y = 0,06 m über dem TCP)
            DrawCylinder(gl, 0.03f, 0.15f - TraverseY, 16);   // Zylinder r = 3 cm, nach oben bis zum Pinolenschaft
            gl.PopMatrix();   // Matrix wiederherstellen

            // Traverse: Querbalken über den Backen, lang genug für die maximale Öffnung (0,16 m) + 2 Backen
            gl.Color(0.3f, 0.3f, 0.35f);   // Farbe: dunkles Anthrazit
            gl.PushMatrix();   // Matrix sichern, damit die Skalierung nur für den Balken gilt
            gl.Translate(0.0f, TraverseY, 0.0f);   // Balken 6 cm über den TCP schieben
            gl.Scale(0.06f, 0.03f, 0.16f + 2.0f * FingerThickness + 0.02f);   // Einheitswürfel -> Balken 6 cm x 3 cm x 22 cm
            DrawCube(gl);   // Balken zeichnen
            gl.PopMatrix();   // Skalierung wieder aufheben
        };

        // Greiferbacken: Knotenursprung liegt auf der Backen-INNENfläche (Tz = ±g_width/2, siehe UpdateJointTransforms).
        // Der Backenkörper wird lokal um eine halbe Dicke nach außen versetzt gezeichnet,
        // damit g_width exakt der lichten Weite zwischen den Backen entspricht.
        _leftFingerNode.RenderCustomGeometry = gl => DrawFinger(gl, outwardZ: -1.0f);   // linke Backe steht nach -Z ab
        _rightFingerNode.RenderCustomGeometry = gl => DrawFinger(gl, outwardZ: +1.0f);   // rechte Backe steht nach +Z ab

        // ===================== NEU [Track A – A.4] – START =====================
        // Statusleuchte: sitzt auf der Traverse seitlich neben dem Flansch (lokale Position im Handgelenk-System)
        _statusLampNode.Tx = 0.055f;            // 5,5 cm vor der Handgelenkachse (neben dem Flansch, r = 3 cm)
        _statusLampNode.Ty = TraverseY + 0.02f; // knapp über der Traverse
        _statusLampNode.RenderCustomGeometry = gl =>
        {
            // Leuchte soll "selbst leuchten" -> ohne Beleuchtungsmodell zeichnen (volle Farbe unabhängig vom Licht)
            gl.Disable(OpenGL.GL_LIGHTING);
            var (r, g, b) = GetStatusColor();   // Farbe nach Werkstückzustand
            gl.Color(r, g, b);
            DrawSphere(gl, 0.022f);             // kleine Kugel r = 2,2 cm
            gl.Enable(OpenGL.GL_LIGHTING);      // Beleuchtung für alle weiteren Körper wieder an
        };
        // ===================== NEU [Track A – A.4] – ENDE ======================
        // ===================== NEU [Track A – A.1] – ENDE ======================

        // [Track A – A.1] TODO der Vorlage erledigt: _wristNode + Greiferbacken siehe oben.

        // TODO [Stufe 2 - Track B]:
        // Modellieren Sie die Portal-Kette (_bridgeXNode -> _trolleyZNode -> _ropeYNode -> 3 Klauenfinger).
        // Tipp für B.2: Nutzen Sie am Window das PreviewKeyDown-Event (mit e.Handled = true), damit
        // die WPF-Slider und Buttons in der Sidebar die Pfeiltasten und die Leertaste nicht abfangen!

        UpdateJointTransforms();
    }

    private void UpdateJointTransforms()
    {
        // Basis: Steht auf dem Boden (0, 0, 0)
        _baseNode.Tx = 0.0f;
        _baseNode.Ty = 0.0f;
        _baseNode.Tz = 0.0f;

        // Arm 1: Sitzt oben auf der Basis, rotiert um Y (Schulter theta1)
        _arm1Node.Tx = 0.0f;
        _arm1Node.Ty = HBase;
        _arm1Node.Tz = 0.0f;
        _arm1Node.Ry = _theta1Deg;

        // Arm 2: Sitzt am Ende von Arm 1 (Abstand L1 in X-Richtung), rotiert um Y (Ellenbogen theta2)
        _arm2Node.Tx = L1;
        _arm2Node.Ty = 0.0f;
        _arm2Node.Tz = 0.0f;
        _arm2Node.Ry = _theta2Deg;

        // Pinole: Sitzt am Ende von Arm 2 (Abstand L2 in X-Richtung), verfährt vertikal nach unten (-d3)
        _pinoleNode.Tx = L2;
        _pinoleNode.Ty = -_d3;
        _pinoleNode.Tz = 0.0f;

        // ===================== NEU [Track A – A.1] – START =====================
        // Handgelenk: sitzt im TCP (Ursprung der Pinole, y = 0), rotiert um die vertikale Pinolenachse (Achse 4)
        // -> Orientierung des Greifers in Weltkoordinaten = theta1 + theta2 + theta4
        _wristNode.Tx = 0.0f;   // kein Versatz: Handgelenk liegt genau im TCP
        _wristNode.Ty = 0.0f;   //   (TCP = Ursprung der Pinole)
        _wristNode.Tz = 0.0f;
        _wristNode.Ry = _theta4Deg;   // Achse 4: Drehung um Y um theta4 (aus Slider)

        // Parallelgreifer: beide Backen symmetrisch um ±g_width/2 entlang der lokalen Querachse (Z) des Handgelenks
        // ===================== NEU [Track A – A.3] – START =====================
        // Hält der Greifer das Werkstück, können die Backen physikalisch nicht enger als der Würfel (0,12 m) schließen
        float effectiveGrip = _workpieceState == WorkpieceState.Gripped
            ? MathF.Max(_gripWidth, WorkpieceSize)   // Backen liegen am Würfel an
            : _gripWidth;                            // sonst: Slider-Wert
        _leftFingerNode.Tz = -effectiveGrip / 2.0f;    // linke Innenfläche bei -g/2
        _rightFingerNode.Tz = +effectiveGrip / 2.0f;   // rechte Innenfläche bei +g/2 -> Abstand = g_width
        // ===================== NEU [Track A – A.3] – ENDE ======================
        // ===================== NEU [Track A – A.1] – ENDE ======================
    }

    private void OpenGlView_OpenGLInitialized(object sender, OpenGLRoutedEventArgs args)
    {
        OpenGL gl = args.OpenGL;

        // Tiefenprüfung & automatische Normalen-Renormierung (wichtig nach gl.Scale!) aktivieren
        gl.Enable(OpenGL.GL_DEPTH_TEST);
        gl.Enable(OpenGL.GL_NORMALIZE);

        // Phong-Beleuchtungsmodell: Globales Raumlicht einmalig für die gesamte Szene setzen
        gl.Enable(OpenGL.GL_LIGHTING);
        float[] globalAmbient = [0.25f, 0.25f, 0.25f, 1.0f];
        gl.LightModel(OpenGL.GL_LIGHT_MODEL_AMBIENT, globalAmbient);

        // Hauptlichtquelle GL_LIGHT0: Position (Punktlicht w=1), Diffus- und Glanzanteil
        gl.Enable(OpenGL.GL_LIGHT0);
        float[] lightPos = [10.0f, 20.0f, 15.0f, 1.0f];
        float[] lightDiffuse = [0.85f, 0.85f, 0.85f, 1.0f];
        float[] lightSpecular = [1.0f, 1.0f, 1.0f, 1.0f];

        gl.Light(OpenGL.GL_LIGHT0, OpenGL.GL_POSITION, lightPos);
        gl.Light(OpenGL.GL_LIGHT0, OpenGL.GL_DIFFUSE, lightDiffuse);
        gl.Light(OpenGL.GL_LIGHT0, OpenGL.GL_SPECULAR, lightSpecular);

        // ===================== NEU [Track A – A.4] – START =====================
        // Zweite Lichtquelle GL_LIGHT1 = Arbeitszellen-Spotlight (warmweiß).
        // Hier nur die Licht-EIGENSCHAFTEN setzen; Position und Richtung werden in jedem Frame
        // in OpenGlView_OpenGLDraw NACH _camera.Apply(gl) gesetzt (sonst würde der Spot mit der Kamera mitwandern).
        float[] spotAmbient = [0.0f, 0.0f, 0.0f, 1.0f];      // kein Umgebungsanteil: nur der Lichtkegel soll wirken
        float[] spotDiffuse = [1.0f, 0.92f, 0.75f, 1.0f];    // warmweißes Streulicht (k_d-Anteil im Phong-Modell)
        float[] spotSpecular = [1.0f, 1.0f, 1.0f, 1.0f];     // weiße Glanzpunkte (k_s-Anteil)
        gl.Light(OpenGL.GL_LIGHT1, OpenGL.GL_AMBIENT, spotAmbient);
        gl.Light(OpenGL.GL_LIGHT1, OpenGL.GL_DIFFUSE, spotDiffuse);
        gl.Light(OpenGL.GL_LIGHT1, OpenGL.GL_SPECULAR, spotSpecular);
        gl.Light(OpenGL.GL_LIGHT1, OpenGL.GL_SPOT_CUTOFF, 32.0f);           // halber Öffnungswinkel des Lichtkegels [°]
        gl.Light(OpenGL.GL_LIGHT1, OpenGL.GL_SPOT_EXPONENT, 12.0f);         // Abfall zum Kegelrand (größer = härterer Kern)
        gl.Light(OpenGL.GL_LIGHT1, OpenGL.GL_CONSTANT_ATTENUATION, 1.0f);   // Abschwächung mit der Entfernung:
        gl.Light(OpenGL.GL_LIGHT1, OpenGL.GL_LINEAR_ATTENUATION, 0.05f);    //   I = 1 / (k_c + k_l · d)
        gl.Enable(OpenGL.GL_LIGHT1);                                        // Spotlight einschalten
        // ===================== NEU [Track A – A.4] – ENDE ======================

        // Color-Tracking für Ambient & Diffuse (k_a, k_d) + expliziter Materialglanz (k_s > 0, Shininess = 64)
        gl.Enable(OpenGL.GL_COLOR_MATERIAL);
        gl.ColorMaterial(OpenGL.GL_FRONT_AND_BACK, OpenGL.GL_AMBIENT_AND_DIFFUSE);
        float[] matSpecular = [0.60f, 0.60f, 0.60f, 1.0f];
        gl.Material(OpenGL.GL_FRONT_AND_BACK, OpenGL.GL_SPECULAR, matSpecular);
        gl.Material(OpenGL.GL_FRONT_AND_BACK, OpenGL.GL_SHININESS, 64.0f);

        gl.ShadeModel(OpenGL.GL_SMOOTH);
        gl.ClearColor(0.08f, 0.08f, 0.08f, 1.0f);
    }

    private void OpenGlView_Resized(object sender, OpenGLRoutedEventArgs args)
    {
        OpenGL gl = args.OpenGL;
        gl.MatrixMode(OpenGL.GL_PROJECTION);
        gl.LoadIdentity();

        double aspect = OpenGlView.ActualWidth / Math.Max(OpenGlView.ActualHeight, 1.0);
        gl.Perspective(45.0, aspect, 0.1, 100.0);

        gl.MatrixMode(OpenGL.GL_MODELVIEW);
    }

    private void OpenGlView_OpenGLDraw(object sender, OpenGLRoutedEventArgs args)
    {
        OpenGL gl = args.OpenGL;

        gl.Clear(OpenGL.GL_COLOR_BUFFER_BIT | OpenGL.GL_DEPTH_BUFFER_BIT);
        gl.LoadIdentity();

        // 1. Orbit-Kamera anwenden
        _camera.Apply(gl);

        // ===================== NEU [Track A – A.4] – START =====================
        // Spotlight-Position und -Richtung JETZT setzen, d. h. NACH _camera.Apply(gl):
        // OpenGL rechnet GL_POSITION / GL_SPOT_DIRECTION mit der aktuellen Modelview-Matrix um.
        // Da diese gerade nur die Kamera-Sichtmatrix enthält, werden die Werte als WELTkoordinaten interpretiert
        // -> das Spotlight bleibt beim Drehen der Kamera raumfest über der Zelle.
        if (_spotlightEnabled)
        {
            gl.Enable(OpenGL.GL_LIGHT1);
            gl.Light(OpenGL.GL_LIGHT1, OpenGL.GL_POSITION, new[] { SpotX, SpotY, SpotZ, 1.0f });   // w = 1 -> Punktlicht an fester Position
            gl.Light(OpenGL.GL_LIGHT1, OpenGL.GL_SPOT_DIRECTION, new[] { 0.0f, -1.0f, 0.0f });     // senkrecht nach unten
        }
        else
        {
            gl.Disable(OpenGL.GL_LIGHT1);   // per Checkbox ausgeschaltet
        }

        // Beleuchteter Hallenboden: macht den Lichtkegel des Spotlights als hellen Kreis sichtbar
        DrawLitFloor(gl, size: 4.0f, step: 0.1f);
        // ===================== NEU [Track A – A.4] – ENDE ======================

        // 2. Koordinatensystem (Achsen: X=Rot, Y=Grün, Z=Blau)
        DrawAxes(gl, length: 2.0f);

        // 3. Hallenboden-Gitter
        DrawFloorGrid(gl, size: 4.0f, step: 0.5f);

        // 4. Roboter-Kinematik rendern
        RenderRobot(gl);

        // 5. Analytischen TCP als gelbe Kontrollkugel einblenden
        DrawTcpSphere(gl);

        // ===================== NEU [Track A – A.4] – START =====================
        // 6. Lampengehäuse an der Decke anzeigen (nur bei eingeschaltetem Spotlight)
        if (_spotlightEnabled)
            DrawSpotlightHousing(gl);
        // ===================== NEU [Track A – A.4] – ENDE ======================
    }

    private void RenderRobot(OpenGL gl)
    {
        // ===================== NEU [Stufe 1.1] – START =====================
        // (ersetzt den gesamten manuellen gl.PushMatrix()/PopMatrix()-Code der Vorlage)
        // [Stufe 1 - Aufgabe 1.1]: Rekursive Traversierung des Szenengraphen
        // (Root -> Base -> Arm1 -> Arm2 -> Pinole) über den OpenGL-Matrix-Stack.
        _rootNode.Render(gl);
        // ===================== NEU [Stufe 1.1] – ENDE ======================
    }

    // ===================== NEU [Track A – A.1] – START =====================
    /// <summary>
    /// Zeichnet eine Greiferbacke im lokalen System ihres Knotens.
    /// outwardZ = -1 (linke Backe) bzw. +1 (rechte Backe): Richtung, in die der Körper von der Innenfläche absteht.
    /// Höhe zentriert um den TCP (y = 0), oben bis an die Traverse -> umschließt den 0,12-m-Würfel seitlich.
    /// </summary>
    private static void DrawFinger(OpenGL gl, float outwardZ)
    {
        gl.Color(0.8f, 0.82f, 0.85f);   // Farbe: hell-metallisch
        gl.PushMatrix();   // Matrix sichern
        gl.Translate(0.0f, 0.01f, outwardZ * FingerThickness / 2.0f);   // halbe Dicke nach außen + 1 cm hoch (reicht bis zur Traverse)
        gl.Scale(FingerDepth, FingerHeight, FingerThickness);   // Einheitswürfel -> Backe 5 cm x 14 cm x 2 cm
        DrawCube(gl);   // Backe zeichnen (mit Normalen für die Beleuchtung)
        gl.PopMatrix();   // Matrix wiederherstellen
    }
    // ===================== NEU [Track A – A.1] – ENDE ======================

    private void DrawTcpSphere(OpenGL gl)
    {
        var (xAna, yAna, zAna) = CalculateAnalyticTcp();

        gl.Disable(OpenGL.GL_LIGHTING);
        gl.Color(1.0f, 1.0f, 0.0f); // Leuchtendes Gelb

        gl.PushMatrix();
        gl.Translate(xAna, yAna, zAna);
        DrawSphere(gl, 0.04f);
        gl.PopMatrix();

        gl.Enable(OpenGL.GL_LIGHTING);
    }

    private (float X, float Y, float Z) CalculateAnalyticTcp()
    {
        // Analytische Vorwärtskinematik für 2D-Planar-Drehachsen + vertikalem Hub:
        // theta1 und theta2 in Radiant
        float t1 = _theta1Deg * MathF.PI / 180.0f;
        float t12 = (_theta1Deg + _theta2Deg) * MathF.PI / 180.0f;

        float x = L1 * MathF.Cos(t1) + L2 * MathF.Cos(t12);
        float z = -(L1 * MathF.Sin(t1) + L2 * MathF.Sin(t12));
        float y = HBase - _d3;

        return (x, y, z);
    }

    private void UpdateTcpCalculations()
    {
        var (xAna, yAna, zAna) = CalculateAnalyticTcp();

        // Matrix-Berechnung über den Szenengraph
        UpdateJointTransforms();
        var pMatrix = _pinoleNode.GetWorldPosition();

        if (TxtTcpAnalytic != null)
            TxtTcpAnalytic.Text = $"X = {xAna:F3} m | Y = {yAna:F3} m | Z = {zAna:F3} m";

        if (TxtTcpMatrix != null)
            TxtTcpMatrix.Text = $"X = {pMatrix.X:F3} m | Y = {pMatrix.Y:F3} m | Z = {pMatrix.Z:F3} m";

        float diff = MathF.Sqrt(
            MathF.Pow(xAna - pMatrix.X, 2) +
            MathF.Pow(yAna - pMatrix.Y, 2) +
            MathF.Pow(zAna - pMatrix.Z, 2)) * 1000.0f; // mm

        if (TxtTcpDiff != null)
            TxtTcpDiff.Text = $"Deckungsfehler Delta = {diff:F3} mm";

        // ===================== NEU [Stufe 1.3] – START =====================
        // Euklidischer 3D-Abstand zwischen TCP und Werkstück-Mittelpunkt:
        //   d = || p_TCP - p_Workpiece || = sqrt(dx² + dy² + dz²)
        // Beide Positionen kommen aus dem Szenengraphen (GetWorldPosition), nicht aus Handrechnung.
        var pWorkpiece = _workpieceNode.GetWorldPosition();
        float distance = System.Numerics.Vector3.Distance(pMatrix, pWorkpiece);

        // Greifdistanz prüfen -> steuert die Werkstückfarbe beim nächsten Render-Durchlauf
        _workpieceInReach = distance < GripDistance;

        if (TxtStatus != null)
        {
            TxtStatus.Text = _workpieceInReach
                ? $"TCP-Werkstück-Abstand d = {distance:F3} m  ->  IN GREIFDISTANZ (d < {GripDistance:F2} m)"
                : $"TCP-Werkstück-Abstand d = {distance:F3} m";
        }
        // ===================== NEU [Stufe 1.3] – ENDE ======================

        // ===================== NEU [Track A – A.3] – START =====================
        // Pick-and-Place-Logik: wird bei JEDER Gelenkänderung geprüft (Slider von Hand ODER Teach-In-Fahrt)
        if (_workpieceState != WorkpieceState.Gripped
            && _gripWidth <= GripCloseWidth          // Greifer geschlossen ...
            && distance < GripDistance)              // ... und TCP nah genug am Werkstück
        {
            GrabWorkpiece();                         // -> Werkstück greifen
        }
        else if (_workpieceState == WorkpieceState.Gripped
                 && _gripWidth > GripReleaseWidth)   // Greifer wird wieder geöffnet
        {
            ReleaseWorkpiece(pMatrix);               // -> Werkstück absetzen (auf B oder auf den Boden)
        }

        UpdateGripStateLabel();                      // Zustandsanzeige in der Sidebar aktualisieren
        // ===================== NEU [Track A – A.3] – ENDE ======================
    }

    // Geometrie-Primitive & Normalen
    private static void DrawAxes(OpenGL gl, float length)
    {
        gl.Disable(OpenGL.GL_LIGHTING);
        gl.LineWidth(2.5f);
        gl.Begin(OpenGL.GL_LINES);

        // X = Rot
        gl.Color(1.0f, 0.1f, 0.1f);
        gl.Vertex(0.0f, 0.0f, 0.0f);
        gl.Vertex(length, 0.0f, 0.0f);

        // Y = Grün
        gl.Color(0.1f, 1.0f, 0.1f);
        gl.Vertex(0.0f, 0.0f, 0.0f);
        gl.Vertex(0.0f, length, 0.0f);

        // Z = Blau
        gl.Color(0.1f, 0.4f, 1.0f);
        gl.Vertex(0.0f, 0.0f, 0.0f);
        gl.Vertex(0.0f, 0.0f, length);

        gl.End();
        gl.Enable(OpenGL.GL_LIGHTING);
    }

    private static void DrawFloorGrid(OpenGL gl, float size, float step)
    {
        gl.Disable(OpenGL.GL_LIGHTING);
        gl.LineWidth(1.0f);
        gl.Color(0.2f, 0.2f, 0.2f);
        gl.Begin(OpenGL.GL_LINES);

        for (float v = -size; v <= size; v += step)
        {
            gl.Vertex(-size, 0.0f, v);
            gl.Vertex(size, 0.0f, v);

            gl.Vertex(v, 0.0f, -size);
            gl.Vertex(v, 0.0f, size);
        }

        gl.End();
        gl.Enable(OpenGL.GL_LIGHTING);
    }

    private static void DrawCube(OpenGL gl)
    {
        float s = 0.5f;
        gl.Begin(OpenGL.GL_QUADS);

        // Vorne
        gl.Normal(0.0f, 0.0f, 1.0f);
        gl.Vertex(-s, -s, s); gl.Vertex(s, -s, s); gl.Vertex(s, s, s); gl.Vertex(-s, s, s);

        // Hinten
        gl.Normal(0.0f, 0.0f, -1.0f);
        gl.Vertex(-s, -s, -s); gl.Vertex(-s, s, -s); gl.Vertex(s, s, -s); gl.Vertex(s, -s, -s);

        // Oben
        gl.Normal(0.0f, 1.0f, 0.0f);
        gl.Vertex(-s, s, -s); gl.Vertex(-s, s, s); gl.Vertex(s, s, s); gl.Vertex(s, s, -s);

        // Unten
        gl.Normal(0.0f, -1.0f, 0.0f);
        gl.Vertex(-s, -s, -s); gl.Vertex(s, -s, -s); gl.Vertex(s, -s, s); gl.Vertex(-s, -s, s);

        // Rechts
        gl.Normal(1.0f, 0.0f, 0.0f);
        gl.Vertex(s, -s, -s); gl.Vertex(s, s, -s); gl.Vertex(s, s, s); gl.Vertex(s, -s, s);

        // Links
        gl.Normal(-1.0f, 0.0f, 0.0f);
        gl.Vertex(-s, -s, -s); gl.Vertex(-s, -s, s); gl.Vertex(-s, s, s); gl.Vertex(-s, s, -s);

        gl.End();
    }

    private static void DrawSphere(OpenGL gl, float radius, int slices = 16, int stacks = 16)
    {
        for (int i = 0; i < stacks; i++)
        {
            float phi1 = MathF.PI * (-0.5f + (float)i / stacks);
            float phi2 = MathF.PI * (-0.5f + (float)(i + 1) / stacks);

            gl.Begin(OpenGL.GL_QUAD_STRIP);
            for (int j = 0; j <= slices; j++)
            {
                float theta = 2.0f * MathF.PI * (float)j / slices;

                float x1 = MathF.Cos(phi1) * MathF.Cos(theta);
                float y1 = MathF.Sin(phi1);
                float z1 = MathF.Cos(phi1) * MathF.Sin(theta);

                float x2 = MathF.Cos(phi2) * MathF.Cos(theta);
                float y2 = MathF.Sin(phi2);
                float z2 = MathF.Cos(phi2) * MathF.Sin(theta);

                gl.Normal(x1, y1, z1);
                gl.Vertex(radius * x1, radius * y1, radius * z1);

                gl.Normal(x2, y2, z2);
                gl.Vertex(radius * x2, radius * y2, radius * z2);
            }
            gl.End();
        }
    }

    private static void DrawCylinder(OpenGL gl, float radius, float height, int slices = 16)
    {
        gl.Begin(OpenGL.GL_QUAD_STRIP);
        for (int i = 0; i <= slices; i++)
        {
            float theta = 2.0f * MathF.PI * i / slices;
            float nx = MathF.Cos(theta);
            float nz = MathF.Sin(theta);

            gl.Normal(nx, 0.0f, nz);
            gl.Vertex(radius * nx, 0.0f, radius * nz);
            gl.Vertex(radius * nx, height, radius * nz);
        }
        gl.End();

        // ===================== NEU [Normalen-Audit] – START =====================
        // Die Vorlage zeichnete nur den Zylindermantel -> Basis, Pinolenschaft und Flansch waren oben/unten offen
        // (man sah von oben in den Körper hinein). Jetzt werden beide Deckelflächen mit eigener Normale ergänzt.

        // Deckel oben (y = height): Kreisfläche als Dreiecksfächer, Normale zeigt nach oben (+Y)
        gl.Begin(OpenGL.GL_TRIANGLE_FAN);
        gl.Normal(0.0f, 1.0f, 0.0f);                 // eine Normale für die ganze ebene Fläche
        gl.Vertex(0.0f, height, 0.0f);               // Mittelpunkt des Fächers
        for (int i = slices; i >= 0; i--)            // Randpunkte rückwärts -> gegen den Uhrzeigersinn von oben gesehen
        {
            float theta = 2.0f * MathF.PI * i / slices;
            gl.Vertex(radius * MathF.Cos(theta), height, radius * MathF.Sin(theta));
        }
        gl.End();

        // Deckel unten (y = 0): Normale zeigt nach unten (-Y)
        gl.Begin(OpenGL.GL_TRIANGLE_FAN);
        gl.Normal(0.0f, -1.0f, 0.0f);
        gl.Vertex(0.0f, 0.0f, 0.0f);                 // Mittelpunkt
        for (int i = 0; i <= slices; i++)            // Randpunkte vorwärts -> gegen den Uhrzeigersinn von unten gesehen
        {
            float theta = 2.0f * MathF.PI * i / slices;
            gl.Vertex(radius * MathF.Cos(theta), 0.0f, radius * MathF.Sin(theta));
        }
        gl.End();
        // ===================== NEU [Normalen-Audit] – ENDE ======================
    }

    // Kamera-Maus-Events
    private void OpenGlView_MouseDown(object sender, MouseButtonEventArgs e)
    {
        // ===================== NEU [Stufe 1.2] – START =====================
        // (ersetzt den TODO-Kommentar der Vorlage)
        // Linke Maustaste = Orbit-Drehung, rechte Maustaste = Panning -> beide starten das Ziehen
        if (e.LeftButton == MouseButtonState.Pressed || e.RightButton == MouseButtonState.Pressed)
        // ===================== NEU [Stufe 1.2] – ENDE ======================
        {
            _isDragging = true;
            _lastMousePos = e.GetPosition(OpenGlView);
            OpenGlView.CaptureMouse();
        }
    }

    private void OpenGlView_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_isDragging) return;

        Point currentPos = e.GetPosition(OpenGlView);
        double dx = currentPos.X - _lastMousePos.X;
        double dy = currentPos.Y - _lastMousePos.Y;

        // ===================== NEU [Stufe 1.2] – START =====================
        // (ersetzt den TODO-Kommentar und den bisher unbedingten _camera.Rotate(...)-Aufruf der Vorlage)
        if (e.LeftButton == MouseButtonState.Pressed)
        {
            // Linke Maustaste: Orbit-Drehung (Maus-Empfindlichkeit 0.4 Grad/Pixel)
            _camera.Rotate(-dx * 0.4, dy * 0.4);
        }
        else if (e.RightButton == MouseButtonState.Pressed)
        {
            // Rechte Maustaste: Zielpunkt-Panning (Empfindlichkeit 0.01 m/Pixel)
            // dx -> seitlich quer zur Blickrichtung, dy -> vertikal entlang Y
            _camera.Pan(dx * 0.01, dy * 0.01);
        }
        // ===================== NEU [Stufe 1.2] – ENDE ======================
        _lastMousePos = currentPos;
    }

    private void OpenGlView_MouseUp(object sender, MouseButtonEventArgs e)
    {
        // ===================== NEU [Stufe 1.2] – START =====================
        // Ziehen erst beenden, wenn BEIDE Maustasten losgelassen sind
        // (sonst würde z. B. Loslassen der rechten Taste ein laufendes Orbit-Ziehen abbrechen)
        if (e.LeftButton == MouseButtonState.Pressed || e.RightButton == MouseButtonState.Pressed) return;
        // ===================== NEU [Stufe 1.2] – ENDE ======================

        if (_isDragging)
        {
            _isDragging = false;
            OpenGlView.ReleaseMouseCapture();
        }
    }

    private void OpenGlView_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        // Zoom über Mausrad
        double deltaZoom = e.Delta > 0 ? -0.5 : 0.5;
        _camera.Zoom(deltaZoom);
    }

    private void SliderJoint_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        // ===================== NEU [Track A – A.2] – START =====================
        if (_suppressSliderEvents) return;   // Animation setzt gerade mehrere Slider -> erst danach EIN Update
        // ===================== NEU [Track A – A.2] – ENDE ======================
        if (!IsLoaded || SliderTheta1 == null || SliderTheta2 == null || SliderD3 == null || TxtD3 == null) return;
        // ===================== NEU [Track A – A.1] – START =====================
        if (SliderTheta4 == null || SliderGrip == null || TxtTheta4 == null || TxtGrip == null) return;   // Abbruch, solange die neuen Slider noch nicht erzeugt sind (Fensteraufbau)
        // ===================== NEU [Track A – A.1] – ENDE ======================

        _theta1Deg = (float)SliderTheta1.Value;
        _theta2Deg = (float)SliderTheta2.Value;
        _d3 = (float)SliderD3.Value;

        TxtTheta1.Text = $"{_theta1Deg:F0}°";
        TxtTheta2.Text = $"{_theta2Deg:F0}°";
        TxtD3.Text = $"{_d3:F2} m";

        // ===================== NEU [Track A – A.1] – START =====================
        _theta4Deg = (float)SliderTheta4.Value;   // Handgelenkwinkel aus Slider übernehmen
        _gripWidth = (float)SliderGrip.Value;   // Greiferöffnung aus Slider übernehmen
        TxtTheta4.Text = $"{_theta4Deg:F0}°";   // Anzeige neben dem Slider aktualisieren
        TxtGrip.Text = $"{_gripWidth:F3} m";   // Anzeige neben dem Slider aktualisieren
        // ===================== NEU [Track A – A.1] – ENDE ======================

        UpdateTcpCalculations();
    }

    private void BtnResetView_Click(object sender, RoutedEventArgs e)
    {
        _camera.AzimuthDeg = 45.0;
        _camera.ElevationDeg = 30.0;
        _camera.Distance = 8.0;
        _camera.LookAtX = 0.0;
        _camera.LookAtY = 0.5;
        _camera.LookAtZ = 0.0;
    }

    private void BtnResetJoints_Click(object sender, RoutedEventArgs e)
    {
        // ===================== NEU [Track A – A.2] – START =====================
        StopMotion("Fahrt abgebrochen (Gelenke genullt).");   // sonst würde die Animation die Slider sofort wieder verstellen
        // ===================== NEU [Track A – A.2] – ENDE ======================
        SliderTheta1.Value = 0.0;
        SliderTheta2.Value = 0.0;
        SliderD3.Value = 0.0;
        // ===================== NEU [Track A – A.1] – START =====================
        SliderTheta4.Value = 0.0;   // Handgelenk in Grundstellung (löst ValueChanged aus)
        SliderGrip.Value = 0.14;   // Greifer geöffnet
        // ===================== NEU [Track A – A.1] – ENDE ======================
    }

    // ===================== NEU [Track A – A.2] – START =====================
    // ---------------------------------------------------------------------
    // Teach-In: Posen speichern & anfahren
    // ---------------------------------------------------------------------

    /// <summary>Liest die aktuelle Gelenkstellung als Pose aus.</summary>
    private JointPose GetCurrentPose() =>
        new(_theta1Deg, _theta2Deg, _d3, _theta4Deg, _gripWidth);

    /// <summary>
    /// "Teachen"-Button: speichert die aktuelle Gelenkstellung unter dem Namen aus dem Button-Tag.
    /// </summary>
    private void BtnTeachPose_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string name }) return;   // Tag des Buttons = Posenname ("Home", "A", "B")
        _teachPoses[name] = GetCurrentPose();                              // aktuelle Gelenkwerte unter diesem Namen ablegen
        UpdatePoseLabels();                                                // Anzeige der gespeicherten Werte erneuern
        TxtTeachStatus.Text = $"Pose \"{name}\" geteacht.";                 // Rückmeldung für den Bediener
    }

    /// <summary>
    /// "Anfahren"-Button: fährt die gespeicherte Pose flüssig an (statt zu springen).
    /// </summary>
    private void BtnMovePose_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string name }) return;   // Posenname aus dem Button-Tag
        if (!_teachPoses.TryGetValue(name, out var target)) return;        // unbekannte Pose -> nichts tun
        StopMotion(null);                                                  // evtl. laufende Fahrt verwerfen
        EnqueueMove(name, target);                                         // neue Zielpose einreihen und Fahrt starten
    }

    /// <summary>"Stopp"-Button: hält die Bewegung sofort an der aktuellen Stelle an.</summary>
    private void BtnStopMotion_Click(object sender, RoutedEventArgs e) =>
        StopMotion("Fahrt gestoppt.");

    /// <summary>
    /// Reiht eine Zielpose in die Warteschlange ein und startet den Timer, falls er noch nicht läuft.
    /// </summary>
    private void EnqueueMove(string name, JointPose target)
    {
        _motionQueue.Enqueue((name, target));   // Ziel hinten anhängen
        if (!_motionTimer.IsEnabled)
        {
            SetManualControlsEnabled(false);    // Slider sperren, damit Bediener und Animation sich nicht in die Quere kommen
            _motionTimer.Start();               // ab jetzt ruft WPF ca. 60-mal pro Sekunde MotionTimer_Tick auf
        }
    }

    /// <summary>
    /// Bricht die Bahnsteuerung ab: Warteschlange leeren, Timer stoppen, Slider wieder freigeben.
    /// </summary>
    private void StopMotion(string? message)
    {
        _motionTimer.Stop();               // keine weiteren Takte
        _motionClock.Reset();              // Zeitmessung zurücksetzen
        _motionQueue.Clear();              // noch ausstehende Ziele verwerfen
        _segmentActive = false;            // kein Segment mehr aktiv
        SetManualControlsEnabled(true);    // Slider wieder bedienbar
        if (message != null && TxtTeachStatus != null)
            TxtTeachStatus.Text = message; // Rückmeldung anzeigen
    }

    /// <summary>
    /// Ein Takt der Bahnsteuerung (ca. 60 Hz).
    /// Interpoliert alle 5 Gelenke gleichzeitig vom Segment-Start zur Zielpose (synchrone PTP-Bewegung:
    /// alle Achsen starten und kommen gleichzeitig an).
    /// </summary>
    private void MotionTimer_Tick(object? sender, EventArgs e)
    {
        // 1) Kein aktives Segment -> nächstes Ziel aus der Warteschlange holen (oder fertig)
        if (!_segmentActive)
        {
            if (_motionQueue.Count == 0)                       // nichts mehr zu tun
            {
                StopMotion($"Pose \"{_segmentName}\" erreicht.");
                return;
            }

            (_segmentName, _segmentTarget) = _motionQueue.Dequeue();   // nächstes Ziel
            _segmentStart = GetCurrentPose();                          // Start = da, wo der Roboter jetzt steht
            _segmentDuration = ComputeSegmentDuration(_segmentStart, _segmentTarget);   // Fahrdauer aus Weg & Max.-Geschwindigkeit
            _motionClock.Restart();                                    // Zeitmessung für dieses Segment starten
            _segmentActive = true;
            TxtTeachStatus.Text = $"Fahre zu Pose \"{_segmentName}\" ({_segmentDuration:F1} s) ...";
        }

        // 2) Normierte Zeit t in [0, 1]: 0 = Start, 1 = Ziel erreicht
        //    (echte vergangene Zeit statt Tick-Zählen -> Bewegung bleibt gleich schnell, auch wenn ein Tick verspätet kommt)
        double t = Math.Min(1.0, _motionClock.Elapsed.TotalSeconds / _segmentDuration);

        // 3) Kubisches Geschwindigkeitsprofil (Smoothstep): s(t) = 3t² - 2t³
        //    -> sanftes Anfahren und Abbremsen (Geschwindigkeit am Start und Ende = 0), keine Rucke
        double s = t * t * (3.0 - 2.0 * t);

        // 4) Zwischenpose berechnen und auf die Slider übertragen (aktualisiert Szenengraph, TCP und Anzeige)
        ApplyPose(JointPose.Lerp(_segmentStart, _segmentTarget, (float)s));

        // 5) Segment fertig? -> beim nächsten Takt wird das nächste Ziel geholt
        if (t >= 1.0)
            _segmentActive = false;
    }

    /// <summary>
    /// Fahrdauer eines Segments: Jedes Gelenk bräuchte Weg / Max.-Geschwindigkeit;
    /// das langsamste Gelenk bestimmt die Dauer, alle anderen fahren entsprechend langsamer mit.
    /// </summary>
    private static double ComputeSegmentDuration(JointPose a, JointPose b)
    {
        double tTheta1 = Math.Abs(b.Theta1Deg - a.Theta1Deg) / MaxRotSpeedDegPerSec;   // Zeitbedarf Schulter
        double tTheta2 = Math.Abs(b.Theta2Deg - a.Theta2Deg) / MaxRotSpeedDegPerSec;   // Zeitbedarf Ellenbogen
        double tD3     = Math.Abs(b.D3 - a.D3) / MaxLinSpeedMPerSec;                   // Zeitbedarf Hub
        double tTheta4 = Math.Abs(b.Theta4Deg - a.Theta4Deg) / MaxRotSpeedDegPerSec;   // Zeitbedarf Handgelenk
        double tGrip   = Math.Abs(b.GripWidth - a.GripWidth) / MaxGripSpeedMPerSec;    // Zeitbedarf Greifer

        // Maximum aller Zeiten, mindestens MinSegmentDuration.
        // Faktor 1.5: beim Smoothstep-Profil ist die Spitzengeschwindigkeit 1,5-mal so hoch wie die mittlere
        // -> so wird die Max.-Geschwindigkeit auch in der Mitte der Bahn eingehalten.
        double tMax = new[] { tTheta1, tTheta2, tD3, tTheta4, tGrip }.Max() * 1.5;
        return Math.Max(tMax, MinSegmentDuration);
    }

    /// <summary>
    /// Setzt alle 5 Slider auf die Werte einer Pose und löst danach genau EIN Update aus.
    /// Die Slider bleiben so immer synchron zur dargestellten Roboterstellung.
    /// </summary>
    private void ApplyPose(JointPose pose)
    {
        _suppressSliderEvents = true;            // Einzel-Events der Slider kurz ignorieren
        SliderTheta1.Value = pose.Theta1Deg;
        SliderTheta2.Value = pose.Theta2Deg;
        SliderD3.Value = pose.D3;
        SliderTheta4.Value = pose.Theta4Deg;
        SliderGrip.Value = pose.GripWidth;
        _suppressSliderEvents = false;           // Events wieder zulassen

        // Einmalig alle Werte übernehmen + Szenengraph/TCP aktualisieren (gleiche Logik wie beim manuellen Verschieben)
        SliderJoint_ValueChanged(this, new RoutedPropertyChangedEventArgs<double>(0.0, 0.0));
    }

    /// <summary>Sperrt bzw. entsperrt die manuelle Bedienung (Gelenk-Slider) während einer Fahrt.</summary>
    private void SetManualControlsEnabled(bool enabled)
    {
        if (PanelJointSliders != null)
            PanelJointSliders.IsEnabled = enabled;
    }

    /// <summary>Zeigt die gespeicherten Posen in der Sidebar an.</summary>
    private void UpdatePoseLabels()
    {
        TxtPoseHome.Text = FormatPose(_teachPoses["Home"]);
        TxtPoseA.Text = FormatPose(_teachPoses["A"]);
        TxtPoseB.Text = FormatPose(_teachPoses["B"]);
    }

    /// <summary>Kurztext einer Pose, z. B. "62° | -100° | 0.44 m | 38° | 0.140 m".</summary>
    private static string FormatPose(JointPose p) =>
        $"{p.Theta1Deg:F0}° | {p.Theta2Deg:F0}° | {p.D3:F2} m | {p.Theta4Deg:F0}° | {p.GripWidth:F3} m";
    // ===================== NEU [Track A – A.2] – ENDE ======================

    // ===================== NEU [Track A – A.3] – START =====================
    // ---------------------------------------------------------------------
    // Pick-and-Place: Greifen, Ablegen, Zyklus
    // ---------------------------------------------------------------------

    /// <summary>
    /// Greifen per Reparenting: Das Werkstück wird im Szenengraphen vom Boden (_rootNode) unter das
    /// Handgelenk (_wristNode) umgehängt. Ab jetzt folgt es automatisch allen 4 Achsen.
    /// </summary>
    private void GrabWorkpiece()
    {
        _wristNode.AddChild(_workpieceNode);   // AddChild löst den Knoten automatisch vom alten Elternknoten (_rootNode)

        // WICHTIG: lokale Koordinaten zurücksetzen! Tx/Ty/Tz sind jetzt relativ zum Handgelenk (= TCP).
        // Ohne Reset bliebe (1,10 | 0,06 | -0,40) als Versatz zum Greifer erhalten und der Würfel säße weit daneben.
        _workpieceNode.Tx = 0.0f;   // Würfelmitte genau im TCP ...
        _workpieceNode.Ty = 0.0f;   // ... also zwischen den Greiferbacken
        _workpieceNode.Tz = 0.0f;
        _workpieceNode.Ry = 0.0f;   // Würfel übernimmt die Orientierung des Greifers

        _workpieceState = WorkpieceState.Gripped;
        UpdateJointTransforms();    // Backen sofort an den Würfel anlegen (effectiveGrip)
    }

    /// <summary>
    /// Ablegen: Werkstück wieder unter _rootNode hängen. Liegt der TCP über Station B, wird es exakt
    /// auf B gesetzt, sonst fällt es an der aktuellen Stelle auf den Boden.
    /// </summary>
    private void ReleaseWorkpiece(System.Numerics.Vector3 tcpWorld)
    {
        // Weltorientierung des Greifers um Y = theta1 + theta2 + theta4 -> Würfel behält beim Ablegen seine Drehung
        float gripperYawDeg = _theta1Deg + _theta2Deg + _theta4Deg;

        // Horizontaler Abstand (X/Z-Ebene) zwischen TCP und Mitte von Station B
        float dxB = tcpWorld.X - _stationBX;
        float dzB = tcpWorld.Z - _stationBZ;
        bool overStationB = MathF.Sqrt(dxB * dxB + dzB * dzB) < PlaceRadius;

        _rootNode.AddChild(_workpieceNode);   // zurück in den Weltknoten (löst es vom Handgelenk)

        // WICHTIG: lokale Koordinaten sind jetzt wieder WELTkoordinaten -> auf Ablageort setzen
        if (overStationB)
        {
            _workpieceNode.Tx = _stationBX;   // exakt auf die Mitte von Station B
            _workpieceNode.Tz = _stationBZ;
            _workpieceState = WorkpieceState.PlacedAtB;
        }
        else
        {
            _workpieceNode.Tx = tcpWorld.X;   // außerhalb von B: dort absetzen, wo der Greifer gerade ist
            _workpieceNode.Tz = tcpWorld.Z;
            _workpieceState = WorkpieceState.Ready;   // kann erneut gegriffen werden
        }
        _workpieceNode.Ty = WorkpieceSize / 2.0f;     // Unterseite auf dem Boden (y = 0)
        _workpieceNode.Ry = gripperYawDeg;            // Orientierung beibehalten

        UpdateJointTransforms();   // Backen dürfen jetzt wieder frei öffnen
    }

    /// <summary>
    /// "Pick &amp; Place"-Button: reiht den kompletten Zyklus als Folge von Zielposen in die Bahnsteuerung (A.2) ein.
    /// Greifen und Ablegen passieren dabei automatisch über die Greiflogik in UpdateTcpCalculations().
    /// </summary>
    private void BtnPickPlaceCycle_Click(object sender, RoutedEventArgs e)
    {
        var poseA = _teachPoses["A"];   // Aufnahmepose (über dem Werkstück, Greifer offen)
        var poseB = _teachPoses["B"];   // Ablagepose  (über Station B, Greifer offen)

        const float LiftHeight = 0.24f;   // Sicherheitshöhe: Pinole so weit hochfahren, dass der Würfel frei schwebt [m]
        const float GripClosed = 0.10f;   // Sollwert "zu" (< GripCloseWidth -> greift; Backen stoppen am Würfel bei 0,12 m)

        // Hilfsposen: gleiche Achsstellung wie A bzw. B, aber Pinole oben (d3 kleiner) und/oder Greifer zu
        var aboveA       = poseA with { D3 = MathF.Max(0.0f, poseA.D3 - LiftHeight) };
        var atAClosed    = poseA with { GripWidth = GripClosed };
        var aboveAClosed = aboveA with { GripWidth = GripClosed };
        var aboveBClosed = poseB with { D3 = MathF.Max(0.0f, poseB.D3 - LiftHeight), GripWidth = GripClosed };
        var atBClosed    = poseB with { GripWidth = GripClosed };
        var aboveB       = poseB with { D3 = MathF.Max(0.0f, poseB.D3 - LiftHeight) };

        StopMotion(null);   // evtl. laufende Fahrt verwerfen

        // Ablauf: anfahren -> absenken -> greifen -> anheben -> verfahren -> absenken -> loslassen -> anheben -> Home
        EnqueueMove("über A", aboveA);
        EnqueueMove("A (absenken)", poseA);
        EnqueueMove("A (greifen)", atAClosed);
        EnqueueMove("über A (anheben)", aboveAClosed);
        EnqueueMove("über B", aboveBClosed);
        EnqueueMove("B (absenken)", atBClosed);
        EnqueueMove("B (loslassen)", poseB);
        EnqueueMove("über B (anheben)", aboveB);
        EnqueueMove("Home", _teachPoses["Home"]);
    }

    /// <summary>
    /// "Werkstück zurücksetzen": legt den Würfel wieder auf Station A (z. B. für einen neuen Zyklus).
    /// </summary>
    private void BtnResetWorkpiece_Click(object sender, RoutedEventArgs e)
    {
        _rootNode.AddChild(_workpieceNode);           // falls gegriffen: vom Handgelenk lösen
        _workpieceNode.Tx = StationAX;                 // zurück auf Station A
        _workpieceNode.Ty = WorkpieceSize / 2.0f;
        _workpieceNode.Tz = StationAZ;
        _workpieceNode.Ry = 0.0f;
        _workpieceState = WorkpieceState.Ready;
        UpdateTcpCalculations();                       // Distanz, Farbe und Anzeige neu berechnen
    }

    /// <summary>Zeigt den aktuellen Werkstückzustand in der Sidebar an.</summary>
    private void UpdateGripStateLabel()
    {
        if (TxtGripState == null) return;   // beim Fensteraufbau evtl. noch nicht vorhanden
        TxtGripState.Text = _workpieceState switch
        {
            WorkpieceState.Gripped   => "Werkstück: GEGRIFFEN (Transport aktiv)",
            WorkpieceState.PlacedAtB => "Werkstück: auf Station B abgelegt",
            _                        => "Werkstück: bereit",
        };
    }

    /// <summary>
    /// Analytische Vorwärtskinematik für eine beliebige Pose (gleiche Formeln wie CalculateAnalyticTcp()).
    /// </summary>
    private static (float X, float Y, float Z) ForwardKinematics(JointPose p)
    {
        float t1 = p.Theta1Deg * MathF.PI / 180.0f;                    // theta1 in Radiant
        float t12 = (p.Theta1Deg + p.Theta2Deg) * MathF.PI / 180.0f;   // theta1 + theta2 in Radiant
        float x = L1 * MathF.Cos(t1) + L2 * MathF.Cos(t12);
        float z = -(L1 * MathF.Sin(t1) + L2 * MathF.Sin(t12));
        float y = HBase - p.D3;
        return (x, y, z);
    }

    /// <summary>
    /// Zeichnet eine quadratische Stationsplatte (2 cm dick), Oberseite bündig mit dem Boden (y = 0).
    /// </summary>
    private static void DrawStationPlate(OpenGL gl, float r, float g, float b)
    {
        gl.Color(r, g, b);                                // Stationsfarbe
        gl.PushMatrix();
        gl.Translate(0.0f, -0.01f, 0.0f);                 // Mitte 1 cm unter dem Boden -> Oberseite bei y = 0
        gl.Scale(StationSize, 0.02f, StationSize);        // Einheitswürfel -> Platte 24 cm x 2 cm x 24 cm
        DrawCube(gl);
        gl.PopMatrix();
    }
    // ===================== NEU [Track A – A.3] – ENDE ======================

    // ===================== NEU [Track A – A.4] – START =====================
    // ---------------------------------------------------------------------
    // Spotlight (GL_LIGHT1) & optische Status-Signalisierung
    // ---------------------------------------------------------------------

    /// <summary>
    /// Statusfarbe für Leuchte am Greifer: Orange = Werkstück bereit, Grün = gegriffen/Transport, Blau = auf B abgelegt.
    /// </summary>
    private (float R, float G, float B) GetStatusColor() => _workpieceState switch
    {
        WorkpieceState.Gripped   => (0.2f, 1.0f, 0.3f),    // Grün
        WorkpieceState.PlacedAtB => (0.2f, 0.5f, 1.0f),    // Blau
        _                        => (1.0f, 0.55f, 0.1f),   // Orange
    };

    /// <summary>
    /// Zeichnet den Hallenboden als feines Raster kleiner, beleuchteter Quadrate.
    /// Grund: Die Fixed-Function-Pipeline berechnet Licht nur an den ECKpunkten (Gouraud-Shading).
    /// Ein einzelnes großes Quadrat hätte nur 4 Eckpunkte -> der Lichtkegel wäre nicht zu sehen.
    /// Mit 10-cm-Kacheln entsteht ein sichtbarer heller Kreis unter dem Spotlight.
    /// </summary>
    private static void DrawLitFloor(OpenGL gl, float size, float step)
    {
        const float FloorY = -0.025f;          // knapp unter den Stationsplatten (Unterseite y = -0,02) -> kein Z-Fighting
        gl.Color(0.22f, 0.22f, 0.24f);         // dunkelgrauer Hallenboden
        gl.Normal(0.0f, 1.0f, 0.0f);           // Bodennormale zeigt nach oben (für die Phong-Beleuchtung)
        gl.Begin(OpenGL.GL_QUADS);
        for (float x = -size; x < size - 1e-4f; x += step)        // Kacheln in X-Richtung
        {
            for (float z = -size; z < size - 1e-4f; z += step)    // Kacheln in Z-Richtung
            {
                // Eckpunkte gegen den Uhrzeigersinn (von oben gesehen) -> Vorderseite zeigt nach oben
                gl.Vertex(x, FloorY, z);
                gl.Vertex(x, FloorY, z + step);
                gl.Vertex(x + step, FloorY, z + step);
                gl.Vertex(x + step, FloorY, z);
            }
        }
        gl.End();
    }

    /// <summary>
    /// Zeichnet das Gehäuse des Deckenstrahlers an der Spotlight-Position (unbeleuchtet, leuchtend gelb-weiß),
    /// damit man in der Szene sieht, woher das Licht kommt.
    /// </summary>
    private static void DrawSpotlightHousing(OpenGL gl)
    {
        gl.Disable(OpenGL.GL_LIGHTING);             // Strahler "leuchtet selbst"
        gl.PushMatrix();
        gl.Translate(SpotX, SpotY, SpotZ);          // an die Weltposition des Spotlights
        gl.Color(0.35f, 0.35f, 0.38f);              // graues Gehäuse
        DrawCylinder(gl, 0.10f, 0.12f, 20);         // Gehäusezylinder nach oben
        gl.Color(1.0f, 0.95f, 0.7f);                // warmweiße Lichtaustrittsfläche
        DrawSphere(gl, 0.07f);                      // Leuchtmittel
        gl.PopMatrix();
        gl.Enable(OpenGL.GL_LIGHTING);
    }

    /// <summary>Checkbox "Arbeitszellen-Spotlight": schaltet GL_LIGHT1 ein/aus (wirkt ab dem nächsten Frame).</summary>
    private void ChkSpotlight_Changed(object sender, RoutedEventArgs e)
    {
        // sender statt ChkSpotlight verwenden: das Event kann schon beim Fensteraufbau (IsChecked="True" im XAML)
        // feuern, bevor das Feld ChkSpotlight zugewiesen ist -> so keine NullReferenceException
        if (sender is System.Windows.Controls.Primitives.ToggleButton checkBox)
            _spotlightEnabled = checkBox.IsChecked == true;   // Haken gesetzt -> Spotlight an
    }
    // ===================== NEU [Track A – A.4] – ENDE ======================
}
