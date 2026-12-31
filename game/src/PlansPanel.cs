using Godot;
using GunGrid.Sim;

namespace GunGrid.Game;

/// <summary>After a match: every version of every design that was fielded, and what it achieved.</summary>
public sealed class PlansPanel(Main m)
{
    public bool IsOpen { get; private set; }
    public int Side { get; private set; }
    public int Count => List().Count;
    int _pick, _scroll;

    /// <summary>Starts with the opponent: those are the plans to learn from.</summary>
    public void Open() { IsOpen = true; m.ShopOpen = false; Show(m.W.Teams.FirstOrDefault(t => !m.W.Allied(t.Index, m.Me))?.Index ?? m.Me); }
    public void Close() => IsOpen = false;
    public void Flip() => Show((Side + 1) % m.W.Teams.Length);
    void Show(int side) { Side = side; _pick = _scroll = 0; }

    List<Plan> List() => [.. m.W.Teams[Side].Plans.Where(p => p.Tally.Built > 0).OrderByDescending(p => p.Tally.Damage)];

    public void Draw(Ui ui)
    {
        if (!IsOpen) return;
        var panel = new Rect2(4, 15, ui.Size.X - 8, ui.Size.Y - 15 - 79);
        ui.Panel(panel, Pal.LCyan);
        float x = panel.Position.X + 6, y = panel.Position.Y + 4;
        float after = 0;
        foreach (var t in m.W.Teams.OrderBy(t => t.Index == m.Me ? 0 : 1))
        {
            string label = m.Many ? m.Names[t.Index] : t.Index == m.Me ? "YOUR PLANS" : "ENEMY PLANS";
            if (ui.Button(new(x + after, y, 80, 13), label, on: Side == t.Index, colour: Pal.Team(t.Index))) Show(t.Index);
            after += 82;
        }
        if (!m.Many) ui.Text(x + 170, y + 3, "Every version that was fielded, most damage first", Pal.Grey);
        if (ui.Button(new(panel.End.X - 16, y, 13, 13), "X", tip: "Back to the result (Esc)")) { Close(); return; }

        var list = List();
        if (list.Count == 0) { ui.Text(x, y + 30, "No units were built", Pal.Grey); return; }
        static string Row(string name, string built, string lost, string kills, string damage) => $"{name,-12}{built,4}{lost,5}{kills,5}{damage,7}";
        ui.Text(x + 3, y + 19, Row("Name", "Made", "Lost", "Kill", "Damage"), Pal.Grey);
        const float w = 204, h = 12;
        int rows = (int)((panel.End.Y - y - 32) / h);
        if (ui.Mouse.X < x + w) _scroll += ui.Wheel;
        _scroll = Math.Clamp(_scroll, 0, Math.Max(0, list.Count - rows));
        for (int i = 0; i < Math.Min(rows, list.Count); i++)
        {
            int k = i + _scroll; var (d, tick, t) = list[k];
            var r = new Rect2(x, y + 29 + i * h, w, h - 1);
            if (ui.Button(r, "", on: k == _pick)) _pick = k;
            ui.Text(r.Position.X + 3, r.Position.Y + 2, Row(d.Name[..Math.Min(12, d.Name.Length)], $"{t.Built}", $"{t.Lost}", $"{t.Kills}", $"{t.Damage:0}"), Pal.White, false);
        }

        var (design, saved, tally) = list[Math.Min(_pick, list.Count - 1)];
        float gx = x + w + 18, gy = y + 30;
        const float area = 192;
        int hover = DesignerPanel.DrawLayout(ui, design, gx, gy, area, true);
        float sx = gx + area + 24; bool hero = design.Id == -1;
        ui.Text(sx, y + 19, design.Name, Pal.Team(Side));
        int row = DesignerPanel.Figures(ui, design, sx, y + 34, !hero) + 1;
        void Line(string a, string b) { ui.Text(sx, y + 34 + row * 10, a, Pal.Grey); ui.Text(sx + 54, y + 34 + row++ * 10, b, Pal.White); }
        int s = saved / World.TicksPerSecond;
        Line("Saved", $"{s / 60}:{s % 60:00}");
        Line("Made", $"{tally.Built}, lost {tally.Lost}");
        Line("Killed", $"{tally.Kills}, worth {tally.KillValue}");
        Line("Damage", $"{tally.Damage:0}");
        if (!hero) Line("Per cost", $"{tally.Damage / Math.Max(1, tally.Cost * tally.Built):0.0} damage");
        if (hover >= 0) DesignerPanel.PartTip(ui, design, hover);
    }
}
