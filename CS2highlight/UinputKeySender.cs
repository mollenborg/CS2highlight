using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace CS2highlight;

/// <summary>
/// A virtual keyboard made with the Linux kernel's uinput. The desktop sees it as a real keyboard, so the key presses
/// reach the focused window under Wayland too, without the desktop asking for permission.
/// It needs write access to /dev/uinput. Steam's own udev rules normally give that; see README, "Linux: Wayland".
/// If the program is closed hard, the kernel removes the keyboard and no key stays down.
/// </summary>
public sealed class UinputKeySender : IKeySender
{
    // linux/uinput.h and linux/input-event-codes.h
    private const nuint UiDevCreate = 0x5501, UiDevDestroy = 0x5502, UiDevSetup = 0x405C5503;
    private const nuint UiSetEvBit = 0x40045564, UiSetKeyBit = 0x40045565;
    private const ushort EvSyn = 0, EvKey = 1, BusVirtual = 6;
    private const int WriteOnly = 0x1, NonBlock = 0x800, CloseOnExec = 0x80000;

    [DllImport("libc", EntryPoint = "open", SetLastError = true)] private static extern int Open(string path, int flags);
    [DllImport("libc", EntryPoint = "close", SetLastError = true)] private static extern int Close(int fd);
    [DllImport("libc", EntryPoint = "write", SetLastError = true)] private static extern nint Write(int fd, byte[] data, nuint count);
    [DllImport("libc", EntryPoint = "ioctl", SetLastError = true)] private static extern int Ioctl(int fd, nuint request, nint value);
    [DllImport("libc", EntryPoint = "ioctl", SetLastError = true)] private static extern int Ioctl(int fd, nuint request, byte[] data);

    private int _fd;

    /// <summary>Throws a <see cref="Win32Exception"/> with the system's own text (e.g. "Permission denied").</summary>
    public UinputKeySender()
    {
        _fd = Open("/dev/uinput", WriteOnly | NonBlock | CloseOnExec);
        if (_fd < 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
        try
        {
            Check(Ioctl(_fd, UiSetEvBit, EvKey));
            foreach (var code in DeviceKeys) Check(Ioctl(_fd, UiSetKeyBit, code));
            Check(Ioctl(_fd, UiDevSetup, SetupBytes("CS2 Highlights virtual keyboard")));
            Check(Ioctl(_fd, UiDevCreate, 0));
        }
        catch
        {
            Close(_fd);
            throw;
        }
    }

    public string Description => "a virtual keyboard (/dev/uinput)";

    /// <summary>
    /// The keys the keyboard says it has: Esc to numpad . and numpad /. Only a device with the whole first row of key codes
    /// counts as a keyboard on Linux.
    /// </summary>
    private static IEnumerable<int> DeviceKeys => Enumerable.Range(1, 83).Append(98);

    /// <summary>The kernel's key codes (KEY_KP…).</summary>
    public static ushort KeyCode(GameKey key) => key switch
    {
        GameKey.NumpadPlus => 78,
        GameKey.Numpad5 => 76,
        GameKey.NumpadDivide => 98,
        GameKey.NumpadDel => 83,
        GameKey.NumpadMultiply => 55,
        GameKey.Numpad0 => 82,
        _ => throw new ArgumentOutOfRangeException(nameof(key))
    };

    /// <summary>struct uinput_setup: bus, vendor, product, version, name[80], ff_effects_max.</summary>
    public static byte[] SetupBytes(string name)
    {
        var data = new byte[92];
        BinaryPrimitives.WriteUInt16LittleEndian(data, BusVirtual);
        Encoding.ASCII.GetBytes(name).AsSpan().CopyTo(data.AsSpan(8, 79)); // the last byte stays 0
        return data;
    }

    /// <summary>
    /// Two struct input_event (64-bit: time 16 bytes, type, code, value): the key and the "report" that makes it count.
    /// The kernel fills in the time.
    /// </summary>
    public static byte[] EventBytes(GameKey key, bool press)
    {
        var data = new byte[48];
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(16), EvKey);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(18), KeyCode(key));
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(20), press ? 1 : 0);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(24 + 16), EvSyn);
        return data;
    }

    public void Press(GameKey key) => Send(key, true);

    public void Release(GameKey key) => Send(key, false);

    private void Send(GameKey key, bool press)
    {
        var data = EventBytes(key, press);
        if (Write(_fd, data, (nuint)data.Length) != data.Length)
            throw new InvalidOperationException("The virtual keyboard stopped working: " + new Win32Exception(Marshal.GetLastPInvokeError()).Message);
    }

    private static void Check(int result)
    {
        if (result < 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
    }

    public void Dispose()
    {
        if (_fd < 0) return;
        Ioctl(_fd, UiDevDestroy, 0);
        Close(_fd);
        _fd = -1;
    }
}
