using System;
using System.Collections.Generic;
using Godot;
using Ketchup.Art;

namespace Ketchup.World;

/// <summary>
/// Chargement des étages à la demande. Une ville de tours compte près d'un million de cellules d'étage : créer d'emblée
/// tous leurs murs, meubles et lampes prendrait des dizaines de secondes. On ne met donc en scène l'étage d'un bâtiment
/// (sol, structures, mobilier, lampes, ombres, collisions) que la première fois qu'on le regarde ou qu'un soldat y entre ;
/// il y reste ensuite. La simulation (horde, tirs, chemins), elle, connaît tous les étages dès le départ.
/// </summary>
public sealed class LevelStreamer
{
    private readonly CityPlan _plan;
    private readonly CityGrid _grid;
    private readonly LevelLayer[] _levels;
    private readonly Dictionary<int, LootItem> _loot;
    private readonly Dictionary<int, List<int>> _props = new(), _lights = new();
    private readonly Rect2I[] _bbox;

    /// <summary>Appelé pour chaque lampe d'étage créée (Main gère leur extinction quand la vue passe au-dessus).</summary>
    public Action<PointLight2D, int> LightAdded;

    public int Loaded { get; private set; }

    public Rect2I Bounds(int building) => _bbox[building];

    public LevelStreamer(CityPlan plan, CityGrid grid, LevelLayer[] levels, Dictionary<int, LootItem> loot)
    {
        _plan = plan; _grid = grid; _levels = levels; _loot = loot;
        _bbox = new Rect2I[plan.Buildings.Count];
        foreach (var b in plan.Buildings)
        {
            int x0 = int.MaxValue, y0 = int.MaxValue, x1 = int.MinValue, y1 = int.MinValue;
            foreach (var c in b.Cells) { x0 = Math.Min(x0, c.X); x1 = Math.Max(x1, c.X); y0 = Math.Min(y0, c.Y); y1 = Math.Max(y1, c.Y); }
            _bbox[b.Id] = new Rect2I(x0, y0, x1 - x0 + 1, y1 - y0 + 1);
        }
        for (int i = 0; i < plan.Props.Count; i++)
        {
            var p = plan.Props[i];
            if (p.Level > 0) Index(_props, p.Cell.X, p.Cell.Y, p.Level, i);
        }
        for (int i = 0; i < plan.Lights.Count; i++)
        {
            var l = plan.Lights[i];
            if (l.Level > 0) Index(_lights, Mathf.FloorToInt(l.Pos.X / 16f), Mathf.FloorToInt(l.Pos.Y / 16f), l.Level, i);
        }
    }

    private void Index(Dictionary<int, List<int>> map, int x, int y, int level, int i)
    {
        int b = BuildingAt(x, y);
        if (b < 0) return;
        int key = b * _plan.L + level;
        if (!map.TryGetValue(key, out var list)) map[key] = list = new List<int>();
        list.Add(i);
    }

    /// <summary>Bâtiment dont l'emprise contient (ou borde) la cellule, −1 sinon. L'emprise est la même à tous les étages.</summary>
    public int BuildingAt(int x, int y)
    {
        if (!_plan.In(x, y)) return -1;
        int id = _plan.BuildingId[_plan.Idx(x, y)];
        if (id >= 0) return id;
        for (int dy = -1; dy <= 1; dy++)
            for (int dx = -1; dx <= 1; dx++)
                if (_plan.In(x + dx, y + dy) && (id = _plan.BuildingId[_plan.Idx(x + dx, y + dy)]) >= 0) return id;
        return -1;
    }

    /// <summary>Met en scène l'étage <paramref name="level"/> du bâtiment s'il ne l'est pas déjà. Vrai s'il vient d'être chargé.</summary>
    public bool Ensure(int building, int level)
    {
        if (building < 0 || building >= _bbox.Length || level <= 0) return false;
        var b = _plan.Buildings[building];
        bool basement = level == GameConst.Basement;
        if (basement ? !b.Basement : level >= b.Floors) return false;
        int key = building * _plan.L + level;
        if (_grid.Live[key]) return false;
        _grid.Live[key] = true;
        Loaded++;

        var lv = _levels[level];
        foreach (var c in b.Cells)
        {
            int k = _plan.Idx(c.X, c.Y, level);
            if (!_plan.Floor[k]) continue;
            lv.Ground.SetCell(c, GroundTiles.GroundSourceId, GroundTiles.Coords(_grid.GroundFam[k], _grid.GroundVar[k]));
        }
        foreach (var c in b.Cells)
        {
            var ds = _grid.Structs[_plan.Idx(c.X, c.Y, level)];
            if (ds != null && ds.GetParent() == null) lv.Entities.AddChild(ds);
        }
        if (_props.TryGetValue(key, out var props))
            foreach (int i in props)
            {
                _loot.TryGetValue(i, out var item);
                if (item != null && item.Taken) continue;
                OrganicCityGenerator.AddProp(_plan.Props[i], _levels, item);
            }
        if (_lights.TryGetValue(key, out var lights))
            foreach (int i in lights)
                LightAdded?.Invoke(OrganicCityGenerator.AddLight(_plan.Lights[i], _grid, _levels), level);

        var box = _bbox[building];
        if (basement)
            foreach (var car in _plan.Cars)
                if (car.Level == level && box.HasPoint(GameConst.ToCell(car.Pos))) OrganicCityGenerator.AddCar(car, _levels);
        var shadow = ShadowBaker.Bake(_grid, level, box);
        if (shadow != null) lv.FloorDecor.AddChild(shadow);
        var moon = basement ? null : MoonBaker.Bake(_grid, level, box); // pas de clair de lune sous terre
        if (moon != null) lv.Root.AddChild(moon);

        for (int y = box.Position.Y - 1; y <= box.End.Y; y++)
            for (int x = box.Position.X - 1; x <= box.End.X; x++)
                _grid.UpdateCollision(x, y, level);
        return true;
    }
}
