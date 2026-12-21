// The switchboard: one OpenAI-compatible port that starts whatever engine serves the model a request names,
// waits until it answers, and proxies the request. Compiled into the tray by install-tray.ps1
// (C# 5: no string interpolation, no ?. operator). Design and rules: dev-notes/archive/switchboard.md.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

// One model the front door serves, and the engine that answers it.
sealed class SwitchTarget
{
    public readonly string Engine;    // "router", "strata" or "ninfer"
    public readonly string ModelId;
    public readonly string BaseUrl;   // where the engine listens, e.g. http://127.0.0.1:8411
    public readonly string UpstreamId;   // the id the engine knows it by; differs from ModelId when two engines share a name
    public readonly string EntryId;      // the model finder catalog's id: a preset id, or the -Model script of a Strata size or ninfer profile

    public SwitchTarget(string engine, string modelId, string baseUrl, string upstreamId = null, string entryId = null)
    {
        Engine = engine;
        ModelId = modelId;
        BaseUrl = baseUrl;
        UpstreamId = upstreamId ?? modelId;
        EntryId = entryId ?? modelId;
    }

    // Requests with the same key share the engine; a different key waits for them to end. Every router preset
    // is its own key, because the router unloads the running preset to load another.
    // Keyed by entry, so the bare id and the strata/<size> name of one Strata size share its slot.
    public string Key { get { return Engine + ":" + EntryId; } }

    // Two engines can report the same id (README § Using the front door, "Equal ids"). The later one is listed as
    // "<engine>/<id>"; the switchboard rewrites the request's model back to the engine's own id. entryId is the model
    // finder catalog's id for the entry, which the Load button sends. Entries of one engine that share an id (as Qwen4's
    // Strata sizes do) are listed as "<engine>/<entryId>" each, which always means that entry; the first also keeps
    // the name it got alone, which follows whichever runs (ISwitchHost.PreferAsync).
    public static void Add(List<SwitchTarget> targets, string engine, string id, string baseUrl, string entryId)
    {
        List<string> sharing = targets.Where(t => t.Engine == engine && t.UpstreamId == id).Select(t => t.EntryId).Distinct().ToList();
        if (sharing.Count == 0)
        {
            string frontDoorId = targets.Any(t => t.ModelId == id) ? engine + "/" + id : id;
            targets.Add(new SwitchTarget(engine, frontDoorId, baseUrl, id, entryId));
            return;
        }
        foreach (string entry in sharing.Concat(new[] { entryId }))
        {
            string exact = engine + "/" + entry;
            if (!targets.Any(t => t.ModelId == exact)) targets.Add(new SwitchTarget(engine, exact, baseUrl, id, entry));
        }
    }
}

// What the switchboard needs from the tray: the engine state and the start/stop logic.
interface ISwitchHost
{
    IList<SwitchTarget> Targets { get; }
    // Null once the target answers with these load settings; otherwise why not. Null settings: whatever it runs with, and
    // its saved ones when it has to start.
    Task<string> EnsureAsync(SwitchTarget target, Dictionary<string, object> settings);
    // The set a load runs with: `given` checked and reduced to what differs from the built-in values, or for null the saved one.
    Task<SettingsCheck> CheckSettingsAsync(SwitchTarget target, Dictionary<string, object> given);
    Task<bool> IsLoadedWithAsync(SwitchTarget target, Dictionary<string, object> settings);
    // Keeps a checked set as the entry's defaults (an empty one restores the built-in values). The answer is for the page.
    Task<Dictionary<string, object>> SaveSettingsAsync(SwitchTarget target, Dictionary<string, object> settings);
    Task<SwitchTarget> CurrentAsync();               // the engine that is up now, or null
    Task<SwitchTarget> PreferAsync(SwitchTarget named);   // where a request naming this target goes: two Strata sizes can share an id
    Task<string> FreeAsync();                        // null once the GPUs are free; otherwise why not
    Task<Dictionary<string, object>> StatusAsync();
    // Deletes a catalog entry (remove-model.ps1), or with dryRun only plans it. Refuses 409 while it is in use.
    Task<RemoveResult> RemoveAsync(string engine, string id, bool dryRun);
    // Deletes a path the catalog lists as unused (kind "unused") or clears a ninfer context cache (kind "cache"),
    // or with dryRun only plans it.
    Task<RemoveResult> DeletePathAsync(string kind, string path, bool dryRun);
}

// A removal's answer: the HTTP status and the JSON object to send.
sealed class RemoveResult
{
    public readonly int Status;
    public readonly object Body;

    public RemoveResult(int status, object body)
    {
        Status = status;
        Body = body;
    }
}

static class RemovalGuard
{
    // Whether a running Strata or ninfer may be serving an entry, so removing it must wait. An entry the tray has no
    // row for (a size setup made later) counts as served, and so does every entry until the running model id is known.
    public static bool MayServe(bool engineRunning, bool entryKnown, string runningModelId, string entryModelId)
    {
        return engineRunning && (!entryKnown || runningModelId == null || runningModelId == entryModelId);
    }
}

// logs\switchboard-usage.jsonl: one JSON object per line, the file before it kept as .1.jsonl.
static class UsageFile
{
    static readonly object gate = new object();

    public static void Append(string path, Dictionary<string, object> record, long limitBytes)
    {
        string line = new JavaScriptSerializer().Serialize(record) + "\r\n";
        lock (gate)
        {
            var file = new FileInfo(path);
            if (file.Exists && file.Length > limitBytes)
            {
                string older = Path.ChangeExtension(path, ".1.jsonl");
                // A program reading either file blocks the roll: keep the record, and roll on a later write.
                try
                {
                    File.Delete(older);
                    File.Move(path, older);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            File.AppendAllText(path, line);
        }
    }
}

// What one reply leaves for the usage file. It holds no part of the request body or the reply text.
sealed class UsageEntry
{
    // The end of a reply, where engines put "usage" and "timings".
    const int TailBytes = 64 * 1024;

    // Matched by field name, not by the "usage" object: engines nest further objects inside it.
    // /v1/messages and /v1/responses call the two input_tokens and output_tokens.
    static readonly Regex PromptTokens = new Regex("\"(?:prompt|input)_tokens\"\\s*:\\s*([0-9]+)", RegexOptions.RightToLeft);
    static readonly Regex CompletionTokens = new Regex("\"(?:completion|output)_tokens\"\\s*:\\s*([0-9]+)", RegexOptions.RightToLeft);
    static readonly Regex DecodeSpeed = new Regex("\"predicted_per_second\"\\s*:\\s*([0-9]+(?:\\.[0-9]+)?)", RegexOptions.RightToLeft);

    public readonly DateTime Started = DateTime.UtcNow;
    public readonly Stopwatch Clock = Stopwatch.StartNew();
    public string NamedModel;      // the front-door id the request named, or null
    public string Client;
    public string Agent;
    public object Status;          // the HTTP status, "switch_failed" or "client_left"
    public double? WaitSeconds;    // until the engine answered; null if the client left first

    byte[] tail;
    long copied;

    // Keeps the last TailBytes of what has been added.
    public void Keep(byte[] buffer, int count)
    {
        if (tail == null) tail = new byte[TailBytes];
        int skip = Math.Max(0, count - TailBytes);
        int at = (int)((copied + skip) % TailBytes);
        int first = Math.Min(count - skip, TailBytes - at);
        Buffer.BlockCopy(buffer, skip, tail, at, first);
        Buffer.BlockCopy(buffer, skip + first, tail, 0, count - skip - first);
        copied += count;
    }

    string Tail()
    {
        if (tail == null) return "";
        if (copied <= TailBytes) return Encoding.UTF8.GetString(tail, 0, (int)copied);
        int start = (int)(copied % TailBytes);
        var ordered = new byte[TailBytes];
        Buffer.BlockCopy(tail, start, ordered, 0, TailBytes - start);
        Buffer.BlockCopy(tail, 0, ordered, TailBytes - start, start);
        return Encoding.UTF8.GetString(ordered);
    }

    static object Last(Regex pattern, string text)
    {
        Match match = pattern.Match(text);   // RightToLeft: the first match is the last in the text
        if (!match.Success) return null;
        double value = double.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
        return pattern == DecodeSpeed ? (object)value : (int)value;
    }

    public Dictionary<string, object> Record(SwitchTarget target, bool stream)
    {
        string text = Tail();
        return new Dictionary<string, object>
        {
            { "time", Started.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture) },
            { "client", Client },
            { "agent", Agent != null && Agent.Length > 80 ? Agent.Substring(0, 80) : Agent },
            { "model", NamedModel },
            { "engine", target.Engine },
            { "entry", target.EntryId },
            { "stream", stream },
            { "status", Status },
            { "wait_s", WaitSeconds },
            { "total_s", Math.Round(Clock.Elapsed.TotalSeconds, 1) },
            { "prompt_tokens", Last(PromptTokens, text) },
            { "completion_tokens", Last(CompletionTokens, text) },
            { "decode_tps", Last(DecodeSpeed, text) },
        };
    }
}

sealed class Switchboard
{
    public const int Port = 8409;
    const int MaxBodyBytes = 256 * 1024 * 1024;   // a request with base64 images can be large

    public TimeSpan KeepAliveInterval = TimeSpan.FromSeconds(10);
    public TimeSpan BusyWait = TimeSpan.FromMinutes(15);
    // A streaming request whose switch or wait is still going after this long is answered with headers and keepalives.
    public TimeSpan StreamHeadersAfter = TimeSpan.FromSeconds(2);

    // Whether a request is running or queued, or a load is still being followed. The tray moves the listener only
    // while this is false.
    public bool Busy
    {
        get
        {
            lock (gate) return activeCount > 0 || waiting.Values.Any(count => count > 0) || loads.Values.Any(load => load.State == "loading");
        }
    }

    readonly ISwitchHost host;
    readonly string token;
    readonly Action<string> log;
    readonly Action<Dictionary<string, object>> usage;
    readonly HttpClient upstream;
    readonly SemaphoreSlim switchLock = new SemaphoreSlim(1, 1);
    readonly object gate = new object();
    readonly Dictionary<string, int> waiting = new Dictionary<string, int>();
    readonly Dictionary<string, LoadRecord> loads = new Dictionary<string, LoadRecord>();   // by "<engine>/<entry id>"; under gate
    string activeKey;
    int activeCount;
    readonly RequestLoop loop;

    public Switchboard(ISwitchHost host, string token, Action<string> log, Action<Dictionary<string, object>> usage)
    {
        this.host = host;
        this.token = token;
        this.log = log;
        this.usage = usage;
        loop = new RequestLoop(HandleSafelyAsync);
        // .NET Framework allows 2 connections per host unless raised; two streams to one engine would serialize.
        ServicePointManager.DefaultConnectionLimit = Math.Max(ServicePointManager.DefaultConnectionLimit, 64);
        upstream = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false })
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };
    }

    public static string[] Prefixes(bool shared)
    {
        return RequestLoop.Prefixes(Port, shared);
    }

    // Throws HttpListenerException when a prefix cannot be bound (access denied without the URL reservation).
    public void Start(IEnumerable<string> prefixes) { loop.Start(prefixes); }

    public void Stop() { loop.Stop(); }

    public bool Running { get { return loop.Running; } }

    async Task HandleSafelyAsync(HttpListenerContext context)
    {
        Exception failure = null;
        try { await HandleAsync(context); }
        catch (Exception ex) { failure = ex; }   // C# 5 cannot await inside a catch

        try
        {
            if (failure != null)
            {
                log(context.Request.HttpMethod + " " + context.Request.RawUrl + " failed: " + failure.Message);
                await WriteErrorAsync(context.Response, 500, "server_error", failure.Message);
            }
        }
        catch (Exception) { }   // the client is gone, or the headers were already sent
        finally
        {
            try { context.Response.Close(); }
            catch (Exception) { }
        }
    }

    // ---- Auth ----

    internal static bool TokenMatches(string expected, string authorization, string apiKey)
    {
        if (string.IsNullOrEmpty(expected)) return false;
        string supplied = null;
        if (authorization != null && authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            supplied = authorization.Substring(7).Trim();
        else if (apiKey != null)
            supplied = apiKey.Trim();
        if (supplied == null) return false;
        return FixedTimeEquals(Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(supplied));
    }

    static bool FixedTimeEquals(byte[] a, byte[] b)
    {
        int difference = a.Length ^ b.Length;
        for (int i = 0; i < Math.Min(a.Length, b.Length); i++) difference |= a[i] ^ b[i];
        return difference == 0;
    }

    // ---- Requests ----

    // The model finder page (ModelFinder.Port on the host the request names) calls this port from the browser, so it
    // alone gets CORS headers. The token still decides who may do anything.
    static bool IsFinderOrigin(string origin, string host)
    {
        Uri uri;
        return Uri.TryCreate(origin, UriKind.Absolute, out uri) && uri.Scheme == Uri.UriSchemeHttp
            && uri.Port == ModelFinder.Port && string.Equals(uri.Host, host, StringComparison.OrdinalIgnoreCase);
    }

    async Task HandleAsync(HttpListenerContext context)
    {
        HttpListenerRequest request = context.Request;
        HttpListenerResponse response = context.Response;
        string origin = request.Headers["Origin"];
        if (origin != null && IsFinderOrigin(origin, request.Url.Host))
        {
            response.Headers["Access-Control-Allow-Origin"] = origin;
            response.Headers["Vary"] = "Origin";
            if (request.HttpMethod == "OPTIONS")   // a preflight carries no token
            {
                response.Headers["Access-Control-Allow-Headers"] = "Authorization, Content-Type";
                response.Headers["Access-Control-Allow-Methods"] = "GET, POST, OPTIONS";
                response.Headers["Access-Control-Max-Age"] = "600";
                response.StatusCode = 204;
                return;
            }
        }
        if (!TokenMatches(token, request.Headers["Authorization"], request.Headers["x-api-key"]))
        {
            await WriteErrorAsync(response, 401, "authentication_error",
                "Missing or wrong token. Send the contents of logs\\switchboard-token as a Bearer token.");
            return;
        }

        string path = request.Url.AbsolutePath;
        bool isGet = request.HttpMethod == "GET";
        if (isGet && path == "/v1/models")
        {
            await WriteJsonAsync(response, 200, ModelList());
            return;
        }
        if (isGet && path == "/switchboard/status")
        {
            Dictionary<string, object> status = await host.StatusAsync();
            lock (gate)
            {
                status["in_flight"] = activeCount;
                status["in_flight_model"] = activeKey;
                status["loads"] = loads.ToDictionary(load => load.Key, load => (object)new Dictionary<string, object>
                    { { "state", load.Value.State }, { "error", load.Value.Error } });
            }
            await WriteJsonAsync(response, 200, status);
            return;
        }
        if (request.HttpMethod == "POST" && path == "/switchboard/load")
        {
            await LoadAsync(request, response);
            return;
        }
        if (request.HttpMethod == "POST" && path == "/switchboard/settings")
        {
            await SaveSettingsAsync(request, response);
            return;
        }
        if (request.HttpMethod == "POST" && path == "/switchboard/free")
        {
            await FreeAsync(response);
            return;
        }
        if (request.HttpMethod == "POST" && path == "/switchboard/remove")
        {
            await RemoveAsync(request, response);
            return;
        }
        if (request.HttpMethod == "POST" && (path == "/switchboard/delete-unused" || path == "/switchboard/clear-cache"))
        {
            await DeletePathAsync(request, response, path == "/switchboard/clear-cache" ? "cache" : "unused");
            return;
        }

        var entry = new UsageEntry();
        byte[] body = await ReadBodyAsync(request, response);
        if (body == null) return;
        RequestInfo info = ReadRequest(body);
        SwitchTarget target;
        if (info.Model != null)
        {
            target = host.Targets.FirstOrDefault(t => t.ModelId == info.Model)
                ?? host.Targets.FirstOrDefault(t => string.Equals(t.ModelId, info.Model, StringComparison.OrdinalIgnoreCase));
            if (target == null)
            {
                await WriteErrorAsync(response, 404, "model_not_found",
                    "No model named '" + info.Model + "'. Known: " + string.Join(", ", host.Targets.Select(t => t.ModelId)) + ".");
                return;
            }
            entry.NamedModel = target.ModelId;
            target = await host.PreferAsync(target);
        }
        else
        {
            target = await host.CurrentAsync();
            if (target == null)
            {
                await WriteErrorAsync(response, 400, "invalid_request_error",
                    "Name a model in the request body. No engine is running to default to.");
                return;
            }
        }
        await ServeAsync(context, target, body, info, entry);
    }

    async Task FreeAsync(HttpListenerResponse response)
    {
        lock (gate)
        {
            if (activeCount > 0)
            {
                // A reply is running; freeing the GPUs would kill it.
                var busy = new Dictionary<string, object> { { "error", Error("busy", "A reply is still running on " + activeKey + ".") } };
                response.Headers["Retry-After"] = "30";
                WriteJsonNow(response, 409, busy);
                return;
            }
        }
        await switchLock.WaitAsync();
        try
        {
            string error = await host.FreeAsync();
            if (error != null) await WriteErrorAsync(response, 503, "switch_failed", error);
            else await WriteJsonAsync(response, 200, new Dictionary<string, object> { { "freed", true } });
        }
        finally { switchLock.Release(); }
    }

    static string StringField(Dictionary<string, object> root, string key)
    {
        return root != null && root.ContainsKey(key) ? root[key] as string : null;
    }

    static readonly System.Text.RegularExpressions.Regex EntryIdPattern =
        new System.Text.RegularExpressions.Regex(@"^[A-Za-z0-9][A-Za-z0-9._-]*$");

    // The model finder's Delete button. The engine and id reach a script's command line, so only plain ids pass.
    async Task RemoveAsync(HttpListenerRequest request, HttpListenerResponse response)
    {
        byte[] body = await ReadBodyAsync(request, response);
        if (body == null) return;
        Dictionary<string, object> root = ReadRequest(body).Root;
        string engine = StringField(root, "engine");
        string id = StringField(root, "id");
        if (!new[] { "router", "strata", "ninfer" }.Contains(engine) || id == null || !EntryIdPattern.IsMatch(id))
        {
            await WriteErrorAsync(response, 400, "invalid_request_error",
                "Send {\"engine\": \"router\" | \"strata\" | \"ninfer\", \"id\": <catalog id>, \"dryRun\": true | false}.");
            return;
        }
        await RunDeletionAsync(response, DryRun(root), dry => host.RemoveAsync(engine, id, dry));
    }

    // A full local path that is safe inside double quotes on a command line: a drive letter, no quote, no control
    // character and no trailing backslash (which would escape the closing quote). The script checks the rest.
    static readonly System.Text.RegularExpressions.Regex LocalPathPattern =
        new System.Text.RegularExpressions.Regex(@"^[A-Za-z]:\\[^""\x00-\x1f]*[^""\\\x00-\x1f]$");

    // The model finder's Delete on an unused file and Clear on a context cache: same rules as RemoveAsync.
    async Task DeletePathAsync(HttpListenerRequest request, HttpListenerResponse response, string kind)
    {
        byte[] body = await ReadBodyAsync(request, response);
        if (body == null) return;
        Dictionary<string, object> root = ReadRequest(body).Root;
        string target = StringField(root, "path");
        if (target == null || !LocalPathPattern.IsMatch(target))
        {
            await WriteErrorAsync(response, 400, "invalid_request_error",
                "Send {\"path\": <a full local path from the catalog>, \"dryRun\": true | false}.");
            return;
        }
        await RunDeletionAsync(response, DryRun(root), dry => host.DeletePathAsync(kind, target, dry));
    }

    static bool DryRun(Dictionary<string, object> root)
    {
        return root != null && root.ContainsKey("dryRun") && root["dryRun"] is bool && (bool)root["dryRun"];
    }

    // A preview (dryRun) changes nothing and is always answered; a deletion waits for no reply and refuses while a
    // reply or a switch runs.
    async Task RunDeletionAsync(HttpListenerResponse response, bool dryRun, Func<bool, Task<RemoveResult>> call)
    {
        if (dryRun)
        {
            RemoveResult plan = await call(true);
            await WriteJsonAsync(response, plan.Status, plan.Body);
            return;
        }
        lock (gate)
        {
            if (activeCount > 0 || !switchLock.Wait(0))
            {
                var busy = new Dictionary<string, object> { { "error", Error("busy",
                    "A reply or an engine switch is running" + (activeKey == null ? "" : " on " + activeKey) + ". Try again when it ends.") } };
                WriteJsonNow(response, 409, busy);
                return;
            }
        }
        try
        {
            RemoveResult result = await call(false);
            await WriteJsonAsync(response, result.Status, result.Body);
        }
        finally { switchLock.Release(); }
    }

    // Keeps the load outcomes the page may still be following when the tray replaces this Switchboard.
    public void CopyLoadsFrom(Switchboard other)
    {
        Dictionary<string, LoadRecord> copy;
        lock (other.gate) { copy = new Dictionary<string, LoadRecord>(other.loads); }
        lock (gate)
        {
            foreach (KeyValuePair<string, LoadRecord> load in copy) loads[load.Key] = load.Value;
        }
    }

    sealed class LoadRecord
    {
        public string State;   // "loading", "ready" or "failed"
        public string Error;
        public Dictionary<string, object> Settings;
    }

    // What a load or a save names: a catalog entry and, checked, the settings for it.
    sealed class SettingsRequest
    {
        public SwitchTarget Target;
        public string Key;   // "<engine>/<entry id>"
        public Dictionary<string, object> Settings;
    }

    // Null once it has answered with what is wrong. A body without "settings" stands for the saved ones, unless
    // `required`: a save that forgot them must not restore the defaults.
    async Task<SettingsRequest> ReadSettingsRequestAsync(HttpListenerRequest request, HttpListenerResponse response, bool required)
    {
        byte[] body = await ReadBodyAsync(request, response);
        if (body == null) return null;
        Dictionary<string, object> root = ReadRequest(body).Root;
        string engine = StringField(root, "engine");
        string id = StringField(root, "id");
        bool named = root != null && root.ContainsKey("settings");
        var given = named ? root["settings"] as Dictionary<string, object> : null;
        if (engine == null || id == null || (named ? given == null : required))
        {
            await WriteErrorAsync(response, 400, "invalid_request_error",
                "Send {\"engine\": ..., \"id\": ..., \"settings\": {<key>: <value>, ...}}" + (required ? "." : "; settings are optional."));
            return null;
        }
        string key = engine + "/" + id;
        SwitchTarget target = host.Targets.FirstOrDefault(t => t.Engine == engine && t.EntryId == id);
        if (target == null)
        {
            await WriteErrorAsync(response, 404, "model_not_found", "The tray cannot load '" + key + "'.");
            return null;
        }
        SettingsCheck check = await host.CheckSettingsAsync(target, given);
        if (check.Error != null)
        {
            await WriteErrorAsync(response, 400, "invalid_request_error", check.Error);
            return null;
        }
        return new SettingsRequest { Target = target, Key = key, Settings = check.Settings };
    }

    async Task SaveSettingsAsync(HttpListenerRequest request, HttpListenerResponse response)
    {
        SettingsRequest save = await ReadSettingsRequestAsync(request, response, true);
        if (save == null) return;
        await WriteJsonAsync(response, 200, await host.SaveSettingsAsync(save.Target, save.Settings));
    }

    // The model finder's Load buttons: start the engine for one catalog entry, with "settings" for this load or without
    // them for its saved ones, and send it no request. The
    // switch runs in the background (it can take minutes), so the answer is 202 and the outcome is in
    // /switchboard/status under "loads".
    async Task LoadAsync(HttpListenerRequest request, HttpListenerResponse response)
    {
        SettingsRequest load = await ReadSettingsRequestAsync(request, response, false);
        if (load == null) return;
        bool start, other = false;
        lock (gate)
        {
            LoadRecord running;
            start = !loads.TryGetValue(load.Key, out running) || running.State != "loading";
            if (start) loads[load.Key] = new LoadRecord { State = "loading", Settings = load.Settings };
            else other = !LoadSettings.Same(running.Settings, load.Settings);
        }
        if (other)
        {
            await WriteErrorAsync(response, 409, "busy", load.Key + " is loading with other settings. Try again when it has finished.");
            return;
        }
        if (start)
        {
            var ignored = RunLoadAsync(load);
        }
        await WriteJsonAsync(response, 202, new Dictionary<string, object> { { "state", "loading" } });
    }

    // A model that already runs with these settings is left alone; otherwise its own replies end before it changes.
    async Task RunLoadAsync(SettingsRequest load)
    {
        string error = null;
        try
        {
            if (!await host.IsLoadedWithAsync(load.Target, load.Settings))
            {
                error = await PrepareAsync(load.Target, load.Settings);
                if (error == null) Release();   // nothing is sent to the engine: the slot is only held while it switches
            }
        }
        catch (Exception ex) { error = ex.Message; }
        if (error != null) log("could not load " + load.Key + ": " + error);
        lock (gate) { loads[load.Key] = new LoadRecord { State = error == null ? "ready" : "failed", Error = error, Settings = load.Settings }; }
    }

    // The list every OpenAI client reads; it needs no engine to be running.
    Dictionary<string, object> ModelList()
    {
        var data = host.Targets.Select(t => (object)new Dictionary<string, object>
        {
            { "id", t.ModelId }, { "object", "model" }, { "owned_by", "llama-serve" }, { "engine", t.Engine },
        }).ToArray();
        return new Dictionary<string, object> { { "object", "list" }, { "data", data } };
    }

    sealed class RequestInfo
    {
        public string Model;
        public bool Stream;
        public Dictionary<string, object> Root;   // the parsed body, kept for a rewrite of "model"
    }

    static JavaScriptSerializer BodySerializer()
    {
        return new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 1000 };
    }

    // The body the engine receives: the client's, with "model" in the id the engine knows. Only a request whose name
    // differs (another case, or a front-door prefix that tells two engines' equal names apart) is re-serialized.
    static byte[] BodyFor(SwitchTarget target, RequestInfo info, byte[] body)
    {
        if (info.Root == null || info.Model == target.UpstreamId) return body;
        info.Root["model"] = target.UpstreamId;
        return Encoding.UTF8.GetBytes(BodySerializer().Serialize(info.Root));
    }

    static RequestInfo ReadRequest(byte[] body)
    {
        var info = new RequestInfo();
        if (body.Length == 0) return info;
        try
        {
            var root = BodySerializer().DeserializeObject(Encoding.UTF8.GetString(body)) as Dictionary<string, object>;
            if (root == null) return info;
            info.Root = root;
            info.Model = root.ContainsKey("model") ? root["model"] as string : null;
            info.Stream = root.ContainsKey("stream") && root["stream"] is bool && (bool)root["stream"];
        }
        catch (Exception) { }   // not JSON: it goes to the engine that is up, which will say so
        return info;
    }

    // Null once it has answered 413 because the body is over the limit.
    static async Task<byte[]> ReadBodyAsync(HttpListenerRequest request, HttpListenerResponse response)
    {
        if (!request.HasEntityBody) return new byte[0];
        byte[] body = null;
        if (request.ContentLength64 <= MaxBodyBytes)
        {
            using (var buffer = new MemoryStream())
            {
                await request.InputStream.CopyToAsync(buffer);
                if (buffer.Length <= MaxBodyBytes) body = buffer.ToArray();
            }
        }
        if (body == null) await WriteErrorAsync(response, 413, "invalid_request_error", "The request body is too large.");
        return body;
    }

    // ---- Switching and forwarding ----

    // Serves one request and records it, however it ends.
    async Task ServeAsync(HttpListenerContext context, SwitchTarget target, byte[] body, RequestInfo info, UsageEntry entry)
    {
        // Neither is readable once the connection is gone.
        entry.Client = context.Request.RemoteEndPoint.Address.ToString();
        entry.Agent = context.Request.UserAgent;
        try { await SwitchAndForwardAsync(context, target, body, info, entry); }
        catch (Exception)
        {
            // A failure already named (client_left, switch_failed, the engine's error status) is the cause: keep it.
            if (entry.Status == null || 200.Equals(entry.Status)) entry.Status = 500;
            throw;
        }
        finally
        {
            // Written off this path: a chunked reply ends only when HandleSafelyAsync closes it.
            Dictionary<string, object> record = entry.Record(target, info.Stream);
            var ignored = Task.Run(() =>
            {
                try { usage(record); }
                catch (Exception ex) { log("could not record the usage of " + target.ModelId + ": " + ex.Message); }
            });
        }
    }

    async Task SwitchAndForwardAsync(HttpListenerContext context, SwitchTarget target, byte[] body, RequestInfo info, UsageEntry entry)
    {
        HttpListenerResponse response = context.Response;
        // A streaming request that is still waiting after a moment (a switch, or a queue behind another model) is
        // answered with headers and kept warm, so its read timeout does not fire. Everything else waits in silence.
        Task<string> prepare = PrepareAsync(target, null);
        bool early = info.Stream && await Task.WhenAny(prepare, Task.Delay(StreamHeadersAfter)) != prepare;
        if (early)
        {
            try
            {
                response.StatusCode = 200;
                response.ContentType = "text/event-stream";
                response.Headers["Cache-Control"] = "no-cache";
                response.SendChunked = true;
                await WriteChunkAsync(response, ": waiting for " + target.ModelId + "\n\n");
                while (true)
                {
                    Task finished = await Task.WhenAny(prepare, Task.Delay(KeepAliveInterval));
                    if (finished == prepare) break;
                    await WriteChunkAsync(response, ": waiting for " + target.ModelId + "\n\n");
                }
            }
            catch (Exception)
            {
                log("client left while waiting for " + target.ModelId);
                entry.Status = "client_left";
                // The client left. Its slot is released once the switch it queued has ended.
                var ignored = prepare.ContinueWith(task => { if (task.Status == TaskStatus.RanToCompletion && task.Result == null) Release(); });
                throw;
            }
        }

        string error = await prepare;
        entry.WaitSeconds = Math.Round(entry.Clock.Elapsed.TotalSeconds, 1);
        if (error != null)
        {
            entry.Status = "switch_failed";
            log("could not serve " + target.ModelId + ": " + error);
            if (early)
            {
                await WriteChunkAsync(response, "data: " + new JavaScriptSerializer().Serialize(
                    new Dictionary<string, object> { { "error", Error("switch_failed", error) } }) + "\n\ndata: [DONE]\n\n");
            }
            else
            {
                response.Headers["Retry-After"] = "30";
                await WriteErrorAsync(response, 503, "switch_failed", error);
            }
            return;
        }
        try
        {
            await ForwardAsync(context, target, BodyFor(target, info, body), early, entry);
        }
        finally
        {
            Release();
        }
    }

    // Waits for the in-flight requests of other models, then switches the engine. Null: the slot is held and the
    // target answers, so the caller must Release. Otherwise why not, with no slot held. With settings (null for a client's
    // request) the engine may restart, so the target's own replies must end first too.
    async Task<string> PrepareAsync(SwitchTarget target, Dictionary<string, object> settings)
    {
        if (!await AcquireAsync(target.Key, settings != null))
            return "Another model has been answering requests for " + BusyWait.TotalMinutes.ToString("0") + " minutes; try again later.";
        try
        {
            await switchLock.WaitAsync();
            string error;
            try { error = await host.EnsureAsync(target, settings); }
            finally { switchLock.Release(); }
            if (error != null) Release();
            return error;
        }
        catch (Exception)
        {
            Release();
            throw;
        }
    }

    // Requests for the model in use run together; another model waits until they have ended. While one waits, new
    // requests for the model in use queue behind it, so a busy client cannot starve it.
    // `alone` waits for the model in use too, and holds back new requests for it the same way.
    async Task<bool> AcquireAsync(string key, bool alone)
    {
        string queue = alone ? key + " (settings)" : key;
        DateTime deadline = DateTime.UtcNow + BusyWait;
        lock (gate) { waiting[queue] = (waiting.ContainsKey(queue) ? waiting[queue] : 0) + 1; }
        try
        {
            while (true)
            {
                lock (gate)
                {
                    bool otherWaits = waiting.Any(w => w.Key != queue && w.Value > 0);
                    if (activeCount == 0 || (!alone && activeKey == key && !otherWaits))
                    {
                        activeKey = key;
                        activeCount++;
                        return true;
                    }
                }
                if (DateTime.UtcNow > deadline) return false;
                await Task.Delay(100);
            }
        }
        finally
        {
            lock (gate) { waiting[queue]--; }
        }
    }

    void Release()
    {
        lock (gate)
        {
            activeCount--;
            if (activeCount == 0) activeKey = null;
        }
    }

    async Task ForwardAsync(HttpListenerContext context, SwitchTarget target, byte[] body, bool headersSent, UsageEntry entry)
    {
        HttpListenerRequest request = context.Request;
        HttpListenerResponse response = context.Response;
        var outgoing = new HttpRequestMessage(new HttpMethod(request.HttpMethod), target.BaseUrl + request.RawUrl);
        if (body.Length > 0 || request.HttpMethod == "POST")
        {
            outgoing.Content = new ByteArrayContent(body);
            if (request.ContentType != null) outgoing.Content.Headers.TryAddWithoutValidation("Content-Type", request.ContentType);
        }
        if (request.Headers["Accept"] != null) outgoing.Headers.TryAddWithoutValidation("Accept", request.Headers["Accept"]);

        // Disposing the upstream response when a write fails (the client left) stops the engine's generation.
        using (HttpResponseMessage reply = await upstream.SendAsync(outgoing, HttpCompletionOption.ResponseHeadersRead))
        {
            entry.Status = (int)reply.StatusCode;
            if (headersSent && !reply.IsSuccessStatusCode)
            {
                string text = await reply.Content.ReadAsStringAsync();
                await WriteChunkAsync(response, "data: " + new JavaScriptSerializer().Serialize(
                    new Dictionary<string, object> { { "error", Error("upstream_error", text) } }) + "\n\ndata: [DONE]\n\n");
                return;
            }
            if (!headersSent)
            {
                response.StatusCode = (int)reply.StatusCode;
                if (reply.Content.Headers.ContentType != null) response.ContentType = reply.Content.Headers.ContentType.ToString();
                long? length = reply.Content.Headers.ContentLength;
                if (length.HasValue) response.ContentLength64 = length.Value;
                else response.SendChunked = true;
            }
            using (Stream source = await reply.Content.ReadAsStreamAsync())
            {
                var buffer = new byte[16 * 1024];
                int read;
                while ((read = await source.ReadAsync(buffer, 0, buffer.Length)) > 0)
                {
                    try
                    {
                        await response.OutputStream.WriteAsync(buffer, 0, read);
                        await response.OutputStream.FlushAsync();
                    }
                    catch (Exception)
                    {
                        entry.Status = "client_left";
                        throw;
                    }
                    entry.Keep(buffer, read);
                }
            }
        }
    }

    // ---- Responses ----

    static Dictionary<string, object> Error(string type, string message)
    {
        return new Dictionary<string, object> { { "message", message }, { "type", type } };
    }

    static Task WriteErrorAsync(HttpListenerResponse response, int status, string type, string message)
    {
        return WriteJsonAsync(response, status, new Dictionary<string, object> { { "error", Error(type, message) } });
    }

    static Task WriteJsonAsync(HttpListenerResponse response, int status, object payload)
    {
        WriteJsonNow(response, status, payload);
        return Task.FromResult(0);
    }

    static void WriteJsonNow(HttpListenerResponse response, int status, object payload)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(payload));
        response.StatusCode = status;
        response.ContentType = "application/json";
        response.ContentLength64 = bytes.Length;
        response.OutputStream.Write(bytes, 0, bytes.Length);
    }

    static async Task WriteChunkAsync(HttpListenerResponse response, string text)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        await response.OutputStream.WriteAsync(bytes, 0, bytes.Length);
        await response.OutputStream.FlushAsync();
    }
}
