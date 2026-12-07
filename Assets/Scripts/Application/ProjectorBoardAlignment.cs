using System;
using System.Collections.Generic;

namespace Brick2Life.Application
{
    public enum WhiteReferenceStatus { Waiting, Sufficient, Insufficient }

    public static class ProjectorBoardAlignment
    {
        private const int BitsPerAxis = 8;
        public const int BandCount = 1 << BitsPerAxis;
        public const int PatternCount = 2 + 4 * BitsPerAxis;
        public const int MinimumContrast = 12;
        public const int CaptureFrameCount = 3;
        private const double WhiteReferenceTimeout = 1.6;

        private static readonly IReadOnlyList<WarpPoint> ProbeLocations = Array.AsReadOnly(new[]
        {
            new WarpPoint(0.08, 0.08), new WarpPoint(0.92, 0.08),
            new WarpPoint(0.92, 0.92), new WarpPoint(0.08, 0.92),
            new WarpPoint(0.5, 0.5)
        });

        // Board coordinates start at the bottom left.
        public static IReadOnlyList<WarpPoint> BoardProbes => ProbeLocations;

        public static WhiteReferenceStatus EvaluateWhiteReference(double elapsed, int capturedFrames, int weakestContrast)
        {
            if (capturedFrames >= CaptureFrameCount && weakestContrast >= MinimumContrast)
                return WhiteReferenceStatus.Sufficient;
            return elapsed >= WhiteReferenceTimeout ? WhiteReferenceStatus.Insufficient : WhiteReferenceStatus.Waiting;
        }

        public static bool IsWhite(int pattern, int xBand, int yBand)
        {
            if (pattern < 2) return pattern == 1;
            int step = (pattern - 2) / 2;
            int band = step < BitsPerAxis ? xBand : yBand;
            int gray = band ^ (band >> 1);
            int bit = BitsPerAxis - 1 - step % BitsPerAxis;
            return ((gray >> bit) & 1) == ((pattern & 1) == 0 ? 1 : 0);
        }

        public static bool TryDecode(int[] brightness, out WarpPoint screen)
        {
            screen = default;
            if (brightness == null || brightness.Length != PatternCount) return false;
            int range = brightness[1] - brightness[0];
            if (range < MinimumContrast) return false;

            int threshold = Math.Max(6, range / 8);
            if (!TryDecodeAxis(brightness, 2, threshold, out int x) ||
                !TryDecodeAxis(brightness, 2 + 2 * BitsPerAxis, threshold, out int y)) return false;
            screen = new WarpPoint((x + 0.5) / BandCount, (y + 0.5) / BandCount);
            return true;
        }

        private static bool TryDecodeAxis(int[] brightness, int first, int threshold, out int band)
        {
            band = 0;
            int binaryBit = 0;
            for (int bit = 0; bit < BitsPerAxis; bit++)
            {
                int index = first + 2 * bit;
                int difference = brightness[index] - brightness[index + 1];
                if (Math.Abs(difference) < threshold) return false;
                if (difference > 0) binaryBit ^= 1;
                band = (band << 1) | binaryBit;
            }
            return true;
        }

        // The first four probes are BL, BR, TR, TL. The fifth checks the mapping independently.
        public static bool TryFit(WarpPoint[] cameraCorners, WarpPoint[] cameraProbes,
            WarpPoint[] screenProbes, double gain, out ProjectorWarpConfig config)
        {
            config = null;
            if (cameraCorners?.Length != 4 || cameraProbes?.Length != BoardProbes.Count ||
                screenProbes?.Length != BoardProbes.Count ||
                !Homography3x3.TryUnitSquareToQuad(cameraProbes[0], cameraProbes[1], cameraProbes[2], cameraProbes[3],
                    out Homography3x3 probeToCamera) ||
                !Homography3x3.TryUnitSquareToQuad(screenProbes[0], screenProbes[1], screenProbes[2], screenProbes[3],
                    out Homography3x3 probeToScreen) ||
                !probeToCamera.TryInvert(out Homography3x3 cameraToProbe)) return false;

            Homography3x3 cameraToScreen = probeToScreen.Multiply(cameraToProbe);
            const double tolerance = 3.0 / BandCount;
            if (!cameraToScreen.TryTransform(cameraProbes[4], out WarpPoint center) ||
                !screenProbes[4].IsFinite || center.DistanceTo(screenProbes[4]) > tolerance) return false;

            var corners = new WarpPoint[4];
            for (int i = 0; i < corners.Length; i++)
            {
                if (!cameraToScreen.TryTransform(cameraCorners[i], out WarpPoint point) ||
                    point.X < -tolerance || point.Y < -tolerance ||
                    point.X > 1 + tolerance || point.Y > 1 + tolerance) return false;
                corners[i] = new WarpPoint(Math.Clamp(point.X, 0, 1), Math.Clamp(point.Y, 0, 1));
            }
            var candidate = new ProjectorWarpConfig(corners[0], corners[1], corners[2], corners[3], gain: gain);
            if (!candidate.IsValid) return false;
            config = candidate;
            return true;
        }
    }
}
