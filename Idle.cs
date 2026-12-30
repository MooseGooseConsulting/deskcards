using System;
using System.Drawing;
using System.Runtime.InteropServices;

namespace DeskCards;

/// <summary>
/// Time since someone last used the mouse or keyboard. Windows keeps its own count, but any chatty device
/// resets it: a mouse whose thumb paddle reports as a game controller holds it at zero for good.
/// </summary>
internal static class IdleWatch
{
    [StructLayout(LayoutKind.Sequential)] private struct Device { internal ushort Page, Usage; internal uint Flags; internal nint Target; }
    [StructLayout(LayoutKind.Sequential)] private struct Header { internal uint Type, Size; internal nint Device, Param; }
    [StructLayout(LayoutKind.Sequential)] private struct MouseInput { internal ushort Flags, Pad; internal uint Buttons, Raw; internal int X, Y; internal uint Extra; }
    [StructLayout(LayoutKind.Sequential)] private struct Input { internal Header Header; internal MouseInput Mouse; }

    [DllImport("user32.dll", SetLastError = true)] private static extern bool RegisterRawInputDevices(Device[] devices, uint count, uint size);
    [DllImport("user32.dll")] private static extern uint GetRawInputData(nint input, uint command, out Input data, ref uint size, uint header);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out Point point);
    [DllImport("shell32.dll")] private static extern int SHQueryUserNotificationState(out int state);
    [DllImport("powrprof.dll")] private static extern uint CallNtPowerInformation(int level, nint input, uint inputSize, out uint output, uint outputSize);

    private static long last = Environment.TickCount64;
    private static Point cursor;
    private static bool attached;

    /// <summary>Asks for mouse and keyboard input only, wherever it goes. Which key was pressed is never read.</summary>
    internal static void Attach(nint window) => attached = RegisterRawInputDevices(
        [new() { Page = 1, Usage = 2, Flags = 0x100, Target = window }, new() { Page = 1, Usage = 6, Flags = 0x100, Target = window }],
        2, (uint)Marshal.SizeOf<Device>());

    internal static void Detach()
    {
        attached = false;
        RegisterRawInputDevices([new() { Page = 1, Usage = 2, Flags = 1 }, new() { Page = 1, Usage = 6, Flags = 1 }], 2, (uint)Marshal.SizeOf<Device>());
    }

    /// <summary>True when a raw input message was a person doing something.</summary>
    internal static bool Read(nint input)
    {
        uint size = (uint)Marshal.SizeOf<Input>();
        uint read = GetRawInputData(input, 0x10000003, out Input data, ref size, (uint)Marshal.SizeOf<Header>());
        if (read == uint.MaxValue) return false;
        bool still = data.Header.Type == 0 && data.Mouse is { X: 0, Y: 0, Buttons: 0 };
        if (still) return false;
        last = Environment.TickCount64;
        return true;
    }

    internal static long Milliseconds
    {
        get
        {
            if (!attached) return Native.SystemIdleMilliseconds();
            // Input to an elevated window isn't passed on, but its pointer still moves.
            if (GetCursorPos(out var now) && now != cursor) { cursor = now; last = Environment.TickCount64; }
            return Environment.TickCount64 - last;
        }
    }

    /// <summary>False during a full-screen game or slideshow, on the lock screen, or while something such as a film or a call is keeping the screen on.</summary>
    internal static bool ScreenIsFree(bool ignoreVideo = false)
    {
        if (SHQueryUserNotificationState(out int state) == 0 && state is >= 1 and <= 4)
        {
            // Typing a password on the lock screen isn't passed on, so start counting afresh after it.
            if (state == 1) last = Environment.TickCount64;
            return false;
        }
        // Keys typed into a window run as administrator aren't passed on either. Someone may be typing there now.
        if (!ignoreVideo && Native.ForegroundIsElevated()) return false;
        return ignoreVideo || CallNtPowerInformation(16, 0, 0, out uint held, 4) != 0 || (held & 2) == 0;
    }
}
