using System;

namespace Brick2Life.Application
{
    public enum WarpCorner
    {
        BottomLeft = 0,
        BottomRight = 1,
        TopRight = 2,
        TopLeft = 3
    }

    /// <summary>Normalized 2D coordinate where (0,0) is bottom-left and (1,1) is top-right.</summary>
    public readonly struct WarpPoint : IEquatable<WarpPoint>
    {
        public readonly double X;
        public readonly double Y;

        public WarpPoint(double x, double y)
        {
            X = x;
            Y = y;
        }

        public bool IsFinite => !double.IsNaN(X) && !double.IsInfinity(X) && !double.IsNaN(Y) && !double.IsInfinity(Y);

        public double DistanceTo(WarpPoint other)
        {
            double dx = X - other.X;
            double dy = Y - other.Y;
            return Math.Sqrt(dx * dx + dy * dy);
        }

        public bool Equals(WarpPoint other) => X.Equals(other.X) && Y.Equals(other.Y);
        public override bool Equals(object obj) => obj is WarpPoint other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(X, Y);
        public override string ToString() => $"({X:F4}, {Y:F4})";
    }

    /// <summary>3x3 projective transformation (homography) operating on 2D homogeneous coordinates.</summary>
    public readonly struct Homography3x3
    {
        private const double Epsilon = 1e-12;
        private const double ConvexityEpsilon = 1e-7;

        public readonly double M00, M01, M02;
        public readonly double M10, M11, M12;
        public readonly double M20, M21, M22;

        public static Homography3x3 Identity => new Homography3x3(1, 0, 0, 0, 1, 0, 0, 0, 1);

        public Homography3x3(
            double m00, double m01, double m02,
            double m10, double m11, double m12,
            double m20, double m21, double m22)
        {
            M00 = m00; M01 = m01; M02 = m02;
            M10 = m10; M11 = m11; M12 = m12;
            M20 = m20; M21 = m21; M22 = m22;
        }

        public bool TryTransform(WarpPoint input, out WarpPoint output)
        {
            double w = M20 * input.X + M21 * input.Y + M22;
            if (Math.Abs(w) < Epsilon || double.IsNaN(w) || double.IsInfinity(w))
            {
                output = default;
                return false;
            }
            double x = (M00 * input.X + M01 * input.Y + M02) / w;
            double y = (M10 * input.X + M11 * input.Y + M12) / w;
            output = new WarpPoint(x, y);
            return output.IsFinite;
        }

        public Homography3x3 Multiply(Homography3x3 r)
        {
            return new Homography3x3(
                M00 * r.M00 + M01 * r.M10 + M02 * r.M20,
                M00 * r.M01 + M01 * r.M11 + M02 * r.M21,
                M00 * r.M02 + M01 * r.M12 + M02 * r.M22,
                M10 * r.M00 + M11 * r.M10 + M12 * r.M20,
                M10 * r.M01 + M11 * r.M11 + M12 * r.M21,
                M10 * r.M02 + M11 * r.M12 + M12 * r.M22,
                M20 * r.M00 + M21 * r.M10 + M22 * r.M20,
                M20 * r.M01 + M21 * r.M11 + M22 * r.M21,
                M20 * r.M02 + M21 * r.M12 + M22 * r.M22);
        }

        public bool TryInvert(out Homography3x3 inverse)
        {
            double c00 = M11 * M22 - M12 * M21;
            double c01 = -(M10 * M22 - M12 * M20);
            double c02 = M10 * M21 - M11 * M20;
            double c10 = -(M01 * M22 - M02 * M21);
            double c11 = M00 * M22 - M02 * M20;
            double c12 = -(M00 * M21 - M01 * M20);
            double c20 = M01 * M12 - M02 * M11;
            double c21 = -(M00 * M12 - M02 * M10);
            double c22 = M00 * M11 - M01 * M10;

            double det = M00 * c00 + M01 * c01 + M02 * c02;
            if (Math.Abs(det) < Epsilon || double.IsNaN(det) || double.IsInfinity(det))
            {
                inverse = default;
                return false;
            }
            double invDet = 1.0 / det;
            inverse = new Homography3x3(
                c00 * invDet, c10 * invDet, c20 * invDet,
                c01 * invDet, c11 * invDet, c21 * invDet,
                c02 * invDet, c12 * invDet, c22 * invDet);
            return true;
        }

        /// <summary>Returns true when BL->BR->TR->TL forms a non-degenerate strictly convex quadrilateral.</summary>
        public static bool IsStrictlyConvexQuad(WarpPoint bl, WarpPoint br, WarpPoint tr, WarpPoint tl)
        {
            if (!bl.IsFinite || !br.IsFinite || !tr.IsFinite || !tl.IsFinite) return false;
            double c0 = Cross(bl, br, tr);
            double c1 = Cross(br, tr, tl);
            double c2 = Cross(tr, tl, bl);
            double c3 = Cross(tl, bl, br);
            bool allPositive = c0 > ConvexityEpsilon && c1 > ConvexityEpsilon && c2 > ConvexityEpsilon && c3 > ConvexityEpsilon;
            bool allNegative = c0 < -ConvexityEpsilon && c1 < -ConvexityEpsilon && c2 < -ConvexityEpsilon && c3 < -ConvexityEpsilon;
            return allPositive || allNegative;
        }

        /// <summary>
        /// Computes the exact 3x3 homography mapping unit square corners
        /// (0,0)->BL, (1,0)->BR, (1,1)->TR, (0,1)->TL.
        /// </summary>
        public static bool TryUnitSquareToQuad(WarpPoint bl, WarpPoint br, WarpPoint tr, WarpPoint tl, out Homography3x3 homography)
        {
            if (!IsStrictlyConvexQuad(bl, br, tr, tl))
            {
                homography = default;
                return false;
            }

            double dx1 = br.X - tr.X;
            double dy1 = br.Y - tr.Y;
            double dx2 = tl.X - tr.X;
            double dy2 = tl.Y - tr.Y;
            double sx = bl.X - br.X + tr.X - tl.X;
            double sy = bl.Y - br.Y + tr.Y - tl.Y;

            double det = dx1 * dy2 - dx2 * dy1;
            if (Math.Abs(det) < Epsilon)
            {
                homography = default;
                return false;
            }

            double g = (sx * dy2 - dx2 * sy) / det;
            double h = (dx1 * sy - sx * dy1) / det;

            double a = br.X - bl.X + g * br.X;
            double b = tl.X - bl.X + h * tl.X;
            double c = bl.X;
            double d = br.Y - bl.Y + g * br.Y;
            double e = tl.Y - bl.Y + h * tl.Y;
            double f = bl.Y;

            homography = new Homography3x3(a, b, c, d, e, f, g, h, 1.0);
            return homography.TryInvert(out _);
        }

        /// <summary>
        /// Builds the inverse-lookup matrix mapping canonical board UV to source texture UV
        /// for display flips and clockwise 90-degree rotations.
        /// </summary>
        public static Homography3x3 CreateUvOrientation(bool flipX, bool flipY, int quarterTurnsClockwise)
        {
            Homography3x3 flip = new Homography3x3(
                flipX ? -1 : 1, 0, flipX ? 1 : 0,
                0, flipY ? -1 : 1, flipY ? 1 : 0,
                0, 0, 1);

            int turns = ((quarterTurnsClockwise % 4) + 4) % 4;
            Homography3x3 invRotate;
            switch (turns)
            {
                case 1: // 90 deg CW display => sample (1 - v, u)
                    invRotate = new Homography3x3(0, -1, 1, 1, 0, 0, 0, 0, 1);
                    break;
                case 2: // 180 deg => sample (1 - u, 1 - v)
                    invRotate = new Homography3x3(-1, 0, 1, 0, -1, 1, 0, 0, 1);
                    break;
                case 3: // 270 deg CW (90 CCW) => sample (v, 1 - u)
                    invRotate = new Homography3x3(0, 1, 0, -1, 0, 1, 0, 0, 1);
                    break;
                default:
                    invRotate = Identity;
                    break;
            }
            return invRotate.Multiply(flip);
        }

        private static double Cross(WarpPoint a, WarpPoint b, WarpPoint c) =>
            (b.X - a.X) * (c.Y - b.Y) - (b.Y - a.Y) * (c.X - b.X);
    }

    /// <summary>Immutable 4-corner calibration and orientation settings for a real physical projector.</summary>
    public sealed class ProjectorWarpConfig
    {
        public const double MinCornerCoord = -0.25;
        public const double MaxCornerCoord = 1.25;
        public const double MinGain = 0.0;
        public const double MaxGain = 2.5;

        public WarpPoint BottomLeft { get; }
        public WarpPoint BottomRight { get; }
        public WarpPoint TopRight { get; }
        public WarpPoint TopLeft { get; }
        public bool FlipX { get; }
        public bool FlipY { get; }
        public int RotationQuarterTurns { get; }
        public double Gain { get; }

        public ProjectorWarpConfig(
            WarpPoint bottomLeft,
            WarpPoint bottomRight,
            WarpPoint topRight,
            WarpPoint topLeft,
            bool flipX = false,
            bool flipY = false,
            int rotationQuarterTurns = 0,
            double gain = 1.0)
        {
            BottomLeft = Clamp(bottomLeft);
            BottomRight = Clamp(bottomRight);
            TopRight = Clamp(topRight);
            TopLeft = Clamp(topLeft);
            FlipX = flipX;
            FlipY = flipY;
            RotationQuarterTurns = ((rotationQuarterTurns % 4) + 4) % 4;
            Gain = double.IsNaN(gain) || double.IsInfinity(gain)
                ? 1.0
                : Math.Max(MinGain, Math.Min(MaxGain, gain));
        }

        public static ProjectorWarpConfig FullScreen() =>
            new ProjectorWarpConfig(new WarpPoint(0, 0), new WarpPoint(1, 0), new WarpPoint(1, 1), new WarpPoint(0, 1));

        /// <summary>Centers an unstretched 1:1 square inside a display of the given pixel aspect ratio.</summary>
        public static ProjectorWarpConfig CenteredSquare(double displayWidth, double displayHeight, double marginFraction = 0.05)
        {
            if (displayWidth <= 0 || displayHeight <= 0 || double.IsNaN(displayWidth) || double.IsNaN(displayHeight))
                return FullScreen();
            double margin = Math.Max(0.0, Math.Min(0.4, marginFraction));
            double span = 1.0 - 2.0 * margin;
            double widthFrac, heightFrac;
            if (displayWidth >= displayHeight)
            {
                heightFrac = span;
                widthFrac = span * (displayHeight / displayWidth);
            }
            else
            {
                widthFrac = span;
                heightFrac = span * (displayWidth / displayHeight);
            }
            double x0 = 0.5 - widthFrac * 0.5;
            double x1 = 0.5 + widthFrac * 0.5;
            double y0 = 0.5 - heightFrac * 0.5;
            double y1 = 0.5 + heightFrac * 0.5;
            return new ProjectorWarpConfig(
                new WarpPoint(x0, y0), new WarpPoint(x1, y0), new WarpPoint(x1, y1), new WarpPoint(x0, y1));
        }

        public bool IsValid => Homography3x3.TryUnitSquareToQuad(BottomLeft, BottomRight, TopRight, TopLeft, out _);

        public WarpPoint GetCorner(WarpCorner corner)
        {
            switch (corner)
            {
                case WarpCorner.BottomLeft: return BottomLeft;
                case WarpCorner.BottomRight: return BottomRight;
                case WarpCorner.TopRight: return TopRight;
                case WarpCorner.TopLeft: return TopLeft;
                default: throw new ArgumentOutOfRangeException(nameof(corner));
            }
        }

        public bool TryWithCorner(WarpCorner corner, WarpPoint position, out ProjectorWarpConfig updated)
        {
            WarpPoint clamped = Clamp(position);
            WarpPoint bl = corner == WarpCorner.BottomLeft ? clamped : BottomLeft;
            WarpPoint br = corner == WarpCorner.BottomRight ? clamped : BottomRight;
            WarpPoint tr = corner == WarpCorner.TopRight ? clamped : TopRight;
            WarpPoint tl = corner == WarpCorner.TopLeft ? clamped : TopLeft;
            if (!Homography3x3.TryUnitSquareToQuad(bl, br, tr, tl, out _))
            {
                updated = this;
                return false;
            }
            updated = new ProjectorWarpConfig(bl, br, tr, tl, FlipX, FlipY, RotationQuarterTurns, Gain);
            return true;
        }

        public bool TryNudgeCorner(WarpCorner corner, double dx, double dy, out ProjectorWarpConfig updated)
        {
            WarpPoint current = GetCorner(corner);
            return TryWithCorner(corner, new WarpPoint(current.X + dx, current.Y + dy), out updated);
        }

        public ProjectorWarpConfig WithOrientation(bool flipX, bool flipY, int rotationQuarterTurns) =>
            new ProjectorWarpConfig(BottomLeft, BottomRight, TopRight, TopLeft, flipX, flipY, rotationQuarterTurns, Gain);

        public ProjectorWarpConfig WithGain(double gain) =>
            new ProjectorWarpConfig(BottomLeft, BottomRight, TopRight, TopLeft, FlipX, FlipY, RotationQuarterTurns, gain);

        public bool TryBuildTransforms(out Homography3x3 screenToBoard, out Homography3x3 boardToSourceUv)
        {
            boardToSourceUv = Homography3x3.CreateUvOrientation(FlipX, FlipY, RotationQuarterTurns);
            if (!Homography3x3.TryUnitSquareToQuad(BottomLeft, BottomRight, TopRight, TopLeft, out Homography3x3 forward))
            {
                screenToBoard = Homography3x3.Identity;
                return false;
            }
            return forward.TryInvert(out screenToBoard);
        }

        public bool TryPickNearestCorner(WarpPoint point, double maxDistance, out WarpCorner corner)
        {
            corner = WarpCorner.BottomLeft;
            if (!point.IsFinite || maxDistance < 0) return false;
            double best = maxDistance;
            bool found = false;
            for (int i = 0; i < 4; i++)
            {
                WarpCorner candidate = (WarpCorner)i;
                double d = point.DistanceTo(GetCorner(candidate));
                if (d <= best)
                {
                    best = d;
                    corner = candidate;
                    found = true;
                }
            }
            return found;
        }

        private static WarpPoint Clamp(WarpPoint p)
        {
            double x = double.IsNaN(p.X) || double.IsInfinity(p.X) ? 0 : Math.Max(MinCornerCoord, Math.Min(MaxCornerCoord, p.X));
            double y = double.IsNaN(p.Y) || double.IsInfinity(p.Y) ? 0 : Math.Max(MinCornerCoord, Math.Min(MaxCornerCoord, p.Y));
            return new WarpPoint(x, y);
        }
    }
}
