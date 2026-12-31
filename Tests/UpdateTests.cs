using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;

internal static class UpdateTests
{
    sealed class Mock(Func<HttpRequestMessage,HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            return Task.FromResult(respond(request));
        }
    }
    sealed class ProgressCounter : IProgress<int>
    {
        public int Last;
        public void Report(int value) => Last = value;
    }

    static string Digest(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
    static object Asset(string name, int id, byte[] data) => new
    {
        name, id, size = data.Length, digest = "sha256:" + Digest(data), state = "uploaded",
        uploader = new { id = 41898282, login = "github-actions[bot]" }
    };
    public static async Task Run(string temp, Action<bool,string> check)
    {
        check(ReleaseFeed.Newer("v1.10.0","1.9.99") && ReleaseFeed.Newer("v2.0.0+build.9","1.99.99") &&
            !ReleaseFeed.Newer("v1.3.0+xyz","1.3.0+abc") && !ReleaseFeed.Newer("v1.2.1","1.3.0"), "stable SemVer ordering");
        check(new[]{"v01.4.0","v3.1.00","v1.4","v1.4.0-RC.1","v1.4.0-test","v2.0.0+","v2.0.0.0"}.All(t =>
            !ReleaseFeed.Newer(t,"1.3.0")), "invalid, RC and test tags ignored");
        var data = "mock package"u8.ToArray();
        const string package = "ConText-v1.4.0-Portable-win-x64.zip";
        var meta = JsonSerializer.SerializeToUtf8Bytes(new { version = "1.4.0", package, size = data.Length, sha256 = Digest(data) });
        string Release(bool draft = false, bool prerelease = false) => JsonSerializer.Serialize(new
        {
            draft, prerelease, tag_name = "v1.4.0", assets = new[]{ Asset("update.json", 1, meta), Asset(package, 2, data) }
        });
        Upgrade? Parse(string json) => ReleaseFeed.ParseRelease(JsonSerializer.Deserialize<JsonElement>(json), "1.3.0");
        check(Parse(Release(true)) == null && Parse(Release(false,true)) == null, "drafts and prereleases skipped");
        try { Parse(Release().Replace("41898282", "123")); check(false, "uploader"); }
        catch (InvalidDataException) { check(true, "unexpected publisher rejected"); }
        bool noAuth = false;
        string mode = "good";
        using var client = new HttpClient(new Mock(r =>
        {
            var uri = r.RequestUri!;
            if (mode == "offline") throw new HttpRequestException();
            if (uri.Host != "api.github.com")
            {
                noAuth = r.Headers.Authorization == null && uri.Host == "release-assets.githubusercontent.com";
                return new(HttpStatusCode.OK) { Content = new ByteArrayContent(mode switch {
                    "corrupt" => new byte[data.Length], "truncated" => data[..3], _ => data }) };
            }
            if (r.Headers.Authorization == null) return new(HttpStatusCode.NotFound);
            if (uri.AbsolutePath.EndsWith("/latest")) return new(HttpStatusCode.OK) { Content = new StringContent(Release()) };
            if (uri.AbsolutePath.EndsWith("/1")) return new(HttpStatusCode.OK) { Content = new ByteArrayContent(meta) };
            return new(HttpStatusCode.Redirect) { Headers = { Location = new Uri(mode == "redirect" ?
                "https://untrusted.invalid/file" : "https://release-assets.githubusercontent.com/file") } };
        }));
        var feed = new ReleaseFeed(client, _ => Task.FromResult<string?>("test-only"));
        var update = await feed.Latest("1.3.0", default) ?? throw new Exception();
        string path = Path.Combine(temp, "payload");
        var progress = new ProgressCounter();
        await feed.Download(update, path, progress, default);
        check(noAuth && File.ReadAllBytes(path).SequenceEqual(data) && progress.Last == 100, "verified download, progress and no token on CDN");
        File.Delete(path);
        foreach (var scenario in new[]{"corrupt","truncated","offline","redirect","cancel"})
        {
            mode = scenario;
            try
            {
                if (mode == "offline") await feed.Latest("1.3.0", default);
                else await feed.Download(update, path, progress, new CancellationToken(mode == "cancel"));
                check(false, mode);
            }
            catch (Exception ex) when (ex is HttpRequestException or InvalidDataException or OperationCanceledException)
            {
                check(!File.Exists(path) && !File.Exists(path + ".part"), "safe failure " + scenario);
            }
        }
        foreach (string file in new[] { "../test.dll", "data/library.db", "config/settings.json", "installed.flag", "CON.dll", "a.dll:stream" })
        {
            using (var zip = ZipFile.Open(path, ZipArchiveMode.Create)) zip.CreateEntry("ConText Portable/" + file);
            try { UpdateFiles.Extract(path, Path.Combine(temp,Guid.NewGuid().ToString()),"1.3.0",default); check(false,file); }
            catch (InvalidDataException) { check(true, "blocked " + file); }
            File.Delete(path);
        }
        Package(temp, null, "1.3.0", check);
    }

    public static void Package(string temp, string? zip, string version, Action<bool,string> check)
    {
        string root = Path.Combine(temp, "testapp");
        void Extract(string dir)
        {
            if (zip != null) { UpdateFiles.Extract(zip,dir,version,default); return; }
            Directory.CreateDirectory(dir);
            string[] files = ["ConText.exe","ConText.dll","ConText.Core.dll","ConText.runtimeconfig.json","ConText.deps.json","README.md",UpdateFiles.Inventory];
            foreach (string name in files) File.WriteAllText(Path.Combine(dir,name),"delivery");
            File.WriteAllLines(Path.Combine(dir,UpdateFiles.Inventory),files);
        }
        Extract(root);
        var files = UpdateFiles.Files(root);
        string readme = Path.Combine(root,"README.md");
        File.WriteAllText(readme, "old");
        var user = new[]{"data/library.db","config/settings.json","sounds/custom.wav","themes/custom.json",
            "backups/library.db","installed.flag","local.dll","logs/debug.log"};
        foreach (var name in user)
        {
            string path = Path.Combine(root,name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "unchanged-"+name);
        }
        foreach (bool ok in new[]{false,true})
        {
            string session = Path.Combine(root, Guid.NewGuid().ToString("N"));
            string src = Path.Combine(session,"incoming");
            Extract(src);
            bool started = false;
            try { UpdateFiles.Install(root,session,() => { started = true; return ok; }); check(ok,"install completed"); }
            catch (IOException) when (!ok) { check(started,"failed launch triggers rollback"); }
            string expected = ok ? src : Path.Combine(session,"backup");
            check(started && File.ReadAllText(Path.Combine(session,"backup","README.md")) == "old" &&
                files.All(name => File.ReadAllBytes(Path.Combine(expected,name)).SequenceEqual(File.ReadAllBytes(Path.Combine(root,name)))) &&
                (ok || File.ReadAllText(readme) == "old"), ok ? "all program files upgraded" : "all program files restored");
            check(user.All(n => File.ReadAllText(Path.Combine(root,n)) == "unchanged-"+n), "all user files preserved");
            Directory.Delete(session,true);
        }
    }
}
