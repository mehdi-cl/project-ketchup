using System;
using Godot;

namespace Ketchup.Art;

/// <summary>Familles de tuiles de sol : une ligne de l'atlas par famille, une colonne par variante.</summary>
public enum GF : byte
{
    Asphalt, AsphaltCrack, Puddle, Manhole, Drain, LineH, LineV, CrossRoadH, CrossRoadV,
    Sidewalk, Concrete, Grass, Dirt, ParkLine, Plaza, Alley,
    HospitalTile, Marble, Parquet, Carpet, Warehouse, Kitchen, Bath, Linoleum, Rubble, OfficeCarpet,
    Count
}

/// <summary>
/// Génère l'atlas pixel-art des sols (16x16) et le <see cref="TileSet"/> correspondant,
/// plus un TileSet de collision (une tuile pleine, physique sur le calque 1).
/// </summary>
public static class GroundTiles
{
    public const int Cols = 16;
    public const int Variants = 4;

    public static TileSet GroundSet { get; private set; }
    public static TileSet[] CollisionSets { get; private set; }
    public static int GroundSourceId { get; private set; }
    public static int[] CollisionSourceIds { get; private set; }
    public static Image AtlasImage { get; private set; }

    /// <summary>Couleur moyenne par famille, pour la minimap.</summary>
    public static readonly Color[] MiniColor = new Color[(int)GF.Count];

    private static readonly Color AsphaltC = new(0.20f, 0.205f, 0.22f);

    public static void Build(int seed)
    {
        int rows = (int)GF.Count;
        var cv = new PixelCanvas(Cols * 16, rows * 16);
        var rng = new Rng(seed ^ 0x51ED);
        for (int f = 0; f < rows; f++)
        {
            int nVar = (GF)f == GF.Sidewalk ? 16 : (GF)f == GF.ParkLine ? 2 : Variants;
            for (int v = 0; v < nVar; v++)
                DrawTile(cv, (GF)f, v, v * 16, f * 16, rng);
        }
        AtlasImage = cv.ToImage();
        var tex = ImageTexture.CreateFromImage(AtlasImage);

        for (int f = 0; f < rows; f++)
        {
            float r = 0, g = 0, b = 0;
            for (int y = 0; y < 16; y++)
                for (int x = 0; x < 16; x++)
                {
                    var c = cv.Get(x, f * 16 + y);
                    r += c.R; g += c.G; b += c.B;
                }
            MiniColor[f] = new Color(r / 256f, g / 256f, b / 256f);
        }

        // TileSet de sol
        GroundSet = new TileSet { TileSize = new Vector2I(16, 16) };
        var src = new TileSetAtlasSource { Texture = tex, TextureRegionSize = new Vector2I(16, 16) };
        GroundSourceId = GroundSet.AddSource(src);
        for (int f = 0; f < rows; f++)
        {
            int nVar = (GF)f == GF.Sidewalk ? 16 : (GF)f == GF.ParkLine ? 2 : Variants;
            for (int v = 0; v < nVar; v++) src.CreateTile(new Vector2I(v, f));
        }

        // Un TileSet de collision (invisible) par étage, chacun sur son propre calque physique.
        CollisionSets = new TileSet[World.CityPlan.MaxLevels];
        CollisionSourceIds = new int[World.CityPlan.MaxLevels];
        var blank = ImageTexture.CreateFromImage(Image.CreateEmpty(16 * 17, 16, false, Image.Format.Rgba8));
        for (int l = 0; l < World.CityPlan.MaxLevels; l++)
        {
            var set = new TileSet { TileSize = new Vector2I(16, 16) };
            set.AddPhysicsLayer();
            set.SetPhysicsLayerCollisionLayer(0, GameConst.PhysLevel(l));
            set.SetPhysicsLayerCollisionMask(0, 0);
            var csrc = new TileSetAtlasSource { Texture = blank, TextureRegionSize = new Vector2I(16, 16) };
            CollisionSourceIds[l] = set.AddSource(csrc);
            csrc.CreateTile(Vector2I.Zero);
            var td = csrc.GetTileData(Vector2I.Zero, 0);
            td.AddCollisionPolygon(0);
            td.SetCollisionPolygonPoints(0, 0, new[] { new Vector2(-8, -8), new Vector2(8, -8), new Vector2(8, 8), new Vector2(-8, 8) });
            // Tuiles 1..16 : cloisons fines (poteau + bras), une par masque de voisinage N=1 E=2 S=4 O=8.
            for (int m = 0; m < 16; m++)
            {
                var at = new Vector2I(1 + m, 0);
                csrc.CreateTile(at);
                var tdm = csrc.GetTileData(at, 0);
                var rects = World.CityGrid.ThinRects(m);
                for (int k = 0; k < rects.Count; k++)
                {
                    var rc = rects[k];
                    float x0 = rc.Position.X - 8, y0 = rc.Position.Y - 8, x1 = rc.End.X - 8, y1 = rc.End.Y - 8;
                    tdm.AddCollisionPolygon(0);
                    tdm.SetCollisionPolygonPoints(0, k, new[] { new Vector2(x0, y0), new Vector2(x1, y0), new Vector2(x1, y1), new Vector2(x0, y1) });
                }
            }
            CollisionSets[l] = set;
        }
    }

    public static Vector2I Coords(GF f, int variant) => new(variant, (int)f);

    // ------------------------------------------------------------------ dessin

    private static void DrawTile(PixelCanvas c, GF f, int v, int ox, int oy, Rng rng)
    {
        int seed = (int)f * 131 + v * 17 + 7;
        switch (f)
        {
            case GF.Asphalt: Asphalt(c, ox, oy, seed, rng, 0.35f); break;
            case GF.AsphaltCrack:
                Asphalt(c, ox, oy, seed, rng, 0.2f);
                for (int k = 0; k < 2 + v % 2; k++)
                    c.Crack(ox + rng.Range(1, 14), oy + rng.Range(1, 14), rng.Range(8, 16), new Color(0.07f, 0.07f, 0.08f), rng, ox, oy, ox + 15, oy + 15);
                break;
            case GF.Puddle:
                Asphalt(c, ox, oy, seed, rng, 0.2f);
                c.Ellipse(ox + 8 + rng.Range(-1, 1), oy + 8, 6 + v % 2, 4 + v % 3, new Color(0.08f, 0.11f, 0.16f));
                c.Ellipse(ox + 7, oy + 8, 4, 2.5f, new Color(0.11f, 0.15f, 0.21f));
                c.Set(ox + 5 + v, oy + 7, new Color(0.45f, 0.55f, 0.65f));
                c.Set(ox + 9, oy + 9, new Color(0.3f, 0.38f, 0.48f));
                break;
            case GF.Manhole:
                Asphalt(c, ox, oy, seed, rng, 0.2f);
                c.Disc(ox + 8, oy + 8, 6.2f, new Color(0.10f, 0.10f, 0.11f));
                c.Disc(ox + 8, oy + 8, 5.2f, new Color(0.23f, 0.23f, 0.24f));
                for (int k = -4; k <= 4; k += 2) c.HLine(ox + 8 - 4, ox + 8 + 4, oy + 8 + k, new Color(0.15f, 0.15f, 0.16f, 0.8f));
                c.Disc(ox + 8, oy + 8, 1.2f, new Color(0.12f, 0.12f, 0.12f));
                break;
            case GF.Drain:
                Asphalt(c, ox, oy, seed, rng, 0.2f);
                c.Rect(ox + 3, oy + 1, 10, 4, new Color(0.06f, 0.06f, 0.07f));
                for (int k = 4; k < 13; k += 2) c.VLine(ox + k, oy + 1, oy + 4, new Color(0.25f, 0.25f, 0.26f));
                break;
            case GF.LineH:
                Asphalt(c, ox, oy, seed, rng, 0.2f);
                for (int x = 0; x < 16; x++)
                    if (Rng.Hash01(x, v, seed) > 0.12f)
                    { c.Set(ox + x, oy + 7, Worn(new Color(0.62f, 0.58f, 0.42f), x, 7, seed)); c.Set(ox + x, oy + 8, Worn(new Color(0.55f, 0.52f, 0.38f), x, 8, seed)); }
                break;
            case GF.LineV:
                Asphalt(c, ox, oy, seed, rng, 0.2f);
                for (int y = 0; y < 16; y++)
                    if (Rng.Hash01(v, y, seed) > 0.12f)
                    { c.Set(ox + 7, oy + y, Worn(new Color(0.62f, 0.58f, 0.42f), 7, y, seed)); c.Set(ox + 8, oy + y, Worn(new Color(0.55f, 0.52f, 0.38f), 8, y, seed)); }
                break;
            case GF.CrossRoadH: // route horizontale : bandes horizontales
                Asphalt(c, ox, oy, seed, rng, 0.15f);
                for (int y = 0; y < 16; y++)
                    if ((y % 8) >= 2 && (y % 8) <= 5)
                        for (int x = 0; x < 16; x++) c.Set(ox + x, oy + y, Worn(new Color(0.68f, 0.68f, 0.64f), x, y, seed));
                break;
            case GF.CrossRoadV:
                Asphalt(c, ox, oy, seed, rng, 0.15f);
                for (int x = 0; x < 16; x++)
                    if ((x % 8) >= 2 && (x % 8) <= 5)
                        for (int y = 0; y < 16; y++) c.Set(ox + x, oy + y, Worn(new Color(0.68f, 0.68f, 0.64f), x, y, seed));
                break;
            case GF.Sidewalk: Sidewalk(c, ox, oy, v, seed, rng); break;
            case GF.Concrete:
                c.NoiseRect(ox, oy, 16, 16, new Color(0.30f, 0.30f, 0.29f), 0.03f, seed);
                if (v % 2 == 0) c.Ellipse(ox + rng.Range(4, 11), oy + rng.Range(4, 11), 3, 2, new Color(0.18f, 0.17f, 0.16f, 0.5f));
                if (v == 3) c.Crack(ox + 3, oy + 2, 12, new Color(0.15f, 0.15f, 0.15f), rng, ox, oy, ox + 15, oy + 15);
                break;
            case GF.Grass:
                c.NoiseRect(ox, oy, 16, 16, new Color(0.14f, 0.19f, 0.11f), 0.035f, seed);
                for (int k = 0; k < 22; k++)
                {
                    int x = rng.Range(0, 15), y = rng.Range(1, 15);
                    var g = rng.Chance(0.5f) ? new Color(0.22f, 0.29f, 0.15f) : new Color(0.09f, 0.13f, 0.07f);
                    c.Set(ox + x, oy + y, g); c.Set(ox + x, oy + y - 1, g.Darkened(0.2f));
                }
                break;
            case GF.Dirt:
                c.NoiseRect(ox, oy, 16, 16, new Color(0.23f, 0.19f, 0.14f), 0.04f, seed);
                for (int k = 0; k < 7; k++) c.Set(ox + rng.Range(0, 15), oy + rng.Range(0, 15), new Color(0.36f, 0.33f, 0.28f));
                break;
            case GF.ParkLine:
                Asphalt(c, ox, oy, seed, rng, 0.15f);
                if (v == 0) for (int y = 0; y < 16; y++) c.Set(ox, oy + y, Worn(new Color(0.6f, 0.6f, 0.56f), 0, y, seed));
                else for (int x = 0; x < 16; x++) c.Set(ox + x, oy, Worn(new Color(0.6f, 0.6f, 0.56f), x, 0, seed));
                break;
            case GF.Plaza:
                for (int y = 0; y < 16; y++)
                    for (int x = 0; x < 16; x++)
                    {
                        int bx = (x + ((y / 4) % 2) * 2) / 4;
                        float n = Rng.Hash01(bx + v * 5, y / 4, seed) * 0.06f;
                        bool joint = (y % 4 == 3) || ((x + ((y / 4) % 2) * 2) % 4 == 3);
                        c.Set(ox + x, oy + y, joint ? new Color(0.2f, 0.19f, 0.18f) : new Color(0.33f + n, 0.31f + n, 0.28f + n));
                    }
                break;
            case GF.Alley:
                c.NoiseRect(ox, oy, 16, 16, new Color(0.19f, 0.19f, 0.18f), 0.03f, seed);
                if (v % 2 == 1) c.Ellipse(ox + 8, oy + 9, 5, 3, new Color(0.08f, 0.09f, 0.1f, 0.6f));
                if (v >= 2) c.Crack(ox + 2, oy + 4, 10, new Color(0.08f, 0.08f, 0.08f), rng, ox, oy, ox + 15, oy + 15);
                break;
            case GF.HospitalTile: Tiles(c, ox, oy, 8, new Color(0.56f, 0.62f, 0.64f), new Color(0.42f, 0.48f, 0.5f), seed, v); break;
            case GF.Linoleum: Tiles(c, ox, oy, 16, new Color(0.43f, 0.45f, 0.41f), new Color(0.33f, 0.35f, 0.32f), seed, v); break;
            case GF.Bath: Tiles(c, ox, oy, 4, new Color(0.50f, 0.60f, 0.64f), new Color(0.38f, 0.46f, 0.5f), seed, v); break;
            case GF.Kitchen:
                for (int y = 0; y < 16; y++)
                    for (int x = 0; x < 16; x++)
                    {
                        bool w = ((x / 4) + (y / 4)) % 2 == 0;
                        float n = Rng.Hash01(x, y, seed) * 0.03f;
                        c.Set(ox + x, oy + y, w ? new Color(0.58f + n, 0.58f + n, 0.55f + n) : new Color(0.2f + n, 0.2f + n, 0.22f + n));
                    }
                break;
            case GF.Marble:
                c.NoiseRect(ox, oy, 16, 16, new Color(0.62f, 0.60f, 0.55f), 0.02f, seed);
                c.Crack(ox + rng.Range(0, 6), oy + rng.Range(0, 15), 14, new Color(0.48f, 0.46f, 0.43f), rng, ox, oy, ox + 15, oy + 15);
                c.HLine(ox, ox + 15, oy + 15, new Color(0.5f, 0.48f, 0.45f));
                c.VLine(ox + 15, oy, oy + 15, new Color(0.5f, 0.48f, 0.45f));
                break;
            case GF.Parquet:
                // Lames larges de chêne clair posées à l'anglaise : joints discrets, veinage léger, teinte par lame.
                for (int y = 0; y < 16; y++)
                {
                    int row = y / 4;
                    int off = (row * 5 + v * 4) % 16;
                    for (int x = 0; x < 16; x++)
                    {
                        int px = (x + off) % 16;
                        float tone = (Rng.Hash01(row * 5 + (px < 15 ? 0 : 1) + v * 11, row, seed) - 0.5f) * 0.07f;
                        float grain = (Rng.Hash01(x / 3, y, seed + 5) - 0.5f) * 0.025f;
                        float n = tone + grain;
                        var col = new Color(0.50f + n, 0.36f + n * 0.85f, 0.22f + n * 0.6f);
                        if (y % 4 == 3) col = col.Darkened(0.16f);            // joint entre deux lames
                        else if (px == 15) col = col.Darkened(0.22f);         // about de lame
                        else if (y % 4 == 0) col = col.Lightened(0.05f);      // arête éclairée
                        c.Set(ox + x, oy + y, col);
                    }
                }
                break;
            case GF.Carpet:
                // Moquette bouclée : trame fine, sans le brun sale d'origine.
                for (int y = 0; y < 16; y++)
                    for (int x = 0; x < 16; x++)
                    {
                        float n = (Rng.Hash01(x, y, seed) - 0.5f) * 0.035f + ((x + y) % 2 == 0 ? 0.012f : -0.012f);
                        c.Set(ox + x, oy + y, new Color(0.36f + n, 0.31f + n, 0.33f + n));
                    }
                break;
            case GF.OfficeCarpet:
                for (int y = 0; y < 16; y++)
                    for (int x = 0; x < 16; x++)
                    {
                        bool alt = ((x / 8) + (y / 8)) % 2 == 0;
                        float n = (Rng.Hash01(x, y, seed) - 0.5f) * 0.04f;
                        c.Set(ox + x, oy + y, alt ? new Color(0.27f + n, 0.29f + n, 0.32f + n) : new Color(0.24f + n, 0.26f + n, 0.29f + n));
                    }
                break;
            case GF.Warehouse:
                c.NoiseRect(ox, oy, 16, 16, new Color(0.35f, 0.34f, 0.32f), 0.025f, seed);
                if (v == 1) c.Ellipse(ox + 6, oy + 10, 4, 3, new Color(0.12f, 0.12f, 0.12f, 0.55f));
                if (v == 2) c.HLine(ox, ox + 15, oy + 2, new Color(0.55f, 0.48f, 0.15f));
                c.HLine(ox, ox + 15, oy + 15, new Color(0.28f, 0.27f, 0.26f));
                break;
            case GF.Rubble:
                c.NoiseRect(ox, oy, 16, 16, new Color(0.27f, 0.26f, 0.25f), 0.04f, seed);
                for (int k = 0; k < 8; k++)
                {
                    int x = rng.Range(0, 13), y = rng.Range(0, 13);
                    var col = rng.Chance(0.5f) ? new Color(0.42f, 0.24f, 0.18f) : new Color(0.45f, 0.44f, 0.41f);
                    c.Rect(ox + x, oy + y, rng.Range(1, 3), rng.Range(1, 2), col);
                }
                break;
        }
    }

    private static Color Worn(Color c, int x, int y, int seed)
    {
        float w = Rng.Hash01(x * 3, y * 7, seed + 99);
        return w < 0.25f ? c.Darkened(0.35f) : c;
    }

    private static void Asphalt(PixelCanvas c, int ox, int oy, int seed, Rng rng, float specks)
    {
        for (int y = 0; y < 16; y++)
            for (int x = 0; x < 16; x++)
            {
                float lowF = Rng.Noise2D((ox + x) / 5f, (oy + y) / 5f, seed) * 0.025f;
                float n = (Rng.Hash01(x, y, seed) - 0.5f) * 0.03f + lowF;
                c.Set(ox + x, oy + y, new Color(AsphaltC.R + n, AsphaltC.G + n, AsphaltC.B + n));
            }
        int count = (int)(specks * 20);
        for (int k = 0; k < count; k++)
            c.Set(ox + rng.Range(0, 15), oy + rng.Range(0, 15), rng.Chance(0.5f) ? new Color(0.28f, 0.28f, 0.29f) : new Color(0.13f, 0.13f, 0.14f));
    }

    private static void Tiles(PixelCanvas c, int ox, int oy, int size, Color fill, Color grout, int seed, int v)
    {
        for (int y = 0; y < 16; y++)
            for (int x = 0; x < 16; x++)
            {
                bool g = x % size == size - 1 || y % size == size - 1;
                float n = Rng.Hash01(x / size + v * 3, y / size, seed) * 0.035f + (Rng.Hash01(x, y, seed) - 0.5f) * 0.02f;
                c.Set(ox + x, oy + y, g ? grout : new Color(fill.R + n, fill.G + n, fill.B + n));
            }
        if (v == 3) c.Ellipse(ox + 9, oy + 6, 3, 2, new Color(0.25f, 0.05f, 0.04f, 0.5f)); // vieille tache
    }

    /// <summary>Trottoir en dalles ; <paramref name="mask"/> = côtés bordés par la chaussée (N=1,E=2,S=4,W=8) → bordure.</summary>
    private static void Sidewalk(PixelCanvas c, int ox, int oy, int mask, int seed, Rng rng)
    {
        for (int y = 0; y < 16; y++)
            for (int x = 0; x < 16; x++)
            {
                bool joint = x % 8 == 7 || y % 8 == 7;
                float n = Rng.Hash01(x / 8 + mask, y / 8, seed) * 0.04f + (Rng.Hash01(x, y, seed) - 0.5f) * 0.025f;
                c.Set(ox + x, oy + y, joint ? new Color(0.27f, 0.275f, 0.28f) : new Color(0.37f + n, 0.375f + n, 0.38f + n));
            }
        if (Rng.Hash01(mask, 3, seed) > 0.6f)
            c.Crack(ox + 4, oy + 4, 7, new Color(0.2f, 0.2f, 0.2f), rng, ox, oy, ox + 15, oy + 15);
        var curbTop = new Color(0.52f, 0.52f, 0.5f);
        var curbShadow = new Color(0.12f, 0.12f, 0.13f);
        if ((mask & 1) != 0) { c.HLine(ox, ox + 15, oy + 1, curbTop); c.HLine(ox, ox + 15, oy, curbShadow); }
        if ((mask & 4) != 0) { c.HLine(ox, ox + 15, oy + 13, curbTop); c.HLine(ox, ox + 15, oy + 14, new Color(0.42f, 0.42f, 0.41f)); c.HLine(ox, ox + 15, oy + 15, curbShadow); }
        if ((mask & 2) != 0) { c.VLine(ox + 14, oy, oy + 15, curbTop); c.VLine(ox + 15, oy, oy + 15, curbShadow); }
        if ((mask & 8) != 0) { c.VLine(ox + 1, oy, oy + 15, curbTop); c.VLine(ox, oy, oy + 15, curbShadow); }
    }
}
