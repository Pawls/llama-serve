// The tray's side of changed load settings (load-settings.ps1 has the scripts' side): checks a set against the rows the
// catalog lists for a model, keeps the saved sets, and reads what each engine was started with. No WinForms, so
// test-switchboard.ps1 can build it. README.md § Changing a model's settings.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

// A checked set: the values that differ from the built-in ones, or why it was refused.
sealed class SettingsCheck
{
    public readonly Dictionary<string, object> Settings;
    public readonly string Error;

    SettingsCheck(Dictionary<string, object> settings, string error)
    {
        Settings = settings;
        Error = error;
    }

    public static SettingsCheck Of(Dictionary<string, object> settings) { return new SettingsCheck(settings, null); }
    public static SettingsCheck Refused(string error) { return new SettingsCheck(null, error); }
}

static class LoadSettings
{
    static readonly Regex RatioPattern = new Regex(@"^\d+(\.\d+)?(,\d+(\.\d+)?)+$");

    // `rows` are a catalog entry's "settings": key, value (built-in, may be null), label, type, options, min, max.
    // The start scripts check again with the same list; this answers before anything starts.
    public static SettingsCheck Check(IEnumerable<object> rows, Dictionary<string, object> given)
    {
        Dictionary<string, Dictionary<string, object>> byKey = rows.Cast<Dictionary<string, object>>().ToDictionary(row => (string)row["key"]);
        var changed = new Dictionary<string, object>();
        foreach (KeyValuePair<string, object> pair in given)
        {
            Dictionary<string, object> row;
            if (!byKey.TryGetValue(pair.Key, out row)) return SettingsCheck.Refused("'" + pair.Key + "' is not a setting this model can change.");
            object value;
            string error = Convert(row, pair.Value, out value);
            if (error != null) return SettingsCheck.Refused(error);
            if (!SameValue(value, Field(row, "value"))) changed[pair.Key] = value;
        }
        return SettingsCheck.Of(changed);
    }

    // What a text field holds, for Check: null when it is empty (the built-in value), else a number for a number, where
    // 320k and 1M mean 327,680 and 1,048,576, and the text itself for anything else.
    public static object FromText(Dictionary<string, object> row, string text)
    {
        string trimmed = text.Trim();
        if (trimmed.Length == 0) return null;
        if ((string)row["type"] != "int") return trimmed;
        Match scaled = Regex.Match(trimmed.Replace(",", ""), @"^(\d+(?:\.\d+)?)([kKmM])$");
        if (!scaled.Success) return trimmed.Replace(",", "");
        return double.Parse(scaled.Groups[1].Value, CultureInfo.InvariantCulture) * (scaled.Groups[2].Value.ToLowerInvariant() == "k" ? 1024 : 1048576);
    }

    static object Field(Dictionary<string, object> row, string name)
    {
        object value;
        return row.TryGetValue(name, out value) ? value : null;
    }

    // Reads `given` as the row's type into `value`. Returns what is wrong with it, or null.
    static string Convert(Dictionary<string, object> row, object given, out object value)
    {
        value = null;
        string label = (string)row["label"], type = (string)row["type"], shown = Text(given);
        double number;
        switch (type)
        {
            case "switch":
                if (!(given is bool)) return label + " must be on or off, not " + shown + ".";
                value = given;
                return null;
            case "choice":
                List<string> options = ((IEnumerable<object>)row["options"]).Select(Text).ToList();
                if (!options.Contains(shown)) return label + " must be one of " + string.Join(", ", options) + ", not " + shown + ".";
                value = shown;
                return null;
            case "ratio":
                if (!RatioPattern.IsMatch(shown)) return label + " must be two or more numbers with commas, not " + shown + ".";
                value = shown;
                return null;
        }
        bool whole = type == "int";
        if (given is bool || !double.TryParse(shown, NumberStyles.Float, CultureInfo.InvariantCulture, out number)
            || double.IsNaN(number) || double.IsInfinity(number) || (whole && (number != Math.Truncate(number) || Math.Abs(number) >= 1e15)))
            return label + " must be " + (whole ? "a whole number" : "a number") + ", not " + shown + ".";
        value = whole ? (object)(long)number : number;
        bool builtIn = SameValue(value, Field(row, "value"));   // a launch file may hold a value outside the range
        if (!builtIn && (number < System.Convert.ToDouble(row["min"]) || number > System.Convert.ToDouble(row["max"])))
            return label + " must be between " + Text(row["min"]) + " and " + Text(row["max"]) + ", not " + shown + ".";
        return null;
    }

    public static string Text(object value)
    {
        return value == null ? "nothing" : value is bool ? ((bool)value ? "on" : "off") : System.Convert.ToString(value, CultureInfo.InvariantCulture);
    }

    // JSON gives int, long, decimal or double for one number, so numbers compare by value.
    public static bool SameValue(object a, object b)
    {
        if (a == null || b == null) return a == b;
        if (a is string || b is string || a is bool || b is bool) return Text(a) == Text(b);
        return System.Convert.ToDouble(a) == System.Convert.ToDouble(b);
    }

    public static bool Same(Dictionary<string, object> a, Dictionary<string, object> b)
    {
        return a.Count == b.Count && a.All(pair => b.ContainsKey(pair.Key) && SameValue(pair.Value, b[pair.Key]));
    }

    // Whether a running server can serve a load as it is. A request that names no settings (null) takes a loaded model as
    // it runs; an unloaded one must run with the saved settings, or the server starts again with them.
    public static bool KeepsServer(bool loaded, Dictionary<string, object> asked, Dictionary<string, object> running, Dictionary<string, object> saved)
    {
        return (asked == null && loaded) || Same(asked ?? saved, running);
    }

    // The JSON object in a file; empty when the file is missing or holds something else.
    static Dictionary<string, object> ReadObject(string path)
    {
        try
        {
            if (File.Exists(path))
                return new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.DeserializeObject(File.ReadAllText(path)) as Dictionary<string, object>
                    ?? new Dictionary<string, object>();
        }
        catch (ArgumentException) { }
        catch (InvalidOperationException) { }
        catch (IOException) { }   // being replaced this moment
        return new Dictionary<string, object>();
    }

    static Dictionary<string, object> Child(Dictionary<string, object> parent, string key)
    {
        return Field(parent, key) as Dictionary<string, object> ?? new Dictionary<string, object>();
    }

    // Written beside the file, then moved over it, so no reader sees half of it.
    static void WriteObject(string path, Dictionary<string, object> value)
    {
        string partial = path + ".new";
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.WriteAllText(partial, new JavaScriptSerializer().Serialize(value));
        if (File.Exists(path)) File.Replace(partial, path, null);
        else File.Move(partial, path);
    }

    // ---- load-settings.saved.json: { <engine>: { <id>: { <key>: value } } } ----

    public static string SavedPath(string root) { return Path.Combine(root, "load-settings.saved.json"); }

    public static Dictionary<string, object> Saved(string root, string engine, string id)
    {
        return Child(Child(ReadObject(SavedPath(root)), engine), id);
    }

    // An empty set removes the model's row: its built-in values apply again.
    public static void Save(string root, string engine, string id, Dictionary<string, object> settings)
    {
        string path = SavedPath(root);
        Dictionary<string, object> all = ReadObject(path);
        if (all.Count == 0 && File.Exists(path) && File.ReadAllText(path).Trim().Replace(" ", "") != "{}")
            throw new InvalidOperationException("load-settings.saved.json cannot be read; fix or delete it first.");
        Dictionary<string, object> models = Child(all, engine);
        if (settings.Count == 0) models.Remove(id);
        else models[id] = settings;
        all[engine] = models;
        WriteObject(path, all);
    }

    // ---- logs\load-once-<engine>.json: one load's set, passed to a start script with -Settings ----

    public static string WriteOnce(string root, string engine, string id, Dictionary<string, object> settings)
    {
        string path = Path.Combine(root, "logs", "load-once-" + engine + ".json");
        WriteObject(path, new Dictionary<string, object> { { "engine", engine }, { "id", id }, { "settings", settings } });
        return path;
    }

    // ---- logs\running-<engine>.json: what the engine was started with (Write-RunningRecord) ----

    static string RunningPath(string root, string engine) { return Path.Combine(root, "logs", "running-" + engine + ".json"); }

    public static Dictionary<string, object> Running(string root, string engine, string id)
    {
        return Child(Child(ReadObject(RunningPath(root, engine)), "settings"), id);
    }

    // The model a one-load set applies to now, or null.
    public static string RunningOnce(string root, string engine)
    {
        return Field(ReadObject(RunningPath(root, engine)), "once") as string;
    }

    // The ids with a saved set, and the one a one-load set applies to.
    public static List<string> Customized(string root, string engine)
    {
        string once = RunningOnce(root, engine);
        return Child(ReadObject(SavedPath(root)), engine).Keys.Union(once == null ? new string[0] : new[] { once }).ToList();
    }

    // The ids whose set in force differs from the saved one.
    public static List<string> Outdated(string root, string engine)
    {
        Dictionary<string, object> running = Child(ReadObject(RunningPath(root, engine)), "settings");
        Dictionary<string, object> saved = Child(ReadObject(SavedPath(root)), engine);
        return running.Keys.Union(saved.Keys).Where(id => !Same(Child(running, id), Child(saved, id))).ToList();
    }

    // Before a start: the last run's record must not speak for the next one.
    public static void ForgetRunning(string root, string engine)
    {
        try { File.Delete(RunningPath(root, engine)); }
        catch (IOException) { }
    }
}
