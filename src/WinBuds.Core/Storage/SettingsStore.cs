using System.Text.Json;

namespace WinBuds.Core.Storage;

public sealed class WinBudsSettings
{
    public const string DefaultRepoSlug = "neel0012-r/WinBuds";
    public const string AppVersion = "1.0.0";

    public bool AutoConnectOnWake { get; set; } = true;
    public bool ShowQuickPanelOnTrayClick { get; set; } = true;
    public bool ShowBatteryNotifications { get; set; } = true;
    public bool ShowConnectNotifications { get; set; } = true;
    public bool AutoCheckUpdates { get; set; } = true;
    public string RepoSlug { get; set; } = DefaultRepoSlug;
    public string? LastConnectedAddress { get; set; }
    public string? ManualModelId { get; set; }
    public Dictionary<string, int> LastCaseLevels { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> RememberedAddresses { get; set; } = [];
    public Dictionary<string, string> PreferredBrands { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly string _filePath;
    private readonly object _gate = new();

    public SettingsStore(string? directoryPath = null)
    {
        string dir = directoryPath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "WinBuds");
        _filePath = Path.Combine(dir, "settings.json");
    }

    public string FilePath => _filePath;

    public static string FormatMac(ulong addr) => $"{addr:X12}";

    public WinBudsSettings Load()
    {
        lock (_gate)
        {
            if (!File.Exists(_filePath))
            {
                return new WinBudsSettings();
            }

            try
            {
                string json = File.ReadAllText(_filePath);
                WinBudsSettings? loaded = JsonSerializer.Deserialize<WinBudsSettings>(json, JsonOptions);
                if (loaded is null) return new WinBudsSettings();

                loaded.LastCaseLevels = new Dictionary<string, int>(loaded.LastCaseLevels ?? [], StringComparer.OrdinalIgnoreCase);
                loaded.RememberedAddresses ??= [];
                loaded.PreferredBrands = new Dictionary<string, string>(loaded.PreferredBrands ?? [], StringComparer.OrdinalIgnoreCase);
                if (string.IsNullOrWhiteSpace(loaded.RepoSlug))
                {
                    loaded.RepoSlug = WinBudsSettings.DefaultRepoSlug;
                }
                return loaded;
            }
            catch
            {
                return new WinBudsSettings();
            }
        }
    }

    public void Save(WinBudsSettings settings)
    {
        lock (_gate)
        {
            string? dir = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            string tempPath = _filePath + ".tmp";
            string json = JsonSerializer.Serialize(settings, JsonOptions);
            File.WriteAllText(tempPath, json);
            File.Move(tempPath, _filePath, overwrite: true);
        }
    }

    public void Update(Action<WinBudsSettings> mutator)
    {
        lock (_gate)
        {
            WinBudsSettings settings = Load();
            mutator(settings);
            Save(settings);
        }
    }

    public void SaveCaseLevel(ulong address, int level)
    {
        if (address == 0 || level <= 0) return;
        string mac = FormatMac(address);
        Update(s => s.LastCaseLevels[mac] = level);
    }

    public int? GetCaseLevel(ulong address)
    {
        if (address == 0) return null;
        string mac = FormatMac(address);
        WinBudsSettings s = Load();
        return s.LastCaseLevels.TryGetValue(mac, out int val) ? val : null;
    }

    public void RememberAddress(ulong address, string? brandId = null)
    {
        if (address == 0) return;
        string mac = FormatMac(address);
        Update(s =>
        {
            if (!s.RememberedAddresses.Contains(mac, StringComparer.OrdinalIgnoreCase))
            {
                s.RememberedAddresses.Add(mac);
            }
            s.LastConnectedAddress = mac;
            if (!string.IsNullOrWhiteSpace(brandId))
            {
                s.PreferredBrands[mac] = brandId;
            }
        });
    }
}
