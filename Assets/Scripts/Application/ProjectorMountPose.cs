using System;
using Brick2Life.Core;

namespace Brick2Life.Application
{
    /// <summary>Physical lens position relative to the calibrated board and downward optical axis.</summary>
    public sealed class ProjectorMountPose
    {
        public const double BrickSizeCm = 2;
        public const double DefaultBoardWidthCm = BoardDefinition.Size * BrickSizeCm;
        private const double Radians = Math.PI / 180;

        public double HeightCm { get; }
        public double HorizontalCm { get; }
        public double TiltDegrees { get; }
        public double AzimuthDegrees { get; }
        public double BoardWidthCm { get; }
        public WarpPoint LensDirection { get; }

        private ProjectorMountPose(double heightCm, double horizontalCm, double tiltDegrees, double azimuthDegrees, double boardWidthCm)
        {
            HeightCm = heightCm;
            HorizontalCm = horizontalCm;
            TiltDegrees = tiltDegrees;
            AzimuthDegrees = azimuthDegrees;
            BoardWidthCm = boardWidthCm;
            LensDirection = new WarpPoint(Math.Cos(azimuthDegrees * Radians), Math.Sin(azimuthDegrees * Radians));
        }

        public static bool TryCreate(double heightCm, double horizontalCm, double tiltDegrees, double azimuthDegrees,
            out ProjectorMountPose pose, double boardWidthCm = DefaultBoardWidthCm)
        {
            pose = null;
            if (!IsFinite(heightCm) || heightCm <= BrickSizeCm || !IsFinite(horizontalCm) || horizontalCm < 0 ||
                !IsFinite(tiltDegrees) || tiltDegrees < 0 || tiltDegrees >= 90 || !IsFinite(azimuthDegrees) ||
                !IsFinite(boardWidthCm) || boardWidthCm <= 0)
                return false;

            double azimuth = azimuthDegrees % 360;
            if (azimuth < 0) azimuth += 360;
            pose = new ProjectorMountPose(heightCm, horizontalCm, tiltDegrees, azimuth, boardWidthCm);
            return true;
        }

        public double AxisDistanceFromCenterCm => Math.Abs(HorizontalCm - HeightCm * Math.Tan(TiltDegrees * Radians));

        /// <summary>Lifts a calibrated board-plane map to a parallel surface at the given height in brick units.</summary>
        public Homography3x3 SurfaceToScreen(Homography3x3 boardToScreen, Homography3x3 sourceToBoard, double height)
        {
            double ratio = height * BrickSizeCm / HeightCm;
            double offset = HorizontalCm / BoardWidthCm;
            double lensX = 0.5 + LensDirection.X * offset;
            double lensY = 0.5 + LensDirection.Y * offset;
            // Intersect the lens-to-surface ray with the board in homogeneous coordinates.
            var surfaceToBoard = new Homography3x3(1, 0, -lensX * ratio, 0, 1, -lensY * ratio, 0, 0, 1 - ratio);
            return boardToScreen.Multiply(surfaceToBoard).Multiply(sourceToBoard);
        }

        private static bool IsFinite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
    }
}
