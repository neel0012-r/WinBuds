using System.Buffers.Binary;
using System.Security.Principal;
using System.Text.Json;
using System.Text.Json.Serialization;
using WinBuds.Core.Protocol.Common;
using WinBuds.Core.Storage;

namespace WinBuds.Core.Ipc;

public static class IpcFrameCodec
{
    public const int MaxFrameBytes = 4 * 1024 * 1024;

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static string GetPipeName()
    {
        string sid = WindowsIdentity.GetCurrent().User?.Value ?? Environment.UserName;
        string safeSid = new string(sid.Select(c => char.IsLetterOrDigit(c) || c == '-' ? c : '_').ToArray());
        return $"WinBuds.Worker.Pipe.{safeSid}";
    }

    public static async Task WriteFrameAsync<T>(Stream stream, T payload, CancellationToken ct)
    {
        byte[] jsonBytes = JsonSerializer.SerializeToUtf8Bytes(payload, JsonOptions);
        if (jsonBytes.Length > MaxFrameBytes)
        {
            throw new InvalidOperationException($"IPC frame too large: {jsonBytes.Length} bytes");
        }

        byte[] lenPrefix = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(lenPrefix, jsonBytes.Length);
        await stream.WriteAsync(lenPrefix, ct).ConfigureAwait(false);
        await stream.WriteAsync(jsonBytes, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    public static async Task<T?> ReadFrameAsync<T>(Stream stream, CancellationToken ct)
    {
        byte[] lenBuf = new byte[4];
        int headerRead = await ReadExactAsync(stream, lenBuf, ct).ConfigureAwait(false);
        if (headerRead == 0)
        {
            return default;
        }
        if (headerRead < 4)
        {
            throw new EndOfStreamException("Truncated IPC frame header.");
        }

        int len = BinaryPrimitives.ReadInt32LittleEndian(lenBuf);
        if (len <= 0 || len > MaxFrameBytes)
        {
            throw new InvalidDataException($"Invalid IPC frame length: {len}");
        }

        byte[] body = new byte[len];
        int bodyRead = await ReadExactAsync(stream, body, ct).ConfigureAwait(false);
        if (bodyRead < len)
        {
            throw new EndOfStreamException($"Truncated IPC frame body ({bodyRead}/{len}).");
        }

        return JsonSerializer.Deserialize<T>(body, JsonOptions);
    }

    private static async Task<int> ReadExactAsync(Stream stream, byte[] buffer, CancellationToken ct)
    {
        int total = 0;
        while (total < buffer.Length)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(total, buffer.Length - total), ct).ConfigureAwait(false);
            if (read == 0)
            {
                return total;
            }
            total += read;
        }
        return total;
    }
}

public sealed class IpcSnapshot
{
    public CommonState Common { get; set; } = new();
    public BrandId? ActiveBrand { get; set; }
    public string? ActiveAddress { get; set; }
    public string StatusText { get; set; } = "Disconnected";
    public bool Connecting { get; set; }
    public string? LastNotice { get; set; }
    public long NoticeSeq { get; set; }
    public List<PairedDeviceDto> PairedDevices { get; set; } = [];
    public OppoUiState? Oppo { get; set; }
    public SoundcoreUiState? Soundcore { get; set; }
    public WinBudsSettings Settings { get; set; } = new();
}

public sealed class PairedDeviceDto
{
    public string Address { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public bool AudioConnected { get; set; }
    public BrandId? Brand { get; set; }
    public bool IsActive { get; set; }
    public bool IsRemembered { get; set; }
}

public sealed class DualDeviceDto
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public bool Connected { get; set; }
    public bool Priority { get; set; }
}

public sealed class EqPresetDto
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public bool IsCustom { get; set; }
    public List<double> Bands { get; set; } = [];
}

public sealed class GestureOptionDto
{
    public int ActionId { get; set; }
    public string Label { get; set; } = string.Empty;
}

public sealed class GestureRowDto
{
    public int GestureKind { get; set; }
    public string Label { get; set; } = string.Empty;
    public int? LeftAction { get; set; }
    public int? RightAction { get; set; }
    public List<GestureOptionDto> Options { get; set; } = [];
    public bool PerBud { get; set; }
    public string GroupKey { get; set; } = "buttons";
}

public sealed class ToggleRowDto
{
    public string Key { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string? Subtitle { get; set; }
    public bool Value { get; set; }
    public bool Busy { get; set; }
}

public sealed class ChoiceRowDto
{
    public string Key { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public int SelectedValue { get; set; }
    public List<KeyValuePair<int, string>> Choices { get; set; } = [];
}

public sealed class OppoUiState
{
    public string ModelName { get; set; } = string.Empty;
    public string? Firmware { get; set; }
    public int? AncLevel { get; set; }
    public List<int> AncLevels { get; set; } = [];
    public bool SupportsLowLatency { get; set; }
    public bool SupportsWearDetection { get; set; }
    public bool WearDetection { get; set; }
    public bool SupportsFindBuds { get; set; }
    public bool FindingBuds { get; set; }
    public bool SupportsWindNoise { get; set; }
    public bool WindNoise { get; set; }
    public bool SupportsDualConnection { get; set; }
    public bool DualConnection { get; set; }
    public int? EqSelectedPreset { get; set; }
    public List<EqPresetDto> EqPresets { get; set; } = [];
    public List<double> EqBandFreqs { get; set; } = [];
    public bool SupportsCustomEq { get; set; }
    public bool SupportsBassWave { get; set; }
    public bool BassWaveOn { get; set; }
    public int BassLevel { get; set; }
    public int BassMin { get; set; } = -6;
    public int BassMax { get; set; } = 6;
    public bool SupportsAlertVolume { get; set; }
    public int? AlertVolume { get; set; }
    public bool CanSetDualPriority { get; set; }
    public List<GestureRowDto> Gestures { get; set; } = [];
    public List<ToggleRowDto> ExtraToggles { get; set; } = [];
    public List<DualDeviceDto> DualDevices { get; set; } = [];
    public bool CanManageDualDevices { get; set; }
    public bool CanForgetDualDevices { get; set; }
    public HashSet<byte> BusyKeys { get; set; } = [];
}

public sealed class SoundcoreUiState
{
    public string ModelId { get; set; } = string.Empty;
    public string ModelName { get; set; } = string.Empty;
    public string? Firmware { get; set; }
    public string? Serial { get; set; }
    public int? AncIntensity { get; set; }
    public int MaxAncIntensity { get; set; }
    public int? EqPresetId { get; set; }
    public List<EqPresetDto> EqPresets { get; set; } = [];
    public List<double> CustomEqBands { get; set; } = [];
    public bool SupportsCustomEq { get; set; }
    public bool SupportsButtons { get; set; }
    public List<GestureRowDto> Buttons { get; set; } = [];
    public bool CanResetButtons { get; set; }
    public List<ToggleRowDto> Switches { get; set; } = [];
    public List<ChoiceRowDto> Choices { get; set; } = [];
    public bool SupportsDualConnection { get; set; }
    public bool DualConnection { get; set; }
    public List<DualDeviceDto> DualDevices { get; set; } = [];
}

public sealed class IpcCommand
{
    public string Action { get; set; } = string.Empty;
    public string? Address { get; set; }
    public string? Brand { get; set; }
    public string? Key { get; set; }
    public string? StringValue { get; set; }
    public bool? BoolValue { get; set; }
    public int? IntValue { get; set; }
    public int? SecondaryIntValue { get; set; }
    public List<double>? DoubleValues { get; set; }
}
