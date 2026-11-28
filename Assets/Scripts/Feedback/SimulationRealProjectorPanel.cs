using System;
using Brick2Life.Application;
using UnityEngine;
using UnityEngine.UI;
using UnityApp = UnityEngine.Application;

namespace Brick2Life.Feedback
{
    /// <summary>
    /// Collapsible workspace overlay panel (F9) to enable, target, align, orient, and save
    /// real physical projector output from both Editor Play Mode and Windows Player.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class SimulationRealProjectorPanel : MonoBehaviour
    {
        [SerializeField] private SimulationRealProjectorOutput output;

        private Font font;
        private GameObject body;
        private Text statusText;
        private Text cornerText;
        private Text gainText;
        private Text outputBtnLabel;
        private Text calibBtnLabel;
        private Text gridBtnLabel;
        private Text gridOnlyBtnLabel;
        private Text displayBtnLabel;
        private Text resBtnLabel;
        private Text cropBtnLabel;
        private Text stepBtnLabel;
        private Text flipXBtnLabel;
        private Text flipYBtnLabel;
        private Text rotBtnLabel;
        private Button[] cornerButtons;
        private double nudgeStep = 0.005;
        private int stepTier = 1; // 0: 0.001, 1: 0.005, 2: 0.02

        private static readonly string[] CornerNames = { "1 左下(原点)", "2 右下", "3 右上", "4 左上" };
        private static readonly double[] StepValues = { 0.001, 0.005, 0.02 };
        private static readonly string[] StepLabels = { "步长: 极细", "步长: 标准", "步长: 粗调" };

        private void Awake()
        {
            if (output == null) output = GetComponent<SimulationRealProjectorOutput>();
            if (output == null) output = FindFirstObjectByType<SimulationRealProjectorOutput>();
            font = Resources.Load<Font>("Fonts/NotoSansSC-Regular");
            if (font == null) font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        }

        private void Start()
        {
            if (UnityApp.isBatchMode) return;
            CreateUi();
            if (output != null) output.Changed += Refresh;
            Refresh();
        }

        private void OnDestroy()
        {
            if (output != null) output.Changed -= Refresh;
        }

        private void Update()
        {
            if (UnityApp.isBatchMode || body == null) return;
            if (Input.GetKeyDown(KeyCode.F9))
            {
                body.SetActive(!body.activeSelf);
                if (body.activeSelf) Refresh();
            }
        }

        private void CreateUi()
        {
            var canvasObj = new GameObject("RealProjectorCanvas");
            canvasObj.transform.SetParent(transform, false);
            var canvas = canvasObj.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 42;
            var scaler = canvasObj.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1600, 900);
            scaler.matchWidthOrHeight = 0.5f;
            canvasObj.AddComponent<GraphicRaycaster>();

            // Toggle button positioned beside "战斗面板 ▾" at top-left, clear of center recognition button.
            Button toggle = AddButton(canvasObj.transform, "真实投影 · F9", () =>
            {
                if (body != null) { body.SetActive(!body.activeSelf); if (body.activeSelf) Refresh(); }
            });
            var toggleRect = (RectTransform)toggle.transform;
            toggleRect.anchorMin = new Vector2(0, 1); toggleRect.anchorMax = new Vector2(0, 1);
            toggleRect.pivot = new Vector2(0, 1);
            toggleRect.sizeDelta = new Vector2(138, 28);
            toggleRect.anchoredPosition = new Vector2(150, -12);

            body = new GameObject("RealProjectorBody");
            body.transform.SetParent(canvasObj.transform, false);
            var bg = body.AddComponent<Image>();
            bg.color = new Color(0.08f, 0.10f, 0.14f, 0.94f);
            var rect = bg.rectTransform;
            rect.anchorMin = new Vector2(0, 1); rect.anchorMax = new Vector2(0, 1);
            rect.pivot = new Vector2(0, 1);
            rect.anchoredPosition = new Vector2(150, -46);
            rect.sizeDelta = new Vector2(468, 0);

            var fitter = body.AddComponent<ContentSizeFitter>();
            fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            var layout = body.AddComponent<VerticalLayoutGroup>();
            layout.padding = new RectOffset(10, 10, 10, 10);
            layout.spacing = 6;
            layout.childControlWidth = true; layout.childControlHeight = true;
            layout.childForceExpandWidth = true; layout.childForceExpandHeight = false;

            AddText(body.transform, "真实投影输出与四角校准（F9 面板 · F10 校准）", 15, FontStyle.Bold);
            statusText = AddText(body.transform, "状态：检测中…", 13);

            // Row 1: Editor window controls (when running inside Unity Editor)
            if (UnityApp.isEditor)
            {
                Transform editorRow = AddRow(body.transform);
                AddButton(editorRow, "打开投影窗口", () => SimulationRealProjectorOutput.EditorOpenWindowRequested?.Invoke());
                AddButton(editorRow, "无边框全屏到扩展屏", () => SimulationRealProjectorOutput.EditorFullscreenRequested?.Invoke());
            }

            // Row 2: Output, Calibration, Grid
            Transform row1 = AddRow(body.transform);
            outputBtnLabel = AddButton(row1, "输出：开", () => { if (output != null) output.OutputEnabled = !output.OutputEnabled; }).GetComponentInChildren<Text>();
            calibBtnLabel = AddButton(row1, "校准：关", () => { if (output != null) output.CalibrationMode = !output.CalibrationMode; }).GetComponentInChildren<Text>();
            gridBtnLabel = AddButton(row1, "网格：关", () => { if (output != null) output.ShowTestGrid = !output.ShowTestGrid; }).GetComponentInChildren<Text>();
            gridOnlyBtnLabel = AddButton(row1, "仅网格", () => { if (output != null) output.GridOnly = !output.GridOnly; }).GetComponentInChildren<Text>();

            // Row 3: Display index, Resolution, Board crop
            Transform row2 = AddRow(body.transform);
            displayBtnLabel = AddButton(row2, "目标：屏 2", CycleTargetDisplay).GetComponentInChildren<Text>();
            resBtnLabel = AddButton(row2, "纹理：512", CycleResolution).GetComponentInChildren<Text>();
            cropBtnLabel = AddButton(row2, "范围：10×10棋盘", () => { if (output != null) output.CropToBoard = !output.CropToBoard; }).GetComponentInChildren<Text>();

            // Row 4: Corners
            cornerText = AddText(body.transform, "四角校准：按 1-4 选角，方向键或投影屏鼠标拖拽对齐", 13);
            Transform cornerRow = AddRow(body.transform);
            cornerButtons = new Button[4];
            for (int i = 0; i < 4; i++)
            {
                WarpCorner corner = (WarpCorner)i;
                cornerButtons[i] = AddButton(cornerRow, CornerNames[i], () =>
                {
                    if (output == null) return;
                    output.CalibrationMode = true;
                    output.SelectedCorner = corner;
                });
            }

            // Row 5: Nudge buttons & step size
            Transform nudgeRow = AddRow(body.transform);
            AddButton(nudgeRow, "←", () => Nudge(-nudgeStep, 0));
            AddButton(nudgeRow, "↑", () => Nudge(0, nudgeStep));
            AddButton(nudgeRow, "↓", () => Nudge(0, -nudgeStep));
            AddButton(nudgeRow, "→", () => Nudge(nudgeStep, 0));
            stepBtnLabel = AddButton(nudgeRow, StepLabels[stepTier], () =>
            {
                stepTier = (stepTier + 1) % StepValues.Length;
                nudgeStep = StepValues[stepTier];
                Refresh();
            }).GetComponentInChildren<Text>();

            // Row 6: Orientation & Gain
            Transform orientRow = AddRow(body.transform);
            flipXBtnLabel = AddButton(orientRow, "水平翻转", () => output?.ToggleFlipX()).GetComponentInChildren<Text>();
            flipYBtnLabel = AddButton(orientRow, "垂直翻转", () => output?.ToggleFlipY()).GetComponentInChildren<Text>();
            rotBtnLabel = AddButton(orientRow, "旋转 0°", () => output?.Rotate90Clockwise()).GetComponentInChildren<Text>();

            Transform gainRow = AddRow(body.transform);
            AddButton(gainRow, "亮度 -", () => AdjustGain(-0.1f));
            gainText = AddText(gainRow, "亮度 1.00", 13);
            gainText.alignment = TextAnchor.MiddleCenter;
            AddButton(gainRow, "亮度 +", () => AdjustGain(0.1f));

            // Row 7: Presets & Save/Load
            Transform presetRow = AddRow(body.transform);
            AddButton(presetRow, "居中 1:1", () => output?.ResetCenteredSquare(1920, 1080));
            AddButton(presetRow, "铺满全屏", () => output?.ResetFullScreen());
            AddButton(presetRow, "保存校准", () => output?.SaveCalibration());
            AddButton(presetRow, "重新加载", () => output?.LoadCalibration());

            body.SetActive(false);
        }

        private void Nudge(double dx, double dy)
        {
            if (output == null) return;
            output.CalibrationMode = true;
            output.TryNudgeSelectedCorner(dx, dy);
        }

        private void AdjustGain(float delta)
        {
            if (output == null) return;
            output.SetGain((float)output.Config.Gain + delta);
        }

        private void CycleTargetDisplay()
        {
            if (output == null) return;
            int maxDisplays = Mathf.Max(2, output.DetectedPlayerDisplayCount);
            int next = output.TargetDisplayIndex + 1;
            if (next >= maxDisplays) next = 1;
            output.TargetDisplayIndex = next;
        }

        private void CycleResolution()
        {
            if (output == null || output.ProjectedLight == null) return;
            int current = output.ProjectedLight.OutputResolution;
            int next = current < 1024 ? 1024 : current < 1536 ? 1536 : 512;
            output.SetProjectorResolution(next);
        }

        private void Refresh()
        {
            if (output == null || statusText == null) return;
            ProjectorWarpConfig c = output.Config;
            statusText.text = output.GetDisplayStatusSummary() + "\n" + output.LastStatusMessage;
            if (outputBtnLabel != null) outputBtnLabel.text = output.OutputEnabled ? "输出：开" : "输出：关";
            if (calibBtnLabel != null) calibBtnLabel.text = output.CalibrationMode ? "校准：开" : "校准：关";
            if (gridBtnLabel != null) gridBtnLabel.text = output.ShowTestGrid ? "网格：开" : "网格：关";
            if (gridOnlyBtnLabel != null) gridOnlyBtnLabel.text = output.GridOnly ? "仅网格：开" : "仅网格";
            if (displayBtnLabel != null) displayBtnLabel.text = $"目标：屏 {output.TargetDisplayIndex + 1}";
            int res = output.ProjectedLight != null ? output.ProjectedLight.OutputResolution : 512;
            if (resBtnLabel != null) resBtnLabel.text = $"纹理：{res}";
            if (cropBtnLabel != null) cropBtnLabel.text = output.CropToBoard ? "范围：10×10棋盘" : "范围：全幅";
            if (stepBtnLabel != null) stepBtnLabel.text = StepLabels[stepTier];
            if (flipXBtnLabel != null) flipXBtnLabel.text = c.FlipX ? "水平翻转：开" : "水平翻转";
            if (flipYBtnLabel != null) flipYBtnLabel.text = c.FlipY ? "垂直翻转：开" : "垂直翻转";
            if (rotBtnLabel != null) rotBtnLabel.text = $"旋转 {c.RotationQuarterTurns * 90}°";
            if (gainText != null) gainText.text = $"亮度 {c.Gain:F2}";

            WarpPoint p = c.GetCorner(output.SelectedCorner);
            if (cornerText != null)
                cornerText.text = $"当前角：{CornerNames[(int)output.SelectedCorner]}  ({p.X:F3}, {p.Y:F3}) · 方向键/投影屏拖拽";

            if (cornerButtons != null)
            {
                for (int i = 0; i < cornerButtons.Length; i++)
                {
                    var img = cornerButtons[i].GetComponent<Image>();
                    if (img != null)
                        img.color = (int)output.SelectedCorner == i
                            ? new Color(0.22f, 0.52f, 0.72f, 1f)
                            : new Color(0.20f, 0.24f, 0.30f, 1f);
                }
            }
        }

        private Transform AddRow(Transform parent)
        {
            var row = new GameObject("Row");
            row.transform.SetParent(parent, false);
            var h = row.AddComponent<HorizontalLayoutGroup>();
            h.spacing = 6;
            h.childControlWidth = true; h.childControlHeight = true;
            h.childForceExpandWidth = true; h.childForceExpandHeight = false;
            var el = row.AddComponent<LayoutElement>();
            el.minHeight = 28;
            return row.transform;
        }

        private Text AddText(Transform parent, string content, int size, FontStyle style = FontStyle.Normal)
        {
            var go = new GameObject("Text");
            go.transform.SetParent(parent, false);
            var text = go.AddComponent<Text>();
            text.font = font; text.fontSize = size; text.fontStyle = style;
            text.color = Color.white; text.text = content;
            text.alignment = TextAnchor.MiddleLeft;
            text.raycastTarget = false;
            var el = go.AddComponent<LayoutElement>();
            el.minHeight = size + 6;
            return text;
        }

        private Button AddButton(Transform parent, string label, Action onClick)
        {
            var go = new GameObject("Button_" + label);
            go.transform.SetParent(parent, false);
            var img = go.AddComponent<Image>();
            img.color = new Color(0.20f, 0.24f, 0.30f, 1f);
            var btn = go.AddComponent<Button>();
            btn.targetGraphic = img;
            btn.onClick.AddListener(() => onClick?.Invoke());
            var el = go.AddComponent<LayoutElement>();
            el.minHeight = 28;
            var textObj = new GameObject("Label");
            textObj.transform.SetParent(go.transform, false);
            var text = textObj.AddComponent<Text>();
            text.font = font; text.fontSize = 13; text.color = Color.white;
            text.text = label; text.alignment = TextAnchor.MiddleCenter;
            text.raycastTarget = false;
            var rect = text.rectTransform;
            rect.anchorMin = Vector2.zero; rect.anchorMax = Vector2.one;
            rect.offsetMin = new Vector2(4, 2); rect.offsetMax = new Vector2(-4, -2);
            return btn;
        }
    }
}
