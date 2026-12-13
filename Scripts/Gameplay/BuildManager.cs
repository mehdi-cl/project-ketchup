using Godot;
using Ketchup.Art;
using Ketchup.Horde;
using Ketchup.World;

namespace Ketchup.Gameplay;

/// <summary>
/// Mode construction (touche B) : prévisualisation fantôme alignée sur la grille (verte = valide, rouge = bloquée).
/// Molette / Tab : changer d'élément. Clic gauche : construire. Clic droit / Échap : quitter.
/// Planches clouées sur fenêtres et portes, barricades autonomes (bois, sacs de sable, barbelés), payées en matériaux.
/// </summary>
public partial class BuildManager : Node2D
{
    public enum Item { Planks, WoodBarricade, Sandbags, BarbedWire }

    public static readonly string[] Names = { "Planches (fenêtre/porte)", "Barricade en bois", "Sacs de sable", "Barbelés" };
    public static readonly int[] Costs = { 2, 4, 3, 2 };

    public bool Active { get; private set; }
    public Item Current { get; private set; } = Item.WoodBarricade;
    public string LastError { get; private set; } = "";

    public SquadController Squad;
    public HordeManager Horde;
    public LevelLayer[] Levels;
    public FxLayer Fx;

    private Vector2I _cell;
    private bool _valid;

    public override void _Process(double delta)
    {
        if (!Active) return;
        _cell = GameConst.ToCell(Squad.WorldMouse);
        _valid = Validate(_cell, out var err);
        LastError = err;
        QueueRedraw();
    }

    public override void _UnhandledInput(InputEvent e)
    {
        if (e is InputEventKey k && k.Pressed && !k.Echo)
        {
            if (k.PhysicalKeycode == Key.B) { Toggle(); GetViewport().SetInputAsHandled(); return; }
            if (!Active) return;
            if (k.PhysicalKeycode == Key.Escape) { Toggle(); GetViewport().SetInputAsHandled(); }
            if (k.PhysicalKeycode == Key.Tab) { Cycle(1); GetViewport().SetInputAsHandled(); }
        }
        if (!Active) return;
        if (e is InputEventMouseButton mb && mb.Pressed)
        {
            switch (mb.ButtonIndex)
            {
                case MouseButton.Left: TryBuild(); break;
                case MouseButton.Right: Toggle(); break;
                case MouseButton.WheelUp: Cycle(-1); break;
                case MouseButton.WheelDown: Cycle(1); break;
                default: return;
            }
            GetViewport().SetInputAsHandled();
        }
    }

    public void Toggle()
    {
        Active = !Active;
        QueueRedraw();
    }

    private void Cycle(int d) => Current = (Item)Mathf.PosMod((int)Current + d, 4);

    private bool Validate(Vector2I c, out string err)
    {
        err = "";
        var g = CityGrid.Current;
        if (!g.In(c)) { err = "Hors carte"; return false; }
        if (Squad.Materials < Costs[(int)Current]) { err = "Matériaux insuffisants"; return false; }
        int lv = Squad.ViewLevel;
        if (!g.Floor[g.Idx(c.X, c.Y, lv)]) { err = "Pas de plancher"; return false; }
        var pl = Squad.Player;
        if (pl == null || !pl.Alive || pl.Level != lv) { err = "Pas à cet étage"; return false; }
        if (pl.GlobalPosition.DistanceTo(GameConst.CellCenter(c)) > 56f) { err = "Trop loin"; return false; }
        var s = g.StructAt(c.X, c.Y, lv);
        if (Current == Item.Planks)
        {
            if (s == null || !s.CanBoard) { err = "Visez une fenêtre ou une porte"; return false; }
            if (s.Kind == StructKind.Door && s.IsOpen && SoldierNear(c, 0f, lv)) { err = "Passage occupé"; return false; }
            return true;
        }
        int i = g.Idx(c.X, c.Y, lv);
        if (g.PropBlock[i] != 0) { err = "Obstacle"; return false; }
        if (s != null && s.State != StructState.Destroyed) { err = "Occupé"; return false; }
        if (Horde.AnyZombieInCell(c, lv)) { err = "Zombies sur la case"; return false; }
        if (SoldierNear(c, 10f, lv)) { err = "Soldat sur la case"; return false; }
        foreach (var l in g.Loot) if (!l.Taken && l.Level == lv && l.Cell == c) { err = "Objet au sol"; return false; }
        return true;
    }

    private bool SoldierNear(Vector2I c, float extra, int lv)
    {
        var center = GameConst.CellCenter(c);
        foreach (var s in Squad.Soldiers)
            if (s.Alive && s.Level == lv && Mathf.Abs(s.GlobalPosition.X - center.X) < 8 + extra && Mathf.Abs(s.GlobalPosition.Y - center.Y) < 8 + extra) return true;
        return false;
    }

    private void TryBuild()
    {
        if (!Validate(_cell, out var err)) { Fx?.FloatText(GameConst.CellCenter(_cell), err, new Color(1f, 0.4f, 0.35f)); return; }
        var g = CityGrid.Current;
        int lv = Squad.ViewLevel;
        Squad.Materials -= Costs[(int)Current];
        if (Current == Item.Planks)
        {
            g.StructAt(_cell.X, _cell.Y, lv).AddPlanks();
        }
        else
        {
            var kind = Current switch { Item.WoodBarricade => StructKind.WoodBarricade, Item.Sandbags => StructKind.Sandbags, _ => StructKind.BarbedWire };
            int i = g.Idx(_cell.X, _cell.Y, lv);
            var old = g.Structs[i];
            if (old != null) { old.QueueFree(); g.Doors.Remove(old); } // reconstruction sur des gravats
            var ds = DestructibleStructure.Create(_cell, lv, kind, WallMat.Concrete, StructVariant.None, true);
            g.Structs[i] = ds;
            Levels[lv].Entities.AddChild(ds);
            g.NotifyCellChanged(_cell.X, _cell.Y, lv);
            foreach (var d in new[] { Vector2I.Up, Vector2I.Down, Vector2I.Left, Vector2I.Right })
                g.StructAt(_cell.X + d.X, _cell.Y + d.Y, lv)?.RefreshVisual();
        }
        Fx?.FloatText(GameConst.CellCenter(_cell) + new Vector2(0, -18), $"-{Costs[(int)Current]} matériaux", new Color(0.9f, 0.7f, 0.4f));
    }

    public override void _Draw()
    {
        if (!Active) return;
        var col = _valid ? new Color(0.3f, 1f, 0.4f, 0.55f) : new Color(1f, 0.25f, 0.2f, 0.55f);
        var cellRect = new Rect2(_cell.X * 16, _cell.Y * 16, 16, 16);
        DrawRect(cellRect, new Color(col, 0.18f));
        DrawRect(cellRect, col, false, 1f);
        string key = Current switch
        {
            Item.Planks => StructureArt.PlanksKey(OrientFor(_cell, Squad.ViewLevel), 0),
            Item.WoodBarricade => StructureArt.BarricadeKey(StructKind.WoodBarricade, StructState.Intact),
            Item.Sandbags => StructureArt.BarricadeKey(StructKind.Sandbags, StructState.Intact),
            _ => StructureArt.BarricadeKey(StructKind.BarbedWire, StructState.Intact),
        };
        var region = SpriteAtlas.Region(StructureArt.Prefix(Squad.ViewLevel) + key);
        int sh = 16 + GameConst.WallH(Squad.ViewLevel);
        var dst = new Rect2(_cell.X * 16, (_cell.Y + 1) * 16 - sh, 16, sh);
        DrawTextureRectRegion(SpriteAtlas.Texture, dst, region, new Color(col, 0.75f));
    }

    private static int OrientFor(Vector2I c, int l)
    {
        var g = CityGrid.Current;
        return g.IsWallLike(c.X - 1, c.Y, l) || g.IsWallLike(c.X + 1, c.Y, l) ? 0 : 1;
    }
}
