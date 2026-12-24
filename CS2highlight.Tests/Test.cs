using System.Reflection;

namespace CS2highlight.Tests;

/// <summary>The smallest possible test runner: every public static method without parameters is a test.</summary>
public static class Test
{
    public static int RunAll(params Type[] groups)
    {
        int passed = 0, failed = 0;
        foreach (var group in groups)
        foreach (var m in group.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly))
        {
            try
            {
                m.Invoke(null, null);
                passed++;
                Console.WriteLine($"  ok    {group.Name}.{m.Name}");
            }
            catch (TargetInvocationException ex)
            {
                failed++;
                Console.WriteLine($"  FAIL  {group.Name}.{m.Name}: {ex.InnerException?.Message}");
            }
        }
        Console.WriteLine($"{passed} passed, {failed} failed");
        return failed;
    }

    public static void Equal<T>(T expected, T actual, string what = "")
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new Exception($"{what} expected {expected}, got {actual}".Trim());
    }

    public static void True(bool ok, string what)
    {
        if (!ok) throw new Exception(what);
    }

    public static void Near(double expected, double actual, double tolerance, string what)
    {
        if (Math.Abs(expected - actual) > tolerance) throw new Exception($"{what}: expected {expected}, got {actual}");
    }
}
