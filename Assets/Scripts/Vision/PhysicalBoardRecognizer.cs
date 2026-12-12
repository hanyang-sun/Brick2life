using System;
using Brick2Life.Core;

namespace Brick2Life.Vision
{
    // Physical-camera fixed-grid recognizer combining per-cell spatial photometric baselines,
    // real projector command compensation, CIE L*a*b* chromaticity matching, and dual-hypothesis
    // dynamic shadow tolerance (separating shadowed empty cells from shadowed bricks).
    public static class PhysicalBoardRecognizer
    {
        private const double MinimumLinearSignal = 0.0011;
        private const double DecisionFraction = 0.52;
        private const double ProjectedBrickMinFraction = 0.20;
        private const double ProjectedEmptyMinFraction = 0.32;
        private const double MaxShadowEmptyResidual = 0.18;
        private const double MaxProjectedOverflowResidual = 0.22;
        private const double TightBrickMatchLabDistance = 24.0;
        private const double SpecularBrickMaxLabDistance = 36.0;
        private const double MaxLabBrickDistanceFloor = 28.0;
        private const double MaxLabBrickDistanceCeil = 48.0;
        private const double MaxLabEmptyChromaCeil = 28.0;
        private const double MinLabMarginFloor = 7.0;

        private enum PixelClass
        {
            Unknown = -2,
            Empty = -1,
            Clipped = -3,
            ProjectedGlare = -4
        }

        private sealed class BrickTarget
        {
            public readonly string Id;
            public readonly LabColor Lab;
            public readonly double Chroma;
            public readonly double Magnitude;
            public readonly double MaxDistance;

            public BrickTarget(string id, LinearRgb normalizedChromaticity, double magnitude)
            {
                Id = id;
                Magnitude = magnitude;
                Lab = LabColor.FromLinearRgb(normalizedChromaticity);
                Chroma = Lab.Chroma;
                MaxDistance = Math.Min(MaxLabBrickDistanceCeil, Math.Max(MaxLabBrickDistanceFloor, 0.68 * Chroma));
            }
        }

        public static FrameObservation Recognize(
            BoardDefinition definition,
            RgbImage image,
            GridSample[][] floorSamples,
            GridSample[][] topSamples,
            VisionCalibration calibration,
            SpatialPhotometricProfile profile,
            CellProjection floorProjection,
            CellProjection topProjection,
            string frameId,
            string sessionId,
            long sequence,
            DateTimeOffset capturedAtUtc)
        {
            if (definition == null) throw new ArgumentNullException(nameof(definition));
            if (image == null) throw new ArgumentNullException(nameof(image));
            if (calibration == null) throw new ArgumentNullException(nameof(calibration));
            if (profile == null) throw new ArgumentNullException(nameof(profile));
            if (string.IsNullOrWhiteSpace(frameId) || string.IsNullOrWhiteSpace(sessionId) || sequence < 0)
                throw new ArgumentException("Frame identity is required.");
            if (image.Width < 32 || image.Height < 32 || image.Width > 4096 || image.Height > 4096)
                return Reject(definition, calibration, frameId, sessionId, sequence, capturedAtUtc, "图像尺寸无效。");
            if (floorSamples == null || floorSamples.Length != definition.CellCount)
                return Reject(definition, calibration, frameId, sessionId, sequence, capturedAtUtc, "采样与棋盘不一致。");
            topSamples ??= floorSamples;
            if (topSamples.Length != definition.CellCount)
                return Reject(definition, calibration, frameId, sessionId, sequence, capturedAtUtc, "顶面采样与棋盘不一致。");
            if (!profile.ExposureLocked)
                return Reject(definition, calibration, frameId, sessionId, sequence, capturedAtUtc, "相机曝光未锁定。");
            if (profile.TableBlack.Count != definition.CellCount || profile.TableWhite.Count != definition.CellCount)
                return Reject(definition, calibration, frameId, sessionId, sequence, capturedAtUtc, "逐格光度基准与棋盘格数不一致。");
            if (profile.RelativeColorReflectance.Count != calibration.Colors.Count)
                return Reject(definition, calibration, frameId, sessionId, sequence, capturedAtUtc, "标定颜色数量与反射率不一致。");
            if (floorProjection != null)
            {
                if (!floorProjection.ExposureLocked)
                    return Reject(definition, calibration, frameId, sessionId, sequence, capturedAtUtc, "投影输出未锁定曝光。");
                if (!floorProjection.StableDuringExposure)
                    return Reject(definition, calibration, frameId, sessionId, sequence, capturedAtUtc, "曝光期间投影内容发生了变化。");
                if (floorProjection.BlankingFraction > 1e-6)
                    return Reject(definition, calibration, frameId, sessionId, sequence, capturedAtUtc, "识别不会插入消隐帧。");
                if (!floorProjection.MatchesSamples(floorSamples))
                    return Reject(definition, calibration, frameId, sessionId, sequence, capturedAtUtc, "桌面投影命令与采样不一致。");
            }
            if (topProjection != null && !ReferenceEquals(topProjection, floorProjection))
            {
                if (!topProjection.ExposureLocked || !topProjection.StableDuringExposure || topProjection.BlankingFraction > 1e-6 ||
                    !topProjection.MatchesSamples(topSamples))
                    return Reject(definition, calibration, frameId, sessionId, sequence, capturedAtUtc, "顶面投影命令与采样不一致。");
            }
            foreach (ColorSwatch swatch in calibration.Colors)
                if (!definition.AllowsColor(swatch.Id))
                    return Reject(definition, calibration, frameId, sessionId, sequence, capturedAtUtc, "标定颜色不在棋盘定义中。");

            var targets = new BrickTarget[calibration.Colors.Count];
            double minChroma = double.MaxValue;
            for (int i = 0; i < targets.Length; i++)
            {
                targets[i] = new BrickTarget(
                    calibration.Colors[i].Id,
                    profile.RelativeColorChromaticity[i],
                    profile.RelativeColorMagnitude[i]);
                minChroma = Math.Min(minChroma, targets[i].Chroma);
            }
            double maxEmptyChroma = Math.Min(MaxLabEmptyChromaCeil, Math.Max(8.0, 0.50 * minChroma));
            double minMargin = Math.Max(MinLabMarginFloor, 0.20 * minChroma);

            var cells = new ObservedCell[definition.CellCount];
            int unseen = 0;
            bool samePlane = ReferenceEquals(floorSamples, topSamples) && ReferenceEquals(floorProjection, topProjection);
            LinearRgb[] floorLocalProj = BuildLocalProjectionEnvelopes(definition, floorSamples, floorProjection, profile);
            LinearRgb[] topLocalProj = samePlane || ReferenceEquals(floorProjection, topProjection)
                ? floorLocalProj
                : BuildLocalProjectionEnvelopes(definition, topSamples, topProjection, profile);
            for (int cell = 0; cell < cells.Length; cell++)
            {
                cells[cell] = ClassifyCell(
                    image,
                    floorSamples[cell],
                    topSamples[cell],
                    samePlane,
                    cell,
                    targets,
                    profile,
                    floorProjection,
                    topProjection ?? floorProjection,
                    floorLocalProj[cell],
                    topLocalProj[cell],
                    maxEmptyChroma,
                    minMargin,
                    out bool sawBoard);
                if (!sawBoard) unseen++;
            }
            if (unseen > definition.CellCount / 2)
                return Reject(definition, calibration, frameId, sessionId, sequence, capturedAtUtc, "棋盘大部分不在画面内。");
            return new FrameObservation(definition, frameId, sessionId, sequence, capturedAtUtc, calibration.CalibrationId, cells);
        }

        private static ObservedCell ClassifyCell(
            RgbImage image,
            GridSample[] floorSamples,
            GridSample[] topSamples,
            bool samePlane,
            int cell,
            BrickTarget[] targets,
            SpatialPhotometricProfile profile,
            CellProjection floorProjection,
            CellProjection topProjection,
            LinearRgb floorLocalProj,
            LinearRgb topLocalProj,
            double maxEmptyChroma,
            double minMargin,
            out bool sawBoard)
        {
            EvaluateSamples(image, topSamples, cell, targets, profile, topProjection, topLocalProj, maxEmptyChroma, minMargin,
                out int topInside, out int topEmpty, out int topUnknown, out int topClipped, out int topGlare, out int[] topVotes);

            int floorInside, floorEmpty, floorUnknown, floorClipped, floorGlare;
            int[] floorVotes;
            if (samePlane)
            {
                floorInside = topInside;
                floorEmpty = topEmpty;
                floorUnknown = topUnknown;
                floorClipped = topClipped;
                floorGlare = topGlare;
                floorVotes = topVotes;
            }
            else
            {
                EvaluateSamples(image, floorSamples, cell, targets, profile, floorProjection, floorLocalProj, maxEmptyChroma, minMargin,
                    out floorInside, out floorEmpty, out floorUnknown, out floorClipped, out floorGlare, out floorVotes);
            }

            sawBoard = topInside > 0 || floorInside > 0;
            if (topSamples == null || topSamples.Length == 0 || floorSamples == null || floorSamples.Length == 0)
                return new ObservedCell(BoardCell.Unknown, 0, "没有顶面采样。");

            bool topEnough = topInside >= topSamples.Length * 0.6;
            bool floorEnough = floorInside >= floorSamples.Length * 0.6;
            if (!topEnough && !floorEnough)
                return new ObservedCell(BoardCell.Unknown, (double)Math.Max(topInside, floorInside) / topSamples.Length, "顶面采样超出画面。");

            int bestTop = BestIndex(topVotes);
            int bestTopVotes = bestTop >= 0 ? topVotes[bestTop] : 0;
            int neededTop = (int)Math.Ceiling(topInside * DecisionFraction);
            if (topEnough && bestTopVotes >= neededTop && bestTopVotes > topEmpty && bestTopVotes > topUnknown)
                return new ObservedCell(new BoardCell(Occupancy.Occupied, targets[bestTop].Id), (double)bestTopVotes / topSamples.Length);

            int bestFloor = BestIndex(floorVotes);
            int bestFloorVotes = bestFloor >= 0 ? floorVotes[bestFloor] : 0;
            int neededFloor = (int)Math.Ceiling(floorInside * DecisionFraction);

            bool hasStrongProjection = Math.Max(floorLocalProj.R, Math.Max(floorLocalProj.G, floorLocalProj.B)) >= 0.08 ||
                Math.Max(topLocalProj.R, Math.Max(topLocalProj.G, topLocalProj.B)) >= 0.08;
            if (topEnough && hasStrongProjection && bestTop >= 0)
            {
                int secondTopVotes = SecondBestCount(topVotes, bestTop);
                // Glare carries no reliable surface color. Require a consistent strip of surviving
                // samples (at least one row on the 7x7 camera grid), never a lone colored speck.
                int readable = topInside - topGlare;
                int minStrip = Math.Max(3, (int)Math.Ceiling(Math.Sqrt(topInside)));
                if (topGlare > 0 && bestTopVotes >= minStrip && bestTopVotes * 3 >= readable * 2)
                    return new ObservedCell(new BoardCell(Occupancy.Occupied, targets[bestTop].Id),
                        (double)bestTopVotes / topSamples.Length);
                int occludedBrickNeeded = Math.Max(2, (int)Math.Ceiling(topInside * ProjectedBrickMinFraction));
                if (topInside == 1) occludedBrickNeeded = 1;
                if (bestTopVotes >= occludedBrickNeeded &&
                    bestTopVotes >= (int)Math.Ceiling(topEmpty * 0.45) &&
                    bestTopVotes >= secondTopVotes * 2)
                    return new ObservedCell(new BoardCell(Occupancy.Occupied, targets[bestTop].Id), (double)bestTopVotes / topSamples.Length);
            }

            // A real removal can leave a projected highlight on the table. Count that light
            // only after checking surviving brick evidence, and never as confidence in removal.
            int floorSupport = floorEmpty + floorGlare;
            if (floorEnough && topClipped < neededTop && floorSupport >= neededFloor && floorSupport > bestFloorVotes && floorSupport > floorUnknown)
                return new ObservedCell(BoardCell.Empty, (double)floorEmpty / floorSamples.Length);

            bool hasActiveProjection = Math.Max(floorLocalProj.R, Math.Max(floorLocalProj.G, floorLocalProj.B)) >= 0.015 ||
                Math.Max(topLocalProj.R, Math.Max(topLocalProj.G, topLocalProj.B)) >= 0.015;
            int relaxedEmptyNeeded = Math.Max(1, (int)Math.Ceiling(floorInside * ProjectedEmptyMinFraction));
            if (floorEnough && hasActiveProjection && topClipped < neededTop &&
                bestTopVotes <= 1 && bestFloorVotes <= 1 &&
                floorEmpty >= relaxedEmptyNeeded && floorEmpty > bestFloorVotes * 2)
                return new ObservedCell(BoardCell.Empty, (double)floorEmpty / floorSamples.Length);

            if (topClipped >= neededTop || floorClipped >= neededFloor)
                return new ObservedCell(BoardCell.Unknown, (double)Math.Max(bestTopVotes, floorEmpty) / topSamples.Length, "投影过曝。");
            return new ObservedCell(BoardCell.Unknown, (double)Math.Max(bestTopVotes, floorEmpty) / topSamples.Length, "格内颜色不稳定。");
        }

        private static void EvaluateSamples(
            RgbImage image,
            GridSample[] samples,
            int cell,
            BrickTarget[] targets,
            SpatialPhotometricProfile profile,
            CellProjection projection,
            LinearRgb localProj,
            double maxEmptyChroma,
            double minMargin,
            out int inside,
            out int empty,
            out int unknown,
            out int clipped,
            out int glare,
            out int[] votes)
        {
            inside = 0;
            empty = 0;
            unknown = 0;
            clipped = 0;
            glare = 0;
            votes = new int[targets.Length];
            if (samples == null) return;

            for (int i = 0; i < samples.Length; i++)
            {
                GridSample sample = samples[i];
                if (!sample.InFront || !image.TryRead(sample.PixelX, sample.PixelY, out byte r, out byte g, out byte b))
                    continue;
                inside++;
                double cr = 0, cg = 0, cb = 0;
                projection?.At(cell, i, out cr, out cg, out cb);
                int result = ClassifySample(
                    new RgbColor(r, g, b),
                    cell,
                    cr, cg, cb,
                    localProj,
                    targets,
                    profile,
                    maxEmptyChroma,
                    minMargin);
                if (result >= 0) votes[result]++;
                else if (result == (int)PixelClass.Empty) empty++;
                else if (result == (int)PixelClass.ProjectedGlare) glare++;
                else if (result == (int)PixelClass.Clipped) { clipped++; unknown++; }
                else unknown++;
            }
        }

        private static int ClassifySample(
            RgbColor pixel,
            int cell,
            double commandRed,
            double commandGreen,
            double commandBlue,
            LinearRgb localProj,
            BrickTarget[] targets,
            SpatialPhotometricProfile profile,
            double maxEmptyChroma,
            double minMargin)
        {
            LinearRgb camera = profile.Decode(pixel);
            bool anyClipped = camera.R >= SpatialPhotometricProfile.ClipLevel ||
                camera.G >= SpatialPhotometricProfile.ClipLevel ||
                camera.B >= SpatialPhotometricProfile.ClipLevel;

            double obsR = Math.Max(0, camera.R - profile.Bias.R);
            double obsG = Math.Max(0, camera.G - profile.Bias.G);
            double obsB = Math.Max(0, camera.B - profile.Bias.B);
            double obsMax = Math.Max(obsR, Math.Max(obsG, obsB));
            if (obsMax < MinimumLinearSignal) return (int)PixelClass.Unknown;

            profile.GetCellIllumination(cell, commandRed, commandGreen, commandBlue,
                out LinearRgb ambient, out LinearRgb projected, out LinearRgb total);
            double localProjMax = Math.Max(localProj.R, Math.Max(localProj.G, localProj.B));
            double pointProjMax = Math.Max(projected.R, Math.Max(projected.G, projected.B));
            double minAmbRatio = Math.Min(obsR / ambient.R, Math.Min(obsG / ambient.G, obsB / ambient.B));

            if (anyClipped)
            {
                if (minAmbRatio < 0.55)
                {
                    int clippedFull = ClassifyRecovered(obsR / total.R, obsG / total.G, obsB / total.B,
                        targets, maxEmptyChroma, minMargin, out _, out _, out _, out _);
                    if (clippedFull >= 0) return clippedFull;
                    if (Math.Max(ambient.R, Math.Max(ambient.G, ambient.B)) >= 0.015)
                    {
                        int clippedAmb = ClassifyRecovered(obsR / ambient.R, obsG / ambient.G, obsB / ambient.B,
                            targets, maxEmptyChroma, minMargin, out _, out _, out _, out _);
                        if (clippedAmb >= 0) return clippedAmb;
                    }
                }
                if (pointProjMax >= 0.08 &&
                    TryMatchSpecularBrick(obsR / total.R, obsG / total.G, obsB / total.B,
                        targets, maxEmptyChroma, minMargin, out int clippedSpecBrick))
                    return clippedSpecBrick;
                if (localProjMax >= 0.08 && minAmbRatio >= 0.65)
                    return (int)PixelClass.ProjectedGlare;
                return (int)PixelClass.Clipped;
            }

            // Pass 1: Full illumination (ambient + projector) recovery in CIE L*a*b* chromaticity.
            double recR = obsR / total.R;
            double recG = obsG / total.G;
            double recB = obsB / total.B;
            double maxRec = Math.Max(recR, Math.Max(recG, recB));
            int fullMatch = ClassifyRecovered(
                recR, recG, recB,
                targets, maxEmptyChroma, minMargin, out double fullDist, out _, out _, out _);
            if (fullMatch == (int)PixelClass.Empty)
                return (int)PixelClass.Empty;
            // Only accept a tight Pass 1 brick immediately when total projection bounds the observation
            // (maxRec <= 1.35); otherwise let empty-table lagged-projection checks run first.
            if (fullMatch >= 0 && fullDist <= TightBrickMatchLabDistance && maxRec <= 1.35)
                return fullMatch;

            // Pass 2: Dynamic shadow on empty table (either ambient or projector light attenuated independently).
            if (IsShadowedEmptyTable(obsR, obsG, obsB, ambient, projected))
                return (int)PixelClass.Empty;

            // Specular-desaturation recovery for glossy plastic bricks illuminated by bright projection glyphs
            // (e.g. Tower rings/icons or ChangeHighlight rings raising specular floor across all channels).
            double maxAmbRatio = Math.Max(obsR / ambient.R, Math.Max(obsG / ambient.G, obsB / ambient.B));
            if (pointProjMax >= 0.04 && maxAmbRatio >= 0.65 &&
                TryMatchSpecularBrick(recR, recG, recB, targets, maxEmptyChroma, minMargin, out int specBrick))
                return specBrick;

            // Pass 3: Lagged/blurred projection additive check when fullMatch failed or observation exceeds
            // predicted total (meaning external uncompensated projected light hit empty neutral table).
            if (localProjMax >= 0.015 && minAmbRatio >= 0.55 &&
                (fullMatch < 0 || maxRec > 1.35) &&
                MatchesProjectedEffectOnEmptyTable(obsR, obsG, obsB, ambient, projected, localProj, minAmbRatio))
                return (int)PixelClass.Empty;

            if (fullMatch >= 0 && fullDist <= TightBrickMatchLabDistance)
                return fullMatch;

            // Pass 4: Projector shadow (ambient-only illumination remains, handling both shadowed bricks
            // and shadowed empty cells with slight neighboring brick color bounce).
            if (Math.Max(ambient.R, Math.Max(ambient.G, ambient.B)) >= 0.015)
            {
                double ambMag = Math.Max(obsR / ambient.R, Math.Max(obsG / ambient.G, obsB / ambient.B));
                int ambientMatch = ClassifyRecovered(
                    obsR / ambient.R, obsG / ambient.G, obsB / ambient.B,
                    targets, maxEmptyChroma, minMargin,
                    out _, out double ambEmptyDist, out _, out double ambBestBrickDist);
                if (ambientMatch >= 0)
                    return ambientMatch;
                if (ambientMatch == (int)PixelClass.Empty && ambMag <= 1.35)
                    return (int)PixelClass.Empty;
                if (ambMag <= 1.50 && minAmbRatio >= 0.22 * ambMag &&
                    ambEmptyDist <= 36.0 && ambBestBrickDist >= Math.Max(ambEmptyDist * 1.65, 32.0))
                    return (int)PixelClass.Empty;
            }

            // Pass 5: Mildly shadowed empty table under lagged/blurred projection (when fullMatch did not find a brick).
            if (fullMatch < 0 && localProjMax >= 0.015 &&
                MatchesProjectedEffectOnEmptyTable(obsR, obsG, obsB, ambient, projected, localProj, minAmbRatio))
                return (int)PixelClass.Empty;

            return fullMatch >= 0 ? fullMatch : (int)PixelClass.Unknown;
        }

        private static int ClassifyRecovered(
            double recR,
            double recG,
            double recB,
            BrickTarget[] targets,
            double maxEmptyChroma,
            double minMargin,
            out double matchedDistance,
            out double emptyDist,
            out int bestBrick,
            out double bestBrickDist)
        {
            matchedDistance = double.PositiveInfinity;
            emptyDist = double.PositiveInfinity;
            bestBrick = -1;
            bestBrickDist = double.PositiveInfinity;
            double mag = Math.Max(recR, Math.Max(recG, recB));
            if (mag < 0.03 || double.IsNaN(mag) || double.IsInfinity(mag))
                return (int)PixelClass.Unknown;

            var normalized = new LinearRgb(
                ClampUnit(recR / mag),
                ClampUnit(recG / mag),
                ClampUnit(recB / mag));
            LabColor lab = LabColor.FromLinearRgb(normalized);

            emptyDist = mag >= 0.03 && mag <= 2.20
                ? lab.ChromaticityDistanceTo(LabColor.Neutral)
                : double.PositiveInfinity;

            int best = -1;
            double bestDist = emptyDist;
            double secondDist = double.PositiveInfinity;

            for (int i = 0; i < targets.Length; i++)
            {
                BrickTarget target = targets[i];
                double minMag = Math.Min(0.04, 0.04 * target.Magnitude);
                double maxMag = Math.Max(12.0, 4.0 * target.Magnitude);
                if (mag < minMag || mag > maxMag) continue;
                double dist = lab.ChromaticityDistanceTo(target.Lab);
                if (dist < bestBrickDist)
                {
                    bestBrickDist = dist;
                    bestBrick = i;
                }
                if (dist < bestDist)
                {
                    secondDist = bestDist;
                    bestDist = dist;
                    best = i;
                }
                else if (dist < secondDist)
                {
                    secondDist = dist;
                }
            }

            double maxAllowed = best < 0 ? maxEmptyChroma : targets[best].MaxDistance;
            if (bestDist > maxAllowed || secondDist - bestDist < minMargin)
                return (int)PixelClass.Unknown;

            matchedDistance = bestDist;
            return best;
        }

        private static bool MatchesProjectedEffectOnEmptyTable(
            double obsR,
            double obsG,
            double obsB,
            LinearRgb ambient,
            LinearRgb pointProjected,
            LinearRgb localProj,
            double minAmbRatio)
        {
            if (minAmbRatio < 0.18) return false;
            double sa = minAmbRatio < 0.18 ? 0.18 : minAmbRatio > 1.15 ? 1.15 : minAmbRatio;
            double exR = Math.Max(0.0, obsR - sa * ambient.R);
            double exG = Math.Max(0.0, obsG - sa * ambient.G);
            double exB = Math.Max(0.0, obsB - sa * ambient.B);
            double capR = 1.65 * Math.Max(pointProjected.R, localProj.R) + 0.06 * ambient.R + 0.02;
            double capG = 1.65 * Math.Max(pointProjected.G, localProj.G) + 0.06 * ambient.G + 0.02;
            double capB = 1.65 * Math.Max(pointProjected.B, localProj.B) + 0.06 * ambient.B + 0.02;
            double overR = Math.Max(0.0, exR - capR);
            double overG = Math.Max(0.0, exG - capG);
            double overB = Math.Max(0.0, exB - capB);
            double obsNorm = Math.Sqrt(obsR * obsR + obsG * obsG + obsB * obsB);
            double relOverflow = Math.Sqrt(overR * overR + overG * overG + overB * overB) / Math.Max(0.03, obsNorm);
            return relOverflow <= MaxProjectedOverflowResidual;
        }

        private static LinearRgb[] BuildLocalProjectionEnvelopes(
            BoardDefinition definition,
            GridSample[][] samples,
            CellProjection projection,
            SpatialPhotometricProfile profile)
        {
            int cellCount = definition.CellCount;
            var cellMax = new LinearRgb[cellCount];
            if (projection == null || samples == null) return cellMax;

            for (int cell = 0; cell < cellCount; cell++)
            {
                int sampleCount = samples[cell] == null ? 0 : samples[cell].Length;
                double maxR = 0, maxG = 0, maxB = 0;
                for (int s = 0; s < sampleCount; s++)
                {
                    projection.At(cell, s, out double cr, out double cg, out double cb);
                    profile.GetCellIllumination(cell, cr, cg, cb, out _, out LinearRgb proj, out _);
                    if (proj.R > maxR) maxR = proj.R;
                    if (proj.G > maxG) maxG = proj.G;
                    if (proj.B > maxB) maxB = proj.B;
                }
                cellMax[cell] = new LinearRgb(maxR, maxG, maxB);
            }

            var envelopes = new LinearRgb[cellCount];
            int width = definition.Width;
            int height = definition.Height;
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                {
                    int idx = definition.Index(x, y);
                    double mr = cellMax[idx].R, mg = cellMax[idx].G, mb = cellMax[idx].B;
                    void IncludeNeighbor(int nx, int ny)
                    {
                        if (nx < 0 || ny < 0 || nx >= width || ny >= height) return;
                        LinearRgb n = cellMax[definition.Index(nx, ny)];
                        mr = Math.Max(mr, n.R * 0.75);
                        mg = Math.Max(mg, n.G * 0.75);
                        mb = Math.Max(mb, n.B * 0.75);
                    }
                    IncludeNeighbor(x - 1, y);
                    IncludeNeighbor(x + 1, y);
                    IncludeNeighbor(x, y - 1);
                    IncludeNeighbor(x, y + 1);
                    envelopes[idx] = new LinearRgb(mr, mg, mb);
                }
            return envelopes;
        }

        // Tests whether obs is well explained by obs ≈ s_amb * ambient + s_proj * projected
        // with 0 <= s_amb, s_proj <= 1.25 (handles projector shadows and ambient shadows on neutral table).
        private static bool IsShadowedEmptyTable(double obsR, double obsG, double obsB, LinearRgb ambient, LinearRgb projected)
        {
            double ar = ambient.R, ag = ambient.G, ab = ambient.B;
            double pr = projected.R, pg = projected.G, pb = projected.B;

            double obsNorm = Math.Sqrt(obsR * obsR + obsG * obsG + obsB * obsB);
            double minResSq = double.PositiveInfinity;
            bool valid = false;

            void EvaluateCandidate(double sa, double sp)
            {
                sa = ClampShadowScale(sa);
                sp = ClampShadowScale(sp);
                if (sa < 0.08 && sp < 0.08) return;
                double dr = obsR - (sa * ar + sp * pr);
                double dg = obsG - (sa * ag + sp * pg);
                double db = obsB - (sa * ab + sp * pb);
                double sq = dr * dr + dg * dg + db * db;
                if (sq < minResSq)
                {
                    minResSq = sq;
                    valid = true;
                }
            }

            double aa = ar * ar + ag * ag + ab * ab;
            double pp = pr * pr + pg * pg + pb * pb;
            double ap = ar * pr + ag * pg + ab * pb;
            double ao = ar * obsR + ag * obsG + ab * obsB;
            double po = pr * obsR + pg * obsG + pb * obsB;

            if (aa > 1e-10) EvaluateCandidate(ao / aa, 0);
            if (pp > 1e-10) EvaluateCandidate(0, po / pp);
            double det = aa * pp - ap * ap;
            if (det > 1e-10)
            {
                double sa = (ao * pp - ap * po) / det;
                double sp = (aa * po - ap * ao) / det;
                EvaluateCandidate(sa, sp);
            }
            // Also check constrained boundary s_amb = 1.0 or s_proj = 1.0 when clamped
            if (pp > 1e-10) EvaluateCandidate(1.0, (po - ap) / pp);
            if (aa > 1e-10) EvaluateCandidate((ao - ap) / aa, 1.0);

            if (!valid) return false;
            double relRes = Math.Sqrt(minResSq) / Math.Max(0.03, obsNorm);
            return relRes <= MaxShadowEmptyResidual;
        }

        private static bool TryMatchSpecularBrick(
            double recR,
            double recG,
            double recB,
            BrickTarget[] targets,
            double maxEmptyChroma,
            double minMargin,
            out int matchedBrick)
        {
            matchedBrick = -1;
            double maxRec = Math.Max(recR, Math.Max(recG, recB));
            double minRec = Math.Min(recR, Math.Min(recG, recB));
            if (maxRec < 0.08 || maxRec > 1.35 || minRec <= 0.05 || maxRec - minRec < 0.22 * maxRec)
                return false;

            double sub = 0.80 * minRec;
            int match = ClassifyRecovered(
                recR - sub, recG - sub, recB - sub,
                targets, maxEmptyChroma, minMargin,
                out double dist, out _, out _, out _);
            if (match >= 0 && dist <= SpecularBrickMaxLabDistance)
            {
                matchedBrick = match;
                return true;
            }
            return false;
        }

        private static int SecondBestCount(int[] votes, int bestIndex)
        {
            if (votes == null) return 0;
            int second = 0;
            for (int i = 0; i < votes.Length; i++)
                if (i != bestIndex && votes[i] > second) second = votes[i];
            return second;
        }

        private static int BestIndex(int[] votes)
        {
            if (votes == null || votes.Length == 0) return -1;
            int best = 0;
            for (int i = 1; i < votes.Length; i++)
                if (votes[i] > votes[best]) best = i;
            return best;
        }

        private static double ClampShadowScale(double value) => value < 0 ? 0 : value > 1.25 ? 1.25 : value;
        private static double ClampUnit(double value) => value < 0 ? 0 : value > 1 ? 1 : value;

        private static FrameObservation Reject(BoardDefinition definition, VisionCalibration calibration, string frameId,
            string sessionId, long sequence, DateTimeOffset capturedAtUtc, string reason) =>
            new FrameObservation(definition, frameId, sessionId, sequence, capturedAtUtc, calibration.CalibrationId, null, false, reason);
    }
}
