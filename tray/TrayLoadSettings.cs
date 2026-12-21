// The tray's half of changed load settings (LoadSettings.cs) and of the check that a loaded model fits its card
// (GpuFit.cs): which set a load runs with, how it reaches a running router, and what happens when a model does not fit.
// Usage: README.md § Changing a model's settings.
using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

sealed partial class TrayApp
{
    static readonly TimeSpan ScriptTimeout = TimeSpan.FromSeconds(60);
    static readonly TimeSpan RouterPresetsRetry = TimeSpan.FromMinutes(1);
    static readonly TimeSpan FitInterval = TimeSpan.FromSeconds(10);
    static readonly TimeSpan UnfitUnloadWait = TimeSpan.FromSeconds(30);

    // ---- Which settings ----

    // The catalog's settings rows of one entry; null when the catalog cannot be built or has no such entry.
    async Task<object[]> SettingRowsAsync(string engine, string id)
    {
        string text = modelFinder == null ? null : await modelFinder.ReadCatalogAsync();
        if (text == null) return null;
        var root = (Dictionary<string, object>)new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.DeserializeObject(text);
        Dictionary<string, object> entry = ((object[])root["entries"]).Cast<Dictionary<string, object>>()
            .FirstOrDefault(e => (string)e["engine"] == engine && (string)e["id"] == id);
        return entry == null || !entry.ContainsKey("settings") ? null : entry["settings"] as object[];
    }

    // The catalog's saved values have passed the scripts' check, which drops one the launch file no longer takes.
    static Dictionary<string, object> SavedIn(object[] rows)
    {
        return rows.Cast<Dictionary<string, object>>().Where(row => row.ContainsKey("saved")).ToDictionary(row => (string)row["key"], row => row["saved"]);
    }

    async Task<Dictionary<string, object>> SavedSettingsAsync(string engine, string id)
    {
        object[] rows = await SettingRowsAsync(engine, id);
        return rows == null ? LoadSettings.Saved(root, engine, id) : SavedIn(rows);
    }

    Task<SettingsCheck> ISwitchHost.CheckSettingsAsync(SwitchTarget target, Dictionary<string, object> given)
    {
        return OnUi(async () =>
        {
            if (given == null) return SettingsCheck.Of(await SavedSettingsAsync(target.Engine, target.EntryId));
            object[] rows = await SettingRowsAsync(target.Engine, target.EntryId);
            return rows == null ? SettingsCheck.Refused("The model list could not be read, so no setting can be changed now.") : LoadSettings.Check(rows, given);
        });
    }

    bool RunsWith(string engine, string id, Dictionary<string, object> settings)
    {
        return LoadSettings.Same(settings, LoadSettings.Running(root, engine, id));
    }

    Task<bool> ISwitchHost.IsLoadedWithAsync(SwitchTarget target, Dictionary<string, object> settings)
    {
        return OnUi(() => Task.FromResult(IsTargetReady(target) && FitVerdict(target.Engine) == "" && RunsWith(target.Engine, target.EntryId, settings)));
    }

    // The start script's argument for a set; nothing when it is the saved one (or null), which the scripts read themselves.
    // Compared as the scripts read the saved set, without values that equal the built-in ones.
    async Task<string> SettingsArgumentAsync(string engine, string id, Dictionary<string, object> settings)
    {
        if (settings == null || LoadSettings.Same(settings, await SavedSettingsAsync(engine, id))) return "";
        return " -Settings \"" + LoadSettings.WriteOnce(root, engine, id, settings) + "\"";
    }

    Task<Dictionary<string, object>> ISwitchHost.SaveSettingsAsync(SwitchTarget target, Dictionary<string, object> settings)
    {
        return OnUi(async () =>
        {
            string note = await SaveSettingsAsync(target.Engine, target.EntryId, settings);
            return new Dictionary<string, object> { { "saved", settings }, { "note", note } };
        });
    }

    // Saves the set as the model's defaults (an empty one restores the built-in values) and tells the clients that keep
    // their own copy of a context. Returns what the user should know.
    async Task<string> SaveSettingsAsync(string engine, string id, Dictionary<string, object> settings)
    {
        LoadSettings.Save(root, engine, id, settings);
        string note = (settings.Count == 0 ? "Restored the built-in settings of " : "Saved the settings of ") + id + "."
            + (HoldsModel(engine, id) && !RunsWith(engine, id, settings) ? " They apply the next time it loads." : "");
        string error = await Task.Run(() => HiddenScript.Run(root, "sync-clients.ps1", "-Engine " + engine + " -Id " + id, ScriptTimeout));
        if (error != null) note += " The clients' copies of its context were not updated: " + error;
        return note;
    }

    // ---- The dialog and the menu's marks ----

    bool settingsDialogOpen;

    void ToggleChooseSettings()
    {
        chooseSettingsItem.Checked = !chooseSettingsItem.Checked;
        TraySettings.SetFlag(root, TraySettings.ChooseLoadSettingsKey, chooseSettingsItem.Checked);
    }

    async Task ChooseSettingsAsync(string engine, string id)
    {
        if (settingsDialogOpen) return;
        settingsDialogOpen = true;
        try
        {
            object[] rows = await SettingRowsAsync(engine, id);
            if (rows == null)
            {
                Notify("The settings of " + id + " could not be read, so it was not loaded. Untick \"Choose settings before loading\" to load it as it is.", ToolTipIcon.Error);
                return;
            }
            Dictionary<string, object> saved = SavedIn(rows);
            bool once = HoldsModel(engine, id) && LoadSettings.RunningOnce(root, engine) == id;
            using (var dialog = new LoadSettingsDialog(id, rows, once ? LoadSettings.Running(root, engine, id) : saved, saved.Count > 0))
            {
                dialog.ShowDialog();
                if (dialog.Chosen == LoadSettingsDialog.Choice.LoadOnce) await LoadWithAsync(engine, id, dialog.Settings);
                else if (dialog.Chosen != LoadSettingsDialog.Choice.Cancel) Notify(await SaveSettingsAsync(engine, id, dialog.Settings), ToolTipIcon.Info);
            }
        }
        finally { settingsDialogOpen = false; }
    }

    // A model that is up counts by what it runs with, any other by what is saved for it.
    HashSet<string> ReadCustomSettings()
    {
        var custom = new HashSet<string>();
        foreach (string engine in new[] { "router", "strata", "ninfer" })
            foreach (string id in LoadSettings.Customized(root, engine).Where(id => !HoldsModel(engine, id) || LoadSettings.Running(root, engine, id).Count > 0))
                custom.Add(engine + "/" + id);
        return custom;
    }

    string CustomMark(string engine, string id) { return customSettings.Contains(engine + "/" + id) ? " (custom settings)" : ""; }

    // Whether the engine has this model up, loaded or not.
    bool HoldsModel(string engine, string id)
    {
        switch (engine)
        {
            case "router": return models.Any(m => m.Id == id && m.Status != "unloaded");
            case "strata": return strataState != StrataState.Stopped && RunningStrataSize() != null && RunningStrataSize().Script == id;
            default: return ninferState != NinferState.Stopped && RunningNinferModel() != null && RunningNinferModel().Script == id;
        }
    }

    // The settings the engine's current model runs with, for the page and the menu.
    void AddSettings(Dictionary<string, object> status, string engine, string id)
    {
        status["settings"] = id == null ? null : LoadSettings.Running(root, engine, id);
        status["once"] = id != null && LoadSettings.RunningOnce(root, engine) == id;
    }

    // ---- The router's preset file ----

    readonly SemaphoreSlim routerSettingsGate = new SemaphoreSlim(1);   // one change of the file at a time: a load's, or the poll putting it back
    DateTime routerSavedApplied;           // the saved file's time when the router last read the presets
    DateTime routerPresetsApplied;         // presets.ini's, the same
    DateTime routerPresetsRetryAt;

    DateTime PresetsWritten() { return File.GetLastWriteTimeUtc(Path.Combine(root, "presets.ini")); }

    // Rewrites logs\presets.run.ini and has the router read it, which unloads a loaded model whose preset changed.
    async Task<string> ReloadRouterPresetsAsync(string argument)
    {
        DateTime saved = File.GetLastWriteTimeUtc(LoadSettings.SavedPath(root)), presets = PresetsWritten();
        string error = await Task.Run(() => HiddenScript.Run(root, "write-router-presets.ps1", argument, ScriptTimeout));
        if (error != null) return error;
        List<ModelInfo> latest = await client.ReloadPresetsAsync();
        routerChanges++;
        if (latest == null) return "The router did not read its changed presets.";
        routerSavedApplied = saved;
        routerPresetsApplied = presets;
        Apply(latest);
        return null;
    }

    // Gets `id` its settings before a load. A router that was not started on the generated file (by hand, or before
    // this feature) restarts on it.
    async Task<string> ApplyRouterSettingsAsync(string id, Dictionary<string, object> settings)
    {
        if (RunsWith("router", id, settings) && LoadSettings.Outdated(root, "router").Count == 0 && PresetsWritten() == routerPresetsApplied) return null;
        if (!ServerProcesses.RouterOnGeneratedPresets())
        {
            if (await StopRouterAsync() != 0) return "The router did not stop cleanly. Check Task Manager.";
            StartRouter();
            string up = await WaitForRouterAsync();
            if (up != null) return up;
        }
        return await ReloadRouterPresetsAsync((await SettingsArgumentAsync("router", id, settings)).Trim());
    }

    // Called by every poll. A one-load change leaves the file once its model is unloaded, so a client's next request
    // gets the saved settings, and a new save or an edit of presets.ini reaches the router. Never while an affected model
    // is up (after an edit, any model): the reload would unload it.
    void KeepRouterPresetsCurrent()
    {
        if (routerSettingsGate.CurrentCount == 0 || requestedModel != null || !IsAnswering(state) || DateTime.Now < routerPresetsRetryAt) return;
        DateTime saved = File.GetLastWriteTimeUtc(LoadSettings.SavedPath(root));
        if (routerPresetsApplied == default(DateTime)) routerPresetsApplied = PresetsWritten();   // the router was up before the tray
        bool edited = PresetsWritten() != routerPresetsApplied;
        if (!edited && LoadSettings.RunningOnce(root, "router") == null && saved == routerSavedApplied) return;
        List<string> outdated = LoadSettings.Outdated(root, "router");
        if (!edited && outdated.Count == 0)
        {
            if (LoadSettings.RunningOnce(root, "router") == null) routerSavedApplied = saved;
            return;
        }
        if (edited ? activeModel != null : outdated.Any(id => HoldsModel("router", id))) return;
        if (!ServerProcesses.RouterOnGeneratedPresets())   // it reads nothing the tray writes; the next load from the tray restarts it
        {
            routerPresetsRetryAt = DateTime.Now + RouterPresetsRetry;
            return;
        }
        RunAction(async () =>
        {
            await routerSettingsGate.WaitAsync();   // free, checked above on this thread
            try
            {
                string error = await ReloadRouterPresetsAsync("");
                if (error == null) return;
                routerPresetsRetryAt = DateTime.Now + RouterPresetsRetry;
                Notify("The router's settings could not be put back: " + error, ToolTipIcon.Warning);
            }
            finally { routerSettingsGate.Release(); }
        });
    }

    // ---- Does the loaded model fit ----

    string fitKey;             // the loaded model being watched; null while none is loaded
    bool fitPassed;            // it was on the card when it finished loading
    bool fitWarned;            // the user knows it was pushed off since
    bool fitReading;
    bool fitStarted;           // a model already loaded when the tray starts is only watched, never unloaded
    DateTime fitReadAt;
    string fitFailedEngine, fitFailure;   // the last load that did not fit
    string fitFailedKey;                  // its model: not checked again while the engine still lists it

    // Forgets the last verdict: a load is about to start.
    void ExpectLoad()
    {
        fitKey = null;
        fitPassed = false;
        ForgetFitFailure();
    }

    void ForgetFitFailure() { fitFailedEngine = fitFailure = fitFailedKey = null; }

    string LoadedKey()
    {
        if (activeModel != null && activeModel.Status == "loaded") return "router:" + activeModel.Id;
        if (strataState == StrataState.Loaded) return "strata:" + strata.Model;
        return ninferState == NinferState.Ready ? "ninfer:" + ninfer.Model : null;
    }

    // For a load that has finished on `engine`: "" when it fits, why not when it does not, null until it was checked
    // and, when it does not fit, unloaded.
    string FitVerdict(string engine)
    {
        if (fitFailedEngine == engine) return fitReading ? null : fitFailure;
        return fitKey != null && fitKey.StartsWith(engine + ":") && fitPassed ? "" : null;
    }

    // Called by every poll, so it covers loads a client asked an engine for as well.
    void WatchFit()
    {
        string key = LoadedKey();
        if (key != fitKey)
        {
            fitKey = key;
            fitFailedKey = null;
            fitPassed = !fitStarted;
            fitWarned = false;
            fitReadAt = DateTime.MinValue;
        }
        fitStarted = true;
        if (key == null || key == fitFailedKey || fitReading || (fitPassed && DateTime.Now - fitReadAt < FitInterval)) return;
        fitReading = true;
        RunAction(async () =>
        {
            try { await CheckFitAsync(key); }
            finally { fitReading = false; }
        });
    }

    async Task CheckFitAsync(string key)
    {
        string engine = key.Substring(0, key.IndexOf(':'));
        Func<Task<int?>> read = () => Task.Run(() => GpuFit.DisplacedMiB(ServerProcesses.EngineProcessIds(engine)));
        int? displaced = await read();
        if (!GpuFit.Fits(displaced))
        {
            await Task.Delay(1500);   // Windows can be shuffling memory in the moment a load ends
            displaced = await read();
        }
        if (key != fitKey) return;   // unloaded or replaced meanwhile
        fitReadAt = DateTime.Now;
        string model = key.Substring(engine.Length + 1);
        if (GpuFit.Fits(displaced))
        {
            fitPassed = true;
            fitWarned = false;
            ForgetFitFailure();
        }
        else if (!fitPassed)
        {
            fitFailedEngine = engine;
            fitFailedKey = key;
            fitFailure = GpuFit.Message(model, displaced.Value) + " It was unloaded. Close what else uses the card, or load it with a smaller context.";
            WriteSwitchLog(fitFailure);
            Notify(fitFailure, ToolTipIcon.Error);
            await UnloadUnfitAsync(engine);
        }
        else if (!fitWarned)
        {
            fitWarned = true;
            Notify(GpuFit.Message(model, displaced.Value) + " Another program took the card since it loaded.", ToolTipIcon.Warning);
        }
    }

    async Task UnloadUnfitAsync(string engine)
    {
        if (engine == "router")
        {
            requestedModel = null;   // its toast has been shown
            string id = activeModel == null ? null : activeModel.Id;
            await UnloadAsync();
            // The router answers before the model's process has exited.
            await WaitForAsync(() => HoldsModel("router", id) ? null : "", UnfitUnloadWait, "");
        }
        else if (engine == "ninfer") await StopNinferAsync();
        else if (!await UnloadStrataAsync(null)) await StopStrataAsync(StrataStopFailure);   // it refuses while a reply runs
    }
}
