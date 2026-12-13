using System;
using Godot;

namespace Ketchup.World;

/// <summary>
/// Occlusion ambiante « cuite » par étage, au pied des murs et du mobilier : une texture LA8 à 2 px par texel,
/// filtrée linéairement, posée entre le sol et les entités. Les ombres portées sont celles du clair de lune
/// (<see cref="MoonBaker"/>), qui est une vraie lumière et tient compte de la hauteur des immeubles.
/// </summary>
public static class ShadowBaker
{
    private const int T = 2;                 // pixels-monde par texel
    private const float AoAlpha = 0.42f, MaxAlpha = 0.65f;

    public static Sprite2D Bake(CityGrid g, int l, Rect2I? clip = null)
    {
        // Emprise utile : toute la carte au rez-de-chaussée, seulement la boîte englobante des planchers aux étages
        // (une texture pleine carte par niveau coûterait ~3 Mo et ~100 ms chacune).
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
            cx0 = Math.Max(0, cx0 - 1); cy0 = Math.Max(0, cy0 - 1);
            cx1 = Math.Min(g.W - 1, cx1 + 1); cy1 = Math.Min(g.H - 1, cy1 + 1);
        }
        int ox = cx0 * 16, oy = cy0 * 16; // origine monde de la texture
        int tw = (cx1 - cx0 + 1) * 16 / T, th = (cy1 - cy0 + 1) * 16 / T;
        var height = new float[tw * th];
        var occ = new float[tw * th];
        var floor = new bool[tw * th];

        for (int y = cy0; y <= cy1; y++)
            for (int x = cx0; x <= cx1; x++)
            {
                int i = g.Idx(x, y, l);
                if (!g.Floor[i]) continue;
                int bx = (x - cx0) * 16 / T, by = (y - cy0) * 16 / T, n = 16 / T;
                for (int v = 0; v < n; v++)
                    for (int u = 0; u < n; u++) floor[(by + v) * tw + bx + u] = true;

                var s = g.Structs[i];
                if (s != null)
                {
                    float h = s.Kind switch
                    {
                        StructKind.Wall or StructKind.Window or StructKind.Door => GameConst.WallHeight,
                        StructKind.Fence or StructKind.Bars => 12f,
                        StructKind.Sandbags => 8f,
                        StructKind.BarbedWire => 0f,
                        _ => 14f,
                    };
                    if (s.Kind == StructKind.Door && s.IsOpen) h = 0f;
                    if (s.State == StructState.Destroyed) h = 2f;
                    if (h > 0f)
                    {
                        if (s.ShapeMask < 0) FillRect(height, occ, tw, x * 16 - ox, y * 16 - oy, 16, 16, h);
                        else foreach (var r in CityGrid.ThinRects(s.ShapeMask))
                                FillRect(height, occ, tw, x * 16 - ox + r.Position.X, y * 16 - oy + r.Position.Y, r.Size.X, r.Size.Y, h);
                    }
                }
                else if (g.PropBlock[i] != 0)
                    FillRect(height, occ, tw, x * 16 - ox + 3, y * 16 - oy + 5, 10, 9, 9f); // mobilier, épaves : volume bas
            }

        // occlusion ambiante : occupation floutée (≈ 6 px). Les ombres portées, elles, viennent du clair de lune (MoonBaker).
        Blur(occ, tw, th, 3);

        var data = new byte[tw * th * 2];
        for (int i = 0; i < tw * th; i++)
        {
            if (!floor[i]) continue;
            float a = MathF.Min(MaxAlpha, MathF.Min(1f, occ[i] * 1.6f) * AoAlpha);
            data[i * 2 + 1] = (byte)(a * 255f);
        }
        var img = Image.CreateFromData(tw, th, false, Image.Format.La8, data);
        return new Sprite2D
        {
            Name = "BakedShadows",
            Texture = ImageTexture.CreateFromImage(img),
            Centered = false,
            Position = new Vector2(ox, oy),
            Scale = new Vector2(T, T),
            TextureFilter = CanvasItem.TextureFilterEnum.Linear,
            LightMask = GameConst.LightLayer(l),
        };
    }

    private static void FillRect(float[] height, float[] occ, int tw, float px, float py, float w, float h, float hv)
    {
        int x0 = (int)MathF.Floor(px / T), y0 = (int)MathF.Floor(py / T);
        int x1 = (int)MathF.Ceiling((px + w) / T), y1 = (int)MathF.Ceiling((py + h) / T);
        int th = height.Length / tw;
        for (int y = Math.Max(0, y0); y < Math.Min(th, y1); y++)
            for (int x = Math.Max(0, x0); x < Math.Min(tw, x1); x++)
            {
                int i = y * tw + x;
                height[i] = MathF.Max(height[i], hv);
                occ[i] = 1f;
            }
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
}
