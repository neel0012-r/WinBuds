using System.Text.Json.Serialization;

namespace WinBuds.Core.Protocol.Common;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum BrandId
{
    Oppo,
    Soundcore
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum WearState
{
    Unknown,
    InEar,
    Out,
    InCase
}

public sealed record BatteryLevel(byte Value, byte Max, bool Charging)
{
    public int Percent => Max == 0 ? 0 : Math.Clamp((int)Math.Round(Value * 100.0 / Max), 0, 100);
}

public sealed class CommonState
{
    public bool Connected { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? ModelId { get; set; }
    public BatteryLevel?[] Battery { get; set; } = [null, null, null];
    public WearState[] Wear { get; set; } = [WearState.Unknown, WearState.Unknown];
    public string? Noise { get; set; }
    public string? NoisePending { get; set; }
    public List<string> NoiseModes { get; set; } = [];
    public bool? LowLatency { get; set; }
    public HashSet<string> Features { get; set; } = new(StringComparer.Ordinal);
}

public abstract record DriverEffect
{
    public sealed record Send(byte[] Bytes) : DriverEffect;
    public sealed record Log(string Direction, byte[] Bytes, string? Human) : DriverEffect;
    public sealed record StateChanged() : DriverEffect;
    public sealed record Ready() : DriverEffect;
    public sealed record LidClose() : DriverEffect;
    public sealed record CaseUnknown() : DriverEffect;
    public sealed record Silent() : DriverEffect;
    public sealed record SaveSetting(string Key, string? JsonValue) : DriverEffect;
    public sealed record NoticeMessage(string Title, string Message, bool IsError) : DriverEffect;
}

public interface IBudsDriver
{
    BrandId Brand { get; }
    CommonState Common { get; }
    ulong? NextWakeMs { get; }
    IReadOnlyList<DriverEffect> OnConnected(ulong nowMs, string deviceName);
    IReadOnlyList<DriverEffect> OnBytes(ulong nowMs, uint unixSeconds, ReadOnlySpan<byte> bytes);
    IReadOnlyList<DriverEffect> OnTick(ulong nowMs);
    IReadOnlyList<DriverEffect> OnDisconnected(ulong nowMs);
    void ApplyCaseStandIn(byte level);
}

public sealed class WatchedDriver : IBudsDriver
{
    public const ulong SilentAfterMs = 8000;

    private readonly IBudsDriver _inner;
    private ulong? _silentDeadlineMs;

    public WatchedDriver(IBudsDriver inner)
    {
        _inner = inner;
    }

    public IBudsDriver Inner => _inner;
    public BrandId Brand => _inner.Brand;
    public CommonState Common => _inner.Common;

    public ulong? NextWakeMs
    {
        get
        {
            ulong? innerWake = _inner.NextWakeMs;
            if (_silentDeadlineMs is null) return innerWake;
            if (innerWake is null) return _silentDeadlineMs;
            return Math.Min(_silentDeadlineMs.Value, innerWake.Value);
        }
    }

    public IReadOnlyList<DriverEffect> OnConnected(ulong nowMs, string deviceName)
    {
        _silentDeadlineMs = nowMs + SilentAfterMs;
        return _inner.OnConnected(nowMs, deviceName);
    }

    public IReadOnlyList<DriverEffect> OnBytes(ulong nowMs, uint unixSeconds, ReadOnlySpan<byte> bytes)
    {
        if (!bytes.IsEmpty)
        {
            _silentDeadlineMs = null;
        }
        return _inner.OnBytes(nowMs, unixSeconds, bytes);
    }

    public IReadOnlyList<DriverEffect> OnTick(ulong nowMs)
    {
        var effects = new List<DriverEffect>(_inner.OnTick(nowMs));
        if (_silentDeadlineMs is { } deadline && nowMs >= deadline)
        {
            _silentDeadlineMs = null;
            effects.Add(new DriverEffect.Silent());
        }
        return effects;
    }

    public IReadOnlyList<DriverEffect> OnDisconnected(ulong nowMs)
    {
        _silentDeadlineMs = null;
        return _inner.OnDisconnected(nowMs);
    }

    public void ApplyCaseStandIn(byte level) => _inner.ApplyCaseStandIn(level);
}
