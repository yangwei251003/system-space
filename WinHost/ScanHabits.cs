using System.Text.Json;

namespace SystemSpace;

internal sealed class ScanHabits
{
    private const int StoredLimit = 24;
    private const int SuggestedLimit = 4;
    private static readonly TimeSpan Lifetime = TimeSpan.FromDays(60);
    private static readonly TimeSpan ViewCooldown = TimeSpan.FromSeconds(60);
    private readonly object gate = new();
    private readonly string? filePath;
    private readonly Dictionary<string, Observation> observations = new(StringComparer.OrdinalIgnoreCase);

    public ScanHabits(string? appData)
    {
        filePath = string.IsNullOrWhiteSpace(appData) ? null : Path.Combine(appData, "scan-priorities.json");
        if (filePath is null)
            return;

        try
        {
            if (!File.Exists(filePath) || new FileInfo(filePath).Length > 48_000)
                return;
            var saved = JsonSerializer.Deserialize<Observation[]>(File.ReadAllText(filePath));
            foreach (var observation in (saved ?? []).Where(item => item is not null && item.Path is { Length: > 0 and <= 1024 } &&
                         double.IsFinite(item.Score) && item.Score is > 0 and <= 12).Take(StoredLimit))
            {
                observations[observation.Path] = observation;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            // An unavailable local preference file has no effect on diagnostics.
        }
    }

    public string[] Priorities()
    {
        lock (gate)
        {
            return Ranked(DateTimeOffset.UtcNow).Take(SuggestedLimit).Select(item => item.Path).ToArray();
        }
    }

    public void Record(string path, bool cleaned)
    {
        if (path.Length is 0 or > 1024)
            return;

        lock (gate)
        {
            var now = DateTimeOffset.UtcNow;
            observations.TryGetValue(path, out var existing);
            if (!cleaned && existing is not null && now - existing.UpdatedAt < ViewCooldown)
                return;
            var prior = existing is not null ? Score(existing, now) : 0;
            observations[path] = new(path, Math.Min(12, prior + (cleaned ? 3 : 1)), now);
            var kept = Ranked(now).Take(StoredLimit).ToArray();
            observations.Clear();
            foreach (var item in kept)
                observations[item.Path] = item;
            if (filePath is null)
                return;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
                var draft = filePath + ".tmp";
                File.WriteAllText(draft, JsonSerializer.Serialize(kept));
                File.Move(draft, filePath, overwrite: true);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // The preference remains available in memory for this session.
            }
        }
    }

    public void Clear()
    {
        lock (gate)
        {
            if (filePath is not null)
            {
                try
                {
                    File.Delete(filePath);
                    File.Delete(filePath + ".tmp");
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    throw new InvalidOperationException("无法清除已保存的扫描偏好，请稍后重试。", error);
                }
            }
            observations.Clear();
        }
    }

    private IEnumerable<Observation> Ranked(DateTimeOffset now) => observations.Values
        .Where(item => item.UpdatedAt <= now && now - item.UpdatedAt <= Lifetime && Score(item, now) >= 0.2)
        .OrderByDescending(item => Score(item, now))
        .ThenByDescending(item => item.UpdatedAt)
        .ThenBy(item => item.Path, StringComparer.OrdinalIgnoreCase);

    private static double Score(Observation item, DateTimeOffset now) =>
        item.Score * Math.Pow(0.5, Math.Max(0, (now - item.UpdatedAt).TotalDays) / 14);

    private sealed record Observation(string Path, double Score, DateTimeOffset UpdatedAt);
}
