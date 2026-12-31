using System.Net.Sockets;
using Godot;
using GunGrid.Net;

namespace GunGrid.Game;

/// <summary>The multiplayer screens: host, join, lobby. Owns the connection.</summary>
public sealed class NetMenu(Main m)
{
    enum Page { None, Choose, Join, Name, Port, Lobby, Invite }

    Page _page;
    public bool IsOpen => _page != Page.None;
    /// <summary>The screens of a multiplayer lobby.</summary>
    public bool InLobby => _page is Page.Lobby or Page.Invite && !_alone;
    public Session? Session { get; private set; }
    /// <summary>What players type in; kept in the settings. The address may stay empty.</summary>
    public string Name = "", Address = "";
    public int Port = Session.DefaultPort;

    string _portText = "", _news = "";
    Lan.Beacon? _beacon;
    Task<List<Found>>? _scan; List<Found> _found = []; bool _scanned;
    List<string> _mine = [];
    Task<(bool open, string news, Upnp? router)>? _router; Upnp? _gateway; Task? _closing; string _routerNews = ""; bool _routerOpen; int _routerPort;

    /// <summary>The setup of matches against the AI alone. It stays as it was for the next one.</summary>
    Lobby? _solo;
    bool _alone; // that one is open

    public static string Trim(string? s, int max) => new([.. (s ?? "").Where(c => c is >= ' ' and <= '~').Take(max)]);
    Player Self => new(Name.Trim().Length > 0 ? Name : "Player", Main.Version, Main.Platform);

    public void Open() { _page = Page.Choose; _news = ""; _alone = false; }
    public void OpenSolo()
    {
        if (_solo == null) { _solo = new Lobby(Self, true); _solo.Use(Lobby.Preset.Teams); }
        _solo.Rename(Self);
        _alone = true; _news = ""; _page = Page.Lobby;
    }
    /// <summary>For tests: sides such as 0011.</summary>
    public void StartSolo(string sides)
    {
        _solo!.Use(Lobby.Preset.FreeForAll);
        for (int i = 0; i < 4; i++) if (i >= sides.Length) _solo.NextKind(i); else while (_solo.Seats[i].Side != sides[i] - '0') _solo.NextSide(i);
        StartSolo();
    }
    void StartSolo() { _page = Page.None; m.Start(false, _solo!.Make(m.Seed, DateTime.Now, "")); }
    /// <summary>For pictures.</summary>
    public void Show(string page) { Open(); if (page == "join") Join(); if (page is "host" or "invite") { Host(); Session!.Change(l => { l.Use(Lobby.Preset.AgainstAi); l.NextDamage(0); }); } if (page == "invite") Invite(); if (page == "solo") OpenSolo(); }
    /// <summary>After a match: the lobby, or what is left of it.</summary>
    public void ShowSession()
    {
        _page = Page.Lobby; _alone = false;
        if (Session is not { Phase: not Phase.Closed }) { string why = Session?.Reason ?? ""; Leave(); Open(); _news = why; }
    }

    /// <param name="quitting">The program ends: wait for the router, which otherwise keeps the port open.</param>
    public void Leave(bool quitting = false)
    {
        _beacon?.Dispose(); _beacon = null;
        Session?.Dispose(); Session = null; m.Chat.Clear();
        CloseRouter(quitting);
        _page = Page.None;
    }

    public void Back()
    {
        switch (_page)
        {
            case Page.Choose: _page = Page.None; break;
            case Page.Lobby when _alone: _page = Page.None; break;
            case Page.Lobby: Leave(); Open(); break;
            case Page.Invite: _page = Page.Lobby; break;
            case Page.Port when Session != null: _page = Page.Invite; break;
            default: Open(); break;
        }
    }

    // ---------------------------------------------------------------- connection

    void Host()
    {
        Session?.Dispose(); Session = null; _beacon?.Dispose(); _beacon = null; _news = _routerNews = "";
        CloseRouter();
        try { Watch(Session.Host(Self, Port)); }
        catch (SocketException) { _news = $"Port {Port} is in use. Choose another one."; _portText = Port.ToString(); _page = Page.Port; return; }
        _mine = Lan.Mine();
        var (name, port) = (Self.Name.Length > 0 ? Self.Name : "Player", Port);
        _beacon = new Lan.Beacon(() => new(name, Main.Version, Sim.MatchLog.Rules, port, Session is { Phase: Phase.Lobby, Lobby: { } l } && l.Seats.Any(x => x.Kind == SeatKind.Open), Session?.Lobby?.Taken ?? 0, Session?.Lobby?.Seats.Length ?? 0));
        _page = Page.Lobby;
    }

    void Join() { _page = Page.Join; _news = ""; Scan(); }
    void Scan() { if (_scan == null) _scan = Task.Run(() => Lan.Scan()); }

    void Connect(string address)
    {
        if (address.Trim().Length == 0) { _news = "Enter the address of the host first"; return; }
        m.SaveSettings();
        _news = "";
        Watch(Session.Join(Self, address));
        _page = Page.Lobby;
    }

    void Watch(Session s) { Session?.Dispose(); Session = s; s.Noted += m.Noted; s.Said += m.Chat.Hear; m.Chat.Clear(); }

    /// <summary>Every frame, in the menus and during a match.</summary>
    public void Process()
    {
        if (_scan is { IsCompleted: true }) { _found = _scan.IsCompletedSuccessfully ? _scan.Result : []; _scan = null; _scanned = true; }
        if (_router is { IsCompleted: true }) { (_routerOpen, _routerNews, _gateway) = _router.IsCompletedSuccessfully ? _router.Result : (false, "The router did not answer. See the README for doing it by hand.", null); _router = null; }
        if (Session == null) return;
        Session.Poll();
        if (Session.TakeStart() is { } start)
        {
            _page = Page.None;
            m.HelpOpen = false;
            m.Start(false, start, true);
            m.Chat.Begin(start, Session.Lobby!);
        }
        else if (Session.Phase == Phase.Closed && !m.Playing && _page is Page.Lobby or Page.Invite && !_alone) { string why = Session.Reason ?? "Connection lost"; bool joined = !Session.IsHost; Leave(); if (joined) _page = Page.Join; else Open(); _news = why; }
    }

    // ---------------------------------------------------------------- the router

    /// <summary>Asks the router to forward the port (UPnP). Many allow it; it takes a few seconds, so it runs beside the game.</summary>
    void OpenRouter()
    {
        int port = _routerPort = Port;
        _routerNews = "Asking the router...";
        _router = Task.Run<(bool, string, Upnp?)>(() =>
        {
            const string byHand = " Forward the port by hand, see the README.";
            var u = new Upnp();
            if (u.Discover(2500) != (int)Upnp.UpnpResult.Success || u.GetGateway() is not { } g || !g.IsValidGateway()) return (false, "The router does not offer this." + byHand, null);
            string outside = u.QueryExternalAddress();
            if (System.Net.IPAddress.TryParse(outside, out var ip) && Lan.IsLocal(ip)) return (false, "Your provider shares one address between customers, so nobody can reach you. Let the other player host.", null);
            if (u.AddPortMapping(port, 0, "GunGrid", "TCP") != (int)Upnp.UpnpResult.Success) return (false, "The router refused." + byHand, null);
            return (true, outside.Length > 0 ? $"Port open. Give this address: {outside}{(port == Session.DefaultPort ? "" : $":{port}")}" : "Port open. Look up your internet address and pass it on.", u);
        });
    }

    /// <summary>For the test: the address from the router's answer, or null while there is none.</summary>
    public string? OutsideAddress => _routerOpen && _routerNews.Split("address: ") is [_, var a] ? a : null;
    public bool RouterRefused => _router == null && !_routerOpen && _routerNews.Length > 0;

    /// <summary>Uses the router found when the port was opened. Searching again takes seconds, and the program ended before that was done.</summary>
    void CloseRouter(bool wait = false)
    {
        int port = _routerPort;
        if (_router is { } asking) { _router = null; _closing = asking.ContinueWith(t => { if (t.IsCompletedSuccessfully) t.Result.router?.DeletePortMapping(port, "TCP"); }); } // left while it was still asking
        else if (_routerOpen && _gateway is { } g) { _routerOpen = false; _gateway = null; _closing = Task.Run(() => g.DeletePortMapping(port, "TCP")); }
        if (wait) _closing?.Wait(8000); // also when it was started just before
    }

    // ---------------------------------------------------------------- typing

    ref string Field { get { if (_page == Page.Name) return ref Name; if (_page == Page.Port) return ref _portText; return ref Address; } }
    int Limit => _page switch { Page.Name => 12, Page.Port => 5, _ => 40 };
    bool Typing => _page is Page.Name or Page.Port or Page.Join;

    void Type(string s) { ref string f = ref Field; f = Trim(f + new string([.. s.Where(c => _page != Page.Port || char.IsAsciiDigit(c))]), Limit); }
    void Erase() { ref string f = ref Field; if (f.Length > 0) f = f[..^1]; }

    public void OnKey(InputEventKey k)
    {
        if (!IsOpen) return;
        if (k.Keycode == Key.Escape) { if (!k.Echo) Back(); return; }
        if (!Typing) return;
        if (k.Keycode == Key.V && k.CtrlPressed) Type(DisplayServer.ClipboardGet().Trim());
        else if (k.Keycode == Key.Backspace) Erase();
        else if (k.Keycode is Key.Enter or Key.KpEnter) { if (!k.Echo) Enter(); }
        else if (k.Unicode is >= 32 and < 127 && !k.CtrlPressed) Type(((char)k.Unicode).ToString());
    }

    void Enter()
    {
        switch (_page)
        {
            case Page.Name: Name = Name.Trim(); m.SaveSettings(); Open(); break;
            case Page.Join: Connect(Address); break;
            case Page.Port:
                if (!int.TryParse(_portText, out int p) || p is < 1024 or > 65535) { _news = "A port is a number from 1024 to 65535"; break; }
                Port = p; m.SaveSettings(); Host();
                break;
        }
    }

    /// <summary>Keys to click, mainly for controllers.</summary>
    void Keys(Ui ui, float x, float y, params string[] rows)
    {
        foreach (var row in rows)
        {
            for (int i = 0; i < row.Length; i++) if (ui.Button(new(x + i * 19, y, 18, 16), row[i].ToString())) Type(row[i].ToString());
            y += 17;
        }
        if (ui.Button(new(x, y, 56, 16), "DELETE")) Erase();
    }

    // ---------------------------------------------------------------- screens

    void Box(Ui ui, float x, float y, float w, string text)
    {
        ui.Fill(new(x, y, w, 16), Pal.Black); ui.Box(new(x, y, w, 16), Pal.LCyan);
        ui.Text(x + 5, y + 5, text[Math.Max(0, text.Length - (int)(w - 16) / 6)..] + (Time.GetTicksMsec() / 400 % 2 == 0 ? "_" : ""), Pal.White);
    }

    public void Draw(Ui ui)
    {
        float cx = ui.Size.X / 2, l = cx - 158;
        ui.Panel(new(cx - 170, 112, 340, 222));
        switch (_page)
        {
            case Page.Choose:
                ui.Text(l, 120, "MULTIPLAYER, two to four players", Pal.LCyan);
                ui.Text(l, 141, $"Your name: {(Name.Length > 0 ? Name : "Player")}", Pal.White);
                if (ui.Button(new(cx + 88, 136, 70, 16), "CHANGE")) _page = Page.Name;
                if (ui.Button(new(cx - 80, 164, 160, 22), "HOST A GAME", colour: Pal.LCyan)) Host();
                if (ui.Button(new(cx - 80, 192, 160, 22), "JOIN A GAME", colour: Pal.LCyan)) Join();
                ui.Text(l, 226, "One of you hosts, the others join. Teams, free-for-all\nor together against the AI. Controllers can play\nagainst mouse and keyboard. There is no slow-mo.\n\nEvery computer saves the match log: names, systems,\ncontrols and every order.", Pal.Grey);
                News(ui, 288);
                if (ui.Button(new(cx - 40, 308, 80, 18), "BACK")) Back();
                break;
            case Page.Name:
                ui.Text(l, 120, "YOUR NAME", Pal.LCyan); Box(ui, l, 134, 120, Name);
                Keys(ui, l, 160, "ABCDEFGHIJKLM", "NOPQRSTUVWXYZ", "0123456789-_ ");
                if (ui.Button(new(cx - 40, 308, 80, 18), "OK")) Enter();
                break;
            case Page.Port:
                ui.Text(l, 120, "PORT FOR HOSTING", Pal.LCyan); Box(ui, l, 134, 70, _portText);
                Keys(ui, l, 160, "0123456789");
                ui.Text(l, 210, $"The usual one is {Session.DefaultPort}. With another one the guest\nmust add it to the address, as in 192.168.0.12:7790.", Pal.Grey);
                News(ui, 240);
                if (ui.Button(new(cx - 85, 308, 80, 18), "OK")) Enter();
                else if (ui.Button(new(cx + 5, 308, 80, 18), "BACK")) Back();
                break;
            case Page.Join: DrawJoin(ui, cx, l); break;
            case Page.Lobby: DrawLobby(ui, cx); break;
            case Page.Invite: DrawInvite(ui, cx, l); break;
        }
    }

    void News(Ui ui, float y) { if (_news.Length > 0) ui.Text(ui.Size.X / 2 - 158, y, Ui.Wrap(_news, 53), Pal.Yellow); }

    void DrawJoin(Ui ui, float cx, float l)
    {
        ui.Text(l, 120, "GAMES ON YOUR NETWORK", Pal.LCyan);
        if (ui.Button(new(cx + 88, 116, 70, 16), _scan != null ? "..." : "SCAN", _scan == null)) Scan();
        if (_found.Count == 0) ui.Text(l, 140, _scan != null ? "Looking..." : _scanned ? "None found. Enter the address the host sees." : "", Pal.Grey);
        float y = 135;
        foreach (var f in _found.Take(3))
        {
            bool fits = f.Fits(Main.Version);
            if (ui.Button(new(l, y, 316, 15), $"{f.Name,-12}  {f.Address,-21} {(!fits ? "version " + Trim(f.Version, 8) : f.Open ? $"{f.Taken} of {f.Seats}" : "full")}", fits && f.Open, tip: fits ? null : "All players need the same version")) { Connect(f.Address); return; }
            y += 17;
        }
        ui.Text(l, 192, "OR ENTER AN ADDRESS (Ctrl+V pastes)", Pal.LCyan);
        Box(ui, l, 204, 240, Address);
        if (ui.Button(new(cx + 88, 204, 70, 16), "JOIN", colour: Pal.LCyan)) { Enter(); return; }
        Keys(ui, l, 225, "0123456789.:");
        ui.Text(l + 64, 247, "Over the internet: the host's internet\naddress.", Pal.Grey);
        News(ui, 272);
        if ((_news.StartsWith("The host has version") || _found.Any(f => !f.Fits(Main.Version))) && ui.Button(new(cx + 48, 308, 110, 18), "CHECK FOR UPDATES", colour: Pal.LGreen)) { Leave(); m.Updates.Open(); return; }
        if (ui.Button(new(cx - 40, 308, 80, 18), "BACK")) Back();
    }

    void Invite() { _mine = Lan.Mine(); _page = Page.Invite; }

    /// <summary>How others get in.</summary>
    void DrawInvite(Ui ui, float cx, float l)
    {
        if (Session is not { } s) return;
        ui.Text(l, 120, "HOW OTHERS JOIN", Pal.LCyan);
        string tail = s.Port == Session.DefaultPort ? "" : $":{s.Port}";
        ui.Text(l, 136, "Same network: they find this game with SCAN, or enter\n" + (_mine.Count == 0 ? "this computer's address." : "  " + string.Join("  or  ", _mine.Take(2).Select(a => a + tail))), Pal.White);
        if (_beacon is { Works: false }) ui.Text(l, 157, "SCAN will not find it: its port is in use.", Pal.Yellow);
        ui.Text(l, 174, $"Over the internet: port {s.Port} (TCP) must lead to this\ncomputer. Forward it in your router, or try this:", Pal.White);
        if (ui.Button(new(l, 196, 150, 16), "OPEN THE PORT FOR ME", _router == null && !_routerOpen, tip: "Asks your router to forward the port while you host (UPnP)")) OpenRouter();
        bool alone = s.Lobby!.Humans < 2;
        if (ui.Button(new(l + 156, 196, 90, 16), "CHANGE PORT", alone, tip: alone ? null : "Not while others are here")) { _portText = Port.ToString(); _news = ""; _page = Page.Port; }
        ui.Text(l, 218, Ui.Wrap(_routerNews, 53), _routerOpen ? Pal.LGreen : Pal.Yellow);
        ui.Text(l, 250, "If asked, allow GunGrid through the firewall.", Pal.Grey);
        if (ui.Button(new(cx - 40, 308, 80, 18), "BACK")) Back();
    }

    /// <summary>Who plays, on which side. The host and a player against the AI can change everything, a guest only the own colour.</summary>
    void DrawLobby(Ui ui, float cx)
    {
        var s = _alone ? null : Session;
        ui.Panel(new(cx - 200, 112, 400, 222)); float l = cx - 190;
        if (!_alone && s == null) return;
        if (s?.Phase == Phase.Connecting) { ui.Text(l, 120, "CONNECTING...", Pal.LCyan); if (ui.Button(new(cx - 40, 308, 80, 18), "CANCEL")) Back(); return; }
        if ((_alone ? _solo : s!.Lobby) is not { } lobby) return;
        bool boss = _alone || s!.IsHost; int me = lobby.SeatOf(s?.Id ?? 0);
        void Do(Action<Lobby> how) { if (_alone) how(lobby); else s!.Change(how); }

        ui.Text(l, 119, _alone ? "MATCH AGAINST THE AI" : "LOBBY", Pal.LCyan);
        if (s != null && lobby.Humans > 1) ui.Text(cx + 142, 119, $"{s.Ping * 1000,5:0} ms", Pal.Grey);
        if (boss)
        {
            float x = l;
            void Set(string label, float w, Lobby.Preset p, string tip) { if (ui.Button(new(x, 130, w, 16), label, lobby.Can(p), tip: lobby.Can(p) ? tip : "Too many people for this")) Do(b => b.Use(p)); x += w + 3; }
            Set("1 V 1", 46, Lobby.Preset.Duel, "One against one on the small map"); Set("2 V 2", 46, Lobby.Preset.Teams, "Two teams of two");
            Set("FREE-FOR-ALL", 82, Lobby.Preset.FreeForAll, "Everybody against everybody"); Set("PEOPLE V AI", 76, Lobby.Preset.AgainstAi, _alone ? "You alone against three" : "All people on one side");
            bool small = lobby.Map == Sim.Map.Small; string other = small ? Sim.Map.Large : Sim.Map.Small;
            if (ui.Button(new(cx + 78, 130, 112, 16), "MAP: " + lobby.Map, lobby.Humans <= Lobby.Room(other), tip: $"The map, with {lobby.Seats.Length} seats. Press for {other} with {Lobby.Room(other)}.")) Do(b => b.SetMap(other));
        }
        else ui.Text(l, 134, $"Map  {lobby.Map}", Pal.White);

        bool colours = lobby.Seats.Count(p => p.Kind != SeatKind.Closed) > 2;
        ui.Text(l + 2, 152, "PLAYER", Pal.Grey); ui.Text(l + 126, 152, "SIDE", Pal.Grey); if (colours) ui.Text(l + 176, 152, "COLOUR", Pal.Grey); ui.Text(l + 238, 152, "DAMAGE", Pal.Grey);
        for (int i = 0; i < lobby.Seats.Length; i++)
        {
            int seat = i; var p = lobby.Seats[i]; float y = 163 + i * 20; bool human = p.Kind == SeatKind.Human, on = human || p.Kind == SeatKind.Ai;
            if (human)
            {
                ui.Text(l + 2, y + 5, $"{p.Name}{(seat == me ? " (you)" : "")}", colours ? Pal.Player(p.Colour) : Pal.White);
                var name = new Rect2(l, y, 116, 16); if (ui.Over(name)) ui.Tip($"{p.Platform}{(p.Id == 0 && !_alone ? ", the host" : "")}");
            }
            else if (boss) { if (ui.Button(new(l, y, 116, 16), p.Kind.ToString().ToUpperInvariant(), colour: p.Kind == SeatKind.Ai ? colours ? Pal.Player(p.Colour) : Pal.White : Pal.Grey, tip: _alone ? "The AI, or nobody" : "Open to people, the AI, or closed")) Do(b => b.NextKind(seat)); }
            else ui.Text(l + 2, y + 5, p.Kind.ToString().ToUpperInvariant(), p.Kind == SeatKind.Ai && colours ? Pal.Player(p.Colour) : Pal.Grey);
            if (p.Kind == SeatKind.Closed) continue;
            string side = ((char)('A' + p.Side)).ToString(), colour = Lobby.Colours[p.Colour], damage = $"x{p.Damage:0.##}";
            if (boss) { if (ui.Button(new(l + 122, y, 44, 16), side, tip: "Players with the same letter are on one side. They see what their team mates see.")) Do(b => b.NextSide(seat)); } else ui.Text(l + 141, y + 5, side, Pal.White);
            if (colours)
            {
                if (boss || seat == me) { if (ui.Button(new(l + 172, y, 54, 16), colour, colour: Pal.Player(p.Colour), tip: "The same on every screen")) { if (_alone) lobby.NextColour(seat, true); else if (seat == me) s!.NextColour(); else Do(b => b.NextColour(seat, true)); } }
                else ui.Text(l + 176, y + 5, colour, Pal.Player(p.Colour));
            }
            if (boss) { if (ui.Button(new(l + 232, y, 48, 16), damage, on: p.Damage > 1, tip: "Handicap: how much more damage this player's units deal. Everybody sees it. For somebody who plays alone against two, try x1.5 or x2.")) Do(b => b.NextDamage(seat)); }
            else ui.Text(l + 238, y + 5, damage, p.Damage > 1 ? Pal.Yellow : Pal.White);
            if (human && !_alone) ui.Text(l + 290, y + 5, p.Ready ? "READY" : "not yet", p.Ready ? Pal.LGreen : Pal.Grey);
            if (human && !_alone && seat != me && ui.Button(new(l + 340, y, 18, 16), "M", on: m.Chat.Muted(p.Id), tip: m.Chat.Muted(p.Id) ? $"{p.Name} is muted. Press to hear them again." : $"Mute {p.Name}")) m.Chat.Mute(p.Id);
            if (on && human && boss && seat != me && ui.Button(new(l + 362, y, 18, 16), "X", tip: $"Send {p.Name} away")) { s!.Kick(seat); return; }
        }

        float under = 163 + lobby.Seats.Length * 20 + 3;
        string? missing = lobby.Missing;
        string line = s?.Stopped != null ? $"The last match was stopped: {s.Stopped}" : missing != null && lobby.Humans == lobby.Seats.Length ? missing : s?.Reason ?? missing ?? "";
        if (line.Length > 0) ui.Text(l, under, Ui.Wrap(line, 63), Pal.Yellow);
        if (s != null && boss && lobby.Seats.Any(p => p.Kind == SeatKind.Open)) ui.Text(l, 268, _mine.Count == 0 ? "Others join with SCAN or your address." : $"Others join with SCAN or at {_mine[0]}{(s.Port == Session.DefaultPort ? "" : $":{s.Port}")}", Pal.White);
        if (s != null) ui.Text(l, 279, "Every computer saves the match log: names, systems, orders.\nWho shares play data shares it for everybody in the match.", Pal.Grey);
        if (_alone) { if (ui.Button(new(cx - 80, 280, 160, 22), "START", missing == null, colour: Pal.LGreen, tip: missing)) { StartSolo(); return; } }
        else if (ui.Button(new(cx - 60, 303, 120, 22), "READY", on: s!.Ready, colour: Pal.LGreen, tip: "The match starts when everybody is ready and no seat is open")) s.SetReady(!s.Ready);
        if (ui.Button(new(_alone ? cx - 40 : l, 308, 80, 18), _alone ? "BACK" : "LEAVE")) { Back(); return; }
        if (s != null && boss && ui.Button(new(cx + 90, 308, 100, 18), "HOW TO JOIN", tip: "Addresses, port and router")) Invite();
    }
}
