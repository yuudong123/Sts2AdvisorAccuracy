using System.Text.Json;
using System.Text.Json.Nodes;
using Godot;

namespace AdvisorAccuracyCode;

/// <summary>
/// Keeps each run's tally in its own file under the game's user data
/// (<c>mod_configs/AdvisorAccuracy/runs/&lt;seed&gt;_&lt;start time&gt;.json</c>), so Continue picks it up again.
/// A file that cannot be read starts the run's tally over; a file that cannot be written leaves the tally in
/// memory. Neither stops the mod.
/// </summary>
internal static class TallyStore
{
    private const int KeptRuns = 100;
    private const int FormatVersion = 1;
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    private static string? _dir;

    public static RunTally Load(string key)
    {
        RunTally tally = new(key);
        try
        {
            string path = PathOf(key);
            if (File.Exists(path) && JsonNode.Parse(File.ReadAllText(path)) is JsonObject root)
            {
                Read(root, tally);
            }
        }
        catch (Exception e)
        {
            Errors.Report("Could not read the saved accuracy of this run, starting it over", e);
        }

        return tally;
    }

    /// <summary>Writes the tally; false if it could not be written.</summary>
    public static bool Save(RunTally tally)
    {
        try
        {
            string path = PathOf(tally.Key);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            bool isNew = !File.Exists(path);

            // Written beside the file and moved over it, so a crash mid-write cannot leave half a file.
            string temp = path + ".tmp";
            File.WriteAllText(temp, Write(tally).ToJsonString(Indented));
            File.Move(temp, path, overwrite: true);
            if (isNew)
            {
                Prune(Path.GetDirectoryName(path)!);
            }

            return true;
        }
        catch (Exception e)
        {
            Errors.Report("Could not save accuracy", e);
            return false;
        }
    }

    internal static JsonObject Write(RunTally tally)
    {
        JsonObject root = new() { ["version"] = FormatVersion };
        WriteState(root, tally.Kinds, tally.Shops);
        if (tally.Committed is { } committed)
        {
            JsonObject c = new() { ["save_time"] = committed.SaveTime };
            WriteState(c, committed.Kinds, committed.Shops);
            root["committed"] = c;
        }

        return root;
    }

    /// <summary>Reads what is usable out of <paramref name="root"/>; anything malformed is left out.</summary>
    internal static void Read(JsonObject root, RunTally tally)
    {
        ReadState(root, tally.Kinds, tally.Shops);
        if (root["committed"] is JsonObject c && JsonRead.TryLong(c["save_time"], out long saveTime))
        {
            TallyState committed = new(saveTime);
            ReadState(c, committed.Kinds, committed.Shops);
            tally.Committed = committed;
        }
    }

    private static void WriteState(JsonObject root, Dictionary<string, Bucket> kinds, List<double> shops)
    {
        JsonObject k = new();
        foreach ((string kind, Bucket b) in kinds)
        {
            k[kind] = new JsonObject { ["sum"] = b.Sum, ["n"] = b.Count };
        }

        JsonArray s = new();
        foreach (double v in shops)
        {
            s.Add(v);
        }

        root["kinds"] = k;
        root["shops"] = s;
    }

    private static void ReadState(JsonObject root, Dictionary<string, Bucket> kinds, List<double> shops)
    {
        if (root["kinds"] is JsonObject k)
        {
            foreach ((string kind, JsonNode? node) in k)
            {
                // Every score is between 0 and 1, so a bucket's sum lies between 0 and its count.
                if (node is JsonObject b && JsonRead.TryInt(b["n"], out int n) && n > 0 && JsonRead.TryNumber(b["sum"], out double sum))
                {
                    kinds[kind] = new Bucket(Math.Clamp(sum, 0, n), n);
                }
            }
        }

        if (root["shops"] is JsonArray s)
        {
            foreach (JsonNode? v in s)
            {
                if (JsonRead.TryNumber(v, out double score))
                {
                    shops.Add(Math.Clamp(score, 0, 1));
                }
            }
        }
    }

    /// <summary>Keeps the most recently written runs and removes the rest, with any leftover temporary files.</summary>
    private static void Prune(string dir)
    {
        try
        {
            DirectoryInfo info = new(dir);
            foreach (FileInfo old in info.GetFiles("*.json").OrderByDescending(f => f.LastWriteTimeUtc).Skip(KeptRuns))
            {
                old.Delete();
            }

            foreach (FileInfo temp in info.GetFiles("*.json.tmp"))
            {
                if (temp.LastWriteTimeUtc < DateTime.UtcNow.AddMinutes(-10))
                {
                    temp.Delete();
                }
            }
        }
        catch (Exception e)
        {
            Errors.Report("Could not remove old accuracy files", e);
        }
    }

    private static string PathOf(string key)
    {
        _dir ??= Path.Combine(OS.GetUserDataDir(), "mod_configs", MainFile.ModId, "runs");
        char[] bad = Path.GetInvalidFileNameChars();
        string name = new(key.Select(c => bad.Contains(c) || c == '.' ? '_' : c).ToArray());
        if (name.Length > 80)
        {
            name = name[..80];
        }

        return Path.Combine(_dir, name + ".json");
    }
}
