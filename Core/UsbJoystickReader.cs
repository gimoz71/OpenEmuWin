using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace OpenEmuWin.Core;

/// <summary>
/// Native Windows WinMM (winmm.dll) HID/DirectInput joystick reader.
/// Supports Zero-Delay USB arcade encoders (e.g. DragonRise VID_0079&PID_0006),
/// retro USB pads, and flight/arcade sticks with zero external dependencies.
/// </summary>
public static class UsbJoystickReader
{
    private const uint JOY_RETURNALL = 0x000000FF;
    private const uint JOY_POVCENTERED = 65535;
    private const uint JOYERR_NOERROR = 0;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct JOYCAPSW
    {
        public ushort wMid;
        public ushort wPid;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string szPname;
        public uint wXmin;
        public uint wXmax;
        public uint wYmin;
        public uint wYmax;
        public uint wZmin;
        public uint wZmax;
        public uint wNumButtons;
        public uint wPeriodMin;
        public uint wPeriodMax;
        public uint wRmin;
        public uint wRmax;
        public uint wUmin;
        public uint wUmax;
        public uint wVmin;
        public uint wVmax;
        public uint wCaps;
        public uint wMaxAxes;
        public uint wNumAxes;
        public uint wMaxButtons;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string szRegKey;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szOEMVxD;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct JOYINFOEX
    {
        public uint dwSize;
        public uint dwFlags;
        public uint dwXpos;
        public uint dwYpos;
        public uint dwZpos;
        public uint dwRpos;
        public uint dwUpos;
        public uint dwVpos;
        public uint dwButtons;
        public uint dwButtonNumber;
        public uint dwPOV;
        public uint dwReserved1;
        public uint dwReserved2;
    }

    public readonly struct UsbJoystickState
    {
        public uint DeviceId { get; init; }
        public ushort Vid { get; init; }
        public ushort Pid { get; init; }
        public string Name { get; init; }
        public uint ButtonCount { get; init; }
        public uint AxisCount { get; init; }
        public uint X { get; init; }
        public uint Y { get; init; }
        public uint Z { get; init; }
        public uint R { get; init; }
        public uint XMin { get; init; }
        public uint XMax { get; init; }
        public uint YMin { get; init; }
        public uint YMax { get; init; }
        public uint ZMin { get; init; }
        public uint ZMax { get; init; }
        public uint RMin { get; init; }
        public uint RMax { get; init; }
        public uint Buttons { get; init; }
        public uint Pov { get; init; }
    }

    private sealed class CachedDeviceCaps
    {
        public JOYCAPSW Caps;
        public string FriendlyName = "";
        public DateTime LastCheckedUtc;
    }

    [DllImport("winmm.dll")]
    private static extern uint joyGetNumDevs();

    [DllImport("winmm.dll", CharSet = CharSet.Unicode)]
    private static extern uint joyGetDevCapsW(uint uJoyID, ref JOYCAPSW pjc, uint cbjc);

    [DllImport("winmm.dll")]
    private static extern uint joyGetPosEx(uint uJoyID, ref JOYINFOEX pji);

    private static readonly object _capsLock = new();
    private static readonly Dictionary<uint, CachedDeviceCaps> _capsCache = new();
    private static readonly uint _joyInfoSize = (uint)Marshal.SizeOf<JOYINFOEX>();
    private static readonly uint _joyCapsSize = (uint)Marshal.SizeOf<JOYCAPSW>();

    public static bool TryGetPrimaryState(out UsbJoystickState state)
    {
        state = default;
        uint maxDevs = Math.Min(joyGetNumDevs(), 16u);
        for (uint id = 0; id < maxDevs; id++)
        {
            if (TryGetState(id, out state))
                return true;
        }
        return false;
    }

    public static bool TryGetState(uint id, out UsbJoystickState state)
    {
        state = default;
        try
        {
            var info = new JOYINFOEX
            {
                dwSize = _joyInfoSize,
                dwFlags = JOY_RETURNALL
            };

            if (joyGetPosEx(id, ref info) != JOYERR_NOERROR)
                return false;

            var cached = GetOrLoadCaps(id);
            var c = cached.Caps;

            state = new UsbJoystickState
            {
                DeviceId = id,
                Vid = c.wMid,
                Pid = c.wPid,
                Name = cached.FriendlyName,
                ButtonCount = c.wNumButtons,
                AxisCount = c.wNumAxes,
                X = info.dwXpos,
                Y = info.dwYpos,
                Z = info.dwZpos,
                R = info.dwRpos,
                XMin = c.wXmin,
                XMax = c.wXmax > c.wXmin ? c.wXmax : 65535u,
                YMin = c.wYmin,
                YMax = c.wYmax > c.wYmin ? c.wYmax : 65535u,
                ZMin = c.wZmin,
                ZMax = c.wZmax > c.wZmin ? c.wZmax : 65535u,
                RMin = c.wRmin,
                RMax = c.wRmax > c.wRmin ? c.wRmax : 65535u,
                Buttons = info.dwButtons,
                Pov = info.dwPOV
            };
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static List<(uint DeviceId, string Name)> EnumerateConnectedDevices()
    {
        var list = new List<(uint, string)>();
        try
        {
            uint maxDevs = Math.Min(joyGetNumDevs(), 16u);
            for (uint id = 0; id < maxDevs; id++)
            {
                if (TryGetState(id, out var st))
                    list.Add((id, st.Name));
            }
        }
        catch { }
        return list;
    }

    public static (short rawLx, short rawLy) GetRawLeftStick(in UsbJoystickState s)
    {
        short rawLx = NormalizeAxisSigned(s.X, s.XMin, s.XMax);
        short rawLy = (short)-NormalizeAxisSigned(s.Y, s.YMin, s.YMax); // match XInput Y+ up before radial deadzone
        return (rawLx, rawLy);
    }

    public static (short lx, short ly, short rx, short ry) GetAnalogAxes(in UsbJoystickState s, short deadzone = 6000, int zeroOffsetX = 0, int zeroOffsetY = 0, bool squareOutput = false)
    {
        var (rawLx, rawLy) = GetRawLeftStick(in s);
        short centeredX = (short)Math.Clamp(rawLx - zeroOffsetX, -32767, 32767);
        short centeredY = (short)Math.Clamp(rawLy - zeroOffsetY, -32767, 32767);
        var (lx, ly) = XInputReader.ApplyRadialDeadzone(centeredX, centeredY, deadzone, squareOutput);

        short rx = 0, ry = 0;
        if (s.AxisCount >= 4)
        {
            short rawRx = NormalizeAxisSigned(s.Z, s.ZMin, s.ZMax);
            short rawRy = (short)-NormalizeAxisSigned(s.R, s.RMin, s.RMax);
            (rx, ry) = XInputReader.ApplyRadialDeadzone(rawRx, rawRy, deadzone);
        }
        return (lx, ly, rx, ry);
    }

    private static short NormalizeAxisSigned(uint raw, uint min, uint max)
    {
        if (max <= min) return 0;
        double norm = ((double)(raw - min) / (max - min)) * 2.0 - 1.0;
        return (short)Math.Clamp(Math.Round(norm * 32767.0), -32767, 32767);
    }

    public static bool IsConnected() => TryGetPrimaryState(out _);

    private static CachedDeviceCaps GetOrLoadCaps(uint id)
    {
        lock (_capsLock)
        {
            if (_capsCache.TryGetValue(id, out var existing) &&
                (DateTime.UtcNow - existing.LastCheckedUtc).TotalSeconds < 5.0)
            {
                return existing;
            }

            var caps = new JOYCAPSW();
            joyGetDevCapsW(id, ref caps, _joyCapsSize);
            string friendly = LookupFriendlyOemName(caps.wMid, caps.wPid);
            if (string.IsNullOrWhiteSpace(friendly))
                friendly = string.IsNullOrWhiteSpace(caps.szPname) ? $"Joystick USB #{id + 1}" : caps.szPname.Trim();

            var entry = new CachedDeviceCaps
            {
                Caps = caps,
                FriendlyName = friendly,
                LastCheckedUtc = DateTime.UtcNow
            };
            _capsCache[id] = entry;
            return entry;
        }
    }

    private static string LookupFriendlyOemName(ushort vid, ushort pid)
    {
        if (vid == 0 && pid == 0) return "";
        string subKey = $@"SYSTEM\CurrentControlSet\Control\MediaProperties\PrivateProperties\Joystick\OEM\VID_{vid:X4}&PID_{pid:X4}";
        try
        {
            using var k1 = Registry.CurrentUser.OpenSubKey(subKey);
            if (k1?.GetValue("OEMName") is string s1 && !string.IsNullOrWhiteSpace(s1))
                return s1.Trim();
        }
        catch { }
        try
        {
            using var k2 = Registry.LocalMachine.OpenSubKey(subKey);
            if (k2?.GetValue("OEMName") is string s2 && !string.IsNullOrWhiteSpace(s2))
                return s2.Trim();
        }
        catch { }
        return "";
    }

    private static bool IsAxisLow(uint val, uint min, uint max)
    {
        double center = (min + (double)max) * 0.5;
        double halfSpan = Math.Max((max - (double)min) * 0.5, 1.0);
        return val < center - halfSpan * 0.35;
    }

    private static bool IsAxisHigh(uint val, uint min, uint max)
    {
        double center = (min + (double)max) * 0.5;
        double halfSpan = Math.Max((max - (double)min) * 0.5, 1.0);
        return val > center + halfSpan * 0.35;
    }

    private static bool IsPovUp(uint pov) => pov != JOY_POVCENTERED && (pov <= 4500 || pov >= 31500);
    private static bool IsPovRight(uint pov) => pov != JOY_POVCENTERED && pov >= 4500 && pov <= 13500;
    private static bool IsPovDown(uint pov) => pov != JOY_POVCENTERED && pov >= 13500 && pov <= 22500;
    private static bool IsPovLeft(uint pov) => pov != JOY_POVCENTERED && pov >= 22500 && pov <= 31500;

    public static bool IsBindingActive(in UsbJoystickState s, string? binding)
    {
        if (string.IsNullOrWhiteSpace(binding)) return false;

        switch (binding)
        {
            case "AxisY-": return IsAxisLow(s.Y, s.YMin, s.YMax) || IsPovUp(s.Pov);
            case "AxisY+": return IsAxisHigh(s.Y, s.YMin, s.YMax) || IsPovDown(s.Pov);
            case "AxisX-": return IsAxisLow(s.X, s.XMin, s.XMax) || IsPovLeft(s.Pov);
            case "AxisX+": return IsAxisHigh(s.X, s.XMin, s.XMax) || IsPovRight(s.Pov);
            case "AxisZ-": return s.AxisCount >= 3 && IsAxisLow(s.Z, s.ZMin, s.ZMax);
            case "AxisZ+": return s.AxisCount >= 3 && IsAxisHigh(s.Z, s.ZMin, s.ZMax);
            case "AxisR-": return s.AxisCount >= 4 && IsAxisLow(s.R, s.RMin, s.RMax);
            case "AxisR+": return s.AxisCount >= 4 && IsAxisHigh(s.R, s.RMin, s.RMax);
            case "PovUp": return IsPovUp(s.Pov);
            case "PovDown": return IsPovDown(s.Pov);
            case "PovLeft": return IsPovLeft(s.Pov);
            case "PovRight": return IsPovRight(s.Pov);
            default:
                if (binding.StartsWith("Btn", StringComparison.Ordinal) &&
                    int.TryParse(binding.Substring(3), out int btnIdx) &&
                    btnIdx >= 0 && btnIdx < 32)
                {
                    return (s.Buttons & (1u << btnIdx)) != 0;
                }
                return false;
        }
    }

    public static HashSet<string> GetActiveBindingsSnapshot(in UsbJoystickState s)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        if (IsAxisLow(s.Y, s.YMin, s.YMax)) set.Add("AxisY-");
        if (IsAxisHigh(s.Y, s.YMin, s.YMax)) set.Add("AxisY+");
        if (IsAxisLow(s.X, s.XMin, s.XMax)) set.Add("AxisX-");
        if (IsAxisHigh(s.X, s.XMin, s.XMax)) set.Add("AxisX+");
        if (s.AxisCount >= 3 && IsAxisLow(s.Z, s.ZMin, s.ZMax)) set.Add("AxisZ-");
        if (s.AxisCount >= 3 && IsAxisHigh(s.Z, s.ZMin, s.ZMax)) set.Add("AxisZ+");
        if (s.AxisCount >= 4 && IsAxisLow(s.R, s.RMin, s.RMax)) set.Add("AxisR-");
        if (s.AxisCount >= 4 && IsAxisHigh(s.R, s.RMin, s.RMax)) set.Add("AxisR+");
        if (IsPovUp(s.Pov)) set.Add("PovUp");
        if (IsPovDown(s.Pov)) set.Add("PovDown");
        if (IsPovLeft(s.Pov)) set.Add("PovLeft");
        if (IsPovRight(s.Pov)) set.Add("PovRight");
        int count = (int)Math.Min(Math.Max(s.ButtonCount, 12u), 32u);
        for (int i = 0; i < count; i++)
        {
            if ((s.Buttons & (1u << i)) != 0)
                set.Add($"Btn{i}");
        }
        return set;
    }

    public static string? DetectFirstNewBinding(in UsbJoystickState s, HashSet<string>? baselineHeld = null)
    {
        int count = (int)Math.Min(Math.Max(s.ButtonCount, 12u), 32u);
        for (int i = 0; i < count; i++)
        {
            if ((s.Buttons & (1u << i)) != 0)
            {
                string tok = $"Btn{i}";
                if (baselineHeld == null || !baselineHeld.Contains(tok))
                    return tok;
            }
        }

        string?[] dirCandidates =
        {
            IsPovUp(s.Pov) ? "PovUp" : null,
            IsPovDown(s.Pov) ? "PovDown" : null,
            IsPovLeft(s.Pov) ? "PovLeft" : null,
            IsPovRight(s.Pov) ? "PovRight" : null,
            IsAxisLow(s.Y, s.YMin, s.YMax) ? "AxisY-" : null,
            IsAxisHigh(s.Y, s.YMin, s.YMax) ? "AxisY+" : null,
            IsAxisLow(s.X, s.XMin, s.XMax) ? "AxisX-" : null,
            IsAxisHigh(s.X, s.XMin, s.XMax) ? "AxisX+" : null,
            (s.AxisCount >= 3 && IsAxisLow(s.Z, s.ZMin, s.ZMax)) ? "AxisZ-" : null,
            (s.AxisCount >= 3 && IsAxisHigh(s.Z, s.ZMin, s.ZMax)) ? "AxisZ+" : null,
            (s.AxisCount >= 4 && IsAxisLow(s.R, s.RMin, s.RMax)) ? "AxisR-" : null,
            (s.AxisCount >= 4 && IsAxisHigh(s.R, s.RMin, s.RMax)) ? "AxisR+" : null,
        };

        foreach (var tok in dirCandidates)
        {
            if (tok != null && (baselineHeld == null || !baselineHeld.Contains(tok)))
                return tok;
        }
        return null;
    }

    public static string FormatBindingLabel(string? binding)
    {
        if (string.IsNullOrWhiteSpace(binding)) return "—";
        return binding switch
        {
            "AxisY-" => "Stick Su",
            "AxisY+" => "Stick Giù",
            "AxisX-" => "Stick Sinistra",
            "AxisX+" => "Stick Destra",
            "AxisZ-" => "Asse Z -",
            "AxisZ+" => "Asse Z +",
            "AxisR-" => "Asse R -",
            "AxisR+" => "Asse R +",
            "PovUp" => "POV Su",
            "PovDown" => "POV Giù",
            "PovLeft" => "POV Sinistra",
            "PovRight" => "POV Destra",
            "XPadUp" => "Pad Su",
            "XPadDown" => "Pad Giù",
            "XPadLeft" => "Pad Sinistra",
            "XPadRight" => "Pad Destra",
            "XPadA" => "Xbox A",
            "XPadB" => "Xbox B",
            "XPadX" => "Xbox X",
            "XPadY" => "Xbox Y",
            "XPadLB" => "Xbox LB",
            "XPadRB" => "Xbox RB",
            "XPadLT" => "Xbox LT",
            "XPadRT" => "Xbox RT",
            "XPadStart" => "Xbox Start",
            "XPadBack" => "Xbox Back",
            "XPadRY-" => "Stick Dx Su",
            "XPadRY+" => "Stick Dx Giù",
            "XPadRX-" => "Stick Dx Sinistra",
            "XPadRX+" => "Stick Dx Destra",
            _ when binding.StartsWith("Btn", StringComparison.Ordinal) && int.TryParse(binding.Substring(3), out int n)
                => $"Tasto {n + 1}",
            _ => binding
        };
    }
}
