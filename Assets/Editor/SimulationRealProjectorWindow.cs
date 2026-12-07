using System;
using System.Collections.Generic;
using Brick2Life.Application;
using Brick2Life.Feedback;
using Brick2Life.Simulation;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Brick2Life.Editor
{
    /// <summary>
    /// Editor Play Mode real-projector output window. Supports both a movable utility window
    /// and a borderless full-screen popup snapped directly onto a Windows extended projector display,
    /// with live 4-corner mouse dragging and keyboard calibration.
    /// </summary>
    [InitializeOnLoad]
    public sealed class SimulationRealProjectorWindow : EditorWindow
    {
        private static SimulationRealProjectorWindow activeWindow;

        private SimulationRealProjectorOutput output;
        private RenderTexture frameTexture;
        private bool borderlessFullscreen;
        private bool draggingCorner;
        private double nextRepaint;
        private IntPtr nativeWindowHandle;
#if UNITY_EDITOR_WIN
        private bool hasTargetMonitor;
        private WindowsDisplayEnumerator.MonitorBounds targetMonitor;
#endif

        static SimulationRealProjectorWindow()
        {
            SimulationRealProjectorOutput.EditorOpenWindowRequested = OpenWindowed;
            SimulationRealProjectorOutput.EditorFullscreenRequested = OpenFullscreenOnSecondDisplay;
            SimulationRealProjectorOutput.EditorDisplaySummaryProvider = DescribeEditorDisplays;
            EditorApplication.playModeStateChanged += OnPlayModeChanged;
            AssemblyReloadEvents.beforeAssemblyReload += CloseWindow;
            ProjectionCaptureGate.VisibilityChanged += RepaintActive;
        }

        private static void OnPlayModeChanged(PlayModeStateChange state)
        {
            if (state == PlayModeStateChange.ExitingPlayMode) CloseWindow();
        }

        private static void RepaintActive()
        {
            if (activeWindow != null) activeWindow.Repaint();
        }

        [MenuItem("Brick2Life/Projector/Open real projector window")]
        public static void OpenWindowed()
        {
            if (!EditorApplication.isPlaying)
            {
                Debug.LogWarning("请先进入 Play 模式，再打开真实投影输出窗口。");
                return;
            }
            var targetOutput = FindOrCreateOutput();
            if (targetOutput == null)
            {
                Debug.LogWarning("当前场景缺少 SimulationProjectedLight，请先打开仿真场景并安装反馈。");
                return;
            }
            OpenInternal(targetOutput, fullscreenOnSecondary: false, targetMonitorIndex: -1);
        }

        [MenuItem("Brick2Life/Projector/Fullscreen on second display")]
        public static void OpenFullscreenOnSecondDisplay()
        {
            if (!EditorApplication.isPlaying)
            {
                Debug.LogWarning("请先进入 Play 模式，再全屏输出到扩展投影屏。");
                return;
            }
            var targetOutput = FindOrCreateOutput();
            if (targetOutput == null)
            {
                Debug.LogWarning("当前场景缺少 SimulationProjectedLight，请先打开仿真场景并安装反馈。");
                return;
            }
            OpenInternal(targetOutput, fullscreenOnSecondary: true, targetMonitorIndex: targetOutput.TargetDisplayIndex);
        }

        [MenuItem("Brick2Life/Projector/Close real projector output")]
        public static void CloseWindow()
        {
            if (activeWindow != null)
            {
                SimulationRealProjectorWindow closing = activeWindow;
                activeWindow = null;
                closing.Close();
            }
        }

        private static SimulationRealProjectorOutput FindOrCreateOutput()
        {
            var existing = Object.FindFirstObjectByType<SimulationRealProjectorOutput>();
            if (existing != null) return existing;
            var light = Object.FindFirstObjectByType<SimulationProjectedLight>();
            return light != null ? light.gameObject.AddComponent<SimulationRealProjectorOutput>() : null;
        }

        private static void OpenInternal(SimulationRealProjectorOutput targetOutput, bool fullscreenOnSecondary, int targetMonitorIndex)
        {
            CloseWindow();
            Rect targetRect = new Rect(120, 120, 960, 540);
            bool usePopup = false;

#if UNITY_EDITOR_WIN
            bool hasMonitor = false;
            WindowsDisplayEnumerator.MonitorBounds chosenMonitor = default;
            List<WindowsDisplayEnumerator.MonitorBounds> monitors = WindowsDisplayEnumerator.GetMonitors();
            if (fullscreenOnSecondary)
            {
                int idx = targetMonitorIndex >= 1 && targetMonitorIndex < monitors.Count
                    ? targetMonitorIndex
                    : (monitors.Count > 1 ? 1 : -1);
                if (idx >= 1)
                {
                    chosenMonitor = monitors[idx];
                    hasMonitor = true;
                    float scale = chosenMonitor.ScaleFactor;
                    targetRect = new Rect(chosenMonitor.Left / scale, chosenMonitor.Top / scale,
                        chosenMonitor.Width / scale, chosenMonitor.Height / scale);
                    usePopup = true;
                    if (!System.IO.File.Exists(targetOutput.CalibrationFilePath))
                        targetOutput.ResetCenteredSquare(chosenMonitor.Width, chosenMonitor.Height);
                    Debug.Log($"真实投影输出已全屏定位到扩展屏 {idx + 1}：{chosenMonitor.DeviceName}（{chosenMonitor.Width}×{chosenMonitor.Height}），按 Esc 可退出全屏。");
                }
                else
                {
                    Debug.LogWarning("当前 Windows 仅检测到 1 块活动屏幕，无法定位扩展第二屏。请按 Win+P 选择“扩展”后重试；已改为打开普通投影窗口。");
                }
            }
            else if (monitors.Count > 1)
            {
                WindowsDisplayEnumerator.MonitorBounds m = monitors[1];
                float scale = m.ScaleFactor;
                targetRect = new Rect(m.Left / scale + 40, m.Top / scale + 40,
                    Mathf.Min(960, m.Width / scale - 80), Mathf.Min(540, m.Height / scale - 80));
            }
            HashSet<IntPtr> windowsBefore = usePopup ? WindowsDisplayEnumerator.SnapshotVisibleThreadWindows() : null;
#else
            if (fullscreenOnSecondary)
                Debug.LogWarning("编辑器一键定位扩展屏仅支持 Windows；请手动将投影窗口拖到投影屏。");
#endif

            activeWindow = CreateInstance<SimulationRealProjectorWindow>();
            activeWindow.output = targetOutput;
            activeWindow.borderlessFullscreen = usePopup;
            activeWindow.titleContent = new GUIContent("真实投影输出");
            activeWindow.minSize = new Vector2(320, 200);
            activeWindow.maxSize = new Vector2(8192, 8192);
            activeWindow.position = targetRect;

            if (usePopup)
            {
                activeWindow.ShowPopup();
                activeWindow.Focus();
#if UNITY_EDITOR_WIN
                if (hasMonitor)
                {
                    activeWindow.hasTargetMonitor = true;
                    activeWindow.targetMonitor = chosenMonitor;
                    activeWindow.nativeWindowHandle = WindowsDisplayEnumerator.FindNewlyOpenedWindow(windowsBefore);
                    WindowsDisplayEnumerator.MoveWindowToPhysicalMonitor(activeWindow.nativeWindowHandle, chosenMonitor);
                    SimulationRealProjectorWindow captured = activeWindow;
                    EditorApplication.delayCall += () =>
                    {
                        if (captured == null || captured != activeWindow || !captured.hasTargetMonitor) return;
                        WindowsDisplayEnumerator.MoveWindowToPhysicalMonitor(captured.nativeWindowHandle, captured.targetMonitor);
                        captured.Repaint();
                    };
                }
#endif
            }
            else
            {
                activeWindow.ShowUtility();
                activeWindow.Focus();
            }
        }

        private void SnapToCurrentMonitorFullscreen()
        {
#if UNITY_EDITOR_WIN
            List<WindowsDisplayEnumerator.MonitorBounds> monitors = WindowsDisplayEnumerator.GetMonitors();
            if (monitors.Count == 0) return;
            float ppp = Mathf.Max(1f, EditorGUIUtility.pixelsPerPoint);
            Vector2 centerPx = position.center * ppp;
            WindowsDisplayEnumerator.MonitorBounds best = monitors[0];
            foreach (var m in monitors)
            {
                if (centerPx.x >= m.Left && centerPx.x < m.Left + m.Width &&
                    centerPx.y >= m.Top && centerPx.y < m.Top + m.Height)
                {
                    best = m;
                    break;
                }
            }
            Rect rect = new Rect(best.Left / best.ScaleFactor, best.Top / best.ScaleFactor,
                best.Width / best.ScaleFactor, best.Height / best.ScaleFactor);
            SimulationRealProjectorOutput targetOutput = output;
            HashSet<IntPtr> before = WindowsDisplayEnumerator.SnapshotVisibleThreadWindows();
            CloseWindow();
            activeWindow = CreateInstance<SimulationRealProjectorWindow>();
            activeWindow.output = targetOutput;
            activeWindow.borderlessFullscreen = true;
            activeWindow.hasTargetMonitor = true;
            activeWindow.targetMonitor = best;
            activeWindow.titleContent = new GUIContent("真实投影输出");
            activeWindow.maxSize = new Vector2(8192, 8192);
            activeWindow.position = rect;
            activeWindow.ShowPopup();
            activeWindow.Focus();
            activeWindow.nativeWindowHandle = WindowsDisplayEnumerator.FindNewlyOpenedWindow(before);
            WindowsDisplayEnumerator.MoveWindowToPhysicalMonitor(activeWindow.nativeWindowHandle, best);
            SimulationRealProjectorWindow captured = activeWindow;
            EditorApplication.delayCall += () =>
            {
                if (captured == null || captured != activeWindow || !captured.hasTargetMonitor) return;
                WindowsDisplayEnumerator.MoveWindowToPhysicalMonitor(captured.nativeWindowHandle, captured.targetMonitor);
                captured.Repaint();
            };
#endif
        }

        private static string DescribeEditorDisplays()
        {
#if UNITY_EDITOR_WIN
            List<WindowsDisplayEnumerator.MonitorBounds> monitors = WindowsDisplayEnumerator.GetMonitors();
            string winState = activeWindow != null
                ? (activeWindow.borderlessFullscreen ? " · 全屏输出中" : " · 窗口输出中")
                : " · 未打开输出窗";
            if (monitors.Count <= 1)
                return "编辑器：检测到 1 屏（Win+P 选“扩展”可接投影仪）" + winState;
            var second = monitors[1];
            return $"编辑器：检测到 {monitors.Count} 屏 · 屏2 {second.Width}×{second.Height}" + winState;
#else
            return "编辑器：请打开投影窗口并拖至第二屏";
#endif
        }

        private void Update()
        {
            if (!EditorApplication.isPlaying)
            {
                CloseWindow();
                return;
            }
            if (EditorApplication.timeSinceStartup < nextRepaint) return;
            nextRepaint = EditorApplication.timeSinceStartup + 1.0 / 60.0;
            if (output != null && frameTexture != null && frameTexture.IsCreated())
                output.BlitWarpedOutput(frameTexture, frameTexture.width, frameTexture.height);
            Repaint();
        }

        private void OnGUI()
        {
            if (!EditorApplication.isPlaying || output == null)
            {
                EditorGUILayout.HelpBox("请在 Play 模式下使用 Brick2Life/Projector 菜单打开真实投影输出。", MessageType.Info);
                return;
            }

            float topOffset = 0f;
            if (!borderlessFullscreen)
            {
                topOffset = 22f;
                using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
                {
                    bool calib = GUILayout.Toggle(output.CalibrationMode, "校准模式 (F10)", EditorStyles.toolbarButton, GUILayout.Width(104));
                    if (calib != output.CalibrationMode) output.CalibrationMode = calib;
                    bool grid = GUILayout.Toggle(output.ShowTestGrid, "10×10 网格", EditorStyles.toolbarButton, GUILayout.Width(84));
                    if (grid != output.ShowTestGrid) output.ShowTestGrid = grid;
                    bool gridOnly = GUILayout.Toggle(output.GridOnly, "仅网格", EditorStyles.toolbarButton, GUILayout.Width(64));
                    if (gridOnly != output.GridOnly) output.GridOnly = gridOnly;
                    GUILayout.FlexibleSpace();
                    if (GUILayout.Button("保存校准", EditorStyles.toolbarButton, GUILayout.Width(68))) output.SaveCalibration();
                    if (GUILayout.Button("全屏到扩展屏", EditorStyles.toolbarButton, GUILayout.Width(96)))
                    {
                        EditorApplication.delayCall += OpenFullscreenOnSecondDisplay;
                        return;
                    }
                    if (GUILayout.Button("全屏当前屏", EditorStyles.toolbarButton, GUILayout.Width(82)))
                    {
                        EditorApplication.delayCall += SnapToCurrentMonitorFullscreen;
                        return;
                    }
                }
            }

            Rect viewport = new Rect(0, topOffset, position.width, Mathf.Max(32, position.height - topOffset));
            if (!output.ShowingCameraAlignmentPattern)
                HandleInput(viewport);

            if (Event.current.type == EventType.Repaint)
            {
                int w = Mathf.Clamp(Mathf.RoundToInt(viewport.width * EditorGUIUtility.pixelsPerPoint), 64, 4096);
                int h = Mathf.Clamp(Mathf.RoundToInt(viewport.height * EditorGUIUtility.pixelsPerPoint), 64, 4096);
                bool resized = frameTexture == null || frameTexture.width != w || frameTexture.height != h;
                EnsureFrameTexture(w, h);
                if (resized) output.BlitWarpedOutput(frameTexture, w, h);
                GUI.DrawTexture(viewport, frameTexture, ScaleMode.StretchToFill, false);

                if (output.CalibrationMode && !output.ShowingCameraAlignmentPattern)
                    DrawCalibrationHints(viewport);
            }
        }

        private void HandleInput(Rect viewport)
        {
            Event e = Event.current;
            if (e.type == EventType.KeyDown)
            {
                if (e.keyCode == KeyCode.Escape && borderlessFullscreen)
                {
                    e.Use();
                    EditorApplication.delayCall += OpenWindowed;
                    return;
                }
                if (e.keyCode == KeyCode.F10)
                {
                    output.CalibrationMode = !output.CalibrationMode;
                    e.Use();
                    Repaint();
                    return;
                }
                if (output.CalibrationMode)
                {
                    if (e.keyCode == KeyCode.Alpha1 || e.keyCode == KeyCode.Keypad1) { output.SelectedCorner = WarpCorner.BottomLeft; e.Use(); }
                    else if (e.keyCode == KeyCode.Alpha2 || e.keyCode == KeyCode.Keypad2) { output.SelectedCorner = WarpCorner.BottomRight; e.Use(); }
                    else if (e.keyCode == KeyCode.Alpha3 || e.keyCode == KeyCode.Keypad3) { output.SelectedCorner = WarpCorner.TopRight; e.Use(); }
                    else if (e.keyCode == KeyCode.Alpha4 || e.keyCode == KeyCode.Keypad4) { output.SelectedCorner = WarpCorner.TopLeft; e.Use(); }
                    else if (e.keyCode == KeyCode.G) { output.ShowTestGrid = !output.ShowTestGrid; e.Use(); }
                    else if (e.control && e.keyCode == KeyCode.S) { output.SaveCalibration(); e.Use(); }
                    else
                    {
                        double step = e.shift ? 0.02 : e.control ? 0.001 : 0.005;
                        if (e.keyCode == KeyCode.LeftArrow) { output.TryNudgeSelectedCorner(-step, 0); e.Use(); }
                        else if (e.keyCode == KeyCode.RightArrow) { output.TryNudgeSelectedCorner(step, 0); e.Use(); }
                        else if (e.keyCode == KeyCode.UpArrow) { output.TryNudgeSelectedCorner(0, step); e.Use(); }
                        else if (e.keyCode == KeyCode.DownArrow) { output.TryNudgeSelectedCorner(0, -step); e.Use(); }
                    }
                    Repaint();
                }
            }

            if (!output.CalibrationMode) return;

            int controlId = GUIUtility.GetControlID(FocusType.Passive);
            if (e.type == EventType.MouseDown && e.button == 0 && viewport.Contains(e.mousePosition))
            {
                Focus();
                WarpPoint pt = ToNormalized(e.mousePosition, viewport);
                if (output.Config.TryPickNearestCorner(pt, 0.08, out WarpCorner picked))
                {
                    output.SelectedCorner = picked;
                    draggingCorner = true;
                    GUIUtility.hotControl = controlId;
                    e.Use();
                    Repaint();
                }
            }
            else if (e.type == EventType.MouseDrag && draggingCorner && GUIUtility.hotControl == controlId)
            {
                WarpPoint pt = ToNormalized(e.mousePosition, viewport);
                output.TrySetCorner(output.SelectedCorner, pt);
                e.Use();
                Repaint();
            }
            else if (e.type == EventType.MouseUp && draggingCorner)
            {
                draggingCorner = false;
                if (GUIUtility.hotControl == controlId) GUIUtility.hotControl = 0;
                e.Use();
            }
        }

        private void DrawCalibrationHints(Rect viewport)
        {
            string hint = borderlessFullscreen
                ? "校准模式：拖动四角对齐棋盘 · 1-4 选角 · 方向键微调 · G 网格 · Ctrl+S 保存 · F10 隐藏提示 · Esc 退出全屏"
                : "校准模式：拖动四角对齐棋盘 · 1-4 选角 · 方向键微调 · Ctrl+S 保存";
            var bgRect = new Rect(viewport.x + 12, viewport.y + 10, Mathf.Min(viewport.width - 24, 680), 24);
            EditorGUI.DrawRect(bgRect, new Color(0, 0, 0, 0.72f));
            GUI.Label(new Rect(bgRect.x + 8, bgRect.y + 3, bgRect.width - 16, 20), hint, EditorStyles.whiteLabel);

            string[] labels = { "1 BL(原点)", "2 BR", "3 TR", "4 TL" };
            for (int i = 0; i < 4; i++)
            {
                WarpPoint p = output.Config.GetCorner((WarpCorner)i);
                float gx = viewport.x + (float)p.X * viewport.width;
                float gy = viewport.y + (1f - (float)p.Y) * viewport.height;
                var labelRect = new Rect(Mathf.Clamp(gx + 10, viewport.x + 4, viewport.xMax - 90),
                    Mathf.Clamp(gy - 10, viewport.y + 4, viewport.yMax - 22), 86, 20);
                EditorGUI.DrawRect(labelRect, new Color(0, 0, 0, 0.65f));
                GUI.Label(new Rect(labelRect.x + 4, labelRect.y + 1, labelRect.width - 6, 18), labels[i], EditorStyles.whiteMiniLabel);
            }
        }

        private static WarpPoint ToNormalized(Vector2 mousePos, Rect viewport)
        {
            double nx = (mousePos.x - viewport.x) / Math.Max(1.0, viewport.width);
            double ny = 1.0 - (mousePos.y - viewport.y) / Math.Max(1.0, viewport.height);
            return new WarpPoint(nx, ny);
        }

        private void EnsureFrameTexture(int width, int height)
        {
            if (frameTexture != null && frameTexture.width == width && frameTexture.height == height) return;
            ReleaseFrameTexture();
            frameTexture = new RenderTexture(width, height, 0, RenderTextureFormat.ARGB32)
            {
                name = "RealProjectorEditorFrame",
                hideFlags = HideFlags.HideAndDontSave
            };
            frameTexture.Create();
        }

        private void ReleaseFrameTexture()
        {
            if (frameTexture == null) return;
            frameTexture.Release();
            DestroyImmediate(frameTexture);
            frameTexture = null;
        }

        private void OnDisable()
        {
            draggingCorner = false;
            ReleaseFrameTexture();
            if (activeWindow == this) activeWindow = null;
        }
    }
}
