using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Brick2Life.Application;
using Brick2Life.Editor;
using Brick2Life.Feedback;
using Brick2Life.Simulation;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

public static class RealProjectorOutputChecks
{
    [Serializable]
    private sealed class Result
    {
        public bool passed;
        public int assertions;
        public List<string> failures = new List<string>();
    }

    private static Result result;
    private static readonly Stack<IEnumerator> steps = new Stack<IEnumerator>();
    private static double started;
    private static int lastFrame = -1;
    private static readonly List<Object> owned = new List<Object>();
    private static SimulationProjectedLight light;
    private static SimulationRealProjectorOutput realOutput;
    private static string savedBackupPath;
    private static bool hadExistingCalibration;

    public static void Run()
    {
        result = new Result();
        EditorSceneManager.OpenScene("Assets/Scenes/Brick2LifeSimulation.unity");
        SimulationFeedbackSetup.Install();
        GameObject feedbackRoot = GameObject.Find("SimulationFeedback");
        Check(feedbackRoot != null, "Missing SimulationFeedback root.");
        Check(feedbackRoot.GetComponents<MonoBehaviour>().All(c => c != null), "Missing script on SimulationFeedback.");
        Check(feedbackRoot.GetComponent<SimulationRealProjectorOutput>() != null, "Installer must attach SimulationRealProjectorOutput.");
        Check(feedbackRoot.GetComponent<SimulationRealProjectorPanel>() != null, "Installer must attach SimulationRealProjectorPanel.");
        EditorSettings.enterPlayModeOptionsEnabled = true;
        EditorSettings.enterPlayModeOptions = EnterPlayModeOptions.DisableDomainReload;
        EditorApplication.playModeStateChanged += OnPlay;
        EditorApplication.isPlaying = true;
    }

    private static void OnPlay(PlayModeStateChange state)
    {
        if (state != PlayModeStateChange.EnteredPlayMode) return;
        EditorApplication.playModeStateChanged -= OnPlay;
        started = EditorApplication.timeSinceStartup;
        steps.Clear();
        steps.Push(Verify());
        EditorApplication.update += Tick;
    }

    private static void Tick()
    {
        try
        {
            if (EditorApplication.timeSinceStartup - started > 60) throw new TimeoutException("RealProjectorOutputChecks timed out.");
            if (lastFrame == Time.frameCount) return;
            lastFrame = Time.frameCount;
            while (steps.Count > 0)
            {
                IEnumerator step = steps.Peek();
                if (!step.MoveNext()) { (step as IDisposable)?.Dispose(); steps.Pop(); continue; }
                if (step.Current is IEnumerator nested) { steps.Push(nested); continue; }
                return;
            }
            Finish();
        }
        catch (Exception error) { result.failures.Add(error.ToString()); Finish(); }
    }

    private static void Finish()
    {
        EditorApplication.update -= Tick;
        if (light != null) light.CalibrationPattern = null;
        if (realOutput != null)
        {
            string calPath = realOutput.CalibrationFilePath;
            if (hadExistingCalibration && !string.IsNullOrEmpty(savedBackupPath) && File.Exists(savedBackupPath))
            {
                File.Copy(savedBackupPath, calPath, true);
                File.Delete(savedBackupPath);
            }
            else if (!hadExistingCalibration && File.Exists(calPath))
            {
                File.Delete(calPath);
            }
        }
        SimulationRealProjectorWindow.CloseWindow();
        SimulationDualWindowSession.Close();
        SimulationEditAccess.ConfigureFocus(null);
        foreach (Object item in owned) if (item != null) Object.DestroyImmediate(item);
        owned.Clear();
        result.passed = result.failures.Count == 0;
        File.WriteAllText(Path.Combine(UnityEngine.Application.dataPath, "..", "verification.json"), JsonUtility.ToJson(result, true));
        EditorApplication.Exit(result.passed ? 0 : 1);
    }

    private static void Check(bool condition, string message)
    {
        result.assertions++;
        if (!condition) result.failures.Add(message);
    }

    private static Texture2D CreateQuadrantPattern()
    {
        var tex = new Texture2D(64, 64, TextureFormat.RGBA32, false)
        {
            filterMode = FilterMode.Point,
            wrapMode = TextureWrapMode.Clamp
        };
        var pixels = new Color[64 * 64];
        for (int y = 0; y < 64; y++)
            for (int x = 0; x < 64; x++)
            {
                bool right = x >= 32;
                bool top = y >= 32;
                Color c = !right && !top ? Color.red
                    : right && !top ? Color.green
                    : right && top ? Color.blue
                    : Color.yellow;
                pixels[y * 64 + x] = c;
            }
        tex.SetPixels(pixels);
        tex.Apply();
        owned.Add(tex);
        return tex;
    }

    private static Texture2D RenderAndRead(RenderTexture rt)
    {
        realOutput.BlitWarpedOutput(rt, rt.width, rt.height);
        var tex = new Texture2D(rt.width, rt.height, TextureFormat.RGBA32, false);
        RenderTexture prev = RenderTexture.active;
        try
        {
            RenderTexture.active = rt;
            tex.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0);
            tex.Apply();
        }
        finally { RenderTexture.active = prev; }
        owned.Add(tex);
        return tex;
    }

    private static Color SampleNorm(Texture2D tex, float u, float v)
    {
        int x = Mathf.Clamp(Mathf.RoundToInt(u * (tex.width - 1)), 0, tex.width - 1);
        int y = Mathf.Clamp(Mathf.RoundToInt(v * (tex.height - 1)), 0, tex.height - 1);
        return tex.GetPixel(x, y);
    }

    private static bool IsBlack(Color c) => c.r < 0.02f && c.g < 0.02f && c.b < 0.02f;

    private static IEnumerator Verify()
    {
        yield return null;
        light = Object.FindFirstObjectByType<SimulationProjectedLight>();
        realOutput = Object.FindFirstObjectByType<SimulationRealProjectorOutput>();
        Check(light != null, "Missing SimulationProjectedLight in Play Mode.");
        Check(realOutput != null, "Missing SimulationRealProjectorOutput in Play Mode.");
        if (light == null || realOutput == null) yield break;

        string calPath = realOutput.CalibrationFilePath;
        hadExistingCalibration = File.Exists(calPath);
        if (hadExistingCalibration)
        {
            savedBackupPath = calPath + ".bak";
            File.Copy(calPath, savedBackupPath, true);
        }

        // Wait a frame for initial layout/feedback to settle.
        yield return null;

        Texture2D pattern = CreateQuadrantPattern();
        light.CalibrationPattern = pattern;

        var rt = new RenderTexture(256, 256, 0, RenderTextureFormat.ARGB32);
        rt.Create();
        owned.Add(rt);

        // 1. Trapezoid homography warp: black outside, exact quadrants inside.
        var trapezoid = new ProjectorWarpConfig(
            new WarpPoint(0.15, 0.15),
            new WarpPoint(0.85, 0.20),
            new WarpPoint(0.80, 0.85),
            new WarpPoint(0.25, 0.80));
        Check(realOutput.SetConfig(trapezoid), "Trapezoid config must be accepted.");
        realOutput.OutputEnabled = true;
        realOutput.ShowTestGrid = false;
        realOutput.GridOnly = false;
        realOutput.CalibrationMode = false;

        Texture2D warped = RenderAndRead(rt);
        Check(IsBlack(SampleNorm(warped, 0.03f, 0.03f)), "Bottom-left outside quad must be pure black.");
        Check(IsBlack(SampleNorm(warped, 0.97f, 0.03f)), "Bottom-right outside quad must be pure black.");
        Check(IsBlack(SampleNorm(warped, 0.97f, 0.97f)), "Top-right outside quad must be pure black.");
        Check(IsBlack(SampleNorm(warped, 0.03f, 0.97f)), "Top-left outside quad must be pure black.");

        Color blInside = SampleNorm(warped, 0.30f, 0.30f);
        Color brInside = SampleNorm(warped, 0.70f, 0.30f);
        Color trInside = SampleNorm(warped, 0.68f, 0.70f);
        Color tlInside = SampleNorm(warped, 0.35f, 0.70f);
        Check(blInside.r > 0.8f && blInside.g < 0.1f && blInside.b < 0.1f, $"Expected red at BL inside, got {blInside}.");
        Check(brInside.g > 0.8f && brInside.r < 0.1f && brInside.b < 0.1f, $"Expected green at BR inside, got {brInside}.");
        Check(trInside.b > 0.8f && trInside.r < 0.1f && trInside.g < 0.1f, $"Expected blue at TR inside, got {trInside}.");
        Check(tlInside.r > 0.8f && tlInside.g > 0.8f && tlInside.b < 0.1f, $"Expected yellow at TL inside, got {tlInside}.");

        // 2. FlipX swaps BL (red) and BR (green).
        realOutput.ToggleFlipX();
        Texture2D flipped = RenderAndRead(rt);
        Color flippedBl = SampleNorm(flipped, 0.30f, 0.30f);
        Check(flippedBl.g > 0.8f && flippedBl.r < 0.1f, $"Expected green at BL after FlipX, got {flippedBl}.");
        realOutput.ToggleFlipX();

        // 3. GridOnly draws bright alignment lines inside while keeping outside pure black.
        realOutput.GridOnly = true;
        realOutput.ShowTestGrid = true;
        Texture2D gridImg = RenderAndRead(rt);
        Check(IsBlack(SampleNorm(gridImg, 0.03f, 0.03f)), "Outside quad must remain black in GridOnly mode.");
        int brightGridPixels = 0;
        Color[] gridPixels = gridImg.GetPixels();
        for (int i = 0; i < gridPixels.Length; i++)
            if (gridPixels[i].r + gridPixels[i].g + gridPixels[i].b > 0.6f) brightGridPixels++;
        Check(brightGridPixels > 500, $"Expected visible alignment grid pixels, got {brightGridPixels}.");

        // 4. ProjectionCaptureGate.Suppress blanks real projector output completely to pure black.
        realOutput.GridOnly = false;
        using (ProjectionCaptureGate.Suppress())
        {
            Texture2D suppressedImg = RenderAndRead(rt);
            int nonBlack = 0;
            foreach (Color px in suppressedImg.GetPixels())
                if (!IsBlack(px)) nonBlack++;
            Check(nonBlack == 0, $"Expected 0 non-black pixels when suppressed, got {nonBlack}.");
        }

        // After releasing suppression, output returns.
        realOutput.ShowTestGrid = false;
        Texture2D restoredImg = RenderAndRead(rt);
        Color restoredBl = SampleNorm(restoredImg, 0.30f, 0.30f);
        Check(restoredBl.r > 0.8f, $"Expected projection restored after unsuppress, got {restoredBl}.");

        // 5. Board UV rect cropping in default projector pose (~10/12 of output texture).
        light.CalibrationPattern = null;
        Check(light.TryGetBoardUvRect(out Rect boardUv), "TryGetBoardUvRect must succeed for default pose.");
        Check(Mathf.Abs(boardUv.width - 10f / 12f) < 0.02f && Mathf.Abs(boardUv.height - 10f / 12f) < 0.02f,
            $"Expected ~10/12 board UV span, got {boardUv}.");

        // 6. Calibration save/load persistence roundtrip.
        realOutput.ToggleFlipY();
        realOutput.Rotate90Clockwise();
        realOutput.SetGain(1.35f);
        Check(realOutput.SaveCalibration(), "SaveCalibration must succeed.");
        realOutput.ResetFullScreen();
        Check(realOutput.LoadCalibration(), "LoadCalibration must succeed.");
        Check(Math.Abs(realOutput.Config.BottomLeft.X - 0.15) < 1e-4, "Loaded BL.X mismatch.");
        Check(Math.Abs(realOutput.Config.TopRight.Y - 0.85) < 1e-4, "Loaded TR.Y mismatch.");
        Check(realOutput.Config.FlipY, "Loaded FlipY mismatch.");
        Check(realOutput.Config.RotationQuarterTurns == 1, "Loaded rotation mismatch.");
        Check(Math.Abs(realOutput.Config.Gain - 1.35) < 1e-3, "Loaded gain mismatch.");
    }
}
