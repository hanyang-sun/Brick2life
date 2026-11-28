#if UNITY_EDITOR_WIN || UNITY_STANDALONE_WIN
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace Brick2Life.Feedback
{
    // DirectShow only hosts the device's settings. Unity still owns all RGB capture.
    internal sealed class WindowsCameraDriver : IDisposable
    {
        private static readonly Guid DeviceEnumerator = new Guid("62BE5D10-60EB-11D0-BD3B-00A0C911CE86");
        private static readonly Guid CreateDeviceEnum = new Guid("29840822-5B84-11D0-BD3B-00A0C911CE86");
        private static readonly Guid VideoInputs = new Guid("860BB310-5D01-11D0-BD3B-00A0C911CE86");
        private static readonly Guid BaseFilter = new Guid("56A86895-0AD4-11CE-B03A-0020AF0BA770");
        private static readonly Guid PropertyBag = new Guid("55272A00-42CB-11CE-8135-00AA004BB851");
        private static readonly Guid PropertyPages = new Guid("B196B28B-BAB4-101A-B69C-00AA00341D07");
        private static readonly Guid CameraControl = new Guid("C6E13370-30AC-11D0-A18C-00A0C9118956");
        private static readonly Guid VideoProcAmp = new Guid("C6E13360-30AC-11D0-A18C-00A0C9118956");
        private static readonly string[] CameraControls = { "Pan", "Tilt", "Roll", "Zoom", "Exposure", "Iris", "Focus" };
        private static readonly string[] VideoControls =
        {
            "Brightness", "Contrast", "Hue", "Saturation", "Sharpness", "Gamma",
            "ColorEnable", "WhiteBalance", "BacklightCompensation", "Gain"
        };

        private volatile bool complete, canceled;
        private volatile uint threadId;
        private readonly IntPtr ownerWindow;
        private static readonly EnumWindowCallback CloseCallback = CloseWindow;
        public bool IsComplete => complete;
        public int PageCount { get; private set; }
        public string[] Controls { get; private set; } = Array.Empty<string>();
        public string Error { get; private set; }
        public string Diagnostics { get; private set; }
        public bool Changed { get; private set; }
        public bool GeometryChanged { get; private set; }

        public WindowsCameraDriver(string device, IntPtr owner)
        {
            ownerWindow = owner;
            var thread = new Thread(() => Run(device)) { IsBackground = true, Name = "Brick2Life camera properties" };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
        }

        private void Run(string device)
        {
            threadId = GetCurrentThreadId();
            try
            {
                Marshal.ThrowExceptionForHR(OleInitialize(IntPtr.Zero));
                try
                {
                    if (canceled) return;
                    IntPtr filter = OpenDevice(device);
                    try { ShowProperties(filter, device); }
                    finally { Release(filter); }
                }
                finally { OleUninitialize(); }
            }
            catch (Exception error) { Error = error.Message; Diagnostics = error.ToString(); }
            finally { complete = true; }
        }

        private void ShowProperties(IntPtr filter, string device)
        {
            var before = Snapshot(filter);
            Controls = before.Keys.ToArray();
            IntPtr pages = Query(filter, PropertyPages);
            if (pages == IntPtr.Zero)
                throw new NotSupportedException("该相机驱动没有提供属性页。");
            NativePages list = default;
            try
            {
                // ISpecifyPropertyPages.GetPages is the first method after IUnknown.
                Marshal.ThrowExceptionForHR(Method<GetPages>(pages, 3)(pages, out list));
                PageCount = list.count;
                if (PageCount == 0) throw new NotSupportedException("该相机驱动没有提供属性页。");
                if (canceled) return;
                Marshal.ThrowExceptionForHR(OleCreatePropertyFrame(ownerWindow, 0, 0, device + " - 驱动参数", 1,
                    ref filter, list.count, list.guids, 0, 0, IntPtr.Zero));

                var after = Snapshot(filter);
                Changed = before.Count != after.Count || before.Keys.Any(key => Differs(before, after, key));
                GeometryChanged = Differs(before, after, "Pan") || Differs(before, after, "Tilt") ||
                    Differs(before, after, "Roll") || Differs(before, after, "Zoom") || Differs(before, after, "Focus");
            }
            finally
            {
                Marshal.FreeCoTaskMem(list.guids);
                Release(pages);
            }
        }

        private static bool Differs(Dictionary<string, (int, int)> before, Dictionary<string, (int, int)> after, string key)
        {
            bool had = before.TryGetValue(key, out var oldValue);
            return after.TryGetValue(key, out var newValue) != had || (had && oldValue != newValue);
        }

        private static Dictionary<string, (int, int)> Snapshot(IntPtr filter)
        {
            var result = new Dictionary<string, (int, int)>();
            ReadControls(Query(filter, CameraControl), CameraControls, result);
            ReadControls(Query(filter, VideoProcAmp), VideoControls, result);
            return result;
        }

        private static void ReadControls(IntPtr control, string[] names, Dictionary<string, (int, int)> result)
        {
            if (control == IntPtr.Zero) return;
            try
            {
                var get = Method<GetControl>(control, 5); // IUnknown, GetRange, Set, Get
                for (int i = 0; i < names.Length; i++)
                    if (get(control, i, out int value, out int flags) == 0) result.Add(names[i], (value, flags));
            }
            finally { Release(control); }
        }

        private static IntPtr OpenDevice(string device)
        {
            if (string.IsNullOrWhiteSpace(device)) throw new InvalidOperationException("请先填写摄像头名称。");
            Guid classId = DeviceEnumerator, enumId = CreateDeviceEnum;
            Marshal.ThrowExceptionForHR(CoCreateInstance(ref classId, IntPtr.Zero, 1, ref enumId, out IntPtr enumerator));
            IntPtr sources = IntPtr.Zero, match = IntPtr.Zero;
            try
            {
                Guid category = VideoInputs;
                int status = Method<EnumerateDevices>(enumerator, 3)(enumerator, ref category, out sources, 0);
                Marshal.ThrowExceptionForHR(status);
                if (sources != IntPtr.Zero)
                {
                    var next = Method<NextDevice>(sources, 3);
                    while ((status = next(sources, 1, out IntPtr current, IntPtr.Zero)) == 0)
                    {
                        try
                        {
                            if (!string.Equals(ReadDeviceName(current), device, StringComparison.OrdinalIgnoreCase)) continue;
                            if (match != IntPtr.Zero) throw new InvalidOperationException("有多个同名摄像头。请先只保留需要调节的设备。");
                            match = current;
                            current = IntPtr.Zero;
                        }
                        finally { Release(current); }
                    }
                    Marshal.ThrowExceptionForHR(status);
                }
                if (match == IntPtr.Zero) throw new InvalidOperationException("没有找到相机驱动：" + device);
                Guid iid = BaseFilter;
                // IMoniker inherits IPersistStream. Slots 8 and 9 bind the object and storage.
                Marshal.ThrowExceptionForHR(Method<BindMoniker>(match, 8)(match, IntPtr.Zero, IntPtr.Zero, ref iid, out IntPtr filter));
                return filter;
            }
            finally
            {
                Release(match);
                Release(sources);
                Release(enumerator);
            }
        }

        private static string ReadDeviceName(IntPtr device)
        {
            Guid iid = PropertyBag;
            if (Method<BindMoniker>(device, 9)(device, IntPtr.Zero, IntPtr.Zero, ref iid, out IntPtr storage) < 0)
                return null;
            NativeVariant name = default;
            try
            {
                int read = Method<ReadProperty>(storage, 3)(storage, "FriendlyName", ref name, IntPtr.Zero);
                return read == 0 && name.type == 8 ? Marshal.PtrToStringBSTR(name.value) : null; // VT_BSTR
            }
            finally
            {
                VariantClear(ref name);
                Release(storage);
            }
        }

        // Explicit pointers avoid Mono's IEnumMoniker array marshalling on Windows.
        private static T Method<T>(IntPtr instance, int slot) where T : Delegate =>
            Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(instance), slot * IntPtr.Size));

        private static IntPtr Query(IntPtr value, Guid iid) =>
            Method<QueryInterface>(value, 0)(value, ref iid, out IntPtr result) == 0 ? result : IntPtr.Zero;

        private static void Release(IntPtr value)
        {
            if (value != IntPtr.Zero) Method<ReleaseInterface>(value, 2)(value);
        }

        public void Dispose()
        {
            canceled = true;
            if (!complete && threadId != 0) EnumThreadWindows(threadId, CloseCallback, ownerWindow);
        }

        [AOT.MonoPInvokeCallback(typeof(EnumWindowCallback))]
        private static bool CloseWindow(IntPtr hwnd, IntPtr owner)
        {
            // Only this worker's property sheet, including one hidden with its owner.
            if (GetWindow(hwnd, 4) == owner) PostMessage(hwnd, 0x0010, IntPtr.Zero, IntPtr.Zero);
            return true;
        }

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate bool EnumWindowCallback(IntPtr hwnd, IntPtr data);
        [StructLayout(LayoutKind.Sequential)]
        private struct NativePages { public int count; public IntPtr guids; }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeVariant { public ushort type, reserved1, reserved2, reserved3; public IntPtr value, extra; }

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate int EnumerateDevices(IntPtr self, ref Guid category, out IntPtr devices, uint flags);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate int NextDevice(IntPtr self, uint count, out IntPtr item, IntPtr fetched);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate int BindMoniker(IntPtr self, IntPtr context, IntPtr left, ref Guid iid, out IntPtr value);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate int ReadProperty(IntPtr self, [MarshalAs(UnmanagedType.LPWStr)] string name, ref NativeVariant value, IntPtr error);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate int QueryInterface(IntPtr self, ref Guid iid, out IntPtr result);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate uint ReleaseInterface(IntPtr self);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate int GetPages(IntPtr self, out NativePages pages);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate int GetControl(IntPtr self, int property, out int value, out int flags);

        [DllImport("ole32")] private static extern int OleInitialize(IntPtr reserved);
        [DllImport("ole32")] private static extern void OleUninitialize();
        [DllImport("ole32")] private static extern int CoCreateInstance(ref Guid clsid, IntPtr outer, uint context, ref Guid iid, out IntPtr value);
        [DllImport("oleaut32")] private static extern int VariantClear(ref NativeVariant value);
        [DllImport("oleaut32", CharSet = CharSet.Unicode, ExactSpelling = true)] private static extern int OleCreatePropertyFrame(IntPtr hwnd, int x, int y,
            string caption, int count, ref IntPtr objects, int pageCount, IntPtr pages, int locale, int reserved, IntPtr reservedPointer);
        [DllImport("kernel32")] private static extern uint GetCurrentThreadId();
        [DllImport("user32")] private static extern bool EnumThreadWindows(uint id, EnumWindowCallback callback, IntPtr data);
        [DllImport("user32")] private static extern IntPtr GetWindow(IntPtr hwnd, uint command);
        [DllImport("user32", CharSet = CharSet.Unicode)] private static extern bool PostMessage(IntPtr hwnd, uint message, IntPtr wp, IntPtr lp);
    }
}
#endif
