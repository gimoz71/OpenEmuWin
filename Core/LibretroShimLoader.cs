using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;

namespace OpenEmuWin.Core;

internal static class LibretroShimLoader
{
    private static readonly object _initLock = new();
    private static bool _loaded;

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate void ShimResetDelegate(IntPtr systemDirUtf8, IntPtr saveDirUtf8, IntPtr corePathUtf8);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate void ShimSetOptionDelegate(IntPtr keyUtf8, IntPtr valueUtf8);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate void ShimSetInputDelegate(IntPtr joypad16, short lx, short ly, short rx, short ry);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate void ShimSetInputPortDelegate(uint port, ushort buttonsMask, short lx, short ly, short rx, short ry);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate void ShimSetMousePortDelegate(uint port, short dx, short dy, byte buttonsMask);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate void ShimSendKeyDelegate(uint keycode, int down, uint character, ushort mods);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate void ShimClearKeysDelegate();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate IntPtr ShimGetPtrDelegate();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int ShimGetIntDelegate();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int ShimConsumeVideoDelegate(IntPtr dstBgra, int maxBytes, out int outW, out int outH);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int ShimDrainAudioDelegate(IntPtr dstBytes, int maxBytes);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int ShimConsumeAvUpdateDelegate(out float outAspect, out double outFps, out double outSr);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int ShimConsumeMessageDelegate(IntPtr dstUtf8, int maxBytes);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int ShimHwInitDelegate(int initialW, int initialH);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate void ShimHwDestroyDelegate();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate uint ShimDiskGetUintDelegate();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int ShimDiskSetIntDelegate(int val);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int ShimDiskSetUintDelegate(uint index);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int ShimDiskReplaceDelegate(uint index, IntPtr pathUtf8);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int ShimDiskGetLabelDelegate(uint index, IntPtr dstUtf8, int maxBytes);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate uint ShimGetLedSeenMaskDelegate();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int ShimGetLedStateDelegate(int led);

    internal static ShimResetDelegate Reset { get; private set; } = null!;
    internal static ShimSetOptionDelegate SetOption { get; private set; } = null!;
    internal static ShimSetInputDelegate SetInput { get; private set; } = null!;
    internal static ShimSetInputPortDelegate SetInputPort { get; private set; } = null!;
    internal static ShimSetMousePortDelegate SetMousePort { get; private set; } = null!;
    internal static ShimSendKeyDelegate SendKey { get; private set; } = null!;
    internal static ShimClearKeysDelegate ClearKeyboard { get; private set; } = null!;
    internal static ShimGetPtrDelegate GetEnvCb { get; private set; } = null!;
    internal static ShimGetPtrDelegate GetVideoCb { get; private set; } = null!;
    internal static ShimGetPtrDelegate GetAudioSampleCb { get; private set; } = null!;
    internal static ShimGetPtrDelegate GetAudioBatchCb { get; private set; } = null!;
    internal static ShimGetPtrDelegate GetInputPollCb { get; private set; } = null!;
    internal static ShimGetPtrDelegate GetInputStateCb { get; private set; } = null!;
    internal static ShimConsumeVideoDelegate ConsumeVideo { get; private set; } = null!;
    internal static ShimDrainAudioDelegate DrainAudio { get; private set; } = null!;
    internal static ShimGetIntDelegate GetRotation { get; private set; } = null!;
    internal static ShimConsumeAvUpdateDelegate ConsumeAvUpdate { get; private set; } = null!;
    internal static ShimConsumeMessageDelegate ConsumeMessage { get; private set; } = null!;
    internal static ShimHwInitDelegate HwInit { get; private set; } = null!;
    internal static ShimHwDestroyDelegate HwDestroy { get; private set; } = null!;
    internal static ShimGetIntDelegate SupportsNoGame { get; private set; } = null!;
    internal static ShimGetIntDelegate DiskHasControl { get; private set; } = null!;
    internal static ShimGetIntDelegate DiskGetEjectState { get; private set; } = null!;
    internal static ShimDiskSetIntDelegate DiskSetEjectState { get; private set; } = null!;
    internal static ShimDiskGetUintDelegate DiskGetNumImages { get; private set; } = null!;
    internal static ShimDiskGetUintDelegate DiskGetImageIndex { get; private set; } = null!;
    internal static ShimDiskSetUintDelegate DiskSetImageIndex { get; private set; } = null!;
    internal static ShimGetIntDelegate DiskAddImageIndex { get; private set; } = null!;
    internal static ShimDiskReplaceDelegate DiskReplaceImageIndex { get; private set; } = null!;
    internal static ShimDiskGetLabelDelegate DiskGetImageLabel { get; private set; } = null!;
    internal static ShimGetLedSeenMaskDelegate GetLedSeenMask { get; private set; } = null!;
    internal static ShimGetLedStateDelegate GetLedState { get; private set; } = null!;

    internal static void EnsureLoaded()
    {
        if (_loaded) return;
        lock (_initLock)
        {
            if (_loaded) return;

            byte[] dllBytes;
            var asm = typeof(LibretroShimLoader).Assembly;
            using (var resStream = asm.GetManifestResourceStream("OpenEmuWin.Native.LibretroShim.dll")
                ?? throw new FileNotFoundException("Risorsa nativa LibretroShim.dll non trovata."))
            {
                dllBytes = new byte[resStream.Length];
                resStream.ReadExactly(dllBytes);
            }

            string targetDir = Path.Combine(Path.GetTempPath(), "OpenEmuWin");
            Directory.CreateDirectory(targetDir);
            string dllPath = Path.Combine(targetDir, "LibretroShim.dll");

            if (!File.Exists(dllPath) || !BytesEqual(dllPath, dllBytes))
            {
                try
                {
                    File.WriteAllBytes(dllPath, dllBytes);
                }
                catch
                {
                    dllPath = Path.Combine(targetDir, $"LibretroShim_{Environment.ProcessId}.dll");
                    File.WriteAllBytes(dllPath, dllBytes);
                }
            }

            IntPtr handle = NativeLibrary.Load(dllPath);
            Reset = Bind<ShimResetDelegate>(handle, "shim_reset");
            SetOption = Bind<ShimSetOptionDelegate>(handle, "shim_set_option");
            SetInput = Bind<ShimSetInputDelegate>(handle, "shim_set_input");
            SetInputPort = Bind<ShimSetInputPortDelegate>(handle, "shim_set_input_port");
            SetMousePort = Bind<ShimSetMousePortDelegate>(handle, "shim_set_mouse_port");
            SendKey = Bind<ShimSendKeyDelegate>(handle, "shim_send_key");
            ClearKeyboard = Bind<ShimClearKeysDelegate>(handle, "shim_clear_keys");
            GetEnvCb = Bind<ShimGetPtrDelegate>(handle, "shim_get_env_cb");
            GetVideoCb = Bind<ShimGetPtrDelegate>(handle, "shim_get_video_cb");
            GetAudioSampleCb = Bind<ShimGetPtrDelegate>(handle, "shim_get_audio_sample_cb");
            GetAudioBatchCb = Bind<ShimGetPtrDelegate>(handle, "shim_get_audio_batch_cb");
            GetInputPollCb = Bind<ShimGetPtrDelegate>(handle, "shim_get_input_poll_cb");
            GetInputStateCb = Bind<ShimGetPtrDelegate>(handle, "shim_get_input_state_cb");
            ConsumeVideo = Bind<ShimConsumeVideoDelegate>(handle, "shim_consume_video");
            DrainAudio = Bind<ShimDrainAudioDelegate>(handle, "shim_drain_audio");
            GetRotation = Bind<ShimGetIntDelegate>(handle, "shim_get_rotation");
            ConsumeAvUpdate = Bind<ShimConsumeAvUpdateDelegate>(handle, "shim_consume_av_update");
            ConsumeMessage = Bind<ShimConsumeMessageDelegate>(handle, "shim_consume_message");
            HwInit = Bind<ShimHwInitDelegate>(handle, "shim_hw_init");
            HwDestroy = Bind<ShimHwDestroyDelegate>(handle, "shim_hw_destroy");
            SupportsNoGame = Bind<ShimGetIntDelegate>(handle, "shim_supports_no_game");
            DiskHasControl = Bind<ShimGetIntDelegate>(handle, "shim_disk_has_control");
            DiskGetEjectState = Bind<ShimGetIntDelegate>(handle, "shim_disk_get_eject_state");
            DiskSetEjectState = Bind<ShimDiskSetIntDelegate>(handle, "shim_disk_set_eject_state");
            DiskGetNumImages = Bind<ShimDiskGetUintDelegate>(handle, "shim_disk_get_num_images");
            DiskGetImageIndex = Bind<ShimDiskGetUintDelegate>(handle, "shim_disk_get_image_index");
            DiskSetImageIndex = Bind<ShimDiskSetUintDelegate>(handle, "shim_disk_set_image_index");
            DiskAddImageIndex = Bind<ShimGetIntDelegate>(handle, "shim_disk_add_image_index");
            DiskReplaceImageIndex = Bind<ShimDiskReplaceDelegate>(handle, "shim_disk_replace_image_index");
            DiskGetImageLabel = Bind<ShimDiskGetLabelDelegate>(handle, "shim_disk_get_image_label");
            GetLedSeenMask = Bind<ShimGetLedSeenMaskDelegate>(handle, "shim_get_led_seen_mask");
            GetLedState = Bind<ShimGetLedStateDelegate>(handle, "shim_get_led_state");

            _loaded = true;
        }
    }

    private static T Bind<T>(IntPtr handle, string exportName) where T : Delegate
    {
        IntPtr ptr = NativeLibrary.GetExport(handle, exportName);
        return Marshal.GetDelegateForFunctionPointer<T>(ptr);
    }

    private static bool BytesEqual(string path, byte[] expected)
    {
        try
        {
            var existing = File.ReadAllBytes(path);
            return existing.AsSpan().SequenceEqual(expected);
        }
        catch
        {
            return false;
        }
    }
}
