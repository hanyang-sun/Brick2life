#if UNITY_EDITOR_WIN || UNITY_STANDALONE_WIN
using System;
using System.Collections.Generic;
using Brick2Life.Core;
using Brick2Life.Simulation;
using Brick2Life.Vision;
using UnityEngine;

namespace Brick2Life.Feedback
{
    internal sealed class PhysicalPhotometricCalibration : IDisposable
    {
        // Use 0.60 mid-high neutral gray so linear projector gain is measured cleanly without
        // clipping bright projector hotspots or camera Gamma-lifted highlights.
        public const float ReferenceWhiteLevel = 0.60f;
        private const double SettleSeconds = 0.45;
        private const double FrameTimeoutSeconds = 4.0;
        private const int FramesPerPhase = 2;

        private readonly PhysicalBoardCamera camera;
        private readonly SimulationRealProjectorOutput output;
        private readonly BoardDefinition definition;
        private readonly GridSample[][] floorSamples;
        private readonly Texture2D whiteTexture;
        private readonly int targetDisplay;
        private readonly int[] blackR, blackG, blackB;
        private readonly int[] whiteR, whiteG, whiteB;

        private int phase; // 0 = black, 1 = white
        private int capturedFrames;
        private long lastSampledSequence;
        private double phaseStartedAt;
        private readonly List<(double time, double level)> rise = new List<(double, double)>();
        public double DelaySeconds { get; private set; }
        public int TargetDisplay => targetDisplay;

        public RgbColor[] TableBlack { get; private set; }
        public RgbColor[] TableWhite { get; private set; }
        public double WhiteCommandLevel => Math.Pow(ReferenceWhiteLevel, 2.2);
        public bool Completed { get; private set; }

        public PhysicalPhotometricCalibration(
            PhysicalBoardCamera camera,
            SimulationRealProjectorOutput output,
            BoardDefinition definition,
            Vector2[] corners)
        {
            this.camera = camera ?? throw new ArgumentNullException(nameof(camera));
            this.output = output ?? throw new ArgumentNullException(nameof(output));
            this.definition = definition ?? throw new ArgumentNullException(nameof(definition));
            if (!camera.HasLiveFrame) throw new InvalidOperationException("尚未收到 USB 相机画面。");
            if (!BoardPlaneMap.TryCreate(corners, out BoardPlaneMap map))
                throw new InvalidOperationException("请先框定棋盘四角。");

            targetDisplay = output.TargetDisplayIndex;
            var tempCal = new VisionCalibration("photometric-scan", new RgbColor(128, 128, 128),
                new[] { new ColorSwatch("probe", new RgbColor(200, 40, 40)) },
                surfaceY: 0, inset: 0.32, samplesPerAxis: 5);
            floorSamples = CameraProjection.CreateSamples(definition, tempCal, (double x, double y, double z, out double px, out double py) =>
            {
                Vector2 uv = map.Map((float)(x / (definition.Width * definition.CellSize)),
                    1f - (float)(z / (definition.Height * definition.CellSize)));
                px = uv.x * camera.Width - 0.5;
                py = uv.y * camera.Height - 0.5;
                return true;
            });

            whiteTexture = new Texture2D(1, 1, TextureFormat.RGBA32, false, true)
            {
                name = "PhotometricWhite85",
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp
            };
            whiteTexture.SetPixel(0, 0, new Color(ReferenceWhiteLevel, ReferenceWhiteLevel, ReferenceWhiteLevel, 1f));
            whiteTexture.Apply(false, false);

            int n = definition.CellCount;
            blackR = new int[n]; blackG = new int[n]; blackB = new int[n];
            whiteR = new int[n]; whiteG = new int[n]; whiteB = new int[n];
        }

        public void Start() => ShowPhase();

        public string Tick()
        {
            if (output == null || !output.isActiveAndEnabled || !output.OutputEnabled ||
                output.TargetDisplayIndex != targetDisplay)
                return "投影输出已改变，光度校准已停止。";
            if (!camera.HasLiveFrame)
                return "USB 相机画面中断，光度校准已停止。";

            double shownAt = output.CameraAlignmentPatternShownAt;
            if (Time.realtimeSinceStartupAsDouble - phaseStartedAt > FrameTimeoutSeconds)
                return double.IsPositiveInfinity(shownAt)
                    ? "没有投出光度参考图，请在扩展屏或真实投影窗口打开投影画面。"
                    : "等待相机新帧超时，请检查 USB 相机预览。";

            double elapsed = camera.LatestFrameAt - shownAt;
            if (camera.FrameSequence <= lastSampledSequence || elapsed <= 0 || (phase == 0 && elapsed < SettleSeconds))
                return null;
            if (!camera.TrySampleBoardCells(definition, floorSamples, out RgbColor[] medians))
                return null;

            lastSampledSequence = camera.FrameSequence;
            if (phase == 1) rise.Add((elapsed, Brightness(medians)));
            if (elapsed < SettleSeconds) return null;
            int[] accR = phase == 0 ? blackR : whiteR;
            int[] accG = phase == 0 ? blackG : whiteG;
            int[] accB = phase == 0 ? blackB : whiteB;
            for (int i = 0; i < medians.Length; i++)
            {
                accR[i] += medians[i].R;
                accG[i] += medians[i].G;
                accB[i] += medians[i].B;
            }
            capturedFrames++;
            if (capturedFrames < FramesPerPhase) return null;

            if (phase == 0)
            {
                phase = 1;
                ShowPhase();
                return null;
            }

            int n = definition.CellCount;
            TableBlack = new RgbColor[n];
            TableWhite = new RgbColor[n];
            for (int i = 0; i < n; i++)
            {
                TableBlack[i] = new RgbColor(
                    (byte)(blackR[i] / FramesPerPhase),
                    (byte)(blackG[i] / FramesPerPhase),
                    (byte)(blackB[i] / FramesPerPhase));
                TableWhite[i] = new RgbColor(
                    (byte)(whiteR[i] / FramesPerPhase),
                    (byte)(whiteG[i] / FramesPerPhase),
                    (byte)(whiteB[i] / FramesPerPhase));
            }
            DelaySeconds = ProjectionTimeline.EstimateDelay(Brightness(TableBlack), Brightness(TableWhite), rise);
            Completed = true;
            return "已完成 100 格黑白投影光度采集。";
        }

        private static double Brightness(RgbColor[] cells)
        {
            double total = 0;
            foreach (var c in cells) total += c.R + c.G + c.B;
            return total / (3 * cells.Length);
        }

        private void ShowPhase()
        {
            capturedFrames = 0;
            lastSampledSequence = camera.FrameSequence;
            phaseStartedAt = Time.realtimeSinceStartupAsDouble;
            output.ShowCameraAlignmentPattern(phase == 0 ? Texture2D.blackTexture : whiteTexture);
        }

        public void Dispose()
        {
            if (output != null) output.ShowCameraAlignmentPattern(null);
            if (whiteTexture != null) UnityEngine.Object.Destroy(whiteTexture);
        }
    }
}
#endif
