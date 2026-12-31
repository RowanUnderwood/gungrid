using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace GunGrid.Net;

public enum UpdateState { Idle, Checking, Current, Available, Downloading, Unpacking, Ready, Failed }

/// <summary>
/// Looks for a newer release and puts it in place of the running game. Everything is prepared in the folder .update beside the
/// game and only then swapped by renaming, which Windows allows for running programs too. A failure leaves the game as it was.
/// </summary>
/// <param name="folder">Where the game is.</param>
/// <param name="program">File name of the game in it.</param>
/// <param name="feed">List of releases as GitHub gives it. Another one is for tests only, as is another target.</param>
public sealed class Updater(string folder, string program, string version, string? feed = null, string? target = null) : IDisposable
{
    public const string Page = "https://github.com/RowanUnderwood/gungrid/releases";
    const string Feed = "https://api.github.com/repos/RowanUnderwood/gungrid/releases?per_page=15";
    const long MaxSize = 600_000_000;
    static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    sealed record Release(Version Version, string Name, string Url, long Size, string Hash, string Notes);

    readonly HttpClient _http = Client();
    CancellationTokenSource _stop = new();
    Release? _found;
    string Work => Path.Combine(folder, ".update");

    public UpdateState State { get; private set; }
    /// <summary>What went wrong, for the player.</summary>
    public string Problem { get; private set; } = "";
    public float Progress { get; private set; }
    public string Latest => _found?.Version.ToString() ?? "";
    public int Megabytes => (int)((_found?.Size ?? 0) / 1_000_000);
    public string Notes => _found?.Notes ?? "";
    public bool Busy => State is UpdateState.Checking or UpdateState.Downloading or UpdateState.Unpacking;

    /// <summary>The download made for this computer, or null.</summary>
    public static string? Target => (OperatingSystem.IsWindows(), OperatingSystem.IsLinux(), RuntimeInformation.ProcessArchitecture) switch
    {
        (true, _, Architecture.X64) => "windows-x64", (true, _, Architecture.Arm64) => "windows-arm64", (_, true, Architecture.X64) => "linux-x64", _ => null,
    };

    static HttpClient Client()
    {
        var c = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        c.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("GunGrid", null)); // GitHub wants a name
        return c;
    }

    sealed class Trouble(string text) : Exception(text);

    // ---------------------------------------------------------------- check

    public Task Check() => Run(UpdateState.Checking, async stop =>
    {
        _found = null;
        if ((target ?? Target) is not { } wanted) throw new Trouble("There is no download for this kind of computer.");
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(stop); patience.CancelAfter(Patience);
        using var reply = await _http.GetAsync(feed ?? Feed, patience.Token).ConfigureAwait(false);
        if (reply.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests) throw new Trouble("GitHub wants a pause. Try again in an hour.");
        reply.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await reply.Content.ReadAsStringAsync(patience.Token).ConfigureAwait(false));
        // GitHub's own "latest" leaves out pre-releases, and so far all are.
        var best = json.RootElement.EnumerateArray().Select(r => Read(r, wanted)).OfType<Release>().MaxBy(r => r.Version);
        if (best == null || best.Version <= Parse(version)) return UpdateState.Current;
        _found = best;
        return UpdateState.Available;
    });

    static Version Parse(string s) => Version.TryParse(s.TrimStart('v'), out var v) ? v : new(0, 0);

    Release? Read(JsonElement r, string wanted)
    {
        if (r.GetProperty("draft").GetBoolean() || !Version.TryParse(r.GetProperty("tag_name").GetString()!.TrimStart('v'), out var v)) return null;
        foreach (var a in r.GetProperty("assets").EnumerateArray())
        {
            string name = a.GetProperty("name").GetString()!, url = a.GetProperty("browser_download_url").GetString()!;
            if (!name.EndsWith($"-{wanted}.zip") && !name.EndsWith($"-{wanted}.tar.gz")) continue;
            if (feed == null && !url.StartsWith(Page + "/download/", StringComparison.OrdinalIgnoreCase)) return null;
            string hash = a.TryGetProperty("digest", out var d) && d.GetString() is { } text && text.StartsWith("sha256:") ? text[7..] : "";
            return new(v, name, url, a.GetProperty("size").GetInt64(), hash, News(r.GetProperty("body").GetString() ?? "", Parse(version)));
        }
        return null;
    }

    /// <summary>The points listed under "New in ..." for versions after this one, without markup.</summary>
    public static string News(string body, Version since)
    {
        var lines = new List<string>(); bool take = false;
        foreach (string line in body.Split('\n').Select(l => l.Trim()))
        {
            if (Regex.Match(line, @"^New in ([\d.]+)") is { Success: true } m) take = Parse(m.Groups[1].Value.TrimEnd('.')) > since;
            else if (take && line.StartsWith("- ")) lines.Add(Regex.Replace(line.Replace("*", ""), @"\[([^\]]*)\]\([^)]*\)", "$1"));
        }
        return string.Join("\n", lines);
    }

    // ---------------------------------------------------------------- install

    /// <summary>Downloads, checks, unpacks and swaps. Ready: the new version is in place and can be started.</summary>
    public Task Install() => _found is not { } r ? Task.CompletedTask : Run(UpdateState.Downloading, async stop =>
    {
        Progress = 0;
        if (r.Hash.Length != 64) throw new Trouble("The release has no checksum, so it cannot be checked. Download it by hand.");
        if (r.Size is <= 0 or > MaxSize) throw new Trouble("The download has an unlikely size.");
        try { Clean(); Directory.CreateDirectory(Work); File.WriteAllText(Path.Combine(Work, "try"), ""); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new Trouble("The game may not write to its own folder. Move it to another one, or download the update by hand."); }
        if (Free() < r.Size * 4) throw new Trouble($"Not enough space: {r.Size * 4 / 1_000_000} MB are needed.");

        string pack = Path.Combine(Work, r.Name.EndsWith(".zip") ? "pack.zip" : "pack.tar.gz"), fresh = Path.Combine(Work, "new");
        await Download(r, pack, stop).ConfigureAwait(false);
        State = UpdateState.Unpacking;
        await Task.Run(() =>
        {
            Directory.CreateDirectory(fresh);
            if (pack.EndsWith(".zip")) ZipFile.ExtractToDirectory(pack, fresh);
            else { using var z = new GZipStream(File.OpenRead(pack), CompressionMode.Decompress); TarFile.ExtractToDirectory(z, fresh, false); }
            File.Delete(pack);
            string root = Path.Combine(fresh, "GunGrid");
            if (!File.Exists(Path.Combine(root, program))) throw new Trouble("The download does not contain the game.");
            stop.ThrowIfCancellationRequested();
            Swap(root, folder, Path.Combine(Work, "old"));
        }, CancellationToken.None).ConfigureAwait(false);
        return UpdateState.Ready;
    });

    long Free() { try { return new DriveInfo(Path.GetFullPath(folder)).AvailableFreeSpace; } catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return long.MaxValue; } }

    async Task Download(Release r, string to, CancellationToken stop)
    {
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(stop); patience.CancelAfter(Patience);
        using var reply = await _http.GetAsync(r.Url, HttpCompletionOption.ResponseHeadersRead, patience.Token).ConfigureAwait(false);
        reply.EnsureSuccessStatusCode();
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using var from = await reply.Content.ReadAsStreamAsync(patience.Token).ConfigureAwait(false);
        long done = 0; var part = new byte[1 << 17];
        await using (var file = File.Create(to))
            while (true)
            {
                patience.CancelAfter(Patience); // for each piece, so a slow line is fine and a dead one is not
                int n = await from.ReadAsync(part, patience.Token).ConfigureAwait(false);
                if (n == 0) break;
                if ((done += n) > r.Size) break;
                hash.AppendData(part, 0, n);
                await file.WriteAsync(part.AsMemory(0, n), patience.Token).ConfigureAwait(false);
                Progress = done / (float)r.Size;
            }
        if (done != r.Size || !Convert.ToHexString(hash.GetHashAndReset()).Equals(r.Hash, StringComparison.OrdinalIgnoreCase)) throw new Trouble("The download was damaged on the way. Try again.");
    }

    /// <summary>
    /// Puts the new files in place and the old ones aside. Each file moves on its own, since Windows does not rename folders with
    /// files in use. Folders the release brings are replaced as a whole; anything else, such as logs and settings, stays.
    /// </summary>
    public static void Swap(string fresh, string folder, string old)
    {
        var moved = new List<(string from, string to)>();
        void Move(string from, string to) { Directory.CreateDirectory(Path.GetDirectoryName(to)!); File.Move(from, to); moved.Add((from, to)); }
        try
        {
            foreach (string item in Directory.GetFileSystemEntries(fresh).Order(StringComparer.Ordinal))
            {
                string here = Path.Combine(folder, Path.GetFileName(item));
                foreach (string f in Directory.Exists(here) ? Directory.GetFiles(here, "*", SearchOption.AllDirectories) : File.Exists(here) ? [here] : [])
                    Move(f, Path.Combine(old, Path.GetRelativePath(folder, f)));
            }
            foreach (string f in Directory.GetFiles(fresh, "*", SearchOption.AllDirectories)) Move(f, Path.Combine(folder, Path.GetRelativePath(fresh, f)));
        }
        catch
        {
            for (int i = moved.Count - 1; i >= 0; i--) File.Move(moved[i].to, moved[i].from);
            throw;
        }
    }

    /// <summary>Removes what an update left behind, once the new version runs. The old one may need a moment to end.</summary>
    public void CleanLater() => Task.Run(async () =>
    {
        for (int i = 0; i < 20 && Directory.Exists(Work); i++)
        {
            try { Clean(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { await Task.Delay(1000).ConfigureAwait(false); }
        }
    });

    void Clean() { if (Directory.Exists(Work)) Directory.Delete(Work, true); }

    // ----------------------------------------------------------------

    async Task Run(UpdateState doing, Func<CancellationToken, Task<UpdateState>> work)
    {
        if (Busy || State == UpdateState.Ready) return;
        State = doing; Problem = "";
        _stop.Dispose(); _stop = new();
        try { State = await Task.Run(() => work(_stop.Token)).ConfigureAwait(false); }
        catch (Exception e)
        {
            Problem = e switch
            {
                Trouble => e.Message,
                OperationCanceledException when _stop.IsCancellationRequested => "Stopped.",
                OperationCanceledException or HttpRequestException => "GitHub does not answer. Is this computer online?",
                IOException or UnauthorizedAccessException => "A file could not be written or replaced: " + e.Message,
                _ => "The answer from GitHub could not be used.",
            };
            if (doing == UpdateState.Downloading) try { Clean(); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
            State = UpdateState.Failed;
        }
    }

    /// <summary>Stops a check or download. Once the files are being swapped it runs to its end.</summary>
    public void Cancel() => _stop.Cancel();
    public void Dispose() { _stop.Cancel(); _http.Dispose(); }
}
