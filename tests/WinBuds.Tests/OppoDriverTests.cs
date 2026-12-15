using System.Text.Json;
using WinBuds.Core.Ipc;
using WinBuds.Core.Protocol.Common;
using WinBuds.Core.Protocol.Oppo;
using Xunit;

namespace WinBuds.Tests;

public sealed class OppoDriverTests
{
    [Fact]
    public void OppoFramerResyncsAcrossFragmentedAndCorruptedStreams()
    {
        byte[] pkt = OppoProtocol.BuildPacket(0x8106, 0xF0, [3, 1, 0x64, 2, 0x64, 3, 0xD0]);
        byte[] stream = [0x01, 0x02, 0xAA, 0x80, 0x80, 0x80, .. pkt, .. pkt];

        var framer = new OppoFramer();
        var part1 = framer.Push(stream.AsSpan(0, 11));
        Assert.Empty(part1);

        var part2 = framer.Push(stream.AsSpan(11));
        Assert.Equal(2, part2.Count);
        Assert.Equal((ushort)0x8106, OppoProtocol.CmdOf(part2[0]));
        Assert.Equal(new byte[] { 3, 1, 0x64, 2, 0x64, 3, 0xD0 }, OppoProtocol.PayloadOf(part2[0]).ToArray());
    }

    [Fact]
    public void OppoFramerJoinsMultiSliceFrames()
    {
        byte[] payload = Enumerable.Range(0, 300).Select(i => (byte)i).ToArray();
        byte[] fullMsg = [0x15, 0x81, 0x04, 0x2C, 0x01, .. payload];

        static byte[] Slice(byte kind, byte fsn, ReadOnlySpan<byte> data)
            => [0xAA, (byte)(3 + data.Length), kind, 0x00, fsn, .. data];

        var framer = new OppoFramer();
        byte[] stream =
        [
            .. Slice(1, 0, fullMsg.AsSpan(0, 100)),
            .. Slice(2, 1, fullMsg.AsSpan(100, 100)),
            .. Slice(3, 2, fullMsg.AsSpan(200))
        ];

        var packets = framer.Push(stream);
        Assert.Single(packets);
        Assert.Equal((ushort)0x8115, OppoProtocol.CmdOf(packets[0]));
        Assert.Equal(payload, OppoProtocol.PayloadOf(packets[0]).ToArray());
    }

    [Fact]
    public void RowRulesMatchQuickBudsRealDeviceFixtures()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "row_fixtures.json");
        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(path));
        string[] homeKeys = ["wind", "game", "hires", "spatial", "golden", "eq", "dual", "anc", "earbuds"];

        foreach (JsonElement f in doc.RootElement.GetProperty("fixtures").EnumerateArray())
        {
            string modelName = f.GetProperty("model").GetString()!;
            JsonElement? model = ModelCatalog.FindModel(null, modelName);
            Assert.True(model.HasValue, $"Model not found in models.json: {modelName}");

            ushort[] bitmap = f.GetProperty("capabilities").GetString()!
                .Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Select(h => Convert.ToUInt16(h, 16))
                .ToArray();

            var asked = RowRules.AskIds(model);
            var reply = new Dictionary<byte, byte>();
            foreach (string entry in f.GetProperty("features").GetString()!.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                string[] kv = entry.Split('=');
                if (kv.Length == 2 &&
                    byte.TryParse(kv[0], System.Globalization.NumberStyles.HexNumber, null, out byte id) &&
                    byte.TryParse(kv[1], out byte val) &&
                    asked.Contains(id))
                {
                    reply[id] = val;
                }
            }

            HashSet<string> got = RowRules.GetRows(new RowRulesInput
            {
                Model = model,
                Reply = reply,
                Bitmap = bitmap
            });

            var expected = f.GetProperty("expect").EnumerateArray().Select(x => x.GetString()!).ToHashSet();
            var uncertain = f.GetProperty("uncertain").EnumerateArray().Select(x => x.GetString()!).ToHashSet();

            foreach (string key in homeKeys.Where(k => !uncertain.Contains(k)))
            {
                Assert.True(
                    got.Contains(key) == expected.Contains(key),
                    $"{modelName} report {f.GetProperty("report")}: row '{key}' got={got.Contains(key)} expected={expected.Contains(key)}");
            }
        }
    }

    [Fact]
    public void OppoDriverHandlesInitBatteryWearLidCloseAndAncCommands()
    {
        var driver = new OppoDriver();
        var connectEffects = driver.OnConnected(0, "OnePlus Buds 4");
        Assert.Contains(connectEffects, e => e is DriverEffect.StateChanged);

        // Advance past init 300ms wait -> sends handshake (0x0100)
        var tickEffects = driver.OnTick(300);
        Assert.Contains(tickEffects, e => e is DriverEffect.Send s && OppoProtocol.CmdOf(s.Bytes) == 0x0100);

        // Feed battery packet (L=80%, R=90% charging, Case=75%)
        byte[] batPkt = OppoProtocol.BuildPacket(0x8106, 0xF0, [0x00, 0x03, 0x01, 0x50, 0x02, 0xDA, 0x03, 0x4B]);
        var batEffects = driver.OnBytes(400, 1000, batPkt);
        Assert.Contains(batEffects, e => e is DriverEffect.StateChanged);
        Assert.Equal((byte)80, driver.Common.Battery[0]?.Value);
        Assert.Equal((byte)90, driver.Common.Battery[1]?.Value);
        Assert.True(driver.Common.Battery[1]?.Charging);
        Assert.Equal((byte)75, driver.Common.Battery[2]?.Value);

        // Feed product ID 065414 (OnePlus Buds 4) and all-zero lid close wear push
        byte[] pidPkt = OppoProtocol.BuildPacket(0x8103, 0x01, [0x00, 0x14, 0x54, 0x06]);
        driver.OnBytes(450, 1000, pidPkt);
        Assert.Equal("065414", driver.Common.ModelId);

        byte[] lidClose = OppoProtocol.BuildPacket(OppoTypes.EvtPush, 0x02, [0x02, 0x03, 0x01, 0x00, 0x02, 0x00, 0x03, 0x00]);
        var lidEffects = driver.OnBytes(500, 1000, lidClose);
        Assert.Contains(lidEffects, e => e is DriverEffect.LidClose);
    }

    [Fact]
    public void OppoDriverSupportsCustomEqSelectionMinFirmwareSparseGesturesAndNonEngineRefusal()
    {
        static void CompleteInit(OppoDriver d, byte[] pidBytes, bool emptyGestures = false)
        {
            d.OnTick(300); // sends 0x0100
            byte[] allCaps = [0x00, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF];
            d.OnBytes(310, 1000, OppoProtocol.BuildPacket(0x8100, 0x01, allCaps));
            d.OnBytes(320, 1000, OppoProtocol.BuildPacket(0x8103, 0x02, pidBytes));
            d.OnBytes(330, 1000, OppoProtocol.BuildPacket(0x8200, 0x03, [0x00, 0x01, 0x01]));
            if (emptyGestures) d.OnBytes(335, 1000, OppoProtocol.BuildPacket(0x8108, 0x04, [0x00]));
            for (int step = 0; step < 30 && d.NextWakeMs is { } w; step++)
            {
                d.OnTick(w);
            }
        }

        var driver = new OppoDriver();
        driver.OnConnected(0, "OnePlus Buds 4");
        CompleteInit(driver, [0x00, 0x14, 0x54, 0x06]);

        // Custom EQ list push (1 preset id=7 "Warm", selected=false)
        byte[] customName = System.Text.Encoding.UTF8.GetBytes("Warm");
        var pl = new List<byte> { 0x00, 0x01, 0x00, 0xFA, 0x06, 0x07, (byte)customName.Length };
        pl.AddRange(customName);
        pl.Add(0x06); // 6 bands
        foreach (ushort hz in OppoTypes.DefaultEqFreqs)
        {
            pl.Add((byte)(hz & 0xFF));
            pl.Add((byte)(hz >> 8));
            pl.Add(0x02);
        }
        driver.OnBytes(720, 1000, OppoProtocol.BuildPacket(0x8122, 0x05, [.. pl]));

        // Selecting a custom preset by eq_builtin id must send CmdSaveCustomEq (0x0418), not CmdSetEq (0x0406)
        var eqCmdEffects = driver.ExecuteCommand(750, new IpcCommand { Action = "eq_builtin", IntValue = 7 });
        Assert.Contains(eqCmdEffects, e => e is DriverEffect.Send s && OppoProtocol.CmdOf(s.Bytes) == OppoTypes.CmdSaveCustomEq);

        // Drain the EQ re-read wait chain before issuing the next command
        for (int s = 0; s < 20 && driver.NextWakeMs is { } w && w < 5000; s++)
        {
            driver.OnTick(w);
        }

        // Non-engine feature refusal (status != 0) must emit a NoticeMessage
        var featEffects = driver.ExecuteCommand(5000, new IpcCommand { Action = "feature", Key = "wear", BoolValue = true });
        var sentFeat = Assert.Single(featEffects.OfType<DriverEffect.Send>(), s => OppoProtocol.CmdOf(s.Bytes) == OppoTypes.CmdSetFeature);
        byte seq = OppoProtocol.SeqOf(sentFeat.Bytes);
        var ackEffects = driver.OnBytes(850, 1000, OppoProtocol.BuildPacket(OppoTypes.CmdSetFeature | 0x8000, seq, [0x02]));
        Assert.Contains(ackEffects, e => e is DriverEffect.NoticeMessage);

        // Sparse gesture model (realme Buds Air Pro 043202): inserting previously absent binding creates entry and sends 0x0401
        var sparse = new OppoDriver();
        sparse.OnConnected(0, "realme Buds Air Pro");
        CompleteInit(sparse, [0x00, 0x02, 0x32, 0x04], emptyGestures: true);
        var gEffects = sparse.ExecuteCommand(750, new IpcCommand { Action = "gesture", Key = "left", IntValue = 2, SecondaryIntValue = 0x01 });
        Assert.Contains(gEffects, e => e is DriverEffect.Send s && OppoProtocol.CmdOf(s.Bytes) == OppoTypes.CmdSetKeyFunction);
    }
}
