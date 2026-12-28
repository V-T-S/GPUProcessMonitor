using System.Text.Json;
using System.Text.Json.Serialization;
using GPUProcessMonitor.Core;

namespace GPUProcessMonitor.Infrastructure;

/// <summary>The alert rules of this monitor, in its own data folder. They are not firewall rules.</summary>
public sealed class AlertRuleFile
{
    private static readonly JsonSerializerOptions Format = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
    private readonly string? file;
    private List<AlertRule> rules = [];
    /// <summary>What went wrong while reading, for the user.</summary>
    public string? Problem { get; private set; }
    public event Action? Changed;
    public AlertRule[] Rules => [.. rules];

    public AlertRuleFile(string? file = null)
    {
        this.file = file;
        if (file == null || !File.Exists(file)) return;
        try
        {
            rules = [.. (JsonSerializer.Deserialize<AlertRule[]>(File.ReadAllText(file), Format) ?? [])
                .Where(r => r is { Target.Length: > 0 }).DistinctBy(r => r.Id)];
        }
        catch (JsonException)
        {
            // Keep the unreadable file, because the next change replaces it.
            string copy = Path.ChangeExtension(file, $".unreadable-{DateTime.Now:yyyyMMdd-HHmmss}.json");
            try { File.Copy(file, copy, false); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            Problem = $"Your alert rules could not be read. The file was kept as {Path.GetFileName(copy)}.";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Saving now would replace rules that are still there.
            Problem = "Your alert rules could not be opened, so changes cannot be saved until the monitor restarts.";
            locked = true;
        }
    }
    private readonly bool locked;

    /// <returns>The new rule, or the equal one that was already there, turned on.</returns>
    public AlertRule Add(AlertRule rule)
    {
        int at = rules.FindIndex(r => r.Same(rule));
        if (at < 0) Set([.. rules, rule]);
        else if (!rules[at].On) Set([.. rules.Select((r, i) => i == at ? r with { On = true } : r)]);
        return at < 0 ? rule : rules[at];
    }

    public void Replace(AlertRule rule) => Set([.. rules.Where(r => r.Id == rule.Id || !r.Same(rule)).Select(r => r.Id == rule.Id ? rule : r)]);
    public void Remove(Guid id) => Set([.. rules.Where(r => r.Id != id)]);
    public void Import(IEnumerable<AlertRule> items)
    {
        var next = rules.ToList();
        foreach (var item in items) if (!next.Any(r => r.Same(item))) next.Add(item);
        if (next.Count != rules.Count) Set(next);
    }

    private void Set(List<AlertRule> next)
    {
        if (locked) throw new IOException(Problem);
        if (file != null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
            string temp = file + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temp, JsonSerializer.Serialize(next, Format));
                File.Move(temp, file, true);
            }
            finally { File.Delete(temp); }
        }
        rules = next;
        Changed?.Invoke();
    }
}
