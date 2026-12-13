using System.Collections.Generic;
using System.Linq;
using Godot;
using Ketchup.Art;
using Ketchup.World;

namespace Ketchup.Gameplay;

/// <summary>
/// Contrôle hybride : le joueur pilote un soldat (ZQSD + souris, clic gauche = tir) et commande en même temps
/// ses équipiers : 1-3 / ² sélection (Ctrl + glisser = rectangle), clic droit = envoyer, F = suivez-moi,
/// Espace = tenir la position. E / A = monter / descendre un escalier, R = recharger.
/// Dessine les anneaux et ordres dans le calque Overlay (non assombri par le CanvasModulate).
/// </summary>
public partial class SquadController : Node2D
{
    public readonly List<Soldier> Soldiers = new();
    public int Materials = 30;

    /// <summary>Soldat piloté directement. S'il tombe, le contrôle passe à l'équipier vivant suivant.</summary>
    public Soldier Player;

    /// <summary>Clic gauche maintenu (hors HUD) : le soldat piloté tire.</summary>
    public bool FireHeld;

    /// <summary>Arme de toute l'escouade : 0 fusil, 1 pistolet silencieux (C pour basculer).</summary>
    public int Weapon { get; private set; }

    /// <summary>Durée du « feu à volonté » après un tir du joueur.</summary>
    [Export] public float WeaponsFreeTime = 4f;
    private double _lastPlayerShot = -100;

    /// <summary>Les équipiers ouvrent le feu librement tant que le joueur tire (sinon : légitime défense seulement).</summary>
    public bool WeaponsFree => Time.GetTicksMsec() / 1000.0 - _lastPlayerShot < WeaponsFreeTime;

    public void NotifyPlayerShot() => _lastPlayerShot = Time.GetTicksMsec() / 1000.0;

    /// <summary>Passe toute l'escouade au silencieux (ou revient au fusil).</summary>
    public void SetWeapon(int w)
    {
        Weapon = w;
        foreach (var s in Soldiers) if (s.Alive) s.SetWeapon(w);
        Shout(w == 1 ? "Silencieux !" : "Fusils !");
    }

    /// <summary>Étage affiché (les ordres et la construction s'y appliquent).</summary>
    public int ViewLevel;

    /// <summary>Nœud du monde servant à convertir la souris en coordonnées monde.</summary>
    public CanvasItem WorldRef;
    public BuildManager Build;
    public FxLayer Fx;

    public Vector2 WorldMouse => WorldRef?.GetGlobalMousePosition() ?? Vector2.Zero;

    private bool _dragging;
    private Vector2 _dragStart;
    private Vector2 _orderMarker;
    private float _orderT;

    /// <summary>Équipiers (hors joueur), dans l'ordre des touches 1-3, morts compris pour garder les numéros.</summary>
    public IEnumerable<Soldier> Mates => Soldiers.Where(s => s != Player);
    public IEnumerable<Soldier> Selected => Mates.Where(s => s.Selected && s.Alive);

    /// <summary>Soldat de référence (caméra, étage affiché, HUD) : le joueur, ou le premier survivant.</summary>
    public Soldier Leader => Player != null && Player.Alive ? Player : Soldiers.FirstOrDefault(s => s.Alive);

    public void SetPlayer(Soldier s)
    {
        if (Player != null) Player.IsPlayer = false;
        Player = s;
        if (s == null) return;
        s.IsPlayer = true;
        s.Selected = false;
        s.FollowPlayer = false;
        s.Stop();
        s.SetWeapon(Weapon);
        foreach (var m in Mates) m.FollowPlayer = true;
    }

    public override void _Process(double delta)
    {
        _orderT -= (float)delta;
        if (Player != null && !Player.Alive)
        {
            var next = Mates.FirstOrDefault(s => s.Alive);
            if (next != null)
            {
                Fx?.FloatText(next.GlobalPosition + new Vector2(0, -38), $"Tu prends le contrôle de {next.SoldierName}", new Color(1f, 0.85f, 0.4f));
                SetPlayer(next);
            }
        }
        if (Build != null && Build.Active) FireHeld = false;
        QueueRedraw();
    }

    public override void _UnhandledInput(InputEvent e)
    {
        if (Build != null && Build.Active) { FireHeld = false; return; }

        if (e is InputEventMouseButton mb)
        {
            if (mb.ButtonIndex == MouseButton.Left)
            {
                if (mb.Pressed && mb.CtrlPressed) { _dragging = true; _dragStart = WorldMouse; }
                else if (mb.Pressed) FireHeld = true;
                else
                {
                    FireHeld = false;
                    if (_dragging) { _dragging = false; FinishSelection(mb.ShiftPressed); }
                }
                GetViewport().SetInputAsHandled();
            }
            else if (mb.ButtonIndex == MouseButton.Right && mb.Pressed)
            {
                IssueMove(GameConst.ToCell(WorldMouse), ViewLevel);
                GetViewport().SetInputAsHandled();
            }
        }
        else if (e is InputEventKey k && k.Pressed && !k.Echo)
        {
            var mates = Mates.ToList();
            int idx = k.PhysicalKeycode switch { Key.Key1 => 0, Key.Key2 => 1, Key.Key3 => 2, _ => -1 };
            if (idx >= 0)
            {
                if (idx < mates.Count)
                {
                    if (!k.ShiftPressed) foreach (var s in mates) s.Selected = false;
                    if (mates[idx].Alive) mates[idx].Selected = !k.ShiftPressed || !mates[idx].Selected;
                }
                GetViewport().SetInputAsHandled();
                return;
            }
            switch (k.PhysicalKeycode)
            {
                case Key.Key0:
                case Key.Quoteleft: // touche ² en AZERTY
                    foreach (var s in mates) s.Selected = s.Alive;
                    break;
                case Key.F:
                    foreach (var s in OrderTargets()) { s.FollowPlayer = true; s.Stop(); }
                    Shout("Avec moi !");
                    break;
                case Key.Space:
                    foreach (var s in OrderTargets()) { s.FollowPlayer = false; s.Stop(); }
                    Shout("Tenez la position !");
                    break;
                case Key.C:
                    SetWeapon(Weapon == 0 ? 1 : 0);
                    break;
                case Key.R:
                    Player?.StartReload();
                    break;
                case Key.E:
                    Player?.UseStairs(true);
                    break;
                case Key.Q: // touche A en AZERTY
                    Player?.UseStairs(false);
                    break;
                default:
                    return;
            }
            GetViewport().SetInputAsHandled();
        }
    }

    /// <summary>Destinataires d'un ordre : la sélection, ou toute l'escouade si rien n'est sélectionné.</summary>
    private List<Soldier> OrderTargets()
    {
        var sel = Selected.ToList();
        return sel.Count > 0 ? sel : Mates.Where(s => s.Alive).ToList();
    }

    private void Shout(string text)
    {
        if (Player != null && Player.Alive) Fx?.FloatText(Player.GlobalPosition + new Vector2(0, -36), text, new Color(0.6f, 1f, 0.6f));
    }

    private void FinishSelection(bool additive)
    {
        var end = WorldMouse;
        var rect = new Rect2(_dragStart, end - _dragStart).Abs();
        if (!additive) foreach (var s in Mates) s.Selected = false;
        if (rect.Size.Length() < 4f)
        {
            // Ctrl + clic : équipier sous le curseur (boîte englobante du sprite)
            Soldier hit = null; float best = 999f;
            foreach (var s in Mates)
            {
                if (!s.Alive) continue;
                var p = s.GlobalPosition;
                var box = new Rect2(p.X - 8, p.Y - 28, 16, 30);
                if (!box.HasPoint(end)) continue;
                float d = p.DistanceTo(end);
                if (d < best) { best = d; hit = s; }
            }
            if (hit != null) hit.Selected = !additive || !hit.Selected;
            return;
        }
        foreach (var s in Mates)
            if (s.Alive && rect.Grow(4).HasPoint(s.GlobalPosition)) s.Selected = true;
    }

    private static bool Walkable(CityGrid g, int x, int y, int l) =>
        g.In(x, y, l) && !g.SoldierNavSolid(x, y, l) && g.StructAt(x, y, l)?.Kind != StructKind.Door;

    /// <summary>Ordre de déplacement : chaque équipier visé reçoit une cellule libre autour de la destination
    /// et cesse de suivre le joueur.</summary>
    public void IssueMove(Vector2I target, int level)
    {
        var sel = OrderTargets();
        if (sel.Count == 0) return;
        var g = CityGrid.Current;
        if (!g.In(target.X, target.Y, level)) return;
        var cells = new List<Vector2I>();
        var seen = new HashSet<Vector2I> { target };
        var q = new Queue<Vector2I>();
        q.Enqueue(target);
        while (q.Count > 0 && cells.Count < sel.Count && seen.Count < 400)
        {
            var c = q.Dequeue();
            if (Walkable(g, c.X, c.Y, level)) cells.Add(c);
            foreach (var d in new[] { Vector2I.Right, Vector2I.Down, Vector2I.Left, Vector2I.Up })
            {
                var n = c + d;
                if (g.In(n) && seen.Add(n) && !g.SoldierNavSolid(n.X, n.Y, level)) q.Enqueue(n);
            }
        }
        if (cells.Count == 0) return;
        // Attribution gloutonne : chaque cellule à l'équipier libre le plus proche.
        var free = new List<Soldier>(sel);
        foreach (var c in cells)
        {
            if (free.Count == 0) break;
            var wp = GameConst.CellCenter(c);
            var s = free.OrderBy(x => x.GlobalPosition.DistanceSquaredTo(wp)).First();
            free.Remove(s);
            s.FollowPlayer = false;
            s.MoveTo(c, level);
        }
        _orderMarker = GameConst.CellCenter(target);
        _orderT = 0.6f;
    }

    /// <summary>Case de formation d'un équipier derrière le joueur : cherchée par BFS depuis la case du joueur
    /// (au plus 3 pas), pour rester du même côté des murs que lui.</summary>
    public Vector3I FollowCell(Soldier s)
    {
        var pl = Player;
        var g = CityGrid.Current;
        int lv = pl.Level;
        var pc = GameConst.ToCell(pl.GlobalPosition);
        int k = Mates.ToList().IndexOf(s);
        var back = -pl.AimDir;
        var side = new Vector2(-back.Y, back.X);
        var slot = pl.GlobalPosition + k switch { 0 => back * 18f + side * 13f, 1 => back * 18f - side * 13f, _ => back * 30f };

        var best = new Vector3I(pc.X, pc.Y, lv);
        float bestD = float.MaxValue;
        var seen = new HashSet<Vector2I> { pc };
        var q = new Queue<(Vector2I c, int d)>();
        q.Enqueue((pc, 0));
        while (q.Count > 0)
        {
            var (c, d) = q.Dequeue();
            if (c != pc && Walkable(g, c.X, c.Y, lv))
            {
                float dist = GameConst.CellCenter(c).DistanceSquaredTo(slot);
                if (dist < bestD) { bestD = dist; best = new Vector3I(c.X, c.Y, lv); }
            }
            if (d >= 3) continue;
            foreach (var dir in new[] { Vector2I.Right, Vector2I.Down, Vector2I.Left, Vector2I.Up })
            {
                var n = c + dir;
                if (seen.Add(n) && g.In(n.X, n.Y, lv) && !g.SoldierNavSolid(n.X, n.Y, lv)) q.Enqueue((n, d + 1));
            }
        }
        return best;
    }

    public override void _Draw()
    {
        foreach (var s in Soldiers)
        {
            if (!s.Alive) continue;
            var p = s.GlobalPosition;
            if (s == Player)
                DrawArc(p, 6f, 0, Mathf.Tau, 20, new Color(1f, 0.85f, 0.4f, 0.55f), 1f);
            else if (s.Selected)
            {
                DrawTextureRect(CharacterArt.SelectionRingTex, new Rect2(p.X - 8, p.Y - 4, 16, 8), false);
                if (s.IsMoving && !s.FollowPlayer) DrawDashedLine(p, s.MoveTarget, new Color(0.4f, 1f, 0.5f, 0.35f), 1f, 3f);
            }
            if (s.Reloading)
            {
                DrawRect(new Rect2(p.X - 7, p.Y - 33, 14, 2), new Color(0, 0, 0, 0.7f));
                DrawRect(new Rect2(p.X - 7, p.Y - 33, 14 * s.ReloadProgress, 2), new Color(1f, 0.8f, 0.3f));
            }
        }
        if (Player != null && Player.Alive && !(Build?.Active ?? false))
        {
            // Réticule
            var m = WorldMouse;
            var c = new Color(1f, 0.9f, 0.7f, 0.85f);
            DrawLine(m + new Vector2(-5, 0), m + new Vector2(-2, 0), c, 1f);
            DrawLine(m + new Vector2(2, 0), m + new Vector2(5, 0), c, 1f);
            DrawLine(m + new Vector2(0, -5), m + new Vector2(0, -2), c, 1f);
            DrawLine(m + new Vector2(0, 2), m + new Vector2(0, 5), c, 1f);
        }
        if (_dragging)
        {
            var r = new Rect2(_dragStart, WorldMouse - _dragStart).Abs();
            DrawRect(r, new Color(0.4f, 1f, 0.5f, 0.12f));
            DrawRect(r, new Color(0.4f, 1f, 0.5f, 0.8f), false, 1f);
        }
        if (_orderT > 0)
        {
            float k = _orderT / 0.6f;
            DrawArc(_orderMarker, 3f + (1 - k) * 6f, 0, Mathf.Tau, 16, new Color(0.4f, 1f, 0.5f, k), 1f);
        }
    }
}
