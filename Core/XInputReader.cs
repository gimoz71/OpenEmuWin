using System;
using System.Runtime.InteropServices;
using OpenEmuWin.Models;

namespace OpenEmuWin.Core;

/// <summary>
/// Native Windows XInput gamepad polling (Xbox 360 / One / Series / XInput-compatible controllers).
/// </summary>
public static class XInputReader
{
    private const ushort DPAD_UP = 0x0001;
    private const ushort DPAD_DOWN = 0x0002;
    private const ushort DPAD_LEFT = 0x0004;
    private const ushort DPAD_RIGHT = 0x0008;
    private const ushort START = 0x0010;
    private const ushort BACK = 0x0020;
    private const ushort LEFT_THUMB = 0x0040;
    private const ushort RIGHT_THUMB = 0x0080;
    private const ushort LEFT_SHOULDER = 0x0100;
    private const ushort RIGHT_SHOULDER = 0x0200;
    private const ushort A = 0x1000;
    private const ushort B = 0x2000;
    private const ushort X = 0x4000;
    private const ushort Y = 0x8000;

    [StructLayout(LayoutKind.Sequential)]
    public struct XInputGamepad
    {
        public ushort wButtons;
        public byte bLeftTrigger;
        public byte bRightTrigger;
        public short sThumbLX;
        public short sThumbLY;
        public short sThumbRX;
        public short sThumbRY;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct XInputState
    {
        public uint dwPacketNumber;
        public XInputGamepad Gamepad;
    }

    [DllImport("xinput1_4.dll", EntryPoint = "XInputGetState")]
    private static extern uint XInputGetState14(uint dwUserIndex, ref XInputState pState);

    [DllImport("xinput9_1_0.dll", EntryPoint = "XInputGetState")]
    private static extern uint XInputGetState910(uint dwUserIndex, ref XInputState pState);

    private static bool _useFallback;

    public static bool TryGetState(uint userIndex, out XInputState state)
    {
        state = default;
        try
        {
            uint res = _useFallback
                ? XInputGetState910(userIndex, ref state)
                : XInputGetState14(userIndex, ref state);
            return res == 0;
        }
        catch (DllNotFoundException)
        {
            if (!_useFallback)
            {
                _useFallback = true;
                try { return XInputGetState910(userIndex, ref state) == 0; }
                catch { return false; }
            }
            return false;
        }
        catch
        {
            return false;
        }
    }

    public static bool IsConnected(uint userIndex = 0) => TryGetState(userIndex, out _);

    /// <summary>
    /// Applies a smooth circular (radial) deadzone and rescales the remaining magnitude to [0..32767],
    /// eliminating axial cross-snap on N64/PS1/PSP 3D analog sticks.
    /// When <paramref name="squareOutput"/> is true (Arcade flight yoke / crosshair games),
    /// maps the circular physical gate smoothly onto the full square [-32767..+32767]^2 so all 4 corners
    /// are reached cleanly instead of clipping into an octagon.
    /// </summary>
    public static (short x, short y) ApplyRadialDeadzone(short rawX, short rawY, short deadzone = 6000, bool squareOutput = false)
    {
        double fx = rawX;
        double fy = rawY;
        double mag = Math.Sqrt(fx * fx + fy * fy);
        if (mag <= deadzone)
            return (0, 0);

        double norm = (mag - deadzone) / (32767.0 - deadzone);
        if (!squareOutput)
        {
            norm = Math.Min(1.0, norm);
            double scale = (norm * 32767.0) / mag;
            short ox = (short)Math.Clamp(Math.Round(fx * scale), -32767, 32767);
            short oy = (short)Math.Clamp(Math.Round(-fy * scale), -32767, 32767); // Libretro Y+ is down
            return (ox, oy);
        }

        // Square-boundary projection: preserves smooth circular deadzone near center while reaching exact 90° corners (±1, ±1)
        double dx = fx / mag;
        double dy = -fy / mag; // Libretro Y+ is down
        double maxAxis = Math.Max(Math.Abs(dx), Math.Abs(dy));
        double dirScale = maxAxis > 1e-6 ? (1.0 / maxAxis) : 1.0;
        double clampedNorm = Math.Min(1.0, norm);
        short sx = (short)Math.Clamp(Math.Round(dx * dirScale * clampedNorm * 32767.0), -32767, 32767);
        short sy = (short)Math.Clamp(Math.Round(dy * dirScale * clampedNorm * 32767.0), -32767, 32767);
        return (sx, sy);
    }

    public static bool IsButtonPressed(in XInputState state, RetroButton button)
    {
        var g = state.Gamepad;
        const short deadzone = 12000;
        return button switch
        {
            RetroButton.Up => (g.wButtons & DPAD_UP) != 0 || g.sThumbLY > deadzone,
            RetroButton.Down => (g.wButtons & DPAD_DOWN) != 0 || g.sThumbLY < -deadzone,
            RetroButton.Left => (g.wButtons & DPAD_LEFT) != 0 || g.sThumbLX < -deadzone,
            RetroButton.Right => (g.wButtons & DPAD_RIGHT) != 0 || g.sThumbLX > deadzone,
            // Nintendo-style positional mapping on Xbox pad:
            // Xbox B (right) -> Retro A, Xbox A (bottom) -> Retro B, Xbox Y (top) -> Retro X, Xbox X (left) -> Retro Y
            RetroButton.B => (g.wButtons & A) != 0,
            RetroButton.A => (g.wButtons & B) != 0,
            RetroButton.Y => (g.wButtons & X) != 0,
            RetroButton.X => (g.wButtons & Y) != 0,
            RetroButton.Start => (g.wButtons & START) != 0,
            RetroButton.Select => (g.wButtons & BACK) != 0,
            RetroButton.L => (g.wButtons & LEFT_SHOULDER) != 0,
            RetroButton.R => (g.wButtons & RIGHT_SHOULDER) != 0,
            RetroButton.L2 => g.bLeftTrigger > 80,
            RetroButton.R2 => g.bRightTrigger > 80,
            RetroButton.L3 => (g.wButtons & LEFT_THUMB) != 0,
            RetroButton.R3 => (g.wButtons & RIGHT_THUMB) != 0,
            _ => false
        };
    }

    public static bool IsBindingActive(in XInputState state, string? binding)
    {
        if (string.IsNullOrWhiteSpace(binding)) return false;
        var g = state.Gamepad;
        const short deadzone = 12000;
        return binding switch
        {
            "XPadUp" => (g.wButtons & DPAD_UP) != 0 || g.sThumbLY > deadzone,
            "XPadDown" => (g.wButtons & DPAD_DOWN) != 0 || g.sThumbLY < -deadzone,
            "XPadLeft" => (g.wButtons & DPAD_LEFT) != 0 || g.sThumbLX < -deadzone,
            "XPadRight" => (g.wButtons & DPAD_RIGHT) != 0 || g.sThumbLX > deadzone,
            "XPadA" => (g.wButtons & A) != 0,
            "XPadB" => (g.wButtons & B) != 0,
            "XPadX" => (g.wButtons & X) != 0,
            "XPadY" => (g.wButtons & Y) != 0,
            "XPadLB" => (g.wButtons & LEFT_SHOULDER) != 0,
            "XPadRB" => (g.wButtons & RIGHT_SHOULDER) != 0,
            "XPadLT" => g.bLeftTrigger > 80,
            "XPadRT" => g.bRightTrigger > 80,
            "XPadStart" => (g.wButtons & START) != 0,
            "XPadBack" => (g.wButtons & BACK) != 0,
            "XPadRY-" => g.sThumbRY > deadzone,
            "XPadRY+" => g.sThumbRY < -deadzone,
            "XPadRX-" => g.sThumbRX < -deadzone,
            "XPadRX+" => g.sThumbRX > deadzone,
            _ => false
        };
    }

    public static System.Collections.Generic.HashSet<string> GetActiveBindingsSnapshot(in XInputState state)
    {
        var set = new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal);
        string[] all = { "XPadUp", "XPadDown", "XPadLeft", "XPadRight", "XPadA", "XPadB", "XPadX", "XPadY", "XPadLB", "XPadRB", "XPadLT", "XPadRT", "XPadStart", "XPadBack", "XPadRY-", "XPadRY+", "XPadRX-", "XPadRX+" };
        foreach (var tok in all)
            if (IsBindingActive(in state, tok)) set.Add(tok);
        return set;
    }

    public static string? DetectFirstNewBinding(in XInputState state, System.Collections.Generic.HashSet<string>? baselineHeld = null)
    {
        string[] all = { "XPadA", "XPadB", "XPadX", "XPadY", "XPadLB", "XPadRB", "XPadLT", "XPadRT", "XPadStart", "XPadBack", "XPadUp", "XPadDown", "XPadLeft", "XPadRight", "XPadRY-", "XPadRY+", "XPadRX-", "XPadRX+" };
        foreach (var tok in all)
            if (IsBindingActive(in state, tok) && (baselineHeld == null || !baselineHeld.Contains(tok)))
                return tok;
        return null;
    }
}
