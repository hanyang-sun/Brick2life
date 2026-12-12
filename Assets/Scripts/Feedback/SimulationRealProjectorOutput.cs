using System;
using System.IO;
using Brick2Life.Application;
using Brick2Life.Core;
using Brick2Life.Simulation;
using Brick2Life.Vision;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using UnityApp = UnityEngine.Application;

namespace Brick2Life.Feedback
{
    /// <summary>
    /// Outputs the virtual projector's black-background image onto a real physical projector display
    /// with 4-corner projective homography calibration, alignment grid, orientation transforms,
    /// and CaptureGate blanking synchronization.
    /// Works in both Standalone Player (Unity Multi-Display) and Editor Play Mode (via Editor window).
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class SimulationRealProjectorOutput : MonoBehaviour, IRealProjectorCommandSource
    {
        private const string CalibrationFileName = "real-projector-calibration.json";
        private const string WarpShaderPath = "ProjectedLight/ProjectorWarpOutput";

        [SerializeField] private SimulationProjectedLight projectedLight;
        [SerializeField] private bool outputEnabled = true;
        [Tooltip("0-based Unity Display 索引；1 表示 Windows 扩展第二屏（Display 2）。")]
        [SerializeField, Range(0, 7)] private int targetDisplayIndex = 1;
        [Tooltip("启用后将四角直接对齐 10×10 棋盘区域，而不是包含边缘留白的完整 12×12 输出画幅。")]
        [SerializeField] private bool cropToBoard = true;
        [SerializeField] private bool autoLoadCalibration = true;

        private ProjectorWarpConfig config = ProjectorWarpConfig.CenteredSquare(1920, 1080);
        private ProjectorMountPose installationPose;
        private bool installationPoseEnabled;
        private WarpCorner selectedCorner = WarpCorner.BottomLeft;
        private bool calibrationMode;
        private bool showTestGrid;
        private bool gridOnly;
        private Material warpMaterial;
        private Camera playerOutputCamera;
        private BlitCameraHook playerBlitHook;
        private bool draggingPlayerCorner;
        private int activePlayerDisplay = -1;
        private Texture cameraAlignmentPattern;
        private Texture2D commandReadback;
        private bool trackCamera, hasProjected;
        private readonly ProjectionTimeline timeline = new ProjectionTimeline();
        private readonly CommandFrame[] history = new CommandFrame[ProjectionTimeline.Capacity];
        private struct CommandFrame
        {
            public RenderTexture texture;
            public Rect rect;
            public bool screenAligned, flipX;
        }

        internal double CameraAlignmentPatternShownAt { get; private set; } = double.PositiveInfinity;
        public bool ShowingCameraAlignmentPattern => cameraAlignmentPattern != null;

        public static Action EditorOpenWindowRequested;
        public static Action EditorFullscreenRequested;
        public static Func<string> EditorDisplaySummaryProvider;

        public event Action Changed;

        public SimulationProjectedLight ProjectedLight => projectedLight;
        public ProjectorWarpConfig Config => config;
        public ProjectorMountPose InstallationPose => installationPose;
        public bool InstallationPoseEnabled => installationPoseEnabled;
        public WarpCorner SelectedCorner
        {
            get => selectedCorner;
            set { if (selectedCorner != value) { selectedCorner = value; NotifyChanged(); } }
        }
        public bool OutputEnabled
        {
            get => outputEnabled;
            set
            {
                if (outputEnabled == value) return;
                outputEnabled = value;
                if (!value) ReleaseHistory();
                SyncPlayerDisplayCamera();
                NotifyChanged();
            }
        }
        public int TargetDisplayIndex
        {
            get => targetDisplayIndex;
            set
            {
                int clamped = Mathf.Clamp(value, 0, 7);
                if (targetDisplayIndex == clamped) return;
                targetDisplayIndex = clamped;
                SyncPlayerDisplayCamera();
                NotifyChanged();
            }
        }
        public bool CropToBoard
        {
            get => cropToBoard;
            set { if (cropToBoard != value) { cropToBoard = value; NotifyChanged(); } }
        }
        public bool CalibrationMode
        {
            get => calibrationMode;
            set
            {
                if (calibrationMode == value) return;
                calibrationMode = value;
                if (calibrationMode) showTestGrid = true;
                else draggingPlayerCorner = false;
                NotifyChanged();
            }
        }
        public bool ShowTestGrid
        {
            get => showTestGrid;
            set { if (showTestGrid != value) { showTestGrid = value; NotifyChanged(); } }
        }
        public bool GridOnly
        {
            get => gridOnly;
            set
            {
                if (gridOnly == value) return;
                gridOnly = value;
                if (gridOnly) showTestGrid = true;
                NotifyChanged();
            }
        }
        public bool IsPlayerSecondDisplayActive => playerOutputCamera != null && playerOutputCamera.enabled && activePlayerDisplay >= 0;
        public int DetectedPlayerDisplayCount => Display.displays != null ? Display.displays.Length : 1;
        public string CalibrationFilePath => Path.Combine(UnityApp.persistentDataPath, CalibrationFileName);
        public string LastStatusMessage { get; private set; } = "就绪";

        [Serializable]
        private sealed class CalibrationDto
        {
            public int version = 2;
            public float blX, blY, brX = 1, brY, trX = 1, trY = 1, tlX, tlY = 1;
            public bool flipX, flipY;
            public int rotationQuarterTurns;
            public float gain = 1f;
            public bool cropToBoard = true;
            public int outputResolution = 512;
            public bool installationPoseEnabled;
            public double lensHeightCm, lensHorizontalCm, lensTiltDegrees, lensAzimuthDegrees, boardWidthCm;
        }

        private sealed class BlitCameraHook : MonoBehaviour
        {
            public SimulationRealProjectorOutput Owner;
            public Camera TargetCamera;

            private void OnRenderImage(RenderTexture source, RenderTexture destination)
            {
                if (Owner == null || TargetCamera == null)
                {
                    Graphics.Blit(Texture2D.blackTexture, destination);
                    return;
                }
                int w = destination != null ? destination.width : Mathf.Max(1, TargetCamera.pixelWidth);
                int h = destination != null ? destination.height : Mathf.Max(1, TargetCamera.pixelHeight);
                Owner.BlitWarpedOutput(destination, w, h);
            }
        }

        private void Awake()
        {
            if (projectedLight == null) projectedLight = GetComponent<SimulationProjectedLight>();
            if (projectedLight == null) projectedLight = FindFirstObjectByType<SimulationProjectedLight>();
            if (autoLoadCalibration) TryLoadCalibrationInternal(silentIfMissing: true);
        }

        private void Start()
        {
            SyncPlayerDisplayCamera();
        }

        private void OnEnable()
        {
            Display.onDisplaysUpdated += SyncPlayerDisplayCamera;
            SyncPlayerDisplayCamera();
        }

        private void OnDisable()
        {
            Display.onDisplaysUpdated -= SyncPlayerDisplayCamera;
            ReleaseHistory();
            draggingPlayerCorner = false;
            if (playerOutputCamera != null) playerOutputCamera.enabled = false;
            activePlayerDisplay = -1;
        }

        private void OnDestroy()
        {
            if (playerOutputCamera != null)
            {
                if (UnityApp.isPlaying) Destroy(playerOutputCamera.gameObject);
                else DestroyImmediate(playerOutputCamera.gameObject);
                playerOutputCamera = null;
            }
            if (warpMaterial != null)
            {
                if (UnityApp.isPlaying) Destroy(warpMaterial);
                else DestroyImmediate(warpMaterial);
                warpMaterial = null;
            }
            if (commandReadback != null)
            {
                if (UnityApp.isPlaying) Destroy(commandReadback);
                else DestroyImmediate(commandReadback);
                commandReadback = null;
            }
        }

        private void Update()
        {
            if (UnityApp.isBatchMode) return;
            HandleCalibrationHotkeys();
            HandlePlayerSecondDisplayMouse();
        }

        public bool SetConfig(ProjectorWarpConfig next)
        {
            if (next == null || !next.IsValid) return false;
            config = next;
            NotifyChanged();
            return true;
        }

        public void SetInstallationPose(ProjectorMountPose pose)
        {
            installationPose = pose ?? throw new ArgumentNullException(nameof(pose));
            installationPoseEnabled = true;
            cropToBoard = true;
            LastStatusMessage = "已启用 2 cm 积木顶面补偿";
            NotifyChanged();
        }

        public void DisableInstallationPose()
        {
            installationPoseEnabled = false;
            LastStatusMessage = "已关闭积木顶面补偿";
            NotifyChanged();
        }

        internal void ShowCameraAlignmentPattern(Texture pattern)
        {
            timeline.Clear();
            cameraAlignmentPattern = pattern;
            CameraAlignmentPatternShownAt = double.PositiveInfinity;
        }

        internal void ReportCameraAlignment(string message)
        {
            LastStatusMessage = message;
            NotifyChanged();
        }

        public bool TrySetCorner(WarpCorner corner, WarpPoint point)
        {
            if (!config.TryWithCorner(corner, point, out ProjectorWarpConfig updated)) return false;
            config = updated;
            selectedCorner = corner;
            NotifyChanged();
            return true;
        }

        public bool TryNudgeSelectedCorner(double dx, double dy)
        {
            if (!config.TryNudgeCorner(selectedCorner, dx, dy, out ProjectorWarpConfig updated)) return false;
            config = updated;
            NotifyChanged();
            return true;
        }

        public void ResetCenteredSquare(double displayWidth, double displayHeight)
        {
            var square = ProjectorWarpConfig.CenteredSquare(displayWidth, displayHeight);
            config = square.WithOrientation(config.FlipX, config.FlipY, config.RotationQuarterTurns).WithGain(config.Gain);
            LastStatusMessage = "已复位为居中 1:1 比例";
            NotifyChanged();
        }

        public void ResetFullScreen()
        {
            config = ProjectorWarpConfig.FullScreen()
                .WithOrientation(config.FlipX, config.FlipY, config.RotationQuarterTurns)
                .WithGain(config.Gain);
            LastStatusMessage = "已复位为铺满全屏";
            NotifyChanged();
        }

        public void ToggleFlipX()
        {
            config = config.WithOrientation(!config.FlipX, config.FlipY, config.RotationQuarterTurns);
            NotifyChanged();
        }

        public void ToggleFlipY()
        {
            config = config.WithOrientation(config.FlipX, !config.FlipY, config.RotationQuarterTurns);
            NotifyChanged();
        }

        public void Rotate90Clockwise()
        {
            config = config.WithOrientation(config.FlipX, config.FlipY, (config.RotationQuarterTurns + 1) % 4);
            NotifyChanged();
        }

        public void SetGain(float gain)
        {
            config = config.WithGain(gain);
            NotifyChanged();
        }

        public void SetProjectorResolution(int resolution)
        {
            if (projectedLight == null) projectedLight = FindFirstObjectByType<SimulationProjectedLight>();
            if (projectedLight == null) return;
            projectedLight.OutputResolution = Mathf.Clamp(resolution, 128, 2048);
            LastStatusMessage = $"投影纹理分辨率已设为 {projectedLight.OutputResolution}×{projectedLight.OutputResolution}";
            NotifyChanged();
        }

        public bool SaveCalibration()
        {
            try
            {
                string path = CalibrationFilePath;
                string directory = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
                var dto = new CalibrationDto
                {
                    blX = (float)config.BottomLeft.X,
                    blY = (float)config.BottomLeft.Y,
                    brX = (float)config.BottomRight.X,
                    brY = (float)config.BottomRight.Y,
                    trX = (float)config.TopRight.X,
                    trY = (float)config.TopRight.Y,
                    tlX = (float)config.TopLeft.X,
                    tlY = (float)config.TopLeft.Y,
                    flipX = config.FlipX,
                    flipY = config.FlipY,
                    rotationQuarterTurns = config.RotationQuarterTurns,
                    gain = (float)config.Gain,
                    cropToBoard = cropToBoard,
                    outputResolution = projectedLight != null ? projectedLight.OutputResolution : 512,
                    installationPoseEnabled = installationPoseEnabled,
                    lensHeightCm = installationPose?.HeightCm ?? 0,
                    lensHorizontalCm = installationPose?.HorizontalCm ?? 0,
                    lensTiltDegrees = installationPose?.TiltDegrees ?? 0,
                    lensAzimuthDegrees = installationPose?.AzimuthDegrees ?? 0,
                    boardWidthCm = installationPose?.BoardWidthCm ?? 0
                };
                File.WriteAllText(path, JsonUtility.ToJson(dto, true));
                LastStatusMessage = "已保存校准参数";
                NotifyChanged();
                return true;
            }
            catch (Exception error)
            {
                LastStatusMessage = "保存失败：" + error.Message;
                Debug.LogWarning("保存真实投影校准参数失败：" + error.Message, this);
                NotifyChanged();
                return false;
            }
        }

        public bool LoadCalibration() => TryLoadCalibrationInternal(silentIfMissing: false);

        private bool TryLoadCalibrationInternal(bool silentIfMissing)
        {
            string path = CalibrationFilePath;
            if (!File.Exists(path))
            {
                if (!silentIfMissing)
                {
                    LastStatusMessage = "未找到已保存的校准文件";
                    NotifyChanged();
                }
                return false;
            }
            try
            {
                string json = File.ReadAllText(path);
                var dto = JsonUtility.FromJson<CalibrationDto>(json);
                if (dto == null) throw new InvalidOperationException("JSON 内容为空。");
                var loaded = new ProjectorWarpConfig(
                    new WarpPoint(dto.blX, dto.blY),
                    new WarpPoint(dto.brX, dto.brY),
                    new WarpPoint(dto.trX, dto.trY),
                    new WarpPoint(dto.tlX, dto.tlY),
                    dto.flipX,
                    dto.flipY,
                    dto.rotationQuarterTurns,
                    dto.gain <= 0 ? 1.0 : dto.gain);
                if (!loaded.IsValid) throw new InvalidOperationException("四角坐标不是有效凸四边形。");
                ProjectorMountPose loadedPose = null;
                if ((dto.installationPoseEnabled || dto.lensHeightCm != 0) &&
                    !ProjectorMountPose.TryCreate(dto.lensHeightCm, dto.lensHorizontalCm, dto.lensTiltDegrees, dto.lensAzimuthDegrees,
                        out loadedPose, dto.boardWidthCm == 0 ? ProjectorMountPose.DefaultBoardWidthCm : dto.boardWidthCm))
                    throw new InvalidOperationException("投影仪镜头位置参数无效。");
                config = loaded;
                cropToBoard = dto.cropToBoard;
                installationPose = loadedPose;
                installationPoseEnabled = dto.installationPoseEnabled;
                if (projectedLight != null && dto.outputResolution >= 128)
                    projectedLight.OutputResolution = dto.outputResolution;
                LastStatusMessage = "已加载校准参数";
                NotifyChanged();
                return true;
            }
            catch (Exception error)
            {
                LastStatusMessage = "加载校准失败：" + error.Message;
                Debug.LogWarning("加载真实投影校准参数失败：" + error.Message, this);
                NotifyChanged();
                return false;
            }
        }

        /// <summary>Renders the warped projector image (plus optional calibration grid/handles) into destination.</summary>
        public void BlitWarpedOutput(RenderTexture destination, int viewportWidth, int viewportHeight)
        {
            if (cameraAlignmentPattern != null && isActiveAndEnabled && outputEnabled && !ProjectionCaptureGate.IsSuppressed)
            {
                RenderTexture previous = RenderTexture.active;
                try { Graphics.Blit(cameraAlignmentPattern, destination); }
                finally { RenderTexture.active = previous; }
                if (double.IsPositiveInfinity(CameraAlignmentPatternShownAt))
                    CameraAlignmentPatternShownAt = Time.realtimeSinceStartupAsDouble;
                return;
            }
            if (warpMaterial == null)
            {
                Shader shader = Resources.Load<Shader>(WarpShaderPath);
                if (shader == null || !shader.isSupported)
                {
                    Debug.LogError("找不到或不支持真实投影形变 Shader：" + WarpShaderPath, this);
                    RenderTexture prevFallback = RenderTexture.active;
                    try { Graphics.Blit(Texture2D.blackTexture, destination); }
                    finally { RenderTexture.active = prevFallback; }
                    return;
                }
                warpMaterial = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            }

            if (projectedLight == null) projectedLight = GetComponent<SimulationProjectedLight>();

            RenderTexture previousActive = RenderTexture.active;
            try
            {
                bool suppressed = ProjectionCaptureGate.IsSuppressed;
                bool active = isActiveAndEnabled && outputEnabled && !suppressed;
                bool validTransforms = config.TryBuildTransforms(out Homography3x3 screenToBoard, out Homography3x3 boardToSourceUv);
                if (!validTransforms)
                {
                    screenToBoard = Homography3x3.Identity;
                    boardToSourceUv = Homography3x3.Identity;
                }

                Rect sourceRect = new Rect(0, 0, 1, 1);
                Texture sourceTexture = Texture2D.blackTexture;
                bool screenAligned = false;
                bool screenFlipX = false;
                if (active && !gridOnly && projectedLight != null)
                {
                    bool boardContent = cropToBoard && projectedLight.CalibrationPattern == null;
                    if (installationPoseEnabled && validTransforms && boardContent &&
                        screenToBoard.TryInvert(out Homography3x3 boardToScreen) &&
                        boardToSourceUv.TryInvert(out Homography3x3 sourceToBoard))
                    {
                        sourceTexture = projectedLight.RenderOutputForPhysicalProjector(installationPose, boardToScreen,
                            boardToSourceUv, sourceToBoard, Mathf.Max(1, viewportWidth), Mathf.Max(1, viewportHeight), out screenFlipX);
                        screenAligned = true;
                    }
                    else
                    {
                        sourceTexture = projectedLight.RenderOutputForExternalDisplay();
                        if (boardContent && projectedLight.TryGetBoardUvRect(out Rect boardRect)) sourceRect = boardRect;
                    }
                }

                float w = Mathf.Max(1, viewportWidth);
                float h = Mathf.Max(1, viewportHeight);
                warpMaterial.SetMatrix("_InvHomography", ToMatrix4x4(screenToBoard));
                warpMaterial.SetMatrix("_UvTransform", ToMatrix4x4(boardToSourceUv));
                warpMaterial.SetVector("_SourceUvRect", new Vector4(sourceRect.x, sourceRect.y, sourceRect.width, sourceRect.height));
                warpMaterial.SetFloat("_Gain", (float)config.Gain);
                warpMaterial.SetFloat("_ContentEnabled", active && !gridOnly ? 1f : 0f);
                warpMaterial.SetFloat("_ScreenAligned", screenAligned ? 1f : 0f);
                warpMaterial.SetFloat("_ScreenFlipX", screenFlipX ? 1f : 0f);
                warpMaterial.SetFloat("_ShowGrid", active && showTestGrid ? 1f : 0f);
                warpMaterial.SetFloat("_GridCells", 10f);
                warpMaterial.SetFloat("_ShowCorners", active && calibrationMode ? 1f : 0f);
                warpMaterial.SetFloat("_SelectedCorner", (float)selectedCorner);
                warpMaterial.SetVector("_Corner0", new Vector4((float)config.BottomLeft.X, (float)config.BottomLeft.Y, 0, 0));
                warpMaterial.SetVector("_Corner1", new Vector4((float)config.BottomRight.X, (float)config.BottomRight.Y, 0, 0));
                warpMaterial.SetVector("_Corner2", new Vector4((float)config.TopRight.X, (float)config.TopRight.Y, 0, 0));
                warpMaterial.SetVector("_Corner3", new Vector4((float)config.TopLeft.X, (float)config.TopLeft.Y, 0, 0));
                warpMaterial.SetVector("_ScreenParamsInv", new Vector4(1f / w, 1f / h, w / h, 0));

                Graphics.Blit(sourceTexture, destination, warpMaterial);
                if (active) hasProjected = true;
                if (trackCamera)
                {
                    if (active && validTransforms && !gridOnly && !showTestGrid && !calibrationMode &&
                        projectedLight != null && projectedLight.CalibrationPattern == null && sourceTexture != null)
                    {
                        try { RememberCommand(sourceTexture, sourceRect, screenAligned, screenFlipX); }
                        catch { timeline.Clear(); throw; }
                    }
                    else timeline.Clear();
                }
            }
            finally
            {
                RenderTexture.active = previousActive;
            }
        }

        public string GetDisplayStatusSummary()
        {
            if (UnityApp.isEditor && EditorDisplaySummaryProvider != null)
                return EditorDisplaySummaryProvider();
            int count = DetectedPlayerDisplayCount;
            if (count <= 1)
                return "仅检测到 1 块屏幕（请按 Win+P 切到“扩展”模式）";
            if (IsPlayerSecondDisplayActive)
            {
                Display disp = Display.displays[activePlayerDisplay];
                return $"已输出至屏 {activePlayerDisplay + 1}（{disp.renderingWidth}×{disp.renderingHeight}，共 {count} 屏）";
            }
            return $"已检测到 {count} 块屏幕 · 输出{(outputEnabled ? "待启用" : "已暂停")}";
        }

        public void SyncPlayerDisplayCamera()
        {
            if (UnityApp.isEditor || UnityApp.isBatchMode) return;
            timeline.Clear();
            if (!isActiveAndEnabled || !outputEnabled || Display.displays == null ||
                targetDisplayIndex < 1 || targetDisplayIndex >= Display.displays.Length)
            {
                if (playerOutputCamera != null) playerOutputCamera.enabled = false;
                activePlayerDisplay = -1;
                return;
            }

            Display target = Display.displays[targetDisplayIndex];
            if (!target.active) target.Activate();

            if (!File.Exists(CalibrationFilePath) && activePlayerDisplay < 0)
                config = ProjectorWarpConfig.CenteredSquare(target.systemWidth, target.systemHeight);

            if (playerOutputCamera == null)
            {
                var go = new GameObject("RealProjectorDisplayCamera");
                go.transform.SetParent(transform, false);
                playerOutputCamera = go.AddComponent<Camera>();
                playerOutputCamera.clearFlags = CameraClearFlags.SolidColor;
                playerOutputCamera.backgroundColor = Color.black;
                playerOutputCamera.cullingMask = 0;
                playerOutputCamera.allowHDR = false;
                playerOutputCamera.allowMSAA = false;
                playerOutputCamera.depth = 100;
                playerBlitHook = go.AddComponent<BlitCameraHook>();
                playerBlitHook.Owner = this;
                playerBlitHook.TargetCamera = playerOutputCamera;
            }

            playerOutputCamera.targetDisplay = targetDisplayIndex;
            playerOutputCamera.enabled = true;
            activePlayerDisplay = targetDisplayIndex;
            LastStatusMessage = $"已激活扩展屏 {targetDisplayIndex + 1}（{target.systemWidth}×{target.systemHeight}）";
        }

        private void HandleCalibrationHotkeys()
        {
            GameObject focused = EventSystem.current != null ? EventSystem.current.currentSelectedGameObject : null;
            if (focused != null && focused.TryGetComponent(out InputField field) && field.isFocused) return;
            if (Input.GetKeyDown(KeyCode.F10))
                CalibrationMode = !CalibrationMode;

            if (!calibrationMode) return;

            if (Input.GetKeyDown(KeyCode.Alpha1) || Input.GetKeyDown(KeyCode.Keypad1)) SelectedCorner = WarpCorner.BottomLeft;
            else if (Input.GetKeyDown(KeyCode.Alpha2) || Input.GetKeyDown(KeyCode.Keypad2)) SelectedCorner = WarpCorner.BottomRight;
            else if (Input.GetKeyDown(KeyCode.Alpha3) || Input.GetKeyDown(KeyCode.Keypad3)) SelectedCorner = WarpCorner.TopRight;
            else if (Input.GetKeyDown(KeyCode.Alpha4) || Input.GetKeyDown(KeyCode.Keypad4)) SelectedCorner = WarpCorner.TopLeft;
            else if (Input.GetKeyDown(KeyCode.G)) ShowTestGrid = !ShowTestGrid;

            bool ctrl = Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl);
            if (ctrl && Input.GetKeyDown(KeyCode.S)) { SaveCalibration(); return; }

            double step = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift)
                ? 0.02
                : ctrl ? 0.001 : 0.005;

            if (Input.GetKeyDown(KeyCode.LeftArrow)) TryNudgeSelectedCorner(-step, 0);
            if (Input.GetKeyDown(KeyCode.RightArrow)) TryNudgeSelectedCorner(step, 0);
            if (Input.GetKeyDown(KeyCode.UpArrow)) TryNudgeSelectedCorner(0, step);
            if (Input.GetKeyDown(KeyCode.DownArrow)) TryNudgeSelectedCorner(0, -step);
        }

        private void HandlePlayerSecondDisplayMouse()
        {
            if (UnityApp.isEditor || !calibrationMode || !IsPlayerSecondDisplayActive) return;
            Vector3 rel = Display.RelativeMouseAt(Input.mousePosition);
            int displayIndex = Mathf.RoundToInt(rel.z);
            if (displayIndex != activePlayerDisplay)
            {
                if (Input.GetMouseButtonUp(0)) draggingPlayerCorner = false;
                return;
            }
            Display disp = Display.displays[activePlayerDisplay];
            double nx = rel.x / Math.Max(1, disp.renderingWidth);
            double ny = rel.y / Math.Max(1, disp.renderingHeight);
            var pointer = new WarpPoint(nx, ny);

            if (Input.GetMouseButtonDown(0))
            {
                if (config.TryPickNearestCorner(pointer, 0.08, out WarpCorner picked))
                {
                    SelectedCorner = picked;
                    draggingPlayerCorner = true;
                }
            }
            else if (Input.GetMouseButton(0) && draggingPlayerCorner)
            {
                TrySetCorner(selectedCorner, pointer);
            }
            else if (Input.GetMouseButtonUp(0))
            {
                draggingPlayerCorner = false;
            }
        }

        private static Matrix4x4 ToMatrix4x4(Homography3x3 h)
        {
            var m = Matrix4x4.identity;
            m.m00 = (float)h.M00; m.m01 = (float)h.M01; m.m02 = (float)h.M02; m.m03 = 0f;
            m.m10 = (float)h.M10; m.m11 = (float)h.M11; m.m12 = (float)h.M12; m.m13 = 0f;
            m.m20 = (float)h.M20; m.m21 = (float)h.M21; m.m22 = (float)h.M22; m.m23 = 0f;
            m.m30 = 0f; m.m31 = 0f; m.m32 = 0f; m.m33 = 1f;
            return m;
        }

        public void TrackCamera(bool enabled)
        {
            trackCamera = enabled;
            timeline.Clear();
            if (!enabled) ReleaseHistory();
        }

        private void ReleaseHistory()
        {
            timeline.Clear();
            for (int i = 0; i < history.Length; ++i)
            {
                if (history[i].texture != null) RenderTexture.ReleaseTemporary(history[i].texture);
                history[i] = default;
            }
        }

        private void RememberCommand(Texture source, Rect rect, bool screenAligned, bool flipX)
        {
            // Preserve the submitted source before the next render mutates it. Only a matched frame is read back.
            int slot = timeline.Record(Time.realtimeSinceStartupAsDouble);
            if (slot < 0) return;
            ref CommandFrame entry = ref history[slot];
            int w = Mathf.Min(384, source.width), h = Mathf.Min(384, source.height);
            if (entry.texture == null || !entry.texture.IsCreated() || entry.texture.width != w || entry.texture.height != h)
            {
                if (entry.texture != null) RenderTexture.ReleaseTemporary(entry.texture);
                entry.texture = null;
                entry.texture = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGB32);
            }
            entry.rect = rect;
            entry.screenAligned = screenAligned;
            entry.flipX = flipX;
            Graphics.Blit(source, entry.texture);
        }

        public ProjectionSampleStatus SampleProjectedCommands(
            BoardDefinition definition,
            VisionCalibration floorCalibration,
            VisionCalibration topCalibration,
            double receivedAt, double delay,
            out CellProjection floorProjection,
            out CellProjection topProjection)
        {
            floorProjection = null;
            topProjection = null;
            if (!outputEnabled) return ProjectionSampleStatus.Inactive;
            if (!isActiveAndEnabled || gridOnly || showTestGrid || calibrationMode ||
                ProjectionCaptureGate.IsSuppressed || cameraAlignmentPattern != null)
                return ProjectionSampleStatus.Unavailable;
            if (!hasProjected && !IsPlayerSecondDisplayActive && delay == 0)
                return ProjectionSampleStatus.Inactive; // USB-only session, no projected output yet.
            int slot = timeline.Match(receivedAt, delay);
            if (slot < 0 || definition == null || floorCalibration == null ||
                !config.TryBuildTransforms(out Homography3x3 screenToBoard, out Homography3x3 boardToSourceUv))
                return ProjectionSampleStatus.Unavailable;
            CommandFrame entry = history[slot];
            if (entry.texture == null || !entry.texture.IsCreated() || !TryReadCommandTexture(entry.texture, out Texture2D tex))
                return ProjectionSampleStatus.Unavailable;
            float gain = (float)config.Gain;
            if (entry.screenAligned)
            {
                if (!installationPoseEnabled || !screenToBoard.TryInvert(out Homography3x3 boardToScreen))
                    return ProjectionSampleStatus.Unavailable;
                floorProjection = SampleScreenSpace(definition, floorCalibration, tex, boardToScreen, entry.flipX, gain);
                Homography3x3 topToScreen = installationPose.SurfaceToScreen(boardToScreen, Homography3x3.Identity, 1);
                topProjection = SampleScreenSpace(definition, topCalibration ?? floorCalibration, tex, topToScreen, entry.flipX, gain);
                return ProjectionSampleStatus.Matched;
            }
            floorProjection = SampleBoardSpace(definition, floorCalibration, tex, boardToSourceUv, entry.rect, gain);
            topProjection = floorProjection;
            return ProjectionSampleStatus.Matched;
        }

        private bool TryReadCommandTexture(RenderTexture source, out Texture2D target)
        {
            target = null;
            if (source == null || source.width < 1 || source.height < 1) return false;
            if (commandReadback == null || commandReadback.width != source.width || commandReadback.height != source.height)
            {
                if (commandReadback != null)
                {
                    if (UnityApp.isPlaying) Destroy(commandReadback);
                    else DestroyImmediate(commandReadback);
                }
                commandReadback = new Texture2D(source.width, source.height, TextureFormat.RGBA32, false, true)
                {
                    hideFlags = HideFlags.HideAndDontSave,
                    wrapMode = TextureWrapMode.Clamp
                };
            }
            RenderTexture previous = RenderTexture.active;
            try
            {
                RenderTexture.active = source;
                commandReadback.ReadPixels(new Rect(0, 0, source.width, source.height), 0, 0);
                target = commandReadback;
                return true;
            }
            finally
            {
                RenderTexture.active = previous;
            }
        }

        private static CellProjection SampleScreenSpace(
            BoardDefinition definition,
            VisionCalibration calibration,
            Texture2D tex,
            Homography3x3 boardToScreen,
            bool screenFlipX,
            float gain)
        {
            int count = calibration.SamplesPerAxis * calibration.SamplesPerAxis;
            int perAxis = calibration.SamplesPerAxis;
            var r = new double[definition.CellCount][];
            var g = new double[definition.CellCount][];
            var b = new double[definition.CellCount][];
            for (int cell = 0; cell < definition.CellCount; cell++)
            {
                r[cell] = new double[count];
                g[cell] = new double[count];
                b[cell] = new double[count];
                int gx = cell % definition.Width;
                int gy = cell / definition.Width;
                for (int s = 0; s < count; s++)
                {
                    CameraProjection.TopPoint(definition, gx, gy, s % perAxis, s / perAxis, perAxis, calibration.Inset,
                        calibration.SurfaceY, out double wx, out _, out double wz);
                    var boardPoint = new WarpPoint(wx / (definition.Width * definition.CellSize), wz / (definition.Height * definition.CellSize));
                    if (!boardToScreen.TryTransform(boardPoint, out WarpPoint screen)) continue;
                    double u = screenFlipX ? 1.0 - screen.X : screen.X;
                    double v = screen.Y;
                    if (u < 0 || u > 1 || v < 0 || v > 1) continue;
                    Color px = SampleFilteredColor(tex, (float)u, (float)v);
                    r[cell][s] = LinearizeCommand(px.r * gain);
                    g[cell][s] = LinearizeCommand(px.g * gain);
                    b[cell][s] = LinearizeCommand(px.b * gain);
                }
            }
            return CellProjection.FromSamples(r, g, b);
        }

        private static CellProjection SampleBoardSpace(
            BoardDefinition definition,
            VisionCalibration calibration,
            Texture2D tex,
            Homography3x3 boardToSourceUv,
            Rect sourceRect,
            float gain)
        {
            int count = calibration.SamplesPerAxis * calibration.SamplesPerAxis;
            int perAxis = calibration.SamplesPerAxis;
            var r = new double[definition.CellCount][];
            var g = new double[definition.CellCount][];
            var b = new double[definition.CellCount][];
            for (int cell = 0; cell < definition.CellCount; cell++)
            {
                r[cell] = new double[count];
                g[cell] = new double[count];
                b[cell] = new double[count];
                int gx = cell % definition.Width;
                int gy = cell / definition.Width;
                for (int s = 0; s < count; s++)
                {
                    CameraProjection.TopPoint(definition, gx, gy, s % perAxis, s / perAxis, perAxis, calibration.Inset,
                        calibration.SurfaceY, out double wx, out _, out double wz);
                    var boardPoint = new WarpPoint(wx / (definition.Width * definition.CellSize), wz / (definition.Height * definition.CellSize));
                    if (!boardToSourceUv.TryTransform(boardPoint, out WarpPoint oriented)) continue;
                    float u = sourceRect.x + Mathf.Clamp01((float)oriented.X) * sourceRect.width;
                    float v = sourceRect.y + Mathf.Clamp01((float)oriented.Y) * sourceRect.height;
                    Color px = SampleFilteredColor(tex, u, v);
                    r[cell][s] = LinearizeCommand(px.r * gain);
                    g[cell][s] = LinearizeCommand(px.g * gain);
                    b[cell][s] = LinearizeCommand(px.b * gain);
                }
            }
            return CellProjection.FromSamples(r, g, b);
        }

        private static Color SampleFilteredColor(Texture2D tex, float u, float v)
        {
            float du = 1.25f / Mathf.Max(1, tex.width);
            float dv = 1.25f / Mathf.Max(1, tex.height);
            return tex.GetPixelBilinear(u, v) * 0.5f
                + (tex.GetPixelBilinear(u + du, v)
                 + tex.GetPixelBilinear(u - du, v)
                 + tex.GetPixelBilinear(u, v + dv)
                 + tex.GetPixelBilinear(u, v - dv)) * 0.125f;
        }

        private static double LinearizeCommand(float value) => Math.Pow(Mathf.Clamp01(value), 2.2);

        private void NotifyChanged()
        {
            timeline.Clear();
            Changed?.Invoke();
        }
    }
}
