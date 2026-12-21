// Tray front end for the llama.cpp router: shows its state, switches models, starts and stops it.
// Built by install-tray.ps1 with the .NET Framework csc.exe that ships in Windows, so this is C# 5
// (no string interpolation, no ?. operator).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Management;
using System.Net.Http;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

[assembly: AssemblyTitle("Llama Router")]
[assembly: AssemblyProduct("Llama Router")]
[assembly: AssemblyDescription("Tray front end for the llama.cpp router on 127.0.0.1:8410")]

static class Program
{
    const string InstanceMutexName = @"Local\LlamaRouterTray";
    const string ActivateEventName = @"Local\LlamaRouterTray.Activate";

    [DllImport("user32.dll")]
    static extern bool SetProcessDPIAware();

    [STAThread]
    static void Main(string[] args)
    {
        if (args.Length == 2 && args[0] == "--write-icon")
        {
            TrayIcons.WriteIcoFile(args[1]);
            return;
        }

        bool firstInstance;
        using (var instanceMutex = new Mutex(true, InstanceMutexName, out firstInstance))
        using (var activate = new EventWaitHandle(false, EventResetMode.AutoReset, ActivateEventName))
        {
            if (!firstInstance)
            {
                // Launched again from the Start menu: the running instance announces itself instead.
                activate.Set();
                return;
            }

            string root = FindRepoRoot();
            if (root == null)
            {
                MessageBox.Show("start-router.ps1 was not found two folders above LlamaTray.exe.", "Llama Router",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            SetProcessDPIAware();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new TrayApp(root, activate));
        }
    }

    // install-tray.ps1 builds the exe into <repo>\tray\bin.
    static string FindRepoRoot()
    {
        string root = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", ".."));
        return File.Exists(Path.Combine(root, "start-router.ps1")) ? root : null;
    }
}

enum RouterState { Stopped, Starting, Idle, Loading, Loaded, Stopping }

sealed class ModelInfo
{
    public string Id;
    public string Status;   // the router's status.value: "unloaded", "loading", "loaded", ...
}

sealed class RouterClient
{
    public const string BaseUrl = "http://127.0.0.1:8410";

    // A load that replaces a running model unloads it first, before answering.
    static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(60);

    readonly HttpClient http = new HttpClient { BaseAddress = new Uri(BaseUrl), Timeout = Timeout.InfiniteTimeSpan };
    readonly JavaScriptSerializer json = new JavaScriptSerializer();

    // Returns null when the router is not answering.
    public Task<List<ModelInfo>> GetModelsAsync() { return ReadModelsAsync("/models", StatusQuery.QueryTimeout); }

    async Task<List<ModelInfo>> ReadModelsAsync(string path, TimeSpan timeout)
    {
        string body = await StatusQuery.GetBodyAsync(http, path, timeout);
        if (body == null) return null;

        var models = new List<ModelInfo>();
        var root = (Dictionary<string, object>)json.DeserializeObject(body);
        foreach (Dictionary<string, object> entry in (object[])root["data"])
        {
            var status = (Dictionary<string, object>)entry["status"];
            models.Add(new ModelInfo { Id = (string)entry["id"], Status = (string)status["value"] });
        }
        return models;
    }

    // Both return the router's error message, or null on success. The router answers before the
    // (un)load finishes; GetModelsAsync shows the progress.
    public Task<string> LoadAsync(string model) { return PostModelAsync("/models/load", model); }
    public Task<string> UnloadAsync(string model) { return PostModelAsync("/models/unload", model); }

    // Has the router read its preset file again; the answer is the new list, once a loaded model whose preset changed
    // is unloaded. Null when it did not answer.
    public Task<List<ModelInfo>> ReloadPresetsAsync() { return ReadModelsAsync("/models?reload=1", CommandTimeout); }

    async Task<string> PostModelAsync(string path, string model)
    {
        string payload = json.Serialize(new Dictionary<string, string> { { "model", model } });
        try
        {
            using (var cancel = new CancellationTokenSource(CommandTimeout))
            using (var content = new StringContent(payload, Encoding.UTF8, "application/json"))
            using (var response = await http.PostAsync(path, content, cancel.Token))
            {
                if (response.IsSuccessStatusCode) return null;
                return ErrorMessage(await response.Content.ReadAsStringAsync(), (int)response.StatusCode);
            }
        }
        catch (HttpRequestException ex) { return ex.Message; }
        catch (TaskCanceledException) { return "The router did not answer in time."; }
    }

    string ErrorMessage(string body, int statusCode)
    {
        try
        {
            var root = (Dictionary<string, object>)json.DeserializeObject(body);
            var error = (Dictionary<string, object>)root["error"];
            return (string)error["message"];
        }
        catch (Exception)
        {
            return "The router answered HTTP " + statusCode + ".";
        }
    }
}

// Strata (Qwen3.8-Flash-Next) runs as its own server beside the router; the router cannot host it.
enum StrataState { Stopped, Starting, Unloaded, Loaded }

// One installed Strata size. A server serves one size, fixed when it starts.
sealed class StrataSize
{
    public const string StrataDir = @"F:\AI\strata\terminal";   // strata-dir.ps1's $StrataDir

    public readonly string Script;       // start-strata.ps1's -Model value
    public readonly string Name;         // short, for the status line and tooltip
    public readonly string Label;        // the menu item
    public readonly string RamWarning;   // shown when it starts with the memory saver off; null: none
    Dictionary<string, object> config;

    public StrataSize(string script, string name, string detail, string ramWarning)
    {
        Script = script;
        Name = name;
        Label = detail == null ? name : name + " (" + detail + ")";
        RamWarning = ramWarning;
    }

    // What start-strata.ps1 -Model needs; a removed size has neither file and leaves the menus.
    public bool Installed
    {
        get
        {
            return File.Exists(Path.Combine(StrataDir, "strata-" + Script + ".json"))
                && File.Exists(Path.Combine(StrataDir, "run-" + Script + ".bat"));
        }
    }

    // /health's "model" while this size runs: "model_name" in the size's own config, read once. Null when the
    // config is missing or has none; the size then never shows as running.
    public string ModelId { get { return ConfigValue("model_name") as string; } }

    // "gpu": 1 in the config is GPU 1 alone, which Reserve GPU 0 leaves free to run.
    public bool BothGpus { get { return !1.Equals(ConfigValue("gpu")); } }

    object ConfigValue(string key)
    {
        if (config == null)
        {
            try
            {
                string text = File.ReadAllText(Path.Combine(StrataDir, "strata-" + Script + ".json"));
                config = (Dictionary<string, object>)new JavaScriptSerializer().DeserializeObject(text);
            }
            catch (Exception) { return null; }   // unreadable config: the size is simply not marked as running
        }
        object value;
        return config.TryGetValue(key, out value) ? value : null;
    }
}

// ninfer runs one model, on GPU 1 or on both GPUs. It answers HTTP only once its weights are on the cards.
enum NinferState { Stopped, Starting, Ready }

// One model start-ninfer.ps1 can start: a profile of ninfer-profiles.json. A server serves one model, fixed when it starts.
sealed class NinferModel
{
    public readonly string Script;    // start-ninfer.ps1's -Model value
    public readonly string Name;      // short, for the status line and tooltip
    public readonly string Label;     // the menu item
    public readonly string ModelId;   // the id /v1/models reports while it runs
    public readonly bool BothGpus;    // also uses GPU 0, so Reserve GPU 0 blocks it

    public NinferModel(string script, string name, string modelId, string detail = null, bool bothGpus = false)
    {
        Script = script;
        BothGpus = bothGpus;
        Name = name;
        Label = detail == null ? name : name + " (" + detail + ")";
        ModelId = modelId;
    }

    // Every profile in file order, the default first; none, with the reason in `error`, when the file is missing or
    // unreadable.
    public static NinferModel[] Load(string root, out string error)
    {
        error = null;
        try
        {
            string text = File.ReadAllText(Path.Combine(root, "ninfer-profiles.json"));
            var profiles = (Dictionary<string, object>)((Dictionary<string, object>)new JavaScriptSerializer().DeserializeObject(text))["profiles"];
            return profiles.Select(p =>
            {
                var row = (Dictionary<string, object>)p.Value;
                Func<string, string> field = key => row.ContainsKey(key) ? row[key] as string : null;
                return new NinferModel(p.Key, field("label") ?? p.Key, field("modelId"), field("detail"), !string.IsNullOrEmpty(field("gpus")));
            }).ToArray();
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return new NinferModel[0];
        }
    }
}

sealed class NinferClient
{
    public const string BaseUrl = "http://127.0.0.1:8412";   // NINFER_PORT in start-ninfer.ps1

    readonly HttpClient http = new HttpClient { BaseAddress = new Uri(BaseUrl), Timeout = Timeout.InfiniteTimeSpan };
    readonly JavaScriptSerializer json = new JavaScriptSerializer();

    // /v1/models' first id, e.g. "inkling-2-mini-swift"; kept while the process lives (a busy server can miss a
    // /health timeout) and cleared by ForgetModel once it is gone.
    public string Model { get; private set; }

    public void ForgetModel() { Model = null; }

    public async Task<bool> IsAnsweringAsync()
    {
        if (await StatusQuery.GetBodyAsync(http, "/health") == null) return false;
        if (Model == null) Model = await ReadModelIdAsync();
        return true;
    }

    async Task<string> ReadModelIdAsync()
    {
        string body = await StatusQuery.GetBodyAsync(http, "/v1/models");
        if (body == null) return null;
        try
        {
            var root = (Dictionary<string, object>)json.DeserializeObject(body);
            var data = (object[])root["data"];
            return data.Length == 0 ? null : ((Dictionary<string, object>)data[0])["id"] as string;
        }
        catch (Exception) { return null; }   // an unexpected shape: the status line names no model
    }
}

// Every server starts and stops through the repo's own scripts, so their flags stay in one place.
sealed class ScriptProcess
{
    readonly string root;
    readonly string startScript, stopScript;
    Process launcher;

    public ScriptProcess(string root, string startScript, string stopScript)
    {
        this.root = root;
        this.startScript = startScript;
        this.stopScript = stopScript;
    }

    // The start script launched by this tray, while it is alive.
    public Process Launcher { get { return launcher != null && !launcher.HasExited ? launcher : null; } }

    // `arguments` go to the start script as they are, e.g. "-Model iq3_xxs".
    public void Start(string arguments = "")
    {
        launcher = RunScriptHidden(startScript, arguments);
    }

    // The stop script's exit code: non-zero when something it stops was still running at the end of its wait.
    public Task<int> StopAsync()
    {
        Process stopper = RunScriptHidden(stopScript, "");
        return Task.Run(() => { stopper.WaitForExit(); return stopper.ExitCode; });
    }

    // CreateNoWindow gives the console no window at all. pwsh -WindowStyle Hidden does not help here:
    // with Windows Terminal as the default terminal, the window it opens stays visible.
    Process RunScriptHidden(string script, string arguments)
    {
        return Process.Start(HiddenScript.StartInfo(root, script, arguments, false));
    }
}

// pwsh scripts of this folder, run with no console window (see ScriptProcess.RunScriptHidden).
static class HiddenScript
{
    public static ProcessStartInfo StartInfo(string root, string script, string arguments, bool redirect)
    {
        return new ProcessStartInfo("pwsh.exe",
            ("-NoProfile -ExecutionPolicy Bypass -File \"" + Path.Combine(root, script) + "\" " + arguments).TrimEnd())
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = root,
            RedirectStandardOutput = redirect,
            RedirectStandardError = redirect,
        };
    }

    // Runs a script to its end. Null once it exited 0; otherwise its last error line.
    public static string Run(string root, string script, string arguments, TimeSpan timeout)
    {
        using (Process process = Process.Start(StartInfo(root, script, arguments, true)))
        {
            Task<string> errors = process.StandardError.ReadToEndAsync();
            process.StandardOutput.ReadToEndAsync();   // drained, so a full pipe cannot stall the script
            if (!process.WaitForExit((int)timeout.TotalMilliseconds))
            {
                try { process.Kill(); } catch (InvalidOperationException) { }
                return script + " did not finish in " + timeout.TotalSeconds + " s.";
            }
            if (process.ExitCode == 0) return null;
            return LastLine(errors.Result) ?? script + " exited with code " + process.ExitCode + ".";
        }
    }

    public static string LastLine(string text)
    {
        text = Regex.Replace(text, @"\x1b\[[0-9;]*m", "");   // pwsh colors its errors
        return text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Select(line => line.Trim()).LastOrDefault();
    }
}

// tray-settings.json holds the choices that start-router.ps1 and start-strata.ps1 read at launch:
// minutes of idleness before a model frees its VRAM (0 means never), whether GPU 0 is reserved, and whether
// the router listens on the network.
static class TraySettings
{
    public const string RouterIdleKey = "RouterIdleMinutes";
    public const string StrataIdleKey = "StrataIdleMinutes";
    public const string ReserveGpu0Key = "ReserveGpu0";
    public const string ShareOnNetworkKey = "ShareOnNetwork";
    public const string ChooseLoadSettingsKey = "ChooseLoadSettings";   // a click on a model opens its settings first
    public const string SwitchboardKey = "SwitchboardEnabled";   // the front door on :8409, see Switchboard.cs

    // A hand-edited file that does not parse reads as false (not reserved, not shared) rather than throwing out of
    // the poll timer.
    public static bool GetFlag(string root, string key)
    {
        try
        {
            Dictionary<string, object> saved = Load(root);
            return saved.ContainsKey(key) && Convert.ToBoolean(saved[key]);
        }
        catch (Exception)
        {
            return false;
        }
    }

    public static void SetFlag(string root, string key, bool value)
    {
        Save(root, key, value);
    }

    public static int GetMinutes(string root, string key, int fallback)
    {
        Dictionary<string, object> saved = Load(root);
        return saved.ContainsKey(key) ? Convert.ToInt32(saved[key]) : fallback;
    }

    public static void SetMinutes(string root, string key, int minutes)
    {
        Save(root, key, minutes);
    }

    static void Save(string root, string key, object value)
    {
        Dictionary<string, object> saved = Load(root);
        saved[key] = value;
        File.WriteAllText(PathOf(root), new JavaScriptSerializer().Serialize(saved));
    }

    static Dictionary<string, object> Load(string root)
    {
        string path = PathOf(root);
        if (!File.Exists(path)) return new Dictionary<string, object>();
        return new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(path));
    }

    static string PathOf(string root)
    {
        return Path.Combine(root, "tray-settings.json");
    }
}

// One row of `memory-saver.ps1 -Mode List`.
sealed class SaverCandidate
{
    public string Id, Kind, Name, Cost;
    public int PrivateMB;
    public bool CanClose, Chosen;
}

// memory-saver.ps1 closes the background apps picked in memory-saver.choices.json to leave Strata more RAM, and
// reopens them. Its state file says whether it is on, so a switch made from a terminal shows in the menu too.
static class MemorySaver
{
    [DllImport("kernel32.dll")]
    static extern ulong GetTickCount64();

    // A state file from before this boot counts as off: Windows' startup has relaunched those apps.
    // memory-saver.ps1 applies the same rule and removes such a file on its next run.
    public static bool IsOn(string root)
    {
        var state = new FileInfo(Path.Combine(root, "logs", "memory-saver.json"));
        DateTime bootedAt = DateTime.Now - TimeSpan.FromMilliseconds(GetTickCount64());
        return state.Exists && state.LastWriteTime > bootedAt;
    }

    public static async Task<List<SaverCandidate>> ListAsync(string root)
    {
        string json = await RunAsync(root, "List");
        var rows = new JavaScriptSerializer().Deserialize<List<Dictionary<string, object>>>(json);
        return rows.Select(row => new SaverCandidate
        {
            Id = (string)row["Id"],
            Kind = (string)row["Kind"],
            Name = (string)row["Name"],
            Cost = (string)row["Cost"],
            PrivateMB = Convert.ToInt32(row["PrivateMB"]),
            CanClose = (bool)row["CanClose"],
            Chosen = (bool)row["Chosen"],
        }).ToList();
    }

    // Keeps the choices for apps that were not running, so they are not forgotten while closed.
    public static void SaveChoices(string root, IEnumerable<string> shownIds, IEnumerable<string> chosenIds)
    {
        string path = Path.Combine(root, "memory-saver.choices.json");
        var serializer = new JavaScriptSerializer();
        var kept = new List<string>();
        if (File.Exists(path))
        {
            var saved = serializer.Deserialize<Dictionary<string, List<string>>>(File.ReadAllText(path));
            List<string> previous;
            if (saved != null && saved.TryGetValue("Close", out previous)) kept.AddRange(previous.Except(shownIds));
        }
        kept.AddRange(chosenIds);
        File.WriteAllText(path, serializer.Serialize(new Dictionary<string, object> { { "Close", kept } }));
    }

    // Runs -Mode On, Reapply or Off. Returns the script's summary line; throws with its error when it fails.
    public static async Task<string> SwitchAsync(string root, string mode)
    {
        return HiddenScript.LastLine(await RunAsync(root, mode));
    }

    static Task<string> RunAsync(string root, string mode)
    {
        ProcessStartInfo startInfo = HiddenScript.StartInfo(root, "memory-saver.ps1", "-Mode " + mode, true);
        return Task.Run(() =>
        {
            using (Process process = Process.Start(startInfo))
            {
                Task<string> errors = process.StandardError.ReadToEndAsync();
                string output = process.StandardOutput.ReadToEnd();
                process.WaitForExit();
                if (process.ExitCode != 0) throw new InvalidOperationException(HiddenScript.LastLine(errors.Result) ?? "memory-saver.ps1 failed.");
                return output;
            }
        });
    }
}

// The checklist shown before the memory saver closes anything. VS Code extensions and services are listed for
// their RAM only: the script cannot free them, so their rows cannot be ticked.
sealed class MemorySaverPicker : Form
{
    static readonly string[] GroupTitles =
    {
        "known", "Apps with a tested close and reopen",
        "other", "Other apps (ended like Task Manager's End task if they do not close on request)",
        "extension", "VS Code extensions (information only: free them in VS Code)",
        "service", "Services (information only: stopping one needs admin)",
    };

    readonly ListView list;
    readonly Label checkedLabel;

    public MemorySaverPicker(List<SaverCandidate> candidates)
    {
        Text = "Memory saver";
        Font = SystemFonts.MessageBoxFont;
        StartPosition = FormStartPosition.CenterScreen;
        TopMost = true;
        MinimizeBox = false;
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(1000, 560);

        var intro = new Label
        {
            Dock = DockStyle.Top,
            AutoSize = false,
            Height = Font.Height * 3,
            Padding = new Padding(8, 8, 8, 0),
            Text = "Tick the apps to close while Strata runs. Your ticks are remembered. Click the menu item again to reopen them.\n"
                + "RAM is private memory per app. Free RAM now: " + FreeRamText() + ". Hover a row for what you lose while it is closed.",
        };

        list = new ListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            CheckBoxes = true,
            FullRowSelect = true,
            ShowItemToolTips = true,
            HeaderStyle = ColumnHeaderStyle.Nonclickable,
        };
        list.Columns.Add("App", 300);
        list.Columns.Add("RAM", 90, HorizontalAlignment.Right);
        list.Columns.Add("While closed", 580);
        AddRows(candidates);
        list.ItemCheck += (s, e) => { if (!((SaverCandidate)list.Items[e.Index].Tag).CanClose) e.NewValue = e.CurrentValue; };
        list.ItemChecked += (s, e) => UpdateCheckedLabel();

        var closeButton = new Button { Text = "Close checked apps", AutoSize = true, DialogResult = DialogResult.OK };
        var cancelButton = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
        checkedLabel = new Label { AutoSize = true, Margin = new Padding(3, 8, 24, 3) };
        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            FlowDirection = FlowDirection.RightToLeft,
            AutoSize = true,
            Padding = new Padding(8),
        };
        buttons.Controls.AddRange(new Control[] { cancelButton, closeButton, checkedLabel });

        Controls.Add(list);
        Controls.Add(intro);
        Controls.Add(buttons);
        AcceptButton = closeButton;
        CancelButton = cancelButton;
        UpdateCheckedLabel();
    }

    public List<string> ShownIds()
    {
        return list.Items.Cast<ListViewItem>().Select(item => ((SaverCandidate)item.Tag).Id).ToList();
    }

    public List<string> CheckedIds()
    {
        return list.CheckedItems.Cast<ListViewItem>().Select(item => ((SaverCandidate)item.Tag).Id).ToList();
    }

    void AddRows(List<SaverCandidate> candidates)
    {
        for (int i = 0; i < GroupTitles.Length; i += 2)
        {
            string kind = GroupTitles[i];
            var group = new ListViewGroup(kind, GroupTitles[i + 1]);
            list.Groups.Add(group);
            foreach (SaverCandidate candidate in candidates.Where(c => c.Kind == kind).OrderByDescending(c => c.PrivateMB))
            {
                var item = new ListViewItem(new[] { candidate.Name, candidate.PrivateMB.ToString("N0") + " MB", candidate.Cost }, group)
                {
                    Tag = candidate,
                    Checked = candidate.CanClose && candidate.Chosen,
                    ToolTipText = candidate.Cost,
                };
                if (!candidate.CanClose) item.ForeColor = SystemColors.GrayText;
                list.Items.Add(item);
            }
        }
    }

    void UpdateCheckedLabel()
    {
        int total = list.CheckedItems.Cast<ListViewItem>().Sum(item => ((SaverCandidate)item.Tag).PrivateMB);
        checkedLabel.Text = "Checked: " + (total / 1024.0).ToString("0.0") + " GB";
    }

    static string FreeRamText()
    {
        using (var counter = new PerformanceCounter("Memory", "Available MBytes"))
            return (counter.NextValue() / 1024).ToString("0.0") + " GB";
    }
}

// Whether a server process is up, even if it is not answering HTTP yet. The folders are the stop scripts' filters.
static class ServerProcesses
{
    // A router or one of its model processes.
    public static bool RouterRunning() { return AnyRunning("llama-server", @"F:\AI\llama.cpp\"); }

    public static bool NinferRunning() { return AnyRunning("ninfer-serve", @"F:\AI\ninfer-3090\"); }

    // Strata's engine, which exists only while a model is loading or loaded (it exits on unload).
    // Qwen4 has its own engine, which setup installs as a component under %LOCALAPPDATA%, not in the clone.
    static readonly string ShapeEngineDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Strata\components\shapes\");

    // The -Model size of the running Strata server: run-<size>.bat starts serve\server.py with --config
    // ...\strata-<size>.json. Null when no server runs or WMI fails.
    public static string StrataServerScript()
    {
        foreach (string line in CommandLines("python.exe") ?? new List<string>())
        {
            if (line.IndexOf(@"\serve\server.py", StringComparison.OrdinalIgnoreCase) < 0) continue;
            Match config = Regex.Match(line, @"\\strata-([^""\\]+)\.json", RegexOptions.IgnoreCase);
            if (config.Success) return config.Groups[1].Value;
        }
        return null;
    }

    // Whether the running router reads logs\presets.run.ini, which the tray can change under it. True when WMI fails:
    // restarting it then would only cost its loaded model.
    public static bool RouterOnGeneratedPresets()
    {
        List<string> lines = CommandLines("llama-server.exe");
        return lines == null || lines.Any(line => line.IndexOf(@"\logs\presets.run.ini", StringComparison.OrdinalIgnoreCase) >= 0);
    }

    // The command lines of every process of that name; null when WMI fails.
    static List<string> CommandLines(string executable)
    {
        try
        {
            using (var searcher = new ManagementObjectSearcher("SELECT CommandLine FROM Win32_Process WHERE Name = '" + executable + "'"))
                return searcher.Get().Cast<ManagementBaseObject>().Select(process => process["CommandLine"] as string).Where(line => line != null).ToList();
        }
        catch (ManagementException) { return null; }
    }

    // The processes that hold an engine's model on the cards ("router", "strata" or "ninfer").
    public static List<int> EngineProcessIds(string engine)
    {
        switch (engine)
        {
            case "router": return ProcessIds("llama-server", @"F:\AI\llama.cpp\");
            case "ninfer": return ProcessIds("ninfer-serve", @"F:\AI\ninfer-3090\");
            default:
                return new[] { "strata", "strata-q4-lite", "strata-vision" }
                    .SelectMany(name => new[] { @"F:\AI\strata\terminal\engine\", ShapeEngineDir }.SelectMany(dir => ProcessIds(name, dir))).ToList();
        }
    }

    public static bool StrataEngineRunning()
    {
        return AnyRunning("strata", @"F:\AI\strata\terminal\engine\")
            || new[] { "strata", "strata-q4-lite" }.Any(name => AnyRunning(name, ShapeEngineDir));
    }

    static bool AnyRunning(string processName, string exeDir) { return ProcessIds(processName, exeDir).Count > 0; }

    static List<int> ProcessIds(string processName, string exeDir)
    {
        var ids = new List<int>();
        foreach (Process process in Process.GetProcessesByName(processName))
        {
            try
            {
                if (process.MainModule.FileName.StartsWith(exeDir, StringComparison.OrdinalIgnoreCase)) ids.Add(process.Id);
            }
            catch (Exception) { }   // exited meanwhile, or not ours to inspect
            finally { process.Dispose(); }
        }
        return ids;
    }
}

// The models model-catalog.json marks "noRefusals", by preset id, Strata size or ninfer profile; the menu tags them.
static class NoRefusals
{
    public const string Tag = "no refusals";

    // Empty when the file is missing or unreadable: the menu then tags nothing.
    public static HashSet<string> Load(string root)
    {
        try
        {
            string text = File.ReadAllText(Path.Combine(root, "model-catalog.json"));
            var catalog = (Dictionary<string, object>)new JavaScriptSerializer().DeserializeObject(text);
            var rows = (Dictionary<string, object>)catalog["entries"];
            return new HashSet<string>(rows.Where(row => IsMarked((Dictionary<string, object>)row.Value)).Select(row => row.Key));
        }
        catch (Exception) { return new HashSet<string>(); }
    }

    static bool IsMarked(Dictionary<string, object> row)
    {
        object value;
        return row.TryGetValue("noRefusals", out value) && true.Equals(value);
    }
}

// The logon task that starts this tray; the menu's "Start with Windows" toggles it.
static class LogonTask
{
    const string TaskName = "llama-router";

    // Null when the task does not exist.
    public static bool? IsEnabled()
    {
        try { return (bool)Find().Enabled; }
        catch (Exception) { return null; }
    }

    public static void SetEnabled(bool enabled)
    {
        Find().Enabled = enabled;
    }

    static dynamic Find()
    {
        dynamic scheduler = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service"));
        scheduler.Connect();
        return scheduler.GetFolder(@"\").GetTask(TaskName);
    }
}

static class Gpus
{
    // One line like "GPU 0  3.4 / 24.0 GB   GPU 1  0.0 / 24.0 GB", or null when nvidia-smi fails.
    public static string QueryMemory()
    {
        var startInfo = new ProcessStartInfo("nvidia-smi.exe",
            "--query-gpu=index,memory.used,memory.total --format=csv,noheader,nounits")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
        };
        try
        {
            using (Process process = Process.Start(startInfo))
            {
                string output = process.StandardOutput.ReadToEnd();
                process.WaitForExit();
                var parts = new List<string>();
                foreach (string line in output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    string[] fields = line.Split(',');
                    double usedGb = double.Parse(fields[1].Trim()) / 1024;
                    double totalGb = double.Parse(fields[2].Trim()) / 1024;
                    parts.Add(string.Format("GPU {0}  {1:0.0} / {2:0.0} GB", fields[0].Trim(), usedGb, totalGb));
                }
                return parts.Count > 0 ? string.Join("   ", parts) : null;
            }
        }
        catch (Exception)
        {
            return null;
        }
    }
}

sealed partial class TrayApp : ApplicationContext
{
    const string AppName = "Llama Router";
    const int PollIntervalMs = 2000;
    // start-router.ps1 needs a few seconds before the router answers HTTP.
    static readonly TimeSpan StartGracePeriod = TimeSpan.FromSeconds(60);
    // Strata answers HTTP only once its model is in RAM: 1-3 minutes, longer on a cold file cache.
    static readonly TimeSpan StrataStartGracePeriod = TimeSpan.FromMinutes(10);
    // Consulted only while no ninfer-serve.exe exists (run.bat takes a few seconds before starting it): a running
    // process says by itself that ninfer is still loading.
    static readonly TimeSpan NinferStartGracePeriod = TimeSpan.FromMinutes(1);
    // ninfer answers 8-13 s after its start; a cold model file read from disk can take longer.
    static readonly TimeSpan NinferLoadWarning = TimeSpan.FromMinutes(3);

    static readonly MethodInfo ShowContextMenu =
        typeof(NotifyIcon).GetMethod("ShowContextMenu", BindingFlags.Instance | BindingFlags.NonPublic);

    readonly string root;
    readonly RouterClient client = new RouterClient();
    readonly ScriptProcess routerProcess;
    readonly StrataClient strata = new StrataClient();
    readonly ScriptProcess strataProcess;
    readonly NinferClient ninfer = new NinferClient();
    readonly ScriptProcess ninferProcess;
    List<string> presetOrder;   // re-read after a removal
    readonly Dictionary<RouterState, Icon> stateIcons = new Dictionary<RouterState, Icon>();
    readonly NotifyIcon tray;
    readonly ContextMenuStrip menu;
    readonly System.Windows.Forms.Timer pollTimer;
    readonly SynchronizationContext uiContext;

    // One top-level row per engine, naming its state; the submenu holds its models and actions.
    ToolStripMenuItem gpuItem, routerMenu, unloadItem, chatItem;
    ToolStripMenuItem startStopItem, restartItem, reserveGpuItem, shareItem, autostartItem;
    ToolStripMenuItem strataMenu, strataStopItem, strataUnloadItem, strataAppItem;
    ToolStripMenuItem ninferMenu, ninferHintItem, ninferStopItem;
    ToolStripSeparator routerModelsEnd;          // router models are listed above it
    readonly List<ToolStripMenuItem> routerModelItems = new List<ToolStripMenuItem>();
    readonly List<ToolStripMenuItem> strataSizeItems = new List<ToolStripMenuItem>();
    readonly List<ToolStripMenuItem> ninferModelItems = new List<ToolStripMenuItem>();
    readonly Dictionary<RouterState, Image> stateDots = new Dictionary<RouterState, Image>();
    Font regularFont, boldFont;                  // an engine row's two styles
    ToolStripSeparator strataSizesEnd, ninferModelsEnd;
    HashSet<string> noRefusals;                  // re-read each time the menu opens
    ToolStripMenuItem chooseSettingsItem;
    HashSet<string> customSettings = new HashSet<string>();   // "<engine>/<id>" of models whose settings differ from the built-in ones; re-read with it
    ToolStripMenuItem memorySaverItem, memorySaverReapplyItem, routerIdleMenu, strataIdleMenu;
    bool memorySaverSwitching;
    bool reserveGpu0;   // tray-settings.json's ReserveGpu0; only this tray writes it
    bool shareOnNetwork;   // tray-settings.json's ShareOnNetwork; only this tray writes it

    // The first is also start-strata.ps1's default.
    static readonly StrataSize[] StrataSizes =
    {
        new StrataSize("swift-iq3_s", "Swift 1.5 IQ3_S", null, null),
        new StrataSize("qwen4-35b-a3b-custom-ud-q8-k-xl", "Qwen4 35B-A3B UD-Q8_K_XL", "1M context, images", null),
        new StrataSize("qwen4-35b-a3b-custom-swift-q8-k-xl", "Swift Qwen4 35B-A3B Q8_K_XL", "1M context, images, fine-tuned to think less", null),
        new StrataSize("qwen4-35b-a3b-custom-abliterated-q8-k-xl", "Abliterated Qwen4 35B-A3B Q8_K_XL", "1M context, images, backup", null),
        new StrataSize("qwen4-35b-a3b-ud-q4_k_xl", "Qwen4 35B-A3B UD-Q4_K_XL on GPU 1", "1M context, images", null),
        new StrataSize("qwen4-35b-a3b-q8-par3", "Qwen4 35B-A3B UD-Q8_K_XL, 3 slots", "3 conversations at 262K, images", null),
        new StrataSize("qwen4-35b-a3b-q6-par3", "Qwen4 35B-A3B UD-Q6_K_XL, 3 slots, room on GPU 0", "3 conversations at 384K, images", null),
        new StrataSize("qwen4-35b-a3b-swift-q8-par3", "Swift Qwen4 35B-A3B Q8_K_XL, 3 slots", "3 conversations at 262K, images, thinks less", null),
        new StrataSize("iq3_xxs", "Flash-Next IQ3_XXS", "fastest", null),
        new StrataSize("iq3_xxs-gpu0room", "Flash-Next IQ3_XXS, room on GPU 0", "~4.5 GB of GPU 0 left free", null),
        new StrataSize("unsloth-ud-q4_k_xl", "Flash-Next UD-Q4_K_XL", "4-bit, more accurate, slower",
            "UD-Q4_K_XL leaves only ~4 GB of RAM free. Turn on the memory saver if other apps are open."),
    };

    // ninfer-profiles.json's rows; the first is also start-ninfer.ps1's default. Re-read after a removal.
    NinferModel[] NinferModels;

    StrataState strataState = StrataState.Stopped;
    bool strataLoading;                 // a load the tray sent is in flight
    bool strataLaunching;               // a menu Start is stopping ninfer before it launches Strata
    StrataSize strataSize;              // the size whose server runs, or null when unknown; two sizes can share a model id
    bool strataSizeLooked;              // the running server's command line was read for its size this run
    DateTime? strataStartRequestedAt;   // set while the tray waits for a Strata it started
    bool strataUnloading;               // an unload the tray sent is in flight
    bool strataStopping;                // stop-strata.ps1 is running
    string strataYieldedTo;             // the router model Strata was last unloaded for
    string routerYieldedToStrata;       // the router model last unloaded because Strata was loading
    bool routerYieldUnloading;          // that unload is in flight
    bool routerYieldFailed;             // its last attempt failed (its error shows once)
    bool strataEngineLoading;           // Strata's engine is up but /health does not say loaded: a client's request is loading it

    NinferState ninferState = NinferState.Stopped;
    DateTime? ninferStartRequestedAt;   // set while the tray waits for a ninfer it started
    bool ninferStopping;                // stop-ninfer.ps1 is running
    bool ninferLaunching;               // a menu Start is stopping Strata and the router before it launches ninfer
    bool routerYieldedToNinfer;         // the tray stopped the router to start ninfer; it starts again when ninfer stops

    RouterState state = RouterState.Stopped;
    List<ModelInfo> models = new List<ModelInfo>();
    ModelInfo activeModel;          // the model that is loaded, loading or unloading
    DateTime? startRequestedAt;     // set while the tray waits for a router it started
    bool stopping;
    bool quitting;
    bool refreshing;
    int routerChanges;              // counts the reloads and loads the tray sent: a poll that began before one is out of date

    // A load asked for from this menu, followed until it succeeds or fails.
    string requestedModel;
    bool requestedModelSeenLoading;
    DateTime requestedAt;

    public TrayApp(string root, EventWaitHandle activate)
    {
        this.root = root;
        routerProcess = new ScriptProcess(root, "start-router.ps1", "stop-router.ps1");
        strataProcess = new ScriptProcess(root, "start-strata.ps1", "stop-strata.ps1");
        ninferProcess = new ScriptProcess(root, "start-ninfer.ps1", "stop-ninfer.ps1");
        presetOrder = ReadPresetOrder(Path.Combine(root, "presets.ini"));
        string ninferError = LoadNinferModels();
        reserveGpu0 = TraySettings.GetFlag(root, TraySettings.ReserveGpu0Key);
        shareOnNetwork = TraySettings.GetFlag(root, TraySettings.ShareOnNetworkKey);
        switchboardEnabled = TraySettings.GetFlag(root, TraySettings.SwitchboardKey);

        int iconSize = SystemInformation.SmallIconSize.Width;
        foreach (RouterState each in Enum.GetValues(typeof(RouterState)))
            stateIcons[each] = TrayIcons.CreateIcon(iconSize, TrayIcons.ColorFor(each));

        menu = BuildMenu();
        uiContext = SynchronizationContext.Current;   // installed by the first control, the menu

        tray = new NotifyIcon { ContextMenuStrip = menu, Icon = stateIcons[state], Text = AppName, Visible = true };
        tray.MouseUp += (sender, e) => { if (e.Button == MouseButtons.Left) ShowContextMenu.Invoke(tray, null); };
        NotifyNinferProfiles(ninferError);

        ThreadPool.RegisterWaitForSingleObject(activate,
            (ignored, timedOut) => uiContext.Post(unused => AnnounceAlreadyRunning(), null), null, -1, false);

        pollTimer = new System.Windows.Forms.Timer { Interval = PollIntervalMs };
        pollTimer.Tick += async (sender, e) => await RefreshAsync();

        StartUp();
    }

    async void StartUp()
    {
        List<ModelInfo> current = await client.GetModelsAsync();
        // Adopt a router that is already up (started in a window, or left behind by a crashed tray). A running ninfer
        // is adopted too: start-router.ps1 would stop it.
        if (current == null && !ServerProcesses.RouterRunning() && !ServerProcesses.NinferRunning()) StartRouter();
        await RefreshAsync();
        pollTimer.Start();
        ApplyModelFinder();   // first: the front door reads settings through its catalog
        ApplySwitchboard();
    }

    // ---- Menu ----

    ContextMenuStrip BuildMenu()
    {
        var strip = new ContextMenuStrip();
        foreach (RouterState each in Enum.GetValues(typeof(RouterState)))
            stateDots[each] = TrayIcons.CreateDot(TrayIcons.ColorFor(each));
        noRefusals = NoRefusals.Load(root);
        regularFont = strip.Font;
        boldFont = new Font(regularFont, FontStyle.Bold);

        gpuItem = new ToolStripMenuItem("GPU memory...") { Enabled = false };
        BuildRouterMenu();
        BuildStrataMenu();
        BuildNinferMenu();

        var finderItem = new ToolStripMenuItem("Model finder (which models fit)", null, (s, e) => OpenPath(ModelFinderUrl));
        chooseSettingsItem = new ToolStripMenuItem("Choose settings before loading", null, (s, e) => ToggleChooseSettings())
        {
            Checked = TraySettings.GetFlag(root, TraySettings.ChooseLoadSettingsKey),
            ToolTipText = "A click on a model opens its settings first, for that load or to save them",
        };
        chatItem = new ToolStripMenuItem("Open chat in browser", null, (s, e) => OpenPath(RouterClient.BaseUrl + "/"));
        reserveGpuItem = new ToolStripMenuItem("Reserve GPU 0 for ComfyUI (single-GPU models only)", null,
            (s, e) => RunAction(ToggleReserveGpuAsync));
        var quitItem = new ToolStripMenuItem("Quit (stops the router, Strata and ninfer)", null, (s, e) => Quit());

        strip.Items.AddRange(new ToolStripItem[]
        {
            gpuItem,
            new ToolStripSeparator(),
            routerMenu, strataMenu, ninferMenu,
            new ToolStripSeparator(),
            chooseSettingsItem, finderItem, chatItem,
            new ToolStripSeparator(),
            reserveGpuItem, BuildSettingsMenu(), BuildFilesMenu(),
            new ToolStripSeparator(),
            quitItem,
        });
        strip.Opening += (s, e) => OnMenuOpening();
        UpdateMenu();
        return strip;
    }

    static ToolStripMenuItem Submenu(string title, params ToolStripItem[] items)
    {
        var menuItem = new ToolStripMenuItem(title);
        menuItem.DropDownItems.AddRange(items);
        return menuItem;
    }

    void BuildRouterMenu()
    {
        routerModelsEnd = new ToolStripSeparator();
        unloadItem = new ToolStripMenuItem("Unload model (free GPUs)", null, (s, e) => RunAction(UnloadAsync));
        restartItem = new ToolStripMenuItem("Restart router (reload presets.ini)", null, (s, e) => RunAction(RestartAsync));
        startStopItem = new ToolStripMenuItem("Start router", null, (s, e) => RunAction(StartOrStopAsync));
        routerMenu = Submenu("Router", routerModelsEnd, unloadItem, restartItem, startStopItem);
    }

    void BuildStrataMenu()
    {
        foreach (StrataSize size in StrataSizes)
            strataSizeItems.Add(new ToolStripMenuItem(size.Label, null, (s, e) => RunAction(() => PickAsync("strata", size.Script))) { Tag = size });
        strataUnloadItem = new ToolStripMenuItem("Unload model (free GPUs)", null, (s, e) => RunAction(() => UnloadStrataAsync(null)));
        strataStopItem = new ToolStripMenuItem("Stop Strata", null,
            (s, e) => RunAction(() => StopStrataAsync(StrataStopFailure)));
        strataAppItem = new ToolStripMenuItem("Open Strata app", null, (s, e) => OpenPath(StrataClient.BaseUrl + "/"));
        memorySaverItem = new ToolStripMenuItem("Memory saver", null, (s, e) => RunAction(ToggleMemorySaverAsync));
        memorySaverReapplyItem = new ToolStripMenuItem("Memory saver: close apps again...", null,
            (s, e) => RunAction(ReapplyMemorySaverAsync));
        strataMenu = Submenu("Strata", strataSizeItems.ToArray());
        strataSizesEnd = new ToolStripSeparator();
        strataMenu.DropDownItems.AddRange(new ToolStripItem[]
        {
            strataSizesEnd,
            strataUnloadItem, strataStopItem, strataAppItem,
            new ToolStripSeparator(),
            memorySaverItem, memorySaverReapplyItem,
        });
    }

    void BuildNinferMenu()
    {
        ninferHintItem = new ToolStripMenuItem("Starting one stops the router and Strata") { Enabled = false };
        ninferStopItem = new ToolStripMenuItem("Stop ninfer", null, (s, e) => RunAction(StopNinferAsync));
        ninferModelsEnd = new ToolStripSeparator();
        ninferMenu = Submenu("ninfer", ninferModelsEnd, ninferHintItem, ninferStopItem);
        FillNinferMenu();
    }

    ToolStripMenuItem BuildSettingsMenu()
    {
        shareItem = new ToolStripMenuItem("Share router on the network (LAN and Tailscale)", null,
            (s, e) => RunAction(ToggleShareAsync));
        switchboardItem = new ToolStripMenuItem("Front door on :" + Switchboard.Port + " (loads any model on request)", null,
            (s, e) => RunAction(ToggleSwitchboardAsync));
        switchboardTokenItem = new ToolStripMenuItem("Open front-door token", null, (s, e) => OpenPath(SwitchboardTokenPath()));
        routerIdleMenu = BuildIdleMenu("Router models: free GPUs when idle", TraySettings.RouterIdleKey, 0, "router");
        strataIdleMenu = BuildIdleMenu("Strata: unload when idle", TraySettings.StrataIdleKey, 15, "Strata");
        autostartItem = new ToolStripMenuItem("Start with Windows", null, (s, e) => ToggleAutostart());
        return Submenu("Settings",
            shareItem, switchboardItem, switchboardTokenItem,
            new ToolStripSeparator(),
            routerIdleMenu, strataIdleMenu,
            new ToolStripSeparator(),
            autostartItem);
    }

    ToolStripMenuItem BuildFilesMenu()
    {
        Func<string, string[], ToolStripMenuItem> open = (title, path) =>
            new ToolStripMenuItem(title, null, (s, e) => OpenPath(Path.Combine(root, Path.Combine(path))));
        return Submenu("Logs and files",
            open("Router log", new[] { "logs", "server.log" }),
            open("Strata log", new[] { "logs", "strata.log" }),
            open("ninfer log", new[] { "logs", "ninfer.log" }),
            new ToolStripSeparator(),
            open("Edit presets.ini", new[] { "presets.ini" }),
            open("llama-serve folder", new string[0]));
    }

    static readonly int[] IdleChoicesMinutes = { 0, 15, 30, 60, 120, 240 };

    // A submenu of idle times. The choice is saved at once and used the next time the server starts.
    ToolStripMenuItem BuildIdleMenu(string title, string key, int defaultMinutes, string serverName)
    {
        var parent = new ToolStripMenuItem(title) { Tag = new KeyValuePair<string, int>(key, defaultMinutes) };
        foreach (int minutes in IdleChoicesMinutes)
        {
            int choice = minutes;
            parent.DropDownItems.Add(new ToolStripMenuItem(IdleLabel(choice), null, (s, e) =>
            {
                TraySettings.SetMinutes(root, key, choice);
                MarkIdleChoice(parent);
                Notify("Saved. The " + serverName + " uses \"" + IdleLabel(choice) + "\" from its next start.", ToolTipIcon.Info);
            }) { Tag = choice });
        }
        MarkIdleChoice(parent);
        return parent;
    }

    static string IdleLabel(int minutes)
    {
        if (minutes == 0) return "Never";
        return minutes < 60 ? minutes + " minutes" : minutes / 60 + (minutes == 60 ? " hour" : " hours");
    }

    void MarkIdleChoice(ToolStripMenuItem parent)
    {
        var setting = (KeyValuePair<string, int>)parent.Tag;
        int current = TraySettings.GetMinutes(root, setting.Key, setting.Value);
        foreach (ToolStripMenuItem item in parent.DropDownItems)
            item.Checked = (int)item.Tag == current;
    }

    // The profiles sit above the separator; the hint and Stop below it stay when the list is read again.
    void FillNinferMenu()
    {
        foreach (ToolStripMenuItem item in ninferModelItems) item.Dispose();
        ninferModelItems.Clear();
        foreach (NinferModel model in NinferModels)
        {
            var item = new ToolStripMenuItem(model.Label, null, (s, e) => RunAction(() => PickAsync("ninfer", model.Script))) { Tag = model };
            ninferMenu.DropDownItems.Insert(ninferModelItems.Count, item);
            ninferModelItems.Add(item);
        }
    }

    // The right-hand column of a model's menu item.
    void TagNoRefusals(ToolStripMenuItem item, string catalogKey)
    {
        item.ShortcutKeyDisplayString = noRefusals.Contains(catalogKey) ? NoRefusals.Tag : null;
    }

    // An engine's top-level row: its state in words and as a colored dot, bold while it holds the GPUs.
    void ShowEngineRow(ToolStripMenuItem row, string text, RouterState dot, string engine, string runningKey)
    {
        if (runningKey != null) text += CustomMark(engine, runningKey);
        if (runningKey != null && noRefusals.Contains(runningKey)) text += " (" + NoRefusals.Tag + ")";
        row.Text = text;
        row.Image = stateDots[dot];
        bool holdsGpus = dot == RouterState.Loading || dot == RouterState.Loaded;
        row.Font = holdsGpus ? boldFont : regularFont;
        row.DropDown.Font = regularFont;   // it would otherwise inherit the row's bold
    }

    // Reads ninfer-profiles.json into NinferModels; the reason it could not, or null.
    string LoadNinferModels()
    {
        string error;
        NinferModels = NinferModel.Load(root, out error);
        return error;
    }

    // A broken ninfer-profiles.json empties the ninfer menu and the front door's ninfer models, so it says why.
    void NotifyNinferProfiles(string error)
    {
        if (error != null) Notify("ninfer-profiles.json could not be read, so no ninfer model is listed: " + error, ToolTipIcon.Warning);
    }

    // A preset or profile added by hand while the tray runs reaches the menu and the front door within a poll.
    DateTime modelFilesStamp;
    void ReloadModelListsIfEdited()
    {
        DateTime stamp = new[] { "presets.ini", "ninfer-profiles.json" }
            .Select(name => File.GetLastWriteTimeUtc(Path.Combine(root, name))).Max();
        if (modelFilesStamp == default(DateTime)) { modelFilesStamp = stamp; return; }
        if (stamp == modelFilesStamp) return;
        try
        {
            ReloadModelLists();
            if (switchTargets != null) switchTargets = BuildSwitchTargets();
        }
        catch (IOException) { return; }   // an editor still holds the file: the next poll reads it
        modelFilesStamp = stamp;
    }

    // After remove-model.ps1 changed presets.ini, a Strata config or ninfer-profiles.json. The router's own list
    // keeps a removed preset until the router restarts.
    void ReloadModelLists()
    {
        presetOrder = ReadPresetOrder(Path.Combine(root, "presets.ini"));
        NotifyNinferProfiles(LoadNinferModels());
        FillNinferMenu();
        UpdateMenu();
    }

    async void OnMenuOpening()
    {
        MarkIdleChoice(routerIdleMenu);
        MarkIdleChoice(strataIdleMenu);
        bool? autostart = LogonTask.IsEnabled();
        autostartItem.Visible = autostart.HasValue;
        autostartItem.Checked = autostart == true;

        noRefusals = NoRefusals.Load(root);
        customSettings = ReadCustomSettings();
        UpdateMenu();
        gpuItem.Text = "GPU memory...";
        string gpus = await Task.Run(() => Gpus.QueryMemory());
        gpuItem.Text = gpus ?? "GPU memory unavailable (nvidia-smi failed)";
    }

    void UpdateMenu()
    {
        bool answering = IsAnswering(state);

        RebuildModelItems(answering);
        ShowEngineRow(routerMenu, RouterRowText(), state, "router", activeModel == null ? null : activeModel.Id);
        unloadItem.Enabled = answering && activeModel != null;
        chatItem.Enabled = answering;

        bool ninferStopped = ninferState == NinferState.Stopped && !ninferStopping;
        if (state != RouterState.Stopped) startStopItem.Text = "Stop router";
        else startStopItem.Text = ninferStopped ? "Start router" : "Start router (stops ninfer)";
        startStopItem.Enabled = state != RouterState.Stopping && !ninferStopping;
        restartItem.Enabled = answering;
        bool reserved = reserveGpu0;
        reserveGpuItem.Checked = reserved;
        reserveGpuItem.Enabled = state != RouterState.Starting && state != RouterState.Stopping;
        shareItem.Checked = shareOnNetwork;
        shareItem.Enabled = reserveGpuItem.Enabled;
        switchboardItem.Checked = switchboardEnabled;

        // Strata stops answering as soon as it is killed, so the poll says Stopped while stop-strata.ps1 still waits.
        bool strataStopped = strataState == StrataState.Stopped && !strataStopping;
        UpdateStrataSizeItems(strataStopped, reserved);
        strataSizesEnd.Visible = StrataSizes.Any(size => size.Installed);
        StrataSize runningSize = strataStopped ? null : RunningStrataSize();
        ShowEngineRow(strataMenu, StrataStatusText(), StrataDot(), "strata", runningSize == null ? null : runningSize.Script);
        strataStopItem.Visible = !strataStopped;
        strataStopItem.Enabled = !strataStopping;
        strataUnloadItem.Enabled = strataState == StrataState.Loaded && !strataUnloading;
        strataAppItem.Enabled = strataState == StrataState.Loaded || strataState == StrataState.Unloaded;

        NinferModel runningModel = ninferStopped ? null : RunningNinferModel();
        ShowEngineRow(ninferMenu, NinferStatusText(), NinferDot(), "ninfer", runningModel == null ? null : runningModel.Script);
        ninferModelsEnd.Visible = ninferModelItems.Count > 0;
        ninferHintItem.Visible = ninferStopped && ninferModelItems.Count > 0;
        // The list stays while ninfer runs: picking another profile replaces it (Strata's menu works the same way).
        bool canPick = !ninferLaunching && !ninferStopping && ninferState != NinferState.Starting;
        foreach (ToolStripMenuItem item in ninferModelItems)
        {
            var model = (NinferModel)item.Tag;
            bool running = !ninferStopped && ninfer.Model == model.ModelId;
            item.Checked = running;
            item.Text = model.Label + CustomMark("ninfer", model.Script) + (running ? "  (running)" : "");
            item.Enabled = canPick && !(reserved && model.BothGpus);
            TagNoRefusals(item, model.Script);
        }
        ninferStopItem.Visible = !ninferStopped;
        ninferStopItem.Text = routerYieldedToNinfer ? "Stop ninfer and restart the router" : "Stop ninfer";
        ninferStopItem.Enabled = !ninferStopping && !ninferLaunching;

        bool saverOn = MemorySaver.IsOn(root);
        memorySaverItem.Checked = saverOn;
        memorySaverItem.Enabled = !memorySaverSwitching;
        if (!memorySaverSwitching)
            memorySaverItem.Text = saverOn ? "Memory saver on: reopen the closed apps" : "Memory saver: close apps to free RAM...";
        memorySaverReapplyItem.Visible = saverOn;
        memorySaverReapplyItem.Enabled = !memorySaverSwitching;
    }

    // A click on a size starts Strata with it, replacing a size that runs, which is ticked. While GPU 0 is reserved,
    // only the sizes on GPU 1 alone can be picked.
    void UpdateStrataSizeItems(bool strataStopped, bool reserved)
    {
        bool canPick = !strataStopping && !strataLaunching && !StrataIsLoading();
        foreach (ToolStripMenuItem item in strataSizeItems)
        {
            var size = (StrataSize)item.Tag;
            bool running = !strataStopped && IsRunningSize(size);
            item.Checked = running;
            item.Visible = size.Installed;
            item.Enabled = canPick && !(reserved && size.BothGpus);
            TagNoRefusals(item, size.Script);
            string suffix = "";
            if (running) suffix = strataState == StrataState.Loaded ? "  (loaded)" : "  (unloaded, click to load)";
            item.Text = size.Label + CustomMark("strata", size.Script) + suffix;
        }
    }

    string RouterRowText()
    {
        if (state == RouterState.Idle) return "Router ready, no model loaded";
        bool hasModel = state == RouterState.Loading || state == RouterState.Loaded;
        return hasModel ? "Router: " + StatusText() : StatusText();
    }

    RouterState StrataDot()
    {
        if (strataStopping) return RouterState.Stopping;
        if (strataLaunching || StrataIsLoading()) return RouterState.Loading;
        if (strataState == StrataState.Loaded) return RouterState.Loaded;
        return strataState == StrataState.Unloaded ? RouterState.Idle : RouterState.Stopped;
    }

    RouterState NinferDot()
    {
        if (ninferStopping) return RouterState.Stopping;
        if (ninferLaunching || ninferState == NinferState.Starting) return RouterState.Starting;
        return ninferState == NinferState.Ready ? RouterState.Loaded : RouterState.Stopped;
    }

    string StrataStatusText()
    {
        if (strataStopping) return "Strata stopping...";
        if (strataLaunching) return "Strata starting: stopping ninfer first...";
        if (strataState != StrataState.Starting && (strataLoading || strataEngineLoading)) return "Strata loading the model (1-3 min)...";
        switch (strataState)
        {
            case StrataState.Stopped: return "Strata stopped";
            case StrataState.Starting: return "Strata starting (1-3 min)...";
            case StrataState.Unloaded: return "Strata ready, model unloaded (loads on use)";
            default: return "Strata loaded: " + StrataModelLabel();
        }
    }

    // A server started by hand with another model shows its own id.
    string StrataModelLabel()
    {
        var sizes = StrataSizes.Select(s => new KeyValuePair<string, string>(s.Name, s.ModelId)).ToList();
        return StrataClient.RunningName(sizes, Array.IndexOf(StrataSizes, strataSize), strata.Model);
    }

    string NinferStatusText()
    {
        if (ninferStopping) return "ninfer stopping...";
        if (ninferLaunching) return "ninfer starting: stopping the router and Strata first...";
        switch (ninferState)
        {
            case NinferState.Stopped: return "ninfer stopped";
            case NinferState.Starting: return "ninfer starting (about 10 s)...";
            default: return "ninfer ready: " + NinferModelLabel() + ", port 8412";
        }
    }

    // The NinferModels row of the running server; null while stopped or for a model started by hand.
    NinferModel RunningNinferModel() { return NinferModels.FirstOrDefault(m => m.ModelId == ninfer.Model); }

    // A server started by hand with another model shows its own id.
    string NinferModelLabel()
    {
        NinferModel known = RunningNinferModel();
        if (known != null) return known.Name;
        return ninfer.Model ?? "ninfer";
    }

    static bool IsAnswering(RouterState state)
    {
        return state == RouterState.Idle || state == RouterState.Loading || state == RouterState.Loaded;
    }

    void RebuildModelItems(bool answering)
    {
        List<string> ids = models.Select(m => m.Id).ToList();
        if (!routerModelItems.Select(item => (string)item.Tag).SequenceEqual(ids))
        {
            foreach (ToolStripMenuItem item in routerModelItems) item.Dispose();
            routerModelItems.Clear();
            foreach (string id in ids)
            {
                string target = id;
                var item = new ToolStripMenuItem(id, null, (s, e) => RunAction(() => PickAsync("router", target))) { Tag = id };
                routerMenu.DropDownItems.Insert(routerModelItems.Count, item);
                routerModelItems.Add(item);
            }
        }

        routerModelsEnd.Visible = ids.Count > 0;
        foreach (ToolStripMenuItem item in routerModelItems)
        {
            string id = (string)item.Tag;
            bool active = activeModel != null && activeModel.Id == id;
            item.Checked = active;
            item.Enabled = answering;
            TagNoRefusals(item, id);
            item.Text = active && activeModel.Status != "loaded" ? id + "  (" + activeModel.Status + "...)" : id;
            ModelInfo info = models.First(m => m.Id == id);
            if (info.Status == "sleeping") item.Text = id + "  (asleep, wakes on use)";
            item.Text += CustomMark("router", id);
        }
    }

    string StatusText()
    {
        switch (state)
        {
            case RouterState.Stopped: return "Router stopped";
            case RouterState.Starting: return "Router starting...";
            case RouterState.Stopping: return "Router stopping...";
            case RouterState.Idle: return "Ready, no model loaded";
            case RouterState.Loading: return activeModel.Id + " " + activeModel.Status + "...";
            default: return activeModel.Id + " loaded";
        }
    }

    // ---- State ----

    async Task RefreshAsync()
    {
        if (refreshing || quitting) return;
        ReloadModelListsIfEdited();
        refreshing = true;
        try
        {
            int changesBefore = routerChanges;
            Task<List<ModelInfo>> routerQuery = client.GetModelsAsync();
            Task<bool?> strataQuery = strata.GetLoadedAsync();
            // A connect to a closed local port takes ~2 s to fail on Windows, longer than a poll, so probe ninfer
            // only while its process exists.
            bool ninferProcess = ServerProcesses.NinferRunning();
            if (!ninferProcess) ninfer.ForgetModel();
            Task<bool> ninferQuery = ninferProcess ? ninfer.IsAnsweringAsync() : Task.FromResult(false);
            List<ModelInfo> latest = await routerQuery;
            bool? strataLoaded = await strataQuery;
            bool ninferAnswering = await ninferQuery;
            if (quitting || changesBefore != routerChanges) return;
            strataState = ClassifyStrata(strataLoaded);
            TrackStrataSize();
            strataEngineLoading = !strataStopping && strataState != StrataState.Loaded && ServerProcesses.StrataEngineRunning();
            bool ninferStartPending = ninferStartRequestedAt.HasValue;   // a failed start has its own notice
            // Checked again: a menu Stop or Start can finish while the queries above wait.
            ninferState = ClassifyNinfer(ninferAnswering, ServerProcesses.NinferRunning());
            Apply(latest);
            KeepGpusExclusive();
            KeepRouterPresetsCurrent();
            WatchFit();
            ApplyPendingSwitchboardRebind();
            // ninfer exited without the menu's Stop (it crashed, failed to start, or a script stopped it).
            if (ninferState == NinferState.Stopped && !ninferStopping && routerYieldedToNinfer)
            {
                if (!ninferStartPending) Notify("ninfer stopped. Starting the router again.", ToolTipIcon.Warning);
                RestoreRouterAfterNinfer();
            }
        }
        finally
        {
            refreshing = false;
        }
    }

    void Apply(List<ModelInfo> latest)
    {
        RouterState previous = state;
        if (latest != null)
        {
            startRequestedAt = null;
            models = SortByPresetOrder(latest);
        }
        activeModel = latest == null ? null : latest.FirstOrDefault(m => m.Status != "unloaded" && m.Status != "sleeping");   // asleep = VRAM already free
        state = Classify(latest);

        FollowRequestedLoad();
        if (IsAnswering(previous) && state == RouterState.Stopped)
            Notify("The router stopped. Start it again from this menu.", ToolTipIcon.Warning);

        ShowState(state);
    }

    void ShowState(RouterState newState)
    {
        state = newState;
        // With no router model on the GPUs, the icon and tooltip follow Strata or ninfer.
        bool routerHoldsGpus = state == RouterState.Loading || state == RouterState.Loaded;
        RouterState iconState = state;
        string tooltip = StatusText();
        if (!routerHoldsGpus && strataState == StrataState.Loaded)
        {
            iconState = RouterState.Loaded;
            tooltip = StrataStatusText();
        }
        else if (!routerHoldsGpus && StrataIsLoading())
        {
            iconState = RouterState.Loading;
            tooltip = StrataStatusText();
        }
        else if (!routerHoldsGpus && ninferState != NinferState.Stopped)
        {
            iconState = ninferState == NinferState.Ready ? RouterState.Loaded : RouterState.Loading;
            tooltip = NinferStatusText();
        }
        tray.Icon = stateIcons[iconState];
        tray.Text = TrimTooltip(AppName + ": " + tooltip);
        UpdateMenu();
    }

    StrataState ClassifyStrata(bool? loaded)
    {
        if (loaded.HasValue)
        {
            strataStartRequestedAt = null;
            return loaded.Value ? StrataState.Loaded : StrataState.Unloaded;
        }
        bool starting = StillStarting(ref strataStartRequestedAt, strataProcess, StrataStartGracePeriod,
            "Strata did not start. Open the Strata log for details.");
        return starting ? StrataState.Starting : StrataState.Stopped;
    }

    // A busy ninfer can miss the 5 s health timeout, so only a gone process counts as stopped.
    NinferState ClassifyNinfer(bool answering, bool processRunning)
    {
        if (answering)
        {
            ninferStartRequestedAt = null;
            return NinferState.Ready;
        }
        if (processRunning)
        {
            // A stuck load keeps the process up without ever answering: say so once.
            if (ninferStartRequestedAt.HasValue && DateTime.Now - ninferStartRequestedAt.Value > NinferLoadWarning)
            {
                ninferStartRequestedAt = null;
                Notify("ninfer has not answered for " + NinferLoadWarning.TotalMinutes
                    + " minutes. Open the ninfer log, or use Stop ninfer.", ToolTipIcon.Warning);
            }
            return ninferState == NinferState.Ready ? NinferState.Ready : NinferState.Starting;
        }
        bool starting = StillStarting(ref ninferStartRequestedAt, ninferProcess, NinferStartGracePeriod,
            "ninfer did not start. Open the ninfer log for details.");
        return starting ? NinferState.Starting : NinferState.Stopped;
    }

    // Whether a server this tray launched may still come up: its launcher is alive and the grace period has not
    // passed. Otherwise clears `requestedAt` and, if a start was pending, shows `failure`.
    bool StillStarting(ref DateTime? requestedAt, ScriptProcess process, TimeSpan grace, string failure)
    {
        if (!requestedAt.HasValue) return false;
        if (process.Launcher != null && DateTime.Now - requestedAt.Value < grace) return true;
        requestedAt = null;
        Notify(failure, ToolTipIcon.Error);
        return false;
    }

    // Once ninfer has stopped: starts the router again if the tray stopped it for ninfer.
    void RestoreRouterAfterNinfer()
    {
        if (!routerYieldedToNinfer) return;
        routerYieldedToNinfer = false;
        if (state == RouterState.Stopped) StartRouter();
    }

    // Strata is starting, or a menu click or a client request is loading its model.
    bool StrataIsLoading()
    {
        return strataState == StrataState.Starting || strataLoading || strataEngineLoading;
    }

    // The router has no hook before it loads a model, so a load Pi asks the router for while Strata holds the
    // GPUs is caught here, on the next poll. Strata's own reloads unload the router first (its before_load).
    // Strata loaded: it yields. Strata's engine mid-load: the router model yields, since a graceful Strata unload is
    // not possible yet and two 20-40 GB loads at once exhausted the Windows commit limit and froze the PC
    // (2026-11-16). Only the engine counts: before it starts, start-strata.ps1 and Strata's before_load unload the
    // router model themselves. Gap: the vision encoder (strata-vision.exe) starts before the engine.
    void KeepGpusExclusive()
    {
        if (activeModel == null)
        {
            strataYieldedTo = null;
            routerYieldedToStrata = null;
            routerYieldFailed = false;
            return;
        }
        if (strataEngineLoading)
        {
            YieldRouterModelToStrata();
            return;
        }
        // Once per router load: a Strata busy answering refuses (409), and retrying every poll only repeats the toast.
        // stop-strata.ps1 unloads first; a second unload in that window would get 409 and toast a false error.
        if (strataState != StrataState.Loaded || strataUnloading || strataStopping || strataYieldedTo == activeModel.Id) return;
        string routerModel = activeModel.Id;
        strataYieldedTo = routerModel;
        RunAction(() => UnloadStrataAsync(routerModel + " is loading in the router"));
    }

    // The notice shows once per router model; the unload is sent on every poll that finds the model loading or
    // loaded, since a client that retries can start the same model again before a poll sees it gone.
    void YieldRouterModelToStrata()
    {
        string routerModel = activeModel.Id;
        if (routerYieldedToStrata != routerModel)
        {
            routerYieldedToStrata = routerModel;
            if (requestedModel == routerModel) requestedModel = null;   // a yielded menu load is not a failed load
            Notify("Strata is loading its model, so " + routerModel + " was unloaded to keep the two from loading at once. Ask for it again once Strata is ready.", ToolTipIcon.Warning);
        }
        if (routerYieldUnloading || (activeModel.Status != "loading" && activeModel.Status != "loaded")) return;
        routerYieldUnloading = true;
        RunAction(async () =>
        {
            try
            {
                string error = await client.UnloadAsync(routerModel);
                if (error != null && !routerYieldFailed)
                    Notify("Could not unload " + routerModel + ": " + error, ToolTipIcon.Error);
                routerYieldFailed = error != null;
            }
            finally
            {
                routerYieldUnloading = false;
            }
        });
    }

    RouterState Classify(List<ModelInfo> latest)
    {
        if (stopping) return RouterState.Stopping;
        if (latest == null) return IsStarting() ? RouterState.Starting : RouterState.Stopped;
        if (activeModel == null) return RouterState.Idle;
        return activeModel.Status == "loaded" ? RouterState.Loaded : RouterState.Loading;
    }

    bool IsStarting()
    {
        if (startRequestedAt.HasValue)
            return StillStarting(ref startRequestedAt, routerProcess, StartGracePeriod,
                "The router did not start. Open the server log for details.");
        return ServerProcesses.RouterRunning();
    }

    void FollowRequestedLoad()
    {
        if (requestedModel == null) return;
        ModelInfo requested = models.FirstOrDefault(m => m.Id == requestedModel);
        string status = requested == null ? null : requested.Status;

        if (state == RouterState.Stopped || state == RouterState.Stopping)
        {
            requestedModel = null;
        }
        else if (status == "loaded")
        {
            int seconds = (int)(DateTime.Now - requestedAt).TotalSeconds;
            Notify(requestedModel + " is ready (" + seconds + " s).", ToolTipIcon.Info);
            requestedModel = null;
        }
        else if (status == "loading")
        {
            requestedModelSeenLoading = true;
        }
        else if (activeModel != null)
        {
            requestedModel = null;   // something else (Pi) asked for another model meanwhile
        }
        else if (requestedModelSeenLoading)
        {
            Notify(requestedModel + " failed to load. Open the server log for details.", ToolTipIcon.Error);
            requestedModel = null;
        }
    }

    List<ModelInfo> SortByPresetOrder(List<ModelInfo> latest)
    {
        return latest
            .OrderBy(m => presetOrder.Contains(m.Id) ? presetOrder.IndexOf(m.Id) : int.MaxValue)
            .ThenBy(m => m.Id, StringComparer.Ordinal)
            .ToList();
    }

    // Section order in presets.ini groups the lanes by model family, default first.
    static List<string> ReadPresetOrder(string presetsPath)
    {
        var order = new List<string>();
        if (!File.Exists(presetsPath)) return order;
        foreach (string line in File.ReadAllLines(presetsPath))
        {
            Match section = Regex.Match(line, @"^\s*\[(.+)\]\s*$");
            if (section.Success && section.Groups[1].Value != "*") order.Add(section.Groups[1].Value);
        }
        return order;
    }

    // ---- Actions ----

    async void RunAction(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            Notify(ex.Message, ToolTipIcon.Error);
        }
        await RefreshAsync();
    }

    // A click on a model in one of the three menus.
    async Task PickAsync(string engine, string id)
    {
        if (chooseSettingsItem.Checked) await ChooseSettingsAsync(engine, id);
        else await LoadWithAsync(engine, id, await SavedSettingsAsync(engine, id));
    }

    async Task LoadWithAsync(string engine, string id, Dictionary<string, object> settings)
    {
        switch (engine)
        {
            case "router": await LoadAsync(id, settings); break;
            case "strata": await StrataSelectAsync(StrataSizes.First(size => size.Script == id), settings); break;
            default: await NinferSelectAsync(NinferModels.First(model => model.Script == id), settings); break;
        }
    }

    async Task LoadAsync(string id, Dictionary<string, object> settings)
    {
        string error = await LoadRouterModelAsync(id, settings);
        if (error != null) Notify("Could not load " + id + ": " + error, ToolTipIcon.Error);
    }

    // Gives `id` its settings (null leaves them) and asks the router to load it. Null once the request is sent.
    async Task<string> LoadRouterModelAsync(string id, Dictionary<string, object> settings)
    {
        await routerSettingsGate.WaitAsync();
        try
        {
            string error = settings == null ? null : await ApplyRouterSettingsAsync(id, settings);
            return error ?? await TryLoadAsync(id);
        }
        finally { routerSettingsGate.Release(); }
    }

    // Asks the router to load `id`, after unloading Strata's model. Null once the request is sent (the router
    // answers before the load finishes; FollowRequestedLoad reports the end); otherwise why not.
    async Task<string> TryLoadAsync(string id)
    {
        if (activeModel != null && activeModel.Id == id) return null;
        if (StrataIsLoading()) return "Strata is loading its model; load " + id + " once it has finished.";
        // UnloadStrataAsync has already shown why it failed.
        if (strataState == StrataState.Loaded && !await UnloadStrataAsync(id + " was asked for"))
            return "Could not unload Strata's model, so " + id + " was not loaded.";
        ExpectLoad();
        requestedModel = id;
        requestedModelSeenLoading = false;
        requestedAt = DateTime.Now;
        string error = await client.LoadAsync(id);
        routerChanges++;
        if (error != null) requestedModel = null;
        return error;
    }

    async Task UnloadAsync()
    {
        if (activeModel == null) return;
        string error = await client.UnloadAsync(activeModel.Id);
        if (error != null) Notify("Could not unload " + activeModel.Id + ": " + error, ToolTipIcon.Error);
    }

    async Task StartOrStopAsync()
    {
        if (state != RouterState.Stopped)
        {
            await StopRouterAsync();
            return;
        }
        // Stopping ninfer can already start the router (when the tray stopped it for ninfer).
        if (ninferState != NinferState.Stopped) await StopNinferAsync();
        if (state == RouterState.Stopped) StartRouter();
    }

    async Task RestartAsync()
    {
        await StopRouterAsync();
        StartRouter();
    }

    // start-router.ps1 reads its flags only at launch, so a running router restarts (its model unloads) for a
    // change to apply. The flag is saved only once the old router is gone; if it would not stop, nothing changes,
    // false comes back, and the router stays stopped for the user to inspect.
    async Task<bool> SetRouterFlagAsync(string key, bool value, string settingName)
    {
        bool routerRunning = state != RouterState.Stopped;
        if (routerRunning && await StopRouterAsync() != 0)
        {
            Notify("The router did not stop cleanly, so the " + settingName + " setting was not changed. Check Task Manager, then use Start router.", ToolTipIcon.Error);
            return false;
        }
        TraySettings.SetFlag(root, key, value);
        if (routerRunning) StartRouter();
        return true;
    }

    // With the flag, start-router.ps1 keeps only presets pinned to CUDA1. Reserving also stops Strata, which
    // would otherwise reload across both cards on its next request, and a two-GPU ninfer (after the flag is saved,
    // so the router it restarts reads it).
    async Task ToggleReserveGpuAsync()
    {
        bool reserve = !reserveGpu0;
        if (!await SetRouterFlagAsync(TraySettings.ReserveGpu0Key, reserve, "GPU 0")) return;
        reserveGpu0 = reserve;
        StrataSize runningSize = RunningStrataSize();
        bool stopStrata = reserve && strataState != StrataState.Stopped && !strataStopping
            && (runningSize == null || runningSize.BothGpus);
        if (stopStrata) await StopStrataAsync(StrataStopFailure);
        NinferModel running = RunningNinferModel();
        bool stopNinfer = reserve && running != null && running.BothGpus && ninferState != NinferState.Stopped && !ninferStopping;
        if (stopNinfer) await StopNinferAsync();
        string stopped = stopStrata && stopNinfer ? ", and Strata and ninfer were stopped."
            : stopStrata ? ", and Strata was stopped." : stopNinfer ? ", and ninfer was stopped." : ".";
        Notify(reserve
            ? "GPU 0 reserved: only single-GPU presets are listed" + stopped + " Two-GPU Strata and ninfer models cannot start."
            : "GPU 0 released: all presets are listed again.", ToolTipIcon.Info);
    }

    // With the flag, start-router.ps1 binds 0.0.0.0 instead of 127.0.0.1; the firewall rules decide which remote
    // machines get through (see README.md § Using it from another machine).
    async Task ToggleShareAsync()
    {
        bool share = !shareOnNetwork;
        if (!await SetRouterFlagAsync(TraySettings.ShareOnNetworkKey, share, "network sharing")) return;
        shareOnNetwork = share;
        // The front door and the model finder follow the same bind choice; one notice says where they ended up.
        string board = ApplySwitchboard();
        string finder = ApplyModelFinder();
        string when = state == RouterState.Stopped ? " once the router is started." : ".";
        bool stayedLocal = share && (finder == "local" || board == "local");
        Notify(share
            ? "Router shared on port 8410 (LAN and Tailscale)" + when
                + (stayedLocal ? " The model finder or front door stayed on this PC: run allow-tray-ports.ps1 as administrator." : "")
            : "Router is local only (127.0.0.1)" + when, stayedLocal ? ToolTipIcon.Warning : ToolTipIcon.Info);
    }

    void StartRouter()
    {
        routerYieldedToNinfer = false;   // start-router.ps1 stops ninfer
        routerPresetsApplied = PresetsWritten();
        routerProcess.Start();
        startRequestedAt = DateTime.Now;
        ShowState(RouterState.Starting);
    }

    // Returns the stop script's exit code; non-zero means a llama-server may still be running.
    async Task<int> StopRouterAsync()
    {
        stopping = true;
        activeModel = null;
        ShowState(RouterState.Stopping);
        int exitCode;
        try
        {
            exitCode = await routerProcess.StopAsync();
        }
        finally
        {
            stopping = false;
            startRequestedAt = null;
        }
        ShowState(RouterState.Stopped);   // before the next poll, so Apply does not report a crash
        return exitCode;
    }

    const string StrataStopFailure = "Strata did not stop cleanly; its processes may still hold the GPUs. Check Task Manager.";

    // A click in the Strata model menu, read against the state now (the menu may have opened before it changed):
    // stopped starts that size; the size that runs with these settings loads its model if it is unloaded; another size or
    // other settings replace it.
    async Task StrataSelectAsync(StrataSize size, Dictionary<string, object> settings)
    {
        if (strataStopping || strataLaunching || StrataIsLoading()) return;
        if (strataState == StrataState.Stopped)
        {
            await StrataStartAsync(size, settings);
        }
        else if (IsRunningSize(size) && RunsWith("strata", size.Script, settings))
        {
            if (strataState == StrataState.Unloaded) await StrataLoadAsync(size);
        }
        else if (await StopStrataAsync(StrataStopFailure) == 0)
        {
            await StrataStartAsync(size, settings);
        }
    }

    bool IsRunningSize(StrataSize size)
    {
        return StrataClient.Serves(strata.Model, size.ModelId, strataSize == null ? null : strataSize.ModelId, strataSize == size);
    }

    // The size that runs, also while it starts or has no model loaded; null when Strata is stopped or unknown.
    StrataSize RunningStrataSize() { return strataSize ?? StrataSizes.FirstOrDefault(IsRunningSize); }

    // The tray's own start names the size; after a tray relaunch or a start by hand the server's command line does,
    // read once per run. Forgotten when Strata stops, so a later start by hand of another size is read afresh.
    void TrackStrataSize()
    {
        if (strataState == StrataState.Stopped)
        {
            strataSize = null;
            strataSizeLooked = false;
            return;
        }
        if (strataSize != null || strataSizeLooked || strataState == StrataState.Starting) return;
        strataSizeLooked = true;
        string script = ServerProcesses.StrataServerScript();
        strataSize = StrataSizes.FirstOrDefault(s => s.Script == script);
    }

    // The ~4 GB-free size takes its RAM at every load, not only at server start.
    void WarnIfLowOnRam(StrataSize size)
    {
        if (size.RamWarning != null && !MemorySaver.IsOn(root)) Notify(size.RamWarning, ToolTipIcon.Warning);
    }

    // Null settings: the saved ones.
    async Task StrataStartAsync(StrataSize size, Dictionary<string, object> settings)
    {
        WarnIfLowOnRam(size);
        // Holds the menu until Starting is set: stopping ninfer takes several seconds, and a second click would
        // launch a second start script.
        strataLaunching = true;
        UpdateMenu();
        try
        {
            // start-strata.ps1 would stop ninfer too; stopping it here first brings back the router it displaced.
            if (ninferState != NinferState.Stopped) await StopNinferAsync();
            // start-strata.ps1 unloads the router's model before Strata takes the GPUs.
            string argument = await SettingsArgumentAsync("strata", size.Script, settings);
            LoadSettings.ForgetRunning(root, "strata");
            ExpectLoad();
            strataProcess.Start("-Model " + size.Script + argument);
            strataSize = size;
            strataStartRequestedAt = DateTime.Now;
            strataState = StrataState.Starting;
        }
        finally
        {
            strataLaunching = false;
        }
        ShowState(state);
    }

    // Loads the running size's model ahead of a request; Strata's before_load hook unloads the router's model first.
    async Task StrataLoadAsync(StrataSize size)
    {
        WarnIfLowOnRam(size);
        ExpectLoad();
        string error = await SendStrataControlAsync(strata.LoadAsync, busy => strataLoading = busy);
        // A Stop clicked meanwhile kills the engine, which fails the pending load; that is not an error to report.
        if (error != null && !strataStopping && strataState != StrataState.Stopped)
            Notify("Could not load Strata's model: " + error, ToolTipIcon.Error);
    }

    // Returns the error from `send` (a load or unload), or null. `setBusy` raises and lowers the flag that keeps
    // the menu, tooltip and GPU guards aware of it meanwhile.
    async Task<string> SendStrataControlAsync(Func<Task<string>> send, Action<bool> setBusy)
    {
        setBusy(true);
        ShowState(state);
        try
        {
            return await send();
        }
        finally
        {
            setBusy(false);
        }
    }

    // Returns the stop script's exit code, showing `failure` when it is non-zero.
    async Task<int> StopStrataAsync(string failure)
    {
        strataStartRequestedAt = null;
        strataStopping = true;
        UpdateMenu();
        int exitCode;
        try
        {
            exitCode = await strataProcess.StopAsync();
        }
        finally
        {
            strataStopping = false;
        }
        if (exitCode != 0) Notify(failure, ToolTipIcon.Error);
        strataState = StrataState.Stopped;
        ShowState(state);
        return exitCode;
    }

    // A click in the ninfer model menu: starts that profile when ninfer is stopped, replaces the one that runs
    // (stop, then start; the router stays down), or does nothing for the profile already running with these settings.
    async Task NinferSelectAsync(NinferModel model, Dictionary<string, object> settings)
    {
        if (ninferStopping || ninferLaunching) return;
        if (ninferState == NinferState.Stopped) await NinferStartAsync(model, settings);
        else if (ninferState == NinferState.Ready && (ninfer.Model != model.ModelId || !RunsWith("ninfer", model.Script, settings)))
            await ReplaceNinferAsync(model, settings);
    }

    // ninfer needs its GPUs to itself. The router is stopped, not just unloaded, because any client request would load a
    // two-GPU preset beside it; Strata is stopped because it reloads across both cards on its next request.
    async Task NinferStartAsync(NinferModel model, Dictionary<string, object> settings)
    {
        if (ninferState != NinferState.Stopped || ninferLaunching) return;
        ninferLaunching = true;
        UpdateMenu();
        try
        {
            await StopOthersAndLaunchNinferAsync(model, settings);
        }
        finally
        {
            ninferLaunching = false;
            ShowState(state);
        }
    }

    async Task StopOthersAndLaunchNinferAsync(NinferModel model, Dictionary<string, object> settings)
    {
        if (strataState != StrataState.Stopped && !strataStopping
            && await StopStrataAsync("Strata did not stop cleanly, so ninfer was not started. Check Task Manager.") != 0)
            return;
        if (state != RouterState.Stopped)
        {
            if (await StopRouterAsync() != 0)
            {
                Notify("The router did not stop cleanly, so ninfer was not started. Check Task Manager.", ToolTipIcon.Error);
                return;
            }
            routerYieldedToNinfer = true;
        }
        await LaunchNinferAsync(model, settings);
    }

    // Null settings: the saved ones.
    async Task LaunchNinferAsync(NinferModel model, Dictionary<string, object> settings)
    {
        string argument = await SettingsArgumentAsync("ninfer", model.Script, settings);
        LoadSettings.ForgetRunning(root, "ninfer");
        ExpectLoad();
        ninferProcess.Start("-Model " + model.Script + argument);
        ninferStartRequestedAt = DateTime.Now;
        ninferState = NinferState.Starting;
    }

    // Starts the router again when the tray stopped it for ninfer.
    async Task StopNinferAsync()
    {
        ninferStartRequestedAt = null;
        ninferStopping = true;
        UpdateMenu();
        int exitCode;
        try
        {
            exitCode = await ninferProcess.StopAsync();
        }
        finally
        {
            ninferStopping = false;
        }
        if (exitCode != 0) Notify("ninfer did not stop cleanly; it may still hold the GPUs. Check Task Manager.", ToolTipIcon.Error);
        ninferState = NinferState.Stopped;
        RestoreRouterAfterNinfer();
        ShowState(state);
    }

    // `reason` names what needs the GPUs, for the notification; null when the user asked from the menu.
    // Returns whether the model is unloaded now.
    async Task<bool> UnloadStrataAsync(string reason)
    {
        string error = await SendStrataControlAsync(strata.UnloadAsync, busy => strataUnloading = busy);
        if (error != null)
        {
            Notify("Could not unload Strata's model: " + error, ToolTipIcon.Error);
            return false;
        }
        strataState = StrataState.Unloaded;
        ShowState(state);
        if (reason != null) Notify("Unloaded Strata's model: " + reason + ".", ToolTipIcon.Info);
        return true;
    }

    // Off: measure the candidates, let the user pick, close the picks. On: reopen what was closed.
    Task ToggleMemorySaverAsync()
    {
        return MemorySaver.IsOn(root)
            ? SwitchMemorySaverAsync("Off", "Memory saver: reopening apps (Docker takes about a minute)...", null)
            : SwitchMemorySaverAsync("On", "Memory saver: closing apps...", PickAppsToCloseAsync);
    }

    // While on: the same checklist, showing what runs now, then close the ticked apps that run again.
    // Off still reopens everything closed by either pass, once.
    Task ReapplyMemorySaverAsync()
    {
        return SwitchMemorySaverAsync("Reapply", "Memory saver: closing apps...", PickAppsToCloseAsync);
    }

    // False when the user cancels the checklist.
    async Task<bool> PickAppsToCloseAsync()
    {
        ShowMemorySaverProgress("Memory saver: measuring apps...");
        List<SaverCandidate> candidates = await MemorySaver.ListAsync(root);
        using (var picker = new MemorySaverPicker(candidates))
        {
            if (picker.ShowDialog() != DialogResult.OK) return false;
            MemorySaver.SaveChoices(root, picker.ShownIds(), picker.CheckedIds());
            return true;
        }
    }

    // `confirm` runs first and can cancel; null goes straight to the script.
    async Task SwitchMemorySaverAsync(string mode, string progress, Func<Task<bool>> confirm)
    {
        memorySaverSwitching = true;
        try
        {
            if (confirm != null && !await confirm()) return;
            ShowMemorySaverProgress(progress);
            string summary = await MemorySaver.SwitchAsync(root, mode);
            if (summary != null) Notify(summary, ToolTipIcon.Info);
        }
        finally
        {
            memorySaverSwitching = false;
            UpdateMenu();
        }
    }

    void ShowMemorySaverProgress(string text)
    {
        memorySaverItem.Text = text;
        UpdateMenu();
    }

    void ToggleAutostart()
    {
        try
        {
            LogonTask.SetEnabled(!autostartItem.Checked);
        }
        catch (Exception ex)
        {
            Notify("Could not change the llama-router logon task: " + ex.Message, ToolTipIcon.Error);
        }
    }

    async void Quit()
    {
        pollTimer.Stop();
        quitting = true;
        StopSwitchboard();
        tray.Visible = false;
        try
        {
            await Task.WhenAll(routerProcess.StopAsync(), strataProcess.StopAsync(), ninferProcess.StopAsync());
        }
        catch (Exception) { }   // exiting either way; the stop scripts can finish the job
        tray.Dispose();
        ExitThread();
    }

    void AnnounceAlreadyRunning()
    {
        Notify("Already running in the system tray. " + StatusText() + ".", ToolTipIcon.Info);
    }

    void Notify(string text, ToolTipIcon icon)
    {
        if (tray != null && tray.Visible) tray.ShowBalloonTip(5000, AppName, text, icon);
    }

    static void OpenPath(string target)
    {
        try
        {
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show("Could not open " + target + ":\n" + ex.Message, AppName, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    // NotifyIcon.Text rejects more than 63 characters.
    static string TrimTooltip(string text)
    {
        return text.Length <= 63 ? text : text.Substring(0, 60) + "...";
    }
}

// A white llama head on a rounded tile whose color shows the router state.
static class TrayIcons
{
    // Llama head in profile, facing right, in a 100 x 100 box; the neck runs off the bottom edge.
    static readonly PointF[] LlamaOutline =
    {
        new PointF(28, 100), new PointF(28, 58), new PointF(27, 40), new PointF(26, 26),
        new PointF(24, 6), new PointF(28, 0), new PointF(33, 8), new PointF(35, 20),
        new PointF(40, 21), new PointF(42, 5), new PointF(46, 0), new PointF(49, 8),
        new PointF(48, 22), new PointF(56, 26), new PointF(72, 30), new PointF(80, 34),
        new PointF(82, 40), new PointF(79, 46), new PointF(66, 48), new PointF(55, 50),
        new PointF(50, 56), new PointF(50, 100),
    };

    static readonly int[] IcoSizes = { 16, 20, 24, 32, 40, 48, 64, 256 };

    [DllImport("user32.dll")]
    static extern bool DestroyIcon(IntPtr handle);

    public static Color ColorFor(RouterState state)
    {
        switch (state)
        {
            case RouterState.Stopped: return Color.FromArgb(0x6B, 0x72, 0x80);   // grey
            case RouterState.Idle: return Color.FromArgb(0x25, 0x63, 0xEB);      // blue
            case RouterState.Loaded: return Color.FromArgb(0x16, 0xA3, 0x4A);     // green
            default: return Color.FromArgb(0xD9, 0x77, 0x06);                     // amber: in transition
        }
    }

    // The state color beside an engine's menu row.
    public static Bitmap CreateDot(Color color)
    {
        var bitmap = new Bitmap(16, 16, PixelFormat.Format32bppArgb);
        using (Graphics g = Graphics.FromImage(bitmap))
        using (var brush = new SolidBrush(color))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.FillEllipse(brush, 3, 3, 10, 10);
        }
        return bitmap;
    }

    public static Bitmap Render(int size, Color tile)
    {
        var bitmap = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using (Graphics g = Graphics.FromImage(bitmap))
        using (GraphicsPath tilePath = RoundedSquare(size, size * 0.22f))
        using (var tileBrush = new SolidBrush(tile))
        using (var llama = new GraphicsPath())
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.FillPath(tileBrush, tilePath);

            // Head spans x 24..82; center it and leave a margin above the ears.
            float scale = size / 100f * 0.86f;
            float offsetX = size / 2f - 53 * scale;
            float offsetY = size * 0.1f;
            llama.AddPolygon(LlamaOutline.Select(p => new PointF(offsetX + p.X * scale, offsetY + p.Y * scale)).ToArray());
            g.SetClip(tilePath);
            g.FillPath(Brushes.White, llama);

            // An eye only reads from 32 px up; below that it is noise.
            if (size >= 32)
            {
                float eye = 6 * scale;
                g.FillEllipse(tileBrush, offsetX + 57 * scale - eye / 2, offsetY + 32 * scale - eye / 2, eye, eye);
            }
        }
        return bitmap;
    }

    public static Icon CreateIcon(int size, Color tile)
    {
        using (Bitmap bitmap = Render(size, tile))
        {
            IntPtr handle = bitmap.GetHicon();
            try
            {
                using (Icon borrowed = Icon.FromHandle(handle)) return (Icon)borrowed.Clone();
            }
            finally
            {
                DestroyIcon(handle);
            }
        }
    }

    // Writes a multi-size .ico of PNG frames (Vista+ format) in the idle color, for the exe and shortcut.
    public static void WriteIcoFile(string path)
    {
        var frames = new List<byte[]>();
        foreach (int size in IcoSizes)
        {
            using (Bitmap bitmap = Render(size, ColorFor(RouterState.Idle)))
            using (var png = new MemoryStream())
            {
                bitmap.Save(png, ImageFormat.Png);
                frames.Add(png.ToArray());
            }
        }

        using (var writer = new BinaryWriter(File.Create(path)))
        {
            writer.Write((short)0);               // reserved
            writer.Write((short)1);               // type: icon
            writer.Write((short)frames.Count);
            int offset = 6 + 16 * frames.Count;
            for (int i = 0; i < frames.Count; i++)
            {
                int size = IcoSizes[i];
                writer.Write((byte)(size >= 256 ? 0 : size));   // 0 means 256
                writer.Write((byte)(size >= 256 ? 0 : size));
                writer.Write((byte)0);            // palette size
                writer.Write((byte)0);            // reserved
                writer.Write((short)1);           // color planes
                writer.Write((short)32);          // bits per pixel
                writer.Write(frames[i].Length);
                writer.Write(offset);
                offset += frames[i].Length;
            }
            foreach (byte[] frame in frames) writer.Write(frame);
        }
    }

    static GraphicsPath RoundedSquare(int size, float radius)
    {
        float diameter = radius * 2;
        float far = size - diameter;
        var path = new GraphicsPath();
        path.AddArc(0, 0, diameter, diameter, 180, 90);
        path.AddArc(far, 0, diameter, diameter, 270, 90);
        path.AddArc(far, far, diameter, diameter, 0, 90);
        path.AddArc(0, far, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }
}
