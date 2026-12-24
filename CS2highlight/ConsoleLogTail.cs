using System.Text;

namespace CS2highlight;

/// <summary>
/// Follows CS2's console log (written when CS2 runs with -condebug) and lets the caller wait for a line.
/// Only lines written after <see cref="Start"/> are considered.
/// </summary>
public sealed class ConsoleLogTail
{
    private readonly string[] _candidates;
    private string? _path;
    private long _position;
    private string _partial = "";

    public ConsoleLogTail(string[] candidates) => _candidates = candidates;

    /// <summary>Raised for every new line read from the log (for showing it in the UI).</summary>
    public event Action<string>? LineRead;

    public IReadOnlyList<string> Candidates => _candidates;

    /// <summary>The last <paramref name="count"/> lines of the log file, or empty if none.</summary>
    public IReadOnlyList<string> LastLines(int count)
    {
        var path = _path ?? FindNewest();
        if (path == null) return [];
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var start = Math.Max(0, fs.Length - 16 * 1024);
            fs.Seek(start, SeekOrigin.Begin);
            using var reader = new StreamReader(fs, Encoding.UTF8);
            var lines = reader.ReadToEnd().Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0).ToList();
            return lines.Skip(Math.Max(0, lines.Count - count)).ToList();
        }
        catch (IOException)
        {
            return [];
        }
    }

    /// <summary>The log file in use, or null if none was found yet.</summary>
    public string? Path => _path;

    /// <summary>Picks the most recently written candidate and skips what is already in it.</summary>
    public void Start()
    {
        _path = FindNewest();
        _position = _path != null ? new FileInfo(_path).Length : 0;
        _partial = "";
    }

    /// <summary>Waits until a line matching <paramref name="match"/> appears. Returns false on timeout.</summary>
    public async Task<bool> WaitForAsync(Func<string, bool> match, double timeoutSeconds, CancellationToken ct, int everyMs = 30)
    {
        var deadline = DateTime.UtcNow.AddSeconds(timeoutSeconds);
        do
        {
            foreach (var line in ReadNewLines())
            {
                LineRead?.Invoke(line);
                if (match(line)) return true;
            }
            await Task.Delay(everyMs, ct);
        } while (DateTime.UtcNow < deadline);
        return false;
    }

    private IEnumerable<string> ReadNewLines()
    {
        if (_path == null)
        {
            // The file does not exist until CS2 has been started with -condebug
            _path = FindNewest();
            _position = 0;
            if (_path == null) return [];
        }

        try
        {
            using var fs = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (fs.Length < _position) _position = 0; // file was truncated/recreated
            if (fs.Length == _position) return [];

            fs.Seek(_position, SeekOrigin.Begin);
            var buffer = new byte[fs.Length - _position];
            var read = fs.Read(buffer, 0, buffer.Length);
            _position += read;

            var text = _partial + Encoding.UTF8.GetString(buffer, 0, read);
            var lines = text.Split('\n');
            _partial = lines[^1]; // keep an unfinished last line for next time
            return lines[..^1].Select(l => l.TrimEnd('\r'));
        }
        catch (IOException)
        {
            return [];
        }
    }

    private string? FindNewest() =>
        _candidates.Where(File.Exists)
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .FirstOrDefault();
}
