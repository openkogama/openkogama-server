namespace OpenKogama.Accounts;

public sealed record Activity(string Kind, string? Title, string? Address);

public sealed class Presence : IDisposable
{
    public const string Online = "online", Away = "away", Invisible = "invisible", Offline = "offline";
    static readonly TimeSpan Grace = TimeSpan.FromSeconds(20);
    static readonly TimeSpan Sweep = TimeSpan.FromSeconds(5);

    sealed class Entry
    {
        public string Status = Offline;
        public Activity? Activity;
        public int Waiting;
        public long Seen;
        public long Version = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        public TaskCompletionSource Change = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    readonly Dictionary<long, Entry> _entries = [];
    readonly Timer _timer;

    public Presence() => _timer = new Timer(_ => DropSilent(), null, Sweep, Sweep);

    public Action<long>? Left { get; set; }

    public (string Status, Activity? Activity) Of(long account)
    {
        lock (_entries)
            return _entries.TryGetValue(account, out Entry? entry) && entry.Status is Online or Away ? (entry.Status, entry.Activity) : (Offline, null);
    }

    public bool Arrive(long account, string status, Activity? activity)
    {
        lock (_entries)
        {
            Entry entry = Get(account);
            entry.Waiting++;
            bool changed = entry.Status != status || entry.Activity != activity;
            entry.Status = status;
            entry.Activity = activity;
            return changed;
        }
    }

    public void Depart(long account)
    {
        lock (_entries)
        {
            Entry entry = Get(account);
            entry.Waiting--;
            entry.Seen = Environment.TickCount64;
        }
    }

    public void Touch(long account)
    {
        TaskCompletionSource change;
        lock (_entries)
        {
            if (!_entries.TryGetValue(account, out Entry? entry)) return;
            entry.Version++;
            change = entry.Change;
            entry.Change = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        change.TrySetResult();
    }

    public long Version(long account)
    {
        lock (_entries) return Get(account).Version;
    }

    public async Task WaitAsync(long account, long known, TimeSpan limit)
    {
        Task change;
        lock (_entries)
        {
            Entry entry = Get(account);
            if (entry.Version != known) return;
            change = entry.Change.Task;
        }
        try
        {
            await change.WaitAsync(limit);
        }
        catch (TimeoutException)
        {
        }
    }

    public void Dispose() => _timer.Dispose();

    void DropSilent()
    {
        List<long> gone = [];
        lock (_entries)
        {
            long now = Environment.TickCount64;
            foreach ((long account, Entry entry) in _entries)
                if (entry.Waiting == 0 && now - entry.Seen > Grace.TotalMilliseconds) gone.Add(account);
            foreach (long account in gone) _entries.Remove(account);
        }
        foreach (long account in gone) Left?.Invoke(account);
    }

    Entry Get(long account)
    {
        if (!_entries.TryGetValue(account, out Entry? entry)) _entries[account] = entry = new Entry { Seen = Environment.TickCount64 };
        return entry;
    }
}
