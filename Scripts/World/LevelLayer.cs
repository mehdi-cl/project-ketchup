using Godot;
using Ketchup.Art;

namespace Ketchup.World;

/// <summary>
/// Calque de rendu d'un étage :
/// <code>
/// LevelN (Node2D, ZIndex = N * LevelZ)
/// ├── Ground      (TileMapLayer)  sol de l'étage (seulement les planchers existants)
/// ├── FloorDecor  (Node2D)        tapis, débris, escaliers (hors Y-Sort)
/// ├── Decals      (DecalLayer)    sang et cadavres de cet étage (créé par Main)
/// ├── Entities    (Node2D, YSortEnabled) murs, portes, fenêtres, mobilier, véhicules, soldats, bandes de la horde
/// ├── Lights      (Node2D)        éclairages fixes de l'étage
/// └── Collision   (TileMapLayer, invisible) calque physique de l'étage pour les CharacterBody2D
/// </code>
/// Les étages au-dessus du niveau affiché sont masqués ; chaque étage n'est éclairé que par ses lumières
/// (LightMask = 1 &lt;&lt; niveau) et n'est ombré que par ses propres occluders.
/// </summary>
public sealed class LevelLayer
{
    public int Level;
    public Node2D Root;
    public TileMapLayer Ground, Collision;
    public Node2D FloorDecor, Entities, Lights;

    public static LevelLayer Create(Node parent, int level)
    {
        int mask = GameConst.LightLayer(level);
        var l = new LevelLayer { Level = level };
        l.Root = new Node2D { Name = $"Level{level}", ZIndex = level * GameConst.LevelZ, ZAsRelative = false };
        parent.AddChild(l.Root);
        l.Ground = new TileMapLayer { Name = "Ground", TileSet = GroundTiles.GroundSet, LightMask = mask };
        l.Root.AddChild(l.Ground);
        l.FloorDecor = new Node2D { Name = "FloorDecor", LightMask = mask };
        l.Root.AddChild(l.FloorDecor);
        l.Entities = new Node2D { Name = "Entities", YSortEnabled = true, LightMask = mask };
        l.Root.AddChild(l.Entities);
        l.Lights = new Node2D { Name = "Lights" };
        l.Root.AddChild(l.Lights);
        l.Collision = new TileMapLayer { Name = "Collision", TileSet = GroundTiles.CollisionSets[level], Visible = false, CollisionEnabled = false }; // activée par Main là où se trouve un soldat
        l.Root.AddChild(l.Collision);
        return l;
    }
}
