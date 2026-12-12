using System;
using Brick2Life.Simulation;
using Brick2Life.Vision;
using UnityEngine;

namespace Brick2Life.Feedback
{
    [DisallowMultipleComponent]
    public sealed class PhysicalBoardRig : MonoBehaviour
    {
#if UNITY_EDITOR_WIN || UNITY_STANDALONE_WIN
        private const string CameraPreferences = "Brick2Life.PhysicalCamera.v1";
        private const string StreamPreferences = "Brick2Life.CameraStream.v1";
        private const string DriverReviewPreferences = "Brick2Life.CameraDriverReview.v1";
        private const int PickBackground = 6;
        private static readonly Vector2Int[] CaptureSizes = { new Vector2Int(640, 480), new Vector2Int(1280, 720), new Vector2Int(1920, 1080) };
        private static readonly int[] FrameRates = { 15, 30, 60 };
        private static readonly string[] CornerNames = { "左上", "右上", "右下", "左下" };
        private static readonly string[] SwatchNames = { "红色防御塔", "绿色城墙" };
        private static readonly string[] SwatchIds = { "red", "green" };

        [Serializable]
        private sealed class CameraSettings
        {
            public string device;
            public int width, height, rotation;
            public bool mirrored;
            public Vector2[] corners;
            public Color32[] colors;
            public int[] swatchCells;
            public bool hasBackground;
            public Color32 background;

            // One snapshot: the old standalone table had no link to the exposure or swatch revision.
            public Color32[] tableBlack;
            public Color32[] tableWhite;
            public double whiteCommandLevel;
            public double delaySeconds;
            public int delayDisplay, delayFps;
        }

        [Serializable]
        private sealed class StreamSettings
        {
            public int size = 1, capture = 2, preview = 1;
            public bool Valid => size >= 0 && size < CaptureSizes.Length && capture >= 0 && capture < FrameRates.Length &&
                preview >= 0 && preview < FrameRates.Length;
        }

        [Serializable]
        private sealed class DriverReview
        {
            public string device;
            public bool geometryChanged;
        }

        [SerializeField] private string cameraName = "USB Camera";
        private SimulationVisionMonitor vision;
        private SimulationBattleController battle;
        private SimulationBoardSession board;
        private SimulationBrickEditor editor;
        private PhysicalBoardCamera cameraInput;
        private PhysicalProjectorAlignment projectorAlignment;
        private SimulationRealProjectorOutput alignmentOutput;
        private bool automaticBeforeAlignment;
        private PhysicalPhotometricCalibration photometricCalibration;
        private bool automaticBeforePhotometric;
        private GUISkin hardwareSkin;
        private WindowsCameraWindow window;
        private WindowsCameraDriver driverDialog;
        private string driverDevice, driverNotice;
        private bool waitingForDriverDialog;
        private StreamSettings stream;
        private readonly Vector2[] cameraCorners = new Vector2[4];
        private readonly Color32[] cameraColors = new Color32[2];
        private readonly int[] swatchCells = { -1, -1 };
        private Color32[] photometricBlack, photometricWhite;
        private double photometricWhiteLevel = 1.0;
        private double delaySeconds;
        private int delayDisplay;
        private Color32 boardColor;
        private int cameraPick = -1, cornerCount, colorCount;
        private double nextPreviewAt, previewRateAt, shownFps;
        private long lastPreviewSequence, previewRateStart;
        private bool readCameraSettings, wasEditorEnabled, wasAutomatic, wasRunInBackground, holdingBackground;
        private bool hasBoardColor;
        private string pickError;
        private string message = "连接 USB 摄像头，再标定棋盘。";
        private bool CanConfigure => driverDevice == null && battle != null &&
            !battle.Running && !battle.PendingStart && !battle.PendingResume;
        private bool CanSaveCalibration => cornerCount == 4 && colorCount == SwatchIds.Length && hasBoardColor;

        private void Start()
        {
            vision = FindFirstObjectByType<SimulationVisionMonitor>();
            battle = FindFirstObjectByType<SimulationBattleController>();
            board = FindFirstObjectByType<SimulationBoardSession>();
            editor = FindFirstObjectByType<SimulationBrickEditor>();
            stream = Load<StreamSettings>(StreamPreferences);
            if (stream == null || !stream.Valid) stream = new StreamSettings();
        }

        private void Update()
        {
            UpdateDriverDialog();
            cameraInput?.Poll();
            if (cameraInput != null && cameraInput.FormatChanged && readCameraSettings)
            {
                FinishPhotometricCalibration("相机画面格式已变，请重新标定。");
                readCameraSettings = false;
                ResetCalibrationDraft();
                window?.SetMarkers(cameraCorners, 0);
            }
            if (cameraInput != null && !cameraInput.FormatChanged && cameraInput.HasLiveFrame && !readCameraSettings)
            {
                readCameraSettings = true;
                RestoreCameraSettings();
                window?.SetMarkers(cameraCorners, cornerCount);
            }
            AdvanceProjectorAlignment();
            AdvancePhotometricCalibration();
            if (window == null) return;
            if (window.CloseRequested)
            {
                CloseCameraWindow();
                return;
            }
            while (window.TryReadEvent(out WindowsCameraWindow.Command command, out Vector2 point))
                HandleWindowInput(command, point);

            bool active = cameraInput != null;
            bool live = active && cameraInput.HasLiveFrame;
            bool canConfigure = CanConfigure && projectorAlignment == null && photometricCalibration == null;
            bool canPick = canConfigure && live;
            UpdatePreview(live);
            string status = live
                ? $"实收 {cameraInput.Width}×{cameraInput.Height} / {RateLabel(cameraInput.DeliveredFps)} · 预览 {RateLabel(shownFps)}"
                : "";
            string instructions = cameraPick == PickBackground
                ? "点击没有积木的格子中央，避开格线和阴影。"
                : cameraPick >= 0 && cameraPick < 4
                ? "依次点击棋盘外角，当前：" + CornerNames[cameraPick]
                : cameraPick >= 4
                    ? "点击" + SwatchNames[cameraPick - 4] + "的顶面中心。"
                    : message;
            if (cameraPick >= 0 && pickError != null) instructions = pickError + " " + instructions;
            if (window.ParametersVisible && live)
            {
                Vector2Int request = CaptureSizes[stream.size];
                instructions = $"当前请求 {request.x}×{request.y} / {FrameRates[stream.capture]} fps · 预览上限 {FrameRates[stream.preview]} fps";
            }
            if (cameraInput?.Ready == true && photometricBlack != null && vision?.PhysicalHoldReason == null)
                status += delaySeconds > 0 ? $" · 延迟约 {delaySeconds * 1000:0} ms" : " · 延迟未测出";
            if (cameraPick < 0 && !window.ParametersVisible && cameraInput?.Ready == true && vision != null &&
                vision.PhysicalHoldReason != null && projectorAlignment == null && photometricCalibration == null)
                instructions = vision.PhysicalHoldReason;
            if (cameraInput?.Reconnecting == true) instructions = "USB 相机断流，正在尝试重新连接同名设备。";
            else if (cameraInput?.Calibration != null && !live) instructions = "等待 USB 相机恢复，保留已确认布局。";
            else if (cameraInput?.FormatChanged == true && cameraPick < 0) instructions = "画面格式已变，请重新标定四角、光度和颜色。";
            if (driverNotice != null) instructions = driverNotice;
            window.SetControls(active, canConfigure, canPick, canPick && CanSaveCalibration,
                string.IsNullOrEmpty(status) ? instructions : status + "\n" + instructions);
        }

        private void UpdatePreview(bool live)
        {
            double now = Time.realtimeSinceStartupAsDouble;
            if (!window.WantsPreview || !live)
            {
                previewRateAt = now;
                previewRateStart = window.PresentedFrames;
                shownFps = 0;
                if (!live)
                {
                    window.SetFrame(null, 0, 0);
                    lastPreviewSequence = 0;
                }
                return;
            }
            if (now - previewRateAt >= 1)
            {
                shownFps = (window.PresentedFrames - previewRateStart) / (now - previewRateAt);
                previewRateStart = window.PresentedFrames;
                previewRateAt = now;
            }
            if (now >= nextPreviewAt && cameraInput.FrameSequence != lastPreviewSequence &&
                cameraInput.TryGetPreview(out Color32[] pixels))
            {
                double interval = 1.0 / FrameRates[stream.preview];
                nextPreviewAt += interval;
                if (nextPreviewAt <= now) nextPreviewAt = now + interval;
                window.SetFrame(pixels, cameraInput.Width, cameraInput.Height);
                lastPreviewSequence = cameraInput.FrameSequence;
            }
        }

        private static string RateLabel(double fps) => fps > 0 ? $"{fps:0} fps" : "— fps";

        private void HandleWindowInput(WindowsCameraWindow.Command command, Vector2 point)
        {
            if (driverDevice != null || projectorAlignment != null || photometricCalibration != null) return;
            if (command == WindowsCameraWindow.Command.Parameters)
            {
                driverNotice = null;
                cameraPick = -1;
                bool open = !window.ParametersVisible;
                if (open) window.SelectOptions(stream.size, stream.capture, stream.preview);
                window.SetParametersVisible(open);
                return;
            }
            if (!CanConfigure) return;
            driverNotice = null;
            if (command == WindowsCameraWindow.Command.Apply && window.ParametersVisible)
            {
                ApplyStreamOptions();
                return;
            }
            if (command == WindowsCameraWindow.Command.SystemCamera && window.ParametersVisible)
            {
                try
                {
                    using var settings = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ms-settings:camera")
                        { UseShellExecute = true });
                }
                catch (Exception error) { message = "无法打开 Windows 相机设置：" + error.Message; }
                return;
            }
            if (command == WindowsCameraWindow.Command.DriverSettings && window.ParametersVisible)
            {
                OpenDriverDialog();
                return;
            }
            if (command == WindowsCameraWindow.Command.ToggleCamera)
            {
                if (cameraInput == null) { cameraName = window.DeviceName; Begin(); }
                else End();
                window.SetMarkers(cameraCorners, cornerCount);
                return;
            }
            if (window.ParametersVisible || cameraInput == null || !cameraInput.HasLiveFrame) return;
            switch (command)
            {
                case WindowsCameraWindow.Command.SelectCorners:
                    cameraPick = 0;
                    pickError = null;
                    cornerCount = 0;
                    ClearPhotometry();
                    swatchCells[0] = swatchCells[1] = -1;
                    window.SetMarkers(cameraCorners, cornerCount);
                    break;
                case WindowsCameraWindow.Command.SelectSwatches:
                    cameraPick = 4;
                    pickError = null;
                    colorCount = 0;
                    break;
                case WindowsCameraWindow.Command.SelectBackground:
                    pickError = null;
                    cameraPick = PickBackground;
                    break;
                case WindowsCameraWindow.Command.CalibratePhotometric:
                    cameraPick = -1;
                    pickError = null;
                    StartPhotometricCalibration();
                    break;
                case WindowsCameraWindow.Command.Save when CanSaveCalibration:
                    cameraPick = -1;
                    ApplyCameraSettings(true);
                    break;
                case WindowsCameraWindow.Command.PreviewClick when cameraPick >= 0:
                    PickCalibrationPoint(point);
                    break;
            }
        }

        private void OpenDriverDialog()
        {
            string name = (cameraInput?.DeviceName ?? window.DeviceName).Trim();
            if (name.Length == 0) { driverNotice = "请先填写摄像头名称。"; return; }
            driverDevice = name;
            waitingForDriverDialog = true;
            driverNotice = "正在打开相机驱动参数，预览将暂时暂停。";
            cameraPick = -1;
            cameraInput?.Dispose();
            window.SetFrame(null, 0, 0);
            lastPreviewSequence = 0;
        }

        private void UpdateDriverDialog()
        {
            if (driverDevice == null) return;
            if (waitingForDriverDialog)
            {
                waitingForDriverDialog = false;
                if (window != null && !window.CloseRequested)
                {
                    try
                    {
                        driverDialog = new WindowsCameraDriver(driverDevice, window.Handle);
                        return;
                    }
                    catch (Exception error) { driverNotice = "无法打开驱动参数：" + error.Message; }
                }
            }
            if (driverDialog != null && !driverDialog.IsComplete) return;
            if (driverDialog != null)
            {
                if (driverDialog.Error != null)
                {
                    driverNotice = "驱动参数未打开：" + driverDialog.Error + " 可尝试 Windows 相机设置。";
                    Debug.LogWarning(driverDialog.Diagnostics, this);
                }
                else if (driverDialog.Changed)
                {
                    DriverReview previous = Load<DriverReview>(DriverReviewPreferences);
                    Save(DriverReviewPreferences, new DriverReview
                    {
                        device = driverDevice,
                        geometryChanged = driverDialog.GeometryChanged ||
                            (previous?.device == driverDevice && previous.geometryChanged)
                    });
                    driverNotice = null;
                    window?.SetParametersVisible(false);
                }
                else driverNotice = "驱动参数页已关闭。";
                driverDialog.Dispose();
                driverDialog = null;
            }
            if (cameraInput != null)
            {
                try
                {
                    Vector2Int size = CaptureSizes[stream.size];
                    cameraInput.Start(driverDevice, size.x, size.y, FrameRates[stream.capture]);
                    readCameraSettings = false;
                    vision.UsePhysicalCamera(cameraInput);
                }
                catch (Exception error) { driverNotice = "相机恢复失败：" + error.Message; }
            }
            driverDevice = null;
        }

        private void PickCalibrationPoint(Vector2 point)
        {
            if (cameraPick < 4)
            {
                cameraCorners[cameraPick++] = point;
                cornerCount = cameraPick;
                window.SetMarkers(cameraCorners, cornerCount);
                if (cameraPick == 4) cameraPick = -1;
                return;
            }
            bool background = cameraPick == PickBackground;
            if (!cameraInput.TryReadSwatch(point, out RgbColor color, requireSaturated: !background))
            {
                pickError = background ? "底色样本太暗。" : "色样太暗或接近灰色。";
                return;
            }
            pickError = null;
            var sampled = new Color32(color.R, color.G, color.B, 255);
            if (background)
            {
                boardColor = sampled;
                hasBoardColor = true;
                cameraPick = -1;
                message = $"已取棋盘底色 RGB {color.R}, {color.G}, {color.B}。";
                if (CanSaveCalibration) message += " 请保存相机标定。";
                return;
            }
            int swatchIndex = cameraPick - 4;
            swatchCells[swatchIndex] = cornerCount == 4 &&
                PhysicalBoardCamera.TryGetCellIndexAtUv(board.Definition, cameraCorners, point, out int cellIndex)
                ? cellIndex
                : -1;
            cameraColors[swatchIndex] = sampled;
            cameraPick++;
            colorCount = cameraPick - 4;
            if (colorCount == SwatchIds.Length)
            {
                cameraPick = -1;
                message = hasBoardColor ? "已取红绿色样。" : "已取红绿色样，请再取棋盘底色。";
            }
        }

        private void ApplyStreamOptions()
        {
            var (size, capture, preview) = window.GetOptions();
            var updated = new StreamSettings { size = size, capture = capture, preview = preview };
            if (!updated.Valid) return;
            bool restart = cameraInput != null && (stream.size != size || stream.capture != capture || !cameraInput.HasLiveFrame);
            stream = updated;
            Save(StreamPreferences, stream);
            nextPreviewAt = 0;
            if (restart)
            {
                End();
                window.SetMarkers(cameraCorners, cornerCount);
                Begin();
            }
            else message = "相机参数已应用。";
        }

        private void Begin()
        {
            try
            {
                var input = new PhysicalBoardCamera();
                Vector2Int size = CaptureSizes[stream.size];
                try { input.Start(cameraName.Trim(), size.x, size.y, FrameRates[stream.capture]); }
                catch { input.Dispose(); throw; }
                cameraInput = input;
                wasAutomatic = vision.Automatic;
                if (editor != null) { wasEditorEnabled = editor.enabled; editor.enabled = false; }
                vision.Automatic = true;
                vision.UsePhysicalCamera(cameraInput);
                ResetCalibrationDraft();
                window?.SetFrame(null, 0, 0);
                lastPreviewSequence = 0;
                readCameraSettings = false;
                message = "等待摄像头画面。";
            }
            catch (Exception error) { message = error.Message; }
        }

        private void End()
        {
            FinishProjectorAlignment("相机已关闭，投影对齐已停止。");
            FinishPhotometricCalibration("相机已关闭，光度校准已停止。");
            if (cameraInput == null) return;
            if (vision != null && vision.UsingPhysicalCamera) { vision.UsePhysicalCamera(null); vision.Automatic = wasAutomatic; }
            if (editor != null) editor.enabled = wasEditorEnabled;
            cameraInput.Dispose();
            cameraInput = null;
            ResetCalibrationDraft();
            message = "已切回仿真相机。";
        }

        private void ResetCalibrationDraft()
        {
            cameraPick = -1;
            cornerCount = colorCount = 0;
            swatchCells[0] = swatchCells[1] = -1;
            ClearPhotometry();
            hasBoardColor = false;
        }

        private void ClearPhotometry()
        {
            photometricBlack = photometricWhite = null;
            photometricWhiteLevel = 1.0;
            delaySeconds = 0;
            delayDisplay = -1;
        }

        private void OnDestroy()
        {
            CleanupAllNativeResources("相机已关闭。");
            if (hardwareSkin != null) Destroy(hardwareSkin);
        }

        private void OnDisable()
        {
            CleanupAllNativeResources("相机已停用。");
        }

        private void CleanupAllNativeResources(string reason)
        {
            FinishProjectorAlignment(reason);
            FinishPhotometricCalibration(reason);
            driverDialog?.Dispose();
            driverDialog = null;
            driverDevice = null;
            waitingForDriverDialog = false;
            End();
            CloseCameraWindow();
        }

        internal void ToggleProjectorAlignment(SimulationRealProjectorOutput output)
        {
            if (projectorAlignment != null)
            {
                FinishProjectorAlignment("已取消相机辅助对齐。");
                return;
            }
            if (cameraInput == null || !cameraInput.Ready)
            {
                output.ReportCameraAlignment("请先启用 USB 相机并保存相机标定。");
                return;
            }
            if (!CanConfigure || vision == null)
            {
                output.ReportCameraAlignment("请在开战前或关卡结束后进行投影对齐。");
                return;
            }
            if (!output.isActiveAndEnabled || !output.OutputEnabled ||
                (!UnityEngine.Application.isEditor && !output.IsPlayerSecondDisplayActive))
            {
                output.ReportCameraAlignment("请先开启投影输出，然后在扩展屏全屏显示。");
                return;
            }

            alignmentOutput = output;
            automaticBeforeAlignment = vision.Automatic;
            try
            {
                projectorAlignment = new PhysicalProjectorAlignment(cameraInput, output);
                vision.Automatic = false;
                projectorAlignment.Start();
            }
            catch (Exception error)
            {
                string status = "无法开始投影对齐：" + error.Message;
                if (projectorAlignment != null) FinishProjectorAlignment(status);
                else
                {
                    alignmentOutput = null;
                    output.ReportCameraAlignment(status);
                }
            }
        }

        private void AdvanceProjectorAlignment()
        {
            if (projectorAlignment == null) return;
            try
            {
                string status = CanConfigure ? projectorAlignment.Tick() : "当前游戏状态已改变，投影对齐已停止。";
                if (status != null) FinishProjectorAlignment(status);
            }
            catch (Exception error) { FinishProjectorAlignment("投影对齐已停止：" + error.Message); }
        }

        private void FinishProjectorAlignment(string status)
        {
            if (projectorAlignment == null) return;
            projectorAlignment.Dispose();
            projectorAlignment = null;
            if (vision != null) vision.Automatic = automaticBeforeAlignment;
            if (alignmentOutput != null) alignmentOutput.ReportCameraAlignment(status);
            alignmentOutput = null;
        }

        private void StartPhotometricCalibration()
        {
            if (cameraInput == null || !cameraInput.HasLiveFrame)
            {
                message = "请先启用 USB 相机。";
                return;
            }
            if (cornerCount != 4 || !BoardPlaneMap.TryCreate(cameraCorners, out _))
            {
                message = "请先点击「选棋盘四角」并框定空棋盘。";
                return;
            }
            var realOutput = FindFirstObjectByType<SimulationRealProjectorOutput>();
            if (realOutput == null || !realOutput.isActiveAndEnabled || !realOutput.OutputEnabled ||
                (!UnityEngine.Application.isEditor && !realOutput.IsPlayerSecondDisplayActive))
            {
                message = "请先开启真实投影输出（扩展屏或投影窗口），并清空棋盘积木再校准。";
                return;
            }

            automaticBeforePhotometric = vision != null && vision.Automatic;
            try
            {
                photometricCalibration = new PhysicalPhotometricCalibration(cameraInput, realOutput, board.Definition, cameraCorners);
                if (vision != null) vision.Automatic = false;
                photometricCalibration.Start();
                message = "正在采集空棋盘黑白投影基准，请勿遮挡棋盘…";
            }
            catch (Exception error)
            {
                string status = "无法开始投影光度校准：" + error.Message;
                if (photometricCalibration != null) FinishPhotometricCalibration(status);
                else message = status;
            }
        }

        private void AdvancePhotometricCalibration()
        {
            if (photometricCalibration == null) return;
            try
            {
                string status = CanConfigure ? photometricCalibration.Tick() : "当前游戏状态已改变，光度校准已停止。";
                if (status != null) FinishPhotometricCalibration(status);
            }
            catch (Exception error) { FinishPhotometricCalibration("光度校准已停止：" + error.Message); }
        }

        private void FinishPhotometricCalibration(string status)
        {
            if (photometricCalibration == null) return;
            bool completed = photometricCalibration.Completed;
            RgbColor[] black = photometricCalibration.TableBlack;
            RgbColor[] white = photometricCalibration.TableWhite;
            double whiteLevel = photometricCalibration.WhiteCommandLevel;
            double measuredDelay = photometricCalibration.DelaySeconds;
            int measuredDisplay = photometricCalibration.TargetDisplay;
            photometricCalibration.Dispose();
            photometricCalibration = null;
            if (vision != null) vision.Automatic = automaticBeforePhotometric;

            if (!completed || black == null || white == null)
            {
                message = status;
                return;
            }

            photometricBlack = ToColor32Array(black);
            photometricWhite = ToColor32Array(white);
            photometricWhiteLevel = whiteLevel;
            delaySeconds = measuredDelay;
            delayDisplay = measuredDisplay;

            if (CanSaveCalibration)
            {
                if (ApplyCameraSettings(true) && cameraInput.SpatialProfile != null && photometricBlack != null)
                {
                    int dirty = cameraInput.SpatialProfile.ContaminatedCellCount;
                    message = dirty > 0
                        ? $"100 格光度已校准并保存（检测到 {dirty} 格疑似有积木残留并已自动修正；建议清空棋盘重校）。"
                        : "100 格投影光度校准已完成并自动保存！" + FormatSeparationSummary(cameraInput.SpatialProfile);
                }
            }
            else
            {
                message = "100 格光度基准已暂存，请取红绿和底色后保存相机标定。";
            }
        }

        private static Color32[] ToColor32Array(RgbColor[] colors)
        {
            var result = new Color32[colors.Length];
            for (int i = 0; i < colors.Length; i++)
                result[i] = new Color32(colors[i].R, colors[i].G, colors[i].B, 255);
            return result;
        }

        private static RgbColor[] ToRgbColorArray(Color32[] colors)
        {
            var result = new RgbColor[colors.Length];
            for (int i = 0; i < colors.Length; i++)
                result[i] = new RgbColor(colors[i].r, colors[i].g, colors[i].b);
            return result;
        }

        private void RestoreCameraSettings()
        {
            ResetCalibrationDraft();
            CameraSettings saved = Load<CameraSettings>(CameraPreferences);
            DriverReview review = Load<DriverReview>(DriverReviewPreferences);
            bool recheck = review?.device == cameraInput.DeviceName;
            if (saved?.device == cameraInput.DeviceName && saved.width == cameraInput.Width && saved.height == cameraInput.Height &&
                saved.rotation == cameraInput.Rotation && saved.mirrored == cameraInput.Mirrored &&
                saved.colors?.Length == 2 && BoardPlaneMap.TryCreate(saved.corners, out _))
            {
                Array.Copy(saved.corners, cameraCorners, 4);
                if (recheck)
                {
                    cornerCount = review.geometryChanged ? 0 : 4;
                    message = review.geometryChanged ? "镜头参数已变，请重选四角、取色并重做光度校准。" : "图像参数已变，请重新取红绿、底色并重新做投影光度校准。";
                    return;
                }
                Array.Copy(saved.colors, cameraColors, 2);
                if (saved.swatchCells?.Length == 2) Array.Copy(saved.swatchCells, swatchCells, 2);
                else swatchCells[0] = swatchCells[1] = -1;
                if (saved.tableBlack?.Length == board.Definition.CellCount &&
                    saved.tableWhite?.Length == board.Definition.CellCount &&
                    saved.whiteCommandLevel > 0.05 && saved.whiteCommandLevel <= 1.0)
                {
                    photometricBlack = saved.tableBlack;
                    photometricWhite = saved.tableWhite;
                    photometricWhiteLevel = saved.whiteCommandLevel;
                    if (saved.delayFps == FrameRates[stream.capture] && saved.delaySeconds > 0 &&
                        saved.delaySeconds <= ProjectionTimeline.MaxDelay)
                    {
                        delaySeconds = saved.delaySeconds;
                        delayDisplay = saved.delayDisplay;
                    }
                }
                cornerCount = 4; colorCount = 2;
                hasBoardColor = saved.hasBackground;
                boardColor = saved.background;
                ApplyCameraSettings(false);
            }
            else message = "请标定棋盘四角、红绿色样和棋盘底色。";
        }

        private bool ApplyCameraSettings(bool save)
        {
            try
            {
                var swatches = new ColorSwatch[SwatchIds.Length];
                for (int i = 0; i < swatches.Length; i++)
                {
                    Color32 color = cameraColors[i];
                    swatches[i] = new ColorSwatch(SwatchIds[i], new RgbColor(color.r, color.g, color.b));
                }
                SpatialPhotometricProfile spatialProfile = null;
                string photometricWarning = null;
                if (photometricBlack != null && photometricWhite != null &&
                    photometricBlack.Length == board.Definition.CellCount &&
                    photometricWhite.Length == board.Definition.CellCount)
                {
                    try
                    {
                        spatialProfile = SpatialPhotometricProfile.Fit(
                            "physical-" + cameraInput.DeviceName,
                            new LinearRgb(0, 0, 0),
                            ToRgbColorArray(photometricBlack),
                            ToRgbColorArray(photometricWhite),
                            swatches,
                            swatchCells,
                            exposureLocked: true,
                            whiteCommandLevel: photometricWhiteLevel);
                    }
                    catch (Exception photometricError)
                    {
                        ClearPhotometry();
                        photometricWarning = photometricError.Message;
                    }
                }
                cameraInput.Configure(board.Definition, cameraCorners, swatches,
                    hasBoardColor ? new RgbColor(boardColor.r, boardColor.g, boardColor.b) : (RgbColor?)null,
                    spatialProfile);
                cameraInput.SetProjectionTiming(delaySeconds, delayDisplay);
                vision.UsePhysicalCamera(cameraInput);
                if (save)
                {
                    Save(CameraPreferences, new CameraSettings
                    {
                        device = cameraInput.DeviceName, width = cameraInput.Width, height = cameraInput.Height,
                        rotation = cameraInput.Rotation, mirrored = cameraInput.Mirrored,
                        corners = (Vector2[])cameraCorners.Clone(), colors = (Color32[])cameraColors.Clone(),
                        swatchCells = (int[])swatchCells.Clone(),
                        hasBackground = hasBoardColor, background = boardColor,
                        tableBlack = spatialProfile != null ? photometricBlack : null,
                        tableWhite = spatialProfile != null ? photometricWhite : null,
                        whiteCommandLevel = spatialProfile != null ? photometricWhiteLevel : 0,
                        delaySeconds = delaySeconds, delayDisplay = delayDisplay, delayFps = FrameRates[stream.capture]
                    });
                }
                if (save && Load<DriverReview>(DriverReviewPreferences)?.device == cameraInput.DeviceName)
                {
                    PlayerPrefs.DeleteKey(DriverReviewPreferences);
                    PlayerPrefs.Save();
                }
                string sep = FormatSeparationSummary(cameraInput.SpatialProfile);
                message = photometricWarning != null
                    ? "相机基础标定已保存（光度校准无效：" + photometricWarning + " 已切回基础抗阴影模式）。" + sep
                    : hasBoardColor
                        ? (spatialProfile != null
                            ? (spatialProfile.ContaminatedCellCount > 0
                                ? $"已载入（修正 {spatialProfile.ContaminatedCellCount} 格残留积木）。{sep}"
                                : $"相机与 100 格投影光度已标定。{sep}")
                            : $"相机已标定（建议执行「投影光度校准」）。{sep}")
                        : "旧标定已载入。点「取棋盘底色」补采，再保存。";
                return true;
            }
            catch (Exception error) { message = error.Message; return false; }
        }

        private static string FormatSeparationSummary(SpatialPhotometricProfile profile)
        {
            if (profile == null || profile.RelativeColorChromaticity.Count < 2) return "";
            LabColor red = LabColor.FromLinearRgb(profile.RelativeColorChromaticity[0]);
            LabColor green = LabColor.FromLinearRgb(profile.RelativeColorChromaticity[1]);
            double dRed = red.ChromaticityDistanceTo(LabColor.Neutral);
            double dGreen = green.ChromaticityDistanceTo(LabColor.Neutral);
            double dRg = red.ChromaticityDistanceTo(green);
            return $" 分离度 红{dRed:0}/绿{dGreen:0}/双色{dRg:0}";
        }

        private void OnGUI()
        {
            if (vision == null || board == null || battle == null) return;
            GUISkin previousSkin = GUI.skin;
            if (hardwareSkin == null)
            {
                hardwareSkin = Instantiate(previousSkin);
                Font font = Resources.Load<Font>("Fonts/NotoSansSC-Regular");
                if (font != null) hardwareSkin.font = font;
            }
            GUI.skin = hardwareSkin;
            DrawPanel();
            GUI.skin = previousSkin;
        }

        private void DrawPanel()
        {
            if (GUI.Button(new Rect(Screen.width - 148, 8, 140, 30), cameraInput == null ? "USB 相机" : "USB 相机 · 已启用"))
                OpenCameraWindow();
        }

        public void OpenCameraWindow()
        {
            if (vision == null || board == null || battle == null) return;
            try
            {
                if (window == null)
                {
                    window = new WindowsCameraWindow(cameraName);
                    window.SetMarkers(cameraCorners, cornerCount);
                    previewRateAt = Time.realtimeSinceStartupAsDouble;
                    nextPreviewAt = previewRateAt;
                    previewRateStart = lastPreviewSequence = 0;
                    shownFps = 0;
                    if (!holdingBackground)
                    {
                        wasRunInBackground = UnityEngine.Application.runInBackground;
                        UnityEngine.Application.runInBackground = true;
                        holdingBackground = true;
                    }
                }
                window.Show();
            }
            catch (Exception error)
            {
                CloseCameraWindow();
                Debug.LogException(error, this);
            }
        }

        private void CloseCameraWindow()
        {
            window?.Dispose();
            window = null;
            cameraPick = -1;
            if (holdingBackground && cameraInput == null)
            {
                UnityEngine.Application.runInBackground = wasRunInBackground;
                holdingBackground = false;
            }
        }

        private static T Load<T>(string key) where T : class
        {
            string json = PlayerPrefs.GetString(key);
            return string.IsNullOrEmpty(json) ? null : JsonUtility.FromJson<T>(json);
        }

        private static void Save<T>(string key, T settings)
        {
            PlayerPrefs.SetString(key, JsonUtility.ToJson(settings));
            PlayerPrefs.Save();
        }
#endif
    }
}
