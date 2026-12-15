namespace WinBuds.Core.Protocol.Common;

public enum ConfirmMode
{
    Read,
    Push,
    Ack
}

public enum ToastKind
{
    RefusedMissing,
    RefusedNow,
    NotChanged,
    NoAnswer
}

public static class ToastKindExtensions
{
    public static string ToTokenName(this ToastKind kind) => kind switch
    {
        ToastKind.RefusedMissing => "refused_missing",
        ToastKind.RefusedNow => "refused_now",
        ToastKind.NotChanged => "not_changed",
        ToastKind.NoAnswer => "no_answer",
        _ => "unknown"
    };
}

public sealed record FeatureSyncOperation(
    byte Key,
    IReadOnlyList<(byte Id, byte Value)> Writes,
    ConfirmMode Confirm,
    bool Restarts = false);

public abstract record FeatureSyncOut
{
    public sealed record Busy(byte Key, bool On) : FeatureSyncOut;
    public sealed record Send(byte Id, byte Value, uint Seq) : FeatureSyncOut;
    public sealed record Read(uint Seq) : FeatureSyncOut;
    public sealed record Changed(byte Id, byte Value) : FeatureSyncOut;
    public sealed record Toast(byte Key, ToastKind Kind) : FeatureSyncOut;

    public string ToToken() => this switch
    {
        Busy b => $"busy:{b.Key}:{(b.On ? "on" : "off")}",
        Send s => $"send:{s.Id}:{s.Value}:s{s.Seq}",
        Read r => $"read:s{r.Seq}",
        Changed c => $"changed:{c.Id}:{c.Value}",
        Toast t => $"toast:{t.Key}:{t.Kind.ToTokenName()}",
        _ => string.Empty
    };
}

public sealed class FeatureSync
{
    public const ulong AckMs = 3000;
    public const ulong WaitMs = 3000;
    public const ulong RestartMs = 15000;

    private enum Phase
    {
        Ack,
        Reply,
        Push,
        Restart
    }

    private sealed class ActiveOp
    {
        public required FeatureSyncOperation Op { get; init; }
        public int WriteIndex { get; set; }
        public Phase Phase { get; set; } = Phase.Ack;
        public uint Seq { get; set; }
        public ulong DeadlineMs { get; set; }
        public uint ReadSeq { get; set; }
        public uint Acked { get; set; }
        public bool Reconnected { get; set; }
        public bool Dropped { get; set; }
    }

    private readonly Dictionary<byte, byte> _values = [];
    private readonly HashSet<byte> _busyKeys = [];
    private readonly Queue<FeatureSyncOperation> _queue = [];
    private ActiveOp? _active;
    private uint _nextSeq = 1;

    public bool IsActive => _active is not null;
    public ulong? NextDeadlineMs => _active?.DeadlineMs;

    public void Init(IEnumerable<(byte Id, byte Value)> initialValues)
    {
        foreach ((byte id, byte value) in initialValues)
        {
            _values[id] = value;
        }
    }

    public byte? GetValue(byte id) => _values.TryGetValue(id, out byte value) ? value : null;
    public bool IsBusy(byte key) => _busyKeys.Contains(key);

    public IReadOnlyList<FeatureSyncOut> Tap(FeatureSyncOperation op, ulong nowMs)
    {
        if (!_busyKeys.Add(op.Key))
        {
            return [];
        }

        var outs = new List<FeatureSyncOut> { new FeatureSyncOut.Busy(op.Key, true) };
        if (_active is null)
        {
            Start(op, nowMs, outs);
        }
        else
        {
            _queue.Enqueue(op);
        }

        return outs;
    }

    public IReadOnlyList<FeatureSyncOut> Ack(uint seq, byte status, ulong nowMs)
    {
        var outs = new List<FeatureSyncOut>();
        if (_active is null) return outs;

        ActiveOp active = _active;
        if (active.Phase != Phase.Ack || seq != active.Seq)
        {
            return outs;
        }

        _active = null;

        if (status != 0)
        {
            outs.Add(new FeatureSyncOut.Toast(active.Op.Key, status == 1 ? ToastKind.RefusedMissing : ToastKind.RefusedNow));
            Stop(active, outs);
            if (active.Acked > 0)
            {
                outs.Add(new FeatureSyncOut.Read(NextSeq()));
            }
            StartNext(nowMs, outs);
            return outs;
        }

        active.Acked++;
        active.WriteIndex++;
        if (active.WriteIndex < active.Op.Writes.Count)
        {
            SendWrite(active, nowMs, outs);
            _active = active;
            return outs;
        }

        if (active.Op.Restarts)
        {
            active.Phase = Phase.Restart;
            active.DeadlineMs = nowMs + RestartMs;
            _active = active;
            return outs;
        }

        switch (active.Op.Confirm)
        {
            case ConfirmMode.Read:
                active.ReadSeq = NextSeq();
                active.Phase = Phase.Reply;
                active.DeadlineMs = nowMs + WaitMs;
                outs.Add(new FeatureSyncOut.Read(active.ReadSeq));
                _active = active;
                break;

            case ConfirmMode.Push:
            {
                byte? written = LastWrittenForKey(active.Op);
                if (written is not null && _values.TryGetValue(active.Op.Key, out byte current) && current == written.Value)
                {
                    Stop(active, outs);
                    StartNext(nowMs, outs);
                }
                else
                {
                    active.Phase = Phase.Push;
                    active.DeadlineMs = nowMs + WaitMs;
                    _active = active;
                }
                break;
            }

            case ConfirmMode.Ack:
                ApplyWrites(active, outs);
                Stop(active, outs);
                StartNext(nowMs, outs);
                break;
        }

        return outs;
    }

    public IReadOnlyList<FeatureSyncOut> Report(
        IReadOnlyList<(byte Id, byte Value)> values,
        uint? seq,
        ulong nowMs,
        bool push)
    {
        var outs = new List<FeatureSyncOut>();
        foreach ((byte id, byte value) in values.OrderBy(v => v.Id))
        {
            if (!_values.TryGetValue(id, out byte existing) || existing != value)
            {
                _values[id] = value;
                outs.Add(new FeatureSyncOut.Changed(id, value));
            }
        }

        if (_active is null) return outs;

        ActiveOp active = _active;
        bool confirms = active.Phase switch
        {
            Phase.Reply => seq is not null && seq.Value == active.ReadSeq,
            Phase.Push => push && values.Any(v => v.Id == active.Op.Key),
            Phase.Restart => active.Reconnected,
            Phase.Ack => false,
            _ => false
        };

        if (!confirms)
        {
            return outs;
        }

        _active = null;
        byte? written = LastWrittenForKey(active.Op);
        if (written is not null && (!_values.TryGetValue(active.Op.Key, out byte reported) || reported != written.Value))
        {
            outs.Add(new FeatureSyncOut.Toast(active.Op.Key, ToastKind.NotChanged));
        }

        Stop(active, outs);
        StartNext(nowMs, outs);
        return outs;
    }

    public IReadOnlyList<FeatureSyncOut> Tick(ulong nowMs)
    {
        var outs = new List<FeatureSyncOut>();
        if (_active is null) return outs;

        ActiveOp active = _active;
        if (nowMs < active.DeadlineMs)
        {
            return outs;
        }

        _active = null;
        if ((active.Phase == Phase.Restart && !active.Dropped) || active.Phase == Phase.Push)
        {
            active.ReadSeq = NextSeq();
            active.Phase = Phase.Reply;
            active.DeadlineMs = nowMs + WaitMs;
            outs.Add(new FeatureSyncOut.Read(active.ReadSeq));
            _active = active;
            return outs;
        }

        outs.Add(new FeatureSyncOut.Toast(active.Op.Key, ToastKind.NoAnswer));
        Stop(active, outs);
        StartNext(nowMs, outs);
        return outs;
    }

    public IReadOnlyList<FeatureSyncOut> Disconnect(ulong nowMs)
    {
        var outs = new List<FeatureSyncOut>();
        if (_active is { } active)
        {
            _active = null;
            if (active.Op.Restarts && active.Phase == Phase.Restart)
            {
                active.Dropped = true;
                _active = active;
            }
            else
            {
                outs.Add(new FeatureSyncOut.Toast(active.Op.Key, ToastKind.NoAnswer));
                Stop(active, outs);
            }
        }

        while (_queue.Count > 0)
        {
            FeatureSyncOperation queued = _queue.Dequeue();
            _busyKeys.Remove(queued.Key);
            outs.Add(new FeatureSyncOut.Busy(queued.Key, false));
        }

        return outs;
    }

    public IReadOnlyList<FeatureSyncOut> Reconnect(ulong nowMs)
    {
        if (_active is not null)
        {
            _active.Reconnected = true;
        }
        return [];
    }

    private uint NextSeq() => _nextSeq++;

    private void Start(FeatureSyncOperation op, ulong nowMs, List<FeatureSyncOut> outs)
    {
        var active = new ActiveOp { Op = op };
        SendWrite(active, nowMs, outs);
        _active = active;
    }

    private void SendWrite(ActiveOp active, ulong nowMs, List<FeatureSyncOut> outs)
    {
        (byte id, byte value) = active.Op.Writes[active.WriteIndex];
        active.Seq = NextSeq();
        active.Phase = Phase.Ack;
        active.DeadlineMs = nowMs + AckMs;
        outs.Add(new FeatureSyncOut.Send(id, value, active.Seq));
    }

    private void ApplyWrites(ActiveOp active, List<FeatureSyncOut> outs)
    {
        var collapsed = new SortedDictionary<byte, byte>();
        foreach ((byte id, byte value) in active.Op.Writes)
        {
            collapsed[id] = value;
        }

        foreach ((byte id, byte value) in collapsed)
        {
            if (!_values.TryGetValue(id, out byte existing) || existing != value)
            {
                _values[id] = value;
                outs.Add(new FeatureSyncOut.Changed(id, value));
            }
        }
    }

    private void Stop(ActiveOp active, List<FeatureSyncOut> outs)
    {
        _busyKeys.Remove(active.Op.Key);
        outs.Add(new FeatureSyncOut.Busy(active.Op.Key, false));
    }

    private void StartNext(ulong nowMs, List<FeatureSyncOut> outs)
    {
        if (_queue.Count > 0)
        {
            Start(_queue.Dequeue(), nowMs, outs);
        }
    }

    private static byte? LastWrittenForKey(FeatureSyncOperation op)
    {
        for (int i = op.Writes.Count - 1; i >= 0; i--)
        {
            if (op.Writes[i].Id == op.Key)
            {
                return op.Writes[i].Value;
            }
        }
        return null;
    }
}
