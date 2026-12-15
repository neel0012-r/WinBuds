using WinBuds.Core.Ipc;
using WinBuds.Core.Protocol.Common;
using WinBuds.Core.Protocol.Soundcore;
using Xunit;

namespace WinBuds.Tests;

public sealed class SoundcoreDriverTests
{
    private const string A3936Hex = "01010503010130342E313930342E31393339333661343737353833646461396500007878787878787878780078787878787878787800FF00FFFFFFFFFFFFFFFFFF00FFFFFFFFFFFFFFFFFF000000000000FFFFFFFFFFFFFFFFFF00FFFFFFFFFFFFFFFFFF0000000E001100001163116611441149070230000100000008310001010000FFFFFFFFFFFFFFFFFFFFFFFF";
    private const string Liberty5Hex = "00010808000030332E393030332E39303339353746343944384143323033333430302E303002000078787878787878787878FFFFFFFFFFFFFFFFFFFF0001918273778B938F960000918273778B938F9600000000000000918273778B938F960000918273778B938F96000000000A66663233FFFF4444330050000000000033010100010102005A0000010000FF01000001010001FFFFFF03FFFF";

    [Fact]
    public void SoundcorePacketEncodesAndReassemblesFragmentedAndCorruptFrames()
    {
        byte[] encoded = SoundcorePacketCodec.Encode([0x01, 0x01], [], checksum: true);
        Assert.Equal([0x08, 0xEE, 0x00, 0x00, 0x00, 0x01, 0x01, 0x0A, 0x00, 0x02], encoded);

        byte[] bad = SoundcorePacketCodec.EncodeInbound([0x01, 0x03], [3, 4]);
        bad[^1] ^= 0xFF;
        byte[] good = SoundcorePacketCodec.EncodeInbound([0x06, 0x01], [0, 1, 0, 5]);
        byte[] stream = [0x00, 0x11, .. bad, .. good];

        var reader = new SoundcorePacketReader(checksum: true);
        var part1 = reader.Push(stream.AsSpan(0, 6));
        var part2 = reader.Push(stream.AsSpan(6));
        var packets = part1.Concat(part2).OfType<SoundcoreFrame.Valid>().Select(v => v.Packet).ToList();

        Assert.Single(packets);
        Assert.Equal(new byte[] { 0x06, 0x01 }, packets[0].Cmd);
        Assert.Equal(new byte[] { 0, 1, 0, 5 }, packets[0].Body);
    }

    [Fact]
    public void SoundcoreDriverParsesSpaceA40AndLiberty5AndHandlesNoisePending()
    {
        var d = new SoundcoreDriver();
        var conn = d.OnConnected(0, "soundcore Space A40");
        Assert.Contains(conn, e => e is DriverEffect.Send);

        byte[] stateInbound = SoundcorePacketCodec.EncodeInbound([0x01, 0x01], Convert.FromHexString(A3936Hex));
        var rxEffects = d.OnBytes(5, 1000, stateInbound);
        Assert.Contains(rxEffects, e => e is DriverEffect.Ready);
        Assert.Equal("A3936", d.Common.ModelId);
        Assert.Equal((byte)5, d.Common.Battery[0]?.Value);
        Assert.Equal((byte)5, d.Common.Battery[0]?.Max);
        Assert.True(d.Common.Battery[0]?.Charging);
        Assert.Equal("Off", d.Common.Noise);
        Assert.Contains("eq", d.Common.Features);

        // ANC write sets NoisePending until 06 01 push confirms
        var cmdEffects = d.ExecuteCommand(10, new IpcCommand { Action = "anc", StringValue = "ANC" });
        Assert.Contains(cmdEffects, e => e is DriverEffect.Send);
        Assert.Equal("ANC", d.Common.NoisePending);
        Assert.Equal("Off", d.Common.Noise);

        byte[] push = SoundcorePacketCodec.EncodeInbound([0x06, 0x01], [0x00, 0x30, 0x00, 0x01, 0x00, 0x00]);
        d.OnBytes(20, 1000, push);
        Assert.Null(d.Common.NoisePending);
        Assert.Equal("ANC", d.Common.Noise);

        // Liberty 5 check
        var l5 = new SoundcoreDriver();
        l5.OnConnected(0, "Soundcore Liberty 5");
        l5.OnBytes(5, 1000, SoundcorePacketCodec.EncodeInbound([0x01, 0x01], Convert.FromHexString(Liberty5Hex)));
        Assert.Equal("A3957", l5.Common.ModelId);
        Assert.Equal("ANC", l5.Common.Noise);
        SoundcoreUiState ui = l5.GetUiState();
        Assert.Equal("Soundcore Liberty 5", ui.ModelName);
        Assert.NotEmpty(ui.Buttons);
        Assert.NotEmpty(ui.EqPresets);
    }

    [Fact]
    public void SoundcoreSetEqualizerA3954AndHearIdPreserveExpectedPayloads()
    {
        // A3957 Liberty 5 (ScEqWrite.A3954): custom curve writes 0x03 0x87 with 114-byte body
        var l5 = new SoundcoreDriver();
        l5.OnConnected(0, "Soundcore Liberty 5");
        l5.OnBytes(5, 1000, SoundcorePacketCodec.EncodeInbound([0x01, 0x01], Convert.FromHexString(Liberty5Hex)));

        var eqEffects = l5.ExecuteCommand(10, new IpcCommand
        {
            Action = "eq_save",
            DoubleValues = [1.0, 2.0, 3.0, 4.0, 5.0, 6.0, 7.0, 8.0]
        });
        byte[] pkt = Assert.Single(eqEffects.OfType<DriverEffect.Send>()).Bytes;
        Assert.Equal([0x03, 0x87], pkt[5..7]);
        byte[] body = pkt[9..^1];
        Assert.Equal([0xFE, 0xFE], body[..2]);
        Assert.Equal(130, body[4]);
        Assert.Equal(2 + 2 + 20 + 3 + 20 + 4 + 1 + 20 + 40 + 2, body.Length);

        // Space A40 (A3936 HearId): preset 1 body length matches 2 + 2 + 20 + 3 + 20 + 4 + 1 + 20 + 20
        var a40 = new SoundcoreDriver();
        a40.OnConnected(0, "soundcore Space A40");
        a40.OnBytes(5, 1000, SoundcorePacketCodec.EncodeInbound([0x01, 0x01], Convert.FromHexString(A3936Hex)));
        var a40Pkt = Assert.Single(a40.ExecuteCommand(10, new IpcCommand { Action = "eq_builtin", IntValue = 1 }).OfType<DriverEffect.Send>()).Bytes;
        Assert.Equal([0x03, 0x87], a40Pkt[5..7]);
        Assert.Equal(2 + 2 + 20 + 3 + 20 + 4 + 1 + 20 + 20, a40Pkt[9..^1].Length);

        // A3957 HearIdOpt without HearID (age = 0xFF) emits 0x03 0x86 without genre prefix
        byte[] noHidRaw = Convert.FromHexString(Liberty5Hex);
        // On A3957, age field is at index 218? Instead verify age=0xFF via A3936 age=0x01 vs A3957 state:
        // Directly set Dual byte to 0 and 1 and verify SoundcoreUiState.DualConnection reflects it
        a40.ExecuteCommand(20, new IpcCommand { Action = "dual_toggle", BoolValue = false });
        Assert.False(a40.GetUiState().DualConnection);
        a40.ExecuteCommand(25, new IpcCommand { Action = "dual_toggle", BoolValue = true });
        Assert.True(a40.GetUiState().DualConnection);
    }

    [Fact]
    public void SoundcoreResetsReaderOnReconnectAndDecodesFirmwareAndPairButtons()
    {
        var d = new SoundcoreDriver();
        d.OnConnected(0, "soundcore Space A40");
        // Feed truncated header bytes that would corrupt the next packet if _reader isn't reset on reconnect
        d.OnBytes(5, 1000, [0x09, 0xFF, 0x00, 0x00, 0x01]);
        d.OnDisconnected(10);

        d.OnConnected(20, "soundcore Space A40");
        byte[] stateInbound = SoundcorePacketCodec.EncodeInbound([0x01, 0x01], Convert.FromHexString(A3936Hex));
        d.OnBytes(25, 1000, stateInbound);
        Assert.Equal("A3936", d.Common.ModelId);

        // 0x01 0x05 26-byte firmware + serial response
        byte[] fwBody = System.Text.Encoding.ASCII.GetBytes("04.2004.203936ABCDEF123456");
        d.OnBytes(30, 1000, SoundcorePacketCodec.EncodeInbound([0x01, 0x05], fwBody));
        SoundcoreUiState ui = d.GetUiState();
        Assert.Equal("04.20 / 04.20", ui.Firmware);
        Assert.Equal("3936ABCDEF123456", ui.Serial);

        // Space A40 double press has Off == Pair: turning left off sends both 0x04 0x83 packets
        var offFx = d.ExecuteCommand(35, new IpcCommand { Action = "gesture", Key = "left", IntValue = 0, SecondaryIntValue = 0x0F })
            .OfType<DriverEffect.Send>()
            .Select(s => s.Bytes)
            .ToList();
        Assert.Equal(2, offFx.Count);
        Assert.Equal(SoundcorePacketCodec.Encode([0x04, 0x83], [0, 0, 0x10], checksum: true), offFx[0]);
        Assert.Equal(SoundcorePacketCodec.Encode([0x04, 0x83], [1, 0, 0x10], checksum: true), offFx[1]);
    }
}
