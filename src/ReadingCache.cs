using System.Text.Json;
using BatteryTray.Hid;

namespace BatteryTray;

internal sealed class ReadingCache
{
    private static readonly TimeSpan MaxAge = TimeSpan.FromHours(36);
    private readonly string _path;
    private Dictionary<string, CachedReading> _entries;

    private ReadingCache(string path, Dictionary<string, CachedReading> entries)
    {
        _path = path;
        _entries = entries;
    }

    public static ReadingCache Load()
    {
        string directory = AppPaths.DataDirectory;
        string path = Path.Combine(directory, "last-readings.json");
        try
        {
            if (File.Exists(path))
            {
                var entries = JsonSerializer.Deserialize<Dictionary<string, CachedReading>>(
                    File.ReadAllText(path)) ?? [];
                entries = entries
                    .Where(pair => DateTime.Now - pair.Value.UpdatedAt <= MaxAge)
                    .ToDictionary(pair => pair.Key, pair => pair.Value);
                return new ReadingCache(path, entries);
            }
        }
        catch
        {
            // 缓存损坏时不影响正常读取。
        }

        return new ReadingCache(path, []);
    }

    public void Store(MonitorResult result)
    {
        if (result.IsDemo)
        {
            return;
        }

        bool changed = false;
        foreach (var device in result.Devices)
        {
            if (device.Level is null || device.IsStale)
            {
                continue;
            }

            if (_entries.TryGetValue(device.Key, out var existing) &&
                existing.Level == device.Level.Value &&
                existing.Charging == device.Charging &&
                existing.Source == device.Source &&
                DateTime.Now - existing.UpdatedAt < TimeSpan.FromMinutes(10))
            {
                continue;
            }

            _entries[device.Key] = new CachedReading
            {
                Name = device.Name,
                Kind = device.Kind,
                Level = device.Level.Value,
                Charging = device.Charging,
                Source = device.Source,
                UpdatedAt = device.UpdatedAt,
                IsWired = device.IsWired
            };
            changed = true;
        }

        if (changed)
        {
            Save();
        }
    }

    public MonitorResult Enrich(MonitorResult result)
    {
        if (result.IsDemo)
        {
            return result;
        }

        var devices = new List<PeripheralReading>(result.Devices.Count);
        foreach (var device in result.Devices)
        {
            if (device.Level is not null ||
                !_entries.TryGetValue(device.Key, out var cached) ||
                DateTime.Now - cached.UpdatedAt > MaxAge)
            {
                devices.Add(device);
                continue;
            }

            devices.Add(new PeripheralReading
            {
                Key = device.Key,
                Name = string.IsNullOrWhiteSpace(device.Name) ? cached.Name : device.Name,
                Kind = cached.Kind,
                Level = cached.Level,
                Charging = cached.Charging,
                Source = $"{cached.Source}（{cached.UpdatedAt:MM-dd HH:mm} 上次）",
                UpdatedAt = cached.UpdatedAt,
                IsStale = true,
                IsWired = cached.IsWired
            });
        }

        // 先补全缓存，再按型号去重：这样接收器有历史读数、有线状态暂时
        // 未到时，不会因为“有线失败”把接收器的缓存读数一起丢掉。
        devices = BatteryMonitor.DeduplicateByModel(devices);

        int? minimum = devices
            .Where(d => d.Level.HasValue)
            .Select(d => d.Level)
            .Min();
        string? message = devices.Count == 0
            ? result.Message
            : devices.All(d => d.Level is null)
                ? "发现外设，但设备处于休眠且没有历史读数"
                : null;

        return new MonitorResult
        {
            Devices = devices,
            UpdatedAt = result.UpdatedAt,
            MinimumLevel = minimum,
            Message = message,
            IsDemo = result.IsDemo
        };
    }

    private void Save()
    {
        try
        {
            string? directory = Path.GetDirectoryName(_path);
            if (!string.IsNullOrWhiteSpace(directory))
            {
                Directory.CreateDirectory(directory);
            }

            string temp = _path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(_entries,
                new JsonSerializerOptions { WriteIndented = false }));
            File.Move(temp, _path, true);
        }
        catch
        {
            // 缓存写入失败不影响本次显示。
        }
    }

    public sealed class CachedReading
    {
        public string Name { get; set; } = "无线外设";
        public PeripheralKind Kind { get; set; }
        public int Level { get; set; }
        public bool? Charging { get; set; }
        public string Source { get; set; } = "";
        public DateTime UpdatedAt { get; set; }
        public bool IsWired { get; set; }
    }
}

