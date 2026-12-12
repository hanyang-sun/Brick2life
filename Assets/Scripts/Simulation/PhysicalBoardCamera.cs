using System;
using System.Collections.Generic;
using System.Linq;
using Brick2Life.Application;
using Brick2Life.Core;
using Brick2Life.Vision;
using UnityEngine;

namespace Brick2Life.Simulation
{
    public interface IPhysicalBoardCamera
    {
        bool Ready { get; }
        VisionCalibration Calibration { get; }
        void RequireFreshFrame();
        bool TryCapture(out RgbImage frame, out GridSample[][] grid, out DateTimeOffset timestamp);
    }

    public interface IProjectedPhysicalBoardCamera : IPhysicalBoardCamera
    {
        double LatestFrameAt { get; }
        double ProjectionDelay { get; }
        int CalibratedDisplay { get; }
        VisionCalibration TopCalibration { get; }
        SpatialPhotometricProfile SpatialProfile { get; }
        GridSample[][] FloorSamples { get; }
        GridSample[][] TopSamples { get; }
    }

    public sealed class PhysicalBoardCamera : IProjectedPhysicalBoardCamera, IDisposable
    {
        private const double BrickColorTolerance = 0.55;
        private const double DefaultPhysicalInset = 0.24;
        private const int DefaultPhysicalSamplesPerAxis = 7;
        private WebCamTexture webcam;
        private Color32[] pixels;
        private Color32[] uprightPixels;
        private byte[] rgb;
        private RgbImage image;
        private long readSequence, decodedSequence, rateStartSequence;
        private long consumedSequence;
        private double lastFrameAt = double.NegativeInfinity, rateStartAt;
        private double recognitionResumeAt;
        private double deliveredFps;
        private int rawWidth, rawHeight, rotation;
        private bool mirrored;
        private bool formatChanged;
        private int requestedWidth, requestedHeight, requestedFps;
        private double retryAt;
        private DateTimeOffset capturedAt;
        private GridSample[][] samples;
        private GridSample[][] topSamples;

        public string DeviceName { get; private set; }
        public int Width => rotation == 90 || rotation == 270 ? rawHeight : rawWidth;
        public int Height => rotation == 90 || rotation == 270 ? rawWidth : rawHeight;
        public long FrameSequence { get; private set; }
        public double LatestFrameAt => lastFrameAt;
        public double ProjectionDelay { get; private set; }
        public int CalibratedDisplay { get; private set; } = -1;
        public void SetProjectionTiming(double delay, int display)
        {
            ProjectionDelay = delay;
            CalibratedDisplay = display;
        }
        public int Rotation => rotation;
        public bool Mirrored => mirrored;
        public bool HasLiveFrame => FrameSequence != 0 && Time.realtimeSinceStartupAsDouble - lastFrameAt < 2;
        public double DeliveredFps => HasLiveFrame ? deliveredFps : 0;
        public VisionCalibration Calibration { get; private set; }
        public VisionCalibration TopCalibration { get; private set; }
        public SpatialPhotometricProfile SpatialProfile { get; private set; }
        public BoardPlaneMap BoardMap { get; private set; }
        public GridSample[][] FloorSamples => samples;
        public GridSample[][] TopSamples => topSamples ?? samples;
        public bool Ready => Calibration != null && !formatChanged && HasLiveFrame &&
            Time.realtimeSinceStartupAsDouble - lastFrameAt < 0.5;
        public bool FormatChanged => formatChanged;
        public bool Reconnecting { get; private set; }

        public void Start(string deviceName, int width, int height, int fps)
        {
            Dispose();
            if (!WebCamTexture.devices.Any(device => device.name == deviceName))
                throw new InvalidOperationException("未找到指定的 USB 摄像头：" + deviceName);
            DeviceName = deviceName;
            requestedWidth = width;
            requestedHeight = height;
            requestedFps = fps;
            retryAt = Time.realtimeSinceStartupAsDouble + 5;
            webcam = new WebCamTexture(deviceName, width, height, fps);
            webcam.Play();
        }

        private void RetryStream(double now)
        {
            if (DeviceName == null || now < retryAt) return;
            retryAt = now + 3;
            Reconnecting = true;
            try
            {
                CloseStream();
                if (!WebCamTexture.devices.Any(device => device.name == DeviceName)) return;
                webcam = new WebCamTexture(DeviceName, requestedWidth, requestedHeight, requestedFps);
                webcam.Play();
            }
            catch (Exception error)
            {
                Debug.LogWarning("USB 相机重连失败，将重试：" + error.Message);
            }
        }

        public void Poll()
        {
            double now = Time.realtimeSinceStartupAsDouble;
            if (webcam == null || !webcam.didUpdateThisFrame ||
                webcam.width < 32 || webcam.height < 32)
            {
                RetryStream(now);
                return;
            }
            retryAt = now + 2;
            Reconnecting = false;
            int angle = webcam.videoRotationAngle;
            bool mirror = webcam.videoVerticallyMirrored;
            if (Calibration != null && (rawWidth != webcam.width || rawHeight != webcam.height ||
                rotation != angle || mirrored != mirror)) formatChanged = true;
            rawWidth = webcam.width;
            rawHeight = webcam.height;
            rotation = angle;
            mirrored = mirror;
            if (FrameSequence == 0 || now - lastFrameAt >= 2)
            {
                rateStartAt = now;
                rateStartSequence = FrameSequence + 1;
                deliveredFps = 0;
            }
            FrameSequence++;
            if (now - rateStartAt >= 1)
            {
                deliveredFps = (FrameSequence - rateStartSequence) / (now - rateStartAt);
                rateStartAt = now;
                rateStartSequence = FrameSequence;
            }
            capturedAt = DateTimeOffset.UtcNow;
            lastFrameAt = now;
        }

        public void Configure(
            BoardDefinition definition,
            Vector2[] corners,
            IReadOnlyList<ColorSwatch> swatches,
            RgbColor? background = null,
            SpatialPhotometricProfile spatialProfile = null,
            ProjectorMountPose cameraPose = null)
        {
            if (!HasLiveFrame) throw new InvalidOperationException("尚未收到摄像头画面。");
            if (!BoardPlaneMap.TryCreate(corners, out BoardPlaneMap map))
                throw new InvalidOperationException("请按左上、右上、右下、左下重选四个棋盘角。");
            if (background.HasValue && !FixedGridRecognizer.CanSeparateBackground(background.Value, swatches))
                throw new InvalidOperationException("棋盘底色与积木色样太接近。请核对样本，或选用颜色区别更大的棋盘。");
            string calibrationId = "physical-" + Guid.NewGuid().ToString("N");
            RgbColor bg = background ?? new RgbColor(180, 180, 180);
            var calibration = new VisionCalibration(calibrationId,
                bg, swatches, surfaceY: 0, inset: DefaultPhysicalInset, samplesPerAxis: DefaultPhysicalSamplesPerAxis,
                backgroundCalibrated: background.HasValue, brickColorTolerance: BrickColorTolerance);
            var topCalibration = new VisionCalibration(calibrationId,
                bg, swatches, surfaceY: 1, inset: DefaultPhysicalInset, samplesPerAxis: DefaultPhysicalSamplesPerAxis,
                backgroundCalibrated: background.HasValue, brickColorTolerance: BrickColorTolerance);
            samples = CameraProjection.CreateSamples(definition, calibration, ProjectFloor);
            topSamples = TryBuildLiftedProjector(map, cameraPose, out Homography3x3 topToPreview)
                ? CameraProjection.CreateSamples(definition, topCalibration, ProjectTop)
                : samples;
            Calibration = calibration;
            TopCalibration = topCalibration;
            SpatialProfile = spatialProfile ?? SpatialPhotometricProfile.FromUniformBackground(
                calibrationId, definition.CellCount, bg, swatches);
            BoardMap = map;
            formatChanged = false;
            consumedSequence = FrameSequence;

            bool ProjectFloor(double x, double y, double z, out double pixelX, out double pixelY)
            {
                // Camera preview top corresponds to +Z, as in the Unity top camera.
                Vector2 uv = map.Map((float)(x / (definition.Width * definition.CellSize)),
                    1 - (float)(z / (definition.Height * definition.CellSize)));
                pixelX = uv.x * Width - 0.5;
                pixelY = uv.y * Height - 0.5;
                return true;
            }

            bool ProjectTop(double x, double y, double z, out double pixelX, out double pixelY)
            {
                var boardPoint = new WarpPoint(
                    x / (definition.Width * definition.CellSize),
                    z / (definition.Height * definition.CellSize));
                if (!topToPreview.TryTransform(boardPoint, out WarpPoint uv))
                {
                    pixelX = pixelY = 0;
                    return false;
                }
                pixelX = uv.X * Width - 0.5;
                pixelY = uv.Y * Height - 0.5;
                return true;
            }
        }

        public void SetSpatialProfile(SpatialPhotometricProfile profile)
        {
            SpatialProfile = profile ?? throw new ArgumentNullException(nameof(profile));
        }

        public bool TrySampleBoardCells(BoardDefinition definition, GridSample[][] targetSamples, out RgbColor[] cellMedians)
        {
            cellMedians = null;
            if (definition == null || targetSamples == null || targetSamples.Length != definition.CellCount ||
                !HasLiveFrame || !ReadColors(out Color32[] colors))
                return false;

            int width = Width, height = Height;
            cellMedians = new RgbColor[definition.CellCount];
            var rList = new List<byte>(25);
            var gList = new List<byte>(25);
            var bList = new List<byte>(25);
            for (int cell = 0; cell < definition.CellCount; cell++)
            {
                rList.Clear(); gList.Clear(); bList.Clear();
                GridSample[] cellSamples = targetSamples[cell];
                if (cellSamples != null)
                {
                    for (int i = 0; i < cellSamples.Length; i++)
                    {
                        GridSample s = cellSamples[i];
                        if (!s.InFront) continue;
                        int px = (int)Math.Round(s.PixelX);
                        int py = (int)Math.Round(s.PixelY);
                        if (px < 0 || px >= width || py < 0 || py >= height) continue;
                        Color32 c = colors[(height - 1 - py) * width + px];
                        rList.Add(c.r); gList.Add(c.g); bList.Add(c.b);
                    }
                }
                if (rList.Count == 0) return false;
                rList.Sort(); gList.Sort(); bList.Sort();
                int mid = rList.Count / 2;
                cellMedians[cell] = new RgbColor(rList[mid], gList[mid], bList[mid]);
            }
            return true;
        }

        public static bool TryGetCellIndexAtUv(BoardDefinition definition, Vector2[] corners, Vector2 imageUv, out int cellIndex)
        {
            cellIndex = -1;
            if (definition == null || !BoardPlaneMap.TryCreate(corners, out BoardPlaneMap map) ||
                !map.TryUnmap(imageUv, out float u, out float v))
                return false;
            if (u < 0 || u >= 1 || v < 0 || v >= 1) return false;
            int gridX = Math.Min(definition.Width - 1, Math.Max(0, (int)(u * definition.Width)));
            int gridY = Math.Min(definition.Height - 1, Math.Max(0, (int)((1f - v) * definition.Height)));
            cellIndex = definition.Index(gridX, gridY);
            return true;
        }

        private static bool TryBuildLiftedProjector(BoardPlaneMap map, ProjectorMountPose cameraPose, out Homography3x3 topToPreview)
        {
            topToPreview = default;
            if (cameraPose == null) return false;
            // Convert BoardPlaneMap (top-down V) to board bottom-left coordinates (0,0)=BL..(1,1)=TR.
            Vector2 bl = map.Map(0, 1);
            Vector2 br = map.Map(1, 1);
            Vector2 tr = map.Map(1, 0);
            Vector2 tl = map.Map(0, 0);
            if (!Homography3x3.TryUnitSquareToQuad(
                    new WarpPoint(bl.x, bl.y), new WarpPoint(br.x, br.y),
                    new WarpPoint(tr.x, tr.y), new WarpPoint(tl.x, tl.y),
                    out Homography3x3 boardToPreview))
                return false;
            topToPreview = cameraPose.SurfaceToScreen(boardToPreview, Homography3x3.Identity, 1);
            return true;
        }

        public void RequireFreshFrame() => consumedSequence = FrameSequence;

        public void DelayRecognition(double seconds)
        {
            recognitionResumeAt = Time.realtimeSinceStartupAsDouble + seconds;
            RequireFreshFrame();
        }

        public bool TryCapture(out RgbImage frame, out GridSample[][] grid, out DateTimeOffset timestamp)
        {
            frame = null;
            grid = null;
            timestamp = default;
            if (!Ready || lastFrameAt < recognitionResumeAt || FrameSequence == consumedSequence || !Decode()) return false;
            consumedSequence = FrameSequence;
            frame = image;
            grid = samples;
            timestamp = capturedAt;
            return true;
        }

        public bool TryGetPreview(out Color32[] pixels)
        {
            pixels = null;
            return HasLiveFrame && ReadColors(out pixels);
        }

        public bool TryReadSwatch(Vector2 uv, out RgbColor swatch, bool requireSaturated = true)
        {
            swatch = default;
            if (!TryGetPreview(out Color32[] colors)) return false;
            int red = 0, green = 0, blue = 0, count = 0;
            int x = (int)(uv.x * Width), y = (int)(uv.y * Height);
            for (int dy = -3; dy <= 3; dy++)
                for (int dx = -3; dx <= 3; dx++)
                {
                    int column = x + dx, row = y + dy;
                    if (column < 0 || column >= Width || row < 0 || row >= Height) continue;
                    Color32 color = colors[(Height - 1 - row) * Width + column];
                    red += color.r; green += color.g; blue += color.b; count++;
                }
            if (count == 0) return false;
            int highest = Math.Max(red, Math.Max(green, blue)), lowest = Math.Min(red, Math.Min(green, blue));
            if (highest < 24 * count || (requireSaturated && highest - lowest < highest * 0.20)) return false;
            swatch = new RgbColor((byte)(red / count), (byte)(green / count), (byte)(blue / count));
            return true;
        }

        private bool Decode()
        {
            if (decodedSequence == FrameSequence) return image != null;
            if (!ReadColors(out Color32[] colors)) return false;
            if (rgb == null || rgb.Length != colors.Length * 3) rgb = new byte[colors.Length * 3];
            int width = Width, height = Height;
            for (int y = 0; y < height; y++)
            {
                int row = (height - 1 - y) * width;
                int output = y * width * 3;
                for (int x = 0; x < width; x++)
                {
                    Color32 color = colors[row + x];
                    rgb[output++] = color.r;
                    rgb[output++] = color.g;
                    rgb[output++] = color.b;
                }
            }
            image = new RgbImage(width, height, rgb);
            decodedSequence = FrameSequence;
            return true;
        }

        private bool ReadColors(out Color32[] colors)
        {
            colors = null;
            if (webcam.width != rawWidth || webcam.height != rawHeight) return false;
            bool rawIsUpright = rotation == 0 && !mirrored;
            if (readSequence == FrameSequence)
            {
                colors = rawIsUpright ? pixels : uprightPixels;
                return colors != null;
            }
            int size = rawWidth * rawHeight;
            if (pixels == null || pixels.Length != size) pixels = new Color32[size];
            pixels = webcam.GetPixels32(pixels);
            readSequence = FrameSequence;
            if (rawIsUpright)
            {
                colors = pixels;
                return true;
            }
            if (uprightPixels == null || uprightPixels.Length != size) uprightPixels = new Color32[size];
            int width = Width, height = Height;
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                {
                    int sourceX = x, sourceY = y;
                    switch (rotation)
                    {
                        case 90: sourceX = y; sourceY = rawHeight - 1 - x; break;
                        case 180: sourceX = rawWidth - 1 - x; sourceY = rawHeight - 1 - y; break;
                        case 270: sourceX = rawWidth - 1 - y; sourceY = x; break;
                    }
                    int row = mirrored ? sourceY : rawHeight - 1 - sourceY;
                    uprightPixels[(height - 1 - y) * width + x] = pixels[row * rawWidth + sourceX];
                }
            colors = uprightPixels;
            return true;
        }

        private void CloseStream()
        {
            if (webcam == null) return;
            var previous = webcam;
            webcam = null;
            try { previous.Stop(); }
            finally { UnityEngine.Object.Destroy(previous); }
        }

        public void Dispose()
        {
            CloseStream();
            Reconnecting = false;
            image = null; Calibration = null; TopCalibration = null; SpatialProfile = null;
            samples = null; topSamples = null;
            pixels = null; uprightPixels = null; rgb = null;
            FrameSequence = readSequence = decodedSequence = consumedSequence = rateStartSequence = 0;
            lastFrameAt = double.NegativeInfinity;
            deliveredFps = 0;
            rawWidth = rawHeight = rotation = 0;
            mirrored = formatChanged = false;
            DeviceName = null;
            SetProjectionTiming(0, -1);
        }
    }
}
