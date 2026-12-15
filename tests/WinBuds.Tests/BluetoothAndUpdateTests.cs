using WinBuds.Core.Bluetooth;
using WinBuds.Core.Protocol.Common;
using WinBuds.Core.Updates;
using Xunit;

namespace WinBuds.Tests;

public sealed class BluetoothAndUpdateTests
{
    [Fact]
    public void BrandDetectorIdentifiesOppoAndSoundcoreFromServicesAndNames()
    {
        Guid oppo079A = BrandDetector.ToGuid(BrandDetector.OppoServices[0]);
        UInt128 scUuid = ((UInt128)0x0CF12D31_FAC3_4553UL << 64) | 0xBD80_D6832E712345UL;

        Assert.Equal(BrandId.Oppo, BrandDetector.Detect([oppo079A], "My Earbuds"));
        Assert.Equal(BrandId.Soundcore, BrandDetector.Detect([BrandDetector.ToGuid(scUuid)], "Renamed"));
        Assert.Equal(BrandId.Soundcore, BrandDetector.Detect([], "Soundcore Space A40"));
        Assert.Null(BrandDetector.Detect([], "Generic Keyboard"));
    }

    [Fact]
    public void SdpParserExtractsServiceUuidsAndRfcommChannelFromBinaryBlob()
    {
        // Construct a valid SDP record sequence:
        // Attr 0x0001 (ServiceClassIDList): Seq [ UUID16 0x1101 ]
        // Attr 0x0004 (ProtocolDescriptorList): Seq [ Seq [ UUID16 0x0100 ], Seq [ UUID16 0x0003, Uint8 7 ] ]
        byte[] sdpRecord =
        [
            0x35, 0x19, // Seq len 25 (3 + 5 + 3 + 14)
            0x09, 0x00, 0x01, // Uint16 0x0001
            0x35, 0x03, 0x19, 0x11, 0x01, // Seq [ UUID16 0x1101 ]
            0x09, 0x00, 0x04, // Uint16 0x0004
            0x35, 0x0C, // Seq len 12
                0x35, 0x03, 0x19, 0x01, 0x00, // Seq [ UUID16 0x0100 ]
                0x35, 0x05, 0x19, 0x00, 0x03, 0x08, 0x07 // Seq [ UUID16 0x0003, Uint8 7 ]
        ];

        List<SdpService> services = SdpParser.ParseServices(sdpRecord);
        Assert.Single(services);
        Assert.Equal((byte)7, services[0].Channel);
        Assert.Contains(BrandDetector.PlainSpp, services[0].Classes);
        Assert.Equal((byte)7, SdpParser.FindChannel(services, BrandId.Soundcore));
    }

    [Fact]
    public void UpdateCheckerComparesSemanticVersionsAndSelectsDeltaOrFullAsset()
    {
        Assert.True(UpdateChecker.IsNewerVersion("v1.2.0", "1.0.0"));
        Assert.False(UpdateChecker.IsNewerVersion("v1.0.0", "1.0.0"));
        Assert.False(UpdateChecker.IsNewerVersion("v0.9.9", "1.0.0"));

        var releaseJson = """
        {
          "tag_name": "v1.1.0",
          "html_url": "https://github.com/neel0012-r/WinBuds/releases/tag/v1.1.0",
          "assets": [
            { "name": "WinBuds-app.zip", "browser_download_url": "https://example.com/WinBuds-app.zip", "size": 1200000 },
            { "name": "WinBuds-win-x64.zip", "browser_download_url": "https://example.com/WinBuds-win-x64.zip", "size": 75000000 }
          ]
        }
        """;

        UpdateReleaseInfo? deltaPick = UpdateChecker.ParseRelease(releaseJson, "1.0.0", runtimeMatches: true);
        Assert.NotNull(deltaPick);
        Assert.True(deltaPick!.IsUpdateAvailable);
        Assert.Equal("WinBuds-app.zip", deltaPick.AssetName);

        UpdateReleaseInfo? fullPick = UpdateChecker.ParseRelease(releaseJson, "1.0.0", runtimeMatches: false);
        Assert.NotNull(fullPick);
        Assert.Equal("WinBuds-win-x64.zip", fullPick!.AssetName);
    }
}
