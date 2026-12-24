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

    async Task TapAsync(GameKey key)
    {
        Press(key);
        try { await Task.Delay(80); }
        finally { Release(key); }
    }
}

public static class KeySender
{
    /// <summary>Windows: SendInput. Linux: X11 XTest (X11 sessions only, not Wayland).</summary>
    public static IKeySender Create() =>
        OperatingSystem.IsWindows() ? new WindowsKeySender() : new X11KeySender();
}
