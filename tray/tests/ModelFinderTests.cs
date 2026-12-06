// Tests for ModelFinder.cs, driven over HTTP on a free loopback port against temporary files.
// Built and run by test-model-finder.ps1; never touches the tray, the router or the GPUs.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading.Tasks;

static class ModelFinderTests
{
    static int passed, failures;

    static void Check(string name, bool ok, string detail = null)
    {
        if (ok) { passed++; Console.WriteLine("  ok    " + name); return; }
        failures++;
        Console.WriteLine("  FAIL  " + name + (detail == null ? "" : "\n        " + detail));
    }

    static int FreePort()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        int port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }

    sealed class Rig : IDisposable
    {
        public readonly string Dir = Path.Combine(Path.GetTempPath(), "model-finder-tests-" + Guid.NewGuid().ToString("N"));
        public readonly string WebDir, Catalog, Source, SourceDir;
        public readonly HttpClient Http = new HttpClient();
        public readonly ModelFinder Finder;
        public readonly string BaseUrl;
        public int Rebuilds;
        public Func<string> RebuildBody;   // returns an error message, or null after writing the catalog

        public Rig()
        {
            WebDir = Path.Combine(Dir, "web");
            Directory.CreateDirectory(WebDir);
            File.WriteAllText(Path.Combine(WebDir, "model-finder.html"), "<!DOCTYPE html><title>finder</title>");
            File.WriteAllText(Path.Combine(WebDir, "model-finder.js"), "export const x = 1;");
            Catalog = Path.Combine(Dir, "catalog.json");
            Source = Path.Combine(Dir, "presets.ini");
            File.WriteAllText(Source, "[a]");
            SourceDir = Path.Combine(Dir, "configs");
            Directory.CreateDirectory(SourceDir);
            File.WriteAllText(Path.Combine(SourceDir, "strata-a.json"), "{}");
            RebuildBody = () => { File.WriteAllText(Catalog, "{\"built\":" + Rebuilds + "}"); return null; };
            Finder = new ModelFinder(WebDir, Catalog, () => new[] { Source, SourceDir, Path.Combine(Dir, "absent.json") },
                () => { Rebuilds++; return RebuildBody(); },
                () => Task.FromResult<object>(new Dictionary<string, object> { { "reserveGpu0", true } }));
            int port = FreePort();
            BaseUrl = "http://127.0.0.1:" + port;
            Finder.Start(new[] { BaseUrl + "/" });
        }

        public async Task<HttpResponseMessage> Get(string path)
        {
            return await Http.GetAsync(BaseUrl + path);
        }

        public void Dispose()
        {
            Finder.Stop();
            Http.Dispose();
            try { Directory.Delete(Dir, true); } catch (IOException) { }
        }
    }

    static async Task Run(string name, Func<Rig, Task> body)
    {
        Console.WriteLine(name);
        using (var rig = new Rig())
        {
            try { await body(rig); }
            catch (Exception ex) { Check("no exception", false, ex.ToString()); }
        }
    }

    static string Type(HttpResponseMessage response)
    {
        return response.Content.Headers.ContentType == null ? "" : response.Content.Headers.ContentType.MediaType;
    }

    static bool IsAdministrator()
    {
        return new System.Security.Principal.WindowsPrincipal(System.Security.Principal.WindowsIdentity.GetCurrent())
            .IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
    }

    // Starts a listener on the prefixes it is given, as the tray's two listeners do.
    static void BindTests()
    {
        Console.WriteLine("bind with fallback");
        int port = FreePort();
        var started = new List<string>();
        var notices = new List<string>();
        Action<string[]> start = prefixes =>
        {
            var probe = new HttpListener();
            foreach (string prefix in prefixes) probe.Prefixes.Add(prefix);
            probe.Start();
            probe.Close();
            started.Add(string.Join(" ", prefixes));
        };
        Func<bool, string[]> prefixesFor = shared => RequestLoop.Prefixes(port, shared);
        Action<string, System.Windows.Forms.ToolTipIcon> notify = (text, icon) => notices.Add(text);

        string local = RequestLoop.BindListener(start, prefixesFor, false, "The page", notify);
        Check("not shared: bound locally, no notice", local == "local" && notices.Count == 0, local);

        started.Clear();
        string network = RequestLoop.BindListener(start, prefixesFor, true, "The page", notify);
        if (IsAdministrator())
            Check("shared as administrator: bound on the network", network == "network", network);
        else
        {
            Check("shared without the URL reservation: falls back to loopback", network == "local"
                && started.Count == 1 && started[0].StartsWith("http://127.0.0.1:"), network + " " + string.Join("|", started));
            Check("and says which script to run", notices.Count == 1 && notices[0].Contains("allow-tray-ports.ps1")
                && notices[0].Contains("The page"), string.Join("|", notices));
        }

        notices.Clear();
        Action<string[]> taken = prefixes =>
        {
            if (prefixes[0].Contains("+")) throw new HttpListenerException(183, "Cannot create a file when that file already exists");
        };
        string other = RequestLoop.BindListener(taken, prefixesFor, true, "The page (port 1)", notify);
        Check("another failure than access denied: local, the real error, no script hint",
            other == "local" && notices.Count == 1 && notices[0].Contains("already exists") && !notices[0].Contains("allow-tray-ports")
            && notices[0].Contains("port 1"), string.Join("|", notices));

        notices.Clear();
        Action<string[]> refuse = prefixes => { throw new HttpListenerException(5, "Access is denied"); };
        string none = RequestLoop.BindListener(refuse, prefixesFor, false, "The page", notify);
        Check("a loopback bind that fails returns null with a notice", none == null && notices.Count == 1, none);
        notices.Clear();
        none = RequestLoop.BindListener(refuse, prefixesFor, true, "The page", notify);
        Check("a shared and a loopback bind that both fail return null", none == null && notices.Count == 2, string.Join("|", notices));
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
        await Run("static files", async rig =>
        {
            var page = await rig.Get("/");
            Check("/ is the page", page.StatusCode == HttpStatusCode.OK && (await page.Content.ReadAsStringAsync()).Contains("<title>finder"));
            Check("/ is text/html", Type(page) == "text/html", Type(page));
            var script = await rig.Get("/model-finder.js");
            Check("the script is served", script.StatusCode == HttpStatusCode.OK && (await script.Content.ReadAsStringAsync()).Contains("export"));
            Check("the script is text/javascript", Type(script) == "text/javascript", Type(script));
            Check("an unknown path is 404", (await rig.Get("/nope")).StatusCode == HttpStatusCode.NotFound);
            Check("a file beside the catalog is 404", (await rig.Get("/presets.ini")).StatusCode == HttpStatusCode.NotFound);
            Check("a file in web that is not on the list is 404", (await rig.Get("/model-finder.html")).StatusCode == HttpStatusCode.NotFound);
            var post = await rig.Http.PostAsync(rig.BaseUrl + "/", new StringContent(""));
            Check("a POST is 405", post.StatusCode == HttpStatusCode.MethodNotAllowed, post.StatusCode.ToString());
            Check("nothing rebuilt the catalog", rig.Rebuilds == 0);
        });

        await Run("catalog: built when missing, kept while fresh, rebuilt when a source is newer", async rig =>
        {
            var first = await rig.Get("/catalog.json");
            Check("missing: built once and served", first.StatusCode == HttpStatusCode.OK && rig.Rebuilds == 1
                && (await first.Content.ReadAsStringAsync()) == "{\"built\":1}", rig.Rebuilds.ToString());
            Check("served as application/json", Type(first) == "application/json", Type(first));
            await rig.Get("/catalog.json");
            Check("fresh: not rebuilt", rig.Rebuilds == 1, rig.Rebuilds.ToString());
            File.SetLastWriteTimeUtc(rig.Source, DateTime.UtcNow.AddMinutes(5));
            var third = await rig.Get("/catalog.json");
            Check("a newer source: rebuilt", rig.Rebuilds == 2 && (await third.Content.ReadAsStringAsync()) == "{\"built\":2}", rig.Rebuilds.ToString());
        });

        await Run("catalog: ?rescan=1 rebuilds a fresh catalog (sizes can change deep in a model folder)", async rig =>
        {
            await rig.Get("/catalog.json");
            var rescan = await rig.Get("/catalog.json?rescan=1");
            Check("rescan: rebuilt and served", rig.Rebuilds == 2 && (await rescan.Content.ReadAsStringAsync()) == "{\"built\":2}",
                rig.Rebuilds.ToString());
            await rig.Get("/catalog.json?rescan=0");
            Check("rescan=0: not rebuilt", rig.Rebuilds == 2, rig.Rebuilds.ToString());
        });

        await Run("catalog: a file deleted from a source folder rebuilds it", async rig =>
        {
            await rig.Get("/catalog.json");
            File.SetLastWriteTimeUtc(rig.Catalog, DateTime.UtcNow.AddMinutes(-10));
            Directory.SetLastWriteTimeUtc(rig.SourceDir, DateTime.UtcNow.AddMinutes(-20));
            File.SetLastWriteTimeUtc(rig.Source, DateTime.UtcNow.AddMinutes(-20));
            await rig.Get("/catalog.json");
            Check("older folder: not rebuilt", rig.Rebuilds == 1, rig.Rebuilds.ToString());
            File.Delete(Path.Combine(rig.SourceDir, "strata-a.json"));
            await rig.Get("/catalog.json");
            Check("after the delete: rebuilt", rig.Rebuilds == 2, rig.Rebuilds.ToString());
        });

        await Run("catalog: a request during a rebuild gets the whole new file", async rig =>
        {
            File.WriteAllText(rig.Catalog, "{\"old\":true}");
            File.SetLastWriteTimeUtc(rig.Catalog, DateTime.UtcNow.AddMinutes(-10));
            rig.RebuildBody = () =>
            {
                File.WriteAllText(rig.Catalog, "{\"half");   // a writer part way through
                System.Threading.Thread.Sleep(400);
                File.WriteAllText(rig.Catalog, "{\"new\":true}");
                return null;
            };
            Task<HttpResponseMessage> first = rig.Get("/catalog.json");
            await Task.Delay(150);
            var second = await rig.Get("/catalog.json");
            string text = await second.Content.ReadAsStringAsync();
            Check("the second request read the finished catalog", text == "{\"new\":true}", text);
            await first;
        });

        await Run("catalog: a failed rebuild", async rig =>
        {
            rig.RebuildBody = () => "pwsh said no";
            var none = await rig.Get("/catalog.json");
            string text = await none.Content.ReadAsStringAsync();
            Check("with no old file: 500 with the error", none.StatusCode == HttpStatusCode.InternalServerError && text.Contains("pwsh said no"), text);
            File.WriteAllText(rig.Catalog, "{\"old\":true}");
            File.SetLastWriteTimeUtc(rig.Catalog, DateTime.UtcNow.AddMinutes(-10));
            var old = await rig.Get("/catalog.json");
            Check("with an old file: the old file", old.StatusCode == HttpStatusCode.OK && (await old.Content.ReadAsStringAsync()) == "{\"old\":true}");
        });

        await Run("catalog: concurrent requests share one rebuild", async rig =>
        {
            rig.RebuildBody = () => { System.Threading.Thread.Sleep(300); File.WriteAllText(rig.Catalog, "{}"); return null; };
            var all = await Task.WhenAll(Enumerable.Range(0, 4).Select(i => rig.Get("/catalog.json")));
            Check("every request answered 200", all.All(r => r.StatusCode == HttpStatusCode.OK));
            Check("one rebuild", rig.Rebuilds == 1, rig.Rebuilds.ToString());
        });

        Console.WriteLine("prefixes");
        Check("local: loopback and localhost",
            string.Join(" ", RequestLoop.Prefixes(8407, false)) == "http://127.0.0.1:8407/ http://localhost:8407/");
        Check("shared: every interface", string.Join(" ", RequestLoop.Prefixes(8407, true)) == "http://+:8407/");
        Check("the finder's own prefixes follow the setting",
            string.Join(" ", ModelFinder.Prefixes(true)) == "http://+:8407/"
            && ModelFinder.Prefixes(false)[0] == "http://127.0.0.1:8407/");

        BindTests();

        await Run("catalog: a rebind of the listener during a rebuild keeps it the only one", async rig =>
        {
            rig.RebuildBody = () => { System.Threading.Thread.Sleep(400); File.WriteAllText(rig.Catalog, "{}"); return null; };
            Task<HttpResponseMessage> first = rig.Get("/catalog.json");
            await Task.Delay(100);
            rig.Finder.Stop();
            rig.Finder.Start(new[] { rig.BaseUrl + "/" });
            var second = await rig.Get("/catalog.json");
            await first;
            Check("one rebuild, both answered", rig.Rebuilds == 1 && second.StatusCode == HttpStatusCode.OK, rig.Rebuilds.ToString());
        });

        await Run("status", async rig =>
        {
            var status = await rig.Get("/status.json");
            string text = await status.Content.ReadAsStringAsync();
            Check("status.json is the host's state as JSON", status.StatusCode == HttpStatusCode.OK && text == "{\"reserveGpu0\":true}", text);
            Check("status is not cached", status.Headers.CacheControl != null && status.Headers.CacheControl.NoStore);
        });
    }
}
