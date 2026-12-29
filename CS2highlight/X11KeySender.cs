using System.Runtime.InteropServices;

namespace CS2highlight;

/// <summary>
/// Sends fake key presses to the focused window on X11 via the XTest extension
/// (libXtst, normally installed with X11). Under Wayland the desktop asks for permission or blocks the keys, so there it is
/// only the reserve for <see cref="UinputKeySender"/>.
/// </summary>
public sealed class X11KeySender : IKeySender
{
    /// <summary>X keysyms of the numpad keys.</summary>
    private static ulong Keysym(GameKey key) => key switch
    {
        GameKey.NumpadPlus => 0xFFAB, // KP_Add
        GameKey.Numpad5 => 0xFFB5, // KP_5
        GameKey.NumpadDivide => 0xFFAF, // KP_Divide
        GameKey.NumpadDel => 0xFF9F, // KP_Delete
        GameKey.NumpadMultiply => 0xFFAA, // KP_Multiply
        GameKey.Numpad0 => 0xFF9E, // KP_Insert
        _ => throw new ArgumentOutOfRangeException(nameof(key))
    };

    public const string WaylandHint =
        "Under Wayland the desktop may ask for permission or block the keys – see 'Linux: Wayland' in the README.";

    public string Description => "X11 (XTest)";

    public string? BlockedHint => KeySender.IsWayland ? WaylandHint : null;

    private IntPtr _display;

    [DllImport("libX11.so.6")] private static extern IntPtr XOpenDisplay(IntPtr name);
    [DllImport("libX11.so.6")] private static extern int XCloseDisplay(IntPtr display);
    [DllImport("libX11.so.6")] private static extern int XFlush(IntPtr display);
    [DllImport("libX11.so.6")] private static extern byte XKeysymToKeycode(IntPtr display, nuint keysym);
    [DllImport("libXtst.so.6")] private static extern int XTestFakeKeyEvent(IntPtr display, uint keycode, int isPress, nuint delay);

    public X11KeySender()
    {
        _display = XOpenDisplay(IntPtr.Zero);
        if (_display == IntPtr.Zero)
            throw new InvalidOperationException("Could not send keys: there is no X11 display. Under Wayland, give access to /dev/uinput – see 'Linux: Wayland' in the README.");
    }

    public void Press(GameKey key) => Send(Keysym(key), true);

    public void Release(GameKey key) => Send(Keysym(key), false);

    private void Send(ulong keysym, bool press)
    {
        var keycode = XKeysymToKeycode(_display, (nuint)keysym);
        if (keycode == 0) throw new InvalidOperationException($"No keycode for keysym 0x{keysym:X}.");
        XTestFakeKeyEvent(_display, keycode, press ? 1 : 0, 0);
        XFlush(_display);
    }

    public void Dispose()
    {
        if (_display == IntPtr.Zero) return;
        XCloseDisplay(_display);
        _display = IntPtr.Zero;
    }
}
