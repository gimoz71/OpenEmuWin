using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using OpenEmuWin.Core;
using OpenEmuWin.Models;

namespace OpenEmuWin.Controls;

public partial class ControllerDiagramControl : UserControl
{
    private const double HotspotSize = 26.0;

    private ConsoleSystem _system = ConsoleSystem.AllSystems[1];
    private ControllerLayout _layout = new();
    private InputMappingProfile _profile = new();
    private bool _isGamepadMode;
    private int _portIndex;
    private bool _showPortLabel = true;
    private RetroButton? _listeningButton;
    private RetroButton? _hoveredButton;

    private readonly Dictionary<RetroButton, Button> _listButtons = new();
    private readonly Dictionary<RetroButton, (Border Border, ControllerHotspot Spot)> _diagramHotspots = new();
    private readonly Dictionary<RetroButton, string> _buttonLabels = new();

    private readonly DispatcherTimer _pollTimer;
    private HashSet<string> _usbBaseline = new();
    private HashSet<string> _xpadBaseline = new();
    private DateTime _lastStatusRefreshUtc = DateTime.MinValue;

    public event Action? MappingChanged;

    private enum HotspotVisualState
    {
        Idle,
        Hovered,
        Listening,
        LivePressed
    }

    public ControllerDiagramControl()
    {
        InitializeComponent();

        _pollTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
        _pollTimer.Tick += PollTimer_Tick;
        Loaded += (_, _) => _pollTimer.Start();
        Unloaded += (_, _) => _pollTimer.Stop();
    }

    public void LoadSystem(ConsoleSystem system, InputMappingProfile profile, bool isGamepadMode = false, int portIndex = 0, bool showPortLabel = true)
    {
        _system = system;
        _profile = profile;
        _isGamepadMode = isGamepadMode;
        _portIndex = Math.Clamp(portIndex, 0, 3);
        _showPortLabel = showPortLabel;
        _listeningButton = null;
        _hoveredButton = null;

        _layout = ControllerLayoutStore.GetLayout(system.Id);
        _buttonLabels.Clear();
        foreach (var btn in _layout.Buttons)
            _buttonLabels[btn.RetroButton] = btn.Label;

        string portSuffix = _showPortLabel ? $" (P{_portIndex + 1})" : "";
        ConsoleDiagramTitle.Text = isGamepadMode
            ? $"{system.Name}{portSuffix} — Gamepad / Joystick USB"
            : $"{system.Name}{portSuffix} — Tastiera";

        ResetListenPrompt();
        _lastStatusRefreshUtc = DateTime.MinValue;
        RefreshDeviceStatusText();

        BuildControllerCanvas();
        BuildMappingList();
        UpdateVisualHighlights();
    }

    private void ResetListenPrompt()
    {
        ListenPromptText.Text = _isGamepadMode
            ? "Clicca un pulsante e muovi lo stick o premi un tasto sul joystick"
            : "Clicca un pulsante sul controller o nella lista per rimapparlo";
        ListenPromptText.Foreground = new SolidColorBrush(Color.FromRgb(142, 147, 158));
    }

    private bool TryGetActiveXInputState(out XInputReader.XInputState xpad, out uint activeSlot)
    {
        uint preferred = (uint)Math.Clamp(_portIndex, 0, 3);
        if (XInputReader.TryGetState(preferred, out xpad))
        {
            activeSlot = preferred;
            return true;
        }
        for (uint slot = 0; slot < 4; slot++)
        {
            if (slot == preferred) continue;
            if (XInputReader.TryGetState(slot, out xpad))
            {
                activeSlot = slot;
                return true;
            }
        }
        xpad = default;
        activeSlot = preferred;
        return false;
    }

    private void RefreshDeviceStatusText(bool usbOk = false, UsbJoystickReader.UsbJoystickState usbState = default, bool xpadOk = false, uint xpadSlot = 0)
    {
        if (!usbOk && !xpadOk)
        {
            usbOk = UsbJoystickReader.TryGetPrimaryState(out usbState);
            xpadOk = TryGetActiveXInputState(out _, out xpadSlot);
        }

        if (usbOk && xpadOk)
        {
            GamepadStatusText.Text = $"● Joystick USB ({usbState.Name}) + Xbox/XInput #{xpadSlot + 1} attivi";
            GamepadStatusText.Foreground = new SolidColorBrush(Color.FromRgb(76, 195, 138));
        }
        else if (usbOk)
        {
            GamepadStatusText.Text = $"● Joystick USB rilevato: {usbState.Name} ({usbState.ButtonCount} tasti)";
            GamepadStatusText.Foreground = new SolidColorBrush(Color.FromRgb(76, 195, 138));
        }
        else if (xpadOk)
        {
            GamepadStatusText.Text = $"● Controller Xbox/XInput #{xpadSlot + 1} rilevato e attivo (Plug & Play)";
            GamepadStatusText.Foreground = new SolidColorBrush(Color.FromRgb(76, 195, 138));
        }
        else
        {
            GamepadStatusText.Text = "○ Nessun gamepad o joystick USB collegato";
            GamepadStatusText.Foreground = new SolidColorBrush(Color.FromRgb(142, 147, 158));
        }
    }

    private string GetCurrentBindingLabel(RetroButton btn)
    {
        if (_isGamepadMode)
        {
            return _profile.GamepadMap.TryGetValue(btn, out var padTok)
                ? UsbJoystickReader.FormatBindingLabel(padTok)
                : "—";
        }
        return _profile.KeyboardMap.TryGetValue(btn, out Key k) ? k.ToString() : "—";
    }

    private string GetDisplayButtonName(RetroButton btn) =>
        _buttonLabels.TryGetValue(btn, out var lbl) ? lbl : btn.ToString();

    private void BuildControllerCanvas()
    {
        ControllerCanvas.Children.Clear();
        _diagramHotspots.Clear();

        double w = _layout.Width > 0 ? _layout.Width : 500;
        double h = _layout.Height > 0 ? _layout.Height : 500;
        ControllerCanvas.Width = w;
        ControllerCanvas.Height = h;

        var bmp = ControllerLayoutStore.LoadControllerImage(_system.Id);
        if (bmp != null)
        {
            var img = new Image
            {
                Width = w,
                Height = h,
                Source = bmp,
                Stretch = Stretch.Uniform,
                IsHitTestVisible = false
            };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            ControllerCanvas.Children.Add(img);
        }

        foreach (var spot in _layout.Buttons)
        {
            if (!spot.HasHotspot) continue;
            var retro = spot.RetroButton;
            double spotSz = (uint)retro >= 16 ? 20.0 : HotspotSize;
            double half = spotSz / 2.0;

            var hotspot = new Border
            {
                Width = spotSz,
                Height = spotSz,
                CornerRadius = new CornerRadius(half),
                Cursor = Cursors.Hand,
                ToolTip = $"{spot.Label}: {GetCurrentBindingLabel(retro)}"
            };

            Canvas.SetLeft(hotspot, spot.X - half);
            Canvas.SetTop(hotspot, spot.Y - half);

            hotspot.MouseEnter += (_, _) =>
            {
                _hoveredButton = retro;
                UpdateVisualHighlights();
            };
            hotspot.MouseLeave += (_, _) =>
            {
                if (_hoveredButton == retro) _hoveredButton = null;
                UpdateVisualHighlights();
            };
            hotspot.MouseLeftButtonDown += (_, _) => BeginListening(retro);

            ApplyHotspotStyle(hotspot, HotspotVisualState.Idle);
            ControllerCanvas.Children.Add(hotspot);
            _diagramHotspots[retro] = (hotspot, spot);
        }
    }

    private void BuildMappingList()
    {
        MappingListPanel.Children.Clear();
        _listButtons.Clear();

        foreach (var spot in _layout.Buttons)
        {
            var btn = spot.RetroButton;

            var rowBorder = new Border
            {
                Background = Brushes.Transparent,
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(4, 2, 2, 2),
                Margin = new Thickness(0, 1, 0, 1)
            };

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(112) });

            var tb = new TextBlock
            {
                Text = spot.Label,
                VerticalAlignment = VerticalAlignment.Center,
                FontSize = 12,
                Foreground = new SolidColorBrush(Color.FromRgb(205, 210, 222))
            };

            var mapBtn = new Button
            {
                Focusable = false,
                Content = GetCurrentBindingLabel(btn),
                Style = (Style)FindResource("ToolbarButtonStyle"),
                Padding = new Thickness(6, 4, 6, 4),
                Tag = btn
            };
            mapBtn.Click += (_, _) => BeginListening(btn);

            rowBorder.MouseEnter += (_, _) =>
            {
                _hoveredButton = btn;
                rowBorder.Background = new SolidColorBrush(Color.FromArgb(40, 79, 160, 255));
                UpdateVisualHighlights();
            };
            rowBorder.MouseLeave += (_, _) =>
            {
                if (_hoveredButton == btn) _hoveredButton = null;
                rowBorder.Background = Brushes.Transparent;
                UpdateVisualHighlights();
            };

            Grid.SetColumn(tb, 0);
            Grid.SetColumn(mapBtn, 1);
            grid.Children.Add(tb);
            grid.Children.Add(mapBtn);
            rowBorder.Child = grid;

            MappingListPanel.Children.Add(rowBorder);
            _listButtons[btn] = mapBtn;
        }
    }

    private void BeginListening(RetroButton button)
    {
        _listeningButton = button;
        string displayName = GetDisplayButtonName(button);

        if (_isGamepadMode)
        {
            _usbBaseline = UsbJoystickReader.TryGetPrimaryState(out var usb)
                ? UsbJoystickReader.GetActiveBindingsSnapshot(in usb)
                : new HashSet<string>();
            _xpadBaseline = TryGetActiveXInputState(out var xpad, out _)
                ? XInputReader.GetActiveBindingsSnapshot(in xpad)
                : new HashSet<string>();

            ListenPromptText.Text = $"Premi un pulsante o muovi lo stick per [{displayName}] (ESC per annullare)...";
        }
        else
        {
            ListenPromptText.Text = $"Premi un tasto sulla tastiera per [{displayName}] (ESC per annullare)...";
        }

        ListenPromptText.Foreground = new SolidColorBrush(Color.FromRgb(64, 156, 255));
        UpdateVisualHighlights();
        Focus();
        Keyboard.Focus(this);
    }

    private void PollTimer_Tick(object? sender, EventArgs e)
    {
        bool usbOk = UsbJoystickReader.TryGetPrimaryState(out var usb);
        bool xpadOk = TryGetActiveXInputState(out var xpad, out uint xpadSlot);

        if ((DateTime.UtcNow - _lastStatusRefreshUtc).TotalSeconds >= 1.0)
        {
            _lastStatusRefreshUtc = DateTime.UtcNow;
            RefreshDeviceStatusText(usbOk, usb, xpadOk, xpadSlot);
        }

        if (!_isGamepadMode) return;

        if (_listeningButton.HasValue)
        {
            string? detected = null;
            if (usbOk)
                detected = UsbJoystickReader.DetectFirstNewBinding(in usb, _usbBaseline);
            if (detected == null && xpadOk)
                detected = XInputReader.DetectFirstNewBinding(in xpad, _xpadBaseline);

            if (detected != null)
            {
                var target = _listeningButton.Value;
                bool targetIsStick = target is RetroButton.LStickUp or RetroButton.LStickDown or RetroButton.LStickLeft or RetroButton.LStickRight
                                           or RetroButton.RStickUp or RetroButton.RStickDown or RetroButton.RStickLeft or RetroButton.RStickRight;
                // Clear conflicting duplicate bindings on other non-stick buttons (e.g. hidden L/R on Amiga
                // colliding with newly assigned Fuoco 1 / Fuoco 2 on USB arcade encoders).
                if (!targetIsStick)
                {
                    foreach (var otherKey in _profile.GamepadMap.Keys.ToList())
                    {
                        if (otherKey == target) continue;
                        bool otherIsStick = otherKey is RetroButton.LStickUp or RetroButton.LStickDown or RetroButton.LStickLeft or RetroButton.LStickRight
                                                     or RetroButton.RStickUp or RetroButton.RStickDown or RetroButton.RStickLeft or RetroButton.RStickRight;
                        if (!otherIsStick && string.Equals(_profile.GamepadMap[otherKey], detected, StringComparison.OrdinalIgnoreCase))
                            _profile.GamepadMap[otherKey] = "";
                    }
                }
                _profile.GamepadMap[target] = detected;
                _listeningButton = null;
                ListenPromptText.Text = $"✓ Assegnato: {UsbJoystickReader.FormatBindingLabel(detected)}";
                ListenPromptText.Foreground = new SolidColorBrush(Color.FromRgb(76, 195, 138));
                UpdateVisualHighlights();
                MappingChanged?.Invoke();
            }
            return;
        }

        // Live visual feedback on the controller artwork when pressing stick/buttons
        foreach (var kv in _diagramHotspots)
        {
            bool pressed = false;
            _profile.GamepadMap.TryGetValue(kv.Key, out var binding);
            if (usbOk && !string.IsNullOrEmpty(binding) && UsbJoystickReader.IsBindingActive(in usb, binding))
                pressed = true;
            else if (xpadOk)
            {
                pressed = !string.IsNullOrEmpty(binding) && binding.StartsWith("XPad", StringComparison.Ordinal)
                    ? XInputReader.IsBindingActive(in xpad, binding)
                    : ((uint)kv.Key < 16 && XInputReader.IsButtonPressed(in xpad, kv.Key));
            }

            var state = pressed
                ? HotspotVisualState.LivePressed
                : (_hoveredButton == kv.Key ? HotspotVisualState.Hovered : HotspotVisualState.Idle);
            ApplyHotspotStyle(kv.Value.Border, state);
        }
    }

    private void UserControl_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_listeningButton == null) return;

        e.Handled = true;
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;

        if (key == Key.Escape)
        {
            _listeningButton = null;
            ResetListenPrompt();
            UpdateVisualHighlights();
            return;
        }

        if (_isGamepadMode) return;

        _profile.KeyboardMap[_listeningButton.Value] = key;
        _listeningButton = null;
        ListenPromptText.Text = $"✓ Mappatura aggiornata: {key}";
        ListenPromptText.Foreground = new SolidColorBrush(Color.FromRgb(76, 195, 138));
        UpdateVisualHighlights();
        MappingChanged?.Invoke();
    }

    private static void ApplyHotspotStyle(Border border, HotspotVisualState state)
    {
        switch (state)
        {
            case HotspotVisualState.Listening:
                border.Background = new SolidColorBrush(Color.FromArgb(140, 30, 120, 240));
                border.BorderBrush = new SolidColorBrush(Color.FromRgb(90, 175, 255));
                border.BorderThickness = new Thickness(2.5);
                break;
            case HotspotVisualState.LivePressed:
                border.Background = new SolidColorBrush(Color.FromArgb(135, 76, 195, 138));
                border.BorderBrush = new SolidColorBrush(Color.FromRgb(110, 230, 165));
                border.BorderThickness = new Thickness(2.5);
                break;
            case HotspotVisualState.Hovered:
                border.Background = new SolidColorBrush(Color.FromArgb(95, 79, 160, 255));
                border.BorderBrush = new SolidColorBrush(Color.FromRgb(120, 190, 255));
                border.BorderThickness = new Thickness(2.0);
                break;
            default:
                border.Background = new SolidColorBrush(Color.FromArgb(32, 30, 120, 240));
                border.BorderBrush = new SolidColorBrush(Color.FromArgb(130, 165, 190, 230));
                border.BorderThickness = new Thickness(1.25);
                break;
        }
    }

    private void UpdateVisualHighlights()
    {
        foreach (var kv in _diagramHotspots)
        {
            kv.Value.Border.ToolTip = $"{kv.Value.Spot.Label}: {GetCurrentBindingLabel(kv.Key)}";
            var state = (_listeningButton == kv.Key)
                ? HotspotVisualState.Listening
                : (_hoveredButton == kv.Key ? HotspotVisualState.Hovered : HotspotVisualState.Idle);
            ApplyHotspotStyle(kv.Value.Border, state);
        }

        foreach (var kv in _listButtons)
        {
            bool active = _listeningButton.HasValue && _listeningButton.Value == kv.Key;
            if (active)
            {
                kv.Value.Content = _isGamepadMode ? "Muovi / Premi..." : "Premi tasto...";
                kv.Value.Background = new SolidColorBrush(Color.FromRgb(30, 120, 240));
            }
            else
            {
                kv.Value.Content = GetCurrentBindingLabel(kv.Key);
                kv.Value.ClearValue(BackgroundProperty);
            }
        }
    }

    private void ResetDefaults_Click(object sender, RoutedEventArgs e)
    {
        if (_isGamepadMode)
            _profile.GamepadMap = InputMappingProfile.DefaultGamepadMapFor(_system.Id);
        else
            _profile.KeyboardMap = InputMappingProfile.DefaultKeyboardMap();

        _listeningButton = null;
        ResetListenPrompt();
        BuildMappingList();
        UpdateVisualHighlights();
        MappingChanged?.Invoke();
    }
}
