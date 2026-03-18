using System.Text.Json;
using System.Globalization;
using System.Runtime.InteropServices;
using CoastalCommandCenter.Models;

namespace CoastalCommandCenter.Services;

/// <summary>
/// Loads camera data from JSON files in the Data/ directory.
/// </summary>
public class DataService
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    private string DataDir => Path.Combine(AppContext.BaseDirectory, "Data");

    /// <summary>Loads all traffic cameras from <c>traffic-cameras.json</c>.</summary>
    public List<TrafficCamera> LoadTrafficCameras()
    {
        var path = Path.Combine(DataDir, "traffic-cameras.json");
        return LoadJson<List<TrafficCamera>>(path) ?? [];
    }

    /// <summary>Loads all HLS cameras from <c>hls-cameras.json</c>.</summary>
    public List<HlsCamera> LoadHlsCameras()
    {
        var path = Path.Combine(DataDir, "hls-cameras.json");
        return LoadJson<List<HlsCamera>>(path) ?? [];
    }

    /// <summary>
    /// Loads live feeds from <c>live-feeds.json</c>, de-duplicating IDs and
    /// inferring missing fields (type, city) from available data.
    /// </summary>
    public List<LiveFeed> LoadLiveFeeds()
    {
        var path = Path.Combine(DataDir, "live-feeds.json");
        if (!File.Exists(path))
        {
            Console.WriteLine($"[DataService] WARNING: {path} not found");
            return [];
        }

        try
        {
            var json = File.ReadAllText(path);
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip
            });

            if (doc.RootElement.ValueKind != JsonValueKind.Array)
            {
                Console.WriteLine($"[DataService] WARNING: {path} root is not an array.");
                return [];
            }

            var feeds = new List<LiveFeed>();
            var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var item in doc.RootElement.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var feed = ParseLiveFeed(item);
                if (feed == null)
                {
                    continue;
                }

                var baseId = string.IsNullOrWhiteSpace(feed.Id) ? "feed" : feed.Id;
                var uniqueId = baseId;
                var suffix = 2;
                while (!seenIds.Add(uniqueId))
                {
                    uniqueId = $"{baseId}-{suffix++}";
                }

                feed.Id = uniqueId;
                feeds.Add(feed);
            }

            return feeds;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[DataService] ERROR loading {path}: {ex.Message}");
            return [];
        }
    }

    /// <summary>Loads all radio/scanner feeds from <c>radio-feeds.json</c>.</summary>
    public List<RadioFeed> LoadRadioFeeds()
    {
        var path = Path.Combine(DataDir, "radio-feeds.json");
        return LoadJson<List<RadioFeed>>(path) ?? [];
    }

    /// <summary>Loads persisted app settings, returning defaults if no file exists.</summary>
    public AppSettings LoadSettings()
    {
        var settingsPath = GetSettingsFilePath();
        if (!File.Exists(settingsPath))
        {
            return new AppSettings();
        }

        return LoadJson<AppSettings>(settingsPath) ?? new AppSettings();
    }

    /// <summary>Serializes and persists <paramref name="settings"/> to the platform config directory.</summary>
    public void SaveSettings(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var settingsPath = GetSettingsFilePath();
        var directory = Path.GetDirectoryName(settingsPath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        try
        {
            var json = JsonSerializer.Serialize(settings, new JsonSerializerOptions
            {
                WriteIndented = true
            });
            File.WriteAllText(settingsPath, json);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[DataService] ERROR writing settings {settingsPath}: {ex.Message}");
        }
    }

    private T? LoadJson<T>(string path) where T : class
    {
        if (!File.Exists(path))
        {
            Console.WriteLine($"[DataService] WARNING: {path} not found");
            return null;
        }

        try
        {
            var json = File.ReadAllText(path);
            return JsonSerializer.Deserialize<T>(json, JsonOpts);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[DataService] ERROR loading {path}: {ex.Message}");
            return null;
        }
    }

    private static string GetSettingsFilePath()
    {
        string baseConfigDir;

        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            baseConfigDir = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        }
        else if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
        {
            baseConfigDir = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        }
        else
        {
            baseConfigDir = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME")
                ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
        }

        return Path.Combine(baseConfigDir, "CoastalCommandCenter", "settings.json");
    }

    private static LiveFeed? ParseLiveFeed(JsonElement element)
    {
        var id = GetStringOrNumber(element, "id");
        var name = GetString(element, "name");
        var type = GetString(element, "type");
        var url = GetString(element, "url");
        var city = GetString(element, "city");
        var state = GetString(element, "state");

        // Support legacy HLS entries that were moved into live-feeds.json.
        var hlsUrl = GetString(element, "hlsUrl");
        var location = GetString(element, "location");

        if (string.IsNullOrWhiteSpace(url))
        {
            url = hlsUrl;
        }

        if (string.IsNullOrWhiteSpace(url))
        {
            return null;
        }

        if (string.IsNullOrWhiteSpace(type))
        {
            type = !string.IsNullOrWhiteSpace(hlsUrl)
                ? "hls"
                : InferFeedType(url);
        }

        if (string.IsNullOrWhiteSpace(id))
        {
            id = !string.IsNullOrWhiteSpace(name)
                ? SanitizeId(name)
                : Guid.NewGuid().ToString("N");
        }

        if (string.IsNullOrWhiteSpace(name))
        {
            name = id;
        }

        if (string.IsNullOrWhiteSpace(city))
        {
            city = !string.IsNullOrWhiteSpace(location) ? location : "Unknown";
        }

        if (string.IsNullOrWhiteSpace(state))
        {
            state = "Texas";
        }

        return new LiveFeed
        {
            Id = id,
            Name = name,
            Type = type,
            Url = url,
            City = city,
            State = state,
            Lat = GetDouble(element, "lat"),
            Lng = GetDouble(element, "lng")
        };
    }

    private static string InferFeedType(string url)
    {
        if (url.Contains("youtube", StringComparison.OrdinalIgnoreCase) ||
            url.Contains("youtu.be", StringComparison.OrdinalIgnoreCase))
        {
            return "youtube";
        }

        return "hls";
    }

    private static string SanitizeId(string value)
    {
        var chars = value
            .Trim()
            .ToLowerInvariant()
            .Select(ch => char.IsLetterOrDigit(ch) ? ch : '-')
            .ToArray();

        var normalized = new string(chars).Trim('-');
        return string.IsNullOrWhiteSpace(normalized) ? "feed" : normalized;
    }

    private static string? GetString(JsonElement element, string propertyName)
    {
        if (!element.TryGetProperty(propertyName, out var value))
        {
            return null;
        }

        if (value.ValueKind == JsonValueKind.String)
        {
            var raw = value.GetString();
            return string.IsNullOrWhiteSpace(raw) ? null : raw.Trim();
        }

        return null;
    }

    private static string? GetStringOrNumber(JsonElement element, string propertyName)
    {
        if (!element.TryGetProperty(propertyName, out var value))
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString()?.Trim(),
            JsonValueKind.Number => value.GetRawText(),
            _ => null
        };
    }

    private static double? GetDouble(JsonElement element, string propertyName)
    {
        if (!element.TryGetProperty(propertyName, out var value))
        {
            return null;
        }

        if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number))
        {
            return number;
        }

        if (value.ValueKind == JsonValueKind.String &&
            double.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
        {
            return parsed;
        }

        return null;
    }
}
