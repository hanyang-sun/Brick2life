using System;

namespace Brick2Life.Vision
{
    // CIE L*a*b* (D65) color representation for shadow-tolerant chromaticity matching.
    public readonly struct LabColor
    {
        private const double RefX = 0.95047;
        private const double RefY = 1.00000;
        private const double RefZ = 1.08883;
        private const double Epsilon = 216.0 / 24389.0;
        private const double Kappa = 24389.0 / 27.0;

        public double L { get; }
        public double A { get; }
        public double B { get; }

        public static LabColor Neutral => new LabColor(100.0, 0.0, 0.0);

        public LabColor(double l, double a, double b)
        {
            L = l;
            A = a;
            B = b;
        }

        public double Chroma => Math.Sqrt(A * A + B * B);

        public double ChromaticityDistanceTo(LabColor other)
        {
            double da = A - other.A;
            double db = B - other.B;
            return Math.Sqrt(da * da + db * db);
        }

        public double PerceptualDistanceTo(LabColor other, double lightnessWeight = 0.25)
        {
            double dl = (L - other.L) * lightnessWeight;
            double da = A - other.A;
            double db = B - other.B;
            return Math.Sqrt(dl * dl + da * da + db * db);
        }

        public static LabColor FromSrgb(RgbColor color) => FromLinearRgb(LinearRgb.Decode(color));

        public static LabColor FromLinearRgb(LinearRgb linear)
        {
            double x = (0.4124564 * linear.R + 0.3575761 * linear.G + 0.1804375 * linear.B) / RefX;
            double y = (0.2126729 * linear.R + 0.7151522 * linear.G + 0.0721750 * linear.B) / RefY;
            double z = (0.0193339 * linear.R + 0.1191920 * linear.G + 0.9503041 * linear.B) / RefZ;
            double fx = Transfer(x);
            double fy = Transfer(y);
            double fz = Transfer(z);
            return new LabColor(116.0 * fy - 16.0, 500.0 * (fx - fy), 200.0 * (fy - fz));
        }

        public static LinearRgb NormalizeChromaticity(LinearRgb color)
        {
            double max = Math.Max(color.R, Math.Max(color.G, color.B));
            if (max <= 1e-9) return new LinearRgb(0, 0, 0);
            return new LinearRgb(color.R / max, color.G / max, color.B / max);
        }

        private static double Transfer(double t) =>
            t > Epsilon ? Math.Pow(t, 1.0 / 3.0) : (Kappa * t + 16.0) / 116.0;
    }
}
