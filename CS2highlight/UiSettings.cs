using System.Reflection;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;

namespace CS2highlight;

/// <summary>
/// Remembers the user's choices in a window: every named check box, radio button, number box and (editable)
/// text box, so they come back the next time the app starts. Saved in ui-settings.json next to the web settings,
/// one section per window. New controls are picked up automatically – they only need an x:Name.
/// </summary>
public static class UiSettings
{
    private static readonly string FilePath = Path.Combine(AppPaths.ConfigDir, "ui-settings.json");
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static void Load(object owner, params string[] skip)
    {
        var all = ReadFile();
        if (!all.TryGetValue(owner.GetType().Name, out var saved)) return;

        foreach (var (name, control) in Controls(owner, skip))
        {
            if (!saved.TryGetValue(name, out var value)) continue;
            try
            {
                switch (control)
                {
                    case ToggleButton t when value.ValueKind is JsonValueKind.True or JsonValueKind.False:
                        t.IsChecked = value.GetBoolean();
                        break;
                    case NumericUpDown n when value.ValueKind == JsonValueKind.Number:
                        var d = value.GetDecimal();
                        n.Value = Math.Clamp(d, n.Minimum, n.Maximum);
                        break;
                    case TextBox tb when value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } s:
                        tb.Text = s; // empty = keep the default (e.g. the guessed CS2 folder)
                        break;
                }
            }
            catch
            {
                // a value that does not fit any more is simply skipped
            }
        }
    }

    public static void Save(object owner, params string[] skip)
    {
        var values = new Dictionary<string, JsonElement>();
        foreach (var (name, control) in Controls(owner, skip))
        {
            object? v = control switch
            {
                ToggleButton t => t.IsChecked == true,
                NumericUpDown n => n.Value,
                TextBox tb => tb.Text ?? "",
                _ => null
            };
            if (v != null) values[name] = JsonSerializer.SerializeToElement(v);
        }

        var all = ReadFile();
        all[owner.GetType().Name] = values;
        try
        {
            Directory.CreateDirectory(AppPaths.ConfigDir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(all, JsonOptions));
        }
        catch
        {
            // settings are a convenience; never crash on them
        }
    }

    private const string ValuesSection = "_values";

    /// <summary>A loose saved value that has no control (e.g. the last demo folder); null if not saved.</summary>
    public static string? GetValue(string key)
    {
        var all = ReadFile();
        return all.TryGetValue(ValuesSection, out var v) && v.TryGetValue(key, out var e) &&
               e.ValueKind == JsonValueKind.String ? e.GetString() : null;
    }

    public static void SetValue(string key, string value)
    {
        var all = ReadFile();
        if (!all.TryGetValue(ValuesSection, out var v)) all[ValuesSection] = v = new();
        v[key] = JsonSerializer.SerializeToElement(value);
        try
        {
            Directory.CreateDirectory(AppPaths.ConfigDir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(all, JsonOptions));
        }
        catch
        {
            // settings are a convenience; never crash on them
        }
    }

    /// <summary>
    /// The named controls: the fields Avalonia generates for x:Name. Read-only text boxes (logs, instructions)
    /// are left out.
    /// </summary>
    private static IEnumerable<(string Name, Control Control)> Controls(object owner, string[] skip)
    {
        foreach (var f in owner.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
        {
            if (skip.Contains(f.Name)) continue;
            if (f.GetValue(owner) is not Control c) continue;
            if (c is TextBox { IsReadOnly: true }) continue;
            if (c is ToggleButton or NumericUpDown or TextBox) yield return (f.Name, c);
        }
    }

    private static Dictionary<string, Dictionary<string, JsonElement>> ReadFile()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, JsonElement>>>(File.ReadAllText(FilePath))
                       ?? new();
        }
        catch
        {
            // broken file: start over
        }
        return new();
    }
}
