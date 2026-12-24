using System;
using System.Windows;
using System.Windows.Threading;

namespace OpenEmuWin.Core;

public enum GamepadUiAction
{
    Up,
    Down,
    Left,
    Right,
    Confirm,     // A (XInput) / primary confirm button (USB)
    Cancel,      // B (XInput) / back button (USB)
    Info,        // X (XInput)
    Favorite,    // Y (XInput)
    PrevSection, // LB (XInput) / L (USB)
    NextSection, // RB (XInput) / R (USB)
    Start,       // Start
    MenuCombo,   // Select + Start (or Guide/L3+R3)
    FocusSidebar,// Hold Confirm + Left (chord mode)
    FocusGames   // Hold Confirm + Right (chord mode)
}

/// <summary>
/// Lightweight UI-thread gamepad poller (XInput + USB DirectInput) with directional key-repeat
/// and edge-triggered button actions for couch / TV navigation in WPF windows.
/// Only fires while the owner window is foreground-active.
/// </summary>
public sealed class GamepadUiNavigator : IDisposable
{
    private readonly Window _owner;
    private readonly Func<bool>? _canProcess;
    private readonly DispatcherTimer _timer;

    private bool _prevUp, _prevDown, _prevLeft, _prevRight;
    private bool _latchUp, _latchDown, _latchLeft, _latchRight;
    private bool _prevConfirm, _prevCancel, _prevInfo, _prevFav;
    private bool _prevPrevSec, _prevNextSec, _prevStart, _prevCombo;

    private DateTime _dirHeldSinceUtc;
    private DateTime _dirLastRepeatUtc;
    private GamepadUiAction? _heldDir;
    private bool _primed;
    private bool _confirmUsedAsChord;

    /// <summary>
    /// Enables universal 1-button chord navigation (used on MainWindow):
    /// - Short tap + release of action button fires Confirm.
    /// - Holding action button + Left/Right fires FocusSidebar/FocusGames.
    /// - On USB DirectInput sticks, Btn0 also acts as action button fallback for 1-button sticks.
    /// </summary>
    public bool UseConfirmChordMode { get; set; }

    private static readonly TimeSpan InitialRepeatDelay = TimeSpan.FromMilliseconds(360);
    private static readonly TimeSpan RepeatInterval = TimeSpan.FromMilliseconds(95);

    public event Action<GamepadUiAction>? ActionTriggered;

    public GamepadUiNavigator(Window owner, Func<bool>? canProcess = null)
    {
        _owner = owner;
        _canProcess = canProcess;
        _timer = new DispatcherTimer(DispatcherPriority.Input)
        {
            Interval = TimeSpan.FromMilliseconds(16)
        };
        _timer.Tick += OnTick;
    }

    public void Start()
    {
        _primed = false;
        _timer.Start();
    }

    public void Stop()
    {
        _timer.Stop();
        _primed = false;
        _heldDir = null;
        _confirmUsedAsChord = false;
        _latchUp = _latchDown = _latchLeft = _latchRight = false;
    }

    public void Dispose() => Stop();

    private void OnTick(object? sender, EventArgs e)
    {
        if (!_owner.IsVisible || !_owner.IsActive)
        {
            _primed = false;
            _heldDir = null;
            return;
        }
        if (_canProcess != null && !_canProcess())
        {
            _primed = false;
            _heldDir = null;
            return;
        }

        ReadSnapshot(
            out bool up, out bool down, out bool left, out bool right,
            out bool confirm, out bool cancel, out bool info, out bool fav,
            out bool prevSec, out bool nextSec, out bool start, out bool combo,
            UseConfirmChordMode);

        // On first active tick, prime previous states so buttons/axes already held or drifting
        // (e.g. Logitech Attack 3 / flight sticks off-center) don't hijack scrolling until centered once.
        if (!_primed)
        {
            _latchUp = up;
            _latchDown = down;
            _latchLeft = left;
            _latchRight = right;
            _prevUp = up; _prevDown = down; _prevLeft = left; _prevRight = right;
            _prevConfirm = confirm; _prevCancel = cancel; _prevInfo = info; _prevFav = fav;
            _prevPrevSec = prevSec; _prevNextSec = nextSec; _prevStart = start; _prevCombo = combo;
            _confirmUsedAsChord = false;
            _primed = true;
            return;
        }

        // Release anti-drift latches once each axis returns to neutral
        if (_latchUp && !up) _latchUp = false;
        if (_latchDown && !down) _latchDown = false;
        if (_latchLeft && !left) _latchLeft = false;
        if (_latchRight && !right) _latchRight = false;
        if (_latchUp) up = false;
        if (_latchDown) down = false;
        if (_latchLeft) left = false;
        if (_latchRight) right = false;

        var now = DateTime.UtcNow;

        if (UseConfirmChordMode && confirm)
        {
            if (!_prevConfirm)
                _confirmUsedAsChord = false;

            if (left && !_prevLeft)
            {
                _confirmUsedAsChord = true;
                ActionTriggered?.Invoke(GamepadUiAction.FocusSidebar);
            }
            else if (right && !_prevRight)
            {
                _confirmUsedAsChord = true;
                ActionTriggered?.Invoke(GamepadUiAction.FocusGames);
            }
            else if ((up && !_prevUp) || (down && !_prevDown))
            {
                _confirmUsedAsChord = true;
            }
            _heldDir = null;
        }
        else
        {
            // Confirm release in chord mode: only fire if no stick combo occurred while held
            if (UseConfirmChordMode && !confirm && _prevConfirm)
            {
                if (!_confirmUsedAsChord)
                    ActionTriggered?.Invoke(GamepadUiAction.Confirm);
                _confirmUsedAsChord = false;
            }

            // Directional with repeat
            GamepadUiAction? curDir = up ? GamepadUiAction.Up
                : down ? GamepadUiAction.Down
                : left ? GamepadUiAction.Left
                : right ? GamepadUiAction.Right
                : null;

            if (curDir != null)
            {
                bool edge = curDir switch
                {
                    GamepadUiAction.Up => !_prevUp,
                    GamepadUiAction.Down => !_prevDown,
                    GamepadUiAction.Left => !_prevLeft,
                    GamepadUiAction.Right => !_prevRight,
                    _ => false
                };

                if (edge || _heldDir != curDir)
                {
                    _heldDir = curDir;
                    _dirHeldSinceUtc = now;
                    _dirLastRepeatUtc = now;
                    ActionTriggered?.Invoke(curDir.Value);
                }
                else if ((now - _dirHeldSinceUtc) >= InitialRepeatDelay && (now - _dirLastRepeatUtc) >= RepeatInterval)
                {
                    _dirLastRepeatUtc = now;
                    ActionTriggered?.Invoke(curDir.Value);
                }
            }
            else
            {
                _heldDir = null;
            }
        }

        // Edge-triggered buttons
        if (combo && !_prevCombo) ActionTriggered?.Invoke(GamepadUiAction.MenuCombo);
        else
        {
            if (!UseConfirmChordMode && confirm && !_prevConfirm) ActionTriggered?.Invoke(GamepadUiAction.Confirm);
            if (!UseConfirmChordMode && cancel && !_prevCancel) ActionTriggered?.Invoke(GamepadUiAction.Cancel);
            if (info && !_prevInfo) ActionTriggered?.Invoke(GamepadUiAction.Info);
            if (fav && !_prevFav) ActionTriggered?.Invoke(GamepadUiAction.Favorite);
            if (prevSec && !_prevPrevSec) ActionTriggered?.Invoke(GamepadUiAction.PrevSection);
            if (nextSec && !_prevNextSec) ActionTriggered?.Invoke(GamepadUiAction.NextSection);
            if (start && !_prevStart) ActionTriggered?.Invoke(GamepadUiAction.Start);
        }

        _prevUp = up; _prevDown = down; _prevLeft = left; _prevRight = right;
        _prevConfirm = confirm; _prevCancel = cancel; _prevInfo = info; _prevFav = fav;
        _prevPrevSec = prevSec; _prevNextSec = nextSec; _prevStart = start; _prevCombo = combo;
    }

    public static void ReadSnapshot(
        out bool up, out bool down, out bool left, out bool right,
        out bool confirm, out bool cancel, out bool info, out bool fav,
        out bool prevSec, out bool nextSec, out bool start, out bool combo,
        bool includeUsbBtn0AsConfirm = false)
    {
        up = down = left = right = false;
        confirm = cancel = info = fav = prevSec = nextSec = start = combo = false;

        // 1. Check connected XInput controllers (ports 0..3)
        for (uint u = 0; u < 4; u++)
        {
            if (!XInputReader.TryGetState(u, out var xst)) continue;
            var gp = xst.Gamepad;
            ushort b = gp.wButtons;

            if ((b & 0x0001) != 0 || gp.sThumbLY > 16000) up = true;
            if ((b & 0x0002) != 0 || gp.sThumbLY < -16000) down = true;
            if ((b & 0x0004) != 0 || gp.sThumbLX < -16000) left = true;
            if ((b & 0x0008) != 0 || gp.sThumbLX > 16000) right = true;

            bool xStart = (b & 0x0010) != 0;
            bool xBack = (b & 0x0020) != 0;
            bool xL3 = (b & 0x0040) != 0;
            bool xR3 = (b & 0x0080) != 0;
            if ((xStart && xBack) || (xL3 && xR3)) combo = true;

            if ((b & 0x1000) != 0) confirm = true;   // A
            if ((b & 0x2000) != 0) cancel = true;    // B
            if ((b & 0x4000) != 0) info = true;      // X
            if ((b & 0x8000) != 0) fav = true;       // Y
            if ((b & 0x0100) != 0) prevSec = true;   // LB
            if ((b & 0x0200) != 0) nextSec = true;   // RB
            if (xStart && !xBack) start = true;
            return;
        }

        // 2. Fallback: primary USB / DirectInput joystick
        if (UsbJoystickReader.TryGetPrimaryState(out var usb))
        {
            if (UsbJoystickReader.IsBindingActive(in usb, "PovUp") || UsbJoystickReader.IsBindingActive(in usb, "AxisY-")) up = true;
            if (UsbJoystickReader.IsBindingActive(in usb, "PovDown") || UsbJoystickReader.IsBindingActive(in usb, "AxisY+")) down = true;
            if (UsbJoystickReader.IsBindingActive(in usb, "PovLeft") || UsbJoystickReader.IsBindingActive(in usb, "AxisX-")) left = true;
            if (UsbJoystickReader.IsBindingActive(in usb, "PovRight") || UsbJoystickReader.IsBindingActive(in usb, "AxisX+")) right = true;

            bool uStart = UsbJoystickReader.IsBindingActive(in usb, "Btn9") || UsbJoystickReader.IsBindingActive(in usb, "Btn12");
            bool uSelect = UsbJoystickReader.IsBindingActive(in usb, "Btn8");
            if (uStart && uSelect) combo = true;

            if (includeUsbBtn0AsConfirm)
            {
                // In universal chord mode, treat any standard USB face/arcade button (Btn0..Btn7)
                // as the action/chord button so non-standard USB arcade encoders (where physical
                // buttons 1/2/3 map to Btn4/Btn5/Btn6) work identically without hardcoded LB/RB.
                for (int bIdx = 0; bIdx <= 7; bIdx++)
                {
                    if (UsbJoystickReader.IsBindingActive(in usb, $"Btn{bIdx}"))
                    {
                        confirm = true;
                        break;
                    }
                }
            }
            else
            {
                if (UsbJoystickReader.IsBindingActive(in usb, "Btn1") || UsbJoystickReader.IsBindingActive(in usb, "Btn2")) confirm = true;
                if (UsbJoystickReader.IsBindingActive(in usb, "Btn0")) cancel = true;
                if (UsbJoystickReader.IsBindingActive(in usb, "Btn3")) info = true;
                if (UsbJoystickReader.IsBindingActive(in usb, "Btn6")) fav = true;
                if (UsbJoystickReader.IsBindingActive(in usb, "Btn4")) prevSec = true;
                if (UsbJoystickReader.IsBindingActive(in usb, "Btn5")) nextSec = true;
            }
            if (uStart && !uSelect) start = true;
        }
    }
}
