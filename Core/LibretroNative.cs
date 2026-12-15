using System;
using System.Runtime.InteropServices;

namespace OpenEmuWin.Core;

public static class LibretroNative
{
    public const uint RETRO_API_VERSION = 1;

    public const uint RETRO_DEVICE_NONE = 0;
    public const uint RETRO_DEVICE_JOYPAD = 1;
    public const uint RETRO_DEVICE_MOUSE = 2;
    public const uint RETRO_DEVICE_KEYBOARD = 3;
    public const uint RETRO_DEVICE_ANALOG = 5;

    public const uint RETRO_PIXEL_FORMAT_0RGB1555 = 0;
    public const uint RETRO_PIXEL_FORMAT_XRGB8888 = 1;
    public const uint RETRO_PIXEL_FORMAT_RGB565 = 2;

    public const uint RETRO_MEMORY_SAVE_RAM = 0;
    public const uint RETRO_MEMORY_RTC = 1;

    public const uint RETRO_ENVIRONMENT_SET_ROTATION = 1;
    public const uint RETRO_ENVIRONMENT_GET_OVERSCAN = 2;
    public const uint RETRO_ENVIRONMENT_GET_CAN_DUPE = 3;
    public const uint RETRO_ENVIRONMENT_SET_MESSAGE = 6;
    public const uint RETRO_ENVIRONMENT_SHUTDOWN = 7;
    public const uint RETRO_ENVIRONMENT_SET_PERFORMANCE_LEVEL = 8;
    public const uint RETRO_ENVIRONMENT_GET_SYSTEM_DIRECTORY = 9;
    public const uint RETRO_ENVIRONMENT_SET_PIXEL_FORMAT = 10;
    public const uint RETRO_ENVIRONMENT_SET_INPUT_DESCRIPTORS = 11;
    public const uint RETRO_ENVIRONMENT_GET_VARIABLE = 15;
    public const uint RETRO_ENVIRONMENT_SET_VARIABLES = 16;
    public const uint RETRO_ENVIRONMENT_GET_VARIABLE_UPDATE = 17;
    public const uint RETRO_ENVIRONMENT_SET_SUPPORT_NO_GAME = 18;
    public const uint RETRO_ENVIRONMENT_GET_LOG_INTERFACE = 27;
    public const uint RETRO_ENVIRONMENT_GET_CORE_ASSETS_DIRECTORY = 30;
    public const uint RETRO_ENVIRONMENT_GET_SAVE_DIRECTORY = 31;
    public const uint RETRO_ENVIRONMENT_SET_SYSTEM_AV_INFO = 32;
    public const uint RETRO_ENVIRONMENT_SET_CONTROLLER_INFO = 35;
    public const uint RETRO_ENVIRONMENT_SET_GEOMETRY = 37;
    public const uint RETRO_ENVIRONMENT_GET_LIBRETRO_PATH = 38;
    public const uint RETRO_ENVIRONMENT_GET_INPUT_BITMASKS = 51 | 0x10000;

    [StructLayout(LayoutKind.Sequential)]
    public struct RetroSystemInfo
    {
        public IntPtr LibraryName;
        public IntPtr LibraryVersion;
        public IntPtr ValidExtensions;
        [MarshalAs(UnmanagedType.I1)]
        public bool NeedFullpath;
        [MarshalAs(UnmanagedType.I1)]
        public bool BlockExtract;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct RetroGameGeometry
    {
        public uint BaseWidth;
        public uint BaseHeight;
        public uint MaxWidth;
        public uint MaxHeight;
        public float AspectRatio;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct RetroSystemTiming
    {
        public double Fps;
        public double SampleRate;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct RetroSystemAvInfo
    {
        public RetroGameGeometry Geometry;
        public RetroSystemTiming Timing;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct RetroGameInfo
    {
        public IntPtr Path;
        public IntPtr Data;
        public UIntPtr Size;
        public IntPtr Meta;
    }

    // Core -> Frontend callbacks
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    public delegate bool RetroEnvironmentCallback(uint cmd, IntPtr data);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate void RetroVideoRefreshCallback(IntPtr data, uint width, uint height, UIntPtr pitch);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate void RetroAudioSampleCallback(short left, short right);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate UIntPtr RetroAudioSampleBatchCallback(IntPtr data, UIntPtr frames);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate void RetroInputPollCallback();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate short RetroInputStateCallback(uint port, uint device, uint index, uint id);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate void RetroLogCallback(int level, IntPtr fmt);

    // Native callback registration functions (taking raw native C pointers from LibretroShim)
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate void RetroSetCallbackPtrDelegate(IntPtr cbPtr);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate void RetroVoidDelegate();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate uint RetroApiVersionDelegate();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate void RetroGetSystemInfoDelegate(ref RetroSystemInfo info);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate void RetroGetSystemAvInfoDelegate(ref RetroSystemAvInfo info);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate void RetroSetControllerPortDeviceDelegate(uint port, uint device);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    public delegate bool RetroLoadGameDelegate(ref RetroGameInfo game);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    public delegate bool RetroLoadGamePtrDelegate(IntPtr gamePtr);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate UIntPtr RetroSerializeSizeDelegate();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    public delegate bool RetroSerializeDelegate(IntPtr data, UIntPtr size);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    public delegate bool RetroUnserializeDelegate(IntPtr data, UIntPtr size);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate IntPtr RetroGetMemoryDataDelegate(uint id);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate UIntPtr RetroGetMemorySizeDelegate(uint id);
}
