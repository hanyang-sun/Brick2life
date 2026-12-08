#if UNITY_EDITOR_WIN || UNITY_STANDALONE_WIN
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using UnityEngine;

namespace Brick2Life.Feedback
{
    // The Unity thread owns both the desktop window and the camera. Window messages only queue actions.
    internal sealed class WindowsCameraWindow : IDisposable
    {
        internal enum Command { ToggleCamera = 1, SelectCorners, SelectSwatches, Save, Parameters, Apply, SystemCamera, SelectBackground, DriverSettings, PreviewClick, CalibratePhotometric }

        private const uint WindowStyle = 0x00CF0000 | 0x02000000; // WS_OVERLAPPEDWINDOW | WS_CLIPCHILDREN
        private const uint ChildVisible = 0x50000000;
        private const uint TabStop = 0x00010000;
        private const int UseDefault = unchecked((int)0x80000000);
        private const int GwlpWndProc = -4;
        private static readonly WindowProc Procedure = Dispatch;
        private static readonly List<WindowsCameraWindow> ActiveInstances = new List<WindowsCameraWindow>();
        private static readonly IntPtr DefWindowProcPtr = ResolveDefWindowProc();
        private static WindowsCameraWindow instance;

        static WindowsCameraWindow()
        {
            AppDomain.CurrentDomain.DomainUnload += (_, __) => DisposeAll();
        }

        private static void DisposeAll()
        {
            for (int i = ActiveInstances.Count - 1; i >= 0; i--)
            {
                try { ActiveInstances[i]?.Dispose(); }
                catch { }
            }
            ActiveInstances.Clear();
        }

        private static IntPtr ResolveDefWindowProc()
        {
            IntPtr user32 = GetModuleHandle("user32.dll");
            return user32 != IntPtr.Zero ? GetProcAddress(user32, "DefWindowProcW") : IntPtr.Zero;
        }

        private readonly Queue<(Command command, Vector2 point)> events = new Queue<(Command, Vector2)>();
        private readonly string className = "Brick2Life.CameraWindow." + Guid.NewGuid().ToString("N");
        private readonly IntPtr module = GetModuleHandle(null);
        private IntPtr handle, device, toggle, corners, swatches, background, photometric, save, status;
        private IntPtr parameters, resolution, inputRate, previewRate, apply, systemCamera, driverSettings;
        private readonly IntPtr[] optionLabels = new IntPtr[3];
        private IntPtr bufferDc, bufferBitmap, bufferPreviousBitmap;
        private int bufferWidth, bufferHeight;
        private bool parametersVisible;
        private bool registered;
        private int[] bitmap;
        private int imageWidth, imageHeight;
        private long bitmapVersion, paintedVersion;
        private readonly Vector2[] markers = new Vector2[4];
        private int markerCount;
        private string lastStatus;
        private bool wasCameraEnabled, canChangeCamera = true, canPick, canSave;

        public bool CloseRequested { get; private set; }
        public bool WantsPreview => handle != IntPtr.Zero && !CloseRequested && !IsIconic(handle);
        public bool ParametersVisible => parametersVisible;
        public IntPtr Handle => handle;
        public long PresentedFrames { get; private set; }
        public string DeviceName
        {
            get
            {
                var name = new StringBuilder(256);
                GetWindowText(device, name, name.Capacity);
                return name.ToString();
            }
        }

        public WindowsCameraWindow(string cameraName)
        {
            if (instance != null) throw new InvalidOperationException("USB 相机窗口已打开。");
            instance = this;
            ActiveInstances.Add(this);
            try
            {
                var windowClass = new WindowClass
                {
                    procedure = Marshal.GetFunctionPointerForDelegate(Procedure),
                    module = module,
                    cursor = LoadCursor(IntPtr.Zero, new IntPtr(32512)),
                    background = new IntPtr(16), // COLOR_BTNFACE + 1
                    name = className
                };
                if (RegisterClass(ref windowClass) == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
                registered = true;
                handle = CreateWindowEx(0, className, "Brick2Life - USB 相机", WindowStyle, UseDefault, UseDefault,
                    830, 610, IntPtr.Zero, IntPtr.Zero, module, IntPtr.Zero);
                if (handle == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
                device = CreateControl("EDIT", cameraName, 0, TabStop | 0x00800080); // WS_BORDER | ES_AUTOHSCROLL
                toggle = CreateControl("BUTTON", "启用 USB 相机", (int)Command.ToggleCamera, TabStop);
                corners = CreateControl("BUTTON", "选棋盘四角", (int)Command.SelectCorners, TabStop);
                swatches = CreateControl("BUTTON", "取红、绿色样", (int)Command.SelectSwatches, TabStop);
                background = CreateControl("BUTTON", "取棋盘底色", (int)Command.SelectBackground, TabStop);
                photometric = CreateControl("BUTTON", "投影光度校准", (int)Command.CalibratePhotometric, TabStop);
                save = CreateControl("BUTTON", "保存相机标定", (int)Command.Save, TabStop);
                status = CreateControl("STATIC", "", 0);
                parameters = CreateControl("BUTTON", "相机参数", (int)Command.Parameters, TabStop);
                optionLabels[0] = CreateControl("STATIC", "采集分辨率", 0);
                optionLabels[1] = CreateControl("STATIC", "请求采集帧率", 0);
                optionLabels[2] = CreateControl("STATIC", "预览刷新上限", 0);
                resolution = CreateChoice(new[] { "640 × 480", "1280 × 720", "1920 × 1080" });
                inputRate = CreateChoice(new[] { "15 fps", "30 fps", "60 fps" });
                previewRate = CreateChoice(new[] { "15 fps", "30 fps", "60 fps" });
                apply = CreateControl("BUTTON", "应用参数", (int)Command.Apply, TabStop);
                systemCamera = CreateControl("BUTTON", "Windows 相机设置", (int)Command.SystemCamera, TabStop);
                driverSettings = CreateControl("BUTTON", "设备驱动参数…", (int)Command.DriverSettings, TabStop);
                EnableWindow(corners, false);
                EnableWindow(swatches, false);
                EnableWindow(background, false);
                EnableWindow(photometric, false);
                EnableWindow(save, false);
                SetParametersVisible(false);
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public void Show()
        {
            ShowWindow(handle, IsIconic(handle) ? 9 : 5); // SW_RESTORE / SW_SHOW
            SetForegroundWindow(handle);
        }

        public bool TryReadEvent(out Command command, out Vector2 point)
        {
            command = default; point = default;
            if (events.Count == 0) return false;
            (command, point) = events.Dequeue();
            return true;
        }

        public void SetParametersVisible(bool visible)
        {
            parametersVisible = visible;
            SetWindowText(parameters, visible ? "返回标定" : "相机参数");
            ShowWindow(corners, visible ? 0 : 5);
            ShowWindow(swatches, visible ? 0 : 5);
            ShowWindow(background, visible ? 0 : 5);
            ShowWindow(photometric, visible ? 0 : 5);
            ShowWindow(save, visible ? 0 : 5);
            foreach (IntPtr label in optionLabels) ShowWindow(label, visible ? 5 : 0);
            ShowWindow(resolution, visible ? 5 : 0);
            ShowWindow(inputRate, visible ? 5 : 0);
            ShowWindow(previewRate, visible ? 5 : 0);
            ShowWindow(apply, visible ? 5 : 0);
            ShowWindow(systemCamera, visible ? 5 : 0);
            ShowWindow(driverSettings, visible ? 5 : 0);
            Layout();
            GetClientRect(handle, out NativeRect client);
            InvalidateRect(handle, ref client, true);
        }

        public void SelectOptions(int size, int capture, int preview)
        {
            SendMessage(resolution, 0x014E, new IntPtr(size), IntPtr.Zero); // CB_SETCURSEL
            SendMessage(inputRate, 0x014E, new IntPtr(capture), IntPtr.Zero);
            SendMessage(previewRate, 0x014E, new IntPtr(preview), IntPtr.Zero);
        }

        public (int size, int capture, int preview) GetOptions() =>
            (Selected(resolution), Selected(inputRate), Selected(previewRate));

        private static int Selected(IntPtr control) => SendMessage(control, 0x0147, IntPtr.Zero, IntPtr.Zero).ToInt32(); // CB_GETCURSEL

        public void SetControls(bool cameraEnabled, bool allowSwitch, bool allowPick, bool allowSave, string text)
        {
            if (cameraEnabled != wasCameraEnabled)
            {
                wasCameraEnabled = cameraEnabled;
                SetWindowText(toggle, cameraEnabled ? "切回仿真" : "启用 USB 相机");
            }
            if (allowSwitch != canChangeCamera)
            {
                canChangeCamera = allowSwitch;
                EnableWindow(toggle, allowSwitch);
                EnableWindow(resolution, allowSwitch);
                EnableWindow(inputRate, allowSwitch);
                EnableWindow(previewRate, allowSwitch);
                EnableWindow(apply, allowSwitch);
                EnableWindow(systemCamera, allowSwitch);
                EnableWindow(driverSettings, allowSwitch);
            }
            EnableWindow(device, allowSwitch && !cameraEnabled);
            if (allowPick != canPick)
            {
                canPick = allowPick;
                EnableWindow(corners, allowPick);
                EnableWindow(swatches, allowPick);
                EnableWindow(background, allowPick);
                EnableWindow(photometric, allowPick);
            }
            if (allowSave != canSave)
            {
                canSave = allowSave;
                EnableWindow(save, allowSave);
            }
            if (text != lastStatus)
            {
                lastStatus = text;
                SetWindowText(status, text);
            }
        }

        public void SetFrame(Color32[] pixels, int width, int height)
        {
            if (pixels == null)
            {
                if (bitmap == null) return;
                bitmap = null;
            }
            else
            {
                if (bitmap == null || bitmap.Length != pixels.Length) bitmap = new int[pixels.Length];
                for (int i = 0; i < pixels.Length; i++)
                    bitmap[i] = pixels[i].b | (pixels[i].g << 8) | (pixels[i].r << 16);
                bitmapVersion++;
            }
            imageWidth = width; imageHeight = height;
            RepaintPreview();
        }

        public void SetMarkers(Vector2[] values, int count)
        {
            Array.Copy(values, markers, count);
            markerCount = count;
            RepaintPreview();
        }

        private IntPtr CreateControl(string kind, string text, int id, uint style = 0)
        {
            IntPtr control = CreateWindowEx(0, kind, text, ChildVisible | style, 0, 0, 1, 1, handle, new IntPtr(id), module, IntPtr.Zero);
            if (control == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
            SendMessage(control, 0x30, GetStockObject(17), new IntPtr(1)); // WM_SETFONT, DEFAULT_GUI_FONT
            return control;
        }

        private IntPtr CreateChoice(string[] labels)
        {
            IntPtr control = CreateControl("COMBOBOX", "", 0, TabStop | 0x00200003); // WS_VSCROLL | CBS_DROPDOWNLIST
            foreach (string label in labels) SendMessageText(control, 0x0143, IntPtr.Zero, label); // CB_ADDSTRING
            return control;
        }

        private void Layout()
        {
            if (status == IntPtr.Zero || !GetClientRect(handle, out NativeRect client)) return;
            int width = client.Width - 24;
            MoveWindow(device, 12, 12, Math.Max(1, width - 245), 27, true);
            MoveWindow(toggle, width - 225, 12, 133, 27, true);
            MoveWindow(parameters, width - 84, 12, 96, 27, true);
            int buttonWidth = Math.Min(140, width / 5);
            MoveWindow(corners, 12, 46, buttonWidth - 6, 28, true);
            MoveWindow(swatches, 12 + buttonWidth, 46, buttonWidth - 6, 28, true);
            MoveWindow(background, 12 + buttonWidth * 2, 46, buttonWidth - 6, 28, true);
            MoveWindow(photometric, 12 + buttonWidth * 3, 46, buttonWidth - 6, 28, true);
            MoveWindow(save, 12 + buttonWidth * 4, 46, buttonWidth - 6, 28, true);
            if (parametersVisible)
            {
                int column = width / 3;
                for (int i = 0; i < 3; i++) MoveWindow(optionLabels[i], 12 + i * column, 46, column - 8, 20, true);
                MoveWindow(resolution, 12, 68, column - 8, 130, true);
                MoveWindow(inputRate, 12 + column, 68, column - 8, 130, true);
                MoveWindow(previewRate, 12 + column * 2, 68, column - 8, 130, true);
                MoveWindow(apply, 12, 105, 106, 27, true);
                MoveWindow(driverSettings, 126, 105, 136, 27, true);
                MoveWindow(systemCamera, 270, 105, 144, 27, true);
            }
            MoveWindow(status, 12, parametersVisible ? 138 : 80, Math.Max(1, width), 43, true);
            RepaintPreview();
        }

        private NativeRect PreviewArea()
        {
            GetClientRect(handle, out NativeRect rect);
            int top = parametersVisible ? 186 : 126;
            return new NativeRect(12, top, Math.Max(12, rect.right - 12), Math.Max(top, rect.bottom - 12));
        }

        private NativeRect ImageRect(NativeRect area)
        {
            if (imageWidth < 1 || imageHeight < 1) return area;
            double scale = Math.Min((double)area.Width / imageWidth, (double)area.Height / imageHeight);
            int width = (int)(imageWidth * scale), height = (int)(imageHeight * scale);
            int x = area.left + (area.Width - width) / 2, y = area.top + (area.Height - height) / 2;
            return new NativeRect(x, y, x + width, y + height);
        }

        private void RepaintPreview()
        {
            var area = PreviewArea();
            InvalidateRect(handle, ref area, false);
        }

        private void EnsureBackBuffer(IntPtr dc, int width, int height)
        {
            if (bufferDc == IntPtr.Zero) bufferDc = CreateCompatibleDC(dc);
            if (bufferDc == IntPtr.Zero) return;
            if (bufferBitmap != IntPtr.Zero && bufferWidth == width && bufferHeight == height) return;
            if (bufferBitmap != IntPtr.Zero)
            {
                if (bufferPreviousBitmap != IntPtr.Zero) SelectObject(bufferDc, bufferPreviousBitmap);
                DeleteObject(bufferBitmap);
                bufferBitmap = IntPtr.Zero;
            }
            bufferBitmap = CreateCompatibleBitmap(dc, width, height);
            if (bufferBitmap == IntPtr.Zero)
            {
                bufferWidth = bufferHeight = 0;
                return;
            }
            IntPtr previous = SelectObject(bufferDc, bufferBitmap);
            if (bufferPreviousBitmap == IntPtr.Zero) bufferPreviousBitmap = previous;
            bufferWidth = width;
            bufferHeight = height;
        }

        private void ReleaseBackBuffer()
        {
            if (bufferDc != IntPtr.Zero)
            {
                if (bufferPreviousBitmap != IntPtr.Zero) SelectObject(bufferDc, bufferPreviousBitmap);
                DeleteDC(bufferDc);
                bufferDc = IntPtr.Zero;
            }
            if (bufferBitmap != IntPtr.Zero)
            {
                DeleteObject(bufferBitmap);
                bufferBitmap = IntPtr.Zero;
            }
            bufferPreviousBitmap = IntPtr.Zero;
            bufferWidth = bufferHeight = 0;
        }

        private void Paint()
        {
            IntPtr dc = BeginPaint(handle, out PaintStruct paint);
            if (dc == IntPtr.Zero) return;
            try
            {
                NativeRect area = PreviewArea();
                if (area.Width <= 0 || area.Height <= 0) return;
                EnsureBackBuffer(dc, area.Width, area.Height);
                bool buffered = bufferDc != IntPtr.Zero && bufferBitmap != IntPtr.Zero;
                IntPtr targetDc = buffered ? bufferDc : dc;
                int offsetX = buffered ? -area.left : 0;
                int offsetY = buffered ? -area.top : 0;
                var targetArea = new NativeRect(area.left + offsetX, area.top + offsetY, area.right + offsetX, area.bottom + offsetY);
                FillRect(targetDc, ref targetArea, GetStockObject(4)); // BLACK_BRUSH
                NativeRect bounds = ImageRect(area);
                var targetBounds = new NativeRect(bounds.left + offsetX, bounds.top + offsetY, bounds.right + offsetX, bounds.bottom + offsetY);
                SelectObject(targetDc, GetStockObject(17));
                SetBkMode(targetDc, 1);
                if (bitmap == null)
                {
                    SetTextColor(targetDc, 0x00DDDDDD);
                    DrawText(targetDc, "等待 USB 相机画面", -1, ref targetBounds, 0x25); // Center, middle, one line
                }
                else
                {
                    var info = new BitmapHeader { size = 40, width = imageWidth, height = imageHeight, planes = 1, bitCount = 32 };
                    if (targetBounds.Width < imageWidth && targetBounds.Height < imageHeight)
                    {
                        SetStretchBltMode(targetDc, 4); // HALFTONE
                        SetBrushOrgEx(targetDc, 0, 0, IntPtr.Zero);
                    }
                    int drawn = StretchDIBits(targetDc, targetBounds.left, targetBounds.top, targetBounds.Width, targetBounds.Height,
                        0, 0, imageWidth, imageHeight, bitmap, ref info, 0, 0x00CC0020);
                    if (drawn > 0 && bitmapVersion != paintedVersion)
                    {
                        paintedVersion = bitmapVersion;
                        PresentedFrames++;
                    }
                    SelectObject(targetDc, GetStockObject(0)); // WHITE_BRUSH
                    SetTextColor(targetDc, 0);
                    for (int i = 0; !parametersVisible && i < markerCount; i++)
                    {
                        int x = targetBounds.left + (int)(markers[i].x * targetBounds.Width);
                        int y = targetBounds.top + (int)(markers[i].y * targetBounds.Height);
                        var badge = new NativeRect(x - 9, y - 9, x + 9, y + 9);
                        Ellipse(targetDc, badge.left, badge.top, badge.right, badge.bottom);
                        DrawText(targetDc, (i + 1).ToString(), -1, ref badge, 0x25);
                    }
                }
                if (buffered)
                    BitBlt(dc, area.left, area.top, area.Width, area.Height, bufferDc, 0, 0, 0x00CC0020);
            }
            finally { EndPaint(handle, ref paint); }
        }

        [AOT.MonoPInvokeCallback(typeof(WindowProc))]
        private static IntPtr Dispatch(IntPtr hwnd, uint message, IntPtr wp, IntPtr lp)
        {
            WindowsCameraWindow window = instance;
            if (window == null) return DefWindowProc(hwnd, message, wp, lp);
            switch (message)
            {
                case 0x0024: // WM_GETMINMAXINFO
                    Marshal.WriteInt32(lp, 24, 450);
                    Marshal.WriteInt32(lp, 28, 310);
                    return IntPtr.Zero;
                case 0x0005: // WM_SIZE
                    window.Layout();
                    break;
                case 0x0010: // WM_CLOSE
                    window.CloseRequested = true;
                    ShowWindow(hwnd, 0);
                    return IntPtr.Zero;
                case 0x000F when window.handle != IntPtr.Zero: // WM_PAINT
                    window.Paint();
                    return IntPtr.Zero;
                case 0x0014 when window.handle != IntPtr.Zero: // WM_ERASEBKGND
                    NativeRect preview = window.PreviewArea();
                    if (preview.Width > 0 && preview.Height > 0)
                        ExcludeClipRect(wp, preview.left, preview.top, preview.right, preview.bottom);
                    break;
                case 0x0111: // WM_COMMAND
                    int id = (int)(wp.ToInt64() & 0xFFFF);
                    if ((id >= (int)Command.ToggleCamera && id <= (int)Command.DriverSettings) ||
                        id == (int)Command.CalibratePhotometric)
                        window.events.Enqueue(((Command)id, default));
                    break;
                case 0x0201 when window.canPick && !window.parametersVisible && window.bitmap != null: // WM_LBUTTONDOWN
                    int x = unchecked((short)lp.ToInt64()), y = unchecked((short)(lp.ToInt64() >> 16));
                    NativeRect bounds = window.ImageRect(window.PreviewArea());
                    if (x >= bounds.left && x < bounds.right && y >= bounds.top && y < bounds.bottom)
                        window.events.Enqueue((Command.PreviewClick, new Vector2((x - bounds.left) / (float)bounds.Width,
                            (y - bounds.top) / (float)bounds.Height)));
                    break;
            }
            return DefWindowProc(hwnd, message, wp, lp);
        }

        public void Dispose()
        {
            ActiveInstances.Remove(this);
            ReleaseBackBuffer();
            if (handle != IntPtr.Zero)
            {
                if (DefWindowProcPtr != IntPtr.Zero) SetWindowLongPtr(handle, GwlpWndProc, DefWindowProcPtr);
                DestroyWindow(handle);
            }
            handle = IntPtr.Zero;
            if (registered) UnregisterClass(className, module);
            registered = false;
            if (ReferenceEquals(instance, this)) instance = null;
        }

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate IntPtr WindowProc(IntPtr hwnd, uint message, IntPtr wp, IntPtr lp);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WindowClass
        {
            public uint style;
            public IntPtr procedure;
            public int classExtra, windowExtra;
            public IntPtr module, icon, cursor, background;
            public string menu, name;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeRect
        {
            public int left, top, right, bottom;
            public int Width => right - left;
            public int Height => bottom - top;
            public NativeRect(int left, int top, int right, int bottom)
            { this.left = left; this.top = top; this.right = right; this.bottom = bottom; }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PaintStruct
        {
            public IntPtr dc;
            public int erase;
            public NativeRect paint;
            public int restore, update, reserve0, reserve1, reserve2, reserve3, reserve4, reserve5, reserve6, reserve7;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BitmapHeader
        {
            public uint size;
            public int width, height;
            public ushort planes, bitCount;
            public uint compression, imageSize;
            public int xPels, yPels;
            public uint colorsUsed, colorsImportant;
        }

        [DllImport("kernel32", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string name);
        [DllImport("kernel32", CharSet = CharSet.Ansi)] private static extern IntPtr GetProcAddress(IntPtr module, string name);
        [DllImport("user32", EntryPoint = "SetWindowLongPtrW", SetLastError = true)] private static extern IntPtr SetWindowLongPtr64(IntPtr hwnd, int index, IntPtr value);
        [DllImport("user32", EntryPoint = "SetWindowLongW", SetLastError = true)] private static extern IntPtr SetWindowLong32(IntPtr hwnd, int index, IntPtr value);
        private static IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value) =>
            IntPtr.Size == 8 ? SetWindowLongPtr64(hwnd, index, value) : SetWindowLong32(hwnd, index, value);
        [DllImport("user32", CharSet = CharSet.Unicode, SetLastError = true)] private static extern ushort RegisterClass(ref WindowClass windowClass);
        [DllImport("user32", CharSet = CharSet.Unicode)] private static extern bool UnregisterClass(string name, IntPtr module);
        [DllImport("user32", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr CreateWindowEx(uint extended, string kind, string title, uint style, int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr module, IntPtr parameter);
        [DllImport("user32", CharSet = CharSet.Unicode)] private static extern IntPtr DefWindowProc(IntPtr hwnd, uint message, IntPtr wp, IntPtr lp);
        [DllImport("user32", CharSet = CharSet.Unicode)] private static extern IntPtr LoadCursor(IntPtr module, IntPtr resource);
        [DllImport("user32", CharSet = CharSet.Unicode)] private static extern bool SetWindowText(IntPtr hwnd, string text);
        [DllImport("user32", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int count);
        [DllImport("user32", CharSet = CharSet.Unicode)] private static extern IntPtr SendMessage(IntPtr hwnd, uint message, IntPtr wp, IntPtr lp);
        [DllImport("user32", EntryPoint = "SendMessageW", CharSet = CharSet.Unicode, ExactSpelling = true)] private static extern IntPtr SendMessageText(IntPtr hwnd, uint message, IntPtr wp, string text);
        [DllImport("user32")] private static extern bool DestroyWindow(IntPtr hwnd);
        [DllImport("user32")] private static extern bool ShowWindow(IntPtr hwnd, int command);
        [DllImport("user32")] private static extern bool SetForegroundWindow(IntPtr hwnd);
        [DllImport("user32")] private static extern bool IsIconic(IntPtr hwnd);
        [DllImport("user32")] private static extern bool EnableWindow(IntPtr hwnd, bool enabled);
        [DllImport("user32")] private static extern bool MoveWindow(IntPtr hwnd, int x, int y, int width, int height, bool repaint);
        [DllImport("user32")] private static extern bool GetClientRect(IntPtr hwnd, out NativeRect rect);
        [DllImport("user32")] private static extern bool InvalidateRect(IntPtr hwnd, ref NativeRect rect, bool erase);
        [DllImport("user32")] private static extern IntPtr BeginPaint(IntPtr hwnd, out PaintStruct paint);
        [DllImport("user32")] private static extern bool EndPaint(IntPtr hwnd, ref PaintStruct paint);
        [DllImport("user32")] private static extern int FillRect(IntPtr dc, ref NativeRect rect, IntPtr brush);
        [DllImport("user32", CharSet = CharSet.Unicode)] private static extern int DrawText(IntPtr dc, string text, int count, ref NativeRect rect, uint format);
        [DllImport("gdi32")] private static extern IntPtr GetStockObject(int id);
        [DllImport("gdi32")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32")] private static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32")] private static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int width, int height);
        [DllImport("gdi32")] private static extern bool DeleteObject(IntPtr item);
        [DllImport("gdi32")] private static extern bool BitBlt(IntPtr dc, int x, int y, int width, int height, IntPtr source, int sourceX, int sourceY, uint operation);
        [DllImport("gdi32")] private static extern int ExcludeClipRect(IntPtr dc, int left, int top, int right, int bottom);
        [DllImport("gdi32")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr item);
        [DllImport("gdi32")] private static extern int SetBkMode(IntPtr dc, int mode);
        [DllImport("gdi32")] private static extern int SetStretchBltMode(IntPtr dc, int mode);
        [DllImport("gdi32")] private static extern bool SetBrushOrgEx(IntPtr dc, int x, int y, IntPtr previous);
        [DllImport("gdi32")] private static extern uint SetTextColor(IntPtr dc, uint color);
        [DllImport("gdi32")] private static extern bool Ellipse(IntPtr dc, int left, int top, int right, int bottom);
        [DllImport("gdi32")] private static extern int StretchDIBits(IntPtr dc, int dx, int dy, int dw, int dh,
            int sx, int sy, int sw, int sh, [In] int[] bits, ref BitmapHeader info, uint usage, uint operation);
    }
}
#endif
