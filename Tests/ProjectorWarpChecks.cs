using System;
using Brick2Life.Application;

internal static class ProjectorWarpChecks
{
    public static void Run()
    {
        int passed = 0;
        void Check(bool condition, string message)
        {
            if (!condition) throw new Exception("ProjectorWarpChecks failed: " + message);
            passed++;
        }
        bool Near(double a, double b, double eps = 1e-9) => Math.Abs(a - b) <= eps;
        bool NearPoint(WarpPoint a, WarpPoint b, double eps = 1e-9) => Near(a.X, b.X, eps) && Near(a.Y, b.Y, eps);

        // 1. Identity / fullscreen unit square
        var full = ProjectorWarpConfig.FullScreen();
        Check(full.IsValid, "Fullscreen config must be valid.");
        Check(full.TryBuildTransforms(out Homography3x3 s2b, out Homography3x3 b2t), "Fullscreen transforms must build.");
        Check(s2b.TryTransform(new WarpPoint(0.25, 0.75), out WarpPoint p0) && NearPoint(p0, new WarpPoint(0.25, 0.75)),
            "Identity screenToBoard must preserve coordinates.");
        Check(b2t.TryTransform(new WarpPoint(0.25, 0.75), out WarpPoint t0) && NearPoint(t0, new WarpPoint(0.25, 0.75)),
            "Identity orientation must preserve coordinates.");

        Check(ProjectorMountPose.TryCreate(10, 8, 35, 360, out ProjectorMountPose mount) && mount.AzimuthDegrees == 0,
            "Mount measurements should accept a wrapped angle.");
        Check(!ProjectorMountPose.TryCreate(2, 0, 0, 0, out _) &&
            !ProjectorMountPose.TryCreate(50, -2, 0, 0, out _) &&
            !ProjectorMountPose.TryCreate(50, 0, 90, 0, out _) &&
            !ProjectorMountPose.TryCreate(50, 0, 0, double.NaN, out _),
            "Reject a lens at brick height, negative distance, and invalid angles.");
        var surfacePoint = new WarpPoint(0.30, 0.30);
        Check(mount.SurfaceToScreen(Homography3x3.Identity, Homography3x3.Identity, 0).TryTransform(surfacePoint, out WarpPoint floor) &&
            NearPoint(floor, surfacePoint), "Mount compensation must preserve the calibrated floor mapping.");
        Check(mount.SurfaceToScreen(Homography3x3.Identity, Homography3x3.Identity, 1).TryTransform(surfacePoint, out WarpPoint brickTop) &&
            NearPoint(brickTop, new WarpPoint(0.15, 0.25)), "A 2 cm top must follow the measured lens ray.");
        Check(ProjectorMountPose.TryCreate(10, 8, 35, 90, out ProjectorMountPose sideMount) &&
            sideMount.SurfaceToScreen(Homography3x3.Identity, Homography3x3.Identity, 1).TryTransform(surfacePoint, out WarpPoint sideTop) &&
            NearPoint(sideTop, new WarpPoint(0.25, 0.15)), "Rotating the measured offset must rotate the correction.");
        Check(ProjectorMountPose.TryCreate(10, 8, 35, 0, out ProjectorMountPose widerMount, 40) &&
            widerMount.SurfaceToScreen(Homography3x3.Identity, Homography3x3.Identity, 1).TryTransform(surfacePoint, out WarpPoint wideTop) &&
            NearPoint(wideTop, new WarpPoint(0.20, 0.25)), "Board width must scale horizontal measurements only.");
        var mirror = Homography3x3.CreateUvOrientation(true, false, 0);
        Check(mount.SurfaceToScreen(Homography3x3.Identity, mirror, 1).TryTransform(surfacePoint, out WarpPoint mirroredTop) &&
            NearPoint(mirroredTop, new WarpPoint(0.65, 0.25)), "Mirror must preserve the physical direction of the lens offset.");

        // 2. Arbitrary keystone trapezoid / perspective quad: exact corner roundtrip
        var bl = new WarpPoint(0.12, 0.08);
        var br = new WarpPoint(0.84, 0.14);
        var tr = new WarpPoint(0.92, 0.91);
        var tl = new WarpPoint(0.21, 0.82);
        Check(Homography3x3.TryUnitSquareToQuad(bl, br, tr, tl, out Homography3x3 forward), "Convex quad homography must succeed.");
        Check(forward.TryTransform(new WarpPoint(0, 0), out WarpPoint mbl) && NearPoint(mbl, bl), "BL corner mismatch.");
        Check(forward.TryTransform(new WarpPoint(1, 0), out WarpPoint mbr) && NearPoint(mbr, br), "BR corner mismatch.");
        Check(forward.TryTransform(new WarpPoint(1, 1), out WarpPoint mtr) && NearPoint(mtr, tr), "TR corner mismatch.");
        Check(forward.TryTransform(new WarpPoint(0, 1), out WarpPoint mtl) && NearPoint(mtl, tl), "TL corner mismatch.");

        // Inverse maps screen quad points back to unit board UV
        Check(forward.TryInvert(out Homography3x3 inv), "Convex quad homography must be invertible.");
        Check(inv.TryTransform(bl, out WarpPoint ibl) && NearPoint(ibl, new WarpPoint(0, 0)), "Inv BL mismatch.");
        Check(inv.TryTransform(br, out WarpPoint ibr) && NearPoint(ibr, new WarpPoint(1, 0)), "Inv BR mismatch.");
        Check(inv.TryTransform(tr, out WarpPoint itr) && NearPoint(itr, new WarpPoint(1, 1)), "Inv TR mismatch.");
        Check(inv.TryTransform(tl, out WarpPoint itl) && NearPoint(itl, new WarpPoint(0, 1)), "Inv TL mismatch.");

        // Roundtrip interior grid points (true projective mapping, no affine diagonal error)
        for (int gy = 1; gy < 10; gy++)
            for (int gx = 1; gx < 10; gx++)
            {
                var boardUv = new WarpPoint(gx / 10.0, gy / 10.0);
                Check(forward.TryTransform(boardUv, out WarpPoint screenPt), "Forward interior transform failed.");
                Check(inv.TryTransform(screenPt, out WarpPoint backUv) && NearPoint(backUv, boardUv, 1e-8),
                    $"Roundtrip failed at ({gx},{gy}): got {backUv}");
            }

        // Diagonals intersect at projective center (0.5, 0.5)
        Check(forward.TryTransform(new WarpPoint(0.5, 0.5), out WarpPoint center), "Center transform failed.");
        // Check center lies on both diagonals BL-TR and BR-TL
        double crossDiag1 = (tr.X - bl.X) * (center.Y - bl.Y) - (tr.Y - bl.Y) * (center.X - bl.X);
        double crossDiag2 = (tl.X - br.X) * (center.Y - br.Y) - (tl.Y - br.Y) * (center.X - br.X);
        Check(Math.Abs(crossDiag1) < 1e-9 && Math.Abs(crossDiag2) < 1e-9, "Projective center must lie on diagonal intersection.");

        // 3. Reject concave, bowtie (self-intersecting), collinear, and NaN quads
        Check(!Homography3x3.TryUnitSquareToQuad(
            new WarpPoint(0, 0), new WarpPoint(1, 0), new WarpPoint(0.2, 0.2), new WarpPoint(0, 1), out _),
            "Concave quad must be rejected.");
        Check(!Homography3x3.TryUnitSquareToQuad(
            new WarpPoint(0, 0), new WarpPoint(1, 1), new WarpPoint(1, 0), new WarpPoint(0, 1), out _),
            "Bowtie self-intersecting quad must be rejected.");
        Check(!Homography3x3.TryUnitSquareToQuad(
            new WarpPoint(0, 0), new WarpPoint(0.5, 0), new WarpPoint(1, 0), new WarpPoint(0, 1), out _),
            "Collinear quad must be rejected.");
        Check(!Homography3x3.TryUnitSquareToQuad(
            new WarpPoint(double.NaN, 0), new WarpPoint(1, 0), new WarpPoint(1, 1), new WarpPoint(0, 1), out _),
            "NaN quad must be rejected.");

        // 4. Centered 1:1 square on 16:9 (1920x1080) projector
        var centered = ProjectorWarpConfig.CenteredSquare(1920, 1080, 0.05);
        Check(centered.IsValid, "Centered 16:9 preset must be valid.");
        double pixelW = (centered.BottomRight.X - centered.BottomLeft.X) * 1920.0;
        double pixelH = (centered.TopLeft.Y - centered.BottomLeft.Y) * 1080.0;
        Check(Near(pixelW, pixelH, 1e-6), $"Centered square pixel dimensions should match: {pixelW} vs {pixelH}");
        Check(Near(pixelH, 1080.0 * 0.9, 1e-6), "Centered square height should respect 5% margin.");

        // 5. Orientation transforms (90 CW, 180, 270 CW, flips)
        Homography3x3 rot90 = Homography3x3.CreateUvOrientation(false, false, 1);
        Check(rot90.TryTransform(new WarpPoint(0, 1), out WarpPoint r90tl) && NearPoint(r90tl, new WarpPoint(0, 0)),
            "90 CW: display TL should sample source BL.");
        Check(rot90.TryTransform(new WarpPoint(1, 1), out WarpPoint r90tr) && NearPoint(r90tr, new WarpPoint(0, 1)),
            "90 CW: display TR should sample source TL.");
        Homography3x3 flipX = Homography3x3.CreateUvOrientation(true, false, 0);
        Check(flipX.TryTransform(new WarpPoint(0.2, 0.3), out WarpPoint fx) && NearPoint(fx, new WarpPoint(0.8, 0.3)),
            "FlipX should mirror U.");
        Homography3x3 flipY = Homography3x3.CreateUvOrientation(false, true, 0);
        Check(flipY.TryTransform(new WarpPoint(0.2, 0.3), out WarpPoint fy) && NearPoint(fy, new WarpPoint(0.2, 0.7)),
            "FlipY should mirror V.");

        // 6. Config nudge, rejection of invalid corner move, and nearest corner picking
        Check(centered.TryNudgeCorner(WarpCorner.TopRight, 0.02, -0.01, out ProjectorWarpConfig nudged), "Valid nudge must succeed.");
        Check(NearPoint(nudged.TopRight, new WarpPoint(centered.TopRight.X + 0.02, centered.TopRight.Y - 0.01)), "Nudged TR mismatch.");
        Check(!centered.TryWithCorner(WarpCorner.TopRight, new WarpPoint(0.1, 0.1), out ProjectorWarpConfig rejected),
            "Moving TR across diagonal must be rejected.");
        Check(ReferenceEquals(rejected, centered), "Rejected move must preserve previous config.");
        Check(centered.TryPickNearestCorner(new WarpPoint(centered.TopLeft.X + 0.01, centered.TopLeft.Y - 0.01), 0.05, out WarpCorner picked)
            && picked == WarpCorner.TopLeft, "Nearest corner pick should find TopLeft.");
        Check(!centered.TryPickNearestCorner(new WarpPoint(0.5, 0.5), 0.05, out _), "Center point should not match any corner within 0.05.");

        // Physical calibration measures the same plane from two different image spaces.
        var cameraCorners = new[]
        {
            new WarpPoint(0.19, 0.83), new WarpPoint(0.78, 0.90),
            new WarpPoint(0.85, 0.21), new WarpPoint(0.17, 0.11)
        };
        Check(Homography3x3.TryUnitSquareToQuad(cameraCorners[0], cameraCorners[1], cameraCorners[2], cameraCorners[3],
            out Homography3x3 boardToCamera), "Top-left camera coordinates must fit with inverted vertical orientation.");
        var cameraProbes = new WarpPoint[ProjectorBoardAlignment.BoardProbes.Count];
        var screenProbes = new WarpPoint[cameraProbes.Length];
        for (int i = 0; i < cameraProbes.Length; i++)
        {
            WarpPoint boardPoint = ProjectorBoardAlignment.BoardProbes[i];
            Check(boardToCamera.TryTransform(boardPoint, out cameraProbes[i]) &&
                forward.TryTransform(boardPoint, out _), "Both devices must see a board probe.");
            forward.TryTransform(boardPoint, out WarpPoint screenPoint);
            const int bands = ProjectorBoardAlignment.BandCount;
            int x = (int)(screenPoint.X * bands), y = (int)(screenPoint.Y * bands);
            var brightness = new int[ProjectorBoardAlignment.PatternCount];
            for (int pattern = 0; pattern < brightness.Length; pattern++)
                brightness[pattern] = ProjectorBoardAlignment.IsWhite(pattern, x, y) ? 200 : 40;
            Check(ProjectorBoardAlignment.TryDecode(brightness, out screenProbes[i]) &&
                NearPoint(screenProbes[i], new WarpPoint((x + 0.5) / bands, (y + 0.5) / bands),
                    1e-9), "Gray code must decode the projected band center.");
            brightness[3] = brightness[2];
            Check(!ProjectorBoardAlignment.TryDecode(brightness, out _), "Ambiguous stripe pair must be rejected.");
        }
        Check(ProjectorBoardAlignment.TryFit(cameraCorners, cameraProbes, screenProbes, 1.25, out ProjectorWarpConfig autoConfig),
            "Camera-assisted alignment should fit the known projector quad.");
        Check(NearPoint(autoConfig.BottomLeft, bl, 0.005) && NearPoint(autoConfig.BottomRight, br, 0.005) &&
            NearPoint(autoConfig.TopRight, tr, 0.005) && NearPoint(autoConfig.TopLeft, tl, 0.005) &&
            Near(autoConfig.Gain, 1.25), "Recovered corners must preserve board orientation and brightness.");
        var outside = (WarpPoint[])cameraCorners.Clone();
        outside[0] = new WarpPoint(-0.4, 0.99);
        Check(!ProjectorBoardAlignment.TryFit(outside, cameraProbes, screenProbes, 1, out _),
            "An uncovered board corner must be rejected.");
        screenProbes[4] = new WarpPoint(0.8, 0.8);
        Check(!ProjectorBoardAlignment.TryFit(cameraCorners, cameraProbes, screenProbes, 1, out _),
            "The independent center must reject a mismatched capture.");
        Check(!ProjectorBoardAlignment.TryDecode(new int[ProjectorBoardAlignment.PatternCount], out _),
            "A dark or uncovered sample must not decode.");

        Check(ProjectorBoardAlignment.EvaluateWhiteReference(0.36, 1, 1) == WhiteReferenceStatus.Waiting,
            "An early frame still showing the black reference must not abort alignment.");
        Check(ProjectorBoardAlignment.EvaluateWhiteReference(0.56, 3, 34) == WhiteReferenceStatus.Sufficient,
            "Later fresh frames must allow alignment to continue once all probes see the white image.");
        Check(ProjectorBoardAlignment.EvaluateWhiteReference(1.60, 18, 2) == WhiteReferenceStatus.Insufficient,
            "A persistently unlit probe must still stop calibration.");
        var dimReference = new int[ProjectorBoardAlignment.PatternCount];
        for (int pattern = 0; pattern < dimReference.Length; pattern++)
            dimReference[pattern] = ProjectorBoardAlignment.IsWhite(pattern, 85, 147) ? 130 : 115;
        Check(ProjectorBoardAlignment.TryDecode(dimReference, out WarpPoint dimScreen) &&
            NearPoint(dimScreen, new WarpPoint(85.5 / 256, 147.5 / 256)),
            "A modest but consistent response must decode.");

        Console.WriteLine($"ProjectorWarpChecks: {passed} assertions passed.");
    }
}
