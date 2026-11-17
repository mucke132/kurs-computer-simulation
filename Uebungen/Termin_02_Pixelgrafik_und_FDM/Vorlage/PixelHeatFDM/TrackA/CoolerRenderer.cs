using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PixelHeatFDM.TrackA
{
    /// <summary>Rendert das Temperaturfeld 1 Zelle = 1 Pixel in eine WriteableBitmap (Jet-Colormap).</summary>
    public sealed class CoolerRenderer
    {
        const int N = CoolerGrid.N;
        readonly int[] _px = new int[N * N];
        public WriteableBitmap Bitmap { get; } = new WriteableBitmap(N, N, 96, 96, PixelFormats.Bgra32, null);

        public void Render(CoolerGrid g, double tMin, double tMax)
        {
            double span = Math.Max(1e-9, tMax - tMin);
            for (int j = 0; j < N; j++)
            {
                int row = (N - 1 - j) * N;           // j=0 (PCB) liegt unten im Bild
                for (int i = 0; i < N; i++)
                {
                    int c;
                    if (!g.IsSolid(i, j)) c = Pack(28, 28, 34);                 // Luft
                    else
                    {
                        double t = g.TempAt(i, j);
                        if (double.IsNaN(t) || double.IsInfinity(t)) c = Pack(255, 0, 255);
                        else c = Jet(Math.Clamp((t - tMin) / span, 0, 1));
                    }
                    _px[row + i] = c;
                }
            }
            Bitmap.WritePixels(new Int32Rect(0, 0, N, N), _px, N * 4, 0);
        }

        static int Jet(double x)
        {
            double r = Math.Clamp(1.5 - Math.Abs(4 * x - 3), 0, 1);
            double gr = Math.Clamp(1.5 - Math.Abs(4 * x - 2), 0, 1);
            double b = Math.Clamp(1.5 - Math.Abs(4 * x - 1), 0, 1);
            return Pack((int)(r * 255), (int)(gr * 255), (int)(b * 255));
        }

        static int Pack(int r, int g, int b) => (255 << 24) | (r << 16) | (g << 8) | b;
    }
}
