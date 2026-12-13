using System;
using System.Collections.Generic;
using Godot;

namespace Ketchup.Art;

/// <summary>
/// Atlas unique pour tous les sprites du monde (structures, mobilier, véhicules) :
/// une seule texture = batching 2D maximal dans le conteneur Y-Sort.
/// </summary>
public static class SpriteAtlas
{
    private sealed class Pending { public string Key; public PixelCanvas Canvas; }

    private static readonly List<Pending> _pending = new();
    private static readonly Dictionary<string, Rect2> _regions = new();

    public static Texture2D Texture { get; private set; }

    public static void Add(string key, PixelCanvas canvas) => _pending.Add(new Pending { Key = key, Canvas = canvas });

    public static bool Has(string key) => _regions.ContainsKey(key);

    public static Rect2 Region(string key)
    {
        if (_regions.TryGetValue(key, out var r)) return r;
        GD.PushWarning($"SpriteAtlas: région inconnue '{key}'");
        return new Rect2(0, 0, 1, 1);
    }

    /// <summary>Empaquette tous les sprites en étagères (shelf packing) avec 1 px de marge.</summary>
    public static void Build()
    {
        const int width = 1024;
        _pending.Sort((a, b) => b.Canvas.H.CompareTo(a.Canvas.H));
        int x = 0, y = 0, shelfH = 0;
        var placed = new List<(Pending p, int x, int y)>();
        foreach (var p in _pending)
        {
            int w = p.Canvas.W + 2, h = p.Canvas.H + 2;
            if (x + w > width) { x = 0; y += shelfH; shelfH = 0; }
            placed.Add((p, x + 1, y + 1));
            x += w;
            shelfH = Math.Max(shelfH, h);
        }
        int height = (int)Math.Pow(2, Math.Ceiling(Math.Log2(Math.Max(16, y + shelfH))));
        var atlas = new PixelCanvas(width, height);
        _regions.Clear();
        foreach (var (p, px, py) in placed)
        {
            atlas.Blit(p.Canvas, 0, 0, p.Canvas.W, p.Canvas.H, px, py);
            _regions[p.Key] = new Rect2(px, py, p.Canvas.W, p.Canvas.H);
        }
        Texture = atlas.ToTexture();
        _pending.Clear();
    }
}
