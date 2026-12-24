using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using System.Text;
using System.Threading;
using System.Windows.Input;
using NAudio.Wave;
using OpenEmuWin.Models;

namespace OpenEmuWin.Core;

public sealed class LibretroHost : IDisposable
{
    [DllImport("winmm.dll")]
    private static extern uint timeBeginPeriod(uint uPeriod);

    [DllImport("winmm.dll")]
    private static extern uint timeEndPeriod(uint uPeriod);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    private IntPtr _dllHandle = IntPtr.Zero;
    private bool _gameLoaded;

    // Exported core functions
    private LibretroNative.RetroVoidDelegate? _retroInit;
    private LibretroNative.RetroVoidDelegate? _retroDeinit;
    private LibretroNative.RetroVoidDelegate? _retroRun;
    private LibretroNative.RetroVoidDelegate? _retroReset;
    private LibretroNative.RetroVoidDelegate? _retroUnloadGame;
    private LibretroNative.RetroGetSystemInfoDelegate? _retroGetSystemInfo;
    private LibretroNative.RetroGetSystemAvInfoDelegate? _retroGetSystemAvInfo;
    private LibretroNative.RetroLoadGameDelegate? _retroLoadGame;
    private LibretroNative.RetroLoadGamePtrDelegate? _retroLoadGamePtr;
    private LibretroNative.RetroSerializeSizeDelegate? _retroSerializeSize;
    private LibretroNative.RetroSerializeDelegate? _retroSerialize;
    private LibretroNative.RetroUnserializeDelegate? _retroUnserialize;
    private LibretroNative.RetroGetMemoryDataDelegate? _retroGetMemoryData;
    private LibretroNative.RetroGetMemorySizeDelegate? _retroGetMemorySize;
    private LibretroNative.RetroSetControllerPortDeviceDelegate? _retroSetControllerPortDevice;

    private string _sramPath = "";
    private IReadOnlyDictionary<string, string>? _coreOptions;

    // Video & reusable native pull buffers (allocated cleanly on CoreThread outside libco fibers)
    // 4-slot lock-free-copy ring shared safely between emu producer, UI reader, and TATE rotator.
    private readonly byte[][] _outputRing = new byte[4][]
    {
        Array.Empty<byte>(),
        Array.Empty<byte>(),
        Array.Empty<byte>(),
        Array.Empty<byte>()
    };
    private readonly object _ringLock = new();
    private int _writingSlot;
    private int _latestSlot = -1;
    private int _readingSlot = -1;
    private int _latestWidth;
    private int _latestHeight;
    private long _latestSeq;
    private long _consumedSeq;

    private byte[] _prevFrameBgra = Array.Empty<byte>();
    private byte[] _staticBackdropBgra = Array.Empty<byte>();
    private byte[] _rotatedBackdropBgra = Array.Empty<byte>();
    private readonly byte[] _audioDrainBuf = new byte[131072];
    private readonly byte[] _messageBuf = new byte[512];
    private volatile bool _vectorPersistence;
    private volatile int _vectorDecay256 = 174;
    private volatile bool _separateStaticBackdrop;
    private bool _backdropDetectionDecided;
    private int _backdropFrameBytes;
    private int _backdropProbeFrames;
    private readonly uint[] _backdropProbeMin = new uint[256];
    private volatile bool _hasStaticBackdrop;
    private int _backdropLearnFrames;
    private int _backdropLastEmittedFrame = -100;
    private int _frameWidth;
    private int _frameHeight;
    private int _outputWidth;
    private int _outputHeight;
    private volatile int _rotation;
    private readonly object _frameLock = new();

    // Audio state
    private WaveOutEvent? _waveOut;
    private BufferedWaveProvider? _waveProvider;
    private float _volume = 0.85f;
    private bool _muted;
    private volatile bool _crtAudioFilter;
    private float _hpL, _hpR, _hpPrevInL, _hpPrevInR, _lpL, _lpR;

    public void SetCrtAudioFilter(bool enabled) => _crtAudioFilter = enabled;

    // Input state
    public const uint RetroKeyTab = 9;
    public const uint RetroKeyF2 = 283;

    private readonly ConcurrentDictionary<Key, bool> _pressedKeys = new();
    private readonly ConcurrentQueue<(uint KeyCode, bool IsDown, int HoldFrames, ushort Modifiers)> _pendingKbEvents = new();
    private readonly Dictionary<uint, int> _activeRetroKeyPulses = new();
    private readonly int[] _activeButtonPulseFrames = new int[16];
    private readonly object _pulseLock = new();
    private volatile bool _clearKeyboardRequested;
    private const int MaxInputPorts = 4;
    private readonly InputMappingProfile[] _portProfiles = { new(), new(), new(), new() };
    private readonly string[] _portDevices = { "auto", "auto", "auto", "auto" };
    private volatile bool _inputEnabled = true;
    private IntPtr _ownerHwnd = IntPtr.Zero;
    private readonly XInputReader.XInputState[] _xinputStates = new XInputReader.XInputState[4];
    private readonly bool[] _xinputConnected = new bool[4];
    private readonly List<uint> _usbDeviceIds = new();
    private readonly Dictionary<uint, UsbJoystickReader.UsbJoystickState> _usbStates = new();
    private int _deviceProbeCounter;

    public RawMouseInput? RawMouse { get; set; }
    public bool TrackballEnabled { get; set; }
    public double TrackballSensitivity { get; set; } = 1.0;
    public bool AnalogFlightMode { get; set; }
    public bool InvertAnalogY { get; set; }
    public bool MouseClickFire { get; set; } = true;
    public double AnalogGain { get; set; } = 1.0;
    /// <summary>Custom radial deadzone [0.0..0.30] for Port 0 analog stick, or negative for automatic default.</summary>
    public double AnalogDeadzone { get; set; } = -1.0;
    /// <summary>Initial response / anti-deadzone [0.0..0.30] on Port 0 to bypass game/MAME internal center deadzones.</summary>
    public double AnalogAntiDeadzone { get; set; } = 0.0;
    public double AnalogTrimX { get; set; } = 0.0;
    public double AnalogTrimY { get; set; } = 0.0;
    public int AnalogZeroOffsetX { get; set; } = 0;
    public int AnalogZeroOffsetY { get; set; } = 0;

    private volatile int _lastPort0RawX;
    private volatile int _lastPort0RawY;
    private volatile bool _hasPort0RawStick;

    /// <summary>
    /// Captures the current resting physical stick position (USB HOTAS or XInput) as the new hardware center (0, 0).
    /// Works both while playing and while paused.
    /// </summary>
    public (int zeroX, int zeroY, bool detected) CaptureAnalogZeroCenter()
    {
        if (UsbJoystickReader.TryGetPrimaryState(out var usbSt))
        {
            var (rx, ry) = UsbJoystickReader.GetRawLeftStick(in usbSt);
            AnalogZeroOffsetX = rx;
            AnalogZeroOffsetY = ry;
            return (rx, ry, true);
        }
        if (XInputReader.TryGetState(0, out var xSt))
        {
            int rx = xSt.Gamepad.sThumbLX;
            int ry = xSt.Gamepad.sThumbLY;
            AnalogZeroOffsetX = rx;
            AnalogZeroOffsetY = ry;
            return (rx, ry, true);
        }
        if (_hasPort0RawStick)
        {
            AnalogZeroOffsetX = _lastPort0RawX;
            AnalogZeroOffsetY = _lastPort0RawY;
            return (_lastPort0RawX, _lastPort0RawY, true);
        }
        return (0, 0, false);
    }

    public string ActiveCoreDllName { get; private set; } = "";
    public bool EnableArcadeKeyboardNavigation { get; set; }
    public bool PcKeyboardMode { get; set; }

    // Emulation loop & single-thread core ownership state
    private Thread? _emuThread;
    private int _coreThreadId;
    private readonly ConcurrentQueue<(Action Work, ManualResetEventSlim Done)> _coreCommands = new();
    private readonly AutoResetEvent _cmdSignal = new(false);
    private volatile bool _running;
    private volatile bool _paused;
    private volatile bool _fastForward;
    private double _targetFps = 60.0;
    public double? TargetFpsOverride { get; set; }
    private double _sampleRate = 44100.0;
    private VideoFilterMode _videoFilter = VideoFilterMode.NearestPixel;

    public bool IsRunning => _running;
    public bool IsPaused => _paused;
    public bool IsFastForward => _fastForward;
    public int FrameWidth => _frameWidth;
    public int FrameHeight => _frameHeight;
    public double AspectRatio { get; private set; } = 4.0 / 3.0;
    public double CurrentFps { get; private set; }

    public event Action? VideoFrameAvailable;
    public event Action<byte[]?, int, int>? StaticBackdropUpdated;
    public event Action<string>? CoreMessage;

    private int FindFreeRingSlotLocked(int exclude = -1)
    {
        for (int i = 0; i < _outputRing.Length; i++)
        {
            if (i != _latestSlot && i != _readingSlot && i != exclude)
                return i;
        }
        return (_writingSlot + 1) & 3;
    }

    public bool TryAcquireDisplayFrame(out byte[]? buffer, out int width, out int height)
    {
        lock (_ringLock)
        {
            if (_latestSlot < 0 || _latestSeq == _consumedSeq)
            {
                buffer = null;
                width = 0;
                height = 0;
                return false;
            }
            _readingSlot = _latestSlot;
            _consumedSeq = _latestSeq;
            buffer = _outputRing[_readingSlot];
            width = _latestWidth;
            height = _latestHeight;
            return buffer.Length >= width * height * 4 && width > 0 && height > 0;
        }
    }

    public void ReleaseDisplayFrame()
    {
        lock (_ringLock)
        {
            _readingSlot = -1;
        }
    }

    public bool HasStaticBackdrop => _hasStaticBackdrop;

    public void SetSeparateStaticBackdrop(bool enabled)
    {
        bool wasActive = _hasStaticBackdrop;
        _separateStaticBackdrop = enabled;
        if (!enabled)
        {
            lock (_frameLock)
            {
                _backdropDetectionDecided = false;
                _backdropFrameBytes = 0;
                _backdropProbeFrames = 0;
                _hasStaticBackdrop = false;
                _backdropLearnFrames = 0;
                _backdropLastEmittedFrame = -100;
                _staticBackdropBgra = Array.Empty<byte>();
                _rotatedBackdropBgra = Array.Empty<byte>();
            }
            if (wasActive)
                StaticBackdropUpdated?.Invoke(null, 0, 0);
        }
    }

    public void SetInputProfile(InputMappingProfile profile) => _portProfiles[0] = profile;

    public void SetInputConfiguration(InputMappingProfile[] profiles, string[] portDevices)
    {
        for (int i = 0; i < MaxInputPorts; i++)
        {
            if (i < profiles.Length && profiles[i] != null)
                _portProfiles[i] = profiles[i];
            if (i < portDevices.Length && !string.IsNullOrWhiteSpace(portDevices[i]))
                _portDevices[i] = portDevices[i];
        }
    }

    public void SetControllerPortDevice(uint port, uint device)
    {
        if (!_running || _retroSetControllerPortDevice == null) return;
        RunOnCoreThread(() => _retroSetControllerPortDevice?.Invoke(port, device));
    }

    public uint GetLedSnapshot(int[] statesOut)
    {
        if (!_running) return 0;
        uint mask = LibretroShimLoader.GetLedSeenMask();
        int len = Math.Min(statesOut.Length, 16);
        for (int i = 0; i < len; i++)
            statesOut[i] = LibretroShimLoader.GetLedState(i);
        return mask;
    }

    public sealed record DiskStatus(bool HasControl, bool IsEjected, uint Count, uint CurrentIndex, List<string> Labels);

    public DiskStatus GetDiskStatus()
    {
        if (!_running) return new DiskStatus(false, false, 0, 0, new());
        DiskStatus result = new(false, false, 0, 0, new());
        RunOnCoreThread(() =>
        {
            if (LibretroShimLoader.DiskHasControl() == 0) return;
            bool ejected = LibretroShimLoader.DiskGetEjectState() != 0;
            uint count = LibretroShimLoader.DiskGetNumImages();
            uint cur = LibretroShimLoader.DiskGetImageIndex();
            var labels = new List<string>((int)Math.Min(count, 64));
            IntPtr buf = Marshal.AllocHGlobal(512);
            try
            {
                for (uint i = 0; i < count && i < 64; i++)
                {
                    string lbl = "";
                    if (LibretroShimLoader.DiskGetImageLabel(i, buf, 512) != 0)
                    {
                        lbl = Marshal.PtrToStringUTF8(buf) ?? "";
                        if (lbl.Contains('\\') || lbl.Contains('/'))
                            lbl = Path.GetFileName(lbl);
                    }
                    labels.Add(string.IsNullOrWhiteSpace(lbl) ? $"Disco {i + 1}" : lbl);
                }
            }
            finally
            {
                Marshal.FreeHGlobal(buf);
            }
            result = new DiskStatus(true, ejected, count, cur, labels);
        });
        return result;
    }

    public bool SetDiskEjected(bool ejected)
    {
        if (!_running) return false;
        bool ok = false;
        RunOnCoreThread(() =>
        {
            if (LibretroShimLoader.DiskHasControl() != 0)
                ok = LibretroShimLoader.DiskSetEjectState(ejected ? 1 : 0) != 0;
        });
        return ok;
    }

    public bool SwitchDisk(uint index)
    {
        if (!_running) return false;
        bool ok = false;
        RunOnCoreThread(() =>
        {
            if (LibretroShimLoader.DiskHasControl() == 0) return;
            bool wasEjected = LibretroShimLoader.DiskGetEjectState() != 0;
            if (!wasEjected)
                LibretroShimLoader.DiskSetEjectState(1);
            ok = LibretroShimLoader.DiskSetImageIndex(index) != 0;
            LibretroShimLoader.DiskSetEjectState(0);
        });
        return ok;
    }

    public bool InsertDiskFile(string filePath)
    {
        if (!_running || string.IsNullOrWhiteSpace(filePath)) return false;
        bool ok = false;
        RunOnCoreThread(() =>
        {
            if (LibretroShimLoader.DiskHasControl() == 0) return;
            bool wasEjected = LibretroShimLoader.DiskGetEjectState() != 0;
            if (!wasEjected)
                LibretroShimLoader.DiskSetEjectState(1);

            uint count = LibretroShimLoader.DiskGetNumImages();
            uint targetIdx;
            if (count == 0)
            {
                if (LibretroShimLoader.DiskAddImageIndex() == 0) return;
                targetIdx = 0;
            }
            else
            {
                targetIdx = LibretroShimLoader.DiskGetImageIndex();
                if (targetIdx >= count) targetIdx = 0;
            }

            IntPtr pathPtr = Marshal.StringToCoTaskMemUTF8(filePath);
            try
            {
                if (LibretroShimLoader.DiskReplaceImageIndex(targetIdx, pathPtr) != 0)
                {
                    LibretroShimLoader.DiskSetImageIndex(targetIdx);
                    ok = LibretroShimLoader.DiskSetEjectState(0) != 0 || true;
                }
            }
            finally
            {
                Marshal.FreeCoTaskMem(pathPtr);
            }
        });
        return ok;
    }
    public void SetVideoFilter(VideoFilterMode mode) => _videoFilter = mode;

    public void SetVectorPersistence(bool enabled, double persistenceAmount = 0.68)
    {
        _vectorDecay256 = (int)Math.Round(Math.Clamp(persistenceAmount, 0.0, 0.90) * 256.0);
        _vectorPersistence = enabled && _vectorDecay256 > 2;
        if (!_vectorPersistence)
        {
            lock (_frameLock)
                _prevFrameBgra = Array.Empty<byte>();
        }
    }

    public bool IsInputEnabled => _inputEnabled;

    public void SetInputEnabled(bool enabled)
    {
        _inputEnabled = enabled;
        if (!enabled)
            _pressedKeys.Clear();
    }

    public void SetOwnerWindowHandle(IntPtr hwnd) => Volatile.Write(ref _ownerHwnd, hwnd);

    internal bool IsInputActiveNow()
    {
        if (!_inputEnabled)
            return false;

        IntPtr owner = Volatile.Read(ref _ownerHwnd);
        if (owner != IntPtr.Zero && GetForegroundWindow() != owner)
            return false;

        return true;
    }

    public void SetKeyState(Key key, bool isDown, ModifierKeys modifiers = ModifierKeys.None)
    {
        if (!_inputEnabled && isDown)
            return;
        _pressedKeys[key] = isDown;

        if (PcKeyboardMode && MapPcKeyToRetroKey(key) is uint pcRetroKey)
        {
            ushort mods = 0;
            if ((modifiers & ModifierKeys.Shift) != 0) mods |= 0x01;
            if ((modifiers & ModifierKeys.Control) != 0) mods |= 0x02;
            if ((modifiers & ModifierKeys.Alt) != 0) mods |= 0x04;
            _pendingKbEvents.Enqueue((pcRetroKey, isDown, 0, mods));
        }
        else if (EnableArcadeKeyboardNavigation && MapArcadeNavKey(key) is uint retroKey)
        {
            _pendingKbEvents.Enqueue((retroKey, isDown, 0, 0));
        }
    }

    public void PulseRetroKey(uint retroKeyCode, int holdFrames = 6)
    {
        if (!_running) return;
        _pendingKbEvents.Enqueue((retroKeyCode, true, Math.Max(1, holdFrames), 0));
    }

    public void PulseRetroButton(RetroButton button, int holdFrames = 8)
    {
        if (!_running) return;
        lock (_pulseLock)
            _activeButtonPulseFrames[(int)button] = Math.Max(1, holdFrames);
    }

    private static uint? MapArcadeNavKey(Key key) => key switch
    {
        Key.Up => 273,
        Key.Down => 274,
        Key.Right => 275,
        Key.Left => 276,
        Key.Enter or Key.Return => 13,
        Key.Back => 8,
        Key.Delete => 127,
        _ => null
    };

    private static uint? MapPcKeyToRetroKey(Key key) => key switch
    {
        >= Key.A and <= Key.Z => (uint)('a' + (key - Key.A)),
        >= Key.D0 and <= Key.D9 => (uint)('0' + (key - Key.D0)),
        >= Key.NumPad0 and <= Key.NumPad9 => (uint)(256 + (key - Key.NumPad0)),
        >= Key.F1 and <= Key.F12 => (uint)(282 + (key - Key.F1)),
        Key.Space => 32,
        Key.Enter or Key.Return => 13,
        Key.Escape => 27,
        Key.Back => 8,
        Key.Tab => 9,
        Key.Delete => 127,
        Key.Insert => 277,
        Key.Home => 278,
        Key.End => 279,
        Key.PageUp => 280,
        Key.PageDown => 281,
        Key.Up => 273,
        Key.Down => 274,
        Key.Right => 275,
        Key.Left => 276,
        Key.LeftShift => 304,
        Key.RightShift => 303,
        Key.LeftCtrl => 306,
        Key.RightCtrl => 305,
        Key.LeftAlt => 308,
        Key.RightAlt => 307,
        Key.CapsLock => 301,
        Key.OemMinus => 45,
        Key.OemPlus => 61,
        Key.OemOpenBrackets => 91,
        Key.OemCloseBrackets => 93,
        Key.OemPipe => 92,
        Key.OemSemicolon => 59,
        Key.OemQuotes => 39,
        Key.OemComma => 44,
        Key.OemPeriod => 46,
        Key.OemQuestion => 47,
        Key.OemTilde => 96,
        Key.Multiply => 268,
        Key.Divide => 267,
        Key.Subtract => 269,
        Key.Add => 270,
        Key.Decimal => 266,
        _ => null
    };

    public void ClearKeys()
    {
        _pressedKeys.Clear();
        while (_pendingKbEvents.TryDequeue(out _)) { }
        lock (_pulseLock)
            Array.Clear(_activeButtonPulseFrames, 0, _activeButtonPulseFrames.Length);
        _clearKeyboardRequested = true;
    }

    private unsafe void ApplyCrtTvAudioFilter(byte[] buf, int byteCount, double sampleRate)
    {
        int samplePairs = byteCount >> 2;
        if (samplePairs <= 0) return;

        float dt = 1.0f / (float)sampleRate;
        const float rcHp = 1.0f / (2.0f * MathF.PI * 140.0f);
        const float rcLp = 1.0f / (2.0f * MathF.PI * 4600.0f);
        float alphaHp = rcHp / (rcHp + dt);
        float alphaLp = dt / (rcLp + dt);

        fixed (byte* p = buf)
        {
            short* s = (short*)p;
            for (int i = 0; i < samplePairs; i++)
            {
                float inL = s[i * 2];
                float inR = s[i * 2 + 1];

                _hpL = alphaHp * (_hpL + inL - _hpPrevInL);
                _hpR = alphaHp * (_hpR + inR - _hpPrevInR);
                _hpPrevInL = inL;
                _hpPrevInR = inR;

                _lpL += alphaLp * (_hpL - _lpL);
                _lpR += alphaLp * (_hpR - _lpR);

                float mid = (_lpL + _lpR) * 0.5f;
                float outL = (_lpL * 0.80f + mid * 0.20f) * 1.08f;
                float outR = (_lpR * 0.80f + mid * 0.20f) * 1.08f;

                s[i * 2] = (short)Math.Clamp((int)MathF.Round(outL), -32768, 32767);
                s[i * 2 + 1] = (short)Math.Clamp((int)MathF.Round(outR), -32768, 32767);
            }
        }
    }

    public void SetVolume(double volume)
    {
        _volume = (float)Math.Clamp(volume, 0.0, 1.0);
        if (_waveOut != null)
            _waveOut.Volume = _muted ? 0f : _volume;
    }

    public void SetMuted(bool muted)
    {
        _muted = muted;
        if (_waveOut != null)
            _waveOut.Volume = _muted ? 0f : _volume;
    }

    public void SetPaused(bool paused)
    {
        _paused = paused;
        _cmdSignal.Set();
    }

    public void SetFastForward(bool enabled) => _fastForward = enabled;

    private bool RunOnCoreThread(Action work)
    {
        if (Environment.CurrentManagedThreadId == _coreThreadId && _coreThreadId != 0)
        {
            work();
            return true;
        }

        var thread = _emuThread;
        if (!_running || thread == null || !thread.IsAlive)
            return false;

        using var done = new ManualResetEventSlim(false);
        _coreCommands.Enqueue((work, done));
        _cmdSignal.Set();

        while (!done.Wait(50))
        {
            if (!_running || !thread.IsAlive)
            {
                done.Wait(500);
                return false;
            }
        }
        return true;
    }

    private void DrainPendingCommands()
    {
        while (_coreCommands.TryDequeue(out var cmd))
        {
            try { cmd.Work(); } catch { }
            finally { cmd.Done.Set(); }
        }
    }

    public void LoadAndStart(
        string coreDllPath,
        string romPath,
        string systemDir,
        string saveDir,
        string sramPath,
        InputMappingProfile inputProfile,
        double volume,
        VideoFilterMode filterMode,
        IReadOnlyDictionary<string, string>? coreOptions = null)
    {
        Stop();
        while (_coreCommands.TryDequeue(out var leftover))
            leftover.Done.Set();

        _coreOptions = coreOptions;
        ActiveCoreDllName = Path.GetFileName(coreDllPath);
        while (_pendingKbEvents.TryDequeue(out _)) { }
        _activeRetroKeyPulses.Clear();
        lock (_pulseLock)
            Array.Clear(_activeButtonPulseFrames, 0, _activeButtonPulseFrames.Length);
        _clearKeyboardRequested = false;
        Directory.CreateDirectory(systemDir);
        Directory.CreateDirectory(saveDir);
        Directory.CreateDirectory(Path.GetDirectoryName(sramPath)!);

        _portProfiles[0] = inputProfile;
        _volume = (float)Math.Clamp(volume, 0.0, 1.0);
        _videoFilter = filterMode;
        _sramPath = sramPath;
        _rotation = 0;
        _gameLoaded = false;
        _paused = false;
        _fastForward = false;

        using var initDone = new ManualResetEventSlim(false);
        Exception? initError = null;

        _emuThread = new Thread(() =>
        {
            CoreThreadMain(coreDllPath, romPath, systemDir, saveDir, initDone, ref initError);
        }, maxStackSize: 8 * 1024 * 1024)
        {
            IsBackground = true,
            Name = "OpenEmuWin-CoreThread",
            Priority = ThreadPriority.AboveNormal
        };
        _emuThread.Start();

        initDone.Wait();
        if (initError != null)
        {
            Stop();
            ExceptionDispatchInfo.Capture(initError).Throw();
        }
    }

    private void CoreThreadMain(
        string coreDllPath,
        string romPath,
        string systemDir,
        string saveDir,
        ManualResetEventSlim initDone,
        ref Exception? initError)
    {
        _coreThreadId = Environment.CurrentManagedThreadId;
        try
        {
            LibretroShimLoader.EnsureLoaded();
            ResetNativeShim(systemDir, saveDir, coreDllPath, _coreOptions);

            _dllHandle = NativeLibrary.Load(coreDllPath);

            var setEnv = GetFunc<LibretroNative.RetroSetCallbackPtrDelegate>("retro_set_environment");
            var setVideo = GetFunc<LibretroNative.RetroSetCallbackPtrDelegate>("retro_set_video_refresh");
            var setAudioSample = GetFunc<LibretroNative.RetroSetCallbackPtrDelegate>("retro_set_audio_sample");
            var setAudioBatch = GetFunc<LibretroNative.RetroSetCallbackPtrDelegate>("retro_set_audio_sample_batch");
            var setInputPoll = GetFunc<LibretroNative.RetroSetCallbackPtrDelegate>("retro_set_input_poll");
            var setInputState = GetFunc<LibretroNative.RetroSetCallbackPtrDelegate>("retro_set_input_state");

            _retroInit = GetFunc<LibretroNative.RetroVoidDelegate>("retro_init");
            _retroDeinit = GetFunc<LibretroNative.RetroVoidDelegate>("retro_deinit");
            _retroRun = GetFunc<LibretroNative.RetroVoidDelegate>("retro_run");
            _retroReset = GetFunc<LibretroNative.RetroVoidDelegate>("retro_reset");
            _retroUnloadGame = GetFunc<LibretroNative.RetroVoidDelegate>("retro_unload_game");
            _retroGetSystemInfo = GetFunc<LibretroNative.RetroGetSystemInfoDelegate>("retro_get_system_info");
            _retroGetSystemAvInfo = GetFunc<LibretroNative.RetroGetSystemAvInfoDelegate>("retro_get_system_av_info");
            _retroLoadGame = GetFunc<LibretroNative.RetroLoadGameDelegate>("retro_load_game");
            _retroLoadGamePtr = GetFunc<LibretroNative.RetroLoadGamePtrDelegate>("retro_load_game");
            _retroSerializeSize = GetFunc<LibretroNative.RetroSerializeSizeDelegate>("retro_serialize_size");
            _retroSerialize = GetFunc<LibretroNative.RetroSerializeDelegate>("retro_serialize");
            _retroUnserialize = GetFunc<LibretroNative.RetroUnserializeDelegate>("retro_unserialize");
            _retroGetMemoryData = GetFunc<LibretroNative.RetroGetMemoryDataDelegate>("retro_get_memory_data");
            _retroGetMemorySize = GetFunc<LibretroNative.RetroGetMemorySizeDelegate>("retro_get_memory_size");
            try { _retroSetControllerPortDevice = GetFunc<LibretroNative.RetroSetControllerPortDeviceDelegate>("retro_set_controller_port_device"); }
            catch { _retroSetControllerPortDevice = null; }

            // Register pure native C callbacks so NO managed code ever executes inside libco fiber stacks
            setEnv(LibretroShimLoader.GetEnvCb());
            setVideo(LibretroShimLoader.GetVideoCb());
            setAudioSample(LibretroShimLoader.GetAudioSampleCb());
            setAudioBatch(LibretroShimLoader.GetAudioBatchCb());
            setInputPoll(LibretroShimLoader.GetInputPollCb());
            setInputState(LibretroShimLoader.GetInputStateCb());

            var sysInfo = new LibretroNative.RetroSystemInfo();
            _retroGetSystemInfo(ref sysInfo);

            _retroInit();

            if (string.IsNullOrWhiteSpace(romPath))
            {
                if (LibretroShimLoader.SupportsNoGame() == 0)
                    throw new InvalidOperationException("Questo core richiede un file gioco/disco per avviarsi.");
                if (!_retroLoadGamePtr(IntPtr.Zero))
                    throw new InvalidOperationException("Il core non è riuscito ad avviarsi senza disco.");
                _gameLoaded = true;
            }
            else
            {
                var gameInfo = new LibretroNative.RetroGameInfo();
                IntPtr romPathPtr = Marshal.StringToCoTaskMemUTF8(romPath);
                IntPtr romDataPtr = IntPtr.Zero;

                try
                {
                    gameInfo.Path = romPathPtr;
                    if (!sysInfo.NeedFullpath)
                    {
                        byte[] romBytes = File.ReadAllBytes(romPath);
                        romDataPtr = Marshal.AllocHGlobal(romBytes.Length);
                        Marshal.Copy(romBytes, 0, romDataPtr, romBytes.Length);
                        gameInfo.Data = romDataPtr;
                        gameInfo.Size = (UIntPtr)romBytes.Length;
                    }

                    if (!_retroLoadGame(ref gameInfo))
                        throw new InvalidOperationException("Il core non è riuscito a caricare la ROM selezionata.");
                    _gameLoaded = true;
                }
                finally
                {
                    Marshal.FreeCoTaskMem(romPathPtr);
                    if (romDataPtr != IntPtr.Zero)
                        Marshal.FreeHGlobal(romDataPtr);
                }
            }

            if (_retroSetControllerPortDevice != null)
            {
                for (uint p = 0; p < MaxInputPorts; p++)
                {
                    try { _retroSetControllerPortDevice(p, LibretroNative.RETRO_DEVICE_JOYPAD); }
                    catch { }
                }
            }

            LoadSram();

            var avInfo = new LibretroNative.RetroSystemAvInfo();
            _retroGetSystemAvInfo(ref avInfo);
            _targetFps = avInfo.Timing.Fps > 10 && avInfo.Timing.Fps < 150 ? avInfo.Timing.Fps : 60.0;
            _sampleRate = avInfo.Timing.SampleRate > 4000 ? avInfo.Timing.SampleRate : 44100.0;
            AspectRatio = avInfo.Geometry.AspectRatio > 0.1f
                ? avInfo.Geometry.AspectRatio
                : (avInfo.Geometry.BaseHeight > 0 ? (double)avInfo.Geometry.BaseWidth / avInfo.Geometry.BaseHeight : 4.0 / 3.0);

            int hwW = (int)Math.Max(avInfo.Geometry.MaxWidth, avInfo.Geometry.BaseWidth);
            int hwH = (int)Math.Max(avInfo.Geometry.MaxHeight, avInfo.Geometry.BaseHeight);
            if (hwW <= 0) hwW = 960;
            if (hwH <= 0) hwH = 544;
            if (LibretroShimLoader.HwInit(hwW, hwH) < 0)
                throw new InvalidOperationException("Impossibile inizializzare il contesto hardware OpenGL per questo core.");

            InitAudio((int)Math.Round(_sampleRate));

            _running = true;
            initDone.Set();

            PumpShimOutputs();
            EmulationLoop();
        }
        catch (Exception ex)
        {
            initError = ex;
            _running = false;
            initDone.Set();
        }
        finally
        {
            _running = false;
            while (_coreCommands.TryDequeue(out var rem))
                rem.Done.Set();
            CleanupCoreResources();
            _coreThreadId = 0;
        }
    }

    private static void ResetNativeShim(
        string systemDir,
        string saveDir,
        string coreDllPath,
        IReadOnlyDictionary<string, string>? options)
    {
        IntPtr sysPtr = Marshal.StringToCoTaskMemUTF8(systemDir);
        IntPtr savePtr = Marshal.StringToCoTaskMemUTF8(saveDir);
        IntPtr corePtr = Marshal.StringToCoTaskMemUTF8(coreDllPath);
        try
        {
            LibretroShimLoader.Reset(sysPtr, savePtr, corePtr);
        }
        finally
        {
            Marshal.FreeCoTaskMem(sysPtr);
            Marshal.FreeCoTaskMem(savePtr);
            Marshal.FreeCoTaskMem(corePtr);
        }

        if (options == null) return;
        foreach (var kv in options)
        {
            IntPtr kPtr = Marshal.StringToCoTaskMemUTF8(kv.Key);
            IntPtr vPtr = Marshal.StringToCoTaskMemUTF8(kv.Value);
            try
            {
                LibretroShimLoader.SetOption(kPtr, vPtr);
            }
            finally
            {
                Marshal.FreeCoTaskMem(kPtr);
                Marshal.FreeCoTaskMem(vPtr);
            }
        }
    }

    private void InitAudio(int sampleRate)
    {
        DisposeAudio();
        try
        {
            var format = new WaveFormat(sampleRate, 16, 2);
            _waveProvider = new BufferedWaveProvider(format)
            {
                BufferDuration = TimeSpan.FromMilliseconds(220),
                DiscardOnBufferOverflow = true
            };
            int preFillBytes = (sampleRate * 40 / 1000) * 4;
            if (preFillBytes > 0)
                _waveProvider.AddSamples(new byte[preFillBytes], 0, preFillBytes);

            _waveOut = new WaveOutEvent
            {
                DesiredLatency = 60,
                Volume = _muted ? 0f : _volume
            };
            _waveOut.Init(_waveProvider);
            _waveOut.Play();
        }
        catch
        {
            // Audio device unavailable; continue silently
        }
    }

    private void DisposeAudio()
    {
        if (_waveOut != null)
        {
            try { _waveOut.Stop(); _waveOut.Dispose(); } catch { }
            _waveOut = null;
            _waveProvider = null;
        }
    }

    private void EmulationLoop()
    {
        var sw = Stopwatch.StartNew();
        double nextFrameTime = sw.Elapsed.TotalSeconds;
        int fpsFrames = 0;
        double fpsTimer = sw.Elapsed.TotalSeconds;

        timeBeginPeriod(1);
        try
        {
            while (_running)
            {
                DrainPendingCommands();
                if (!_running) break;

                if (_paused)
                {
                    _cmdSignal.WaitOne(16);
                    nextFrameTime = sw.Elapsed.TotalSeconds;
                    continue;
                }

                PushInputSnapshot();
                _retroRun?.Invoke();
                PumpShimOutputs();

                fpsFrames++;
                double now = sw.Elapsed.TotalSeconds;
                if (now - fpsTimer >= 0.5)
                {
                    CurrentFps = fpsFrames / (now - fpsTimer);
                    fpsFrames = 0;
                    fpsTimer = now;
                }

                double baseFps = (TargetFpsOverride is double ovFps && ovFps > 10 && ovFps < 150 && _targetFps > ovFps + 10.0)
                    ? ovFps
                    : _targetFps;
                double frameDuration = 1.0 / (_fastForward ? baseFps * 2.5 : baseFps);
                nextFrameTime += frameDuration;

                double remaining = nextFrameTime - sw.Elapsed.TotalSeconds;
                if (remaining > 0.002)
                {
                    _cmdSignal.WaitOne((int)((remaining - 0.0015) * 1000));
                }
                while (_running && _coreCommands.IsEmpty && sw.Elapsed.TotalSeconds < nextFrameTime)
                {
                    Thread.SpinWait(20);
                }

                if (sw.Elapsed.TotalSeconds - nextFrameTime > 0.1)
                {
                    nextFrameTime = sw.Elapsed.TotalSeconds;
                }
            }
        }
        finally
        {
            timeEndPeriod(1);
        }
    }

    private unsafe void PushInputSnapshot()
    {
        if (_clearKeyboardRequested)
        {
            _clearKeyboardRequested = false;
            _activeRetroKeyPulses.Clear();
            LibretroShimLoader.ClearKeyboard();
        }

        if (!IsInputActiveNow())
        {
            Array.Clear(_xinputConnected, 0, _xinputConnected.Length);
            _usbStates.Clear();
            while (_pendingKbEvents.TryDequeue(out _)) { }
            if (_activeRetroKeyPulses.Count > 0)
                _activeRetroKeyPulses.Clear();
            lock (_pulseLock)
                Array.Clear(_activeButtonPulseFrames, 0, _activeButtonPulseFrames.Length);
            LibretroShimLoader.ClearKeyboard();
            for (uint p = 0; p < MaxInputPorts; p++)
            {
                LibretroShimLoader.SetInputPort(p, 0, 0, 0, 0, 0);
                LibretroShimLoader.SetMousePort(p, 0, 0, 0);
            }
            return;
        }

        // Dispatch queued keyboard pulses/navigation strictly on CoreThread
        if (_activeRetroKeyPulses.Count > 0)
        {
            var expired = new List<uint>();
            foreach (var kv in _activeRetroKeyPulses)
            {
                int next = kv.Value - 1;
                if (next <= 0)
                    expired.Add(kv.Key);
                else
                    _activeRetroKeyPulses[kv.Key] = next;
            }
            foreach (var k in expired)
            {
                _activeRetroKeyPulses.Remove(k);
                LibretroShimLoader.SendKey(k, 0, 0, 0);
            }
        }

        while (_pendingKbEvents.TryDequeue(out var ev))
        {
            if (ev.HoldFrames > 0)
            {
                LibretroShimLoader.SendKey(ev.KeyCode, 1, 0, ev.Modifiers);
                _activeRetroKeyPulses[ev.KeyCode] = ev.HoldFrames;
            }
            else
            {
                LibretroShimLoader.SendKey(ev.KeyCode, ev.IsDown ? 1 : 0, 0, ev.Modifiers);
            }
        }

        bool fullProbe = (_deviceProbeCounter++ % 60) == 0;
        for (uint u = 0; u < 4; u++)
        {
            if (_xinputConnected[u] || fullProbe)
                _xinputConnected[u] = XInputReader.TryGetState(u, out _xinputStates[u]);
        }

        if (fullProbe)
        {
            _usbDeviceIds.Clear();
            foreach (var (devId, _) in UsbJoystickReader.EnumerateConnectedDevices())
                _usbDeviceIds.Add(devId);
        }
        foreach (uint devId in _usbDeviceIds)
        {
            if (UsbJoystickReader.TryGetState(devId, out var st))
                _usbStates[devId] = st;
            else
                _usbStates.Remove(devId);
        }

        // Build ordered pool of auto-assignable physical pads (excluding explicitly pinned ones)
        var pinned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int p = 0; p < MaxInputPorts; p++)
        {
            string cfg = _portDevices[p];
            if (cfg.StartsWith("xinput:", StringComparison.OrdinalIgnoreCase) ||
                cfg.StartsWith("usb:", StringComparison.OrdinalIgnoreCase))
                pinned.Add(cfg);
        }

        var autoPool = new List<string>(8);
        for (uint u = 0; u < 4; u++)
        {
            string key = $"xinput:{u}";
            if (_xinputConnected[u] && !pinned.Contains(key)) autoPool.Add(key);
        }
        foreach (uint devId in _usbDeviceIds)
        {
            string key = $"usb:{devId}";
            if (_usbStates.ContainsKey(devId) && !pinned.Contains(key)) autoPool.Add(key);
        }

        // Consume Raw Mouse once per frame (so buttons can also map to Fire 1/2 on Port 0 when MouseClickFire is active)
        byte mouseBtns = 0;
        if (TrackballEnabled && RawMouse != null)
        {
            var (dx, dy, btns) = RawMouse.ConsumeAggregate(TrackballSensitivity);
            if (InvertAnalogY && dy != 0)
                dy = dy == short.MinValue ? short.MaxValue : (short)-dy;
            mouseBtns = btns;
            LibretroShimLoader.SetMousePort(0, dx, dy, btns);
        }
        else
        {
            LibretroShimLoader.SetMousePort(0, 0, 0, 0);
        }

        bool flightMode = AnalogFlightMode;
        bool invertY = InvertAnalogY;
        short defaultUsbDeadzone = flightMode ? (short)1000 : (short)3500;
        short defaultXinputDeadzone = flightMode ? (short)2600 : (short)6000;
        bool hasCustomDz = AnalogDeadzone >= 0.0;
        short customDzShort = (short)Math.Clamp(Math.Round(Math.Clamp(AnalogDeadzone, 0.0, 0.35) * 32767.0), 0, 12000);
        double antiDz = Math.Clamp(AnalogAntiDeadzone, 0.0, 0.30);

        int autoIdx = 0;
        for (int port = 0; port < MaxInputPorts; port++)
        {
            string cfg = _portDevices[port];
            string? resolvedPad = cfg switch
            {
                "keyboard" => null,
                "auto" => autoIdx < autoPool.Count ? autoPool[autoIdx++] : null,
                _ => cfg
            };
            bool allowKeyboard = !PcKeyboardMode && (cfg == "keyboard" || (cfg == "auto" && port == 0));

            ushort buttonsMask = 0;
            var profile = _portProfiles[port];

            // On analog flight yoke games (Star Wars, ESB, After Burner...), decouple physical analog stick axes
            // from digital D-Pad bits so MAME receives pure smooth 16-bit analog without 8-way digital snap.
            bool suppressPadDirectional = flightMode && resolvedPad != null;

            lock (_pulseLock)
            {
                for (int i = 0; i < 16; i++)
                {
                    bool pulsed = false;
                    if (port == 0 && _activeButtonPulseFrames[i] > 0)
                    {
                        _activeButtonPulseFrames[i]--;
                        pulsed = true;
                    }
                    var rb = (RetroButton)i;
                    bool isDir = rb is RetroButton.Up or RetroButton.Down or RetroButton.Left or RetroButton.Right;
                    string? padForBtn = (suppressPadDirectional && isDir) ? null : resolvedPad;
                    if (pulsed || IsRetroButtonDown(profile, rb, allowKeyboard, padForBtn))
                        buttonsMask |= (ushort)(1u << i);
                }
            }

            // Optional Mouse Left/Right -> Arcade Fire 1 (B) / Fire 2 (A) when Mouse/Trackball control is active
            if (port == 0 && TrackballEnabled && MouseClickFire)
            {
                if ((mouseBtns & 1) != 0) buttonsMask |= (ushort)(1u << (int)RetroButton.B);
                if ((mouseBtns & 2) != 0) buttonsMask |= (ushort)(1u << (int)RetroButton.A);
            }

            short lx = 0, ly = 0, rx = 0, ry = 0;
            int zeroX = port == 0 ? AnalogZeroOffsetX : 0;
            int zeroY = port == 0 ? AnalogZeroOffsetY : 0;
            short portUsbDz = (port == 0 && hasCustomDz) ? customDzShort : defaultUsbDeadzone;
            short portXinputDz = (port == 0 && hasCustomDz) ? customDzShort : defaultXinputDeadzone;

            if (resolvedPad != null && resolvedPad.StartsWith("xinput:", StringComparison.OrdinalIgnoreCase) &&
                uint.TryParse(resolvedPad.AsSpan(7), out uint xSlot) && xSlot < 4 && _xinputConnected[xSlot])
            {
                var gp = _xinputStates[xSlot].Gamepad;
                if (port == 0)
                {
                    _lastPort0RawX = gp.sThumbLX;
                    _lastPort0RawY = gp.sThumbLY;
                    _hasPort0RawStick = true;
                }
                short cx = (short)Math.Clamp(gp.sThumbLX - zeroX, -32767, 32767);
                short cy = (short)Math.Clamp(gp.sThumbLY - zeroY, -32767, 32767);
                if (flightMode && port == 0)
                {
                    // Decoupled per-axis deadzone for flight yokes (prevents X/Y cross-axis coupling near stops)
                    lx = ApplyIndependentAxisDeadzone(cx, portXinputDz);
                    ly = (short)-ApplyIndependentAxisDeadzone(cy, portXinputDz); // Libretro Y+ is down
                }
                else
                {
                    (lx, ly) = XInputReader.ApplyRadialDeadzone(cx, cy, portXinputDz, squareOutput: false);
                }
                (rx, ry) = XInputReader.ApplyRadialDeadzone(gp.sThumbRX, gp.sThumbRY, defaultXinputDeadzone);
            }
            else if (resolvedPad != null && resolvedPad.StartsWith("usb:", StringComparison.OrdinalIgnoreCase) &&
                     uint.TryParse(resolvedPad.AsSpan(4), out uint usbId) && _usbStates.TryGetValue(usbId, out var usbSt))
            {
                if (port == 0)
                {
                    var (rawLx, rawLy) = UsbJoystickReader.GetRawLeftStick(in usbSt);
                    _lastPort0RawX = rawLx;
                    _lastPort0RawY = rawLy;
                    _hasPort0RawStick = true;
                    if (flightMode)
                    {
                        short cx = (short)Math.Clamp(rawLx - zeroX, -32767, 32767);
                        short cy = (short)Math.Clamp(rawLy - zeroY, -32767, 32767);
                        // Decoupled per-axis deadzone for flight yokes / HOTAS (zero cross-axis jump at edges)
                        lx = ApplyIndependentAxisDeadzone(cx, portUsbDz);
                        ly = (short)-ApplyIndependentAxisDeadzone(cy, portUsbDz); // Libretro Y+ is down
                        (_, _, rx, ry) = UsbJoystickReader.GetAnalogAxes(in usbSt, portUsbDz, zeroX, zeroY, squareOutput: false);
                    }
                    else
                    {
                        (lx, ly, rx, ry) = UsbJoystickReader.GetAnalogAxes(in usbSt, portUsbDz, zeroX, zeroY, squareOutput: false);
                    }
                }
                else
                {
                    (lx, ly, rx, ry) = UsbJoystickReader.GetAnalogAxes(in usbSt, portUsbDz, zeroX, zeroY, squareOutput: false);
                }
            }

            // If user remapped right-stick / C-buttons away from hardware AxisZ/AxisR (e.g. N64 13-button DInput pad),
            // ignore any idle/floating Z/R axis noise so button bindings always take effect.
            if (!flightMode)
            {
                bool rStickXUsesAxis =
                    profile.GamepadMap.TryGetValue(RetroButton.RStickLeft, out var rsl) && (rsl == "AxisZ-" || rsl == "XPadRX-") &&
                    profile.GamepadMap.TryGetValue(RetroButton.RStickRight, out var rsr) && (rsr == "AxisZ+" || rsr == "XPadRX+");
                if (!rStickXUsesAxis) rx = 0;

                bool rStickYUsesAxis =
                    profile.GamepadMap.TryGetValue(RetroButton.RStickUp, out var rsu) && (rsu == "AxisR-" || rsu == "XPadRY-") &&
                    profile.GamepadMap.TryGetValue(RetroButton.RStickDown, out var rsd) && (rsd == "AxisR+" || rsd == "XPadRY+");
                if (!rStickYUsesAxis) ry = 0;
            }

            if (lx == 0)
            {
                if (IsRetroButtonDown(profile, RetroButton.LStickLeft, allowKeyboard, resolvedPad)) lx = -32767;
                else if (IsRetroButtonDown(profile, RetroButton.LStickRight, allowKeyboard, resolvedPad)) lx = 32767;
                else if ((buttonsMask & (1 << (int)RetroButton.Left)) != 0) lx = -32767;
                else if ((buttonsMask & (1 << (int)RetroButton.Right)) != 0) lx = 32767;
            }
            if (ly == 0)
            {
                if (IsRetroButtonDown(profile, RetroButton.LStickUp, allowKeyboard, resolvedPad)) ly = -32767;
                else if (IsRetroButtonDown(profile, RetroButton.LStickDown, allowKeyboard, resolvedPad)) ly = 32767;
                else if ((buttonsMask & (1 << (int)RetroButton.Up)) != 0) ly = -32767;
                else if ((buttonsMask & (1 << (int)RetroButton.Down)) != 0) ly = 32767;
            }
            if (rx == 0)
            {
                if (IsRetroButtonDown(profile, RetroButton.RStickLeft, allowKeyboard, resolvedPad)) rx = -32767;
                else if (IsRetroButtonDown(profile, RetroButton.RStickRight, allowKeyboard, resolvedPad)) rx = 32767;
            }
            if (ry == 0)
            {
                if (IsRetroButtonDown(profile, RetroButton.RStickUp, allowKeyboard, resolvedPad)) ry = -32767;
                else if (IsRetroButtonDown(profile, RetroButton.RStickDown, allowKeyboard, resolvedPad)) ry = 32767;
            }

            // Apply Port 0 analog gain + anti-deadzone
            if (port == 0 && (lx != 0 || ly != 0))
            {
                double gain = Math.Clamp(AnalogGain, 0.5, 3.0);
                if (flightMode)
                {
                    // Strictly independent per-axis scaling: saturating X at the edge never causes Y to jump
                    // (fixes cross-axis edge jitter on HOTAS/flight yokes while preserving full 90° corners).
                    lx = ApplyFlightAxisCurve(lx, gain, antiDz);
                    ly = ApplyFlightAxisCurve(ly, gain, antiDz);
                }
                else
                {
                    double mag = Math.Sqrt((double)lx * lx + (double)ly * ly);
                    double norm = Math.Min(1.0, mag / 32767.0);
                    double gained = Math.Min(1.0, norm * gain);
                    double outNorm = antiDz > 0.001
                        ? antiDz + gained * (1.0 - antiDz)
                        : gained;
                    double scale = (outNorm * 32767.0) / mag;
                    lx = (short)Math.Clamp(Math.Round(lx * scale), -32767, 32767);
                    ly = (short)Math.Clamp(Math.Round(ly * scale), -32767, 32767);
                }
            }

            if (invertY && ly != 0)
                ly = ly == short.MinValue ? short.MaxValue : (short)-ly;

            // Apply visual crosshair center trim on Port 0 (compensates for Atari A/D neutral offset even at rest).
            // Always allow full ±32767 so Atari Star Wars / ESB ADC0809 self-calibration reaches 0x00/0xFF
            // and centers cleanly at (50%, 55%) instead of locking off-center.
            if (port == 0)
            {
                int trimX = (int)Math.Round(Math.Clamp(AnalogTrimX, -0.5, 0.5) * 32767.0);
                int trimY = (int)Math.Round(Math.Clamp(AnalogTrimY, -0.5, 0.5) * 32767.0);
                lx = (short)Math.Clamp(lx + trimX, -32767, 32767);
                ly = (short)Math.Clamp(ly + trimY, -32767, 32767);
            }

            LibretroShimLoader.SetInputPort((uint)port, buttonsMask, lx, ly, rx, ry);
        }
    }

    private static short ApplyIndependentAxisDeadzone(short value, short deadzone)
    {
        int av = Math.Abs((int)value);
        if (av <= deadzone) return 0;
        double span = Math.Max(32767.0 - deadzone, 1.0);
        double norm = Math.Min(1.0, (av - deadzone) / span);
        int mag = (int)Math.Clamp(Math.Round(norm * 32767.0), 0, 32767);
        return (short)(value < 0 ? -mag : mag);
    }

    private static short ApplyFlightAxisCurve(short value, double gain, double antiDz)
    {
        if (value == 0) return 0;
        double norm = Math.Min(1.0, Math.Abs((double)value) / 32767.0);
        double gained = Math.Min(1.0, norm * gain);
        double outNorm = antiDz > 0.001
            ? antiDz + gained * (1.0 - antiDz)
            : gained;
        int mag = (int)Math.Clamp(Math.Round(outNorm * 32767.0), 0, 32767);
        return (short)(value < 0 ? -mag : mag);
    }

    private unsafe void PumpShimOutputs()
    {
        // 1. Drain native audio buffer
        int audioBytes;
        fixed (byte* ab = _audioDrainBuf)
        {
            audioBytes = LibretroShimLoader.DrainAudio((IntPtr)ab, _audioDrainBuf.Length);
        }
        if (audioBytes > 0 && _waveProvider != null && !_fastForward)
        {
            if (_crtAudioFilter)
                ApplyCrtTvAudioFilter(_audioDrainBuf, audioBytes, _sampleRate > 4000 ? _sampleRate : 44100.0);
            _waveProvider.AddSamples(_audioDrainBuf, 0, audioBytes);
        }

        // 2. Check dynamic AV geometry/timing updates
        int avMask = LibretroShimLoader.ConsumeAvUpdate(out float newAspect, out double newFps, out double newSr);
        if ((avMask & 1) != 0 && newAspect > 0.1f)
            AspectRatio = newAspect;
        if ((avMask & 2) != 0)
        {
            if (newFps > 10 && newFps < 150) _targetFps = newFps;
            if (newSr > 4000 && Math.Abs(newSr - _sampleRate) > 100.0)
            {
                _sampleRate = newSr;
                InitAudio((int)Math.Round(_sampleRate));
            }
        }

        // 3. Check core OSD messages
        fixed (byte* mb = _messageBuf)
        {
            if (LibretroShimLoader.ConsumeMessage((IntPtr)mb, _messageBuf.Length) != 0)
            {
                int len = Array.IndexOf(_messageBuf, (byte)0);
                if (len < 0) len = _messageBuf.Length;
                string msg = Encoding.UTF8.GetString(_messageBuf, 0, len);
                if (!string.IsNullOrEmpty(msg))
                    CoreMessage?.Invoke(msg);
            }
        }

        // 4. Consume new video frame directly into the active ring slot (zero intermediate BlockCopy)
        int curWriteSlot = _writingSlot;
        byte[] writeBuf = _outputRing[curWriteSlot];
        int status, w, h;
        fixed (byte* vb = writeBuf)
        {
            status = LibretroShimLoader.ConsumeVideo((IntPtr)vb, writeBuf.Length, out w, out h);
        }
        if (status == 0) return;

        if (status < 0)
        {
            int req = -status;
            writeBuf = new byte[req];
            _outputRing[curWriteSlot] = writeBuf;
            fixed (byte* vb = writeBuf)
            {
                status = LibretroShimLoader.ConsumeVideo((IntPtr)vb, writeBuf.Length, out w, out h);
            }
            if (status <= 0) return;
        }

        int frameBytes = w * h * 4;
        int rot = LibretroShimLoader.GetRotation() & 3;
        byte[]? backdropToEmit = null;
        int backdropEmitW = 0;
        int backdropEmitH = 0;

        lock (_frameLock)
        {
            _frameWidth = w;
            _frameHeight = h;

            if (_separateStaticBackdrop)
            {
                if (_backdropFrameBytes != frameBytes)
                {
                    _backdropFrameBytes = frameBytes;
                    _backdropDetectionDecided = false;
                    _backdropProbeFrames = 0;
                    _hasStaticBackdrop = false;
                    _backdropLearnFrames = 0;
                    _backdropLastEmittedFrame = -100;
                    _staticBackdropBgra = Array.Empty<byte>();
                }

                if (!_backdropDetectionDecided || _hasStaticBackdrop)
                {
                    fixed (byte* dst = writeBuf)
                    {
                        uint* d32 = (uint*)dst;
                        int count32 = frameBytes >> 2;
                        int probeStep = Math.Max(1, count32 / 256);
                        int litCount = 0;
                        int probeIdx = 0;
                        for (int p = 0; p < count32 && probeIdx < 256; p += probeStep, probeIdx++)
                        {
                            uint px = d32[p];
                            uint pb = px & 0xFFu;
                            uint pg = (px >> 8) & 0xFFu;
                            uint pr = (px >> 16) & 0xFFu;
                            if (pr > 14 || pg > 14 || pb > 14) litCount++;

                            if (!_backdropDetectionDecided)
                            {
                                if (_backdropProbeFrames == 0)
                                {
                                    _backdropProbeMin[probeIdx] = px;
                                }
                                else
                                {
                                    uint prev = _backdropProbeMin[probeIdx];
                                    uint mb = Math.Min(pb, prev & 0xFFu);
                                    uint mg = Math.Min(pg, (prev >> 8) & 0xFFu);
                                    uint mr = Math.Min(pr, (prev >> 16) & 0xFFu);
                                    _backdropProbeMin[probeIdx] = 0xFF000000u | mb | (mg << 8) | (mr << 16);
                                }
                            }
                        }

                        if (!_backdropDetectionDecided)
                        {
                            // Wait until the game has produced non-black frames, then verify static persistence
                            // across 20 consecutive frames so busy explosions on pure-black vector games (Star Wars,
                            // Tempest, Asteroids, Vectrex) NEVER false-trigger static backdrop capture.
                            if (litCount >= 1 || _backdropProbeFrames > 0)
                            {
                                _backdropProbeFrames++;
                                if (_backdropProbeFrames >= 20)
                                {
                                    int persistentLit = 0;
                                    for (int i = 0; i < probeIdx; i++)
                                    {
                                        uint mpx = _backdropProbeMin[i];
                                        uint mb = mpx & 0xFFu;
                                        uint mg = (mpx >> 8) & 0xFFu;
                                        uint mr = (mpx >> 16) & 0xFFu;
                                        if (mr > 14 || mg > 14 || mb > 14) persistentLit++;
                                    }

                                    _backdropDetectionDecided = true;
                                    // Require >= ~15% of the screen persistently lit across 20 frames (real MAME artwork/overlay)
                                    if (persistentLit >= 38)
                                    {
                                        _staticBackdropBgra = new byte[frameBytes];
                                        Buffer.BlockCopy(writeBuf, 0, _staticBackdropBgra, 0, frameBytes);
                                        _hasStaticBackdrop = true;
                                        _backdropLearnFrames = 1;
                                        _backdropLastEmittedFrame = 1;
                                        backdropToEmit = new byte[frameBytes];
                                        Buffer.BlockCopy(_staticBackdropBgra, 0, backdropToEmit, 0, frameBytes);
                                    }
                                    else
                                    {
                                        _hasStaticBackdrop = false;
                                    }
                                }
                            }
                        }

                        if (_hasStaticBackdrop && _staticBackdropBgra.Length == frameBytes)
                        {
                            fixed (byte* bgPtr = _staticBackdropBgra)
                            {
                                uint* b32 = (uint*)bgPtr;
                                bool canLearn = _backdropLearnFrames < 900 && litCount >= 30;
                                if (canLearn)
                                {
                                    // Guard against MAME OSD menu boxes or sudden screen fades darkening the learned backdrop
                                    int darkened = 0;
                                    for (int p = 0; p < count32; p += probeStep)
                                    {
                                        uint dpx = d32[p];
                                        uint bpx = b32[p];
                                        int db = (int)(dpx & 0xFFu), dg = (int)((dpx >> 8) & 0xFFu), dr = (int)((dpx >> 16) & 0xFFu);
                                        int bb = (int)(bpx & 0xFFu), bg = (int)((bpx >> 8) & 0xFFu), br = (int)((bpx >> 16) & 0xFFu);
                                        if ((br - dr) > 28 || (bg - dg) > 28 || (bb - db) > 28) darkened++;
                                    }
                                    if (darkened > 20)
                                        canLearn = false;
                                }

                                int pIdx = 0;
                                if (!canLearn && Avx2.IsSupported && count32 >= 8)
                                {
                                    var rgbMask = Vector256.Create(0x00FFFFFFu);
                                    var alphaMask = Vector256.Create(0xFF000000u);
                                    int vecEnd = count32 - 7;
                                    for (; pIdx < vecEnd; pIdx += 8)
                                    {
                                        var vdRgb = Avx2.And(Avx.LoadVector256(d32 + pIdx), rgbMask);
                                        var vbRgb = Avx2.And(Avx.LoadVector256(b32 + pIdx), rgbMask);
                                        var eq = Avx2.CompareEqual(vdRgb, vbRgb);
                                        if (Avx2.MoveMask(eq.AsByte()) == -1)
                                        {
                                            Avx.Store(d32 + pIdx, alphaMask);
                                            continue;
                                        }
                                        for (int k = 0; k < 8; k++)
                                        {
                                            SubtractStaticBackdropPixel(d32, b32, pIdx + k, canLearn: false);
                                        }
                                    }
                                }
                                for (; pIdx < count32; pIdx++)
                                {
                                    SubtractStaticBackdropPixel(d32, b32, pIdx, canLearn);
                                }

                                if (canLearn)
                                {
                                    _backdropLearnFrames++;
                                    int lf = _backdropLearnFrames;
                                    bool shouldEmit = lf == 2 || lf == 5 || lf == 10 || lf == 20 || lf == 40 || lf == 60 ||
                                                      (lf - _backdropLastEmittedFrame >= 30);
                                    if (shouldEmit)
                                    {
                                        _backdropLastEmittedFrame = lf;
                                        backdropToEmit = new byte[frameBytes];
                                        Buffer.BlockCopy(_staticBackdropBgra, 0, backdropToEmit, 0, frameBytes);
                                    }
                                }
                            }
                        }
                    }
                }
            }

            if (backdropToEmit != null)
            {
                if (rot == 0)
                {
                    backdropEmitW = w;
                    backdropEmitH = h;
                }
                else
                {
                    if (_rotatedBackdropBgra.Length != frameBytes)
                        _rotatedBackdropBgra = new byte[frameBytes];
                    var (bw, bh) = RotateBgra(backdropToEmit, w, h, rot, _rotatedBackdropBgra);
                    backdropToEmit = new byte[frameBytes];
                    Buffer.BlockCopy(_rotatedBackdropBgra, 0, backdropToEmit, 0, frameBytes);
                    backdropEmitW = bw;
                    backdropEmitH = bh;
                }
            }

            if (_vectorPersistence)
            {
                if (_prevFrameBgra.Length != frameBytes)
                {
                    _prevFrameBgra = new byte[frameBytes];
                    Buffer.BlockCopy(writeBuf, 0, _prevFrameBgra, 0, frameBytes);
                }
                else
                {
                    fixed (byte* dst = writeBuf)
                    fixed (byte* prev = _prevFrameBgra)
                    {
                        uint* d32 = (uint*)dst;
                        uint* p32 = (uint*)prev;
                        int count32 = frameBytes >> 2;
                        int decay = _vectorDecay256;
                        int pIdx = 0;

                        if (Avx2.IsSupported && count32 >= 8)
                        {
                            var rgbMask = Vector256.Create(0x00FFFFFFu);
                            var alphaMask = Vector256.Create(0xFF000000u);
                            int vecEnd = count32 - 7;
                            for (; pIdx < vecEnd; pIdx += 8)
                            {
                                var vd = Avx.LoadVector256(d32 + pIdx);
                                var vp = Avx.LoadVector256(p32 + pIdx);
                                var anyLit = Avx2.Or(Avx2.And(vd, rgbMask), Avx2.And(vp, rgbMask));
                                if (Avx2.TestZ(anyLit, anyLit))
                                {
                                    Avx.Store(d32 + pIdx, alphaMask);
                                    continue;
                                }
                                for (int k = 0; k < 8; k++)
                                    ApplyVectorPersistencePixel(d32, p32, pIdx + k, decay);
                            }
                        }

                        for (; pIdx < count32; pIdx++)
                            ApplyVectorPersistencePixel(d32, p32, pIdx, decay);
                    }
                }
            }

            _rotation = rot;
        }

        if (rot == 0)
        {
            lock (_ringLock)
            {
                _latestSlot = curWriteSlot;
                _latestWidth = w;
                _latestHeight = h;
                _latestSeq++;
                _outputWidth = w;
                _outputHeight = h;
                _writingSlot = FindFreeRingSlotLocked();
            }
            VideoFrameAvailable?.Invoke();
        }
        else
        {
            int rotSlot;
            byte[] rotDst;
            lock (_ringLock)
            {
                rotSlot = FindFreeRingSlotLocked(curWriteSlot);
                if (_outputRing[rotSlot].Length < frameBytes)
                    _outputRing[rotSlot] = new byte[frameBytes];
                rotDst = _outputRing[rotSlot];
            }

            var (outW, outH) = RotateBgra(writeBuf, w, h, rot, rotDst);

            lock (_ringLock)
            {
                _latestSlot = rotSlot;
                _latestWidth = outW;
                _latestHeight = outH;
                _latestSeq++;
                _outputWidth = outW;
                _outputHeight = outH;
                _writingSlot = FindFreeRingSlotLocked();
            }
            VideoFrameAvailable?.Invoke();
        }

        if (backdropToEmit != null)
            StaticBackdropUpdated?.Invoke(backdropToEmit, backdropEmitW, backdropEmitH);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private static unsafe void SubtractStaticBackdropPixel(uint* d32, uint* b32, int p, bool canLearn)
    {
        uint dpx = d32[p];
        uint bpx = b32[p];
        uint db = dpx & 0xFFu;
        uint dg = (dpx >> 8) & 0xFFu;
        uint dr = (dpx >> 16) & 0xFFu;
        uint bb = bpx & 0xFFu;
        uint bg = (bpx >> 8) & 0xFFu;
        uint br = (bpx >> 16) & 0xFFu;

        if (canLearn)
        {
            if (db < bb) bb = db;
            if (dg < bg) bg = dg;
            if (dr < br) br = dr;
            b32[p] = 0xFF000000u | bb | (bg << 8) | (br << 16);
        }

        int vr = (int)dr - (int)br;
        int vg = (int)dg - (int)bg;
        int vb = (int)db - (int)bb;
        if (vr <= 5 && vg <= 5 && vb <= 5)
        {
            d32[p] = 0xFF000000u;
            return;
        }

        if (vr < 0) vr = 0;
        if (vg < 0) vg = 0;
        if (vb < 0) vb = 0;
        // Inverse-screen headroom normalization so vectors over bright colored overlays keep full brightness
        int hr = 255 - (int)br; if (hr < 64) hr = 64;
        int hg = 255 - (int)bg; if (hg < 64) hg = 64;
        int hb = 255 - (int)bb; if (hb < 64) hb = 64;
        vr = (vr * 255) / hr; if (vr > 255) vr = 255;
        vg = (vg * 255) / hg; if (vg > 255) vg = 255;
        vb = (vb * 255) / hb; if (vb > 255) vb = 255;
        d32[p] = 0xFF000000u | (uint)vb | ((uint)vg << 8) | ((uint)vr << 16);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private static unsafe void ApplyVectorPersistencePixel(uint* d32, uint* p32, int p, int decay)
    {
        uint dpx = d32[p] & 0x00FFFFFFu;
        uint ppx = p32[p] & 0x00FFFFFFu;
        if ((dpx | ppx) == 0)
        {
            d32[p] = 0xFF000000u;
            return;
        }

        // Suppress <= 3/255 dark core residue
        uint db = dpx & 0xFFu;
        uint dg = (dpx >> 8) & 0xFFu;
        uint dr = (dpx >> 16) & 0xFFu;
        if (db <= 3 && dg <= 3 && dr <= 3) { db = 0; dg = 0; dr = 0; }

        uint pb = ((ppx & 0xFFu) * (uint)decay) >> 8;
        uint pg = (((ppx >> 8) & 0xFFu) * (uint)decay) >> 8;
        uint pr = (((ppx >> 16) & 0xFFu) * (uint)decay) >> 8;

        uint ob = db > pb ? db : pb;
        uint og = dg > pg ? dg : pg;
        uint or_ = dr > pr ? dr : pr;
        uint outPx = 0xFF000000u | ob | (og << 8) | (or_ << 16);
        d32[p] = outPx;
        p32[p] = outPx;
    }

    public void Reset()
    {
        RunOnCoreThread(() =>
        {
            _retroReset?.Invoke();
            lock (_frameLock)
            {
                _prevFrameBgra = Array.Empty<byte>();
                _backdropDetectionDecided = false;
                _backdropFrameBytes = 0;
                _backdropProbeFrames = 0;
                _hasStaticBackdrop = false;
                _backdropLearnFrames = 0;
                _backdropLastEmittedFrame = -100;
                _staticBackdropBgra = Array.Empty<byte>();
                _rotatedBackdropBgra = Array.Empty<byte>();
            }
        });
    }

    public bool SaveState(string filePath) => SaveState(filePath, out _);

    public bool SaveState(string filePath, out string? error)
    {
        string? localErr = null;
        bool result = false;

        bool dispatched = RunOnCoreThread(() =>
        {
            if (!_running || _retroSerializeSize == null || _retroSerialize == null)
            {
                localErr = "Core non in esecuzione o salvataggio stato non supportato";
                return;
            }

            ulong rawSize = (ulong)_retroSerializeSize();
            if (rawSize == 0 || rawSize > 256UL * 1024 * 1024)
            {
                localErr = "Questo core/gioco non supporta i save state";
                return;
            }

            int size = (int)rawSize;
            IntPtr buf = Marshal.AllocHGlobal(size);
            try
            {
                if (!_retroSerialize(buf, (UIntPtr)size))
                {
                    localErr = "Il core ha rifiutato la serializzazione dello stato";
                    return;
                }

                byte[] managed = new byte[size];
                Marshal.Copy(buf, managed, 0, size);
                Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
                File.WriteAllBytes(filePath, managed);
                result = File.Exists(filePath) && new FileInfo(filePath).Length > 0;
            }
            catch (Exception ex)
            {
                localErr = ex.Message;
            }
            finally
            {
                Marshal.FreeHGlobal(buf);
            }
        });

        error = !dispatched && localErr == null ? "Core non in esecuzione" : localErr;
        return result;
    }

    public bool LoadState(string filePath)
    {
        if (!File.Exists(filePath)) return false;

        bool result = false;
        RunOnCoreThread(() =>
        {
            if (_retroUnserialize == null) return;

            byte[] managed = File.ReadAllBytes(filePath);
            IntPtr buf = Marshal.AllocHGlobal(managed.Length);
            try
            {
                Marshal.Copy(managed, 0, buf, managed.Length);
                result = _retroUnserialize(buf, (UIntPtr)managed.Length);
                if (result && _paused)
                {
                    PushInputSnapshot();
                    _retroRun?.Invoke();
                    PumpShimOutputs();
                }
            }
            finally
            {
                Marshal.FreeHGlobal(buf);
            }
        });
        return result;
    }

    public (byte[] bgra, int width, int height)? CaptureCurrentFrame()
    {
        byte[] copy;
        int w, h, bytes;
        lock (_ringLock)
        {
            if (_latestSlot < 0)
                return null;
            byte[] src = _outputRing[_latestSlot];
            w = _latestWidth;
            h = _latestHeight;
            bytes = w * h * 4;
            if (w <= 0 || h <= 0 || src.Length < bytes)
                return null;
            copy = new byte[bytes];
            Buffer.BlockCopy(src, 0, copy, 0, bytes);
        }

        lock (_frameLock)
        {
            if (_hasStaticBackdrop)
            {
                int rot = _rotation & 3;
                byte[] bgSrc = rot != 0 && _rotatedBackdropBgra.Length >= bytes ? _rotatedBackdropBgra : _staticBackdropBgra;
                if (bgSrc.Length >= bytes)
                {
                    for (int i = 0; i < bytes; i += 4)
                    {
                        copy[i]     = (byte)(255 - ((255 - bgSrc[i])     * (255 - copy[i]))     / 255);
                        copy[i + 1] = (byte)(255 - ((255 - bgSrc[i + 1]) * (255 - copy[i + 1])) / 255);
                        copy[i + 2] = (byte)(255 - ((255 - bgSrc[i + 2]) * (255 - copy[i + 2])) / 255);
                        copy[i + 3] = 255;
                    }
                }
            }
        }
        return (copy, w, h);
    }

    private void LoadSram()
    {
        try
        {
            if (string.IsNullOrEmpty(_sramPath) || !File.Exists(_sramPath)) return;
            if (_retroGetMemoryData == null || _retroGetMemorySize == null) return;

            IntPtr ptr = _retroGetMemoryData(LibretroNative.RETRO_MEMORY_SAVE_RAM);
            int size = (int)_retroGetMemorySize(LibretroNative.RETRO_MEMORY_SAVE_RAM);
            if (ptr == IntPtr.Zero || size <= 0) return;

            byte[] data = File.ReadAllBytes(_sramPath);
            int copyLen = Math.Min(data.Length, size);
            Marshal.Copy(data, 0, ptr, copyLen);
        }
        catch { }
    }

    public void SaveSram() => RunOnCoreThread(SaveSramCore);

    private void SaveSramCore()
    {
        try
        {
            if (string.IsNullOrEmpty(_sramPath)) return;
            if (_retroGetMemoryData == null || _retroGetMemorySize == null) return;

            IntPtr ptr = _retroGetMemoryData(LibretroNative.RETRO_MEMORY_SAVE_RAM);
            int size = (int)_retroGetMemorySize(LibretroNative.RETRO_MEMORY_SAVE_RAM);
            if (ptr == IntPtr.Zero || size <= 0) return;

            byte[] data = new byte[size];
            Marshal.Copy(ptr, data, 0, size);
            Directory.CreateDirectory(Path.GetDirectoryName(_sramPath)!);
            File.WriteAllBytes(_sramPath, data);
        }
        catch { }
    }

    /// <summary>
    /// Rotates an interleaved BGRA32 buffer according to libretro RETRO_ENVIRONMENT_SET_ROTATION
    /// (0 = 0 deg, 1 = 90 deg CCW, 2 = 180 deg, 3 = 270 deg CCW).
    /// </summary>
    public static unsafe (int outWidth, int outHeight) RotateBgra(byte[] src, int w, int h, int rotation, byte[] dst)
    {
        int rot = rotation & 3;
        if (rot == 0)
        {
            Buffer.BlockCopy(src, 0, dst, 0, w * h * 4);
            return (w, h);
        }

        int outW = (rot == 1 || rot == 3) ? h : w;
        int outH = (rot == 1 || rot == 3) ? w : h;

        fixed (byte* sp = src)
        fixed (byte* dp = dst)
        {
            uint* s32 = (uint*)sp;
            uint* d32 = (uint*)dp;

            if (rot == 2)
            {
                int total = w * h;
                for (int i = 0; i < total; i++)
                    d32[total - 1 - i] = s32[i];
                return (outW, outH);
            }

            const int Tile = 16;
            if (rot == 1)
            {
                for (int ty = 0; ty < h; ty += Tile)
                {
                    int yEnd = Math.Min(h, ty + Tile);
                    for (int tx = 0; tx < w; tx += Tile)
                    {
                        int xEnd = Math.Min(w, tx + Tile);
                        for (int y = ty; y < yEnd; y++)
                        {
                            uint* sRow = s32 + y * w;
                            for (int x = tx; x < xEnd; x++)
                                d32[(w - 1 - x) * outW + y] = sRow[x];
                        }
                    }
                }
            }
            else
            {
                for (int ty = 0; ty < h; ty += Tile)
                {
                    int yEnd = Math.Min(h, ty + Tile);
                    for (int tx = 0; tx < w; tx += Tile)
                    {
                        int xEnd = Math.Min(w, tx + Tile);
                        for (int y = ty; y < yEnd; y++)
                        {
                            uint* sRow = s32 + y * w;
                            int dstX = h - 1 - y;
                            for (int x = tx; x < xEnd; x++)
                                d32[x * outW + dstX] = sRow[x];
                        }
                    }
                }
            }
        }

        return (outW, outH);
    }

    private bool IsRetroButtonDown(InputMappingProfile profile, RetroButton btn, bool allowKeyboard, string? padSource)
    {
        if (allowKeyboard && profile.KeyboardMap.TryGetValue(btn, out Key mappedKey))
        {
            if (_pressedKeys.TryGetValue(mappedKey, out bool down) && down)
                return true;
        }

        if (string.IsNullOrEmpty(padSource))
            return false;

        profile.GamepadMap.TryGetValue(btn, out string? padBinding);

        if (padSource.StartsWith("usb:", StringComparison.OrdinalIgnoreCase) &&
            uint.TryParse(padSource.AsSpan(4), out uint usbId) &&
            _usbStates.TryGetValue(usbId, out var usbSt))
        {
            return !string.IsNullOrEmpty(padBinding) && UsbJoystickReader.IsBindingActive(in usbSt, padBinding);
        }

        if (padSource.StartsWith("xinput:", StringComparison.OrdinalIgnoreCase) &&
            uint.TryParse(padSource.AsSpan(7), out uint xSlot) && xSlot < 4 && _xinputConnected[xSlot])
        {
            ref var xs = ref _xinputStates[xSlot];
            if (!string.IsNullOrEmpty(padBinding) && padBinding.StartsWith("XPad", StringComparison.Ordinal))
                return XInputReader.IsBindingActive(in xs, padBinding);
            return (uint)btn < 16 && XInputReader.IsButtonPressed(in xs, btn);
        }

        return false;
    }

    private T GetFunc<T>(string name) where T : Delegate
    {
        IntPtr ptr = NativeLibrary.GetExport(_dllHandle, name);
        return Marshal.GetDelegateForFunctionPointer<T>(ptr);
    }

    public void Stop()
    {
        _running = false;
        _paused = false;
        _cmdSignal.Set();

        var thread = _emuThread;
        if (thread != null && Environment.CurrentManagedThreadId != _coreThreadId)
        {
            if (thread.IsAlive)
                thread.Join(4000);
        }
        _emuThread = null;
        ActiveCoreDllName = "";
        EnableArcadeKeyboardNavigation = false;
        AnalogFlightMode = false;
        InvertAnalogY = false;
        AnalogGain = 1.0;
        AnalogDeadzone = -1.0;
        AnalogAntiDeadzone = 0.0;
        AnalogTrimX = 0.0;
        AnalogTrimY = 0.0;
    }

    private void CleanupCoreResources()
    {
        if (_gameLoaded)
        {
            try { SaveSramCore(); } catch { }
            try { _retroUnloadGame?.Invoke(); } catch { }
            _gameLoaded = false;
        }
        try { _retroDeinit?.Invoke(); } catch { }
        try { LibretroShimLoader.HwDestroy(); } catch { }

        _retroInit = null;
        _retroDeinit = null;
        _retroRun = null;
        _retroReset = null;
        _retroUnloadGame = null;
        _retroGetSystemInfo = null;
        _retroGetSystemAvInfo = null;
        _retroLoadGame = null;
        _retroLoadGamePtr = null;
        _retroSerializeSize = null;
        _retroSerialize = null;
        _retroUnserialize = null;
        _retroGetMemoryData = null;
        _retroGetMemorySize = null;

        if (_dllHandle != IntPtr.Zero)
        {
            try { NativeLibrary.Free(_dllHandle); } catch { }
            _dllHandle = IntPtr.Zero;
        }

        DisposeAudio();

        lock (_frameLock)
        {
            _prevFrameBgra = Array.Empty<byte>();
            _staticBackdropBgra = Array.Empty<byte>();
            _rotatedBackdropBgra = Array.Empty<byte>();
            _outputWidth = 0;
            _outputHeight = 0;
        }
        lock (_ringLock)
        {
            for (int i = 0; i < _outputRing.Length; i++)
                _outputRing[i] = Array.Empty<byte>();
            _writingSlot = 0;
            _latestSlot = -1;
            _readingSlot = -1;
            _latestWidth = 0;
            _latestHeight = 0;
            _latestSeq = 0;
            _consumedSeq = 0;
        }
        _rotation = 0;
    }

    public void Dispose() => Stop();
}
