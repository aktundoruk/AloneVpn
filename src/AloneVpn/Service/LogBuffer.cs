namespace AloneVpn.Service;

/// <summary>The most recent log lines, numbered so a client can ask for "everything after N".</summary>
internal sealed class LogBuffer(int capacity = 500)
{
    private readonly Queue<(long Sequence, string Line)> _lines = new();
    private readonly Lock _gate = new();
    private long _last;

    public void Add(string line)
    {
        var stamped = $"{DateTime.Now:HH:mm:ss} {line}";
        lock (_gate)
        {
            _lines.Enqueue((++_last, stamped));
            while (_lines.Count > capacity)
                _lines.Dequeue();
        }
    }

    public (long Last, List<string> Lines) After(long sequence)
    {
        lock (_gate)
            return (_last, _lines.Where(l => l.Sequence > sequence).Select(l => l.Line).ToList());
    }
}
