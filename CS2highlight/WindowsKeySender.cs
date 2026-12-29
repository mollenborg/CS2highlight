using System.Runtime.InteropServices;

namespace CS2highlight;

/// <summary>
/// Sends key presses on Windows with SendInput using hardware scan codes,
/// which games (SDL/raw input) see like a real keyboard.
/// </summary>
public sealed class WindowsKeySender : IKeySender
{
    private const uint InputKeyboard = 1;
    private const uint KeyEventFExtended = 0x0001;
    private const uint KeyEventFKeyUp = 0x0002;
    private const uint KeyEventFScanCode = 0x0008;

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInput
    {
        public ushort Vk;
        public ushort Scan;
        public uint Flags;
        public uint Time;
        public IntPtr ExtraInfo;
    }

    // INPUT is a union; MOUSEINPUT is the largest member, so pad the union to its size
    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public KeyboardInput Keyboard;
        [FieldOffset(0)] private MousePadding _padding;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MousePadding
    {
        public int Dx, Dy;
        public uint MouseData, Flags, Time;
        public IntPtr ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        public uint Type;
        public InputUnion Data;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, Input[] inputs, int size);

    /// <summary>Set-1 scan codes. Numpad keys are not "extended", except numpad / (without the flag it is the main keyboard's key).</summary>
    private static ushort ScanCode(GameKey key) => key switch
    {
        GameKey.NumpadPlus => 0x4E,
        GameKey.Numpad5 => 0x4C,
        GameKey.NumpadDivide => 0x35,
        GameKey.NumpadDel => 0x53,
        GameKey.NumpadMultiply => 0x37,
        GameKey.Numpad0 => 0x52,
        _ => throw new ArgumentOutOfRangeException(nameof(key))
    };

    public string Description => "Windows (SendInput)";

    public void Press(GameKey key) => Send(key, false);

    public void Release(GameKey key) => Send(key, true);

    private static void Send(GameKey key, bool up)
    {
        var input = new Input
        {
            Type = InputKeyboard,
            Data = new InputUnion
            {
                Keyboard = new KeyboardInput
                {
                    Scan = ScanCode(key),
                    Flags = KeyEventFScanCode | (up ? KeyEventFKeyUp : 0)
                            | (key == GameKey.NumpadDivide ? KeyEventFExtended : 0)
                }
            }
        };

        if (SendInput(1, [input], Marshal.SizeOf<Input>()) != 1)
            throw new InvalidOperationException($"SendInput failed (error {Marshal.GetLastWin32Error()}).");
    }

    public void Dispose() { }
}
