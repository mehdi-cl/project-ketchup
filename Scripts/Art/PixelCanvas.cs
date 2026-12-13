using System;
using Godot;

namespace Ketchup.Art;

/// <summary>
/// Tampon RGBA8 en mémoire managée. Tout le pixel-art procédural est dessiné ici, puis converti en
/// <see cref="Image"/> en un seul appel (évite des millions d'appels interop Image.SetPixel).
/// </summary>
public sealed class PixelCanvas
{
    public readonly int W, H;
    public readonly byte[] Data;

    public PixelCanvas(int w, int h)
    {
        W = w; H = h;
        Data = new byte[w * h * 4];
    }

    public bool In(int x, int y) => (uint)x < (uint)W && (uint)y < (uint)H;

    public void Set(int x, int y, Color c)
    {
        if (!In(x, y)) return;
        int i = (y * W + x) * 4;
        Data[i] = (byte)(Mathf.Clamp(c.R, 0, 1) * 255f + 0.5f);
        Data[i + 1] = (byte)(Mathf.Clamp(c.G, 0, 1) * 255f + 0.5f);
        Data[i + 2] = (byte)(Mathf.Clamp(c.B, 0, 1) * 255f + 0.5f);
        Data[i + 3] = (byte)(Mathf.Clamp(c.A, 0, 1) * 255f + 0.5f);
    }

    public Color Get(int x, int y)
    {
        if (!In(x, y)) return new Color(0, 0, 0, 0);
        int i = (y * W + x) * 4;
        return new Color(Data[i] / 255f, Data[i + 1] / 255f, Data[i + 2] / 255f, Data[i + 3] / 255f);
    }

    /// <summary>Mélange alpha "over".</summary>
    public void Blend(int x, int y, Color c)
    {
        if (!In(x, y) || c.A <= 0f) return;
        if (c.A >= 1f) { Set(x, y, c); return; }
        Color d = Get(x, y);
        float a = c.A + d.A * (1 - c.A);
        if (a <= 0) return;
        Color o = new(
            (c.R * c.A + d.R * d.A * (1 - c.A)) / a,
            (c.G * c.A + d.G * d.A * (1 - c.A)) / a,
            (c.B * c.A + d.B * d.A * (1 - c.A)) / a, a);
        Set(x, y, o);
    }

    /// <summary>Multiplie la luminosité d'un pixel existant (garde l'alpha).</summary>
    public void Shade(int x, int y, float f)
    {
        if (!In(x, y)) return;
        Color d = Get(x, y);
        if (d.A <= 0) return;
        Set(x, y, new Color(d.R * f, d.G * f, d.B * f, d.A));
    }

    public void Rect(int x, int y, int w, int h, Color c)
    {
        for (int j = y; j < y + h; j++)
            for (int i = x; i < x + w; i++)
                Blend(i, j, c);
    }

    public void RectOutline(int x, int y, int w, int h, Color c)
    {
        for (int i = x; i < x + w; i++) { Blend(i, y, c); Blend(i, y + h - 1, c); }
        for (int j = y + 1; j < y + h - 1; j++) { Blend(x, j, c); Blend(x + w - 1, j, c); }
    }

    public void HLine(int x0, int x1, int y, Color c) { for (int x = x0; x <= x1; x++) Blend(x, y, c); }
    public void VLine(int x, int y0, int y1, Color c) { for (int y = y0; y <= y1; y++) Blend(x, y, c); }

    public void Line(int x0, int y0, int x1, int y1, Color c)
    {
        int dx = Math.Abs(x1 - x0), sx = x0 < x1 ? 1 : -1;
        int dy = -Math.Abs(y1 - y0), sy = y0 < y1 ? 1 : -1;
        int err = dx + dy;
        while (true)
        {
            Blend(x0, y0, c);
            if (x0 == x1 && y0 == y1) break;
            int e2 = 2 * err;
            if (e2 >= dy) { err += dy; x0 += sx; }
            if (e2 <= dx) { err += dx; y0 += sy; }
        }
    }

    public void Disc(float cx, float cy, float r, Color c)
    {
        int x0 = (int)MathF.Floor(cx - r), x1 = (int)MathF.Ceiling(cx + r);
        int y0 = (int)MathF.Floor(cy - r), y1 = (int)MathF.Ceiling(cy + r);
        for (int y = y0; y <= y1; y++)
            for (int x = x0; x <= x1; x++)
            {
                float dx = x + 0.5f - cx, dy = y + 0.5f - cy;
                if (dx * dx + dy * dy <= r * r) Blend(x, y, c);
            }
    }

    public void Ellipse(float cx, float cy, float rx, float ry, Color c)
    {
        int x0 = (int)MathF.Floor(cx - rx), x1 = (int)MathF.Ceiling(cx + rx);
        int y0 = (int)MathF.Floor(cy - ry), y1 = (int)MathF.Ceiling(cy + ry);
        for (int y = y0; y <= y1; y++)
            for (int x = x0; x <= x1; x++)
            {
                float dx = (x + 0.5f - cx) / rx, dy = (y + 0.5f - cy) / ry;
                if (dx * dx + dy * dy <= 1f) Blend(x, y, c);
            }
    }

    /// <summary>Remplit une zone avec une couleur de base modulée par du bruit par pixel.</summary>
    public void NoiseRect(int x, int y, int w, int h, Color baseC, float amount, int seed)
    {
        for (int j = y; j < y + h; j++)
            for (int i = x; i < x + w; i++)
            {
                float n = (Rng.Hash01(i, j, seed) - 0.5f) * 2f * amount;
                Set(i, j, new Color(baseC.R + n, baseC.G + n, baseC.B + n, baseC.A));
            }
    }

    /// <summary>Fissure : marche aléatoire de pixels sombres.</summary>
    public void Crack(int x, int y, int len, Color c, Rng rng, int x0 = 0, int y0 = 0, int x1 = int.MaxValue, int y1 = int.MaxValue)
    {
        int dx = rng.Range(-1, 1), dy = rng.Range(-1, 1);
        if (dx == 0 && dy == 0) dx = 1;
        for (int k = 0; k < len; k++)
        {
            if (x >= x0 && y >= y0 && x <= x1 && y <= y1) Blend(x, y, c);
            if (rng.Chance(0.35f)) dx = Math.Clamp(dx + rng.Range(-1, 1), -1, 1);
            if (rng.Chance(0.35f)) dy = Math.Clamp(dy + rng.Range(-1, 1), -1, 1);
            if (dx == 0 && dy == 0) dy = 1;
            x += dx; y += dy;
        }
    }

    public void Blit(PixelCanvas src, int sx, int sy, int w, int h, int dx, int dy, bool flipH = false)
    {
        for (int j = 0; j < h; j++)
            for (int i = 0; i < w; i++)
            {
                Color c = src.Get(sx + (flipH ? w - 1 - i : i), sy + j);
                if (c.A > 0) Set(dx + i, dy + j, c);
            }
    }

    /// <summary>Ajoute un contour sombre d'1 pixel autour des pixels opaques (lisibilité des sprites).</summary>
    public void Outline(int x, int y, int w, int h, Color c)
    {
        var mask = new bool[w * h];
        for (int j = 0; j < h; j++)
            for (int i = 0; i < w; i++)
                mask[j * w + i] = Get(x + i, y + j).A > 0.5f;
        for (int j = 0; j < h; j++)
            for (int i = 0; i < w; i++)
            {
                if (mask[j * w + i]) continue;
                bool n = (i > 0 && mask[j * w + i - 1]) || (i < w - 1 && mask[j * w + i + 1]) ||
                         (j > 0 && mask[(j - 1) * w + i]) || (j < h - 1 && mask[(j + 1) * w + i]);
                if (n) Set(x + i, y + j, c);
            }
    }

    public Image ToImage() => Image.CreateFromData(W, H, false, Image.Format.Rgba8, Data);
    public ImageTexture ToTexture() => ImageTexture.CreateFromImage(ToImage());
}
