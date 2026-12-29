namespace CS2highlight.Tests;

/// <summary>The virtual keyboard's data must match the kernel's structures (linux/uinput.h, 64-bit).</summary>
public static class KeyTests
{
    public static void TheKeyEventIsWhatTheKernelExpects()
    {
        var press = UinputKeySender.EventBytes(GameKey.NumpadPlus, true);
        Test.Equal(48, press.Length, "two events of 24 bytes");
        Test.Equal("01004E0001000000", Convert.ToHexString(press, 16, 8), "EV_KEY, KEY_KPPLUS, down");
        Test.Equal("0000000000000000", Convert.ToHexString(press, 40, 8), "SYN_REPORT");
        Test.Equal("01004E0000000000", Convert.ToHexString(UinputKeySender.EventBytes(GameKey.NumpadPlus, false), 16, 8), "up");
    }

    public static void TheKeyboardHasANameAndABus()
    {
        var setup = UinputKeySender.SetupBytes("Test");
        Test.Equal(92, setup.Length, "struct uinput_setup");
        Test.Equal("0600", Convert.ToHexString(setup, 0, 2), "BUS_VIRTUAL");
        Test.Equal("5465737400", Convert.ToHexString(setup, 8, 5), "the name");
    }

    public static void EveryKeyHasItsOwnCode()
    {
        var keys = Enum.GetValues<GameKey>();
        Test.Equal(keys.Length, keys.Select(UinputKeySender.KeyCode).Distinct().Count(), "different codes");
    }
}
