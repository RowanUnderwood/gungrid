using System.Net.Sockets;
using Godot;
using GunGrid.Net;

namespace GunGrid.Game;

/// <summary>The multiplayer screens: host, join, lobby. Owns the connection.</summary>
public sealed class NetMenu(Main m)
{
    enum Page { None, Choose, Join, Name, Port, Session }

    Page _page;
    public bool IsOpen => _page != Page.None;
    public Session? Session { get; private set; }
    /// <summary>What players type in; kept in the settings. The address may stay empty.</summary>
    public string Name = "", Address = "";
    public int Port = Session.DefaultPort;

    string _portText = "", _news = "";
    Lan.Beacon? _beacon;
    Task<List<Found>>? _scan; List<Found> _found = []; bool _scanned;
    List<string> _mine = [];
    Task<(bool open, string news, Upnp? router)>? _router; Upnp? _gateway; Task? _closing; string _routerNews = ""; bool _routerOpen; int _routerPort;

    /// <summary>Both names and systems, host first, for the running match.</summary>
    public string[] Names = ["Player", "Player"], Platforms = ["", ""];

    public static string Trim(string? s, int max) => new([.. (s ?? "").Where(c => c is >= ' ' and <= '~').Take(max)]);
    Player Self => new(Name, Main.Version, Main.Platform);

    public void Open() { _page = Page.Choose; _news = ""; }
    /// <summary>For pictures.</summary>
    public void Show(string page) { Open(); if (page == "join") Join(); if (page == "host") Host(); }
    /// <summary>After a match: the lobby, or what is left of it.</summary>
    public void ShowSession()
    {
        _page = Page.Session;
        if (Session is not { Phase: not Phase.Closed }) { string why = Session?.Reason ?? ""; Leave(); Open(); _news = why; }
    }

    /// <param name="quitting">The program ends: wait for the router, which otherwise keeps the port open.</param>
    public void Leave(bool quitting = false)
    {
        _beacon?.Dispose(); _beacon = null;
        Session?.Dispose(); Session = null;
        CloseRouter(quitting);
        _page = Page.None;
    }

    public void Back()
    {
        switch (_page)
        {
            case Page.Choose: _page = Page.None; break;
            case Page.Session: Leave(); Open(); break;
            case Page.Port when Session != null: _page = Page.Session; break;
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
        _beacon = new Lan.Beacon(() => new(name, Main.Version, Sim.MatchLog.Rules, port, Session?.Phase == Phase.Waiting));
        _page = Page.Session;
    }

    void Join() { _page = Page.Join; _news = ""; Scan(); }
    void Scan() { if (_scan == null) _scan = Task.Run(() => Lan.Scan()); }

    void Connect(string address)
    {
        if (address.Trim().Length == 0) { _news = "Enter the address of the host first"; return; }
        m.SaveSettings();
        _news = "";
        Watch(Session.Join(Self, address));
        _page = Page.Session;
    }

    void Watch(Session s) { Session?.Dispose(); Session = s; s.Noted += m.Noted; }

    /// <summary>Every frame, in the menus and during a match.</summary>
    public void Process()
    {
        if (_scan is { IsCompleted: true }) { _found = _scan.IsCompletedSuccessfully ? _scan.Result : []; _scan = null; _scanned = true; }
        if (_router is { IsCompleted: true }) { (_routerOpen, _routerNews, _gateway) = _router.IsCompletedSuccessfully ? _router.Result : (false, "The router did not answer. See the README for doing it by hand.", null); _router = null; }
        if (Session == null) return;
        Session.Poll();
        if (Session.TakeStart() is { } start)
        {
            var (a, b) = Session.IsHost ? (Session.Me, Session.Other!) : (Session.Other!, Session.Me);
            Names = a.Name == b.Name ? [a.Name + " 1", b.Name + " 2"] : [a.Name, b.Name];
            Platforms = [a.Platform, b.Platform];
            _page = Page.None;
            m.HelpOpen = false;
            m.Start(false, start);
        }
        else if (Session.Phase == Phase.Closed && !m.Playing && _page == Page.Session) { string why = Session.Reason ?? "Connection lost"; bool joined = !Session.IsHost; Leave(); if (joined) _page = Page.Join; else Open(); _news = why; }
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
                ui.Text(l, 120, "MULTIPLAYER, one against one", Pal.LCyan);
                ui.Text(l, 141, $"Your name: {(Name.Length > 0 ? Name : "Player")}", Pal.White);
                if (ui.Button(new(cx + 88, 136, 70, 16), "CHANGE")) _page = Page.Name;
                if (ui.Button(new(cx - 80, 164, 160, 22), "HOST A GAME", colour: Pal.LCyan)) Host();
                if (ui.Button(new(cx - 80, 192, 160, 22), "JOIN A GAME", colour: Pal.LCyan)) Join();
                ui.Text(l, 226, "One of you hosts, the other joins. Controllers can\nplay against mouse and keyboard. There is no slow-mo;\npausing stops the match for both.\n\nBoth computers save the match log: names, systems,\ncontrols and every order.", Pal.Grey);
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
            case Page.Session: DrawSession(ui, cx, l); break;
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
            if (ui.Button(new(l, y, 316, 15), $"{f.Name,-12}  {f.Address,-21} {(!fits ? "version " + Trim(f.Version, 8) : f.Open ? "open" : "full")}", fits && f.Open, tip: fits ? null : "Both players need the same version")) { Connect(f.Address); return; }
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

    void DrawSession(Ui ui, float cx, float l)
    {
        if (Session is not { } s) return;
        if (s.Phase == Phase.Connecting) { ui.Text(l, 120, "CONNECTING...", Pal.LCyan); if (ui.Button(new(cx - 40, 308, 80, 18), "CANCEL")) Back(); return; }
        if (s.Phase == Phase.Waiting)
        {
            ui.Text(l, 120, "WAITING FOR A PLAYER" + new string('.', (int)(Time.GetTicksMsec() / 500 % 4)), Pal.LCyan);
            if (s.Reason != null) ui.Text(l, 131, s.Reason, Pal.Yellow);
            string tail = s.Port == Session.DefaultPort ? "" : $":{s.Port}";
            ui.Text(l, 146, "Same network: the other player finds this game with\nSCAN, or enters " + (_mine.Count == 0 ? "this computer's address." : "\n  " + string.Join("  or  ", _mine.Take(2).Select(a => a + tail))), Pal.White);
            if (_beacon is { Works: false }) ui.Text(l, 175, "SCAN will not find it: its port is in use.", Pal.Yellow);
            ui.Text(l, 188, $"Over the internet: port {s.Port} (TCP) must lead to this\ncomputer. Forward it in your router, or try this:", Pal.White);
            if (ui.Button(new(l, 210, 150, 16), "OPEN THE PORT FOR ME", _router == null && !_routerOpen, tip: "Asks your router to forward the port while you host (UPnP)")) OpenRouter();
            if (ui.Button(new(l + 156, 210, 90, 16), "CHANGE PORT")) { _portText = Port.ToString(); _news = ""; _page = Page.Port; }
            ui.Text(l, 232, Ui.Wrap(_routerNews, 53), _routerOpen ? Pal.LGreen : Pal.Yellow);
            ui.Text(l, 264, "If asked, allow GunGrid through the firewall.", Pal.Grey);
            if (ui.Button(new(cx - 40, 308, 80, 18), "CANCEL")) Back();
            return;
        }
        ui.Text(l, 120, "LOBBY", Pal.LCyan); ui.Text(cx + 90, 120, $"{s.Ping * 1000,6:0} ms", Pal.Grey);
        void Row(float y, Player p, bool ready, string who) { ui.Text(l, y, $"{p.Name,-13}{who,-7}{p.Platform,-18}", Pal.White); ui.Text(cx + 100, y, ready ? "READY" : "not yet", ready ? Pal.LGreen : Pal.Grey); }
        Row(140, s.Me, s.Ready, "(you)"); if (s.Other != null) Row(154, s.Other, s.OtherReady, "");
        ui.Text(l, 180, "Map   Ceres Cut\nHero  Standard, abilities rolled per match", Pal.Grey);
        ui.Text(l, 210, "Both computers save the match log: names, systems,\ncontrols, every order. A player who shares play data\nalso shares the other's.", Pal.Grey);
        if (s.Stopped != null) ui.Text(l, 240, Ui.Wrap($"The last match was stopped: {s.Stopped}", 53), Pal.Yellow);
        if (ui.Button(new(cx - 80, 264, 160, 22), "READY", on: s.Ready, colour: Pal.LGreen, tip: "The match starts when both are ready")) s.SetReady(!s.Ready);
        if (ui.Button(new(cx - 40, 308, 80, 18), "LEAVE")) Back();
    }
}
