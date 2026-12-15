using System.Text.Json;
using WinBuds.Core.Protocol.Common;
using Xunit;

namespace WinBuds.Tests;

public sealed class FeatureSyncTests
{
    [Fact]
    public void EveryScenarioInQuickBudsFixturePasses()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "feature_sync_scenarios.json");
        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(path));
        JsonElement scenarios = doc.RootElement.GetProperty("scenarios");
        Assert.True(scenarios.GetArrayLength() > 0);

        foreach (JsonElement sc in scenarios.EnumerateArray())
        {
            string name = sc.GetProperty("name").GetString() ?? "?";
            var engine = new FeatureSync();
            engine.Init(ParseValues(sc.GetProperty("init")));

            foreach (JsonElement ev in sc.GetProperty("events").EnumerateArray())
            {
                ulong now = ev.GetProperty("now").GetUInt64();
                string kind = ev.GetProperty("ev").GetString()!;
                IReadOnlyList<FeatureSyncOut> outs = kind switch
                {
                    "tap" => engine.Tap(ParseOperation(ev), now),
                    "ack" => engine.Ack(
                        ev.GetProperty("seq").GetUInt32(),
                        ev.TryGetProperty("status", out JsonElement st) ? st.GetByte() : (byte)0,
                        now),
                    "report" => engine.Report(
                        ParseValues(ev.GetProperty("values")),
                        ev.TryGetProperty("seq", out JsonElement sq) && sq.ValueKind == JsonValueKind.Number ? sq.GetUInt32() : null,
                        now,
                        ev.TryGetProperty("push", out JsonElement ps) && ps.GetBoolean()),
                    "tick" => engine.Tick(now),
                    "disconnect" => engine.Disconnect(now),
                    "reconnect" => engine.Reconnect(now),
                    _ => throw new InvalidOperationException($"{name}: unknown event {kind}")
                };

                string[] got = outs.Select(o => o.ToToken()).ToArray();
                string[] want = ev.GetProperty("expect").EnumerateArray().Select(x => x.GetString()!).ToArray();
                Assert.True(got.SequenceEqual(want), $"{name}: event={ev} got=[{string.Join(",", got)}] want=[{string.Join(",", want)}]");
            }
        }
    }

    private static List<(byte Id, byte Value)> ParseValues(JsonElement map)
    {
        var list = new List<(byte, byte)>();
        foreach (JsonProperty prop in map.EnumerateObject())
        {
            list.Add((byte.Parse(prop.Name), prop.Value.GetByte()));
        }
        return list;
    }

    private static FeatureSyncOperation ParseOperation(JsonElement ev)
    {
        var writes = new List<(byte, byte)>();
        foreach (JsonElement item in ev.GetProperty("writes").EnumerateArray())
        {
            writes.Add((item[0].GetByte(), item[1].GetByte()));
        }

        ConfirmMode confirm = ev.GetProperty("confirm").GetString() switch
        {
            "read" => ConfirmMode.Read,
            "push" => ConfirmMode.Push,
            "ack" => ConfirmMode.Ack,
            var other => throw new InvalidOperationException($"Unknown confirm mode {other}")
        };

        bool restarts = ev.TryGetProperty("restarts", out JsonElement r) && r.GetBoolean();
        return new FeatureSyncOperation(ev.GetProperty("key").GetByte(), writes, confirm, restarts);
    }
}
