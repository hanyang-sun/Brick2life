using System;
using System.Collections.Generic;
using System.Linq;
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

    public sealed class PhysicalBoardCamera : IPhysicalBoardCamera, IDisposable
    {
        private const double BrickColorTolerance = 0.55;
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
        private DateTimeOffset capturedAt;
        private GridSample[][] samples;

        public string DeviceName { get; private set; }
        public int Width => rotation == 90 || rotation == 270 ? rawHeight : rawWidth;
        public int Height => rotation == 90 || rotation == 270 ? rawWidth : rawHeight;
        public long FrameSequence { get; private set; }
        public double LatestFrameAt => lastFrameAt;
        public int Rotation => rotation;
        public bool Mirrored => mirrored;
        public bool HasLiveFrame => FrameSequence != 0 && Time.realtimeSinceStartupAsDouble - lastFrameAt < 2;
        public double DeliveredFps => HasLiveFrame ? deliveredFps : 0;
        public VisionCalibration Calibration { get; private set; }
        public BoardPlaneMap BoardMap { get; private set; }
        public bool Ready => Calibration != null && !formatChanged && HasLiveFrame;

        public void Start(string deviceName, int width, int height, int fps)
        {
            Dispose();
            if (!WebCamTexture.devices.Any(device => device.name == deviceName))
                throw new InvalidOperationException("未找到指定的 USB 摄像头：" + deviceName);
            DeviceName = deviceName;
            webcam = new WebCamTexture(deviceName, width, height, fps);
            webcam.Play();
        }

        public void Poll()
        {
            if (webcam == null || !webcam.didUpdateThisFrame ||
                webcam.width < 32 || webcam.height < 32) return;
            int angle = webcam.videoRotationAngle;
            bool mirror = webcam.videoVerticallyMirrored;
            if (Calibration != null && (rawWidth != webcam.width || rawHeight != webcam.height ||
                rotation != angle || mirrored != mirror)) formatChanged = true;
            rawWidth = webcam.width;
            rawHeight = webcam.height;
            rotation = angle;
            mirrored = mirror;
            double now = Time.realtimeSinceStartupAsDouble;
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

        public void Configure(BoardDefinition definition, Vector2[] corners, IReadOnlyList<ColorSwatch> swatches, RgbColor? background = null)
        {
            if (!HasLiveFrame) throw new InvalidOperationException("尚未收到摄像头画面。");
            if (!BoardPlaneMap.TryCreate(corners, out BoardPlaneMap map))
                throw new InvalidOperationException("请按左上、右上、右下、左下重选四个棋盘角。");
            if (background.HasValue && !FixedGridRecognizer.CanSeparateBackground(background.Value, swatches))
                throw new InvalidOperationException("棋盘底色与积木色样太接近。请核对样本，或选用颜色区别更大的棋盘。");
            var calibration = new VisionCalibration("physical-" + Guid.NewGuid().ToString("N"),
                background ?? new RgbColor(180, 180, 180), swatches, surfaceY: 0, inset: 0.42,
                backgroundCalibrated: background.HasValue, brickColorTolerance: BrickColorTolerance);
            samples = CameraProjection.CreateSamples(definition, calibration, Project);
            Calibration = calibration;
            BoardMap = map;
            formatChanged = false;
            consumedSequence = FrameSequence;

            bool Project(double x, double y, double z, out double pixelX, out double pixelY)
            {
                // Camera preview top corresponds to +Z, as in the Unity top camera.
                Vector2 uv = map.Map((float)(x / (definition.Width * definition.CellSize)),
                    1 - (float)(z / (definition.Height * definition.CellSize)));
                pixelX = uv.x * Width - 0.5;
                pixelY = uv.y * Height - 0.5;
                return true;
            }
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

        public void Dispose()
        {
            if (webcam != null) { webcam.Stop(); UnityEngine.Object.Destroy(webcam); }
            webcam = null; image = null; Calibration = null; samples = null;
            pixels = null; uprightPixels = null; rgb = null;
            FrameSequence = readSequence = decodedSequence = consumedSequence = rateStartSequence = 0;
            lastFrameAt = double.NegativeInfinity;
            deliveredFps = 0;
            rawWidth = rawHeight = rotation = 0;
            mirrored = formatChanged = false;
            DeviceName = null;
        }
    }
}
