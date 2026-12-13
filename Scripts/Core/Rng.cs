using System;
using System.Collections.Generic;

namespace Ketchup;

/// <summary>Générateur aléatoire déterministe (seedé) avec helpers de jeu.</summary>
public sealed class Rng
{
    private readonly Random _r;

    public Rng(int seed) { _r = new Random(seed); }

    public int Next(int maxExclusive) => _r.Next(maxExclusive);
    public int Range(int minInclusive, int maxInclusive) => _r.Next(minInclusive, maxInclusive + 1);
    public float Float() => (float)_r.NextDouble();
    public float Range(float min, float max) => min + (float)_r.NextDouble() * (max - min);
    public bool Chance(float p) => _r.NextDouble() < p;
    public float Signed() => (float)_r.NextDouble() * 2f - 1f;

    public T Pick<T>(IReadOnlyList<T> list) => list[_r.Next(list.Count)];

    public void Shuffle<T>(IList<T> list)
    {
        for (int i = list.Count - 1; i > 0; i--)
        {
            int j = _r.Next(i + 1);
            (list[i], list[j]) = (list[j], list[i]);
        }
    }

    /// <summary>Hash entier rapide (sans état) pour le bruit de valeur et les variations par cellule.</summary>
    public static uint Hash(int x, int y, int seed)
    {
        unchecked
        {
            uint h = (uint)seed * 374761393u + (uint)x * 668265263u + (uint)y * 2246822519u;
            h = (h ^ (h >> 13)) * 1274126177u;
            return h ^ (h >> 16);
        }
    }

    public static float Hash01(int x, int y, int seed) => (Hash(x, y, seed) & 0xFFFFFF) / 16777215f;

    /// <summary>Bruit de valeur 1D lissé (pour faire varier la largeur des trottoirs, etc.).</summary>
    public static float Noise1D(float t, int seed)
    {
        int i = (int)MathF.Floor(t);
        float f = t - i;
        float a = Hash01(i, 0, seed), b = Hash01(i + 1, 0, seed);
        f = f * f * (3 - 2 * f);
        return a + (b - a) * f;
    }

    /// <summary>Bruit de valeur 2D lissé.</summary>
    public static float Noise2D(float x, float y, int seed)
    {
        int ix = (int)MathF.Floor(x), iy = (int)MathF.Floor(y);
        float fx = x - ix, fy = y - iy;
        fx = fx * fx * (3 - 2 * fx);
        fy = fy * fy * (3 - 2 * fy);
        float a = Hash01(ix, iy, seed), b = Hash01(ix + 1, iy, seed);
        float c = Hash01(ix, iy + 1, seed), d = Hash01(ix + 1, iy + 1, seed);
        return (a + (b - a) * fx) * (1 - fy) + (c + (d - c) * fx) * fy;
    }
}
