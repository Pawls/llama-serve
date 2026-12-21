// Tests for Switchboard.cs, driven over HTTP against a fake host and fake engines on loopback ports.
// Built and run by test-switchboard.ps1; never touches the real router, Strata or ninfer.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

sealed class FakeEngine
{
    public readonly HttpListener Listener = new HttpListener();
    public readonly string BaseUrl;
    public readonly List<string> Bodies = new List<string>();
    public readonly List<string> AuthHeaders = new List<string>();
    public Func<HttpListenerContext, Task> Handler;

    public FakeEngine()
    {
        int port = Tests.FreePort();
        BaseUrl = "http://127.0.0.1:" + port;
        Listener.Prefixes.Add(BaseUrl + "/");
        Listener.Start();
        Loop();
        Handler = Tests.JsonReply("{\"ok\":true}");
    }

    async void Loop()
    {
        while (Listener.IsListening)
        {
            HttpListenerContext ctx;
            try { ctx = await Listener.GetContextAsync(); }
            catch (Exception) { return; }
            Serve(ctx);
        }
    }

    async void Serve(HttpListenerContext ctx)
    {
        try
        {
            lock (Bodies)
            {
                using (var reader = new StreamReader(ctx.Request.InputStream, Encoding.UTF8))
                    Bodies.Add(reader.ReadToEnd());
                AuthHeaders.Add(ctx.Request.Headers["Authorization"]);
            }
            await Handler(ctx);
        }
        catch (Exception) { }
        finally { try { ctx.Response.Close(); } catch (Exception) { } }
    }
}

sealed class FakeHost : ISwitchHost
{
    public readonly List<SwitchTarget> TargetList = new List<SwitchTarget>();
    public readonly List<string> EnsureLog = new List<string>();
    public readonly List<DateTime> EnsureTimes = new List<DateTime>();
    public Func<SwitchTarget, Task<string>> Ensure = t => Task.FromResult<string>(null);
    public SwitchTarget Current;
    public int FreeCalls;
    public string FreeError;

    public IList<SwitchTarget> Targets { get { return TargetList; } }
    public Task<SwitchTarget> CurrentAsync() { return Task.FromResult(Current); }
    public Func<SwitchTarget, SwitchTarget> Prefer = t => t;
    public Task<SwitchTarget> PreferAsync(SwitchTarget named) { return Task.FromResult(Prefer(named)); }
    public Task<Dictionary<string, object>> StatusAsync()
    {
        return Task.FromResult(new Dictionary<string, object> { { "engine", "fake" } });
    }
    public Task<string> FreeAsync() { FreeCalls++; return Task.FromResult(FreeError); }
    public readonly List<string> RemoveLog = new List<string>();
    public Func<string, string, bool, RemoveResult> Remove = (engine, id, dryRun) =>
        new RemoveResult(200, new Dictionary<string, object> { { "bytesFreed", 1234 }, { "dryRun", dryRun } });
    public Task<RemoveResult> RemoveAsync(string engine, string id, bool dryRun)
    {
        lock (RemoveLog) RemoveLog.Add(engine + "/" + id + (dryRun ? " dry" : ""));
        return Task.FromResult(Remove(engine, id, dryRun));
    }
    public readonly List<string> PathLog = new List<string>();
    public Func<string, string, bool, RemoveResult> DeletePath = (kind, path, dryRun) =>
        new RemoveResult(200, new Dictionary<string, object> { { "bytesFreed", 1234 }, { "dryRun", dryRun } });
    public Task<RemoveResult> DeletePathAsync(string kind, string path, bool dryRun)
    {
        lock (PathLog) PathLog.Add(kind + ":" + path + (dryRun ? " dry" : ""));
        return Task.FromResult(DeletePath(kind, path, dryRun));
    }

    public Dictionary<string, object> SavedSet = new Dictionary<string, object>();
    public Func<SwitchTarget, Dictionary<string, object>, bool> LoadedWith = (t, settings) => false;
    public readonly List<Dictionary<string, object>> EnsureSettings = new List<Dictionary<string, object>>();
    public Task<SettingsCheck> CheckSettingsAsync(SwitchTarget t, Dictionary<string, object> given)
    {
        if (given == null) return Task.FromResult(SettingsCheck.Of(SavedSet));
        return Task.FromResult(given.ContainsKey("bad") ? SettingsCheck.Refused("'bad' is not a setting this model can change.") : SettingsCheck.Of(given));
    }
    public Task<bool> IsLoadedWithAsync(SwitchTarget t, Dictionary<string, object> settings) { return Task.FromResult(LoadedWith(t, settings)); }
    public Task<Dictionary<string, object>> SaveSettingsAsync(SwitchTarget t, Dictionary<string, object> settings)
    {
        SavedSet = settings;
        return Task.FromResult(new Dictionary<string, object> { { "saved", settings } });
    }

    public Task<string> EnsureAsync(SwitchTarget t, Dictionary<string, object> settings)
    {
        lock (EnsureLog) { EnsureLog.Add(t.ModelId); EnsureSettings.Add(settings); EnsureTimes.Add(DateTime.UtcNow); }
        return Ensure(t);
    }
}

static class Tests
{
    const string Token = "test-token-123";
    static int failures;
    static int passed;

    public static int FreePort()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        int port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }

    public static Func<HttpListenerContext, Task> JsonReply(string body, int status = 200)
    {
        return async ctx =>
        {
            byte[] bytes = Encoding.UTF8.GetBytes(body);
            ctx.Response.StatusCode = status;
            ctx.Response.ContentType = "application/json";
            ctx.Response.ContentLength64 = bytes.Length;
            await ctx.Response.OutputStream.WriteAsync(bytes, 0, bytes.Length);
        };
    }

    sealed class Rig : IDisposable
    {
        public FakeHost Host = new FakeHost();
        public FakeEngine A = new FakeEngine();
        public FakeEngine B = new FakeEngine();
        public Switchboard Board;
        public string Url;
        public HttpClient Http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        public readonly List<Dictionary<string, object>> Usage = new List<Dictionary<string, object>>();
        public Action<Dictionary<string, object>> OnUsage = record => { };

        public Rig()
        {
            Host.TargetList.Add(new SwitchTarget("router", "model-a", A.BaseUrl));
            Host.TargetList.Add(new SwitchTarget("strata", "model-b", B.BaseUrl));
            int port = FreePort();
            Url = "http://127.0.0.1:" + port;
            Board = new Switchboard(Host, Token, line => Console.WriteLine("       [board] " + (line.Length > 200 ? line.Substring(0, 200) : line)),
                record => { lock (Usage) Usage.Add(record); OnUsage(record); });
            Board.KeepAliveInterval = TimeSpan.FromMilliseconds(150);
            Board.BusyWait = TimeSpan.FromSeconds(10);
            Board.StreamHeadersAfter = TimeSpan.FromMilliseconds(100);
            Board.Start(new[] { Url + "/" });
        }

        public HttpRequestMessage Post(string model, bool stream = false, string path = "/v1/chat/completions")
        {
            string body = "{\"model\":\"" + model + "\",\"stream\":" + (stream ? "true" : "false")
                + ",\"messages\":[{\"role\":\"user\",\"content\":\"hi\"}]}";
            var request = new HttpRequestMessage(HttpMethod.Post, Url + path)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            };
            request.Headers.Add("Authorization", "Bearer " + Token);
            return request;
        }

        public HttpRequestMessage Get(string path, string authorization = "Bearer " + Token)
        {
            var request = new HttpRequestMessage(HttpMethod.Get, Url + path);
            if (authorization != null) request.Headers.TryAddWithoutValidation("Authorization", authorization);
            return request;
        }

        public void Dispose()
        {
            Board.Stop();
            A.Listener.Close();
            B.Listener.Close();
            Http.Dispose();
        }
    }

    static void Check(string name, bool ok, string detail = null)
    {
        if (ok) { passed++; Console.WriteLine("  ok   " + name); return; }
        failures++;
        Console.WriteLine("  FAIL " + name + (detail == null ? "" : " :: " + detail));
    }

    static async Task Run(string name, Func<Rig, Task> body)
    {
        Console.WriteLine(name);
        try
        {
            using (var rig = new Rig()) await body(rig);
        }
        catch (Exception ex)
        {
            failures++;
            Console.WriteLine("  FAIL " + name + " threw " + ex.GetType().Name + ": " + ex.Message);
        }
    }

    static List<string> ModelIds(string json)
    {
        var root = (Dictionary<string, object>)new JavaScriptSerializer().DeserializeObject(json);
        return ((object[])root["data"]).Select(e => (string)((Dictionary<string, object>)e)["id"]).ToList();
    }

    static HttpRequestMessage LoadPost(Rig rig, string json, string path = "/switchboard/load")
    {
        var request = new HttpRequestMessage(HttpMethod.Post, rig.Url + path)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };
        request.Headers.Add("Authorization", "Bearer " + Token);
        return request;
    }

    static string Header(HttpResponseMessage response, string name)
    {
        IEnumerable<string> values;
        return response.Headers.TryGetValues(name, out values) ? string.Join(",", values) : null;
    }

    // The state /switchboard/status reports for a "<engine>/<entry id>" load, or null before any.
    static async Task<string> LoadState(Rig rig, string key)
    {
        string text = await (await rig.Http.SendAsync(rig.Get("/switchboard/status"))).Content.ReadAsStringAsync();
        var root = (Dictionary<string, object>)new JavaScriptSerializer().DeserializeObject(text);
        var loads = root.ContainsKey("loads") ? root["loads"] as Dictionary<string, object> : null;
        if (loads == null || !loads.ContainsKey(key)) return null;
        return (string)((Dictionary<string, object>)loads[key])["state"];
    }

    // Polls the status for up to 5 s until the load is no longer "loading".
    static async Task<string> WaitLoad(Rig rig, string key)
    {
        string state = null;
        for (int i = 0; i < 50; i++)
        {
            state = await LoadState(rig, key);
            if (state != "loading") return state;
            await Task.Delay(100);
        }
        return state;
    }

    // A record is made after the last byte has gone, so the client can be done before it exists. Null after 5 s.
    static async Task<Dictionary<string, object>> WaitUsage(Rig rig, int index = 0)
    {
        for (int i = 0; i < 50; i++)
        {
            lock (rig.Usage) if (rig.Usage.Count > index) return rig.Usage[index];
            await Task.Delay(100);
        }
        return null;
    }

    static object Field(Dictionary<string, object> record, string name)
    {
        object value;
        return record != null && record.TryGetValue(name, out value) ? value : "<no field>";
    }

    static string Show(Dictionary<string, object> record)
    {
        return record == null ? "no record" : new JavaScriptSerializer().Serialize(record);
    }

    static bool Has(Dictionary<string, object> record, string name, object expected)
    {
        return Equals(Field(record, name), expected);
    }

    // A streaming request on a bare socket, reset once the reply contains `until`. HttpClient drains a reply it is
    // told to drop, which is not a client that left.
    static async Task LeaveAfter(Rig rig, string model, string until)
    {
        var uri = new Uri(rig.Url);
        string body = "{\"model\":\"" + model + "\",\"stream\":true}";
        byte[] request = Encoding.ASCII.GetBytes("POST /v1/chat/completions HTTP/1.1\r\nHost: " + uri.Authority + "\r\nAuthorization: Bearer "
            + Token + "\r\nContent-Type: application/json\r\nContent-Length: " + body.Length + "\r\n\r\n" + body);
        using (var client = new TcpClient())
        {
            await client.ConnectAsync(uri.Host, uri.Port);
            NetworkStream stream = client.GetStream();
            await stream.WriteAsync(request, 0, request.Length);
            var seen = new StringBuilder();
            var buffer = new byte[4096];
            while (!seen.ToString().Contains(until))
            {
                int read = await stream.ReadAsync(buffer, 0, buffer.Length);
                if (read == 0) break;
                seen.Append(Encoding.ASCII.GetString(buffer, 0, read));
            }
            client.LingerState = new LingerOption(true, 0);
        }
    }

    // An event stream of the given data lines, one every gapMs.
    static Func<HttpListenerContext, Task> EventStream(int gapMs, params string[] data)
    {
        return async ctx =>
        {
            ctx.Response.ContentType = "text/event-stream";
            ctx.Response.SendChunked = true;
            foreach (string line in data)
            {
                byte[] chunk = Encoding.UTF8.GetBytes("data: " + line + "\n\n");
                await ctx.Response.OutputStream.WriteAsync(chunk, 0, chunk.Length);
                await ctx.Response.OutputStream.FlushAsync();
                await Task.Delay(gapMs);
            }
        };
    }

    // The shape llama.cpp and Strata send: objects nested inside "usage".
    const string Usage = "\"usage\":{\"prompt_tokens\":41,\"prompt_tokens_details\":{\"cached_tokens\":7},"
        + "\"completion_tokens\":12,\"completion_tokens_details\":{\"reasoning_tokens\":3},\"total_tokens\":53}";

    static Dictionary<string, object> Json(string text)
    {
        return (Dictionary<string, object>)new JavaScriptSerializer().DeserializeObject(text);
    }

    static async Task<string> Send(Rig rig, string path, string json, HttpStatusCode expected, string what)
    {
        HttpResponseMessage response = await rig.Http.SendAsync(LoadPost(rig, json, path));
        string text = await response.Content.ReadAsStringAsync();
        Check(what, response.StatusCode == expected, (int)response.StatusCode + " " + text);
        return text;
    }

    static async Task SettingsTests()
    {
        const string load = "/switchboard/load", save = "/switchboard/settings";
        await Run("loading with changed settings", async rig =>
        {
            string refused = await Send(rig, load, "{\"engine\":\"router\",\"id\":\"model-a\",\"settings\":{\"bad\":1}}", HttpStatusCode.BadRequest, "a refused setting is 400");
            Check("with the reason", refused.Contains("bad"), refused);
            await Send(rig, load, "{\"engine\":\"router\",\"id\":\"model-a\",\"settings\":[1]}", HttpStatusCode.BadRequest, "settings that are no object are 400");
            Check("and nothing started", rig.Host.EnsureLog.Count == 0);

            await Send(rig, load, "{\"engine\":\"router\",\"id\":\"model-a\",\"settings\":{\"ctx-size\":4096}}", HttpStatusCode.Accepted, "a good one is accepted");
            Check("and becomes ready", await WaitLoad(rig, "router/model-a") == "ready");
            Check("the host gets the settings", System.Convert.ToInt32(rig.Host.EnsureSettings.Last()["ctx-size"]) == 4096);

            rig.Host.SavedSet = new Dictionary<string, object> { { "ctx-size", 8192 } };
            await Send(rig, load, "{\"engine\":\"router\",\"id\":\"model-a\"}", HttpStatusCode.Accepted, "a load without settings");
            await WaitLoad(rig, "router/model-a");
            Check("asks for the saved ones, so a one-load change is replaced", rig.Host.EnsureSettings.Last() == rig.Host.SavedSet);

            await rig.Http.SendAsync(rig.Post("model-a"));
            Check("a chat request takes the model as it runs", rig.Host.EnsureSettings.Last() == null);

            var release = new TaskCompletionSource<string>();
            rig.Host.Ensure = t => release.Task;
            await Send(rig, load, "{\"engine\":\"router\",\"id\":\"model-a\",\"settings\":{\"ctx-size\":1}}", HttpStatusCode.Accepted, "a load that is still running");
            await Send(rig, load, "{\"engine\":\"router\",\"id\":\"model-a\",\"settings\":{\"ctx-size\":1}}", HttpStatusCode.Accepted, "the same again joins it");
            await Send(rig, load, "{\"engine\":\"router\",\"id\":\"model-a\",\"settings\":{\"ctx-size\":2}}", HttpStatusCode.Conflict, "other settings meanwhile are 409, not silently dropped");
            release.SetResult(null);
            await WaitLoad(rig, "router/model-a");
        });

        await Run("a settings change waits for the model's own replies", async rig =>
        {
            var reply = new TaskCompletionSource<bool>();
            rig.A.Handler = async ctx => { await reply.Task; await JsonReply("{\"done\":true}")(ctx); };
            Task<HttpResponseMessage> running = rig.Http.SendAsync(rig.Post("model-a"));
            for (int i = 0; i < 50 && rig.A.Bodies.Count == 0; i++) await Task.Delay(50);
            int before = rig.Host.EnsureLog.Count;

            rig.Host.LoadedWith = (t, settings) => settings.Count == 0;
            await Send(rig, load, "{\"engine\":\"router\",\"id\":\"model-a\",\"settings\":{}}", HttpStatusCode.Accepted, "a load that changes nothing");
            Check("is ready at once, beside the reply", await WaitLoad(rig, "router/model-a") == "ready" && rig.Host.EnsureLog.Count == before);

            await Send(rig, load, "{\"engine\":\"router\",\"id\":\"model-a\",\"settings\":{\"ctx-size\":1}}", HttpStatusCode.Accepted, "a load that changes settings");
            await Task.Delay(400);
            Check("does not touch the engine while the reply runs", rig.Host.EnsureLog.Count == before && await LoadState(rig, "router/model-a") == "loading");
            reply.SetResult(true);
            string text = await (await running).Content.ReadAsStringAsync();
            Check("the reply arrives whole", text == "{\"done\":true}", text);
            Check("then the change goes through", await WaitLoad(rig, "router/model-a") == "ready" && rig.Host.EnsureLog.Count == before + 1);
        });

        await Run("saving settings", async rig =>
        {
            var unauthorized = LoadPost(rig, "{\"engine\":\"router\",\"id\":\"model-a\",\"settings\":{}}", save);
            unauthorized.Headers.Remove("Authorization");
            Check("needs the token", (await rig.Http.SendAsync(unauthorized)).StatusCode == HttpStatusCode.Unauthorized);
            await Send(rig, save, "{\"engine\":\"router\",\"id\":\"nope\",\"settings\":{}}", HttpStatusCode.NotFound, "an unknown entry is 404");
            await Send(rig, save, "{\"engine\":\"router\",\"id\":\"model-a\"}", HttpStatusCode.BadRequest, "no settings is 400, not a restore");
            await Send(rig, save, "{\"engine\":\"router\",\"id\":\"model-a\",\"settings\":{\"bad\":1}}", HttpStatusCode.BadRequest, "a refused setting is 400");
            string text = await Send(rig, save, "{\"engine\":\"router\",\"id\":\"model-a\",\"settings\":{\"ctx-size\":4096}}", HttpStatusCode.OK, "a good set is saved");
            Check("and answered", text.Contains("4096") && rig.Host.SavedSet.Count == 1, text);
            Check("no engine starts for it", rig.Host.EnsureLog.Count == 0);
        });

        Console.WriteLine("checking settings against the catalog's rows");
        object[] rows = (object[])Json("{\"rows\":[{\"key\":\"ctx-size\",\"value\":262144,\"label\":\"Context\",\"type\":\"int\",\"min\":4096,\"max\":1048576},"
            + "{\"key\":\"temp\",\"value\":1.0,\"label\":\"Temperature\",\"type\":\"float\",\"min\":0,\"max\":2},"
            + "{\"key\":\"parallel\",\"value\":null,\"label\":\"Slots\",\"type\":\"int\",\"min\":1,\"max\":16},"
            + "{\"key\":\"cache-type-k\",\"value\":\"q8_0\",\"label\":\"KV\",\"type\":\"choice\",\"options\":[\"f16\",\"q8_0\"]},"
            + "{\"key\":\"tensor-split\",\"value\":\"1,1\",\"label\":\"Split\",\"type\":\"ratio\"},"
            + "{\"key\":\"vision\",\"value\":true,\"label\":\"Images\",\"type\":\"switch\"}]}")["rows"];
        Func<string, SettingsCheck> check = json => LoadSettings.Check(rows, Json(json));
        Check("built-in values are dropped, whatever number type JSON gave", check("{\"ctx-size\":262144,\"temp\":1,\"cache-type-k\":\"q8_0\",\"vision\":true}").Settings.Count == 0);
        Check("changed ones stay", LoadSettings.Same(check("{\"ctx-size\":\"327680\",\"vision\":false}").Settings, Json("{\"ctx-size\":327680,\"vision\":false}")));
        Check("a value the launch file leaves open counts as changed", check("{\"parallel\":1}").Settings.Count == 1);
        foreach (string bad in new[] { "{\"model\":\"x\"}", "{\"ctx-size\":9}", "{\"ctx-size\":\"1 & calc\"}", "{\"ctx-size\":5000.5}", "{\"ctx-size\":null}", "{\"ctx-size\":true}",
            "{\"temp\":\"NaN\"}", "{\"cache-type-k\":\"q1\"}", "{\"tensor-split\":\"1,1 & calc\"}", "{\"vision\":\"no\"}" })
            Check(bad + " is refused", check(bad).Error != null);

        var contextRow = (Dictionary<string, object>)rows[0];
        Check("a typed 320k is 327,680, 262,144 is itself", LoadSettings.SameValue(LoadSettings.FromText(contextRow, " 320k"), 327680) && LoadSettings.SameValue(double.Parse((string)LoadSettings.FromText(contextRow, "262,144")), 262144));
        Check("an empty field is the built-in value", LoadSettings.FromText(contextRow, " ") == null);

        Console.WriteLine("the saved file and the running record");
        string root = Path.Combine(Path.GetTempPath(), "load-settings-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "logs"));
        try
        {
            Check("no file: nothing saved", LoadSettings.Saved(root, "router", "a").Count == 0);
            LoadSettings.Save(root, "router", "a", Json("{\"ctx-size\":4096}"));
            LoadSettings.Save(root, "ninfer", "a", Json("{\"context\":8192}"));
            Check("sets are kept by engine and id", LoadSettings.Same(LoadSettings.Saved(root, "router", "a"), Json("{\"ctx-size\":4096}"))
                && LoadSettings.Same(LoadSettings.Saved(root, "ninfer", "a"), Json("{\"context\":8192}")));
            Check("a saved set the router does not run with yet is outdated", LoadSettings.Outdated(root, "router").SequenceEqual(new[] { "a" }));
            File.WriteAllText(Path.Combine(root, "logs", "running-router.json"), "{\"once\":\"b\",\"settings\":{\"a\":{\"ctx-size\":4096},\"b\":{\"temp\":0.5}}}");
            Check("the record tells the one-load model", LoadSettings.RunningOnce(root, "router") == "b" && LoadSettings.Running(root, "router", "b").Count == 1);
            Check("only its set is outdated", LoadSettings.Outdated(root, "router").SequenceEqual(new[] { "b" }));
            Dictionary<string, object> small = Json("{\"--max-context\":8192}"), none = new Dictionary<string, object>();
            Check("a loaded model serves a request that names no settings as it runs", LoadSettings.KeepsServer(true, null, none, small));
            Check("an unloaded one starts again when other settings were saved since", !LoadSettings.KeepsServer(false, null, none, small));
            Check("and after a one-load change", !LoadSettings.KeepsServer(false, null, small, none));
            Check("but not when it already runs with the saved ones", LoadSettings.KeepsServer(false, null, small, small));
            Check("named settings decide, loaded or not", !LoadSettings.KeepsServer(true, small, none, small) && LoadSettings.KeepsServer(false, small, small, none));
            LoadSettings.Save(root, "router", "a", new Dictionary<string, object>());
            Check("an empty set removes the row and leaves the other engine's", LoadSettings.Saved(root, "router", "a").Count == 0 && LoadSettings.Saved(root, "ninfer", "a").Count == 1);
            File.WriteAllText(LoadSettings.SavedPath(root), "{ broken");
            bool threw = false;
            try { LoadSettings.Save(root, "router", "a", Json("{\"ctx-size\":1}")); } catch (InvalidOperationException) { threw = true; }
            Check("a file that cannot be read is not overwritten", threw && File.ReadAllText(LoadSettings.SavedPath(root)) == "{ broken");
        }
        finally { Directory.Delete(root, true); }
    }

    // The figures are the ones measured on GPU 1 on 2026-12-20 (README § Changing a model's settings), in MiB.
    static void FitTests()
    {
        Console.WriteLine("whether a model fits");
        Func<int, long> mib = value => value * 1024L * 1024L;
        Func<string, int, Dictionary<string, long>> one = (name, value) => new Dictionary<string, long> { { name, mib(value) } };
        const string model = "pid_10_luid_0x0_0xffd2_phys_0";
        int? fits = GpuFit.DisplacedMiB(new[] { 10 }, one(model, 21670), one(model, 21214), one(model, 456));
        Check("Glimmer Q4 at 262K: nothing moved, it fits", fits == 0 && GpuFit.Fits(fits), fits.ToString());
        int? moved = GpuFit.DisplacedMiB(new[] { 10 }, one(model, 4394), one(model, 416), one(model, 0));
        Check("a process pushed off the card: 3,978 MiB moved, it does not fit", moved == 3978 && !GpuFit.Fits(moved), moved.ToString());
        Check("the message says how much", GpuFit.Message("m", 3978).Contains("3.9 GB"), GpuFit.Message("m", 3978));

        var committed = new Dictionary<string, long> { { model, mib(1000) }, { "pid_10_luid_0x0_0xd4ff_phys_0", mib(500) }, { "pid_100_luid_0x0_0xd4ff_phys_0", mib(900) } };
        var local = new Dictionary<string, long> { { model, mib(900) }, { "pid_10_luid_0x0_0xd4ff_phys_0", mib(300) }, { "pid_100_luid_0x0_0xd4ff_phys_0", mib(0) } };
        var none = committed.ToDictionary(entry => entry.Key, entry => 0L);
        Check("both cards count, another process (a desktop app) does not", GpuFit.DisplacedMiB(new[] { 10 }, committed, local, none) == 300);
        Check("no figures for the process: unknown, and not a failure", GpuFit.DisplacedMiB(new[] { 7 }, committed, local, none) == null && GpuFit.Fits(null));
    }

    static async Task UsageTests()
    {
        await Run("usage: a non-streamed reply", async rig =>
        {
            rig.A.Handler = JsonReply("{\"choices\":[]," + Usage + "}");
            var request = rig.Post("MODEL-A");
            request.Headers.TryAddWithoutValidation("User-Agent", "agent/" + new string('x', 100));
            DateTime before = DateTime.UtcNow.AddSeconds(-1);
            await (await rig.Http.SendAsync(request)).Content.ReadAsStringAsync();
            var record = await WaitUsage(rig);
            Check("one record with the reply's tokens", Has(record, "prompt_tokens", 41) && Has(record, "completion_tokens", 12), Show(record));
            Check("the fields in order", record != null && string.Join(",", record.Keys) ==
                "time,client,agent,model,engine,entry,stream,status,wait_s,total_s,prompt_tokens,completion_tokens,decode_tps", Show(record));
            Check("who and what", Has(record, "client", "127.0.0.1") && Has(record, "model", "model-a") && Has(record, "engine", "router")
                && Has(record, "entry", "model-a") && Has(record, "stream", false) && Has(record, "status", 200), Show(record));
            Check("the agent is cut to 80 characters", Has(record, "agent", "agent/" + new string('x', 74)), Show(record));
            DateTime time;
            Check("time is UTC ISO 8601", DateTime.TryParseExact(Field(record, "time") as string, "yyyy-MM-ddTHH:mm:ss.fffZ",
                CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out time) && time > before && time <= DateTime.UtcNow, Show(record));
            Check("no timings means no decode_tps", Has(record, "decode_tps", null), Show(record));
            Check("durations are numbers", Field(record, "wait_s") is double && Field(record, "total_s") is double, Show(record));
            await Task.Delay(200);
            Check("and only one record", rig.Usage.Count == 1, rig.Usage.Count.ToString());
        });

        await Run("usage: a streamed reply is captured without holding it back", async rig =>
        {
            rig.B.Handler = EventStream(300, "{\"choices\":[{}]}", "{\"choices\":[{}]}",
                "{" + Usage + ",\"timings\":{\"predicted_per_second\":37.5}}", "[DONE]");
            var arrivals = new List<double>();
            var clock = Stopwatch.StartNew();
            using (var response = await rig.Http.SendAsync(rig.Post("model-b", true), HttpCompletionOption.ResponseHeadersRead))
            using (var reader = new StreamReader(await response.Content.ReadAsStreamAsync()))
            {
                string line;
                while ((line = await reader.ReadLineAsync()) != null)
                    if (line.StartsWith("data:")) arrivals.Add(clock.Elapsed.TotalMilliseconds);
            }
            Check("the first chunk arrived before the last was sent", arrivals.Count == 4 && arrivals[3] - arrivals[0] > 600,
                string.Join(",", arrivals.Select(x => x.ToString("0"))));
            var record = await WaitUsage(rig);
            Check("tokens and decode_tps", Has(record, "prompt_tokens", 41) && Has(record, "completion_tokens", 12) && Has(record, "decode_tps", 37.5), Show(record));
            Check("marked as a stream", Has(record, "stream", true) && Has(record, "status", 200) && Has(record, "engine", "strata"), Show(record));
        });

        await Run("usage: no usage, no model, and the other APIs' token names", async rig =>
        {
            rig.Host.Current = rig.Host.TargetList[0];
            var request = rig.Post("x");
            request.Content = new StringContent("{\"messages\":[]}", Encoding.UTF8, "application/json");
            await rig.Http.SendAsync(request);
            var none = await WaitUsage(rig);
            Check("a reply without usage has null tokens", Has(none, "prompt_tokens", null) && Has(none, "completion_tokens", null), Show(none));
            Check("a request that named no model has a null model", Has(none, "model", null) && Has(none, "entry", "model-a"), Show(none));
            rig.A.Handler = JsonReply("{\"usage\":{\"input_tokens\":9,\"input_tokens_details\":{\"cached_tokens\":1},\"output_tokens\":4}}");
            await rig.Http.SendAsync(rig.Post("model-a", false, "/v1/messages"));
            var messages = await WaitUsage(rig, 1);
            Check("input_tokens and output_tokens count too", Has(messages, "prompt_tokens", 9) && Has(messages, "completion_tokens", 4), Show(messages));
        });

        await Run("usage: usage at the end of a reply longer than what is kept", async rig =>
        {
            rig.A.Handler = JsonReply("{\"usage\":null,\"text\":\"" + new string('y', 200 * 1024) + "\"," + Usage + "}");
            string text = await (await rig.Http.SendAsync(rig.Post("model-a"))).Content.ReadAsStringAsync();
            var record = await WaitUsage(rig);
            Check("the reply is whole", text.Length > 200 * 1024);
            Check("and its tokens are found", Has(record, "prompt_tokens", 41) && Has(record, "completion_tokens", 12), Show(record));
        });

        await Run("usage: no prompt, reply or token in the record", async rig =>
        {
            rig.A.Handler = JsonReply("{\"choices\":[{\"message\":{\"content\":\"MARKER-REPLY\"}}]," + Usage + "}");
            var request = rig.Post("model-a");
            request.Content = new StringContent("{\"model\":\"model-a\",\"messages\":[{\"role\":\"user\",\"content\":\"MARKER-PROMPT\"}]}",
                Encoding.UTF8, "application/json");
            await rig.Http.SendAsync(request);
            var record = await WaitUsage(rig);
            string written = Show(record);
            Check("neither the marker nor the token is written", record != null && !written.Contains("MARKER") && !written.Contains(Token), written);
        });

        await Run("usage: a failed write does not change the reply", async rig =>
        {
            rig.OnUsage = record => { throw new IOException("disk full"); };
            rig.A.Handler = JsonReply("{\"from\":\"a\"}");
            var response = await rig.Http.SendAsync(rig.Post("model-a"));
            string text = await response.Content.ReadAsStringAsync();
            Check("the client gets the reply", response.StatusCode == HttpStatusCode.OK && text == "{\"from\":\"a\"}", text);
            Check("and the callback did run", await WaitUsage(rig) != null);
            var next = await rig.Http.SendAsync(rig.Post("model-b"));
            Check("and the slot was released", next.StatusCode == HttpStatusCode.OK);
        });

        await Run("usage: a slow write does not hold the end of a stream", async rig =>
        {
            rig.OnUsage = record => Thread.Sleep(2000);
            rig.A.Handler = EventStream(0, "{}", "[DONE]");
            var clock = Stopwatch.StartNew();
            await (await rig.Http.SendAsync(rig.Post("model-a", true))).Content.ReadAsStringAsync();
            Check("the stream ends while the record is still being written", clock.ElapsedMilliseconds < 1500, clock.ElapsedMilliseconds + " ms");
        });

        await Run("usage: a client that leaves before an error can be written", async rig =>
        {
            rig.Board.KeepAliveInterval = TimeSpan.FromSeconds(10);
            // Long enough that writing the error to the departed client fails; a few bytes would be buffered.
            rig.Host.Ensure = async t => { await Task.Delay(800); return new string('e', 1024 * 1024); };
            await LeaveAfter(rig, "model-b", ": waiting");
            var record = await WaitUsage(rig);
            Check("the cause is kept", Has(record, "status", "switch_failed"), Show(record));
        });

        await Run("usage: errors from the engine", async rig =>
        {
            rig.A.Handler = JsonReply("{\"error\":\"bad\"}", 400);
            await rig.Http.SendAsync(rig.Post("model-a"));
            var refused = await WaitUsage(rig);
            Check("the engine's status", Has(refused, "status", 400), Show(refused));
            rig.Host.Ensure = async t => { await Task.Delay(300); return null; };
            await (await rig.Http.SendAsync(rig.Post("model-a", true))).Content.ReadAsStringAsync();
            var early = await WaitUsage(rig, 1);
            Check("the engine's status although a 200 had gone out", Has(early, "status", 400), Show(early));
            rig.Host.Ensure = t => Task.FromResult<string>(null);
            rig.B.Listener.Close();
            await rig.Http.SendAsync(rig.Post("model-b"));
            var gone = await WaitUsage(rig, 2);
            Check("an engine that is not there is 500", Has(gone, "status", 500), Show(gone));
        });

        await Run("usage: switch failures", async rig =>
        {
            rig.Host.Ensure = t => Task.FromResult("no VRAM");
            await rig.Http.SendAsync(rig.Post("model-b"));
            var plain = await WaitUsage(rig);
            Check("switch_failed", Has(plain, "status", "switch_failed") && Has(plain, "prompt_tokens", null), Show(plain));
            rig.Host.Ensure = async t => { await Task.Delay(300); return "no VRAM"; };
            await (await rig.Http.SendAsync(rig.Post("model-b", true))).Content.ReadAsStringAsync();
            var stream = await WaitUsage(rig, 1);
            Check("switch_failed under a stream too", Has(stream, "status", "switch_failed"), Show(stream));
        });

        await Run("usage: a client that leaves mid-stream", async rig =>
        {
            rig.A.Handler = EventStream(100, Enumerable.Repeat(new string('z', 4096), 40).ToArray());
            await LeaveAfter(rig, "model-a", "data: ");
            var record = await WaitUsage(rig);
            Check("client_left", Has(record, "status", "client_left"), Show(record));
        });

        await Run("usage: a client that leaves while waiting for the switch", async rig =>
        {
            rig.Host.Ensure = async t => { await Task.Delay(2000); return null; };
            await LeaveAfter(rig, "model-b", ": waiting");
            var record = await WaitUsage(rig);
            Check("client_left", Has(record, "status", "client_left") && Has(record, "wait_s", null), Show(record));
        });

        Console.WriteLine("usage: the file rolls over");
        string folder = Path.Combine(Path.GetTempPath(), "switchboard-usage-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            string path = Path.Combine(folder, "switchboard-usage.jsonl");
            string old = Path.Combine(folder, "switchboard-usage.1.jsonl");
            Func<int, Dictionary<string, object>> record = n => new Dictionary<string, object> { { "n", n }, { "pad", new string('p', 150) } };
            UsageFile.Append(path, record(1), 200);
            Check("one JSON line per record", File.Exists(path) && File.ReadAllText(path) == "{\"n\":1,\"pad\":\"" + new string('p', 150) + "\"}\r\n");
            UsageFile.Append(path, record(2), 200);
            Check("under the limit it appends", File.Exists(path) && File.ReadAllLines(path).Length == 2 && !File.Exists(old));
            UsageFile.Append(path, record(3), 200);
            Check("past the limit it rolls to .1", File.Exists(old) && File.ReadAllLines(old).Length == 2);
            Check("and starts a new file", File.Exists(path) && File.ReadAllLines(path).Length == 1 && File.ReadAllText(path).Contains("\"n\":3"));
            UsageFile.Append(path, record(4), 200);
            UsageFile.Append(path, record(5), 200);
            Check("the next roll replaces the older .1", File.Exists(old) && File.ReadAllText(old).Contains("\"n\":3") && !File.ReadAllText(old).Contains("\"n\":1"));
            UsageFile.Append(path, record(6), 200);
            using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                try { UsageFile.Append(path, record(7), 200); }
                catch (IOException) { }
            }
            Check("a roll blocked by a reader still keeps the record", File.ReadAllText(path).Contains("\"n\":7"));
        }
        finally { Directory.Delete(folder, true); }
    }

    static int Main()
    {
        MainAsync().GetAwaiter().GetResult();
        Console.WriteLine();
        Console.WriteLine(passed + " passed, " + failures + " failed");
        return failures == 0 ? 0 : 1;
    }

    static async Task MainAsync()
    {
        await SettingsTests();
        FitTests();
        Check("token: bearer matches", Switchboard.TokenMatches("abc", "Bearer abc", null));
        Check("token: bearer is case-insensitive about the scheme", Switchboard.TokenMatches("abc", "bearer abc", null));
        Check("token: x-api-key matches", Switchboard.TokenMatches("abc", null, "abc"));
        Check("token: wrong value", !Switchboard.TokenMatches("abc", "Bearer abd", null));
        Check("token: prefix of the token", !Switchboard.TokenMatches("abc", "Bearer ab", null));
        Check("token: nothing sent", !Switchboard.TokenMatches("abc", null, null));
        Check("token: empty expected never matches", !Switchboard.TokenMatches("", "Bearer ", null));

        // Qwen4's two Strata builds: size "big" and size "q4" both report "q4"; ninfer repeats a router id.
        var named = new List<SwitchTarget>();
        SwitchTarget.Add(named, "router", "shared", "http://r", "shared");
        SwitchTarget.Add(named, "strata", "q4", "http://s", "big");
        SwitchTarget.Add(named, "strata", "q4", "http://s", "q4");
        SwitchTarget.Add(named, "ninfer", "shared", "http://n", "shared-profile");
        Func<string, SwitchTarget> byName = name => named.FirstOrDefault(t => t.ModelId == name);
        Check("names: a later engine's equal id is <engine>/<id>", byName("ninfer/shared") != null && byName("ninfer/shared").UpstreamId == "shared");
        Check("names: the first of two sizes keeps the bare id", byName("q4") != null && byName("q4").EntryId == "big");
        Check("names: strata/<size> names each size sharing an id",
            byName("strata/big") != null && byName("strata/big").EntryId == "big" && byName("strata/big").UpstreamId == "q4"
            && byName("strata/q4") != null && byName("strata/q4").EntryId == "q4", string.Join(", ", named.Select(t => t.ModelId)));
        Check("names: no name is listed twice", named.Select(t => t.ModelId).Distinct().Count() == named.Count, string.Join(", ", named.Select(t => t.ModelId)));
        Check("names: engines sharing an id across engines get no size alias", byName("router/shared") == null && byName("ninfer/shared-profile") == null);
        Check("names: every name for one size is one engine slot", byName("q4").Key == byName("strata/big").Key && byName("q4").Key != byName("strata/q4").Key);

        SwitchTarget.Add(named, "strata", "q4", "http://s", "q4-slots");
        Check("names: a third size sharing the id gets its own strata/<size>, and the bare id stays on the first",
            byName("strata/q4-slots") != null && byName("strata/q4-slots").EntryId == "q4-slots" && byName("strata/q4-slots").UpstreamId == "q4"
            && byName("q4").EntryId == "big", string.Join(", ", named.Select(t => t.ModelId)));

        // Sizes "c" and "d" share "y", which no size is named after; sizes "e" and "f" share "shared", a router id.
        SwitchTarget.Add(named, "strata", "y", "http://s", "c");
        SwitchTarget.Add(named, "strata", "y", "http://s", "d");
        SwitchTarget.Add(named, "strata", "shared", "http://s", "e");
        SwitchTarget.Add(named, "strata", "shared", "http://s", "f");
        string listed = string.Join(", ", named.Select(t => t.ModelId));
        Check("names: a shared id no size is named after lists only the bare id and strata/<size>",
            byName("y").EntryId == "c" && byName("strata/c").EntryId == "c" && byName("strata/d").EntryId == "d" && byName("strata/y") == null, listed);
        Check("names: sizes sharing another engine's id each get their own name",
            byName("strata/e").EntryId == "e" && byName("strata/f").EntryId == "f" && named.Select(t => t.ModelId).Distinct().Count() == named.Count, listed);

        await Run("auth", async rig =>
        {
            var none = await rig.Http.SendAsync(rig.Get("/v1/models", null));
            Check("no token is 401", none.StatusCode == HttpStatusCode.Unauthorized);
            var wrong = await rig.Http.SendAsync(rig.Get("/v1/models", "Bearer nope"));
            Check("wrong token is 401", wrong.StatusCode == HttpStatusCode.Unauthorized);
            var post = rig.Post("model-a");
            post.Headers.Remove("Authorization");
            var posted = await rig.Http.SendAsync(post);
            Check("a POST without a token is 401", posted.StatusCode == HttpStatusCode.Unauthorized);
            Check("a refused POST never reaches an engine or the host", rig.A.Bodies.Count == 0 && rig.Host.EnsureLog.Count == 0);
            var keyed = rig.Get("/v1/models", null);
            keyed.Headers.Add("x-api-key", Token);
            var ok = await rig.Http.SendAsync(keyed);
            Check("x-api-key works", ok.StatusCode == HttpStatusCode.OK);
        });

        await Run("models and unknown ids", async rig =>
        {
            var response = await rig.Http.SendAsync(rig.Get("/v1/models"));
            string text = await response.Content.ReadAsStringAsync();
            List<string> ids = ModelIds(text);
            Check("lists every host target", ids.SequenceEqual(new[] { "model-a", "model-b" }), text);
            var unknown = await rig.Http.SendAsync(rig.Post("nope"));
            string unknownText = await unknown.Content.ReadAsStringAsync();
            Check("unknown model is 404", unknown.StatusCode == HttpStatusCode.NotFound);
            Check("the 404 names the known ids", unknownText.Contains("model-a") && unknownText.Contains("model-b"), unknownText);
            Check("an unknown model starts nothing", rig.Host.EnsureLog.Count == 0);
        });

        await Run("a body with no model", async rig =>
        {
            var request = rig.Post("x");
            request.Content = new StringContent("{\"messages\":[]}", Encoding.UTF8, "application/json");
            var none = await rig.Http.SendAsync(request);
            Check("no model and no engine up is 400", none.StatusCode == HttpStatusCode.BadRequest);
            rig.Host.Current = rig.Host.TargetList[1];
            var request2 = rig.Post("x");
            request2.Content = new StringContent("{\"messages\":[]}", Encoding.UTF8, "application/json");
            var used = await rig.Http.SendAsync(request2);
            Check("no model uses the engine that is up", used.StatusCode == HttpStatusCode.OK && rig.B.Bodies.Count == 1);
            Check("and starts no other engine", rig.Host.EnsureLog.All(id => id == "model-b"));
        });

        await Run("a named model goes where the host prefers (two Strata sizes share an id)", async rig =>
        {
            rig.Host.Prefer = t => t.ModelId == "model-a" ? rig.Host.TargetList[1] : t;
            var response = await rig.Http.SendAsync(rig.Post("model-a"));
            Check("the preferred target serves it", response.StatusCode == HttpStatusCode.OK && rig.B.Bodies.Count == 1 && rig.A.Bodies.Count == 0);
            Check("and only it is started", rig.Host.EnsureLog.SequenceEqual(new[] { "model-b" }), string.Join(",", rig.Host.EnsureLog));
        });

        await Run("routing", async rig =>
        {
            rig.A.Handler = JsonReply("{\"from\":\"a\"}");
            rig.B.Handler = JsonReply("{\"error\":\"bad\"}", 400);
            var a = await rig.Http.SendAsync(rig.Post("model-a"));
            string aText = await a.Content.ReadAsStringAsync();
            Check("model-a is answered by engine A", a.StatusCode == HttpStatusCode.OK && aText.Contains("\"from\":\"a\""), aText);
            Check("with a JSON content type", a.Content.Headers.ContentType != null && a.Content.Headers.ContentType.MediaType == "application/json");
            Check("and the body arrives unchanged", rig.A.Bodies.Count == 1 && rig.A.Bodies[0].Contains("\"model\":\"model-a\""));
            Check("the token is not forwarded to the engine", string.IsNullOrEmpty(rig.A.AuthHeaders[0]));
            var b = await rig.Http.SendAsync(rig.Post("model-b"));
            string bText = await b.Content.ReadAsStringAsync();
            Check("model-b goes to engine B and its 400 passes through", b.StatusCode == HttpStatusCode.BadRequest && bText.Contains("bad"), bText);
            Check("each request asked the host to ensure its target", rig.Host.EnsureLog.SequenceEqual(new[] { "model-a", "model-b" }));
        });

        await Run("switch failure", async rig =>
        {
            rig.Host.Ensure = t => Task.FromResult("Strata did not start");
            var response = await rig.Http.SendAsync(rig.Post("model-b"));
            string text = await response.Content.ReadAsStringAsync();
            Check("a failed switch is 503 with the host's reason", response.StatusCode == HttpStatusCode.ServiceUnavailable && text.Contains("Strata did not start"), text);
            Check("and the engine is untouched", rig.B.Bodies.Count == 0);
        });

        await Run("streaming passes through chunk by chunk", async rig =>
        {
            rig.A.Handler = async ctx =>
            {
                ctx.Response.ContentType = "text/event-stream";
                ctx.Response.SendChunked = true;
                for (int i = 0; i < 3; i++)
                {
                    byte[] chunk = Encoding.UTF8.GetBytes("data: " + i + "\n\n");
                    await ctx.Response.OutputStream.WriteAsync(chunk, 0, chunk.Length);
                    await ctx.Response.OutputStream.FlushAsync();
                    await Task.Delay(300);
                }
            };
            var arrivals = new List<double>();
            var clock = Stopwatch.StartNew();
            using (var response = await rig.Http.SendAsync(rig.Post("model-a", true), HttpCompletionOption.ResponseHeadersRead))
            using (var reader = new StreamReader(await response.Content.ReadAsStreamAsync()))
            {
                string line;
                while ((line = await reader.ReadLineAsync()) != null)
                    if (line.StartsWith("data:")) arrivals.Add(clock.Elapsed.TotalMilliseconds);
            }
            Check("three chunks arrived", arrivals.Count == 3);
            Check("the first chunk arrived before the last was sent", arrivals.Count == 3 && arrivals[2] - arrivals[0] > 400,
                string.Join(",", arrivals.Select(x => x.ToString("0"))));
        });

        await UsageTests();

        await Run("keepalive while a stream waits for a switch", async rig =>
        {
            rig.Host.Ensure = async t => { await Task.Delay(800); return null; };
            rig.B.Handler = async ctx =>
            {
                byte[] chunk = Encoding.UTF8.GetBytes("data: hello\n\ndata: [DONE]\n\n");
                ctx.Response.ContentType = "text/event-stream";
                ctx.Response.SendChunked = true;
                await ctx.Response.OutputStream.WriteAsync(chunk, 0, chunk.Length);
            };
            var clock = Stopwatch.StartNew();
            var lines = new List<KeyValuePair<double, string>>();
            using (var response = await rig.Http.SendAsync(rig.Post("model-b", true), HttpCompletionOption.ResponseHeadersRead))
            using (var reader = new StreamReader(await response.Content.ReadAsStreamAsync()))
            {
                Check("headers arrive before the switch ends", clock.ElapsedMilliseconds < 600, clock.ElapsedMilliseconds + " ms");
                Check("as an event stream", response.Content.Headers.ContentType.MediaType == "text/event-stream");
                string line;
                while ((line = await reader.ReadLineAsync()) != null) lines.Add(new KeyValuePair<double, string>(clock.Elapsed.TotalMilliseconds, line));
            }
            Check("a comment line arrives while waiting", lines.Any(l => l.Value.StartsWith(":") && l.Key < 700));
            Check("then the engine's stream", lines.Any(l => l.Value == "data: hello"));
        });

        await Run("a failed switch under a stream ends in an error event", async rig =>
        {
            rig.Host.Ensure = async t => { await Task.Delay(300); return "no VRAM"; };
            var response = await rig.Http.SendAsync(rig.Post("model-b", true));
            string text = await response.Content.ReadAsStringAsync();
            Check("an error event names the reason", text.Contains("data: {\"error\"") && text.Contains("no VRAM"), text);
            Check("and the engine was not called", rig.B.Bodies.Count == 0);
        });

        await Run("busy gate", async rig =>
        {
            DateTime aDone = DateTime.MinValue;
            rig.A.Handler = async ctx =>
            {
                await Task.Delay(800);
                await JsonReply("{\"from\":\"a\"}")(ctx);
                aDone = DateTime.UtcNow;
            };
            Task<HttpResponseMessage> first = rig.Http.SendAsync(rig.Post("model-a"));
            await Task.Delay(200);
            Task<HttpResponseMessage> second = rig.Http.SendAsync(rig.Post("model-b"));
            await Task.WhenAll(first, second);
            Check("both answered", first.Result.StatusCode == HttpStatusCode.OK && second.Result.StatusCode == HttpStatusCode.OK);
            DateTime ensureB = rig.Host.EnsureTimes[1];
            Check("model-b's switch waited for model-a's reply to end", rig.Host.EnsureLog[1] == "model-b" && ensureB >= aDone.AddMilliseconds(-50),
                "ensure B " + ensureB.ToString("HH:mm:ss.fff") + " vs A done " + aDone.ToString("HH:mm:ss.fff"));
        });

        await Run("requests for one model overlap", async rig =>
        {
            rig.A.Handler = async ctx => { await Task.Delay(700); await JsonReply("{}")(ctx); };
            var clock = Stopwatch.StartNew();
            await Task.WhenAll(rig.Http.SendAsync(rig.Post("model-a")), rig.Http.SendAsync(rig.Post("model-a")));
            Check("two requests took about one", clock.ElapsedMilliseconds < 1300, clock.ElapsedMilliseconds + " ms");
        });

        await Run("a client that leaves while waiting frees its slot", async rig =>
        {
            // The reply runs long enough that the keepalive writes to the departed client fail while it waits.
            int calls = 0;
            rig.A.Handler = async ctx =>
            {
                if (Interlocked.Increment(ref calls) == 1) await Task.Delay(2000);
                await JsonReply("{}")(ctx);
            };
            Task<HttpResponseMessage> busy = rig.Http.SendAsync(rig.Post("model-a"));
            await Task.Delay(150);
            using (var leaver = new HttpClient { Timeout = TimeSpan.FromMilliseconds(400) })
            {
                try { await leaver.SendAsync(rig.Post("model-b", true), HttpCompletionOption.ResponseHeadersRead).ContinueWith(t => { var ignored = t.Exception; }); }
                catch (Exception) { }
            }
            await busy;
            await Task.Delay(1500);
            var clock = Stopwatch.StartNew();
            var next = await rig.Http.SendAsync(rig.Post("model-a"));
            Check("the next request is not stuck behind the one that left", next.StatusCode == HttpStatusCode.OK && clock.ElapsedMilliseconds < 1500,
                clock.ElapsedMilliseconds + " ms");
        });

        await Run("the model name is rewritten for the engine", async rig =>
        {
            rig.Host.TargetList.Add(new SwitchTarget("ninfer", "ninfer/model-a", rig.B.BaseUrl, "model-a"));
            await rig.Http.SendAsync(rig.Post("MODEL-A"));
            Check("a name that differs in case reaches the engine in its canonical form",
                rig.A.Bodies.Count == 1 && rig.A.Bodies[0].Contains("\"model\":\"model-a\""), rig.A.Bodies.Count == 1 ? rig.A.Bodies[0] : "no request");
            await rig.Http.SendAsync(rig.Post("ninfer/model-a"));
            Check("a prefixed front-door id reaches its engine under the engine's own id",
                rig.B.Bodies.Count == 1 && rig.B.Bodies[0].Contains("\"model\":\"model-a\"") && !rig.B.Bodies[0].Contains("ninfer/"),
                rig.B.Bodies.Count == 1 ? rig.B.Bodies[0] : "no request");
            Check("the other fields survive the rewrite", rig.B.Bodies.Count == 1 && rig.B.Bodies[0].Contains("\"content\":\"hi\""));
            Check("an exact id still wins over a case-insensitive match", rig.Host.EnsureLog.SequenceEqual(new[] { "model-a", "ninfer/model-a" }));
        });

        await Run("a stream queued behind another model gets keepalives", async rig =>
        {
            rig.A.Handler = async ctx => { await Task.Delay(1500); await JsonReply("{}")(ctx); };
            rig.B.Handler = async ctx =>
            {
                byte[] chunk = Encoding.UTF8.GetBytes("data: hello\n\n");
                ctx.Response.ContentType = "text/event-stream";
                ctx.Response.SendChunked = true;
                await ctx.Response.OutputStream.WriteAsync(chunk, 0, chunk.Length);
            };
            Task<HttpResponseMessage> busy = rig.Http.SendAsync(rig.Post("model-a"));
            await Task.Delay(200);
            var clock = Stopwatch.StartNew();
            var comments = new List<double>();
            using (var response = await rig.Http.SendAsync(rig.Post("model-b", true), HttpCompletionOption.ResponseHeadersRead))
            using (var reader = new StreamReader(await response.Content.ReadAsStreamAsync()))
            {
                Check("headers arrive while the other model's reply is still running", clock.ElapsedMilliseconds < 900, clock.ElapsedMilliseconds + " ms");
                string line;
                while ((line = await reader.ReadLineAsync()) != null)
                    if (line.StartsWith(":")) comments.Add(clock.Elapsed.TotalMilliseconds);
            }
            Check("with comment lines while it waits", comments.Count > 0 && comments[0] < 900);
            await busy;
        });

        await Run("busy reports replies in flight", async rig =>
        {
            rig.A.Handler = async ctx => { await Task.Delay(700); await JsonReply("{}")(ctx); };
            Check("idle at first", !rig.Board.Busy);
            Task<HttpResponseMessage> pending = rig.Http.SendAsync(rig.Post("model-a"));
            await Task.Delay(250);
            Check("busy while a reply runs", rig.Board.Busy);
            await pending;
            await Task.Delay(100);
            Check("idle again once it ends", !rig.Board.Busy);
        });

        await Run("status and free", async rig =>
        {
            var status = await rig.Http.SendAsync(rig.Get("/switchboard/status"));
            string text = await status.Content.ReadAsStringAsync();
            Check("status returns the host's state", status.StatusCode == HttpStatusCode.OK && text.Contains("\"engine\""), text);
            var free = rig.Post("x", false, "/switchboard/free");
            var freed = await rig.Http.SendAsync(free);
            Check("free reaches the host", freed.StatusCode == HttpStatusCode.OK && rig.Host.FreeCalls == 1);
            rig.Host.FreeError = "ninfer did not stop";
            var failed = await rig.Http.SendAsync(rig.Post("x", false, "/switchboard/free"));
            string failedText = await failed.Content.ReadAsStringAsync();
            Check("a failed free is 503 with the reason", failed.StatusCode == HttpStatusCode.ServiceUnavailable && failedText.Contains("ninfer did not stop"), failedText);
        });

        await Run("loading a model for the model finder page", async rig =>
        {
            rig.Host.TargetList.Add(new SwitchTarget("strata", "model-c", rig.B.BaseUrl, null, "script-c"));
            rig.Host.TargetList.Add(new SwitchTarget("ninfer", "ninfer/model-a", rig.B.BaseUrl, "model-a", "a-profile"));
            var unauthorized = LoadPost(rig, "{\"engine\":\"strata\",\"id\":\"script-c\"}");
            unauthorized.Headers.Remove("Authorization");
            Check("a load without a token is 401 and starts nothing",
                (await rig.Http.SendAsync(unauthorized)).StatusCode == HttpStatusCode.Unauthorized && rig.Host.EnsureLog.Count == 0);
            foreach (string bad in new[] { "not json", "{\"engine\":\"strata\"}", "{\"id\":\"script-c\"}", "[1]" })
                Check("a load body of " + bad + " is 400", (await rig.Http.SendAsync(LoadPost(rig, bad))).StatusCode == HttpStatusCode.BadRequest);
            var unknown = await rig.Http.SendAsync(LoadPost(rig, "{\"engine\":\"strata\",\"id\":\"nope\"}"));
            string unknownText = await unknown.Content.ReadAsStringAsync();
            Check("an unknown pair is 404 naming it", unknown.StatusCode == HttpStatusCode.NotFound && unknownText.Contains("strata/nope"), unknownText);
            Check("the model id is not the entry id: model-c is no Strata entry",
                (await rig.Http.SendAsync(LoadPost(rig, "{\"engine\":\"strata\",\"id\":\"model-c\"}"))).StatusCode == HttpStatusCode.NotFound);
            Check("none of that started an engine", rig.Host.EnsureLog.Count == 0);

            var release = new TaskCompletionSource<string>();   // the switch ends when the test says so, not after a delay
            rig.Host.Ensure = t => release.Task;
            var accepted = await rig.Http.SendAsync(LoadPost(rig, "{\"engine\":\"strata\",\"id\":\"script-c\"}"));
            string acceptedText = await accepted.Content.ReadAsStringAsync();
            Check("a load is answered 202 loading while the switch is still running",
                accepted.StatusCode == HttpStatusCode.Accepted && acceptedText.Contains("\"loading\""), accepted.StatusCode + " " + acceptedText);
            var again = await rig.Http.SendAsync(LoadPost(rig, "{\"engine\":\"strata\",\"id\":\"script-c\"}"));
            Check("a second load of the same pair is accepted too", again.StatusCode == HttpStatusCode.Accepted);
            Check("busy while the switch runs", rig.Board.Busy);
            Check("status shows it loading", await LoadState(rig, "strata/script-c") == "loading");
            release.SetResult(null);
            Check("then ready", await WaitLoad(rig, "strata/script-c") == "ready");
            Check("the engine was started once, under its entry id's target", rig.Host.EnsureLog.SequenceEqual(new[] { "model-c" }), string.Join(",", rig.Host.EnsureLog));
            Check("and nothing was sent to an engine", rig.A.Bodies.Count == 0 && rig.B.Bodies.Count == 0);
            await Task.Delay(100);
            Check("idle again once it is up", !rig.Board.Busy);

            rig.Host.EnsureLog.Clear();
            rig.Host.Ensure = t => Task.FromResult<string>(null);
            await rig.Http.SendAsync(LoadPost(rig, "{\"engine\":\"ninfer\",\"id\":\"a-profile\"}"));
            await WaitLoad(rig, "ninfer/a-profile");
            await rig.Http.SendAsync(LoadPost(rig, "{\"engine\":\"router\",\"id\":\"model-a\"}"));
            await WaitLoad(rig, "router/model-a");
            Check("equal model ids reach their own engine's target", rig.Host.EnsureLog.SequenceEqual(new[] { "ninfer/model-a", "model-a" }), string.Join(",", rig.Host.EnsureLog));

            rig.Host.Ensure = t => Task.FromResult("Strata did not start. See logs\\strata.log.");
            await rig.Http.SendAsync(LoadPost(rig, "{\"engine\":\"strata\",\"id\":\"script-c\"}"));
            Check("a failed load is failed", await WaitLoad(rig, "strata/script-c") == "failed");
            string status = await (await rig.Http.SendAsync(rig.Get("/switchboard/status"))).Content.ReadAsStringAsync();
            Check("with the host's reason, though no client is connected", status.Contains("Strata did not start"), status);
            await Task.Delay(100);
            Check("and the slot is released", !rig.Board.Busy);
        });

        await Run("removing a model for the model finder page", async rig =>
        {
            const string path = "/switchboard/remove";
            var unauthorized = LoadPost(rig, "{\"engine\":\"router\",\"id\":\"model-a\"}", path);
            unauthorized.Headers.Remove("Authorization");
            Check("a removal without a token is 401 and reaches no host",
                (await rig.Http.SendAsync(unauthorized)).StatusCode == HttpStatusCode.Unauthorized && rig.Host.RemoveLog.Count == 0);
            foreach (string bad in new[] { "not json", "{\"engine\":\"router\"}", "{\"engine\":\"gpu\",\"id\":\"model-a\"}",
                "{\"engine\":\"router\",\"id\":\"a b\"}", "{\"engine\":\"router\",\"id\":\"x\\\" -WhatIf:$false\"}", "{\"engine\":\"router\",\"id\":\"..\\\\x\"}" })
                Check("a removal body of " + bad + " is 400", (await rig.Http.SendAsync(LoadPost(rig, bad, path))).StatusCode == HttpStatusCode.BadRequest);
            Check("none of those reached the host", rig.Host.RemoveLog.Count == 0, string.Join(",", rig.Host.RemoveLog));

            var preview = await rig.Http.SendAsync(LoadPost(rig, "{\"engine\":\"strata\",\"id\":\"swift-iq3_s\",\"dryRun\":true}", path));
            string previewText = await preview.Content.ReadAsStringAsync();
            Check("a preview is 200 with the host's plan, dryRun passed on",
                preview.StatusCode == HttpStatusCode.OK && previewText.Contains("\"bytesFreed\":1234") && rig.Host.RemoveLog.Last() == "strata/swift-iq3_s dry", previewText);
            var removed = await rig.Http.SendAsync(LoadPost(rig, "{\"engine\":\"router\",\"id\":\"qwen3.8-27b\"}", path));
            Check("a removal is 200 and is no dry run by default",
                removed.StatusCode == HttpStatusCode.OK && rig.Host.RemoveLog.Last() == "router/qwen3.8-27b");

            rig.Host.Remove = (engine, id, dryRun) => new RemoveResult(409, new Dictionary<string, object> {
                { "error", new Dictionary<string, object> { { "message", "model-a is loaded. Unload it first." }, { "type", "busy" } } } });
            var loaded = await rig.Http.SendAsync(LoadPost(rig, "{\"engine\":\"router\",\"id\":\"model-a\"}", path));
            string loadedText = await loaded.Content.ReadAsStringAsync();
            Check("the host's refusal of a loaded model is passed on as 409", loaded.StatusCode == HttpStatusCode.Conflict && loadedText.Contains("Unload it first"), loadedText);

            rig.Host.Remove = (engine, id, dryRun) => new RemoveResult(200, new Dictionary<string, object> { { "dryRun", dryRun } });
            rig.A.Handler = async ctx => { await Task.Delay(800); await JsonReply("{}")(ctx); };
            Task<HttpResponseMessage> pending = rig.Http.SendAsync(rig.Post("model-a"));
            await Task.Delay(250);
            int before = rig.Host.RemoveLog.Count;
            var during = await rig.Http.SendAsync(LoadPost(rig, "{\"engine\":\"router\",\"id\":\"other\"}", path));
            Check("a removal while a reply runs is 409 and reaches no host", during.StatusCode == HttpStatusCode.Conflict && rig.Host.RemoveLog.Count == before);
            var previewDuring = await rig.Http.SendAsync(LoadPost(rig, "{\"engine\":\"router\",\"id\":\"other\",\"dryRun\":true}", path));
            Check("a preview still works then", previewDuring.StatusCode == HttpStatusCode.OK);
            await pending;
        });

        await Run("deleting an unused file or clearing a context cache for the model finder page", async rig =>
        {
            const string unused = "/switchboard/delete-unused";
            const string cache = "/switchboard/clear-cache";
            var unauthorized = LoadPost(rig, "{\"path\":\"F:\\\\AI\\\\old\"}", unused);
            unauthorized.Headers.Remove("Authorization");
            Check("a delete without a token is 401 and reaches no host",
                (await rig.Http.SendAsync(unauthorized)).StatusCode == HttpStatusCode.Unauthorized && rig.Host.PathLog.Count == 0);
            foreach (string bad in new[] { "not json", "{}", "{\"path\":\"models\\\\x\"}", "{\"path\":\"F:\\\\a\\\" -WhatIf:$false\"}",
                "{\"path\":\"F:\\\\AI\\\\\"}", "{\"path\":\"F:\\\\a\\nb\"}", "{\"path\":\"\\\\\\\\server\\\\share\"}" })
            {
                Check("a delete body of " + bad + " is 400", (await rig.Http.SendAsync(LoadPost(rig, bad, unused))).StatusCode == HttpStatusCode.BadRequest);
                Check("a cache body of " + bad + " is 400", (await rig.Http.SendAsync(LoadPost(rig, bad, cache))).StatusCode == HttpStatusCode.BadRequest);
            }
            Check("none of those reached the host", rig.Host.PathLog.Count == 0, string.Join(",", rig.Host.PathLog));

            var preview = await rig.Http.SendAsync(LoadPost(rig, "{\"path\":\"F:\\\\AI\\\\models\\\\llm\\\\pub\\\\old repo\",\"dryRun\":true}", unused));
            string previewText = await preview.Content.ReadAsStringAsync();
            Check("an unused preview is 200 with the host's plan, path and dryRun passed on",
                preview.StatusCode == HttpStatusCode.OK && previewText.Contains("\"bytesFreed\":1234") &&
                rig.Host.PathLog.LastOrDefault() == "unused:F:\\AI\\models\\llm\\pub\\old repo dry", rig.Host.PathLog.LastOrDefault());
            var cleared = await rig.Http.SendAsync(LoadPost(rig, "{\"path\":\"F:\\\\AI\\\\ninfer-3090\\\\cache\\\\a.pfx\"}", cache));
            Check("a cache clear is 200 and is no dry run by default",
                cleared.StatusCode == HttpStatusCode.OK && rig.Host.PathLog.LastOrDefault() == "cache:F:\\AI\\ninfer-3090\\cache\\a.pfx", rig.Host.PathLog.LastOrDefault());

            rig.Host.DeletePath = (kind, p, dryRun) => new RemoveResult(409, new Dictionary<string, object> {
                { "error", new Dictionary<string, object> { { "message", "ninfer is running." }, { "type", "busy" } } } });
            var refused = await rig.Http.SendAsync(LoadPost(rig, "{\"path\":\"F:\\\\AI\\\\ninfer-3090\\\\cache\\\\a.pfx\"}", cache));
            Check("the host's refusal is passed on as 409", refused.StatusCode == HttpStatusCode.Conflict &&
                (await refused.Content.ReadAsStringAsync()).Contains("ninfer is running"));

            rig.Host.DeletePath = (kind, p, dryRun) => new RemoveResult(200, new Dictionary<string, object> { { "dryRun", dryRun } });
            rig.A.Handler = async ctx => { await Task.Delay(800); await JsonReply("{}")(ctx); };
            Task<HttpResponseMessage> pending = rig.Http.SendAsync(rig.Post("model-a"));
            await Task.Delay(250);
            int before = rig.Host.PathLog.Count;
            var during = await rig.Http.SendAsync(LoadPost(rig, "{\"path\":\"F:\\\\AI\\\\old\"}", unused));
            Check("a delete while a reply runs is 409 and reaches no host", during.StatusCode == HttpStatusCode.Conflict && rig.Host.PathLog.Count == before);
            var previewDuring = await rig.Http.SendAsync(LoadPost(rig, "{\"path\":\"F:\\\\AI\\\\old\",\"dryRun\":true}", unused));
            Check("a preview still works then", previewDuring.StatusCode == HttpStatusCode.OK);
            await pending;
        });

        // Share on the network or the front-door toggle replaces the Switchboard; a load the page is still following
        // must survive that, or the page reports a load that worked as lost.
        await Run("load records survive a rebind", async rig =>
        {
            rig.Host.TargetList.Add(new SwitchTarget("strata", "model-c", rig.B.BaseUrl, null, "script-c"));
            await rig.Http.SendAsync(LoadPost(rig, "{\"engine\":\"strata\",\"id\":\"script-c\"}"));
            Check("the load finishes", await WaitLoad(rig, "strata/script-c") == "ready");
            var next = new Switchboard(rig.Host, Token, line => { }, record => { });
            next.CopyLoadsFrom(rig.Board);
            string url = "http://127.0.0.1:" + FreePort();
            next.Start(new[] { url + "/" });
            try
            {
                var request = new HttpRequestMessage(HttpMethod.Get, url + "/switchboard/status");
                request.Headers.Add("Authorization", "Bearer " + Token);
                string status = await (await rig.Http.SendAsync(request)).Content.ReadAsStringAsync();
                Check("the new front door still reports it", status.Contains("\"strata/script-c\"") && status.Contains("\"ready\""), status);
            }
            finally { next.Stop(); }
        });

        await Run("a load that is still running keeps the front door busy", async rig =>
        {
            var release = new TaskCompletionSource<string>();
            rig.Host.Ensure = t => release.Task;
            await rig.Http.SendAsync(LoadPost(rig, "{\"engine\":\"router\",\"id\":\"model-a\"}"));
            Check("busy while loading", rig.Board.Busy);
            release.SetResult("no VRAM");
            Check("the load fails", await WaitLoad(rig, "router/model-a") == "failed");
            Check("idle once the record says failed", !rig.Board.Busy);
        });

        await Run("the model finder page may call the front door, and no other origin", async rig =>
        {
            const string finder = "http://127.0.0.1:8407";
            var preflight = new HttpRequestMessage(HttpMethod.Options, rig.Url + "/switchboard/load");
            preflight.Headers.TryAddWithoutValidation("Origin", finder);
            preflight.Headers.TryAddWithoutValidation("Access-Control-Request-Method", "POST");
            preflight.Headers.TryAddWithoutValidation("Access-Control-Request-Headers", "authorization,content-type");
            var allowed = await rig.Http.SendAsync(preflight);
            Check("the finder's preflight needs no token and is 204", allowed.StatusCode == HttpStatusCode.NoContent, allowed.StatusCode.ToString());
            Check("it echoes the origin", Header(allowed, "Access-Control-Allow-Origin") == finder);
            Check("it allows the Authorization header", (Header(allowed, "Access-Control-Allow-Headers") ?? "").ToLowerInvariant().Contains("authorization"));
            Check("it allows POST", (Header(allowed, "Access-Control-Allow-Methods") ?? "").Contains("POST"));

            foreach (string origin in new[] { "http://127.0.0.1:9999", "http://evil.example:8407", "https://127.0.0.1:8407", "null" })
            {
                var other = new HttpRequestMessage(HttpMethod.Options, rig.Url + "/switchboard/load");
                other.Headers.TryAddWithoutValidation("Origin", origin);
                var refused = await rig.Http.SendAsync(other);
                Check("a preflight from " + origin + " is 401 with no CORS headers",
                    refused.StatusCode == HttpStatusCode.Unauthorized && Header(refused, "Access-Control-Allow-Origin") == null);
                var withToken = rig.Get("/v1/models");
                withToken.Headers.TryAddWithoutValidation("Origin", origin);
                var reply = await rig.Http.SendAsync(withToken);
                Check("a token request from " + origin + " gets no CORS headers", reply.StatusCode == HttpStatusCode.OK && Header(reply, "Access-Control-Allow-Origin") == null);
            }

            var fromFinder = rig.Get("/v1/models");
            fromFinder.Headers.TryAddWithoutValidation("Origin", finder);
            var answered = await rig.Http.SendAsync(fromFinder);
            Check("a request from the finder carries the origin back", Header(answered, "Access-Control-Allow-Origin") == finder && Header(answered, "Vary") == "Origin");
            Check("a request with no Origin carries no CORS header", Header(await rig.Http.SendAsync(rig.Get("/v1/models")), "Access-Control-Allow-Origin") == null);
            var unauthorized = rig.Get("/v1/models", null);
            unauthorized.Headers.TryAddWithoutValidation("Origin", finder);
            var denied = await rig.Http.SendAsync(unauthorized);
            Check("a 401 to the finder still carries the origin, so the page can read it", denied.StatusCode == HttpStatusCode.Unauthorized && Header(denied, "Access-Control-Allow-Origin") == finder);
        });

        // /switchboard/status reports strata.Model, so a stopped Strata must not keep the last size's id.
        await Run("Strata's model is forgotten once it stops answering", async rig =>
        {
            rig.B.Handler = JsonReply("{\"model\":\"swift-1.5-iq3_s\",\"loaded\":true}");
            var strata = new StrataClient(rig.B.BaseUrl);
            bool? loaded = await strata.GetLoadedAsync();
            Check("a loaded Strata reports its model", loaded == true && strata.Model == "swift-1.5-iq3_s", strata.Model);
            rig.B.Listener.Close();
            loaded = await strata.GetLoadedAsync();
            Check("a stopped Strata reports no model", loaded == null && strata.Model == null, strata.Model);
        });

        await Run("an unexpected /health body counts as no answer", async rig =>
        {
            var strata = new StrataClient(rig.B.BaseUrl);
            foreach (string body in new[] { "{\"model\":\"m\",\"loaded\":null}", "[1,2]", "not json", "{\"model\":7,\"loaded\":\"yes\"}" })
            {
                rig.B.Handler = JsonReply(body);
                bool? loaded = null;
                string error = null;
                try { loaded = await strata.GetLoadedAsync(); }
                catch (Exception ex) { error = ex.GetType().Name; }
                Check("body " + body + " gives null, no throw", error == null && loaded == null && strata.Model == null, error ?? strata.Model);
            }
        });

        // Qwen4's two builds report one model id, so the status line names the build the tray knows is running.
        await Run("Strata's status line names the running build, not a shared id", rig =>
        {
            // Name and model id of each size; the third argument is the index of the size the tray started.
            var sizes = new[]
            {
                new KeyValuePair<string, string>("Q8 build", "shared-id"),
                new KeyValuePair<string, string>("Q4 build", "shared-id"),
                new KeyValuePair<string, string>("Swift", "swift-id"),
            };
            Func<int, string, string> name = (tracked, model) => StrataClient.RunningName(sizes, tracked, model);
            Check("the tracked build is named", name(0, "shared-id") == "Q8 build" && name(1, "shared-id") == "Q4 build", name(0, "shared-id"));
            Check("an untracked shared id says the build is unknown", name(-1, "shared-id") == "shared-id (build unknown)", name(-1, "shared-id"));
            Check("an untracked id of one size names it", name(-1, "swift-id") == "Swift", name(-1, "swift-id"));
            Check("another model than the tracked size's is named by what answers", name(0, "swift-id") == "Swift", name(0, "swift-id"));
            Check("a model no size has shows its id", name(-1, "by-hand") == "by-hand", name(-1, "by-hand"));
            Check("no reported model shows the tracked size", name(1, null) == "Q4 build", name(1, null));
            Check("no reported model and no tracked size still says something", name(-1, null) == "Strata", name(-1, null));
            return Task.FromResult(0);
        });

        await Run("a removal is refused while the engine may be serving the entry", rig =>
        {
            Check("a stopped engine serves nothing", !RemovalGuard.MayServe(false, true, "m", "m"));
            Check("an entry the tray has no row for is refused while the engine runs", RemovalGuard.MayServe(true, false, "m", null));
            Check("an entry is refused while the running model is not known yet", RemovalGuard.MayServe(true, true, null, "m"));
            Check("the running model's entry is refused", RemovalGuard.MayServe(true, true, "m", "m"));
            Check("another model's entry is allowed", !RemovalGuard.MayServe(true, true, "other", "m"));
            return Task.FromResult(0);
        });
    }
}
