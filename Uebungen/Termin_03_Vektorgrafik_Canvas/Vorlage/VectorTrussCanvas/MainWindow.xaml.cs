using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Microsoft.Win32;
using VectorTrussCanvas.Geometry;
using VectorTrussCanvas.Models;
using System.Globalization; 

namespace VectorTrussCanvas;

public partial class MainWindow : Window
{
    private TrussGeometry _truss;
    private readonly Transform2D _transform = new();

    // [GEÄNDERT Track A] Unterscheidung zwischen Ziehen und Selektieren
    private TrussNode? _draggedNode = null;
    private TrussNode? _selectedNode = null;

    // [NEU Track A] Variablen zur Steuerung des Panning per Rechtsklick
    private bool _isPanning = false;
    private Point _lastPanMousePos;

    // =========================================================================
    // [NEU Track A - Anforderung 4: Performance-Optimierung]
    // Statische, mit Freeze() eingefrorene Pinsel (Brushes).
    // Verhindert bei 60 FPS Drag-and-Drop ständige Allokationen im GC-Heap.
    // =========================================================================
    private static readonly SolidColorBrush BarBrush = CreateFrozenBrush(Color.FromRgb(220, 220, 220));
    private static readonly SolidColorBrush NodeDefaultBrush = CreateFrozenBrush(Color.FromRgb(0, 210, 255));
    private static readonly SolidColorBrush NodeSelectedBrush = CreateFrozenBrush(Color.FromRgb(255, 215, 0)); // Gelb für selektierten Knoten
    private static readonly SolidColorBrush DimSubBrush = CreateFrozenBrush(Color.FromRgb(160, 160, 160));     // Dezentes Grau für Stufe 1
    private static readonly SolidColorBrush DimTotalBrush = CreateFrozenBrush(Colors.LightGray);                // Hellgrau für Stufe 2
    private static readonly SolidColorBrush LengthBgBrush = CreateFrozenBrush(Color.FromArgb(180, 25, 25, 25));

    private static SolidColorBrush CreateFrozenBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze(); // Macht den Brush thread-sicher und unveränderlich (Zero-GC-Overhead)
        return brush;
    }

    public MainWindow()
    {
        InitializeComponent();
        _truss = TrussGeometry.CreateSprintTriangle();
    }

    private void Redraw()
    {
        if (TrussCanvas == null || TrussCanvas.ActualWidth < 10 || TrussCanvas.ActualHeight < 10)
            return;

        TrussCanvas.Children.Clear();

        // Auto-Fit Bounding-Box nur aktualisieren, wenn gerade KEIN Knoten gezogen wird (Jitter-Fix)
        if (_draggedNode == null)
        {
            var (xMin, xMax, yMin, yMax) = _truss.GetBounds();
            _transform.MarginX = 80.0;
            _transform.MarginY = 80.0;
            _transform.Update(xMin, xMax, yMin, yMax, TrussCanvas.ActualWidth, TrussCanvas.ActualHeight);
        }

        // 1. Stäbe zeichnen (Lines) & Euklidische Stablängen am Mittelpunkt
        foreach (var bar in _truss.Bars)
        {
            var nodeA = _truss.Nodes.FirstOrDefault(n => n.Id == bar.NodeAId);
            var nodeB = _truss.Nodes.FirstOrDefault(n => n.Id == bar.NodeBId);
            if (nodeA == null || nodeB == null) continue;

            Point pA = _transform.WorldToScreen(nodeA.X, nodeA.Y);
            Point pB = _transform.WorldToScreen(nodeB.X, nodeB.Y);

            var line = new Line
            {
                X1 = pA.X,
                Y1 = pA.Y,
                X2 = pB.X,
                Y2 = pB.Y,
                Stroke = BarBrush,
                StrokeThickness = 3.0
            };
            TrussCanvas.Children.Add(line);

            // Euklidische Stablänge L = sqrt(dx^2 + dy^2) berechnen
            double length = Math.Sqrt(Math.Pow(nodeB.X - nodeA.X, 2) + Math.Pow(nodeB.Y - nodeA.Y, 2));
            Point pMid = new Point((pA.X + pB.X) / 2.0, (pA.Y + pB.Y) / 2.0);

            var lengthLabel = new TextBlock
            {
                Text = $"{length:F2} m",
                Foreground = Brushes.Yellow,
                FontSize = 10,
                FontWeight = FontWeights.Bold,
                Background = LengthBgBrush
            };
            lengthLabel.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Canvas.SetLeft(lengthLabel, pMid.X - lengthLabel.DesiredSize.Width / 2.0);
            Canvas.SetTop(lengthLabel, pMid.Y - lengthLabel.DesiredSize.Height / 2.0);
            TrussCanvas.Children.Add(lengthLabel);
        }

        // 2. Auflager zeichnen
        foreach (var node in _truss.Nodes)
        {
            Point pos = _transform.WorldToScreen(node.X, node.Y);
            if (node.IsFixedSupport)
                DrawSupportSymbol(pos, isFixed: true);
            else if (node.IsRollerSupport)
                DrawSupportSymbol(pos, isFixed: false);
        }

        // 3. Knoten zeichnen (Kreise & Text-Labels)
        foreach (var node in _truss.Nodes)
        {
            Point pos = _transform.WorldToScreen(node.X, node.Y);
            // [GEÄNDERT Track A] Selektierter Knoten wird optisch hervorgehoben (größer & gelb)
            bool isSelected = (node == _selectedNode);
            double radius = isSelected ? 8.5 : 7.0;

            var ellipse = new Ellipse
            {
                Width = radius * 2,
                Height = radius * 2,
                Fill = isSelected ? NodeSelectedBrush : NodeDefaultBrush,
                Stroke = Brushes.White,
                StrokeThickness = isSelected ? 2.5 : 1.5,
                Tag = node
            };
            Canvas.SetLeft(ellipse, pos.X - radius);
            Canvas.SetTop(ellipse, pos.Y - radius);
            TrussCanvas.Children.Add(ellipse);

            // Millimeter-Auflösung :F3 im Label
            var label = new TextBlock
            {
                Text = $"{node.Name} ({node.X:F3}; {node.Y:F3})",
                Foreground = Brushes.LightGreen,
                FontSize = 10,
                FontWeight = FontWeights.SemiBold
            };
            Canvas.SetLeft(label, pos.X + 10);
            Canvas.SetTop(label, pos.Y - 14);
            TrussCanvas.Children.Add(label);
        }

        // 4. Lastvektorpfeile zeichnen
        foreach (var load in _truss.Loads)
        {
            var node = _truss.Nodes.FirstOrDefault(n => n.Id == load.NodeId);
            if (node == null) continue;

            Point pos = _transform.WorldToScreen(node.X, node.Y);
            VectorArrow.AddForceArrow(TrussCanvas, pos, load.Fx, load.Fy, lengthPx: 60.0);
        }

        // 5. [NEU Track A - Anforderung 2] Zweistufige DIN 406 Bemaßungsketten aufrufen
        DrawDimensionsDIN406();
    }

    /// <summary>
    /// [NEU Track A - Anforderung 2]
    /// Zeichnet die geforderten normgerechten Bemaßungen nach DIN 406:
    /// - Stufe 1: Innere Einzelbemaßung aller Teilabschnitte am Untergurt (dimY = +30 px)
    /// - Stufe 2: Äußere Gesamtlängenbemaßung über das gesamte Tragwerk (dimY = +60 px)
    /// - Vertikal: Gesamthöhenbemaßung links neben dem Tragwerk (dimX = -40 px)
    /// </summary>
    private void DrawDimensionsDIN406()
    {
        if (_truss.Nodes.Count < 2) return;

        // Alle Knoten des Untergurts ermitteln (kleinster Y-Wert mit Toleranz)
        double minY = _truss.Nodes.Min(n => n.Y);
        var bottomNodes = _truss.Nodes
            .Where(n => Math.Abs(n.Y - minY) < 1e-3)
            .OrderBy(n => n.X)
            .ToList();

        var leftNode = _truss.Nodes.OrderBy(n => n.X).First();
        var rightNode = _truss.Nodes.OrderByDescending(n => n.X).First();
        Point pLeft = _transform.WorldToScreen(leftNode.X, minY);
        Point pRight = _transform.WorldToScreen(rightNode.X, minY);

        // Stufe 1: Innere Maßkette bei dimY = +30 px für alle Teilfelder am Untergurt
        double dimY_Stage1 = Math.Max(pLeft.Y, pRight.Y) + 30.0;
        for (int i = 0; i < bottomNodes.Count - 1; i++)
        {
            var n1 = bottomNodes[i];
            var n2 = bottomNodes[i + 1];
            Point pt1 = _transform.WorldToScreen(n1.X, n1.Y);
            Point pt2 = _transform.WorldToScreen(n2.X, n2.Y);
            double dist = n2.X - n1.X;
            if (dist > 0.05)
            {
                VectorArrow.AddHorizontalDimensionLine(
                    TrussCanvas, pt1, pt2, dimY_Stage1,
                    $"{dist:F2} m", DimSubBrush);
            }
        }

        // Stufe 2: Äußere Maßkette bei dimY = +60 px für die gesamte Spannweite
        double dimY_Stage2 = dimY_Stage1 + 30.0;
        double totalSpan = rightNode.X - leftNode.X;
        VectorArrow.AddHorizontalDimensionLine(
            TrussCanvas, pLeft, pRight, dimY_Stage2,
            $"{totalSpan:F2} m", DimTotalBrush);

        // Vertikale Maßkette links neben dem Tragwerk bei dimX = -40 px
        var topNode = _truss.Nodes.OrderByDescending(n => n.Y).First();
        Point pBottom = _transform.WorldToScreen(leftNode.X, minY);
        Point pTop = _transform.WorldToScreen(leftNode.X, topNode.Y);
        double dimX = pLeft.X - 40.0;
        double totalHeight = topNode.Y - minY;

        VectorArrow.AddVerticalDimensionLine(
            TrussCanvas, pBottom, pTop, dimX,
            $"{totalHeight:F2} m", DimTotalBrush);
    }

    private void DrawSupportSymbol(Point pos, bool isFixed)
    {
        double h = 18.0;
        double w = 14.0;

        var triangle = new Polygon
        {
            Points = new PointCollection
            {
                pos,
                new Point(pos.X - w / 2, pos.Y + h),
                new Point(pos.X + w / 2, pos.Y + h)
            },
            Stroke = Brushes.Orange,
            Fill = new SolidColorBrush(Color.FromArgb(80, 255, 165, 0)),
            StrokeThickness = 1.5
        };
        TrussCanvas.Children.Add(triangle);

        if (!isFixed)
        {
            var rollerLine = new Line
            {
                X1 = pos.X - w / 2 - 2,
                Y1 = pos.Y + h + 3,
                X2 = pos.X + w / 2 + 2,
                Y2 = pos.Y + h + 3,
                Stroke = Brushes.Orange,
                StrokeThickness = 1.5
            };
            TrussCanvas.Children.Add(rollerLine);
        }
    }

    // =========================================================================
    // [NEU / GEÄNDERT Track A - Anforderung 3: Interaktives Drag & Pan]
    // =========================================================================

    private void TrussCanvas_MouseDown(object sender, MouseButtonEventArgs e)
    {
        Point mousePos = e.GetPosition(TrussCanvas);

        // Linksklick: Knoten auswählen oder Verschieben (Drag) beginnen
        if (e.LeftButton == MouseButtonState.Pressed)
        {
            _draggedNode = _truss.Nodes.FirstOrDefault(n =>
            {
                Point pScreen = _transform.WorldToScreen(n.X, n.Y);
                return (mousePos - pScreen).Length <= 20.0;
            });

            if (_draggedNode != null)
            {
                _selectedNode = _draggedNode;
                TrussCanvas.CaptureMouse();

                // Falls am Knoten bereits eine Last anliegt, Werte in die Textfelder laden
                var currentLoad = _truss.Loads.FirstOrDefault(l => l.NodeId == _selectedNode.Id);
                TxtFx.Text = currentLoad?.Fx.ToString("F1") ?? "0.0";
                TxtFy.Text = currentLoad?.Fy.ToString("F1") ?? "-20.0";

                TxtInfo.Text = $"Knoten {_draggedNode.Name} gewählt.";
                Redraw();
            }
        }
        // Rechtsklick: Kamera-Panning beginnen
        else if (e.RightButton == MouseButtonState.Pressed)
        {
            _isPanning = true;
            _lastPanMousePos = mousePos;
            TrussCanvas.CaptureMouse();
        }
    }

    private void TrussCanvas_MouseMove(object sender, MouseEventArgs e)
    {
        Point mousePos = e.GetPosition(TrussCanvas);

        // Fall 1: Knoten wird mit linker Maustaste gezogen
        if (_draggedNode != null)
        {
            var (worldX, worldY) = _transform.ScreenToWorld(mousePos.X, mousePos.Y);
            // Millimeter-Auflösung
            _draggedNode.X = Math.Round(worldX, 3);
            _draggedNode.Y = Math.Round(worldY, 3);

            TxtInfo.Text = $"Knoten {_draggedNode.Name}: X = {_draggedNode.X:F3} m | Y = {_draggedNode.Y:F3} m";
            Redraw();
        }
        // Fall 2: Gesamter Canvas wird mit rechter Maustaste verschoben (Pan)
        else if (_isPanning)
        {
            Vector delta = mousePos - _lastPanMousePos;
            _transform.PanX += delta.X;
            _transform.PanY += delta.Y;
            _lastPanMousePos = mousePos;
            Redraw();
        }
    }

    private void TrussCanvas_MouseUp(object sender, MouseButtonEventArgs e)
    {
        // Drag beenden
        if (_draggedNode != null)
        {
            _draggedNode = null;
            TrussCanvas.ReleaseMouseCapture();
            TxtInfo.Text = "Knoten platziert. Auto-Fit aktiv.";
            Redraw();
        }
        // Pan beenden
        else if (_isPanning && e.RightButton == MouseButtonState.Released)
        {
            _isPanning = false;
            TrussCanvas.ReleaseMouseCapture();
        }
    }

    /// <summary>
    /// [NEU Track A - Anforderung 3] Mausrad-Zoom um den Cursor
    /// </summary>
    private void TrussCanvas_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        Point mousePos = e.GetPosition(TrussCanvas);
        double factor = e.Delta > 0 ? 1.15 : 1.0 / 1.15;
        _transform.ZoomAt(mousePos, factor);
        Redraw();
    }

    private void TrussCanvas_SizeChanged(object sender, SizeChangedEventArgs e) => Redraw();

    // =========================================================================
    // [NEU Track A - Anforderung 3: Interaktiver Last-Editor]
    // =========================================================================
    private void BtnApplyLoad_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedNode == null)
        {
            MessageBox.Show("Bitte zuerst einen Knoten mit der linken Maustaste anklicken!", "Kein Knoten gewählt");
            return;
        }

        // Punkte durch Kommas oder InvariantCulture unterstützen, damit Punkt und Komma funktionieren
        string fxText = TxtFx.Text.Trim().Replace(',', '.');
        string fyText = TxtFy.Text.Trim().Replace(',', '.');

        if (double.TryParse(fxText, NumberStyles.Float, CultureInfo.InvariantCulture, out double fx) &&
            double.TryParse(fyText, NumberStyles.Float, CultureInfo.InvariantCulture, out double fy))
        {
            var load = _truss.Loads.FirstOrDefault(l => l.NodeId == _selectedNode.Id);
            if (load == null)
            {
                _truss.Loads.Add(new TrussLoad(_selectedNode.Id, fx, fy));
            }
            else
            {
                load.Fx = fx;
                load.Fy = fy;
            }

            TxtInfo.Text = $"Last an Knoten {_selectedNode.Name} gesetzt: Fx = {fx.ToString("F1", CultureInfo.InvariantCulture)} kN, Fy = {fy.ToString("F1", CultureInfo.InvariantCulture)} kN";
            Redraw();
        }
        else
        {
            MessageBox.Show("Bitte gültige Fließkommazahlen für Fx und Fy eingeben!", "Eingabefehler");
        }
    }
    private void BtnResetView_Click(object sender, RoutedEventArgs e)
    {
        _transform.ResetView();
        Redraw();
    }

    // [GEÄNDERT Track A] Modellauswahl um CreateCantileverCraneTruss erweitert
    private void CmbModelSelection_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (CmbModelSelection == null) return;

        _truss = CmbModelSelection.SelectedIndex switch
        {
            1 => TrussGeometry.CreateIndustrialPrattTruss(),
            2 => TrussGeometry.CreateCantileverCraneTruss(), // [NEU Track A]
            _ => TrussGeometry.CreateSprintTriangle()
        };

        _selectedNode = null;
        _transform.ResetView();
        Redraw();
    }

    private void BtnReset_Click(object sender, RoutedEventArgs e)
    {
        CmbModelSelection_SelectionChanged(sender, null!);
        TxtInfo.Text = "Modell zurückgesetzt.";
    }

    // =========================================================================
    // [NEU Track A - Anforderung 4: JSON-Import und -Export mit System.Text.Json]
    // =========================================================================
    private void BtnSaveJson_Click(object sender, RoutedEventArgs e)
    {
        var sfd = new SaveFileDialog
        {
            Filter = "JSON Tragwerk (*.json)|*.json",
            FileName = "TrussModel.json"
        };

        if (sfd.ShowDialog() == true)
        {
            var options = new JsonSerializerOptions { WriteIndented = true };
            string json = JsonSerializer.Serialize(_truss, options);
            File.WriteAllText(sfd.FileName, json);
            TxtInfo.Text = $"Modell erfolgreich gespeichert in: {System.IO.Path.GetFileName(sfd.FileName)}";
        }
    }

    private void BtnLoadJson_Click(object sender, RoutedEventArgs e)
    {
        var ofd = new OpenFileDialog
        {
            Filter = "JSON Tragwerk (*.json)|*.json"
        };

        if (ofd.ShowDialog() == true)
        {
            string json = File.ReadAllText(ofd.FileName);
            var loaded = JsonSerializer.Deserialize<TrussGeometry>(json);
            if (loaded != null)
            {
                _truss = loaded;
                _selectedNode = null;
                _transform.ResetView();
                Redraw();
                TxtInfo.Text = $"Modell erfolgreich geladen aus: {System.IO.Path.GetFileName(ofd.FileName)}";
            }
        }
    }
}