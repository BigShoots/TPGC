using System.Text.Json;

namespace Tpgc.Calibration.Automation;

/// <summary>Queues, recipes, the open draft and finished runs, as files in the data folder.</summary>
public sealed class AutomationStore(string dataDirectory)
{
    private sealed class Library
    {
        public List<AutomationQueue> Queues { get; set; } = [];
        public List<AutomationJob> Recipes { get; set; } = [];
        public AutomationQueue? Draft { get; set; }
    }

    private readonly string _root = Path.Combine(dataDirectory, "automation");
    private readonly object _gate = new();
    private Library? _library;

    private string LibraryPath => Path.Combine(_root, "library.json");
    private string RunsPath => Path.Combine(_root, "runs");

    /// <summary>The folder of one run: its record and the charts of its jobs.</summary>
    public string RunFolder(string id) => Path.Combine(RunsPath, SafeId(id));

    private static string SafeId(string id) => id.Length > 0 && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')
        ? id : throw new ArgumentException("Invalid run id.", nameof(id));

    private Library Load()
    {
        lock (_gate) return _library ??= Read<Library>(LibraryPath) ?? new();
    }

    private static T? Read<T>(string path) where T : class
    {
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path), AutomationJson.Options) : null;
        }
        catch (JsonException)
        {
            // Keep an unreadable file for inspection instead of writing over it.
            try { File.Move(path, path + ".unreadable", true); } catch (IOException) { }
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    // Written beside the old file first, so a crash never leaves half a file.
    private void Write<T>(string path, T value)
    {
        lock (_gate)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temporary = path + ".new";
            File.WriteAllText(temporary, JsonSerializer.Serialize(value, AutomationJson.Options));
            File.Move(temporary, path, true);
        }
    }

    public IReadOnlyList<AutomationQueue> Queues => [.. Load().Queues.OrderBy(q => q.Name, StringComparer.CurrentCultureIgnoreCase)];
    public IReadOnlyList<AutomationJob> Recipes => [.. Load().Recipes.OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase)];

    public AutomationQueue? Draft
    {
        get => Load().Draft is { } draft ? AutomationJson.Clone(draft) : null;
        set
        {
            Load().Draft = value is null ? null : AutomationJson.Clone(value);
            Write(LibraryPath, Load());
        }
    }

    public AutomationQueue SaveQueue(AutomationQueue queue)
    {
        var saved = AutomationJson.Clone(queue);
        if (saved.Id.Length == 0 || saved.Id == AutomationReference.QueueId) saved.Id = Guid.NewGuid().ToString("N")[..12];
        Load().Queues.RemoveAll(q => q.Id == saved.Id);
        Load().Queues.Add(saved);
        Write(LibraryPath, Load());
        return AutomationJson.Clone(saved);
    }

    public void DeleteQueue(string id)
    {
        Load().Queues.RemoveAll(q => q.Id == id);
        Write(LibraryPath, Load());
    }

    public void SaveRecipe(AutomationJob recipe)
    {
        // A recipe stands on its own: it is not measured against where it came from.
        var saved = recipe.Copy(false);
        saved.SourceRecipe = null;
        Load().Recipes.RemoveAll(r => r.Id == saved.Id);
        Load().Recipes.Add(saved);
        Write(LibraryPath, Load());
    }

    public void DeleteRecipe(string id)
    {
        Load().Recipes.RemoveAll(r => r.Id == id);
        Write(LibraryPath, Load());
    }

    public void SaveRun(AutomationRun run) => Write(Path.Combine(RunFolder(run.Id), "run.json"), run);

    /// <summary>Saved runs, newest first.</summary>
    public IReadOnlyList<AutomationRun> Runs()
    {
        if (!Directory.Exists(RunsPath)) return [];
        return [.. Directory.EnumerateDirectories(RunsPath).Select(d => Read<AutomationRun>(Path.Combine(d, "run.json"))).OfType<AutomationRun>()
            .OrderByDescending(r => r.Created)];
    }

    public void DeleteRun(string id)
    {
        var folder = RunFolder(id);
        if (Directory.Exists(folder)) Directory.Delete(folder, true);
    }

    /// <summary>
    /// Runs that were live when the application closed. Nothing is running any more, so they are kept
    /// as interrupted and can be copied to a new queue.
    /// </summary>
    public void CloseAbandonedRuns()
    {
        foreach (var run in Runs().Where(r => r.IsLive))
        {
            run.Status = AutomationStatus.Failed;
            run.Failure ??= "TPGC was closed during this batch.";
            run.Finished ??= run.Log.LastOrDefault()?.Time ?? run.Created;
            foreach (var job in run.Jobs.Where(j => j.Status is "running" or "interrupted")) job.Status = "failed";
            SaveRun(run);
        }
    }
}
