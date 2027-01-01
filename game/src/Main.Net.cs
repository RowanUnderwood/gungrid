using System.Runtime.InteropServices;
using Godot;
using GunGrid.Net;
using GunGrid.Sim;
using NVec = System.Numerics.Vector2;

namespace GunGrid.Game;

/// <summary>Matches against another player, and what the log needs to know about this one.</summary>
public sealed partial class Main
{
    public NetMenu Net = null!;
    bool _online; string? _cut;
    /// <summary>The match is against another player.</summary>
    public bool Online => _online;
    /// <summary>The match has ended, by a win or because the connection did.</summary>
    public bool Over => W.Winner >= 0 || _cut != null;

    public static string Version => ProjectSettings.GetSetting("application/config/version").AsString();
    public static string Platform => OnSteamDeck() ? "Steam Deck" : (OperatingSystem.IsWindows() ? "Windows " : OperatingSystem.IsLinux() ? "Linux " : "Other ") + RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant();

    /// <summary>As many ticks as the time asks for and the other side allows.</summary>
    void RunOnline(float dt)
    {
        var s = Net.Session;
        if (_cut == null && W.Winner < 0 && (s == null || s.Stopped != null || s.Phase == Phase.Closed)) Cut(s?.Stopped ?? s?.Reason ?? "Connection lost");
        if (s == null || Over) return;
        _acc += dt * s.Pace;
        for (int n = 0; _acc >= World.Dt && n < 8; n++)
        {
            if (!s.BeginTick(W)) break;
            _acc -= World.Dt;
            Advance();
        }
        _acc = Math.Min(_acc, World.Dt); // nothing to catch up on after a wait
    }

    void Cut(string why)
    {
        _cut = why;
        Pad.Wheel.Close(); Designer.Close(); Plans.Close(); ShopOpen = Paused = false; Cursor = Mode.None;
        _log?.Close(); // the reason came as a note
        Sfx.Play("error");
    }

    /// <summary>Called by the session: the same notes at the same tick on both sides.</summary>
    public void Noted(MatchNote n)
    {
        _log?.Note(n);
        if (n.Kind == NoteKind.Pause) Hud.Say($"{Names[n.Team]} paused the match");
        if (n.Kind == NoteKind.Resume) Hud.Say($"{Names[n.Team]} resumed the match");
    }

    public void PauseMatch(bool? on = null)
    {
        if (!_online || Over || Net.Session is not { } s) return;
        bool stop = on ?? s.PausedBy < 0;
        if (stop && s.PausesLeft(Me) <= 0) { Hud.Say("You have no pauses left"); return; }
        s.Pause(stop);
    }

    public void ToLobby() { CloseMatch(); Net.ShowSession(); }

    void NetState(Ui ui)
    {
        if (Net.Session is not { } s) return;
        string? text = s.PausedBy >= 0 ? $"PAUSED BY {(s.PausedBy == Me ? "YOU" : Names[s.PausedBy].ToUpperInvariant())}"
            : s.Silence > Session.WarnAfter ? $"No answer from {Slow()}. {(s.IsHost && Many ? "The AI takes over" : "Giving up")} in {Math.Max(0, Session.LostAfter - s.Silence):0} s" : s.Waits ? $"Waiting for {Slow()}" : null;
        string Slow() => s.WaitsFor is >= 0 and var who ? Names[who] : Many && s.Silence < 1 ? "another player" : Names[0]; // the host has the first seat
        int ms = (int)(s.Ping * 1000);
        ui.Text(ui.Size.X - 60, 16, $"{ms,4} ms", ms > 200 ? Pal.LRed : ms > 100 ? Pal.Yellow : Pal.Dark);
        if (text == null) return;
        float w = Math.Max(text.Length * 6 + 16, 120), x = ui.Size.X / 2 - w / 2; bool held = s.PausedBy >= 0 && !Paused && !Designer.IsOpen;
        ui.Panel(new(x, 16, w, held ? 36 : 16), Pal.Yellow); ui.Text(ui.Size.X / 2 - text.Length * 3, 20, text, Pal.Yellow);
        if (held && ui.Button(new(ui.Size.X / 2 - 40, 32, 80, 16), "GO ON", tip: "Anybody can go on (P)")) PauseMatch(false);
    }

    // ---------------------------------------------------------------- for the log

    void Note(NoteKind kind, double value = 0, string? text = null)
    {
        if (_online) Net.Session?.Note(kind, (float)value, text);
        else _log?.Note(new(kind, Me, (float)value, text));
    }

    /// <summary>Notices changes of the control scheme, and time spent in the designer and, against the AI, paused.</summary>
    void TakeNotes(float dt)
    {
        if (Over) return;
        if (Pad.Scheme != _scheme) Note(NoteKind.Controls, text: _scheme = Pad.Scheme);
        if (Designer.IsOpen) _designing += dt; else if (_designing > 0) { Note(NoteKind.Designer, _designing); _designing = 0; }
        if (_online) return;
        if (Paused && !Designer.IsOpen) { if (_pausing == 0) Note(NoteKind.Pause); _pausing += dt; }
        else if (_pausing > 0) { Note(NoteKind.Resume, _pausing); _pausing = 0; }
    }

    void EndLog()
    {
        if (_log == null) return;
        if (!_online)
        {
            if (_designing > 0) Note(NoteKind.Designer, _designing);
            if (_pausing > 0) Note(NoteKind.Resume, _pausing);
        }
        _designing = _pausing = 0;
        _log.Close();
        if (_shareData && W.Seconds >= 30 && _log is { Failure: null, SummaryPath: { } done }) Sharing.Add(done);
        _log = null;
    }

    // ---------------------------------------------------------------- sharing the logs

    public Share Sharing = null!;
    bool _shareData, _dataOpen;

    void DataScreen(Ui ui)
    {
        float cx = ui.Size.X / 2, l = cx - 158;
        ui.Panel(new(cx - 170, 112, 340, 222)); ui.Text(l, 120, "PLAY DATA", Pal.LCyan);
        ui.Text(l, 134, "Every match is saved as a log. Logs show the\ndeveloper what works and what does not.", Pal.White);
        ui.Text(l, 158, "A log holds: every order, results, the names entered,\nsystem type, controls, ping and game version. Against\nother players that includes their name and orders.", Pal.Grey);
        bool can = Sharing.Possible;
        if (ui.Button(new(l, 192, 316, 18), can ? $"SHARE PLAY DATA: {(_shareData ? "ON" : "OFF")}" : "SHARE PLAY DATA: NOT AVAILABLE YET", can, on: can && _shareData, tip: can ? "Mails the log of each match to the developer when it ends" : "This version has no address to send to. You can send logs yourself."))
        {
            _shareData = !_shareData; SaveSettings();
            if (!_shareData) Sharing.Forget();
        }
        ui.Text(l, 214, can ? _shareData ? "Each match from now on is sent when it ends." : "Nothing is sent." : "", Pal.Grey); ui.Text(l, 224, Sharing.News, Pal.LGreen);
        ui.Text(l, 240, "To send logs yourself: attach the newest .md and\n.jsonl files from this folder to a mail or message.", Pal.White);
        string folder = LogFolder();
        ui.Text(l, 262, folder.Length > 52 ? "..." + folder[^49..] : folder, Pal.Grey);
        if (ui.Button(new(l, 276, 150, 18), "OPEN LOG FOLDER")) { try { Directory.CreateDirectory(folder); OS.ShellOpen(folder); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
        if (ui.Button(new(cx - 40, 308, 80, 18), "BACK")) _dataOpen = false;
    }

    /// <summary>--scene=share --relay=http://127.0.0.1:PORT --logs=FOLDER: plays a short match and shares it. tools/share/test.py checks the rest.</summary>
    IEnumerator<int> ShareTest()
    {
        _shareData = true;
        _args["log"] = "1";
        for (int match = 0; match < 2; match++)
        {
            Seed++; Start(false); for (int i = 0; i < 40 * World.TicksPerSecond; i++) Advance();
            Leave(); yield return 0;
        }
        ulong end = Time.GetTicksMsec() + 15000;
        while (Sharing.News == "" && Time.GetTicksMsec() < end) yield return 0;
        for (int i = 0; i < 100; i++) yield return 0;
        GD.Print("news: " + Sharing.News);
        GetTree().Quit();
    }

    // ---------------------------------------------------------------- test: copies of the game, --role=host, guest, guest2, guest3 with --players=2 to 4

    IEnumerator<int> NetTest()
    {
        string role = _args["role"]; bool host = role == "host"; int bad = 0, players = int.Parse(_args.GetValueOrDefault("players", "2"));
        int place = Array.IndexOf(["host", "guest", "guest2", "guest3"], role); string[] names = ["Ann", "Bob", "Cat", "Dan"]; bool first = role == "guest"; // some checks need only one guest
        void Check(string what, bool ok) { GD.Print($"{(ok ? "ok  " : "FAIL")} {_args["role"]}: {what}"); if (!ok) bad++; }
        IEnumerable<int> Tap(JoyButton b) { Joy(b, true); yield return 0; Joy(b, false); yield return 0; }
        IEnumerable<int> Until(Func<bool> done, double seconds = 20) { ulong end = Time.GetTicksMsec() + (ulong)(seconds * 1000); while (!done() && Time.GetTicksMsec() < end) yield return 0; }
        // With the controller's own events: point at a button by its label and press A.
        IEnumerable<int> Push(string label)
        {
            foreach (var _ in Until(() => Ui.Find(label) != null, 5)) yield return 0;
            if (Ui.Find(label) is not { } at) { Check("there is a button " + label, false); yield break; }
            Pad.MoveTo(at); yield return 0;
            foreach (var _ in Tap(JoyButton.A)) yield return 0;
        }
        void Snap(string name) { if (_args.TryGetValue("shots", out var dir) && DisplayServer.GetName() != "headless") GetViewport().GetTexture().GetImage().SavePng(Path.Combine(dir, $"net-{_args["role"]}-{name}.png")); }

        Net.Port = int.Parse(_args["port"]); Net.Name = names[place];
        if (!host) { Pad.Feed(new InputEventJoypadButton { Device = Pad.TestDevice, ButtonIndex = JoyButton.DpadUp, Pressed = true }); Pad.Feed(new InputEventJoypadButton { Device = Pad.TestDevice, ButtonIndex = JoyButton.DpadUp }); }
        yield return 0; Snap("menu");
        foreach (var _ in Push("MULTIPLAYER")) yield return 0;
        yield return 0; Snap("choose");
        if (host)
        {
            foreach (var _ in Push("HOST A GAME")) yield return 0;
            yield return 0; Check("waits for a player", Net.Session is { Phase: Phase.Lobby, Lobby.Humans: 1 }); Snap("waiting");
            // A window that opens on top can move the pointer in between, so try again if need be.
            for (int k = 0; k < 5 && players > 2 && Net.Session?.Lobby?.Seats.Length != 4; k++) { foreach (var _ in Push("2 V 2")) yield return 0; yield return 0; }
            if (_args.TryGetValue("router", out var tell)) // the guest reads the address from this file
            {
                foreach (var _ in Push("HOW TO JOIN")) yield return 0;
                foreach (var _ in Push("OPEN THE PORT FOR ME")) yield return 0;
                foreach (var _ in Until(() => Net.OutsideAddress != null || Net.RouterRefused)) yield return 0;
                Check("the router opens the port", Net.OutsideAddress != null);
                if (Net.OutsideAddress == null) { Finish(); yield break; }
                File.WriteAllText(tell + ".new", Net.OutsideAddress); File.Move(tell + ".new", tell, true);
                foreach (var _ in Push("BACK")) yield return 0;
                foreach (var _ in Until(() => Net.Session?.Lobby?.Humans == players, 60)) yield return 0;
            }
        }
        else
        {
            foreach (var _ in Push("JOIN A GAME")) yield return 0;
            Net.Address = ""; string to = _args.GetValueOrDefault("address", $"127.0.0.1:{_args["port"]}");
            foreach (char c in to) foreach (var _ in Push(c.ToString())) yield return 0;
            Check("the controller types an address", Net.Address == to); Snap("join");
            foreach (var _ in Push("JOIN")) yield return 0;
        }
        foreach (var _ in Until(() => Net.Session?.Lobby?.Humans == players, 40)) yield return 0;
        Check("everybody is in the lobby", Net.Session?.Lobby?.Humans == players); yield return 0;
        if (host && players == 3) { foreach (var _ in Push("OPEN")) yield return 0; yield return 0; Check("the AI takes the last seat", Net.Session!.Lobby!.Seats[3].Kind == SeatKind.Ai); }
        if (!host) foreach (var _ in Until(() => Net.Session?.Lobby?.Missing == null)) yield return 0; // a change would take the READY back
        // Before READY, since the lobby stays open for as long as somebody is not.
        if (first) { foreach (var _ in Tap(JoyButton.LeftStick)) yield return 0; Axis(JoyAxis.LeftY, -1); yield return 0; Axis(JoyAxis.LeftY, 0); yield return 0; Snap("wheel"); foreach (var _ in Tap(JoyButton.A)) yield return 0; }
        foreach (var _ in Until(() => Chat.Heard("Bob: GOOD LUCK"))) yield return 0;
        Check("a quick message reaches the lobby", Chat.Heard("Bob: GOOD LUCK") && !Pad.Wheel.IsOpen);
        Snap("lobby");
        foreach (var _ in Push("READY")) yield return 0;
        foreach (var _ in Until(() => Playing && W.Tick > 60)) yield return 0;
        Check("the match runs", Playing && Online && My.Human && W.Teams.Length == (players > 2 ? 4 : 2) && Names[Me] == names[place]);
        if (!Playing) { Finish(); yield break; }
        var me = W.Entities.First(e => e.Id == My.BaseId);
        Check("own base is in view and colours are right", new Rect2(Vector2.Zero, Ui.Size).HasPoint(View!.ScreenOf(me)) && (players > 2 ? W.Teams.Select(t => Pal.Team(t.Index)).SequenceEqual([Pal.LCyan, Pal.LRed, Pal.Yellow, Pal.LGreen]) : Pal.Team(Me) == Pal.LCyan && Pal.Team(1 - Me) == Pal.LRed)); Snap("match");

        // Orders through the interface, then the AI plays on for both.
        int workers() => W.Entities.Count(e => e.Kind == Kind.Worker && e.Team == Me);
        int before = workers();
        Send(new() { Type = CommandType.TrainWorker });
        // Everybody's workers, or a pause by the host would come before a guest's is ready.
        foreach (var _ in Until(() => W.Teams.All(t => !t.Human || W.Entities.Count(e => e.Kind == Kind.Worker && e.Team == t.Index) >= 6))) yield return 0;
        Check("an order is carried out", workers() > before);
        IEnumerable<int> Write(string text, bool all)
        {
            void Key1(Key k, int unicode = 0, bool shift = false) { Input.ParseInputEvent(new InputEventKey { Device = Pad.TestDevice, Keycode = k, PhysicalKeycode = k, Unicode = unicode, ShiftPressed = shift, Pressed = true }); Input.ParseInputEvent(new InputEventKey { Device = Pad.TestDevice, Keycode = k, PhysicalKeycode = k }); }
            Key1(Key.Enter, shift: all); yield return 0;
            foreach (char c in text) Key1((Key)char.ToUpperInvariant(c), c);
            yield return 0; Snap("typing"); Key1(Key.Enter); yield return 0;
        }
        if (first)
        {
            if (players > 2) foreach (var _ in Write("gap for us", false)) yield return 0;
            foreach (var _ in Write("hello bags", true)) yield return 0;
        }
        foreach (var _ in Until(() => Chat.Heard("[ALL] Bob: hello bags"))) yield return 0;
        yield return 0; Snap("chat");
        Check("typed messages reach those they are for", Chat.Heard("[ALL] Bob: hello bags") && Chat.Heard("[TEAM] Bob: gap for us") == (players > 2 && W.Allied(Me, 1)) && !Designer.IsOpen && !ShopOpen);
        if (host)
        {
            Press(Key.P); foreach (var _ in Until(() => Net.Session!.PausedBy == 0)) yield return 0;
            int at = W.Tick; for (int i = 0; i < 12; i++) yield return 0;
            Check("P pauses", W.Tick == at && Net.Session!.PausedBy == 0); Snap("paused");
            foreach (var _ in Until(() => Net.Session!.PausedBy < 0)) yield return 0;
            Check("the guest resumes", Net.Session!.PausedBy < 0);
        }
        else
        {
            foreach (var _ in Until(() => Net.Session!.PausedBy == 0)) yield return 0;
            for (int i = 0; i < 30; i++) yield return 0;
            Snap("paused");
            if (first) foreach (var _ in Push("GO ON")) yield return 0;
            foreach (var _ in Until(() => Net.Session!.PausedBy < 0)) yield return 0;
            Check("GO ON resumes", Net.Session!.PausedBy < 0);
            foreach (var _ in Tap(JoyButton.Start)) yield return 0;
            int at = W.Tick; for (int i = 0; i < 12; i++) yield return 0;
            Check("the menu does not stop the match", Paused && W.Tick > at); Snap("ingame");
            foreach (var _ in Tap(JoyButton.B)) yield return 0;
            Check("B closes it", !Paused);
            Press(Key.F2); yield return 0; // back to the keyboard, which the log must show
        }
        var bot = new Bot(W, Me, W.Options.Seed) { Divert = c => Net.Session?.Submit(c) }; int seen = W.Tick;
        float until = W.Seconds + float.Parse(_args.GetValueOrDefault("seconds", "30")) + (host ? 3 : 0); // the host ends it, after the guest has looked
        foreach (var _ in Until(() => { if (W.Tick != seen) { seen = W.Tick; bot.Step(); } return W.Seconds > until || Over; }, 3600)) yield return 0;
        Check("still in step after a while", !Over); Snap("later");
        if (host) Send(new() { Type = CommandType.Surrender });
        if (players > 2 && first)
        {
            foreach (var _ in Until(() => W.Teams[0].GaveUp)) yield return 0;
            for (int i = 0; i < 30; i++) yield return 0;
            Check("one surrender does not end a team's match", W.Teams[0].GaveUp && !Over); Send(new() { Type = CommandType.Surrender });
        }
        foreach (var _ in Until(() => Over)) yield return 0;
        yield return 0; Check("surrender ends it for all", W.Winner == 1 && _cut == null); Snap("end");
        GD.Print($"result {_args["role"]} tick {W.Tick} hash {W.Hash():x16} log {_log?.SummaryPath}");
        foreach (var _ in Push("AGAIN")) yield return 0;
        foreach (var _ in Push("READY")) yield return 0;
        foreach (var _ in Until(() => Playing && W.Tick > 60 && W.Winner < 0)) yield return 0;
        Check("another match starts", Playing && W.Winner < 0);
        if (first) { Paused = true; yield return 0; foreach (var _ in Push("LEAVE")) yield return 0; Check("leaving goes to the menu", !Playing); }
        else if (players == 2) { foreach (var _ in Until(() => Over)) yield return 0; Check("the host hears of it", _cut == "Bob left"); yield return 0; Snap("cut"); foreach (var _ in Push("AGAIN")) yield return 0; yield return 0; Check("and waits for the next player", !Playing && Net.Session is { Phase: Phase.Lobby, Lobby.Humans: 1 }); }
        else
        {
            foreach (var _ in Until(() => !W.Teams[1].Human)) yield return 0;
            int at = W.Tick; foreach (var _ in Until(() => W.Tick > at + 120)) yield return 0;
            Check("the AI goes on for a guest who left", !W.Teams[1].Human && W.Tick > at + 120 && !Over); Snap("left");
            if (!host) { foreach (var _ in Until(() => Over)) yield return 0; Check("the host's leaving ends it", _cut == "Ann left"); }
            else for (int i = 0; i < 60; i++) yield return 0;
        }
        Finish();
        void Finish() { GD.Print(bad == 0 ? $"NET TEST PASSED ({role})" : $"NET TEST FAILED ({role}): {bad}"); Net.Leave(true); EndLog(); GetTree().Quit(); }
    }

    /// <summary>--scene=update --feed=ADDRESS: updates through the menu and restarts as --scene=updated. tools/updatetest.py checks the outcome.</summary>
    IEnumerator<int> UpdateTest(bool after)
    {
        if (after)
        {
            Updates.Started();
            string left = Path.Combine(Path.GetDirectoryName(UpdateMenu.Program)!, ".update");
            for (ulong end = Time.GetTicksMsec() + 20000; Directory.Exists(left) && Time.GetTicksMsec() < end;) yield return 0;
            File.WriteAllText(_args["out"], $"restarted {Version}, {(Directory.Exists(left) ? "old files left" : "clean")}");
            GetTree().Quit(); yield break;
        }
        yield return 0; yield return 0;
        foreach (var _ in Press("CHECK FOR UPDATES")) yield return 0;
        while (Updates.Updater.Busy) yield return 0;
        yield return 0; yield return 0;
        if (Updates.Updater.State == GunGrid.Net.UpdateState.Available) foreach (var _ in Press("UPDATE AND RESTART")) yield return 0;
        while (Updates.Updater.Busy) yield return 0;
        // When it is in place, Step starts the new version and ends this one.
        if (Updates.Updater.State != GunGrid.Net.UpdateState.Ready) { File.WriteAllText(_args["out"], $"{Updates.Updater.State}: {Updates.Updater.Problem}"); GetTree().Quit(); }
        while (true) yield return 0;

        IEnumerable<int> Press(string label)
        {
            if (Ui.Find(label) is not { } at) yield break;
            Ui.Feed(new InputEventMouseMotion { Position = at }); yield return 0;
            Ui.Feed(new InputEventMouseButton { Position = at, ButtonIndex = MouseButton.Left, Pressed = true }); Ui.Feed(new InputEventMouseButton { Position = at, ButtonIndex = MouseButton.Left }); yield return 0; yield return 0;
        }
    }
}
