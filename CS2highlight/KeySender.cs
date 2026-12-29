using System.ComponentModel;

namespace CS2highlight;

/// <summary>The keys the auto-player presses in CS2 (bound in cs2hl.cfg).</summary>
public enum GameKey
{
    /// <summary>Numpad + → next clip (seek on press, set view on release).</summary>
    NumpadPlus,

    /// <summary>Numpad 5 → re-apply the current clip's view.</summary>
    Numpad5,

    /// <summary>Numpad / → next view inside the clip.</summary>
    NumpadDivide,

    /// <summary>Numpad . / Del → stop the demo (disconnect).</summary>
    NumpadDel,

    /// <summary>Numpad * → pause the demo (silent while the intro/outro is recorded).</summary>
    NumpadMultiply,

    /// <summary>Numpad 0 / Ins → resume the demo.</summary>
    Numpad0
}

/// <summary>Sends fake key presses to the focused window (CS2).</summary>
public interface IKeySender : IDisposable
{
    void Press(GameKey key);
    void Release(GameKey key);

    /// <summary>How the keys are sent, for the log.</summary>
    string Description { get; }

    /// <summary>What can stop the keys from reaching CS2, for the error text. Null = nothing known.</summary>
    string? BlockedHint => null;

    async Task TapAsync(GameKey key)
    {
        Press(key);
        try { await Task.Delay(80); }
        finally { Release(key); }
    }
}

public static class KeySender
{
    /// <summary>
    /// Windows: SendInput. Linux under Wayland: a virtual keyboard, or XTest if there is no access to /dev/uinput.
    /// Linux with X11: XTest, which needs no access and also works in a remote desktop session (the virtual keyboard
    /// would type on the computer's own screen).
    /// </summary>
    public static IKeySender Create(Action<string> log)
    {
        var sender = CreateSender(log);
        log($"Keys are sent through {sender.Description}.");
        return sender;
    }

    private static IKeySender CreateSender(Action<string> log)
    {
        if (OperatingSystem.IsWindows()) return new WindowsKeySender();
        if (!IsWayland) return new X11KeySender();
        try
        {
            return new UinputKeySender();
        }
        catch (Win32Exception ex)
        {
            log($"NOTE: cannot use /dev/uinput ({ex.Message}). {X11KeySender.WaylandHint}");
            return new X11KeySender();
        }
    }

    public static bool IsWayland =>
        OperatingSystem.IsLinux() &&
        (Environment.GetEnvironmentVariable("XDG_SESSION_TYPE") is { Length: > 0 } session
            ? session.Equals("wayland", StringComparison.OrdinalIgnoreCase)
            : !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")));
}
