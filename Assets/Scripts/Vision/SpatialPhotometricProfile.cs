using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace Brick2Life.Vision
{
    // Per-cell spatial photometric baseline for a locked-exposure physical camera under active projection.
    // Captures local ambient (tableBlack) and projector gain (tableWhite - tableBlack) per cell so
    // projector vignetting, hotspots, and fixed mount shadows cancel out during reflectance recovery.
    public sealed class SpatialPhotometricProfile
    {
        public const double ClipLevel = 0.985;
        public const double MaxRelativeReflectance = 6.0;

        public string CalibrationId { get; }
        public bool ExposureLocked { get; }
        public double ResponseGamma { get; }
        public double WhiteCommandLevel { get; }
        public LinearRgb Bias { get; }
        public IReadOnlyList<LinearRgb> TableBlack { get; }
        public IReadOnlyList<LinearRgb> TableWhite { get; }
        public IReadOnlyList<LinearRgb> RelativeColorReflectance { get; }
        public IReadOnlyList<LinearRgb> RelativeColorChromaticity { get; }
        public IReadOnlyList<double> RelativeColorMagnitude { get; }
        public int ContaminatedCellCount { get; }

        private SpatialPhotometricProfile(
            string calibrationId,
            bool exposureLocked,
            double responseGamma,
            double whiteCommandLevel,
            LinearRgb bias,
            IReadOnlyList<LinearRgb> tableBlack,
            IReadOnlyList<LinearRgb> tableWhite,
            IReadOnlyList<LinearRgb> relativeColorReflectance,
            IReadOnlyList<LinearRgb> relativeColorChromaticity,
            IReadOnlyList<double> relativeColorMagnitude,
            int contaminatedCellCount)
        {
            CalibrationId = calibrationId;
            ExposureLocked = exposureLocked;
            ResponseGamma = responseGamma;
            WhiteCommandLevel = whiteCommandLevel;
            Bias = bias;
            TableBlack = tableBlack;
            TableWhite = tableWhite;
            RelativeColorReflectance = relativeColorReflectance;
            RelativeColorChromaticity = relativeColorChromaticity;
            RelativeColorMagnitude = relativeColorMagnitude;
            ContaminatedCellCount = contaminatedCellCount;
        }

        public static SpatialPhotometricProfile Create(
            string calibrationId,
            bool exposureLocked,
            LinearRgb bias,
            IReadOnlyList<LinearRgb> tableBlack,
            IReadOnlyList<LinearRgb> tableWhite,
            IReadOnlyList<LinearRgb> relativeColorReflectance,
            double whiteCommandLevel = 1.0,
            double responseGamma = 2.2)
        {
            if (relativeColorReflectance == null || relativeColorReflectance.Count == 0)
                throw new ArgumentException("Each brick color needs a calibrated relative reflectance.", nameof(relativeColorReflectance));
            var chromaticities = new LinearRgb[relativeColorReflectance.Count];
            var magnitudes = new double[relativeColorReflectance.Count];
            for (int i = 0; i < relativeColorReflectance.Count; i++)
            {
                LinearRgb r = relativeColorReflectance[i];
                double mag = Math.Max(r.R, Math.Max(r.G, r.B));
                magnitudes[i] = mag;
                chromaticities[i] = mag > 1e-9
                    ? new LinearRgb(r.R / mag, r.G / mag, r.B / mag)
                    : new LinearRgb(0, 0, 0);
            }
            return CreateWithChromaticity(
                calibrationId,
                exposureLocked,
                bias,
                tableBlack,
                tableWhite,
                relativeColorReflectance,
                chromaticities,
                magnitudes,
                whiteCommandLevel,
                responseGamma,
                0);
        }

        private static SpatialPhotometricProfile CreateWithChromaticity(
            string calibrationId,
            bool exposureLocked,
            LinearRgb bias,
            IReadOnlyList<LinearRgb> tableBlack,
            IReadOnlyList<LinearRgb> tableWhite,
            IReadOnlyList<LinearRgb> relativeColorReflectance,
            IReadOnlyList<LinearRgb> relativeColorChromaticity,
            IReadOnlyList<double> relativeColorMagnitude,
            double whiteCommandLevel,
            double responseGamma,
            int contaminatedCellCount)
        {
            if (string.IsNullOrWhiteSpace(calibrationId))
                throw new ArgumentException("Calibration ID is required.", nameof(calibrationId));
            if (!exposureLocked)
                throw new InvalidOperationException("真实相机必须锁定曝光、增益和白平衡。");
            if (double.IsNaN(responseGamma) || double.IsInfinity(responseGamma) || responseGamma < 0.1 || responseGamma > 4.0)
                throw new ArgumentOutOfRangeException(nameof(responseGamma));
            if (double.IsNaN(whiteCommandLevel) || double.IsInfinity(whiteCommandLevel) || whiteCommandLevel <= 0.05 || whiteCommandLevel > 1.0)
                throw new ArgumentOutOfRangeException(nameof(whiteCommandLevel));
            if (tableBlack == null || tableWhite == null || tableBlack.Count == 0 || tableBlack.Count != tableWhite.Count)
                throw new ArgumentException("Table black and white baselines must cover the same non-empty cell count.");
            if (relativeColorReflectance == null || relativeColorReflectance.Count == 0)
                throw new ArgumentException("Each brick color needs a calibrated relative reflectance.", nameof(relativeColorReflectance));

            return new SpatialPhotometricProfile(
                calibrationId,
                true,
                responseGamma,
                whiteCommandLevel,
                bias,
                new ReadOnlyCollection<LinearRgb>(new List<LinearRgb>(tableBlack)),
                new ReadOnlyCollection<LinearRgb>(new List<LinearRgb>(tableWhite)),
                new ReadOnlyCollection<LinearRgb>(new List<LinearRgb>(relativeColorReflectance)),
                new ReadOnlyCollection<LinearRgb>(new List<LinearRgb>(relativeColorChromaticity)),
                new ReadOnlyCollection<double>(new List<double>(relativeColorMagnitude)),
                contaminatedCellCount);
        }

        // Builds a fallback uniform spatial profile when only a single background sample is available
        // (before running the 2-frame black/white projector photometric scan).
        public static SpatialPhotometricProfile FromUniformBackground(
            string calibrationId,
            int cellCount,
            RgbColor background,
            IReadOnlyList<ColorSwatch> swatches,
            double responseGamma = 2.2)
        {
            if (cellCount <= 0) throw new ArgumentOutOfRangeException(nameof(cellCount));
            if (swatches == null || swatches.Count == 0)
                throw new ArgumentException("At least one brick swatch is required.", nameof(swatches));

            var bias = new LinearRgb(0, 0, 0);
            LinearRgb bgLinear = Decode(background, responseGamma);
            double bgFloor = 1e-3;
            var bgSafe = new LinearRgb(
                Math.Max(bgFloor, bgLinear.R),
                Math.Max(bgFloor, bgLinear.G),
                Math.Max(bgFloor, bgLinear.B));
            var tableBlack = new LinearRgb[cellCount];
            var tableWhite = new LinearRgb[cellCount];
            for (int i = 0; i < cellCount; i++)
            {
                tableBlack[i] = bgSafe;
                tableWhite[i] = bgSafe;
            }
            var relative = new LinearRgb[swatches.Count];
            var chromaticities = new LinearRgb[swatches.Count];
            var magnitudes = new double[swatches.Count];
            for (int i = 0; i < swatches.Count; i++)
            {
                LinearRgb sw = Decode(swatches[i].Value, responseGamma);
                NormalizeRelativeRatio(
                    sw.R / bgSafe.R,
                    sw.G / bgSafe.G,
                    sw.B / bgSafe.B,
                    out relative[i],
                    out chromaticities[i],
                    out magnitudes[i]);
            }
            return CreateWithChromaticity(
                calibrationId, true, bias, tableBlack, tableWhite, relative, chromaticities, magnitudes, 1.0, responseGamma, 0);
        }

        // Fits per-cell spatial ambient and projector response from empty-board black and white captures.
        public static SpatialPhotometricProfile Fit(
            string calibrationId,
            LinearRgb bias,
            IReadOnlyList<RgbColor> tableUnderBlack,
            IReadOnlyList<RgbColor> tableUnderWhite,
            IReadOnlyList<ColorSwatch> swatchesUnderAmbient,
            IReadOnlyList<int> swatchCells = null,
            bool exposureLocked = true,
            double whiteCommandLevel = 1.0,
            double responseGamma = 2.2)
        {
            if (!exposureLocked)
                throw new InvalidOperationException("真实相机必须锁定曝光、增益和白平衡后再标定。");
            if (tableUnderBlack == null || tableUnderWhite == null || tableUnderBlack.Count == 0 ||
                tableUnderBlack.Count != tableUnderWhite.Count)
                throw new ArgumentException("黑白投影空盘采样数量必须一致且非空。");
            if (swatchesUnderAmbient == null || swatchesUnderAmbient.Count == 0)
                throw new ArgumentException("必须提供积木色样。", nameof(swatchesUnderAmbient));
            if (swatchCells != null && swatchCells.Count != swatchesUnderAmbient.Count)
                throw new ArgumentException("色样格位数量与色样数量不一致。", nameof(swatchCells));

            int count = tableUnderBlack.Count;
            var black = new LinearRgb[count];
            var white = new LinearRgb[count];
            var clippedCells = new bool[count];
            int clippedCount = 0;
            double maxAmbient = 0;
            double totalAdded = 0;
            double validGainR = 0, validGainG = 0, validGainB = 0;
            int validGainCount = 0;
            for (int i = 0; i < count; i++)
            {
                LinearRgb b = Decode(tableUnderBlack[i], responseGamma);
                LinearRgb w = Decode(tableUnderWhite[i], responseGamma);
                double ar = Math.Max(1e-4, b.R - bias.R);
                double ag = Math.Max(1e-4, b.G - bias.G);
                double ab = Math.Max(1e-4, b.B - bias.B);
                maxAmbient = Math.Max(maxAmbient, Math.Max(ar, Math.Max(ag, ab)));

                bool isClipped = w.R >= ClipLevel || w.G >= ClipLevel || w.B >= ClipLevel;
                if (isClipped)
                {
                    clippedCells[i] = true;
                    clippedCount++;
                }
                else
                {
                    validGainR += Math.Max(0.0, w.R - b.R);
                    validGainG += Math.Max(0.0, w.G - b.G);
                    validGainB += Math.Max(0.0, w.B - b.B);
                    validGainCount++;
                }

                double wr = Math.Max(b.R, w.R);
                double wg = Math.Max(b.G, w.G);
                double wb = Math.Max(b.B, w.B);
                totalAdded += (w.R - b.R) + (w.G - b.G) + (w.B - b.B);
                black[i] = b;
                white[i] = new LinearRgb(wr, wg, wb);
            }
            if (clippedCount > count / 4 || validGainCount == 0)
                throw new InvalidOperationException("白场投影标定大片过曝，请调低相机曝光或投影增益后再校准。");
            if (clippedCount > 0)
            {
                double avgR = validGainR / validGainCount;
                double avgG = validGainG / validGainCount;
                double avgB = validGainB / validGainCount;
                for (int i = 0; i < count; i++)
                {
                    if (!clippedCells[i]) continue;
                    // Replace isolated specular/hotspot clipped cells using average valid gain without exceeding ClipLevel.
                    white[i] = new LinearRgb(
                        Math.Min(ClipLevel - 0.005, black[i].R + avgR),
                        Math.Min(ClipLevel - 0.005, black[i].G + avgG),
                        Math.Min(ClipLevel - 0.005, black[i].B + avgB));
                }
            }
            if (maxAmbient < 1e-3)
                throw new InvalidOperationException("全黑投影下棋盘几乎无环境光信号，请提高环境照明或曝光。");
            if (totalAdded / (count * 3.0) <= 0.002)
                throw new InvalidOperationException("白场投影未比黑场更亮，请确认投影输出已开启且曝光已锁定。");

            LinearRgb medianBlack = MedianColor(black);
            int contaminatedCount = RepairContaminatedCells(black, white, clippedCells, medianBlack, out LinearRgb cleanMedianBlack);

            var relative = new LinearRgb[swatchesUnderAmbient.Count];
            var chromaticities = new LinearRgb[swatchesUnderAmbient.Count];
            var magnitudes = new double[swatchesUnderAmbient.Count];
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < swatchesUnderAmbient.Count; i++)
            {
                ColorSwatch swatch = swatchesUnderAmbient[i];
                if (swatch == null || !seen.Add(swatch.Id))
                    throw new ArgumentException("标定颜色必须唯一。", nameof(swatchesUnderAmbient));

                int cell = swatchCells != null && swatchCells[i] >= 0 && swatchCells[i] < count ? swatchCells[i] : -1;
                LinearRgb refBlack = cell >= 0 ? black[cell] : cleanMedianBlack;
                LinearRgb sw = Decode(swatch.Value, responseGamma);
                double refR = Math.Max(1e-3, refBlack.R - bias.R);
                double refG = Math.Max(1e-3, refBlack.G - bias.G);
                double refB = Math.Max(1e-3, refBlack.B - bias.B);
                NormalizeRelativeRatio(
                    (sw.R - bias.R) / refR,
                    (sw.G - bias.G) / refG,
                    (sw.B - bias.B) / refB,
                    out relative[i],
                    out chromaticities[i],
                    out magnitudes[i]);
            }
            return CreateWithChromaticity(
                calibrationId, true, bias, black, white, relative, chromaticities, magnitudes, whiteCommandLevel, responseGamma, contaminatedCount);
        }

        public LinearRgb Decode(RgbColor color) => Decode(color, ResponseGamma);

        public static LinearRgb Decode(RgbColor color, double gamma) => new LinearRgb(
            Math.Pow(color.R / 255.0, gamma),
            Math.Pow(color.G / 255.0, gamma),
            Math.Pow(color.B / 255.0, gamma));

        public void GetCellIllumination(
            int cell,
            double commandRed,
            double commandGreen,
            double commandBlue,
            out LinearRgb ambient,
            out LinearRgb projected,
            out LinearRgb total)
        {
            LinearRgb b = TableBlack[cell];
            LinearRgb w = TableWhite[cell];
            double ar = Math.Max(1e-4, b.R - Bias.R);
            double ag = Math.Max(1e-4, b.G - Bias.G);
            double ab = Math.Max(1e-4, b.B - Bias.B);
            double pr = Math.Max(0.0, w.R - b.R) / WhiteCommandLevel * ClampUnit(commandRed);
            double pg = Math.Max(0.0, w.G - b.G) / WhiteCommandLevel * ClampUnit(commandGreen);
            double pb = Math.Max(0.0, w.B - b.B) / WhiteCommandLevel * ClampUnit(commandBlue);
            ambient = new LinearRgb(ar, ag, ab);
            projected = new LinearRgb(pr, pg, pb);
            total = new LinearRgb(ar + pr, ag + pg, ab + pb);
        }

        private static int RepairContaminatedCells(
            LinearRgb[] black,
            LinearRgb[] white,
            bool[] clippedCells,
            LinearRgb medianBlack,
            out LinearRgb cleanMedianBlack)
        {
            int count = black.Length;
            LabColor medianLab = LabColor.FromLinearRgb(LabColor.NormalizeChromaticity(medianBlack));
            double medianMag = Math.Max(medianBlack.R, Math.Max(medianBlack.G, medianBlack.B));
            var contaminated = new bool[count];
            int contaminatedCount = 0;
            var cleanBlackList = new List<LinearRgb>(count);
            var cleanWhiteList = new List<LinearRgb>(count);

            for (int i = 0; i < count; i++)
            {
                LabColor lab = LabColor.FromLinearRgb(LabColor.NormalizeChromaticity(black[i]));
                double chromaShift = lab.ChromaticityDistanceTo(medianLab);
                double mag = Math.Max(black[i].R, Math.Max(black[i].G, black[i].B));
                bool isBrickOrShadow = chromaShift > 16.0 || (medianMag > 1e-3 && mag < 0.45 * medianMag && chromaShift > 8.0);
                if (isBrickOrShadow)
                {
                    contaminated[i] = true;
                    contaminatedCount++;
                }
                else
                {
                    cleanBlackList.Add(black[i]);
                    if (!clippedCells[i]) cleanWhiteList.Add(white[i]);
                }
            }

            if (cleanBlackList.Count == 0)
            {
                cleanMedianBlack = medianBlack;
                return contaminatedCount;
            }

            cleanMedianBlack = MedianColor(cleanBlackList.ToArray());
            LinearRgb cleanMedianWhite = cleanWhiteList.Count > 0 ? MedianColor(cleanWhiteList.ToArray()) : MedianColor(white);
            if (contaminatedCount == 0) return 0;

            int side = (int)Math.Round(Math.Sqrt(count));
            bool isSquareGrid = side * side == count;
            var origBlack = (LinearRgb[])black.Clone();
            var origWhite = (LinearRgb[])white.Clone();
            for (int i = 0; i < count; i++)
            {
                if (!contaminated[i]) continue;
                if (isSquareGrid)
                {
                    int x = i % side, y = i / side;
                    double br = 0, bg = 0, bb = 0, wr = 0, wg = 0, wb = 0;
                    int nb = 0, nw = 0;
                    void TryAddNeighbor(int nx, int ny)
                    {
                        if (nx < 0 || ny < 0 || nx >= side || ny >= side) return;
                        int ni = ny * side + nx;
                        if (contaminated[ni]) return;
                        br += origBlack[ni].R; bg += origBlack[ni].G; bb += origBlack[ni].B; nb++;
                        if (!clippedCells[ni])
                        {
                            wr += origWhite[ni].R; wg += origWhite[ni].G; wb += origWhite[ni].B; nw++;
                        }
                    }
                    TryAddNeighbor(x - 1, y); TryAddNeighbor(x + 1, y);
                    TryAddNeighbor(x, y - 1); TryAddNeighbor(x, y + 1);
                    black[i] = nb > 0 ? new LinearRgb(br / nb, bg / nb, bb / nb) : cleanMedianBlack;
                    white[i] = nw > 0 ? new LinearRgb(wr / nw, wg / nw, wb / nw) : cleanMedianWhite;
                }
                else
                {
                    black[i] = cleanMedianBlack;
                    white[i] = cleanMedianWhite;
                }
            }
            return contaminatedCount;
        }

        private static LinearRgb MedianColor(LinearRgb[] items)
        {
            var rs = new double[items.Length];
            var gs = new double[items.Length];
            var bs = new double[items.Length];
            for (int i = 0; i < items.Length; i++)
            {
                rs[i] = items[i].R;
                gs[i] = items[i].G;
                bs[i] = items[i].B;
            }
            Array.Sort(rs);
            Array.Sort(gs);
            Array.Sort(bs);
            int mid = items.Length / 2;
            return new LinearRgb(rs[mid], gs[mid], bs[mid]);
        }

        private static void NormalizeRelativeRatio(
            double rr,
            double rg,
            double rb,
            out LinearRgb clampedRelative,
            out LinearRgb chromaticity,
            out double magnitude)
        {
            double sr = double.IsNaN(rr) || double.IsInfinity(rr) || rr < 0 ? 0 : rr;
            double sg = double.IsNaN(rg) || double.IsInfinity(rg) || rg < 0 ? 0 : rg;
            double sb = double.IsNaN(rb) || double.IsInfinity(rb) || rb < 0 ? 0 : rb;
            magnitude = Math.Max(sr, Math.Max(sg, sb));
            chromaticity = magnitude > 1e-9
                ? new LinearRgb(sr / magnitude, sg / magnitude, sb / magnitude)
                : new LinearRgb(0, 0, 0);
            clampedRelative = new LinearRgb(ClampRelative(sr), ClampRelative(sg), ClampRelative(sb));
        }

        private static double ClampRelative(double value)
        {
            if (double.IsNaN(value) || double.IsInfinity(value)) return 0;
            if (value < 0) return 0;
            if (value > MaxRelativeReflectance) return MaxRelativeReflectance;
            return value;
        }

        private static double ClampUnit(double value) => value < 0 ? 0 : value > 1 ? 1 : value;
    }
}
