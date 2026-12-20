using System;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Interop;

namespace OpenEmuWin.Core;

/// <summary>
/// Captures Windows Raw Input (WM_INPUT) relative mouse / trackball / spinner deltas
/// with infinite travel (unconstrained by screen edges) and per-device discrimination.
/// </summary>
public sealed class RawMouseInput : IDisposable
{
    private const int WM_INPUT = 0x00FF;
    private const int RID_INPUT = 0x10000003;
    private const int RIM_TYPEMOUSE = 0;
    private const int MOUSE_MOVE_ABSOLUTE = 0x01;
    private const ushort RI_MOUSE_LEFT_BUTTON_DOWN = 0x0001;
    private const ushort RI_MOUSE_LEFT_BUTTON_UP = 0x0002;
    private const ushort RI_MOUSE_RIGHT_BUTTON_DOWN = 0x0004;
    private const ushort RI_MOUSE_RIGHT_BUTTON_UP = 0x0008;
    private const ushort RI_MOUSE_MIDDLE_BUTTON_DOWN = 0x0010;
    private const ushort RI_MOUSE_MIDDLE_BUTTON_UP = 0x0020;

    [StructLayout(LayoutKind.Sequential)]
    private struct RAWINPUTDEVICE
    {
        public ushort usUsagePage;
        public ushort usUsage;
        public uint dwFlags;
        public IntPtr hwndTarget;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RAWINPUTHEADER
    {
        public uint dwType;
        public uint dwSize;
        public IntPtr hDevice;
        public IntPtr wParam;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RAWMOUSE
    {
        public ushort usFlags;
        public uint ulButtons;
        public uint ulRawButtons;
        public int lLastX;
        public int lLastY;
        public uint ulExtraInformation;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RAWINPUT_MOUSE
    {
        public RAWINPUTHEADER header;
        public RAWMOUSE mouse;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterRawInputDevices(RAWINPUTDEVICE[] pRawInputDevices, uint uiNumDevices, uint cbSize);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetRawInputData(IntPtr hRawInput, uint uiCommand, IntPtr pData, ref uint pcbSize, uint cbSizeHeader);

    private HwndSource? _source;
    private bool _enabled;
    private int _aggDx;
    private int _aggDy;
    private volatile byte _aggButtons;
    private readonly ConcurrentDictionary<IntPtr, int> _devDx = new();
    private readonly ConcurrentDictionary<IntPtr, int> _devDy = new();

    public bool IsAttached => _source != null;
    public bool IsActive
    {
        get => _enabled;
        set
        {
            if (_enabled != value)
            {
                _enabled = value;
                if (!value)
                    ResetAccumulators();
            }
        }
    }

    public void Attach(Window window)
    {
        Detach();
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;

        _source = HwndSource.FromHwnd(hwnd);
        _source?.AddHook(WndProc);

        var rid = new[]
        {
            new RAWINPUTDEVICE
            {
                usUsagePage = 0x01, // Generic Desktop Controls
                usUsage = 0x02,     // Mouse / Trackball
                dwFlags = 0,
                hwndTarget = hwnd
            }
        };
        RegisterRawInputDevices(rid, 1, (uint)Marshal.SizeOf<RAWINPUTDEVICE>());
    }

    public void Detach()
    {
        if (_source != null)
        {
            _source.RemoveHook(WndProc);
            _source = null;
        }
        ResetAccumulators();
    }

    public void ResetAccumulators()
    {
        Interlocked.Exchange(ref _aggDx, 0);
        Interlocked.Exchange(ref _aggDy, 0);
        _aggButtons = 0;
        _devDx.Clear();
        _devDy.Clear();
    }

    public (short dx, short dy, byte buttons) ConsumeAggregate(double sensitivity = 1.0)
    {
        int dx = Interlocked.Exchange(ref _aggDx, 0);
        int dy = Interlocked.Exchange(ref _aggDy, 0);
        short sdx = (short)Math.Clamp(Math.Round(dx * sensitivity), short.MinValue, short.MaxValue);
        short sdy = (short)Math.Clamp(Math.Round(dy * sensitivity), short.MinValue, short.MaxValue);
        return (sdx, sdy, _aggButtons);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_INPUT && _enabled)
        {
            uint size = (uint)Marshal.SizeOf<RAWINPUT_MOUSE>();
            IntPtr buf = Marshal.AllocHGlobal((int)size);
            try
            {
                uint read = GetRawInputData(lParam, RID_INPUT, buf, ref size, (uint)Marshal.SizeOf<RAWINPUTHEADER>());
                if (read != uint.MaxValue && read >= Marshal.SizeOf<RAWINPUTHEADER>())
                {
                    var raw = Marshal.PtrToStructure<RAWINPUT_MOUSE>(buf);
                    if (raw.header.dwType == RIM_TYPEMOUSE)
                    {
                        if ((raw.mouse.usFlags & MOUSE_MOVE_ABSOLUTE) == 0)
                        {
                            if (raw.mouse.lLastX != 0)
                            {
                                Interlocked.Add(ref _aggDx, raw.mouse.lLastX);
                                _devDx.AddOrUpdate(raw.header.hDevice, raw.mouse.lLastX, (_, v) => v + raw.mouse.lLastX);
                            }
                            if (raw.mouse.lLastY != 0)
                            {
                                Interlocked.Add(ref _aggDy, raw.mouse.lLastY);
                                _devDy.AddOrUpdate(raw.header.hDevice, raw.mouse.lLastY, (_, v) => v + raw.mouse.lLastY);
                            }
                        }

                        ushort bf = (ushort)(raw.mouse.ulButtons & 0xFFFF);
                        byte b = _aggButtons;
                        if ((bf & RI_MOUSE_LEFT_BUTTON_DOWN) != 0) b |= 1;
                        if ((bf & RI_MOUSE_LEFT_BUTTON_UP) != 0) b &= unchecked((byte)~1);
                        if ((bf & RI_MOUSE_RIGHT_BUTTON_DOWN) != 0) b |= 2;
                        if ((bf & RI_MOUSE_RIGHT_BUTTON_UP) != 0) b &= unchecked((byte)~2);
                        if ((bf & RI_MOUSE_MIDDLE_BUTTON_DOWN) != 0) b |= 4;
                        if ((bf & RI_MOUSE_MIDDLE_BUTTON_UP) != 0) b &= unchecked((byte)~4);
                        _aggButtons = b;
                    }
                }
            }
            finally
            {
                Marshal.FreeHGlobal(buf);
            }
        }
        return IntPtr.Zero;
    }

    public void Dispose() => Detach();
}
