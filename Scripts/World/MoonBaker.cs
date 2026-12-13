using System;
using Godot;
using Ketchup.Art;

namespace Ketchup.World;

/// <summary>
/// Clair de lune directionnel, « cuit » par étage dans une texture de lumière (2 px par texel) portée par un PointLight2D
/// sans ombre : contrairement aux ombres 2D du moteur (infinies, sans notion de hauteur), on tient compte ici de la hauteur
/// des volumes. La lune est basse au sud-ouest :
/// <list type="bullet">
/// <item>les ombres portées partent vers le nord-est, longues en proportion du nombre d'étages (un gratte-ciel barre tout un quartier) ;</item>
/// <item>l'intérieur des bâtiments ne reçoit rien, sauf une flaque de lumière derrière les fenêtres et brèches tournées vers la lune ;</item>
/// <item>les faces sud des murs prennent la lumière du sol situé à leur pied.</item>
/// </list>
/// Comme c'est une vraie lumière, elle éclaire aussi les sprites (murs, véhicules, soldats, horde), pas seulement le sol.
/// </summary>
public static class MoonBaker
{
    private const int T = 2;                    // pixels-monde par texel
    /// <summary>Sens de propagation de la lumière (monde, y vers le bas) : vers l'est-nord-est.</summary>
    private const float DirX = 1f, DirY = -0.75f;
    private const float Slope = 1.15f;          // longueur d'ombre / hauteur du volume
    private const float WindowReach = 30f;      // profondeur de la flaque de lumière derrière une fenêtre
    private const float CapGain = 0.9f;

    public static readonly Color MoonColor = new(0.60f, 0.72f, 1f);
    public const float MoonEnergy = 0.40f;
    public const float FaceGain = 0.85f;

    public static PointLight2D Bake(CityGrid g, int l, Rect2I? clip = null)
    {
        // Emprise : toute la carte au rez-de-chaussée, la boîte englobante des planchers aux étages.
        int cx0 = 0, cy0 = 0, cx1 = g.W - 1, cy1 = g.H - 1;
        if (l > 0)
        {
            cx0 = g.W; cy0 = g.H; cx1 = -1; cy1 = -1;
            int sx0 = clip?.Position.X ?? 0, sy0 = clip?.Position.Y ?? 0, sx1 = clip?.End.X ?? g.W, sy1 = clip?.End.Y ?? g.H;
            for (int y = sy0; y < sy1; y++)
                for (int x = sx0; x < sx1; x++)
                {
                    if (!g.Floor[g.Idx(x, y, l)]) continue;
                    cx0 = Math.Min(cx0, x); cx1 = Math.Max(cx1, x);
                    cy0 = Math.Min(cy0, y); cy1 = Math.Max(cy1, y);
                }
            if (cx1 < 0) return null;
            cy0 = Math.Max(0, cy0 - 1); // les faces des murs dépassent d'une cellule vers le nord
        }
        int n = 16 / T;
        int tw = (cx1 - cx0 + 1) * n, th = (cy1 - cy0 + 1) * n;
        var height = new float[tw * th];   // hauteur des volumes (px)
        var wall = new bool[tw * th];      // cloison opaque (arrête la lumière entrant par une fenêtre)
        var light = new float[tw * th];

        // ---------- volumes
        for (int y = cy0; y <= cy1; y++)
            for (int x = cx0; x <= cx1; x++)
            {
                int i = g.Idx(x, y, l);
                if (!g.Floor[i]) continue;
                int px = (x - cx0) * 16, py = (y - cy0) * 16;
                if (g.BuildingId[i] >= 0)
                {
                    int floors = 1;
                    while (l + floors < g.L && g.Floor[g.Idx(x, y, l + floors)]) floors++;
                    // Ombre plafonnée : avec la vraie hauteur des tours, toute la ville serait à l'ombre (et illisible).
                    Fill(height, tw, th, px, py, 16, 16, MathF.Min(GameConst.RoofHeight(floors), 70f));
                }
                var s = g.Structs[i];
                if (s != null && s.State != StructState.Destroyed)
                {
                    float h = s.Kind switch
                    {
                        StructKind.Wall or StructKind.Window or StructKind.Door => GameConst.WallHeight,
                        StructKind.Fence or StructKind.Bars => 5f, // ajouré : ombre légère
                        StructKind.Sandbags => 8f,
                        StructKind.BarbedWire => 0f,
                        _ => 14f,
                    };
                    bool opaque = s.Kind == StructKind.Wall || (s.Kind == StructKind.Door && !s.IsOpen) || (s.Kind == StructKind.Window && s.Boarded);
                    if (s.ShapeMask < 0)
                    {
                        Fill(height, tw, th, px, py, 16, 16, h);
                        if (opaque) Mark(wall, tw, th, px, py, 16, 16);
                    }
                    else foreach (var r in CityGrid.ThinRects(s.ShapeMask))
                    {
                        Fill(height, tw, th, px + r.Position.X, py + r.Position.Y, r.Size.X, r.Size.Y, h);
                        if (opaque) Mark(wall, tw, th, px + r.Position.X, py + r.Position.Y, r.Size.X, r.Size.Y);
                    }
                }
                else if (s == null && g.PropBlock[i] != 0)
                    Fill(height, tw, th, px + 2, py + 4, 12, 10, 6f); // mobilier, épaves : ombre courte
            }

        // ---------- ombres portées (rez-de-chaussée) : « altitude d'ombre » propagée colonne par colonne dans le sens de la lumière.
        // Chaque texel lit l'altitude un pas en amont (interpolée entre deux lignes), diminuée de la pente de la lune.
        if (l == 0)
        {
            var shade = new float[tw * th];
            float frac = -DirY / DirX;                                   // décalage vertical de l'amont, par colonne
            float drop = T * MathF.Sqrt(1 + frac * frac) / Slope;
            for (int tx = 0; tx < tw; tx++)
                for (int ty = 0; ty < th; ty++)
                {
                    int ti = ty * tw + tx;
                    float incoming = 0f;
                    if (tx > 0)
                    {
                        float a = shade[ti - 1];
                        float b = ty + 1 < th ? shade[ti - 1 + tw] : a;
                        incoming = MathF.Max(0f, a + (b - a) * frac - drop);
                    }
                    shade[ti] = MathF.Max(height[ti], incoming);
                    int cx = cx0 + tx / n, cy = cy0 + ty / n;
                    if (g.BuildingId[g.Idx(cx, cy, 0)] >= 0) continue;      // intérieur : pas de lune
                    light[ti] = 1f - Math.Clamp(incoming / 5f, 0f, 1f);     // pénombre douce sur 5 px d'altitude
                }
            // Adoucit les bords (la lune n'est pas ponctuelle), sans laisser la lumière baver à l'intérieur.
            Blur(light, tw, th, 2);
            for (int ty = 0; ty < th; ty++)
                for (int tx = 0; tx < tw; tx++)
                    if (g.BuildingId[g.Idx(cx0 + tx / n, cy0 + ty / n, 0)] >= 0) light[ty * tw + tx] = 0f;
        }

        // ---------- lumière entrant par les fenêtres et les brèches tournées vers la lune
        float dl = MathF.Sqrt(DirX * DirX + DirY * DirY);
        float ux = DirX / dl, uy = DirY / dl;
        for (int y = cy0; y <= cy1; y++)
            for (int x = cx0; x <= cx1; x++)
            {
                int i = g.Idx(x, y, l);
                var s = g.Structs[i];
                if (s == null || !s.Exterior || !g.Floor[i] || g.BuildingId[i] < 0) continue;
                bool open = (s.Kind == StructKind.Window && !s.Boarded) || s.State == StructState.Destroyed;
                if (!open) continue;
                // Face tournée vers la lune : voisin extérieur situé en amont, et lui-même éclairé.
                float outside = 0f;
                foreach (var (nx, ny) in new[] { (-1, 0), (0, 1), (1, 0), (0, -1) })
                {
                    if (-(nx * ux + ny * uy) < 0.3f || !g.In(x + nx, y + ny)) continue;
                    int k = g.Idx(x + nx, y + ny, l);
                    bool outdoor = l == 0 ? g.BuildingId[k] < 0 : !g.Floor[k];
                    if (!outdoor) continue;
                    float v = l == 0 ? Sample(light, tw, th, (x + nx - cx0) * 16 + 8, (y + ny - cy0) * 16 + 8) : 1f;
                    outside = MathF.Max(outside, v);
                }
                if (outside < 0.3f) continue;
                for (int v = 0; v < n; v++)
                    for (int u = 0; u < n; u++)
                    {
                        float sx = (x - cx0) * 16 + u * T + T * 0.5f, sy = (y - cy0) * 16 + v * T + T * 0.5f;
                        for (float d = 0; d <= WindowReach; d += T * 0.7f)
                        {
                            int tx = (int)((sx + ux * d) / T), ty = (int)((sy + uy * d) / T);
                            if (tx < 0 || ty < 0 || tx >= tw || ty >= th) break;
                            int cx = cx0 + tx / n, cy = cy0 + ty / n;
                            if (cx == x && cy == y) continue;               // encore dans l'embrasure
                            int ti = ty * tw + tx, ci = g.Idx(cx, cy, l);
                            if (wall[ti] || !g.Floor[ci] || g.BuildingId[ci] < 0) break;
                            float a = outside * (1f - d / WindowReach) * 1.25f;
                            light[ti] = MathF.Max(light[ti], MathF.Min(0.9f, a));
                        }
                    }
            }

        // ---------- murs : la face sud (dessinée au-dessus de l'empreinte) prend la lumière du sol à son pied,
        // le chapeau d'un mur nord-sud celle du côté le plus éclairé.
        var ground = (float[])light.Clone();
        for (int y = cy0; y <= cy1; y++)
            for (int x = cx0; x <= cx1; x++)
            {
                var s = g.Structs[g.Idx(x, y, l)];
                if (s == null || s.ShapeMask < 0 || s.State == StructState.Destroyed) continue;
                if (s.Kind is not (StructKind.Wall or StructKind.Window or StructKind.Door)) continue;
                int m = s.ShapeMask;
                int px = (x - cx0) * 16, py = (y - cy0) * 16;
                if (StructureArt.StandsUp(m))
                {
                    int x0 = (m & 8) != 0 ? 0 : 6, x1 = (m & 2) != 0 ? 16 : 10;
                    for (int fx = x0; fx < x1; fx += T)
                    {
                        float v = Sample(ground, tw, th, px + fx + 1, py + 13) * FaceGain;
                        for (int fy = 8 - (int)((GameConst.WallH(l) + 2) * GameConst.Up); fy < 10; fy += T) Set(light, tw, th, px + fx, py + fy, v);
                    }
                }
                else
                {
                    int y0 = (m & 1) != 0 ? 0 : 6, y1 = (m & 4) != 0 ? 16 : 10;
                    for (int fy = y0; fy < y1; fy += T)
                    {
                        float v = MathF.Max(Sample(ground, tw, th, px + 3, py + fy + 1), Sample(ground, tw, th, px + 13, py + fy + 1)) * CapGain;
                        for (int fx = 6; fx < 10; fx += T) Set(light, tw, th, px + fx, py + fy, v);
                    }
                }
            }

        var data = new byte[tw * th];
        bool any = false;
        for (int i = 0; i < data.Length; i++)
        {
            data[i] = (byte)(Math.Clamp(light[i], 0f, 1f) * 255f);
            any |= data[i] != 0;
        }
        if (!any) return null;
        var img = Image.CreateFromData(tw, th, false, Image.Format.L8, data);
        img.Convert(Image.Format.Rgba8);
        return new PointLight2D
        {
            Name = "Moon",
            Texture = ImageTexture.CreateFromImage(img),
            TextureScale = T,
            Position = new Vector2(cx0 * 16 + tw * T * 0.5f, cy0 * 16 + th * T * 0.5f),
            Color = MoonColor,
            Energy = MoonEnergy,
            ShadowEnabled = false,
            RangeItemCullMask = GameConst.LightLayer(l),
        };
    }

    private static float Sample(float[] a, int tw, int th, float px, float py)
    {
        int tx = (int)(px / T), ty = (int)(py / T);
        return tx < 0 || ty < 0 || tx >= tw || ty >= th ? 0f : a[ty * tw + tx];
    }

    private static void Set(float[] a, int tw, int th, int px, int py, float v)
    {
        if (px < 0 || py < 0) return;
        int tx = px / T, ty = py / T;
        if (tx < tw && ty < th) a[ty * tw + tx] = v;
    }

    private static void Fill(float[] a, int tw, int th, float px, float py, float w, float h, float v)
    {
        int x0 = Math.Max(0, (int)MathF.Floor(px / T)), y0 = Math.Max(0, (int)MathF.Floor(py / T));
        int x1 = Math.Min(tw, (int)MathF.Ceiling((px + w) / T)), y1 = Math.Min(th, (int)MathF.Ceiling((py + h) / T));
        for (int y = y0; y < y1; y++)
            for (int x = x0; x < x1; x++) a[y * tw + x] = MathF.Max(a[y * tw + x], v);
    }

    /// <summary>Flou boîte séparable, rayon r texels.</summary>
    private static void Blur(float[] a, int w, int h, int r)
    {
        var tmp = new float[a.Length];
        float inv = 1f / (2 * r + 1);
        for (int y = 0; y < h; y++)
        {
            float acc = 0; int row = y * w;
            for (int x = -r; x <= r; x++) acc += a[row + Math.Clamp(x, 0, w - 1)];
            for (int x = 0; x < w; x++)
            {
                tmp[row + x] = acc * inv;
                acc += a[row + Math.Min(w - 1, x + r + 1)] - a[row + Math.Max(0, x - r)];
            }
        }
        for (int x = 0; x < w; x++)
        {
            float acc = 0;
            for (int y = -r; y <= r; y++) acc += tmp[Math.Clamp(y, 0, h - 1) * w + x];
            for (int y = 0; y < h; y++)
            {
                a[y * w + x] = acc * inv;
                acc += tmp[Math.Min(h - 1, y + r + 1) * w + x] - tmp[Math.Max(0, y - r) * w + x];
            }
        }
    }

    private static void Mark(bool[] a, int tw, int th, float px, float py, float w, float h)
    {
        int x0 = Math.Max(0, (int)MathF.Floor(px / T)), y0 = Math.Max(0, (int)MathF.Floor(py / T));
        int x1 = Math.Min(tw, (int)MathF.Ceiling((px + w) / T)), y1 = Math.Min(th, (int)MathF.Ceiling((py + h) / T));
        for (int y = y0; y < y1; y++)
            for (int x = x0; x < x1; x++) a[y * tw + x] = true;
    }
}
