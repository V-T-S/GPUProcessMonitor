using System.Security.Cryptography;
using System.Text.Json;
using GPUProcessMonitor.Core;

namespace GPUProcessMonitor.Infrastructure;

public enum AlertState { None, ToReview, Reviewed, Ignored }

/// <summary>Alerts of one program and reason, reviewed up to a time. Later ones need a review again.</summary>
public sealed record ReviewMark(string Program, string Reason, DateTimeOffset Through, DateTimeOffset? Before = null);

/// <summary>Bound to the contents of the program file, not only to its name or location.</summary>
public sealed record IgnoredAlert(string Process, string Path, string Reason, string Hash, DateTimeOffset Since);

/// <summary>What the user has reviewed or ignored. Events themselves are always recorded.</summary>
public sealed class AlertReviews
{
    private sealed record Notice(string Program, string Reason, DateTimeOffset Time);
    private sealed record Saved(IgnoredAlert[]? Ignored, ReviewMark[]? Reviewed, Notice[]? Announced = null);
    private readonly record struct Stamp(long Length, DateTime Written, DateTime Created);
    private const int MaxMarks = 2000;
    private readonly string? file;
    private readonly object gate = new(), saving = new();
    private readonly Dictionary<(string Program, string Reason), ReviewMark> reviewed = [];
    private readonly Dictionary<(string Program, string Reason), Notice> announced = [];
    private readonly List<IgnoredAlert> ignored = [], ended = [];
    // Files whose contents matched when last read. An entry that is not here does not hide anything.
    private readonly Dictionary<IgnoredAlert, Stamp> verified = [];
    private int version;

    public AlertReviews(string? file = null)
    {
        this.file = file;
        if (file == null) return;
        try
        {
            if (JsonSerializer.Deserialize<Saved>(File.ReadAllText(file)) is not { } saved) return;
            foreach (var mark in saved.Reviewed ?? [])
                if (mark is { Program: not null, Reason: not null }) reviewed[(mark.Program, mark.Reason)] = mark;
            foreach (var notice in saved.Announced ?? [])
                if (notice is { Program: not null, Reason: not null }) announced[(notice.Program, notice.Reason)] = notice;
            ignored.AddRange((saved.Ignored ?? []).Where(i => i is { Process: not null, Path: not null, Reason: not null, Hash: not null }));
        }
        // An unreadable file only brings alerts back.
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
    }

    public int Version => Volatile.Read(ref version);
    public IgnoredAlert[] Ignored { get { lock (gate) return [.. ignored]; } }
    /// <summary>Ignores that ended in this session because the program file changed.</summary>
    public IgnoredAlert[] Ended { get { lock (gate) return [.. ended]; } }

    private static string Why(OperationEvent e) => e.Reason ?? e.Operation;
    private static string Program(OperationEvent e) => (e.Path ?? "name:" + e.Process).ToUpperInvariant();
    private static bool Covers(IgnoredAlert i, OperationEvent e) => i.Reason == Why(e) && string.Equals(i.Path, e.Path, StringComparison.OrdinalIgnoreCase);

    public AlertState State(OperationEvent e)
    {
        if (!e.Alert) return AlertState.None;
        lock (gate)
        {
            if (e.Path != null && ignored.Any(i => Covers(i, e) && verified.ContainsKey(i))) return AlertState.Ignored;
            return reviewed.TryGetValue((Program(e), Why(e)), out var mark) && e.Time <= mark.Through ? AlertState.Reviewed : AlertState.ToReview;
        }
    }

    /// <summary>Picks the alerts the user has not been told about since the last review: one per program and reason.</summary>
    public OperationEvent[] Announce(IEnumerable<OperationEvent> alerts)
    {
        List<OperationEvent> news = [];
        foreach (var e in alerts.Where(e => State(e) == AlertState.ToReview))
            lock (gate)
            {
                var key = (Program(e), Why(e));
                if (announced.TryGetValue(key, out var notice) && !(reviewed.TryGetValue(key, out var mark) && mark.Through >= notice.Time)) continue;
                announced[key] = new(key.Item1, key.Item2, e.Time);
                if (announced.Count > MaxMarks) announced.Remove(announced.MinBy(p => p.Value.Time).Key);
                news.Add(e);
            }
        if (news.Count > 0) Save();
        return [.. news];
    }

    public void Review(OperationEvent e, DateTimeOffset through)
    {
        if (!e.Alert) return;
        lock (gate)
        {
            var key = (Program(e), Why(e));
            var old = reviewed.GetValueOrDefault(key);
            if (old != null && old.Through >= through) return;
            reviewed[key] = new(key.Item1, key.Item2, through, old?.Through);
            if (reviewed.Count > MaxMarks) reviewed.Remove(reviewed.MinBy(p => p.Value.Through).Key);
            version++;
        }
        Save();
    }

    public void UndoReview(OperationEvent e)
    {
        lock (gate)
        {
            var key = (Program(e), Why(e));
            if (!reviewed.TryGetValue(key, out var mark)) return;
            // An event from an earlier review needs that one undone too.
            if (mark.Before is { } before && e.Time > before) reviewed[key] = mark with { Through = before, Before = null };
            else reviewed.Remove(key);
            version++;
        }
        Save();
    }

    /// <returns>Why the alert cannot be ignored, or null when it is ignored now.</returns>
    public string? Ignore(OperationEvent e)
    {
        if (!e.Alert) return "Only alerts can be ignored.";
        if (e.Path == null) return "The program file is not known for this event, so a later change could not be noticed. Mark it reviewed instead.";
        Stamp stamp;
        string hash;
        try
        {
            stamp = Read(e.Path);
            hash = Hash(e.Path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return "The program file cannot be read, so a later change could not be noticed. Mark it reviewed instead.";
        }
        lock (gate)
        {
            foreach (var old in ignored.Where(i => Covers(i, e)).ToArray()) { ignored.Remove(old); verified.Remove(old); }
            var item = new IgnoredAlert(e.Process, e.Path, Why(e), hash, DateTimeOffset.UtcNow);
            ignored.Add(item);
            verified[item] = stamp;
            version++;
        }
        Save();
        return null;
    }

    public void StopIgnoring(IgnoredAlert item)
    {
        lock (gate)
        {
            if (!ignored.Remove(item)) return;
            verified.Remove(item);
            version++;
        }
        Save();
    }

    public void StopIgnoring(OperationEvent e)
    {
        foreach (var item in Ignored.Where(i => Covers(i, e))) StopIgnoring(item);
    }

    /// <summary>Reads changed program files again. An ignore ends if the file is different or gone.</summary>
    public void CheckFiles()
    {
        bool changed = false;
        foreach (var item in Ignored)
        {
            Stamp? stamp = null;
            bool? same;
            try
            {
                stamp = Read(item.Path);
                lock (gate) if (verified.TryGetValue(item, out var known) && known == stamp) continue;
                same = Hash(item.Path) == item.Hash;
            }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { same = false; }
            // Locked for a moment: show the alerts until the file can be checked.
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { same = null; }
            lock (gate)
            {
                if (!ignored.Contains(item)) continue;
                if (same == true) { verified[item] = stamp!.Value; version++; continue; }
                if (verified.Remove(item)) version++;
                if (same == null) continue;
                ignored.Remove(item);
                ended.Add(item);
                if (ended.Count > 20) ended.RemoveAt(0);
                version++;
                changed = true;
            }
        }
        if (changed) Save();
    }

    private static Stamp Read(string path)
    {
        var info = new FileInfo(path);
        return new(info.Length, info.LastWriteTimeUtc, info.CreationTimeUtc);
    }

    private static string Hash(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private void Save()
    {
        if (file == null) return;
        lock (saving)
        {
            Saved data;
            lock (gate) data = new([.. ignored], [.. reviewed.Values], [.. announced.Values]);
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
            var temp = file + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temp, JsonSerializer.Serialize(data, new JsonSerializerOptions { WriteIndented = true }));
                File.Move(temp, file, true);
            }
            finally { File.Delete(temp); }
        }
    }
}
