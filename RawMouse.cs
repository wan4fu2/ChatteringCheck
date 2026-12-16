using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace ChatteringCheck
{
    // Register for foreground mouse reports only. Leave normal mouse messages intact.
    sealed class RawMouse
    {
        [StructLayout(LayoutKind.Sequential)]
        struct Device
        {
            public ushort Page, Usage;
            public uint Flags;
            public IntPtr Target;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct Report
        {
            public uint Type, Size;
            public IntPtr Device, WParam;
            public ushort Flags, Padding, Buttons, Data;
            public uint RawButtons;
            public int X, Y;
            public uint Extra;
        }

        [DllImport("user32.dll", SetLastError = true)]
        static extern bool RegisterRawInputDevices(Device[] devices, uint count, uint size);
        [DllImport("user32.dll")]
        static extern uint GetRawInputData(IntPtr handle, uint command, out Report data, ref uint size, uint headerSize);
        [DllImport("user32.dll")]
        static extern uint GetMessagePos();

        readonly Action<IntPtr, bool, bool, Point> receive;
        readonly Func<bool> needsReports;
        public RawMouse(Action<IntPtr, bool, bool, Point> callback, Func<bool> needsReports)
        {
            receive = callback;
            this.needsReports = needsReports;
        }

        public bool Start(Window window)
        {
            var handle = new WindowInteropHelper(window).Handle;
            var device = new Device { Page = 1, Usage = 2, Target = handle };
            if (!RegisterRawInputDevices(new[] { device }, 1, (uint)Marshal.SizeOf(device))) return false;
            HwndSource.FromHwnd(handle).AddHook(OnMessage);
            return true;
        }

        static readonly uint ReportSize = (uint)Marshal.SizeOf(typeof(Report));
        static readonly uint HeaderSize = (uint)(8 + 2 * IntPtr.Size);
        IntPtr OnMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            // App mode uses WPF events, unless the diagnostic probe needs both streams.
            if (message == 0x00FF && wParam == IntPtr.Zero && needsReports()) // WM_INPUT, RIM_INPUT
            {
                Report data;
                uint size = ReportSize;
                uint read = GetRawInputData(lParam, 0x10000003, out data, ref size, HeaderSize);
                if (read == ReportSize && data.Type == 0 && (data.Buttons & 3) != 0)
                {
                    uint pos = GetMessagePos();
                    receive(data.Device, (data.Buttons & 1) != 0, (data.Buttons & 2) != 0,
                        new Point((short)pos, (short)(pos >> 16)));
                }
            }
            // DefWindowProc must still receive WM_INPUT.
            return IntPtr.Zero;
        }
    }
}
