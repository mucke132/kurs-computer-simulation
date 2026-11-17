namespace VectorTrussCanvas.Models;

/// <summary>
/// Geometrischer Knoten eines 2D-Fachwerks in physikalischen Weltkoordinaten [m].
/// </summary>
public class TrussNode
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public double X { get; set; }
    public double Y { get; set; }
    public bool IsFixedSupport { get; set; }
    public bool IsRollerSupport { get; set; }

    // WICHTIG für System.Text.Json: Parameterloser Konstruktor
    public TrussNode() { }

    public TrussNode(int id, string name, double x, double y, bool isFixed = false, bool isRoller = false)
    {
        Id = id;
        Name = name;
        X = x;
        Y = y;
        IsFixedSupport = isFixed;
        IsRollerSupport = isRoller;
    }
}

/// <summary>
/// Stabverbindung zwischen zwei Fachwerkknoten.
/// </summary>
public class TrussBar
{
    public int Id { get; set; }
    public int NodeAId { get; set; }
    public int NodeBId { get; set; }

    // WICHTIG für System.Text.Json: Parameterloser Konstruktor
    public TrussBar() { }

    public TrussBar(int id, int nodeAId, int nodeBId)
    {
        Id = id;
        NodeAId = nodeAId;
        NodeBId = nodeBId;
    }
}

/// <summary>
/// Statische Kraft an einem Knoten in Kilonewton [kN].
/// </summary>
public class TrussLoad
{
    public int NodeId { get; set; }
    public double Fx { get; set; }
    public double Fy { get; set; }

    // WICHTIG für System.Text.Json: Parameterloser Konstruktor
    public TrussLoad() { }

    public TrussLoad(int nodeId, double fx, double fy)
    {
        NodeId = nodeId;
        Fx = fx;
        Fy = fy;
    }
}

/// <summary>
/// Repräsentiert das gesamte 2D-Fachwerkmodell.
/// Didaktischer Hinweis: REIN GEOMETRISCHES MODELL! Noch KEINE Steifigkeitsmatrix oder Cholesky-Statik!
/// </summary>
public class TrussGeometry
{
    public List<TrussNode> Nodes { get; set; } = new();
    public List<TrussBar> Bars { get; set; } = new();
    public List<TrussLoad> Loads { get; set; } = new();

    /// <summary>
    /// Berechnet die minimale Achsen-parallele BoundingBox aller Knoten [xMin, xMax, yMin, yMax].
    /// </summary>
    public (double xMin, double xMax, double yMin, double yMax) GetBounds()
    {
        if (Nodes.Count == 0)
            return (0, 1, 0, 1);

        double xMin = Nodes.Min(n => n.X);
        double xMax = Nodes.Max(n => n.X);
        double yMin = Nodes.Min(n => n.Y);
        double yMax = Nodes.Max(n => n.Y);

        // Mindestausdehnung sicherstellen, um Division durch 0 zu vermeiden
        if (Math.Abs(xMax - xMin) < 1e-4) xMax = xMin + 1.0;
        if (Math.Abs(yMax - yMin) < 1e-4) yMax = yMin + 1.0;

        return (xMin, xMax, yMin, yMax);
    }

    /// <summary>
    /// Erstellt das Dreieckstragwerk aus Stufe A (In-Class Sprint).
    /// K1 = (0, 0), K2 = (4, 0), K3 = (2, 2) mit Last F = (0, -20 kN) an K3.
    /// </summary>
    public static TrussGeometry CreateSprintTriangle()
    {
        var truss = new TrussGeometry();
        truss.Nodes.Add(new TrussNode(1, "K1", 0.0, 0.0, isFixed: true));
        truss.Nodes.Add(new TrussNode(2, "K2", 4.0, 0.0, isRoller: true));
        truss.Nodes.Add(new TrussNode(3, "K3", 2.0, 2.0));

        truss.Bars.Add(new TrussBar(1, 1, 2));
        truss.Bars.Add(new TrussBar(2, 2, 3));
        truss.Bars.Add(new TrussBar(3, 3, 1));

        truss.Loads.Add(new TrussLoad(3, 0.0, -20.0));
        return truss;
    }

    /// <summary>
    /// Erstellt ein industrielles Warren-/Pratt-Fachwerk für Stufe B Track A (8 Knoten, 13 Stäbe).
    /// </summary>
    public static TrussGeometry CreateIndustrialPrattTruss()
    {
        var truss = new TrussGeometry();
        // Untergurt (Y = 0 m)
        truss.Nodes.Add(new TrussNode(1, "U1", 0.0, 0.0, isFixed: true));
        truss.Nodes.Add(new TrussNode(2, "U2", 4.0, 0.0));
        truss.Nodes.Add(new TrussNode(3, "U3", 8.0, 0.0));
        truss.Nodes.Add(new TrussNode(4, "U4", 12.0, 0.0, isRoller: true));

        // Obergurt (Y = 2.5 m)
        truss.Nodes.Add(new TrussNode(5, "O1", 0.0, 2.5));
        truss.Nodes.Add(new TrussNode(6, "O2", 4.0, 2.5));
        truss.Nodes.Add(new TrussNode(7, "O3", 8.0, 2.5));
        truss.Nodes.Add(new TrussNode(8, "O4", 12.0, 2.5));

        // Untergurtstäbe
        truss.Bars.Add(new TrussBar(1, 1, 2));
        truss.Bars.Add(new TrussBar(2, 2, 3));
        truss.Bars.Add(new TrussBar(3, 3, 4));

        // Obergurtstäbe
        truss.Bars.Add(new TrussBar(4, 5, 6));
        truss.Bars.Add(new TrussBar(5, 6, 7));
        truss.Bars.Add(new TrussBar(6, 7, 8));

        // Vertikalpfosten
        truss.Bars.Add(new TrussBar(7, 1, 5));
        truss.Bars.Add(new TrussBar(8, 2, 6));
        truss.Bars.Add(new TrussBar(9, 3, 7));
        truss.Bars.Add(new TrussBar(10, 4, 8));

        // Diagonalen
        truss.Bars.Add(new TrussBar(11, 1, 6));
        truss.Bars.Add(new TrussBar(12, 6, 3));
        truss.Bars.Add(new TrussBar(13, 3, 8));

        // Lasten am Obergurt
        truss.Loads.Add(new TrussLoad(6, 0.0, -35.0));
        truss.Loads.Add(new TrussLoad(7, 0.0, -35.0));

        return truss;
    }


// =========================================================================
// [NEU Track A - Anforderung 1]
// Drittes industrielles Tragwerksmodell: Asymmetrischer Hallen-Auslegerkran
// Enthält genau 10 Knoten (U1-U5, O1-O5) und 17 Stäbe (4 Untergurt, 4 Obergurt, 
// 5 Pfosten, 4 Streben) sowie eine Kranlast am Auslegerkopf.
// =========================================================================
public static TrussGeometry CreateCantileverCraneTruss()
{
    var truss = new TrussGeometry();

    // 1. Untergurt (Y = 0 m): Festlager bei U1 (0 m), Loselager bei U3 (6 m), Ausleger bis U5 (12 m)
    truss.Nodes.Add(new TrussNode(1, "U1", 0.0, 0.0, isFixed: true));
    truss.Nodes.Add(new TrussNode(2, "U2", 3.0, 0.0));
    truss.Nodes.Add(new TrussNode(3, "U3", 6.0, 0.0, isRoller: true));
    truss.Nodes.Add(new TrussNode(4, "U4", 9.0, 0.0));
    truss.Nodes.Add(new TrussNode(5, "U5", 12.0, 0.0)); // Freier Kranausleger-Kopf

    // 2. Obergurt: O1 bis O4 bei Y = 2.5 m, O5 leicht abgesenkt auf Y = 1.2 m (Kranverjüngung)
    truss.Nodes.Add(new TrussNode(6, "O1", 0.0, 2.5));
    truss.Nodes.Add(new TrussNode(7, "O2", 3.0, 2.5));
    truss.Nodes.Add(new TrussNode(8, "O3", 6.0, 2.5));
    truss.Nodes.Add(new TrussNode(9, "O4", 9.0, 2.5));
    truss.Nodes.Add(new TrussNode(10, "O5", 12.0, 1.2)); // Spitze verjüngt

    // 3. Untergurtstäbe (4 Stück)
    truss.Bars.Add(new TrussBar(1, 1, 2));
    truss.Bars.Add(new TrussBar(2, 2, 3));
    truss.Bars.Add(new TrussBar(3, 3, 4));
    truss.Bars.Add(new TrussBar(4, 4, 5));

    // 4. Obergurtstäbe (4 Stück)
    truss.Bars.Add(new TrussBar(5, 6, 7));
    truss.Bars.Add(new TrussBar(6, 7, 8));
    truss.Bars.Add(new TrussBar(7, 8, 9));
    truss.Bars.Add(new TrussBar(8, 9, 10));

    // 5. Vertikale Pfosten (5 Stück)
    truss.Bars.Add(new TrussBar(9, 1, 6));
    truss.Bars.Add(new TrussBar(10, 2, 7));
    truss.Bars.Add(new TrussBar(11, 3, 8));
    truss.Bars.Add(new TrussBar(12, 4, 9));
    truss.Bars.Add(new TrussBar(13, 5, 10));

    // 6. Diagonale Streben (4 Stück)
    truss.Bars.Add(new TrussBar(14, 1, 7));
    truss.Bars.Add(new TrussBar(15, 7, 3));
    truss.Bars.Add(new TrussBar(16, 8, 4));
    truss.Bars.Add(new TrussBar(17, 9, 5));

    // 7. Vertikale Nutzlast von 45 kN an der Auslegerspitze (Knoten U5)
    truss.Loads.Add(new TrussLoad(5, 0.0, -45.0));

    return truss;
    }
}