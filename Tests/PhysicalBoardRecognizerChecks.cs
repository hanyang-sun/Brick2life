using System;
using System.Linq;
using Brick2Life.Core;
using Brick2Life.Vision;

internal static class PhysicalBoardRecognizerChecks
{
    private static readonly DateTimeOffset When = new DateTimeOffset(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);

    public static void Run()
    {
        int assertions = 0;
        void Check(bool condition, string message)
        {
            assertions++;
            if (!condition) throw new Exception(message);
        }

        CheckLabChromaticity(Check);
        CheckSpatialVignettingAndProjectorSpot(Check);
        CheckStrongColoredProjectionCompensation(Check);
        CheckDynamicProjectorAndAmbientShadows(Check);
        CheckTwoPlaneHeightParallaxAndClipping(Check);
        CheckUniformFallbackBeforePhotometricScan(Check);
        CheckIsolatedWhiteHotspotTolerance(Check);
        CheckDarkBoardBrightAndDimBricks(Check);
        CheckContaminatedEmptyScanAutoRepair(Check);
        CheckRedBrickNeighborShadowsAndBounce(Check);
        CheckProjectionLatencyBlurAndClippedEffects(Check);
        CheckProjectionTimeline(Check);
        CheckObservationFilterTemporalStability(Check);
        CheckGlossyBrickUnderBrightRingAndRedBounce(Check);
        CheckStationaryBrickProjectionLoop(Check);
        Console.WriteLine($"PHYSICAL_BOARD_RECOGNIZER_CHECKS_PASSED: {assertions} assertions.");
    }

    private static BoardDefinition Board() => new BoardDefinition("board-10", new[] { "red", "green" });

    private static VisionCalibration Calibration() => new VisionCalibration(
        "phys-cal",
        new RgbColor(135, 138, 140),
        new[] { new ColorSwatch("red", new RgbColor(175, 42, 40)), new ColorSwatch("green", new RgbColor(45, 165, 58)) },
        surfaceY: 0,
        inset: 0.32,
        samplesPerAxis: 3,
        backgroundCalibrated: true,
        brickColorTolerance: 0.55);

    private static byte Encode(double linear, double gamma = 2.2)
    {
        double clamped = Math.Max(0, Math.Min(1, linear));
        return (byte)Math.Round(Math.Pow(clamped, 1.0 / gamma) * 255.0);
    }

    private static RgbColor Encode(LinearRgb linear, double gamma = 2.2) =>
        new RgbColor(Encode(linear.R, gamma), Encode(linear.G, gamma), Encode(linear.B, gamma));

    private static void CheckLabChromaticity(Action<bool, string> check)
    {
        LabColor neutral = LabColor.FromLinearRgb(new LinearRgb(1, 1, 1));
        LabColor red = LabColor.FromLinearRgb(LabColor.NormalizeChromaticity(new LinearRgb(0.8, 0.12, 0.12)));
        LabColor green = LabColor.FromLinearRgb(LabColor.NormalizeChromaticity(new LinearRgb(0.15, 0.75, 0.18)));
        check(neutral.Chroma < 0.5, "Neutral white must sit near zero Lab chroma.");
        check(red.A > 50 && green.A < -50, "Red and green must separate strongly on Lab a* axis.");
        check(red.ChromaticityDistanceTo(green) > 100, "Opponent Lab distance between red and green must stay large.");
    }

    private static void CheckSpatialVignettingAndProjectorSpot(Action<bool, string> check)
    {
        BoardDefinition board = Board();
        VisionCalibration cal = Calibration();
        var tableBlack = new RgbColor[100];
        var tableWhite = new RgbColor[100];
        // Simulate severe spatial falloff + camera-mount shadow at cell 44 (dim ambient, near-zero projector gain)
        // and bright hotspot at center cell 55.
        for (int i = 0; i < 100; i++)
        {
            int x = i % 10, y = i / 10;
            double dx = (x - 4.5) / 4.5, dy = (y - 4.5) / 4.5;
            double radial = Math.Max(0.32, 1.0 - 0.52 * (dx * dx + dy * dy) / 2.0);
            double amb = i == 44 ? 0.08 : 0.22 * radial;
            double proj = i == 44 ? 0.015 : 0.50 * radial;
            tableBlack[i] = Encode(new LinearRgb(amb, amb, amb));
            tableWhite[i] = Encode(new LinearRgb(amb + proj, amb + proj, amb + proj));
        }

        // Swatches picked at cell 0 under ambient (projector black)
        LinearRgb b0 = SpatialPhotometricProfile.Decode(tableBlack[0], 2.2);
        var redRel = new LinearRgb(1.75, 0.22, 0.20);
        var greenRel = new LinearRgb(0.24, 1.65, 0.28);
        var swatches = new[]
        {
            new ColorSwatch("red", Encode(new LinearRgb(b0.R * redRel.R, b0.G * redRel.G, b0.B * redRel.B))),
            new ColorSwatch("green", Encode(new LinearRgb(b0.R * greenRel.R, b0.G * greenRel.G, b0.B * greenRel.B)))
        };

        SpatialPhotometricProfile profile = SpatialPhotometricProfile.Fit(
            cal.CalibrationId, new LinearRgb(0, 0, 0), tableBlack, tableWhite, swatches, new[] { 0, 0 });

        var samples = new GridSample[100][];
        var pr = new double[100][];
        var pg = new double[100][];
        var pb = new double[100][];
        var image = new RgbImage(100, 100, new byte[100 * 100 * 3]);
        for (int cell = 0; cell < 100; cell++)
        {
            samples[cell] = new GridSample[1];
            pr[cell] = new[] { 0.35 };
            pg[cell] = new[] { 0.20 };
            pb[cell] = new[] { 0.80 };
            samples[cell][0] = new GridSample(cell % 10, cell / 10, cell % 10 * 10 + 5, cell / 10 * 10 + 5, true);
            profile.GetCellIllumination(cell, pr[cell][0], pg[cell][0], pb[cell][0], out _, out _, out LinearRgb total);
            LinearRgb rho = cell == 9 ? redRel : cell == 44 ? greenRel : new LinearRgb(1, 1, 1);
            RgbColor pixel = Encode(new LinearRgb(rho.R * total.R, rho.G * total.G, rho.B * total.B));
            image.SetPixel((int)samples[cell][0].PixelX, (int)samples[cell][0].PixelY, pixel.R, pixel.G, pixel.B);
        }

        var projection = CellProjection.FromSamples(pr, pg, pb);
        FrameObservation obs = PhysicalBoardRecognizer.Recognize(
            board, image, samples, samples, cal, profile, projection, projection, "f1", "s1", 1, When);
        check(obs.Accepted, "Frame should be accepted.");
        check(obs.Cells[9].State.ColorId == "red", "Corner vignetting red brick failed: " + obs.Cells[9].State.Occupancy + " " + obs.Cells[9].Reason);
        check(obs.Cells[44].State.ColorId == "green", "Camera-shadow-spot green brick failed: " + obs.Cells[44].State.Occupancy + " " + obs.Cells[44].Reason);
        check(obs.Cells.Where((c, idx) => idx != 9 && idx != 44).All(c => c.State.Occupancy == Occupancy.Empty),
            "Spatial vignetting caused false occupancy on empty table.");
    }

    private static void CheckStrongColoredProjectionCompensation(Action<bool, string> check)
    {
        BoardDefinition board = Board();
        VisionCalibration cal = Calibration();
        var tableBlack = Enumerable.Repeat(Encode(new LinearRgb(0.16, 0.16, 0.16)), 100).ToArray();
        var tableWhite = Enumerable.Repeat(Encode(new LinearRgb(0.68, 0.68, 0.68)), 100).ToArray();
        var redRel = new LinearRgb(1.75, 0.22, 0.20);
        var greenRel = new LinearRgb(0.24, 1.65, 0.28);
        var swatches = new[]
        {
            new ColorSwatch("red", Encode(new LinearRgb(0.16 * redRel.R, 0.16 * redRel.G, 0.16 * redRel.B))),
            new ColorSwatch("green", Encode(new LinearRgb(0.16 * greenRel.R, 0.16 * greenRel.G, 0.16 * greenRel.B)))
        };
        SpatialPhotometricProfile profile = SpatialPhotometricProfile.Fit(
            cal.CalibrationId, new LinearRgb(0, 0, 0), tableBlack, tableWhite, swatches);

        var samples = new GridSample[100][];
        var pr = new double[100][];
        var pg = new double[100][];
        var pb = new double[100][];
        var image = new RgbImage(100, 100, new byte[100 * 100 * 3]);

        // Put strong adversarial projection colors: green light on red brick (1,0), red light on green brick (2,0),
        // saturated blue/red/green patterns on empty cells.
        for (int cell = 0; cell < 100; cell++)
        {
            samples[cell] = new GridSample[1];
            samples[cell][0] = new GridSample(cell % 10, cell / 10, cell % 10 * 10 + 5, cell / 10 * 10 + 5, true);
            pr[cell] = new[] { cell == 2 ? 0.90 : cell == 5 ? 0.85 : 0.10 };
            pg[cell] = new[] { cell == 1 ? 0.90 : cell == 6 ? 0.85 : 0.10 };
            pb[cell] = new[] { cell == 7 ? 0.95 : 0.15 };

            profile.GetCellIllumination(cell, pr[cell][0], pg[cell][0], pb[cell][0], out _, out _, out LinearRgb total);
            LinearRgb rho = cell == 1 ? redRel : cell == 2 ? greenRel : new LinearRgb(1, 1, 1);
            RgbColor pixel = Encode(new LinearRgb(rho.R * total.R, rho.G * total.G, rho.B * total.B));
            image.SetPixel((int)samples[cell][0].PixelX, (int)samples[cell][0].PixelY, pixel.R, pixel.G, pixel.B);
        }

        var projection = CellProjection.FromSamples(pr, pg, pb);
        FrameObservation obs = PhysicalBoardRecognizer.Recognize(
            board, image, samples, samples, cal, profile, projection, projection, "f2", "s1", 2, When);
        check(obs.Cells[1].State.ColorId == "red", "Red brick under strong green projection failed.");
        check(obs.Cells[2].State.ColorId == "green", "Green brick under strong red projection failed.");
        check(obs.Cells[5].State.Occupancy == Occupancy.Empty && obs.Cells[6].State.Occupancy == Occupancy.Empty &&
            obs.Cells[7].State.Occupancy == Occupancy.Empty, "Colored projection painted empty table cells.");
    }

    private static void CheckDynamicProjectorAndAmbientShadows(Action<bool, string> check)
    {
        BoardDefinition board = Board();
        VisionCalibration cal = Calibration();
        var tableBlack = Enumerable.Repeat(Encode(new LinearRgb(0.20, 0.20, 0.20)), 100).ToArray();
        var tableWhite = Enumerable.Repeat(Encode(new LinearRgb(0.75, 0.75, 0.75)), 100).ToArray();
        var redRel = new LinearRgb(1.65, 0.22, 0.20);
        var greenRel = new LinearRgb(0.22, 1.55, 0.26);
        var swatches = new[]
        {
            new ColorSwatch("red", Encode(new LinearRgb(0.20 * redRel.R, 0.20 * redRel.G, 0.20 * redRel.B))),
            new ColorSwatch("green", Encode(new LinearRgb(0.20 * greenRel.R, 0.20 * greenRel.G, 0.20 * greenRel.B)))
        };
        SpatialPhotometricProfile profile = SpatialPhotometricProfile.Fit(
            cal.CalibrationId, new LinearRgb(0, 0, 0), tableBlack, tableWhite, swatches);

        var samples = new GridSample[100][];
        var pr = new double[100][];
        var pg = new double[100][];
        var pb = new double[100][];
        var image = new RgbImage(100, 100, new byte[100 * 100 * 3]);

        for (int cell = 0; cell < 100; cell++)
        {
            samples[cell] = new GridSample[1];
            samples[cell][0] = new GridSample(cell % 10, cell / 10, cell % 10 * 10 + 5, cell / 10 * 10 + 5, true);
            pr[cell] = new[] { cell == 10 ? 0.90 : cell == 12 ? 0.05 : 0.15 };
            pg[cell] = new[] { cell == 11 ? 0.90 : cell == 12 ? 0.85 : 0.15 };
            pb[cell] = new[] { cell == 13 ? 0.90 : 0.15 };
            profile.GetCellIllumination(cell, pr[cell][0], pg[cell][0], pb[cell][0], out LinearRgb amb, out LinearRgb proj, out _);

            RgbColor pixel;
            if (cell == 10 || cell == 11)
            {
                // Empty cell where adjacent brick blocks the projector beam (s_proj = 0, only ambient remains)
                pixel = Encode(new LinearRgb(amb.R * 0.85, amb.G * 0.85, amb.B * 0.85));
            }
            else if (cell == 12)
            {
                // Red brick sitting in a projector shadow + 55% ambient shadow
                pixel = Encode(new LinearRgb(redRel.R * amb.R * 0.45, redRel.G * amb.G * 0.45, redRel.B * amb.B * 0.45));
            }
            else if (cell == 13)
            {
                // Empty cell in partial ambient shadow (40% ambient, 60% projected)
                pixel = Encode(new LinearRgb(0.4 * amb.R + 0.6 * proj.R, 0.4 * amb.G + 0.6 * proj.G, 0.4 * amb.B + 0.6 * proj.B));
            }
            else
            {
                pixel = Encode(new LinearRgb(amb.R + proj.R, amb.G + proj.G, amb.B + proj.B));
            }
            image.SetPixel((int)samples[cell][0].PixelX, (int)samples[cell][0].PixelY, pixel.R, pixel.G, pixel.B);
        }

        var projection = CellProjection.FromSamples(pr, pg, pb);
        FrameObservation obs = PhysicalBoardRecognizer.Recognize(
            board, image, samples, samples, cal, profile, projection, projection, "f3", "s1", 3, When);
        check(obs.Cells[10].State.Occupancy == Occupancy.Empty, "Shadowed empty cell under red projector command was not empty: " + obs.Cells[10].State.Occupancy + " " + obs.Cells[10].State.ColorId);
        check(obs.Cells[11].State.Occupancy == Occupancy.Empty, "Shadowed empty cell under green projector command was not empty: " + obs.Cells[11].State.Occupancy + " " + obs.Cells[11].State.ColorId);
        check(obs.Cells[12].State.ColorId == "red", "Shadowed red brick under green projection failed: " + obs.Cells[12].State.Occupancy + " " + obs.Cells[12].Reason);
        check(obs.Cells[13].State.Occupancy == Occupancy.Empty, "Partially shadowed empty cell failed.");
    }

    private static void CheckTwoPlaneHeightParallaxAndClipping(Action<bool, string> check)
    {
        BoardDefinition board = Board();
        VisionCalibration cal = Calibration();
        var tableBlack = Enumerable.Repeat(Encode(new LinearRgb(0.18, 0.18, 0.18)), 100).ToArray();
        var tableWhite = Enumerable.Repeat(Encode(new LinearRgb(0.70, 0.70, 0.70)), 100).ToArray();
        var redRel = new LinearRgb(1.7, 0.2, 0.2);
        var greenRel = new LinearRgb(0.2, 1.6, 0.25);
        var swatches = new[]
        {
            new ColorSwatch("red", Encode(new LinearRgb(0.18 * redRel.R, 0.18 * redRel.G, 0.18 * redRel.B))),
            new ColorSwatch("green", Encode(new LinearRgb(0.18 * greenRel.R, 0.18 * greenRel.G, 0.18 * greenRel.B)))
        };
        SpatialPhotometricProfile profile = SpatialPhotometricProfile.Fit(
            cal.CalibrationId, new LinearRgb(0, 0, 0), tableBlack, tableWhite, swatches);

        var floorSamples = new GridSample[100][];
        var topSamples = new GridSample[100][];
        var image = new RgbImage(200, 200, new byte[200 * 200 * 3]);
        for (int cell = 0; cell < 100; cell++)
        {
            int fx = cell % 10 * 20 + 10;
            int fy = cell / 10 * 20 + 10;
            // Top sample shifted by +4 px due to brick height parallax at corner
            int tx = fx + 4;
            int ty = fy + 4;
            floorSamples[cell] = new[] { new GridSample(cell % 10, cell / 10, fx, fy, true) };
            topSamples[cell] = new[] { new GridSample(cell % 10, cell / 10, tx, ty, true) };

            // Default empty table everywhere
            RgbColor emptyPx = tableBlack[cell];
            image.SetPixel(fx, fy, emptyPx.R, emptyPx.G, emptyPx.B);
            image.SetPixel(tx, ty, emptyPx.R, emptyPx.G, emptyPx.B);
        }

        // At cell 0: floor pixel (fx, fy) sees shadow/empty, while shifted top pixel (tx, ty) hits red brick top!
        RgbColor redPx = Encode(new LinearRgb(0.18 * redRel.R, 0.18 * redRel.G, 0.18 * redRel.B));
        image.SetPixel((int)topSamples[0][0].PixelX, (int)topSamples[0][0].PixelY, redPx.R, redPx.G, redPx.B);

        // At cell 5: clipped white overexposure
        image.SetPixel((int)topSamples[5][0].PixelX, (int)topSamples[5][0].PixelY, 255, 255, 255);
        image.SetPixel((int)floorSamples[5][0].PixelX, (int)floorSamples[5][0].PixelY, 255, 255, 255);

        FrameObservation obs = PhysicalBoardRecognizer.Recognize(
            board, image, floorSamples, topSamples, cal, profile, null, null, "f4", "s1", 4, When);
        check(obs.Cells[0].State.ColorId == "red", "Height-lifted top sample should detect brick even if floor sample missed it.");
        check(obs.Cells[5].State.Occupancy == Occupancy.Unknown && obs.Cells[5].Reason == "投影过曝。",
            "Overexposed cell must stay Unknown with clipping reason.");
    }

    private static void CheckUniformFallbackBeforePhotometricScan(Action<bool, string> check)
    {
        BoardDefinition board = Board();
        VisionCalibration cal = Calibration();
        SpatialPhotometricProfile fallback = SpatialPhotometricProfile.FromUniformBackground(
            cal.CalibrationId, board.CellCount, cal.Background, cal.Colors);

        var samples = new GridSample[100][];
        var image = new RgbImage(100, 100, new byte[100 * 100 * 3]);
        for (int cell = 0; cell < 100; cell++)
        {
            samples[cell] = new[] { new GridSample(cell % 10, cell / 10, cell % 10 * 10 + 5, cell / 10 * 10 + 5, true) };
            RgbColor color = cell == 3 ? new RgbColor(110, 32, 30) // shadowed red brick
                : cell == 4 ? new RgbColor(30, 100, 38) // shadowed green brick
                : new RgbColor(80, 82, 84); // shadowed empty table
            image.SetPixel((int)samples[cell][0].PixelX, (int)samples[cell][0].PixelY, color.R, color.G, color.B);
        }

        FrameObservation obs = PhysicalBoardRecognizer.Recognize(
            board, image, samples, samples, cal, fallback, null, null, "f5", "s1", 5, When);
        check(obs.Cells[3].State.ColorId == "red" && obs.Cells[4].State.ColorId == "green",
            "Uniform Lab fallback must recognize shadowed bricks before photometric scan.");
        check(obs.Cells[0].State.Occupancy == Occupancy.Empty,
            "Uniform Lab fallback must keep shadowed neutral board empty.");
    }

    private static void CheckIsolatedWhiteHotspotTolerance(Action<bool, string> check)
    {
        VisionCalibration cal = Calibration();
        var tableBlack = Enumerable.Repeat(Encode(new LinearRgb(0.18, 0.18, 0.18)), 100).ToArray();
        var tableWhite = Enumerable.Repeat(Encode(new LinearRgb(0.65, 0.65, 0.65)), 100).ToArray();
        // Two isolated specular cells hit 255 during white probe: Fit should interpolate them cleanly.
        tableWhite[12] = new RgbColor(255, 255, 255);
        tableWhite[13] = new RgbColor(255, 254, 255);
        var swatches = new[]
        {
            new ColorSwatch("red", Encode(new LinearRgb(0.32, 0.04, 0.04))),
            new ColorSwatch("green", Encode(new LinearRgb(0.04, 0.30, 0.05)))
        };
        SpatialPhotometricProfile fitted = SpatialPhotometricProfile.Fit(
            cal.CalibrationId, new LinearRgb(0, 0, 0), tableBlack, tableWhite, swatches, whiteCommandLevel: Math.Pow(0.60, 2.2));
        check(fitted.TableWhite[12].R < SpatialPhotometricProfile.ClipLevel,
            "Isolated clipped calibration cells must fall back to average valid projector gain.");

        // Widespread clipping (>25% cells) must still throw.
        for (int i = 0; i < 30; i++) tableWhite[i] = new RgbColor(255, 255, 255);
        bool threw = false;
        try { SpatialPhotometricProfile.Fit(cal.CalibrationId, new LinearRgb(0, 0, 0), tableBlack, tableWhite, swatches); }
        catch (InvalidOperationException) { threw = true; }
        check(threw, "Widespread white-field clipping must still be rejected.");
    }

    private static void CheckDarkBoardBrightAndDimBricks(Action<bool, string> check)
    {
        BoardDefinition board = Board();
        var darkBg = new RgbColor(30, 32, 35);
        var swatches = new[]
        {
            new ColorSwatch("red", new RgbColor(150, 38, 38)),
            new ColorSwatch("green", new RgbColor(40, 145, 45))
        };
        var cal = new VisionCalibration("dark-board", darkBg, swatches, surfaceY: 0, inset: 0.32, samplesPerAxis: 3, backgroundCalibrated: true);
        SpatialPhotometricProfile profile = SpatialPhotometricProfile.FromUniformBackground(
            cal.CalibrationId, board.CellCount, darkBg, swatches);

        var samples = new GridSample[100][];
        var image = new RgbImage(100, 100, new byte[100 * 100 * 3]);
        for (int cell = 0; cell < 100; cell++)
        {
            samples[cell] = new[] { new GridSample(cell % 10, cell / 10, cell % 10 * 10 + 5, cell / 10 * 10 + 5, true) };
            RgbColor px = cell == 1 ? new RgbColor(150, 38, 38)
                : cell == 2 ? new RgbColor(40, 145, 45)
                : cell == 3 ? new RgbColor(65, 22, 22)
                : cell == 4 ? new RgbColor(22, 60, 24)
                : new RgbColor(20, 22, 24);
            image.SetPixel((int)samples[cell][0].PixelX, (int)samples[cell][0].PixelY, px.R, px.G, px.B);
        }

        FrameObservation obs = PhysicalBoardRecognizer.Recognize(
            board, image, samples, samples, cal, profile, null, null, "dark", "s1", 6, When);
        check(obs.Cells[1].State.ColorId == "red" && obs.Cells[2].State.ColorId == "green",
            "Dark board must preserve bright brick chromaticity without clamping to gray.");
        check(obs.Cells[3].State.ColorId == "red" && obs.Cells[4].State.ColorId == "green",
            "Dark board must still recognize dimmer bricks.");
        check(obs.Cells[0].State.Occupancy == Occupancy.Empty,
            "Dark empty board pixels (>= 12/255) must stay empty, not unknown.");
    }

    private static void CheckContaminatedEmptyScanAutoRepair(Action<bool, string> check)
    {
        BoardDefinition board = Board();
        // Reproduce real-world warm tabletop (175, 155, 140) with bricks accidentally left in cells 22 & 35 during scan.
        var tableBlack = Enumerable.Repeat(new RgbColor(175, 155, 140), 100).ToArray();
        var tableWhite = Enumerable.Repeat(new RgbColor(206, 200, 205), 100).ToArray();
        tableBlack[22] = new RgbColor(134, 26, 24);
        tableWhite[22] = new RgbColor(171, 62, 71);
        tableBlack[35] = new RgbColor(27, 91, 29);
        tableWhite[35] = new RgbColor(92, 176, 145);

        var swatches = new[]
        {
            new ColorSwatch("red", new RgbColor(134, 25, 24)),
            new ColorSwatch("green", new RgbColor(22, 82, 27))
        };
        var cal = new VisionCalibration("repaired", new RgbColor(157, 136, 124), swatches,
            surfaceY: 0, inset: 0.32, samplesPerAxis: 3, backgroundCalibrated: true);
        SpatialPhotometricProfile profile = SpatialPhotometricProfile.Fit(
            cal.CalibrationId, new LinearRgb(0, 0, 0), tableBlack, tableWhite, swatches,
            swatchCells: new[] { 22, 35 }, whiteCommandLevel: Math.Pow(0.60, 2.2));
        check(profile.ContaminatedCellCount == 2, "Contaminated brick cells during empty scan must be detected.");

        var samples = new GridSample[100][];
        var image = new RgbImage(100, 100, new byte[100 * 100 * 3]);
        for (int cell = 0; cell < 100; cell++)
        {
            samples[cell] = new[] { new GridSample(cell % 10, cell / 10, cell % 10 * 10 + 5, cell / 10 * 10 + 5, true) };
            RgbColor px = cell == 22 ? new RgbColor(134, 25, 24)
                : cell == 35 ? new RgbColor(22, 82, 27)
                : cell == 50 ? new RgbColor(205, 198, 194) // slightly cooler added lamp light on empty board
                : new RgbColor(175, 155, 140);
            image.SetPixel((int)samples[cell][0].PixelX, (int)samples[cell][0].PixelY, px.R, px.G, px.B);
        }

        FrameObservation obs = PhysicalBoardRecognizer.Recognize(
            board, image, samples, samples, cal, profile, null, null, "repair", "s1", 7, When);
        check(obs.Cells[22].State.ColorId == "red" && obs.Cells[35].State.ColorId == "green",
            "Auto-repaired photometric profile must recognize red and green bricks.");
        check(obs.Cells[0].State.Occupancy == Occupancy.Empty && obs.Cells[50].State.Occupancy == Occupancy.Empty,
            "Auto-repaired photometric profile must classify empty cells cleanly (including under added lamp light).");
    }

    private static void CheckRedBrickNeighborShadowsAndBounce(Action<bool, string> check)
    {
        BoardDefinition board = Board();
        var tableBlack = Enumerable.Repeat(new RgbColor(180, 160, 150), 100).ToArray();
        var tableWhite = Enumerable.Repeat(new RgbColor(218, 211, 217), 100).ToArray();
        var swatches = new[]
        {
            new ColorSwatch("red", new RgbColor(110, 14, 16)),
            new ColorSwatch("green", new RgbColor(42, 106, 41))
        };
        var cal = new VisionCalibration("red-shadow", new RgbColor(161, 140, 132), swatches,
            surfaceY: 0, inset: 0.35, samplesPerAxis: 3, backgroundCalibrated: true);
        SpatialPhotometricProfile profile = SpatialPhotometricProfile.Fit(
            cal.CalibrationId, new LinearRgb(0, 0, 0), tableBlack, tableWhite, swatches,
            swatchCells: new[] { 47, 43 }, whiteCommandLevel: Math.Pow(0.60, 2.2));

        var samples = new GridSample[100][];
        var pr = new double[100][];
        var pg = new double[100][];
        var pb = new double[100][];
        var image = new RgbImage(100, 100, new byte[100 * 100 * 3]);

        for (int cell = 0; cell < 100; cell++)
        {
            samples[cell] = new[] { new GridSample(cell % 10, cell / 10, cell % 10 * 10 + 5, cell / 10 * 10 + 5, true) };
            // Cyan/blue overlay on cells 46, 48; pure red overlay on cell 47 (red brick)
            pr[cell] = new[] { cell == 47 ? 0.90 : 0.0 };
            pg[cell] = new[] { cell == 46 || cell == 48 ? 0.80 : 0.15 };
            pb[cell] = new[] { cell == 46 || cell == 48 ? 0.80 : 0.15 };

            profile.GetCellIllumination(cell, pr[cell][0], pg[cell][0], pb[cell][0], out LinearRgb amb, out _, out LinearRgb total);
            RgbColor px;
            if (cell == 47)
            {
                // Real red brick under red projection
                LinearRgb rel = profile.RelativeColorReflectance[0];
                px = Encode(new LinearRgb(rel.R * total.R, rel.G * total.G, rel.B * total.B));
            }
            else if (cell == 46)
            {
                // Empty neighbor cell in projector shadow (s_proj=0, s_amb=0.4) + red wall bounce (+0.03 linear R)
                px = Encode(new LinearRgb(0.4 * amb.R + 0.03, 0.4 * amb.G, 0.4 * amb.B));
            }
            else if (cell == 48)
            {
                // Deep ambient+projector shadow next to red brick (mag ~ 0.12) with warm bounce
                px = Encode(new LinearRgb(0.12 * amb.R + 0.015, 0.12 * amb.G, 0.12 * amb.B));
            }
            else
            {
                px = Encode(total);
            }
            image.SetPixel((int)samples[cell][0].PixelX, (int)samples[cell][0].PixelY, px.R, px.G, px.B);
        }

        var projection = CellProjection.FromSamples(pr, pg, pb);
        FrameObservation obs = PhysicalBoardRecognizer.Recognize(
            board, image, samples, samples, cal, profile, projection, projection, "red-shadow", "s1", 8, When);
        check(obs.Cells[47].State.ColorId == "red", "Red brick under red projection must stay red.");
        check(obs.Cells[46].State.Occupancy == Occupancy.Empty,
            "Cyan-shadowed empty cell next to red brick with red bounce must stay Empty, got: " + obs.Cells[46].State.Occupancy + " " + obs.Cells[46].State.ColorId);
        check(obs.Cells[48].State.Occupancy == Occupancy.Empty,
            "Deep-shadowed empty cell next to red brick must stay Empty, got: " + obs.Cells[48].State.Occupancy + " " + obs.Cells[48].State.ColorId);
    }

    private static void CheckProjectionLatencyBlurAndClippedEffects(Action<bool, string> check)
    {
        BoardDefinition board = Board();
        var tableBlack = Enumerable.Repeat(new RgbColor(175, 155, 145), 100).ToArray();
        var tableWhite = Enumerable.Repeat(new RgbColor(215, 208, 214), 100).ToArray();
        var swatches = new[]
        {
            new ColorSwatch("red", new RgbColor(110, 14, 16)),
            new ColorSwatch("green", new RgbColor(42, 106, 41))
        };
        var cal = new VisionCalibration("proj-latency", new RgbColor(161, 140, 132), swatches,
            surfaceY: 0, inset: 0.35, samplesPerAxis: 3, backgroundCalibrated: true);
        SpatialPhotometricProfile profile = SpatialPhotometricProfile.Fit(
            cal.CalibrationId, new LinearRgb(0, 0, 0), tableBlack, tableWhite, swatches,
            whiteCommandLevel: Math.Pow(0.60, 2.2));

        var samples = new GridSample[100][];
        var pr = new double[100][];
        var pg = new double[100][];
        var pb = new double[100][];
        var image = new RgbImage(120, 120, new byte[120 * 120 * 3]);

        // 4 samples per cell inside a 10x10px region so sub-cell edges & clipping mix.
        for (int cell = 0; cell < 100; cell++)
        {
            int bx = (cell % 10) * 12 + 2;
            int by = (cell / 10) * 12 + 2;
            samples[cell] = new[]
            {
                new GridSample(cell % 10, cell / 10, bx, by, true),
                new GridSample(cell % 10, cell / 10, bx + 2, by, true),
                new GridSample(cell % 10, cell / 10, bx, by + 2, true),
                new GridSample(cell % 10, cell / 10, bx + 2, by + 2, true)
            };

            if (cell == 20)
            {
                // Empty cell with animated cyan ring shifted across samples (point command 0 on samples 0..2, cyan on sample 3).
                pr[cell] = new[] { 0.0, 0.0, 0.0, 0.0 };
                pg[cell] = new[] { 0.0, 0.0, 0.0, 0.90 };
                pb[cell] = new[] { 0.0, 0.0, 0.0, 0.95 };
            }
            else if (cell == 21)
            {
                // Empty cell adjacent to an animated coral/orange border (command 0 locally, strong orange neighbor blur).
                pr[cell] = new[] { 0.0, 0.0, 0.0, 0.0 };
                pg[cell] = new[] { 0.0, 0.0, 0.0, 0.0 };
                pb[cell] = new[] { 0.0, 0.0, 0.0, 0.0 };
            }
            else if (cell == 22)
            {
                // Strong orange coral edge on cell 22 -> leaks optical halo onto neighbor cell 21.
                pr[cell] = new[] { 0.95, 0.95, 0.95, 0.95 };
                pg[cell] = new[] { 0.45, 0.45, 0.45, 0.45 };
                pb[cell] = new[] { 0.05, 0.05, 0.05, 0.05 };
            }
            else if (cell == 25)
            {
                // Empty cell adjacent to strong green swirl (point cmd small, lagged green glow hits empty table).
                pr[cell] = new[] { 0.0, 0.0, 0.0, 0.0 };
                pg[cell] = new[] { 0.10, 0.10, 0.10, 0.85 };
                pb[cell] = new[] { 0.05, 0.05, 0.05, 0.10 };
            }
            else if (cell == 23)
            {
                // Bright white/cyan highlight on empty cell pushing camera channels to 255.
                pr[cell] = new[] { 0.95, 0.95, 0.95, 0.95 };
                pg[cell] = new[] { 0.95, 0.95, 0.95, 0.95 };
                pb[cell] = new[] { 0.95, 0.95, 0.95, 0.95 };
            }
            else if (cell == 24)
            {
                // Real red brick under shifted/strong orange-cyan projection -> MUST still read Red!
                pr[cell] = new[] { 0.90, 0.0, 0.90, 0.0 };
                pg[cell] = new[] { 0.40, 0.0, 0.40, 0.0 };
                pb[cell] = new[] { 0.0, 0.80, 0.0, 0.80 };
            }
            else
            {
                pr[cell] = new[] { 0.0, 0.0, 0.0, 0.0 };
                pg[cell] = new[] { 0.0, 0.0, 0.0, 0.0 };
                pb[cell] = new[] { 0.0, 0.0, 0.0, 0.0 };
            }

            profile.GetCellIllumination(cell, pr[cell][0], pg[cell][0], pb[cell][0], out LinearRgb amb, out _, out _);
            for (int s = 0; s < 4; s++)
            {
                RgbColor px;
                if (cell == 20)
                {
                    // Camera captured lagged bright cyan light across all 4 samples even where point cmd read 0
                    profile.GetCellIllumination(cell, 0.0, 0.90, 0.95, out _, out _, out LinearRgb lagTotal);
                    px = Encode(lagTotal);
                }
                else if (cell == 21)
                {
                    // Empty neighbor receives half of cell 22's blurred orange coral aura
                    profile.GetCellIllumination(cell, 0.65, 0.30, 0.03, out _, out _, out LinearRgb auraTotal);
                    px = Encode(auraTotal);
                }
                else if (cell == 22)
                {
                    profile.GetCellIllumination(cell, 0.95, 0.45, 0.05, out _, out _, out LinearRgb coralTotal);
                    px = Encode(coralTotal);
                }
                else if (cell == 23)
                {
                    // Highlight clipped to 255 on empty table
                    px = new RgbColor(255, 255, 255);
                }
                else if (cell == 24)
                {
                    // Red brick illuminated by shifted orange light (0.90, 0.40, 0) while point command differs
                    profile.GetCellIllumination(cell, 0.90, 0.40, 0.0, out _, out _, out LinearRgb brickTotal);
                    LinearRgb rel = profile.RelativeColorReflectance[0];
                    px = Encode(new LinearRgb(rel.R * brickTotal.R, rel.G * brickTotal.G, rel.B * brickTotal.B));
                }
                else if (cell == 25)
                {
                    // Lagged bright green tower ring on empty cell must NOT hallucinate a green brick
                    profile.GetCellIllumination(cell, 0.0, 0.85, 0.10, out _, out _, out LinearRgb greenGlowTotal);
                    px = Encode(greenGlowTotal);
                }
                else
                {
                    px = Encode(amb);
                }
                image.SetPixel((int)samples[cell][s].PixelX, (int)samples[cell][s].PixelY, px.R, px.G, px.B);
            }
        }

        var projection = CellProjection.FromSamples(pr, pg, pb);
        FrameObservation obs = PhysicalBoardRecognizer.Recognize(
            board, image, samples, samples, cal, profile, projection, projection, "proj-lag", "s1", 9, When);
        check(obs.Cells[20].State.Occupancy == Occupancy.Empty,
            "Lagged cyan projection ring must stay Empty, got: " + obs.Cells[20].State.Occupancy + " " + obs.Cells[20].Reason);
        check(obs.Cells[21].State.Occupancy == Occupancy.Empty,
            "Neighbor cell receiving orange coral halo must stay Empty, got: " + obs.Cells[21].State.Occupancy + " " + obs.Cells[21].Reason);
        check(obs.Cells[22].State.Occupancy == Occupancy.Empty,
            "Orange coral glow cell must stay Empty, got: " + obs.Cells[22].State.Occupancy + " " + obs.Cells[22].Reason);
        check(obs.Cells[23].State.Occupancy == Occupancy.Empty,
            "Active white highlight clipping on empty cell must stay Empty, got: " + obs.Cells[23].State.Occupancy + " " + obs.Cells[23].Reason);
        check(obs.Cells[24].State.ColorId == "red",
            "Red brick under shifted projection must still be Red, got: " + obs.Cells[24].State.Occupancy + " " + obs.Cells[24].State.ColorId);
        check(obs.Cells[25].State.Occupancy == Occupancy.Empty,
            "Lagged green projection ring on empty cell must NOT hallucinate green brick, got: " + obs.Cells[25].State.Occupancy + " " + obs.Cells[25].State.ColorId);
    }

    private static void CheckProjectionTimeline(Action<bool, string> check)
    {
        var trace = new[] { (.02, 40d), (.04, 145d), (.06, 42d), (.08, 110d), (.10, 160d) };
        check(ProjectionTimeline.EstimateDelay(40, 160, trace) == .08, "Ignore one-frame brightness glitches.");
        check(ProjectionTimeline.EstimateDelay(40, 45, trace) == 0, "Weak contrast cannot calibrate timing.");
        check(ProjectionTimeline.EstimateDelay(40, 160, new[] { (.2, 150d), (.22, 150d) }) == 0,
            "A late first frame must not be treated as the delay.");
        var timeline = new ProjectionTimeline();
        check(timeline.Match(1, 0) < 0, "No fallback to missing command history.");
        int first = timeline.Record(1);
        check(timeline.Record(1.004) < 0, "High refresh rate must not exhaust the buffer.");
        int second = timeline.Record(1.04);
        check(timeline.Match(1.085, .08) == first, "Latency must select the earlier submitted frame.");
        check(timeline.Match(1.04, 0) == second && timeline.Match(1.03, .04) < 0, "Never take a future command.");
        check(timeline.Match(1.3, .26) < 0, "A stalled projector cannot supply old commands.");
        timeline.Record(1.35);
        check(timeline.Match(1.36, .32) < 0, "A break in output invalidates all prior history.");
        for (int i = 1; i <= 60; ++i) timeline.Record(1.35 + i * .02);
        check(timeline.Match(2.55, .3) >= 0 && timeline.Match(1.35, 0) < 0, "Ring wrap must keep recent history only.");
        timeline.Clear();
        check(timeline.Match(2.55, .3) < 0, "Recalibration must drop all previous commands.");
    }

    private static void CheckObservationFilterTemporalStability(Action<bool, string> check)
    {
        BoardDefinition board = Board();
        var filter = new PhysicalObservationFilter(stableFlipFrames: 4, baselineFlipFrames: 2, maxLocalUnknownHoldCells: 4, maxUnknownHoldFrames: 3);

        FrameObservation MakeObs(long seq, Func<int, BoardCell> cellAt)
        {
            var cells = new ObservedCell[board.CellCount];
            for (int i = 0; i < cells.Length; i++) cells[i] = new ObservedCell(cellAt(i), 0.92);
            return new FrameObservation(board, "f" + seq, "s1", seq, When, "cal", cells);
        }

        BoardCell Initial(int i) => i == 10 ? new BoardCell(Occupancy.Occupied, "red") : BoardCell.Empty;

        // Baseline needs 2 consecutive frames
        FrameObservation b1 = filter.Filter(MakeObs(1, Initial));
        check(!b1.Cells[10].State.IsKnown && filter.HasPendingChanges, "Baseline should wait for second agreeing frame.");
        FrameObservation b2 = filter.Filter(MakeObs(2, Initial));
        check(b2.Cells[10].State.ColorId == "red" && !filter.HasPendingChanges, "Baseline should commit after 2 agreeing frames.");

        // 3-frame phantom green brick flicker on cell 20 must NOT disturb live projection
        for (int f = 3; f <= 5; f++)
        {
            FrameObservation glitch = filter.Filter(MakeObs(f, i => i == 20 ? new BoardCell(Occupancy.Occupied, "green") : Initial(i)));
            check(glitch.Cells[20].State.Occupancy == Occupancy.Empty && filter.HasPendingChanges,
                "Transient phantom brick glitch <= 3 frames must stay Empty.");
        }
        FrameObservation recovered = filter.Filter(MakeObs(6, Initial));
        check(recovered.Cells[20].State.Occupancy == Occupancy.Empty && !filter.HasPendingChanges,
            "After glitch subsides, pending changes should clear.");

        // Localized single-cell Unknown under projection is held smoothly up to grace window
        FrameObservation transientUnk = filter.Filter(MakeObs(7, i => i == 10 ? BoardCell.Unknown : Initial(i)));
        check(transientUnk.Cells[10].State.ColorId == "red", "Localized transient Unknown must keep committed brick.");

        // Genuine brick addition at cell 20 held for 4 frames promotes cleanly
        FrameObservation realObs = null;
        for (int f = 8; f <= 11; f++)
            realObs = filter.Filter(MakeObs(f, i => i == 20 ? new BoardCell(Occupancy.Occupied, "green") : Initial(i)));
        check(realObs.Cells[20].State.ColorId == "green" && !filter.HasPendingChanges,
            "Real brick held for 4 frames must promote cleanly.");

        // Board-wide hand occlusion (> maxLocalUnknownHoldCells) exposes Unknown honestly without flipping bricks
        FrameObservation occluded = filter.Filter(MakeObs(12, i => i < 12 ? BoardCell.Unknown : i == 20 ? new BoardCell(Occupancy.Occupied, "green") : Initial(i)));
        check(occluded.Cells[0].State.Occupancy == Occupancy.Unknown && occluded.Cells[10].State.Occupancy == Occupancy.Unknown,
            "Wide board occlusion must pass Unknown through.");
        check(filter.OcclusionSuspected && filter.HasPendingChanges, "Occlusion must prevent a fresh confirmation.");
        FrameObservation afterHand = filter.Filter(MakeObs(13, i => i == 20 ? new BoardCell(Occupancy.Occupied, "green") : Initial(i)));
        check(afterHand.Cells[10].State.ColorId == "red" && !filter.HasPendingChanges, "A hand cannot erase the baseline.");

        var interrupted = new PhysicalObservationFilter(stableFlipFrames: 3, baselineFlipFrames: 1);
        interrupted.Filter(MakeObs(1, Initial));
        BoardCell Add(int i) => i == 20 ? new BoardCell(Occupancy.Occupied, "green") : Initial(i);
        interrupted.Filter(MakeObs(2, Add));
        interrupted.Filter(MakeObs(3, Add));
        interrupted.Interrupt();
        check(interrupted.Filter(MakeObs(4, Add)).Cells[20].State.Occupancy == Occupancy.Empty,
            "An outage must break a candidate streak without losing the baseline.");
        for (int f = 5; f < 10; f++)
            check(interrupted.Filter(MakeObs(f, i => i == 10 ? BoardCell.Unknown : Add(i))).Cells[20].State.Occupancy == Occupancy.Empty,
                "An occluded removal must not commit the other half of a move.");
        for (int f = 10; f < 18; f++)
            check(interrupted.Filter(MakeObs(f, i => i < 8 + f % 2 ? new BoardCell(Occupancy.Occupied, "green") : Initial(i)))
                .Cells[0].State.Occupancy == Occupancy.Empty, "A moving mass of false positive colors must not commit.");
        for (int f = 18; f < 27; f++)
            realObs = interrupted.Filter(MakeObs(f, i => i < 8 ? new BoardCell(Occupancy.Occupied, "green") : Initial(i)));
        check(realObs.Cells[0].State.ColorId == "green" && !interrupted.HasPendingChanges, "A stable bulk edit must recover.");

        // Asymmetric Brick -> Empty hysteresis: low-confidence (0.55) empty flicker held for 6 frames without dropping brick
        var asym = new PhysicalObservationFilter(stableFlipFrames: 4, baselineFlipFrames: 1, maxLocalUnknownHoldCells: 4, maxUnknownHoldFrames: 3, brickRemovalFlipFrames: 6);
        asym.Filter(MakeObs(1, Initial));
        for (int f = 2; f <= 7; f++)
        {
            var lowConfCells = new ObservedCell[board.CellCount];
            for (int i = 0; i < board.CellCount; i++)
                lowConfCells[i] = i == 10 ? new ObservedCell(BoardCell.Empty, 0.55) : new ObservedCell(BoardCell.Empty, 0.95);
            FrameObservation held = asym.Filter(new FrameObservation(board, "a" + f, "s1", f, When, "cal", lowConfCells));
            check(held.Cells[10].State.ColorId == "red",
                "Low-confidence glare empty must not drop live brick before extended removal threshold.");
        }
        // High-confidence (0.95) clean empty after removal clears cleanly in 6 frames
        FrameObservation removed = null;
        for (int f = 8; f <= 13; f++)
            removed = asym.Filter(MakeObs(f, _ => BoardCell.Empty));
        check(removed.Cells[10].State.Occupancy == Occupancy.Empty,
            "Genuine brick removal at high confidence should confirm in brickRemovalFlipFrames.");

        // After a Brick -> Empty -> same Brick bounce, anti-oscillation guard requires >= 18 frames to drop again
        FrameObservation bounced = null;
        for (int f = 14; f <= 17; f++)
            bounced = asym.Filter(MakeObs(f, Initial));
        check(bounced.Cells[10].State.ColorId == "red", "Re-appeared brick confirms cleanly.");
        for (int f = 18; f <= 30; f++)
        {
            FrameObservation guarded = asym.Filter(MakeObs(f, _ => BoardCell.Empty));
            check(guarded.Cells[10].State.ColorId == "red",
                "Oscillation-guarded brick must hold steady across >= 13 empty frames.");
        }
    }

    private static void CheckStationaryBrickProjectionLoop(Action<bool, string> check)
    {
        var board = Board();
        var colors = new[] { new ColorSwatch("red", new RgbColor(114, 11, 13)), new ColorSwatch("green", new RgbColor(11, 87, 34)) };
        var background = new RgbColor(182, 175, 176);
        var cal = new VisionCalibration("feedback", background, colors, surfaceY: 0, inset: .24, samplesPerAxis: 7);
        var profile = SpatialPhotometricProfile.Fit(cal.CalibrationId, new LinearRgb(0, 0, 0),
            Enumerable.Repeat(background, 100).ToArray(), Enumerable.Repeat(new RgbColor(218, 218, 232), 100).ToArray(),
            colors, new[] { 9, 46 }, whiteCommandLevel: Math.Pow(.6, 2.2));
        const int cell = 52;
        FrameObservation Capture(int glareSamples, bool removed, int swatch = 1)
        {
            var samples = new GridSample[100][];
            var commands = new double[100][];
            var image = new RgbImage(70, 70, new byte[70 * 70 * 3]);
            for (int i = 0; i < 100; i++)
            {
                samples[i] = new GridSample[49];
                commands[i] = new double[49];
                for (int s = 0; s < 49; s++)
                {
                    int x = i % 10 * 7 + s % 7, y = i / 10 * 7 + s / 7;
                    samples[i][s] = new GridSample(i % 10, i / 10, x, y, true);
                    bool glare = i == cell && s < glareSamples;
                    commands[i][s] = glare ? 1 : 0;
                    RgbColor c = glare ? new RgbColor(255, 255, 255) :
                        i == cell && !removed ? colors[swatch].Value : background;
                    image.SetPixel(x, y, c.R, c.G, c.B);
                }
            }
            var projection = CellProjection.FromSamples(commands, commands, commands);
            return PhysicalBoardRecognizer.Recognize(board, image, samples, samples, cal, profile, projection, projection,
                "fixture", "stationary", 1, When);
        }
        var dark = Capture(0, false);
        var lit = Capture(42, false);
        var washedOut = Capture(49, false);
        var removed = Capture(42, true);
        check(Capture(42, false, 0).Cells[cell].State.ColorId == "red", "A red tower also survives projected glare.");
        check(Capture(48, false).Cells[cell].State.Occupancy != Occupancy.Occupied, "One surviving speck cannot create a brick.");
        var filter = new PhysicalObservationFilter();
        var tracker = new LayoutChangeTracker(3);
        bool visible = false;
        void Tick(FrameObservation input)
        {
            var candidate = filter.Filter(input);
            if (filter.HasPendingChanges) { tracker.DiscardCandidate(); return; }
            var step = tracker.Observe(candidate);
            if (step.Confirmable) visible = step.StableCells[cell].ColorId == "green";
        }
        for (int f = 0; f < 6; f++) Tick(dark);
        check(visible, "Unlit wall must be recognized before the projector turns on.");
        for (int f = 0; f < 100; f++) Tick(visible ? lit : dark);
        check(visible && tracker.Events.Count == 0, "Stationary wall flicker: " +
            string.Join(",", tracker.Events.Select(e => e.Kind)) + " lit=" + lit.Cells[cell].State.Occupancy);
        for (int f = 0; f < 40; f++) Tick(washedOut);
        check(visible && tracker.Events.Count == 0 && filter.HasPendingChanges,
            "An entirely washed-out cell must not count as positive evidence of removal.");
        for (int f = 0; f < 5; f++) Tick(lit);
        check(visible && !filter.HasPendingChanges && tracker.Events.Count == 0, "Recovered color must not emit another add.");
        for (int f = 0; f < 32; f++) Tick(removed);
        check(!visible && tracker.Events.Count == 1, "A real removal must still clear the projected wall.");
    }

    private static void CheckGlossyBrickUnderBrightRingAndRedBounce(Action<bool, string> check)
    {
        BoardDefinition board = Board();
        var tableBlack = Enumerable.Repeat(new RgbColor(150, 130, 118), 100).ToArray();
        var tableWhite = Enumerable.Repeat(new RgbColor(200, 194, 200), 100).ToArray();
        var swatches = new[]
        {
            new ColorSwatch("red", new RgbColor(102, 9, 10)),
            new ColorSwatch("green", new RgbColor(19, 74, 23))
        };
        var cal = new VisionCalibration("glossy-ring", new RgbColor(134, 113, 100), swatches,
            surfaceY: 0, inset: 0.34, samplesPerAxis: 3, backgroundCalibrated: true);
        SpatialPhotometricProfile profile = SpatialPhotometricProfile.Fit(
            cal.CalibrationId, new LinearRgb(0, 0, 0), tableBlack, tableWhite, swatches,
            swatchCells: new[] { 53, 52 }, whiteCommandLevel: Math.Pow(0.60, 2.2));

        var samples = new GridSample[100][];
        var pr = new double[100][];
        var pg = new double[100][];
        var pb = new double[100][];
        var image = new RgbImage(300, 300, new byte[300 * 300 * 3]);

        for (int cell = 0; cell < 100; cell++)
        {
            samples[cell] = new GridSample[9];
            pr[cell] = new double[9];
            pg[cell] = new double[9];
            pb[cell] = new double[9];
            int bx = (cell % 10) * 30 + 6;
            int by = (cell / 10) * 30 + 6;
            for (int s = 0; s < 9; s++)
            {
                int pxCoord = bx + (s % 3) * 6;
                int pyCoord = by + (s / 3) * 6;
                samples[cell][s] = new GridSample(cell % 10, cell / 10, pxCoord, pyCoord, true);

                // Cell 52 is green tower adjacent to red wall cell 53: bright yellow-white ring on 6 of 9 samples
                bool onRing = cell == 52 && s < 6;
                pr[cell][s] = onRing ? 0.90 : 0.04;
                pg[cell][s] = onRing ? 0.92 : 0.06;
                pb[cell][s] = onRing ? 0.50 : 0.04;

                profile.GetCellIllumination(cell, pr[cell][s], pg[cell][s], pb[cell][s], out _, out _, out LinearRgb total);
                RgbColor px;
                if (cell == 53)
                {
                    LinearRgb rel = profile.RelativeColorReflectance[0];
                    px = Encode(new LinearRgb(rel.R * total.R, rel.G * total.G, rel.B * total.B));
                }
                else if (cell == 52)
                {
                    if (onRing)
                    {
                        // Diffuse green reflectance + heavy glossy plastic specular glare + red neighbor bounce
                        LinearRgb rel = profile.RelativeColorReflectance[1];
                        px = Encode(new LinearRgb(
                            rel.R * total.R + 0.36 * total.R + 0.015,
                            rel.G * total.G + 0.36 * total.G,
                            rel.B * total.B + 0.36 * total.B));
                    }
                    else
                    {
                        LinearRgb rel = profile.RelativeColorReflectance[1];
                        px = Encode(new LinearRgb(rel.R * total.R + 0.012, rel.G * total.G, rel.B * total.B));
                    }
                }
                else
                {
                    px = Encode(total);
                }
                image.SetPixel(pxCoord, pyCoord, px.R, px.G, px.B);
            }
        }

        var projection = CellProjection.FromSamples(pr, pg, pb);
        FrameObservation obs = PhysicalBoardRecognizer.Recognize(
            board, image, samples, samples, cal, profile, projection, projection, "glossy", "s1", 10, When);
        check(obs.Cells[52].State.ColorId == "green",
            "Green brick adjacent to red brick under bright Tower/Change ring must stay Green, got: " +
            obs.Cells[52].State.Occupancy + " " + obs.Cells[52].State.ColorId + " (" + obs.Cells[52].Reason + ")");
        check(obs.Cells[53].State.ColorId == "red",
            "Adjacent red brick must stay Red, got: " + obs.Cells[53].State.Occupancy + " " + obs.Cells[53].State.ColorId);

        // Also test severe washout on 60% of inner pixels (e.g., Octopus/Ring turning center near pale yellow-white)
        // while 40% outer corner samples remain dark green -> ProtectedBrickMinFraction must hold Green!
        var washoutSamples = new GridSample[100][];
        var washImage = new RgbImage(300, 300, new byte[300 * 300 * 3]);
        var wpr = new double[100][];
        var wpg = new double[100][];
        var wpb = new double[100][];
        for (int cell = 0; cell < 100; cell++)
        {
            washoutSamples[cell] = new GridSample[10];
            wpr[cell] = new double[10];
            wpg[cell] = new double[10];
            wpb[cell] = new double[10];
            int bx = (cell % 10) * 30 + 3;
            int by = (cell / 10) * 30 + 3;
            for (int s = 0; s < 10; s++)
            {
                int pxCoord = bx + (s % 5) * 4;
                int pyCoord = by + (s / 5) * 8;
                washoutSamples[cell][s] = new GridSample(cell % 10, cell / 10, pxCoord, pyCoord, true);
                bool washedCenter = cell == 52 && s < 6;
                wpr[cell][s] = washedCenter ? 0.92 : 0.03;
                wpg[cell][s] = washedCenter ? 0.95 : 0.05;
                wpb[cell][s] = washedCenter ? 0.65 : 0.03;

                profile.GetCellIllumination(cell, wpr[cell][s], wpg[cell][s], wpb[cell][s], out _, out _, out LinearRgb total);
                RgbColor px;
                if (cell == 52)
                {
                    if (washedCenter)
                        px = new RgbColor(150, 195, 100); // exact pale yellow-white glare on green plastic from photo
                    else
                    {
                        LinearRgb rel = profile.RelativeColorReflectance[1];
                        px = Encode(new LinearRgb(rel.R * total.R, rel.G * total.G, rel.B * total.B));
                    }
                }
                else if (cell == 53)
                {
                    LinearRgb rel = profile.RelativeColorReflectance[0];
                    px = Encode(new LinearRgb(rel.R * total.R, rel.G * total.G, rel.B * total.B));
                }
                else
                {
                    px = Encode(total);
                }
                washImage.SetPixel(pxCoord, pyCoord, px.R, px.G, px.B);
            }
        }
        var washProj = CellProjection.FromSamples(wpr, wpg, wpb);
        FrameObservation washObs = PhysicalBoardRecognizer.Recognize(
            board, washImage, washoutSamples, washoutSamples, cal, profile, washProj, washProj, "washout", "s1", 11, When);
        check(washObs.Cells[52].State.ColorId == "green",
            "Green brick with 40% clean corner pixels + 60% washed center glare must stay Green, got: " +
            washObs.Cells[52].State.Occupancy + " " + washObs.Cells[52].State.ColorId + " (" + washObs.Cells[52].Reason + ")");

        // Also test leftmost CoralWall end-cap: 70% bright orange-gold crest + cyan coral leaves only 30% dark green strip
        for (int s = 0; s < 10; s++)
        {
            int pxCoord = (52 % 10) * 30 + 3 + (s % 5) * 4;
            int pyCoord = (52 / 10) * 30 + 3 + (s / 5) * 8;
            RgbColor px;
            if (s < 4) px = new RgbColor(230, 200, 160);       // bright orange-white CoralWall crest
            else if (s < 7) px = new RgbColor(30, 140, 175);   // cyan-blue coral interior
            else px = new RgbColor(22, 82, 26);                // 30% clean dark green edge strip
            washImage.SetPixel(pxCoord, pyCoord, px.R, px.G, px.B);
        }
        FrameObservation crestObs = PhysicalBoardRecognizer.Recognize(
            board, washImage, washoutSamples, washoutSamples, cal, profile, washProj, washProj, "crest", "s1", 12, When);
        check(crestObs.Cells[52].State.ColorId == "green",
            "Leftmost green CoralWall cell with 30% dark green edge strip + bright crest must stay Green, got: " +
            crestObs.Cells[52].State.Occupancy + " " + crestObs.Cells[52].State.ColorId);
    }
}
