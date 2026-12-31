using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using GunGrid.Net;

namespace GunGrid.Net.Tests;

public sealed class UpdaterTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("gungrid-update").FullName;
    readonly HttpListener _web = new();
    readonly string _url;
    string _feed = "[]"; byte[] _pack = []; int _cut;

    public UpdaterTests()
    {
        var free = new TcpListener(IPAddress.Loopback, 0); free.Start(); int port = ((IPEndPoint)free.LocalEndpoint).Port; free.Stop();
        _url = $"http://127.0.0.1:{port}/"; _web.Prefixes.Add(_url); _web.Start();
        _ = Task.Run(async () =>
        {
            while (_web.IsListening)
            {
                HttpListenerContext c; try { c = await _web.GetContextAsync(); } catch { return; }
                var body = c.Request.Url!.AbsolutePath == "/feed" ? System.Text.Encoding.UTF8.GetBytes(_feed) : _pack[..^_cut];
                try { await c.Response.OutputStream.WriteAsync(body); c.Response.Close(); } catch { }
            }
        });
    }
    public void Dispose() { _web.Close(); Directory.Delete(_dir, true); }

    const string Here = "test-x64"; // not every system the tests run on has a download
    static bool Zip => OperatingSystem.IsWindows();
    string Game => Path.Combine(_dir, "game");

    void Write(string path, string text) { Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, text); }

    void Installed()
    {
        Write(Path.Combine(Game, "play"), "old game"); Write(Path.Combine(Game, "data", "a.dll"), "old a"); Write(Path.Combine(Game, "data", "gone.dll"), "old only");
        Write(Path.Combine(Game, "playtests", "x.md"), "log"); Write(Path.Combine(Game, "gungrid-settings.json"), "mine");
    }

    void Pack(string program = "play")
    {
        string at = Path.Combine(_dir, "fresh", "GunGrid");
        Write(Path.Combine(at, program), "new game"); Write(Path.Combine(at, "data", "a.dll"), "new a"); Write(Path.Combine(at, "data", "b.dll"), "new b"); Write(Path.Combine(at, "LICENSE.txt"), "free");
        using var m = new MemoryStream();
        if (Zip) ZipFile.CreateFromDirectory(Path.GetDirectoryName(at)!, m);
        else using (var z = new GZipStream(m, CompressionLevel.Fastest, true)) TarFile.CreateFromDirectory(Path.GetDirectoryName(at)!, z, false);
        _pack = m.ToArray();
    }

    object Release(string tag, bool draft = false, string? digest = null, string? target = null) => new
    {
        tag_name = tag, draft, prerelease = true, body = $"Text\n\nNew in {tag[1..]}:\n- *Big* news, see [here](http://x)\n\nNew in 0.1.0:\n- Old news",
        assets = new[] { new { name = "GunGrid-1-other-x64.zip", size = 1L, digest = "", browser_download_url = _url + "wrong" },
            new { name = $"GunGrid-{tag[1..]}-{target ?? Here}.{(Zip ? "zip" : "tar.gz")}", size = (long)_pack.Length, digest = digest ?? "sha256:" + Convert.ToHexString(SHA256.HashData(_pack)).ToLowerInvariant(), browser_download_url = _url + "pack" } },
    };
    void Offer(params object[] releases) => _feed = JsonSerializer.Serialize(releases);
    Updater New(string version = "0.1.2") => new(Game, "play", version, _url + "feed", Here);
    string Read(params string[] path) => File.ReadAllText(Path.Combine([Game, .. path]));

    void Untouched()
    {
        Assert.Equal(["old game", "old a", "old only", "mine"], new[] { Read("play"), Read("data", "a.dll"), Read("data", "gone.dll"), Read("gungrid-settings.json") });
        Assert.False(File.Exists(Path.Combine(Game, "data", "b.dll"))); Assert.False(Directory.Exists(Path.Combine(Game, ".update")));
    }

    [Fact]
    public async Task FindsTheNewestReleaseForThisComputer()
    {
        Offer(Release("v0.1.9"), Release("v0.1.10"), Release("v0.3.0", draft: true), Release("v0.4.0", target: "beos-x64"), Release("nightly"));
        using var u = New(); await u.Check();
        Assert.Equal((UpdateState.Available, "0.1.10", "- Big news, see here"), (u.State, u.Latest, u.Notes));
        using var same = New("0.1.10"); await same.Check(); Assert.Equal(UpdateState.Current, same.State);
        using var ahead = New("0.2.0"); await ahead.Check(); Assert.Equal(UpdateState.Current, ahead.State);
    }

    [Fact]
    public async Task InstallsAndKeepsLogsAndSettings()
    {
        Installed(); Pack(); Offer(Release("v0.2.0"));
        using var u = New(); await u.Check(); await u.Install();
        Assert.True(u.State == UpdateState.Ready, u.Problem);
        Assert.Equal(["new game", "new a", "new b", "free", "mine", "log"], new[] { Read("play"), Read("data", "a.dll"), Read("data", "b.dll"), Read("LICENSE.txt"), Read("gungrid-settings.json"), Read("playtests", "x.md") });
        Assert.False(File.Exists(Path.Combine(Game, "data", "gone.dll")));
        Assert.Equal("old game", Read(".update", "old", "play")); // kept until the new version runs
        using var next = New("0.2.0"); next.CleanLater();
        for (int i = 0; i < 100 && Directory.Exists(Path.Combine(Game, ".update")); i++) await Task.Delay(50);
        Assert.False(Directory.Exists(Path.Combine(Game, ".update")));
    }

    [Theory]
    [InlineData("damaged")] [InlineData("cut")] [InlineData("no checksum")] [InlineData("another program")] [InlineData("no archive")]
    public async Task ABadDownloadChangesNothing(string how)
    {
        Installed(); Pack(how == "another program" ? "other" : "play");
        if (how == "no archive") _pack = [1, 2, 3, 4, 5, 6, 7, 8];
        Offer(Release("v0.2.0", digest: how == "no checksum" ? "" : null));
        if (how == "damaged") _pack[_pack.Length / 2] ^= 1;
        if (how == "cut") _cut = 20;
        using var u = New(); await u.Check(); await u.Install();
        Assert.Equal(UpdateState.Failed, u.State); Assert.NotEmpty(u.Problem);
        Untouched();
        // It can be tried again.
        if (how != "cut") return;
        _cut = 0; await u.Install(); Assert.Equal(UpdateState.Ready, u.State);
    }

    [Fact]
    public async Task AFailedSwapIsUndone()
    {
        Installed(); Pack(); Offer(Release("v0.2.0"));
        Directory.CreateDirectory(Path.Combine(Game, "data", "b.dll")); // in the way of a new file
        using var u = New(); await u.Check(); await u.Install();
        Assert.Equal(UpdateState.Failed, u.State);
        Directory.Delete(Path.Combine(Game, "data", "b.dll"));
        Untouched();
    }

    [Fact]
    public async Task WithoutAConnectionItSaysSo()
    {
        using var u = new Updater(Game, "play", "0.1.2", "http://127.0.0.1:1/feed", Here); await u.Check();
        Assert.Equal(UpdateState.Failed, u.State); Assert.Contains("online", u.Problem);
        _feed = "<html>"; using var odd = New(); await odd.Check(); Assert.Equal(UpdateState.Failed, odd.State);
    }
}
