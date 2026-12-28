using System.Runtime.InteropServices;
using Avalonia.Platform;
using Microsoft.Extensions.Logging;

namespace QueryLens.Desktop.Services;

/// <summary>
/// macOS ignores window icons, and without an .app bundle the Dock shows a generic one, so the icon is
/// handed to AppKit directly.
/// </summary>
internal static class DockIcon
{
    private const string ObjC = "/usr/lib/libobjc.A.dylib";

    [DllImport(ObjC)] private static extern IntPtr objc_getClass(string name);
    [DllImport(ObjC)] private static extern IntPtr sel_registerName(string name);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr Send(IntPtr target, IntPtr selector);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr Send(IntPtr target, IntPtr selector, IntPtr argument);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr Send(IntPtr target, IntPtr selector, byte[] bytes, nint length);

    public static void Set(ILogger logger)
    {
        if (!OperatingSystem.IsMacOS()) return;
        try
        {
            using var stream = AssetLoader.Open(new Uri("avares://QueryLens.Desktop/Assets/icon.png"));
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            var bytes = memory.ToArray();

            var data = Send(objc_getClass("NSData"), sel_registerName("dataWithBytes:length:"), bytes, bytes.Length);
            var image = Send(Send(objc_getClass("NSImage"), sel_registerName("alloc")), sel_registerName("initWithData:"), data);
            if (image == IntPtr.Zero) return;
            var application = Send(objc_getClass("NSApplication"), sel_registerName("sharedApplication"));
            Send(application, sel_registerName("setApplicationIconImage:"), image);
            Send(image, sel_registerName("release"));
        }
        // A missing icon must never stop the app from starting.
        catch (Exception e) { logger.LogWarning(e, "Setting the Dock icon failed"); }
    }
}
