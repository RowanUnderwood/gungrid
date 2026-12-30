using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Godot;

namespace GunGrid.Game;

/// <summary>
/// Sends finished match logs to the developer, for players who turned that on. A list beside the logs remembers what still has
/// to go, so a match played offline goes out at the next start. Nothing here may ever disturb the game.
/// </summary>
public sealed class Share(string folder, string relay)
{
    static readonly System.Net.Http.HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(40) };
    readonly object _gate = new();
    bool _busy;
    string ListFile => Path.Combine(folder, "to-share.txt");

    public bool Possible => relay.Length > 0;
    /// <summary>Shown in the settings.</summary>
    public string News { get; private set; } = "";

    List<string> Waiting() { try { return File.Exists(ListFile) ? [.. File.ReadAllLines(ListFile).Where(l => l.Length > 0).Distinct()] : []; } catch (IOException) { return []; } }

    /// <param name="summary">The .md file of a log that is complete.</param>
    public void Add(string summary)
    {
        if (!Possible) return;
        lock (_gate) try { File.AppendAllText(ListFile, Path.GetFileNameWithoutExtension(summary) + "\n"); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return; }
        Send();
    }

    /// <summary>Forgets what has not been sent, when sharing is turned off.</summary>
    public void Forget() { lock (_gate) try { File.Delete(ListFile); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }

    /// <summary>Tries everything on the list, beside the game.</summary>
    public void Send()
    {
        if (!Possible) return;
        lock (_gate) { if (_busy) return; _busy = true; }
        Task.Run(async () =>
        {
            int sent = 0; var tried = new HashSet<string>();
            try
            {
                while (true)
                {
                    string? name;
                    lock (_gate) { name = Waiting().FirstOrDefault(n => !tried.Contains(n)); if (name == null) { _busy = false; break; } }
                    tried.Add(name);
                    string stem = Path.Combine(folder, name);
                    string reply = File.Exists(stem + ".md") && File.Exists(stem + ".jsonl") ? await Post(name, stem).ConfigureAwait(false) : "refused: gone";
                    if (reply != "ok" && !reply.StartsWith("refused")) { News = "Not sent yet. It is tried again at the next start."; lock (_gate) _busy = false; return; }
                    if (reply == "ok") sent++;
                    lock (_gate) File.WriteAllLines(ListFile, Waiting().Where(n => n != name));
                }
                if (sent > 0) News = sent == 1 ? "The last match was sent. Thank you!" : $"{sent} matches were sent. Thank you!";
            }
            catch (Exception) { lock (_gate) _busy = false; News = "Not sent yet. It is tried again at the next start."; }
        });
    }

    async Task<string> Post(string name, string stem)
    {
        using var packed = new MemoryStream();
        using (var z = new GZipStream(packed, CompressionLevel.Optimal, true)) z.Write(await File.ReadAllBytesAsync(stem + ".jsonl").ConfigureAwait(false));
        string body = JsonSerializer.Serialize(new { format = "gungrid-log-1", name, summary = await File.ReadAllTextAsync(stem + ".md").ConfigureAwait(false), log = Convert.ToBase64String(packed.ToArray()) });
        using var reply = await Http.PostAsync(relay, new System.Net.Http.StringContent(body, Encoding.UTF8, "application/json")).ConfigureAwait(false);
        string text = (await reply.Content.ReadAsStringAsync().ConfigureAwait(false)).Trim();
        return reply.IsSuccessStatusCode && text.Length < 100 ? text : "error";
    }
}
