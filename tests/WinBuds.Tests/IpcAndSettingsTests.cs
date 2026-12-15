using WinBuds.Core.Ipc;
using WinBuds.Core.Protocol.Common;
using WinBuds.Core.Storage;
using Xunit;

namespace WinBuds.Tests;

public sealed class IpcAndSettingsTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "WinBudsTests_" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task IpcFrameCodecRoundTripsSnapshotAndRejectsTruncatedFrames()
    {
        var snapshot = new IpcSnapshot
        {
            Common = new CommonState
            {
                Connected = true,
                Name = "OnePlus Buds 3",
                ModelId = "oneplus_buds_3",
                Noise = "anc",
                NoiseModes = ["off", "anc", "transp"],
                LowLatency = true,
                Battery = [new BatteryLevel(85, 100, false), new BatteryLevel(90, 100, false), new BatteryLevel(60, 100, true)],
                Wear = [WearState.InEar, WearState.InEar],
                Features = ["anc", "eq", "game"]
            },
            ActiveBrand = BrandId.Oppo,
            StatusText = "Connected"
        };

        using var ms = new MemoryStream();
        await IpcFrameCodec.WriteFrameAsync(ms, snapshot, CancellationToken.None);
        ms.Position = 0;

        IpcSnapshot? decoded = await IpcFrameCodec.ReadFrameAsync<IpcSnapshot>(ms, CancellationToken.None);
        Assert.NotNull(decoded);
        Assert.True(decoded!.Common.Connected);
        Assert.Equal("OnePlus Buds 3", decoded.Common.Name);
        Assert.Equal((byte)85, decoded.Common.Battery[0]?.Value);
        Assert.Equal(BrandId.Oppo, decoded.ActiveBrand);

        // Truncated frame should throw EndOfStreamException cleanly
        byte[] raw = ms.ToArray();
        using var truncated = new MemoryStream(raw[..(raw.Length - 3)]);
        await Assert.ThrowsAsync<EndOfStreamException>(() => IpcFrameCodec.ReadFrameAsync<IpcSnapshot>(truncated, CancellationToken.None));
    }

    [Fact]
    public void SettingsStorePersistsCaseLevelsAndRememberedAddressesWithoutDuplicates()
    {
        var store = new SettingsStore(_tempDir);
        store.SaveCaseLevel(0xAABBCCDDEEFFUL, 75);
        store.RememberAddress(0xAABBCCDDEEFFUL);
        store.RememberAddress(0xAABBCCDDEEFFUL);

        var reloaded = new SettingsStore(_tempDir);
        WinBudsSettings settings = reloaded.Load();
        Assert.Equal(75, settings.LastCaseLevels["AABBCCDDEEFF"]);
        Assert.Single(settings.RememberedAddresses);
        Assert.Equal("AABBCCDDEEFF", settings.RememberedAddresses[0]);
    }
}
