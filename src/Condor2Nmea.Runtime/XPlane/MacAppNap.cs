using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Condor2Nmea.Runtime.XPlane;

/// <summary>
/// macOS slows down programs whose window is covered ("App Nap"). X-Plane usually covers the whole screen, so without
/// this the flight computer would only get data every few seconds.
/// </summary>
public static class MacAppNap
{
    // NSActivityUserInitiatedAllowingIdleSystemSleep | NSActivityLatencyCritical
    private const ulong Options = 0x00EFFFFFUL | 0xFF00000000UL;
    private static nint _activity;

    /// <summary>Tells macOS that this program is busy until it ends. Returns false on other systems or if it failed.</summary>
    public static bool Prevent(string reason)
    {
        if (!OperatingSystem.IsMacOS())
            return false;
        try
        {
            return Begin(reason);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
    }

    [SupportedOSPlatform("macos")]
    private static bool Begin(string reason)
    {
        if (_activity != 0)
            return true;
        NativeLibrary.Load("/System/Library/Frameworks/Foundation.framework/Foundation");
        var process = Send(objc_getClass("NSProcessInfo"), sel_registerName("processInfo"));
        var text = Send(objc_getClass("NSString"), sel_registerName("stringWithUTF8String:"), reason);
        var activity = Send(process, sel_registerName("beginActivityWithOptions:reason:"), Options, text);
        if (activity == 0)
            return false;
        _activity = Send(activity, sel_registerName("retain")); // the activity ends when the object is released
        return true;
    }

    private const string ObjC = "/usr/lib/libobjc.A.dylib";

    [DllImport(ObjC)]
    private static extern nint objc_getClass([MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    [DllImport(ObjC)]
    private static extern nint sel_registerName([MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern nint Send(nint receiver, nint selector);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern nint Send(nint receiver, nint selector, [MarshalAs(UnmanagedType.LPUTF8Str)] string text);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern nint Send(nint receiver, nint selector, ulong options, nint reason);
}
