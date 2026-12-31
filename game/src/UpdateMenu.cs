using Godot;
using GunGrid.Net;

namespace GunGrid.Game;

/// <summary>The page for getting a newer version. GitHub is asked only when the player opens it.</summary>
public sealed class UpdateMenu(Main m)
{
    // Fixed at the start: once the files are swapped, the system may give the running program's path as that of the old file.
    public static readonly string Program = OS.GetExecutablePath();
    readonly Updater _u = new(Path.GetDirectoryName(Program)!, Path.GetFileName(Program), Main.Version, Main.Arg("feed"));
    string _launch = "";

    public Updater Updater => _u;
    public bool IsOpen { get; private set; }
    static bool Editor => OS.HasFeature("editor");

    /// <summary>Clears away the version before this one.</summary>
    public void Started() { if (!Editor) _u.CleanLater(); }

    public void Open() { IsOpen = true; if (!Editor && !_u.Busy && _u.State != UpdateState.Ready) _ = _u.Check(); }

    public void Back()
    {
        if (_u.State is UpdateState.Unpacking or UpdateState.Ready) return;
        if (_u.Busy) _u.Cancel();
        IsOpen = false;
    }

    public void Draw(Ui ui)
    {
        float cx = ui.Size.X / 2, l = cx - 158;
        ui.Panel(new(cx - 170, 112, 340, 222));
        ui.Text(l, 120, "UPDATE", Pal.LCyan); ui.Text(l, 136, $"You have version {Main.Version}.", Pal.White);
        bool back = true;
        switch (_u.State)
        {
            case UpdateState.Idle: if (Editor) ui.Text(l, 154, "This copy runs from the editor and cannot update itself.", Pal.Grey); break;
            case UpdateState.Checking: ui.Text(l, 154, "Asking GitHub...", Pal.Grey); break;
            case UpdateState.Current: ui.Text(l, 154, "It is the newest one.", Pal.LGreen); break;
            case UpdateState.Available:
                ui.Text(l, 148, $"Version {_u.Latest} is out ({_u.Megabytes} MB).", Pal.LGreen);
                var lines = string.Join("\n", _u.Notes.Split('\n').Select(n => Ui.Wrap(n, 53))).Split('\n');
                ui.Text(l, 164, string.Join("\n", lines.Take(11)) + (lines.Length > 11 ? "\n..." : ""), Pal.Grey);
                if (ui.Button(new(cx - 80, 282, 160, 20), "UPDATE AND RESTART", colour: Pal.LGreen, tip: "Your settings and match logs stay. Both players of a multiplayer match need the same version.")) _ = _u.Install();
                break;
            case UpdateState.Downloading:
                ui.Text(l, 154, $"Downloading version {_u.Latest}: {_u.Progress * 100:0}%", Pal.White);
                ui.Fill(new(l, 168, 316, 8), Pal.Dark); ui.Fill(new(l, 168, 316 * _u.Progress, 8), Pal.LGreen);
                break;
            case UpdateState.Unpacking: ui.Text(l, 154, "Unpacking. Please do not close the game.", Pal.White); back = false; break;
            case UpdateState.Ready:
                back = false;
                ui.Text(l, 154, _launch.Length == 0 ? $"Version {_u.Latest} is in place. Starting it..." : Ui.Wrap(_launch, 53), _launch.Length == 0 ? Pal.LGreen : Pal.Yellow);
                if (_launch.Length > 0 && ui.Button(new(cx - 40, 308, 80, 18), "QUIT")) m.GetTree().Quit();
                break;
            case UpdateState.Failed:
                ui.Text(l, 154, Ui.Wrap(_u.Problem, 53), Pal.Yellow);
                ui.Text(l, 200, "Your game was not changed.", Pal.Grey);
                if (ui.Button(new(cx - 80, 230, 160, 20), "TRY AGAIN")) _ = _u.Latest.Length > 0 ? _u.Install() : _u.Check();
                if (ui.Button(new(cx - 80, 256, 160, 20), "OPEN DOWNLOAD PAGE")) OS.ShellOpen(Updater.Page);
                break;
        }
        if (back && ui.Button(new(cx - 40, 308, 80, 18), _u.State == UpdateState.Downloading ? "CANCEL" : "BACK")) Back();
    }

    /// <summary>Starts the new version once it is in place, and ends this one.</summary>
    public void Step()
    {
        if (_u.State != UpdateState.Ready || _launch.Length > 0) return;
        _launch = $"Version {_u.Latest} is in place. Quit, and start the game again.";
        try
        {
            var how = new System.Diagnostics.ProcessStartInfo(Program) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(Program)! };
            if (DisplayServer.GetName() == "headless") how.ArgumentList.Add("--headless"); // the engine keeps this one to itself
            foreach (string a in OS.GetCmdlineArgs().Where(a => a != "--headless")) how.ArgumentList.Add(a);
            string[] own = [.. OS.GetCmdlineUserArgs().Select(a => a == "--scene=update" ? "--scene=updated" : a)];
            if (own.Length > 0) { how.ArgumentList.Add("--"); foreach (string a in own) how.ArgumentList.Add(a); }
            using var next = System.Diagnostics.Process.Start(how);
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException or InvalidOperationException) { return; }
        m.GetTree().Quit();
    }
}
