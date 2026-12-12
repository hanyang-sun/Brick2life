using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using Brick2Life.Application;
using Brick2Life.Core;
using Brick2Life.Feedback;
using Brick2Life.Simulation;
using Brick2Life.Vision;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

public static class PhysicalBoardLoopChecks
{
    [Serializable] private sealed class Result
    {
        public bool passed;
        public int assertions, cameraWidth, cameraHeight;
        public long cameraFrames;
        public int windowWidthBefore, windowWidthAfter;
        public double usbDeliveredFps, windowPreviewFps;
        public int requestedFpsAfterChange, widthAfterChange, heightAfterChange;
        public int driverPages;
        public string[] driverControls;
        public string driverTitle;
        public long framesAfterDriverClose;
        public List<string> failures = new List<string>();
    }

    private static readonly Vector2[] Corners =
    {
        new Vector2(.17f, .19f), new Vector2(.79f, .09f),
        new Vector2(.90f, .87f), new Vector2(.10f, .78f)
    };
    private static Result result;
    private static IEnumerator checks;
    private static int lastFrame;
    private static double started;

    public static void Run()
    {
        result = new Result();
        EditorSceneManager.OpenScene("Assets/Scenes/Brick2LifeSimulation.unity");
        EditorSettings.enterPlayModeOptionsEnabled = true;
        EditorSettings.enterPlayModeOptions = EnterPlayModeOptions.DisableDomainReload;
        EditorApplication.playModeStateChanged += EnteredPlay;
        EditorApplication.isPlaying = true;
    }

    private static void EnteredPlay(PlayModeStateChange state)
    {
        if (state != PlayModeStateChange.EnteredPlayMode) return;
        EditorApplication.playModeStateChanged -= EnteredPlay;
        started = EditorApplication.timeSinceStartup;
        lastFrame = -1;
        checks = Verify();
        EditorApplication.update += Tick;
    }

    private static void Tick()
    {
        if (Time.frameCount == lastFrame) return;
        lastFrame = Time.frameCount;
        try
        {
            if (EditorApplication.timeSinceStartup - started > 50) throw new TimeoutException("Physical board check timed out.");
            if (checks.MoveNext()) return;
        }
        catch (Exception error) { result.failures.Add(error.ToString()); }
        EditorApplication.update -= Tick;
        (checks as IDisposable)?.Dispose();
        result.passed = result.failures.Count == 0;
        File.WriteAllText(Path.Combine(UnityEngine.Application.dataPath, "..", "verification.json"), JsonUtility.ToJson(result, true));
        EditorApplication.Exit(result.passed ? 0 : 1);
    }

    private static IEnumerator Verify()
    {
        yield return null;
        var board = Object.FindFirstObjectByType<SimulationBoardSession>();
        var monitor = Object.FindFirstObjectByType<SimulationVisionMonitor>();
        var battle = Object.FindFirstObjectByType<SimulationBattleController>();
        var rig = Object.FindFirstObjectByType<PhysicalBoardRig>();
        Check(rig != null, "Physical controls must exist in the normal scene.");
#if UNITY_EDITOR_WIN
        string device = Environment.GetEnvironmentVariable("BRICK2LIFE_TEST_USB_CAMERA");
        string driverDevice = Environment.GetEnvironmentVariable("BRICK2LIFE_TEST_USB_DRIVER");
        const BindingFlags rigFields = BindingFlags.Instance | BindingFlags.NonPublic;
        string selectedDevice = string.IsNullOrWhiteSpace(device) ? driverDevice : device;
        if (!string.IsNullOrWhiteSpace(selectedDevice))
            typeof(PhysicalBoardRig).GetField("cameraName", rigFields).SetValue(rig, selectedDevice);
        rig.OpenCameraWindow();
        yield return null;
        IntPtr window = FindWindow(null, "Brick2Life - USB 相机");
        Check(window != IntPtr.Zero, "Camera controls must open as a separate Windows desktop window.");
        if (window != IntPtr.Zero)
        {
            GetClientRect(window, out NativeRect initial);
            result.windowWidthBefore = initial.Width;
            bool testUsb = !string.IsNullOrWhiteSpace(device);
            Vector2 firstMark = default;
            Vector2[] markers = (Vector2[])typeof(PhysicalBoardRig).GetField("cameraCorners", rigFields).GetValue(rig);
            if (testUsb)
            {
                SendMessage(window, 0x0111, new IntPtr(1), IntPtr.Zero); // Native camera button
                var field = typeof(PhysicalBoardRig).GetField("cameraInput", rigFields);
                double waitUntil = Time.realtimeSinceStartupAsDouble + 12;
                PhysicalBoardCamera nativeCamera = null;
                while (Time.realtimeSinceStartupAsDouble < waitUntil)
                {
                    nativeCamera = (PhysicalBoardCamera)field.GetValue(rig);
                    if (nativeCamera != null && nativeCamera.FrameSequence >= 10) break;
                    yield return null;
                }
                Check(nativeCamera != null && nativeCamera.FrameSequence >= 10, "USB camera must start from the native button.");
                if (nativeCamera == null) throw new InvalidOperationException("USB camera did not open from the window.");
                result.cameraWidth = nativeCamera.Width;
                result.cameraHeight = nativeCamera.Height;
                result.cameraFrames = nativeCamera.FrameSequence;
                Check(nativeCamera.TryGetPreview(out Color32[] preview) && preview.Count(Bright) > 100,
                    "The window's real USB source must deliver a non-black RGB frame.");
                double measureUntil = Time.realtimeSinceStartupAsDouble + 1.3;
                while (Time.realtimeSinceStartupAsDouble < measureUntil)
                {
                    UpdateWindow(window);
                    yield return null;
                }
                result.usbDeliveredFps = nativeCamera.DeliveredFps;
                result.windowPreviewFps = (double)typeof(PhysicalBoardRig).GetField("shownFps", rigFields).GetValue(rig);
                Check(result.usbDeliveredFps > 0 && result.windowPreviewFps > 0, "Both received and actually painted frame rates must be measured.");
                Check(GetDlgItem(window, 8) != IntPtr.Zero, "The native window must offer a board-color sampling button.");
                Vector2 samplePoint = FindSamplePoint(nativeCamera);
                if (samplePoint != Vector2.zero)
                {
                    SendMessage(window, 0x0111, new IntPtr(8), IntPtr.Zero);
                    ClickPreviewAt(window, initial, nativeCamera.Width, nativeCamera.Height, samplePoint);
                    yield return null;
                    Check((bool)typeof(PhysicalBoardRig).GetField("hasBoardColor", rigFields).GetValue(rig),
                        "Taking a board-color sample must store it independently of brick swatches.");
                }
                ClickPreviewCenter(window, initial);
                yield return null;
                firstMark = markers[0];
                Check(Vector2.Distance(firstMark, new Vector2(.5f, .5f)) < .015f, "Initial preview click must map to image center.");
            }
            SetWindowPos(window, IntPtr.Zero, 0, 0, 520, 360, 0x0016);
            GetClientRect(window, out NativeRect resized);
            result.windowWidthAfter = resized.Width;
            Check(initial.Width > resized.Width && resized.Width > 400, "The separate window must resize independently.");
            if (testUsb)
            {
                ClickPreviewCenter(window, resized);
                yield return null;
                Check(Vector2.Distance(firstMark, markers[0]) < .015f, "A resized preview must preserve normalized calibration positions.");
                SendMessage(window, 0x0111, new IntPtr(5), IntPtr.Zero); // Camera parameters
                yield return null;
                object cameraWindow = typeof(PhysicalBoardRig).GetField("window", rigFields).GetValue(rig);
                Type windowType = cameraWindow.GetType();
                Check((bool)windowType.GetProperty("ParametersVisible").GetValue(cameraWindow), "The native settings button must open the parameters page.");
                var options = ((int size, int capture, int preview))windowType.GetMethod("GetOptions").Invoke(cameraWindow, null);
                int alternatePreview = options.preview == 0 ? 1 : 0;
                const string preferences = "Brick2Life.CameraStream.v1";
                bool hadPreferences = PlayerPrefs.HasKey(preferences);
                string oldPreferences = PlayerPrefs.GetString(preferences);
                var field = typeof(PhysicalBoardRig).GetField("cameraInput", rigFields);
                object originalSource = field.GetValue(rig);
                try
                {
                    windowType.GetMethod("SelectOptions").Invoke(cameraWindow, new object[] { options.size, options.capture, alternatePreview });
                    SendMessage(window, 0x0111, new IntPtr(6), IntPtr.Zero); // Apply
                    yield return null;
                    Check(ReferenceEquals(field.GetValue(rig), originalSource), "Applying only a preview cap must keep the open camera stream.");
                    Check(PlayerPrefs.GetString(preferences).Contains("\"preview\":" + alternatePreview),
                        "The new preset should be saved.");

                    int alternateCapture = options.capture == 2 ? 1 : 2;
                    result.requestedFpsAfterChange = alternateCapture == 1 ? 30 : 60;
                    windowType.GetMethod("SelectOptions").Invoke(cameraWindow, new object[] { options.size, alternateCapture, alternatePreview });
                    SendMessage(window, 0x0111, new IntPtr(6), IntPtr.Zero);
                    double reopenUntil = Time.realtimeSinceStartupAsDouble + 12;
                    PhysicalBoardCamera reopened = null;
                    while (Time.realtimeSinceStartupAsDouble < reopenUntil)
                    {
                        reopened = (PhysicalBoardCamera)field.GetValue(rig);
                        if (reopened != null && !ReferenceEquals(reopened, originalSource) && reopened.FrameSequence >= 5) break;
                        yield return null;
                    }
                    Check(reopened != null && !ReferenceEquals(reopened, originalSource) && reopened.FrameSequence >= 5,
                        "A different capture rate must restart the camera and deliver fresh frames.");
                    if (reopened != null)
                    {
                        result.widthAfterChange = reopened.Width;
                        result.heightAfterChange = reopened.Height;
                    }
                }
                finally
                {
                    if (hadPreferences) PlayerPrefs.SetString(preferences, oldPreferences);
                    else PlayerPrefs.DeleteKey(preferences);
                    PlayerPrefs.Save();
                }
                SendMessage(window, 0x0111, new IntPtr(5), IntPtr.Zero);
                yield return null;
                Check(!(bool)windowType.GetProperty("ParametersVisible").GetValue(cameraWindow), "Returning to calibration should hide the parameter controls.");
            }
            if (!string.IsNullOrWhiteSpace(driverDevice))
            {
                IEnumerator driver = VerifyDriver(rig, window, selectedDevice, rigFields);
                while (driver.MoveNext()) yield return null;
            }
            SendMessage(window, 0x0010, IntPtr.Zero, IntPtr.Zero);
            yield return null;
            Check(!IsWindow(window), "Closing the camera window must dispose its desktop handle.");
            if (testUsb)
            {
                Check(monitor.UsingPhysicalCamera, "Closing the preview must keep physical recognition selected.");
                rig.OpenCameraWindow();
                yield return null;
                window = FindWindow(null, "Brick2Life - USB 相机");
                Check(window != IntPtr.Zero, "The camera window must reopen with its source still active.");
                SendMessage(window, 0x0111, new IntPtr(1), IntPtr.Zero);
                yield return null;
                Check(!monitor.UsingPhysicalCamera, "The reopened window must allow switching back to simulation.");
                SendMessage(window, 0x0010, IntPtr.Zero, IntPtr.Zero);
                yield return null;
            }
        }
        VerifyPhotometricPersistence(rig, monitor, board.Definition.CellCount);
#endif
        Check(BoardPlaneMap.TryCreate(Corners, out BoardPlaneMap map), "Trapezoid must calibrate.");
        Check((map.Map(0, 0) - Corners[0]).magnitude < 0.00001f &&
            (map.Map(1, 1) - Corners[2]).magnitude < 0.00001f, "Physical corner order and mapping.");
        Check(!BoardPlaneMap.TryCreate(new[] { Corners[0], Corners[2], Corners[1], Corners[3] }, out _), "Crossed corners must be rejected.");

        var wallAndTower = Enumerable.Range(0, board.Definition.CellCount)
            .Select(i => new GridPoint(i % board.Definition.Width, i / board.Definition.Width))
            .Where(p => p.X > 1 && p.X < 8 && p.Y > 1 && p.Y < 8 && !board.IsReserved(p.X, p.Y))
            .Take(2).ToArray();
        var source = new FixtureCamera(board.Definition, map, wallAndTower[0], wallAndTower[1]);
        monitor.UsePhysicalCamera(source);
        monitor.Automatic = true;
        battle.SetAutoStep(false);
        source.Ready = false;
        battle.StartBattle();
        Check(!battle.PendingStart && !battle.Running, "The battle must wait for a calibrated camera.");
        source.Ready = true;
        battle.StartBattle();
        Check(battle.PendingStart && !ProjectionCaptureGate.IsSuppressed, "Starting with a USB camera needs fresh RGB without blanking.");
        yield return null;
        Check(!battle.Running, "Must not start from a stale frame.");
        double timeout = Time.realtimeSinceStartupAsDouble + 6;
        while (!battle.Running && Time.realtimeSinceStartupAsDouble < timeout) yield return null;
        Check(battle.Running, "Three physical observations should start the existing battle flow. " + battle.LastMessage);
        Check(source.Accepted >= 3 && board.Bricks.Count == 0 && monitor.LastRawScore == null,
            "The physical flow must consume independent RGB without simulation truth.");
        Check(battle.Level != null && battle.Level.Cells.Any(c => c.Role == GameRole.Wall) &&
            battle.Level.Cells.Any(c => c.Role == GameRole.Tower), "The battle must contain wall and tower roles inferred from RGB.");

        source.Clear(wallAndTower[0]);
        timeout = Time.realtimeSinceStartupAsDouble + 6;
        while (battle.Level.Cells.Any(c => c.Role == GameRole.Wall) && Time.realtimeSinceStartupAsDouble < timeout) yield return null;
        Check(!battle.Level.Cells.Any(c => c.Role == GameRole.Wall), "A new camera layout should update the battle while it is running.");
        Check(battle.Running && !ProjectionCaptureGate.IsSuppressed && !monitor.RecognitionPaused,
            "Camera updates must leave the battle and virtual display active.");

    }

    private static bool Bright(Color32 color) => color.r > 18 || color.g > 18 || color.b > 18;

#if UNITY_EDITOR_WIN
    private static void VerifyPhotometricPersistence(PhysicalBoardRig rig, SimulationVisionMonitor monitor, int cells)
    {
        if (UnityEngine.Application.productName != "Brick2LifePhysicalBoardChecks")
            throw new InvalidOperationException("Run calibration tests with the isolated validation project.");
        const string cameraKey = "Brick2Life.PhysicalCamera.v1";
        const string reviewKey = "Brick2Life.CameraDriverReview.v1";
        const string legacyKey = "Brick2Life.PhysicalPhotometric.v1";
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        void Set(object target, string name, object value) =>
            target.GetType().GetField(name, flags).SetValue(target, value);
        void Invoke(string method, params object[] args) =>
            typeof(PhysicalBoardRig).GetMethod(method, flags).Invoke(rig, args);
        var camera = new PhysicalBoardCamera();
        Set(camera, "<DeviceName>k__BackingField", "TestCamera");
        Set(camera, "<FrameSequence>k__BackingField", 1L);
        Set(camera, "lastFrameAt", Time.realtimeSinceStartupAsDouble);
        Set(camera, "rawWidth", 640);
        Set(camera, "rawHeight", 480);
        Set(rig, "cameraInput", camera);
        void SaveColors()
        {
            Set(rig, "colorCount", 2);
            Set(rig, "hasBoardColor", true);
            Set(rig, "boardColor", new Color32(130, 130, 130, 255));
            Invoke("ApplyCameraSettings", true);
        }
        void Measure(double whiteLevel)
        {
            Set(rig, "photometricBlack", Enumerable.Repeat(new Color32(130, 130, 130, 255), cells).ToArray());
            Set(rig, "photometricWhite", Enumerable.Repeat(new Color32(205, 205, 205, 255), cells).ToArray());
            Set(rig, "photometricWhiteLevel", whiteLevel);
        }
        try
        {
            PlayerPrefs.DeleteKey(reviewKey);
            Corners.CopyTo((Vector2[])typeof(PhysicalBoardRig).GetField("cameraCorners", flags).GetValue(rig), 0);
            Set(rig, "cornerCount", 4);
            var colors = (Color32[])typeof(PhysicalBoardRig).GetField("cameraColors", flags).GetValue(rig);
            colors[0] = new Color32(170, 40, 40, 255);
            colors[1] = new Color32(40, 170, 40, 255);
            Measure(0.35);
            Set(rig, "delaySeconds", 0.08);
            Set(rig, "delayDisplay", 1);
            SaveColors();
            Set(rig, "photometricBlack", null);
            Set(rig, "photometricWhite", null);
            Invoke("RestoreCameraSettings");
            Check(camera.SpatialProfile?.WhiteCommandLevel == 0.35, "An unchanged setup must reload its measured profile.");
            Check(camera.ProjectionDelay == 0.08 && camera.CalibratedDisplay == 1,
                "Delay must follow the saved camera and display calibration.");
            // Leave a matching standalone table behind, as an upgrade from the old format would.
            PlayerPrefs.SetString(legacyKey, PlayerPrefs.GetString(cameraKey));
            PlayerPrefs.SetString(reviewKey, "{\"device\":\"TestCamera\",\"geometryChanged\":false}");
            Invoke("RestoreCameraSettings");
            SaveColors();
            Check(!PlayerPrefs.HasKey(reviewKey) && camera.SpatialProfile?.WhiteCommandLevel == 1.0,
                "Saving just colors after driver changes must use the basic profile.");
            Invoke("RestoreCameraSettings");
            Check(camera.SpatialProfile?.WhiteCommandLevel == 1.0,
                "Reopening must not bring back the old black and white measurements.");
            Check(camera.ProjectionDelay == 0, "Changing the driver invalidates the previous delay.");
            VerifyProjectionGaps(camera, monitor);
            Measure(0.42);
            SaveColors();
            Invoke("RestoreCameraSettings");
            Check(camera.SpatialProfile?.WhiteCommandLevel == 0.42, "New measurements must survive a reconnect.");
            PlayerPrefs.SetString(reviewKey, "{\"device\":\"TestCamera\",\"geometryChanged\":true}");
            Invoke("RestoreCameraSettings");
            Check((int)typeof(PhysicalBoardRig).GetField("cornerCount", flags).GetValue(rig) == 0 &&
                typeof(PhysicalBoardRig).GetField("photometricBlack", flags).GetValue(rig) == null,
                "A geometry change requires both new corners and new measurements.");
        }
        finally
        {
            Set(rig, "cameraInput", null);
            monitor.UsePhysicalCamera(null);
            camera.Dispose();
            PlayerPrefs.DeleteKey(cameraKey);
            PlayerPrefs.DeleteKey(reviewKey);
            PlayerPrefs.DeleteKey(legacyKey);
            PlayerPrefs.Save();
        }
    }

    private static void VerifyProjectionGaps(PhysicalBoardCamera camera, SimulationVisionMonitor monitor)
    {
        var output = Object.FindFirstObjectByType<SimulationRealProjectorOutput>();
        var rt = RenderTexture.GetTemporary(256, 256);
        bool wasEnabled = output.OutputEnabled;
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
        void Set(string name, object value) => typeof(PhysicalBoardCamera).GetField(name, flags).SetValue(camera, value);
        var empty = new RgbImage(640, 480, Enumerable.Repeat((byte)130, 640 * 480 * 3).ToArray());
        void Analyze(RgbImage image = null)
        {
            long next = camera.FrameSequence + 1;
            Set("<FrameSequence>k__BackingField", next);
            Set("lastFrameAt", Time.realtimeSinceStartupAsDouble);
            Set("capturedAt", DateTimeOffset.UtcNow);
            Set("decodedSequence", next);
            Set("image", image ?? empty);
            monitor.AnalyzeOnce();
        }
        try
        {
            output.OutputEnabled = true;
            output.BlitWarpedOutput(rt, 256, 256);
            double now = Time.realtimeSinceStartupAsDouble;
            ProjectionSampleStatus Sample(double t) => output.SampleProjectedCommands(monitor.Session.Definition,
                camera.Calibration, camera.TopCalibration, t, 0, out _, out _);
            Check(Sample(now) == ProjectionSampleStatus.Matched, "Physical blit must supply a real command snapshot.");
            Check(Sample(now + 1) == ProjectionSampleStatus.Unavailable, "Output loss must not look like a dark scene.");
            camera.SetProjectionTiming(0.08, output.TargetDisplayIndex + 1);
            Analyze();
            Check(monitor.PhysicalHoldReason?.Contains("屏幕") == true, "Moving to another display invalidates measured timing.");
            camera.SetProjectionTiming(0, -1);
            output.OutputEnabled = false;
            Check(Sample(now) == ProjectionSampleStatus.Inactive, "Intentional projector shutdown permits USB-only use.");
            for (int i = 0; i < 5; ++i) Analyze();
            var before = monitor.Session.LastConfirmedObservation;
            Check(before != null, "Clean USB-only images must confirm.");
            long requested = monitor.RequestFreshConfirmation();
            Analyze();
            Analyze();
            output.OutputEnabled = true;
            for (int i = 0; i < 4; ++i) Analyze();
            Check(!monitor.HasConfirmed(requested) && monitor.PhysicalHoldReason != null &&
                ReferenceEquals(before, monitor.Session.LastConfirmedObservation),
                "An enabled projector without frames cannot refresh a board or unlock start.");
            output.OutputEnabled = false;
            Analyze();
            Analyze();
            Check(!monitor.HasConfirmed(requested), "The two frames before loss must not count toward recovery.");
            Analyze();
            Check(monitor.HasConfirmed(requested), "Three clean post-recovery frames must confirm.");
            requested = monitor.RequestFreshConfirmation();
            var clipped = new RgbImage(640, 480, Enumerable.Repeat((byte)255, 640 * 480 * 3).ToArray());
            for (int i = 0; i < 6; i++) Analyze(clipped);
            Check(!monitor.HasConfirmed(requested) && monitor.PhysicalHoldReason != null,
                "A clipped board must never count as new evidence of an empty layout.");
            Analyze();
            Analyze();
            Analyze();
            Check(monitor.HasConfirmed(requested), "After occlusion a clean board can confirm without resetting the session.");
            Set("lastFrameAt", Time.realtimeSinceStartupAsDouble - 1);
            Check(!camera.Ready, "A frozen stream is unavailable even while preview retains its last frame.");
            Set("lastFrameAt", Time.realtimeSinceStartupAsDouble);
        }
        finally
        {
            output.OutputEnabled = wasEnabled;
            RenderTexture.ReleaseTemporary(rt);
        }
    }

    private static IEnumerator VerifyDriver(PhysicalBoardRig rig, IntPtr owner, string device, BindingFlags flags)
    {
        var camera = (PhysicalBoardCamera)typeof(PhysicalBoardRig).GetField("cameraInput", flags).GetValue(rig);
        bool wasCapturing = camera != null && camera.HasLiveFrame;
        SendMessage(owner, 0x0111, new IntPtr(5), IntPtr.Zero);
        yield return null;
        Check(GetDlgItem(owner, 9) != IntPtr.Zero, "Camera parameters must offer a driver properties button.");
        SendMessage(owner, 0x0111, new IntPtr(9), IntPtr.Zero);
        var field = typeof(PhysicalBoardRig).GetField("driverDialog", flags);
        var active = typeof(PhysicalBoardRig).GetField("driverDevice", flags);
        double deadline = Time.realtimeSinceStartupAsDouble + 9;
        object worker = null;
        IntPtr dialog = IntPtr.Zero;
        while (Time.realtimeSinceStartupAsDouble < deadline)
        {
            worker = field.GetValue(rig) ?? worker;
            dialog = FindDriverDialog(worker, flags);
            if (dialog != IntPtr.Zero) break;
            dialog = IntPtr.Zero;
            if (worker != null && active.GetValue(rig) == null) break;
            yield return null;
        }
        string notice = (string)typeof(PhysicalBoardRig).GetField("driverNotice", flags).GetValue(rig);
        Check(dialog != IntPtr.Zero, "Real USB driver settings must open as a property sheet. " + notice);
        if (worker != null)
        {
            Type type = worker.GetType();
            result.driverPages = (int)type.GetProperty("PageCount").GetValue(worker);
            result.driverControls = (string[])type.GetProperty("Controls").GetValue(worker);
        }
        Check(result.driverPages > 0 && result.driverControls?.Length > 0, "Driver should expose its actual controls and pages.");
        if (dialog != IntPtr.Zero)
        {
            var title = new StringBuilder(256);
            GetWindowText(dialog, title, title.Capacity);
            result.driverTitle = title.ToString();
            Check(GetWindow(dialog, 4) == owner && result.driverTitle.Contains(device), "The driver window belongs to the selected Unity camera window.");
            PostMessage(dialog, 0x0010, IntPtr.Zero, IntPtr.Zero);
        }
        deadline = Time.realtimeSinceStartupAsDouble + 5;
        while (active.GetValue(rig) != null && Time.realtimeSinceStartupAsDouble < deadline) yield return null;
        Check(active.GetValue(rig) == null, "Closing the driver page must return to the original camera window.");
        if (wasCapturing)
        {
            deadline = Time.realtimeSinceStartupAsDouble + 7;
            while (camera.FrameSequence < 5 && Time.realtimeSinceStartupAsDouble < deadline) yield return null;
            result.framesAfterDriverClose = camera.FrameSequence;
            Check(camera.FrameSequence >= 5, "Closing driver settings should resume the real USB stream.");
        }
    }

    private static IntPtr FindDriverDialog(object worker, BindingFlags flags)
    {
        if (worker == null) return IntPtr.Zero;
        uint thread = (uint)worker.GetType().GetField("threadId", flags).GetValue(worker);
        if (thread == 0) return IntPtr.Zero;
        IntPtr match = IntPtr.Zero;
        EnumThreadWindows(thread, (window, _) =>
        {
            if (!IsWindowVisible(window)) return true;
            var className = new StringBuilder(64);
            GetClassName(window, className, className.Capacity);
            if (className.ToString() != "#32770") return true;
            match = window;
            return false;
        }, IntPtr.Zero);
        return match;
    }

    private static Vector2 FindSamplePoint(PhysicalBoardCamera source)
    {
        for (int y = 1; y < 8; y++)
            for (int x = 1; x < 8; x++)
            {
                var point = new Vector2(x / 8f, y / 8f);
                if (source.TryReadSwatch(point, out RgbColor color, requireSaturated: false) &&
                    Math.Max(color.R, Math.Max(color.G, color.B)) >= 70) return point;
            }
        return Vector2.zero;
    }

    private static void ClickPreviewAt(IntPtr window, NativeRect client, int imageWidth, int imageHeight, Vector2 point)
    {
        double scale = Math.Min((client.Width - 24.0) / imageWidth, (client.bottom - 138.0) / imageHeight);
        int x = client.Width / 2 + (int)((point.x - .5) * imageWidth * scale);
        int y = (client.bottom + 114) / 2 + (int)((point.y - .5) * imageHeight * scale);
        SendMessage(window, 0x0201, new IntPtr(1), new IntPtr(x | (y << 16)));
    }

    private static void ClickPreviewCenter(IntPtr window, NativeRect client)
    {
        const int previewTop = 126, bottomMargin = 12;
        int x = client.Width / 2;
        int y = (previewTop + client.bottom - bottomMargin) / 2;
        SendMessage(window, 0x0111, new IntPtr(2), IntPtr.Zero); // Select board corners
        SendMessage(window, 0x0201, new IntPtr(1), new IntPtr(x | (y << 16)));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int left, top, right, bottom;
        public int Width => right - left;
    }

    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindow(string kind, string title);
    [DllImport("user32")] private static extern bool GetClientRect(IntPtr hwnd, out NativeRect rect);
    [DllImport("user32")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr position, int x, int y, int width, int height, uint flags);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern IntPtr SendMessage(IntPtr hwnd, uint message, IntPtr wp, IntPtr lp);
    [DllImport("user32")] private static extern bool IsWindow(IntPtr hwnd);
    [DllImport("user32")] private static extern IntPtr GetDlgItem(IntPtr hwnd, int id);
    [DllImport("user32")] private static extern IntPtr GetWindow(IntPtr hwnd, uint command);
    private delegate bool WindowEnumerator(IntPtr hwnd, IntPtr context);
    [DllImport("user32")] private static extern bool EnumThreadWindows(uint thread, WindowEnumerator callback, IntPtr context);
    [DllImport("user32")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, StringBuilder text, int count);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int count);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern bool PostMessage(IntPtr hwnd, uint message, IntPtr wp, IntPtr lp);
    [DllImport("user32")] private static extern bool UpdateWindow(IntPtr hwnd);
#endif

    private static void Check(bool condition, string message)
    {
        result.assertions++;
        if (!condition) result.failures.Add(message);
    }

    private sealed class FixtureCamera : IPhysicalBoardCamera
    {
        private readonly RgbImage rgb;
        private readonly GridSample[][] samples;
        private readonly BoardDefinition board;
        private int usedFrame;
        public int Accepted { get; private set; }
        public bool Ready { get; set; }
        public VisionCalibration Calibration { get; }

        public FixtureCamera(BoardDefinition board, BoardPlaneMap map, GridPoint wall, GridPoint tower)
        {
            this.board = board;
            var swatches = new[] { new ColorSwatch("green", new RgbColor(24, 180, 42)), new ColorSwatch("red", new RgbColor(220, 25, 34)) };
            Calibration = new VisionCalibration("physical-fixture", new RgbColor(80, 180, 73), swatches, surfaceY: 0,
                backgroundCalibrated: true, brickColorTolerance: 0.55);
            rgb = new RgbImage(256, 256, new byte[256 * 256 * 3]);
            for (int y = 0; y < 256; y++)
                for (int x = 0; x < 256; x++)
                    rgb.SetPixel(x, y, Calibration.Background.R, Calibration.Background.G, Calibration.Background.B);
            samples = CameraProjection.CreateSamples(board, Calibration, (double x, double y, double z, out double u, out double v) =>
            {
                Vector2 point = map.Map((float)(x / (board.Width * board.CellSize)), 1 - (float)(z / (board.Height * board.CellSize)));
                u = point.x * rgb.Width - .5; v = point.y * rgb.Height - .5;
                return true;
            });
            Paint(wall, swatches[0].Value);
            Paint(tower, new RgbColor(220, 108, 110)); // Shifted red from a different exposure/white balance.
        }

        public void Clear(GridPoint cell) => Paint(cell, Calibration.Background);

        private void Paint(GridPoint cell, RgbColor color)
        {
            foreach (GridSample sample in samples[board.Index(cell.X, cell.Y)])
                rgb.SetPixel((int)Math.Floor(sample.PixelX + .5), (int)Math.Floor(sample.PixelY + .5), color.R, color.G, color.B);
        }

        public void RequireFreshFrame() => usedFrame = Time.frameCount;
        public bool TryCapture(out RgbImage frame, out GridSample[][] grid, out DateTimeOffset timestamp)
        {
            frame = rgb; grid = samples; timestamp = DateTimeOffset.UtcNow;
            if (!Ready || usedFrame == Time.frameCount) return false;
            usedFrame = Time.frameCount;
            Accepted++;
            return true;
        }
    }
}
