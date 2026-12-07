using System;
using Brick2Life.Application;
using Brick2Life.Simulation;
using Brick2Life.Vision;
using UnityEngine;

namespace Brick2Life.Feedback
{
    internal sealed class PhysicalProjectorAlignment : IDisposable
    {
        private const double SettleSeconds = 0.35;
        private const double BlackReferenceHoldSeconds = 0.6;
        private const double FrameTimeoutSeconds = 4;
        private static readonly string[] ProbeNames = { "左下", "右下", "右上", "左上", "中心" };
        private static readonly Vector2Int[] SampleOffsets =
        {
            Vector2Int.zero, new Vector2Int(-2, 0), new Vector2Int(2, 0),
            new Vector2Int(0, -2), new Vector2Int(0, 2),
            new Vector2Int(-2, -2), new Vector2Int(2, -2), new Vector2Int(-2, 2), new Vector2Int(2, 2)
        };

        private sealed class Sample
        {
            public WarpPoint CameraPoint;
            public int PixelIndex;
            public readonly int[] Brightness = new int[ProjectorBoardAlignment.PatternCount];
            private readonly int[] stripeFrames = new int[ProjectorBoardAlignment.CaptureFrameCount];

            public void Record(int pattern, int frame, int value)
            {
                if (frame == 0) Brightness[pattern] = value;
                if (pattern == 0) Brightness[pattern] = Math.Min(Brightness[pattern], value);
                else if (pattern == 1) Brightness[pattern] = Math.Max(Brightness[pattern], value);
                else
                {
                    stripeFrames[frame] = value;
                    if (frame == stripeFrames.Length - 1)
                    {
                        int minimum = Math.Min(stripeFrames[0], Math.Min(stripeFrames[1], stripeFrames[2]));
                        int maximum = Math.Max(stripeFrames[0], Math.Max(stripeFrames[1], stripeFrames[2]));
                        Brightness[pattern] = stripeFrames[0] + stripeFrames[1] + stripeFrames[2] - minimum - maximum;
                    }
                }
            }
        }

        private readonly PhysicalBoardCamera camera;
        private readonly SimulationRealProjectorOutput output;
        private readonly ProjectorWarpConfig originalConfig;
        private readonly VisionCalibration cameraCalibration;
        private readonly int targetDisplay;
        private readonly WarpPoint[] cameraCorners;
        private readonly Sample[][] probes;
        private readonly Texture2D patternTexture;
        private readonly Color32[] patternPixels;
        private readonly int[] probeContrast;
        private double patternStartedAt;
        private long lastSampledSequence;
        private int capturedFrames;
        private int patternIndex;

        public PhysicalProjectorAlignment(PhysicalBoardCamera camera, SimulationRealProjectorOutput output)
        {
            this.camera = camera;
            this.output = output;
            originalConfig = output.Config;
            cameraCalibration = camera.Calibration;
            targetDisplay = output.TargetDisplayIndex;
            BoardPlaneMap boardMap = camera.BoardMap;
            cameraCorners = new[]
            {
                Point(boardMap.Map(0, 1)), Point(boardMap.Map(1, 1)),
                Point(boardMap.Map(1, 0)), Point(boardMap.Map(0, 0))
            };
            probes = new Sample[ProjectorBoardAlignment.BoardProbes.Count][];
            probeContrast = new int[probes.Length];
            for (int i = 0; i < probes.Length; i++)
            {
                WarpPoint probe = ProjectorBoardAlignment.BoardProbes[i];
                Vector2 uv = boardMap.Map((float)probe.X, (float)(1 - probe.Y));
                probes[i] = SampleNeighborhood(uv, camera.Width, camera.Height);
            }
            const int size = ProjectorBoardAlignment.BandCount;
            patternTexture = new Texture2D(size, size, TextureFormat.RGBA32, false, true)
            {
                name = "Physical Projector Alignment",
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp
            };
            patternPixels = new Color32[size * size];
        }

        public void Start() => ShowPattern();

        public string Tick()
        {
            if (output == null || !output.isActiveAndEnabled || !output.OutputEnabled ||
                output.TargetDisplayIndex != targetDisplay || !ReferenceEquals(originalConfig, output.Config))
                return "投影输出已改变，校准已停止。";
            if (!camera.Ready || !ReferenceEquals(camera.Calibration, cameraCalibration))
                return "相机标定或取流已改变，请重新开始投影对齐。";

            double shownAt = output.CameraAlignmentPatternShownAt;
            if (Time.realtimeSinceStartupAsDouble - patternStartedAt > FrameTimeoutSeconds)
                return double.IsPositiveInfinity(shownAt) ? "没有投出测试图案，请在扩展屏打开投影画面。" :
                    "等待相机新帧超时，请检查 USB 相机预览。";
            double elapsed = camera.LatestFrameAt - shownAt;
            if (camera.FrameSequence <= lastSampledSequence || elapsed < SettleSeconds ||
                !camera.TryGetPreview(out Color32[] pixels)) return null;

            lastSampledSequence = camera.FrameSequence;
            foreach (Sample[] neighborhood in probes)
                foreach (Sample sample in neighborhood)
                {
                    Color32 pixel = pixels[sample.PixelIndex];
                    int brightness = (54 * pixel.r + 183 * pixel.g + 19 * pixel.b) / 256;
                    sample.Record(patternIndex, capturedFrames, brightness);
                }
            capturedFrames++;
            if (patternIndex == 1)
            {
                WhiteReferenceStatus reference = ProjectorBoardAlignment.EvaluateWhiteReference(
                    elapsed, capturedFrames, MeasureProbeContrast());
                if (reference == WhiteReferenceStatus.Waiting) return null;
                string details = DescribeProbeContrast();
                if (reference == WhiteReferenceStatus.Insufficient)
                {
                    Debug.LogWarning("[投影对齐] 白色参考对比度不足，" + details, output);
                    return $"明暗变化不足（{details}）。可降低环境光或锁定相机曝光后重试。";
                }
                Debug.Log("[投影对齐] 已采集黑白参考，" + details, output);
            }
            else if (capturedFrames < ProjectorBoardAlignment.CaptureFrameCount ||
                (patternIndex == 0 && elapsed < BlackReferenceHoldSeconds)) return null;

            patternIndex++;
            if (patternIndex == ProjectorBoardAlignment.PatternCount) return ApplyResult();
            ShowPattern();
            return null;
        }

        private void ShowPattern()
        {
            const int size = ProjectorBoardAlignment.BandCount;
            var black = new Color32(0, 0, 0, 255);
            var white = new Color32(255, 255, 255, 255);
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                    patternPixels[y * size + x] = ProjectorBoardAlignment.IsWhite(patternIndex, x, y) ? white : black;
            patternTexture.SetPixels32(patternPixels);
            patternTexture.Apply(false);
            capturedFrames = 0;
            lastSampledSequence = camera.FrameSequence;
            patternStartedAt = Time.realtimeSinceStartupAsDouble;
            output.ShowCameraAlignmentPattern(patternTexture);
            output.ReportCameraAlignment($"相机辅助对齐 {patternIndex + 1}/{ProjectorBoardAlignment.PatternCount} · 请保持棋盘空置和设备固定");
        }

        private int MeasureProbeContrast()
        {
            int weakest = int.MaxValue;
            for (int i = 0; i < probes.Length; i++)
            {
                int strongest = int.MinValue;
                foreach (Sample sample in probes[i])
                    strongest = Math.Max(strongest, sample.Brightness[1] - sample.Brightness[0]);
                probeContrast[i] = strongest;
                weakest = Math.Min(weakest, strongest);
            }
            return weakest;
        }

        private string DescribeProbeContrast()
        {
            var descriptions = new string[probeContrast.Length];
            for (int i = 0; i < descriptions.Length; i++)
                descriptions[i] = $"{ProbeNames[i]} {probeContrast[i]:+0;-0;0}";
            return $"灰度差 {string.Join("、", descriptions)}，要求 ≥{ProjectorBoardAlignment.MinimumContrast}";
        }

        private string ApplyResult()
        {
            var cameraPoints = new WarpPoint[probes.Length];
            var screenPoints = new WarpPoint[probes.Length];
            for (int i = 0; i < probes.Length; i++)
            {
                bool decoded = false;
                foreach (Sample sample in probes[i])
                {
                    if (!ProjectorBoardAlignment.TryDecode(sample.Brightness, out WarpPoint screen)) continue;
                    cameraPoints[i] = sample.CameraPoint;
                    screenPoints[i] = screen;
                    decoded = true;
                    break;
                }
                if (!decoded) return "测试条纹无法可靠解码，请检查底板光照、投影对焦和相机预览后重试。";
            }

            if (!ProjectorBoardAlignment.TryFit(cameraCorners, cameraPoints, screenPoints, originalConfig.Gain,
                    out ProjectorWarpConfig config) || !output.SetConfig(config))
                return "投影对齐未通过中心复核或画幅检查，请确认棋盘在完整投影范围内。";
            output.CropToBoard = true;
            return output.SaveCalibration() ? "已按相机四角自动对齐并保存。可打开 10×10 网格检查。" :
                $"已应用校准，保存失败。{output.LastStatusMessage}";
        }

        private static Sample[] SampleNeighborhood(Vector2 uv, int width, int height)
        {
            int centerX = Mathf.FloorToInt(uv.x * width);
            int centerY = Mathf.FloorToInt(uv.y * height);
            var samples = new Sample[SampleOffsets.Length];
            for (int i = 0; i < samples.Length; i++)
            {
                int x = Mathf.Clamp(centerX + SampleOffsets[i].x, 0, width - 1);
                int y = Mathf.Clamp(centerY + SampleOffsets[i].y, 0, height - 1);
                samples[i] = new Sample
                {
                    CameraPoint = new WarpPoint((x + 0.5) / width, (y + 0.5) / height),
                    PixelIndex = (height - 1 - y) * width + x
                };
            }
            return samples;
        }

        private static WarpPoint Point(Vector2 v) => new WarpPoint(v.x, v.y);

        public void Dispose()
        {
            if (output != null) output.ShowCameraAlignmentPattern(null);
            UnityEngine.Object.Destroy(patternTexture);
            camera.DelayRecognition(SettleSeconds);
        }
    }
}
