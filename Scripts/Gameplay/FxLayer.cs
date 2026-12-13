using System.Collections.Generic;
using Godot;

namespace Ketchup.Gameplay;

/// <summary>Effets éphémères dessinés dans le calque Overlay (toujours visibles dans le noir) : traçantes, flashs, étincelles, textes.</summary>
public partial class FxLayer : Node2D
{
    private struct TracerFx { public Vector2 A, B; public float T; }
    private struct Flash { public Vector2 P; public float Ang, T; }
    private struct Text { public Vector2 P; public string S; public Color C; public float T; }

    private readonly List<TracerFx> _tracers = new();
    private readonly List<Flash> _flashes = new();
    private readonly List<Flash> _sparks = new();
    private readonly List<Text> _texts = new();
    private Font _font;

    public override void _Ready() => _font = ThemeDB.FallbackFont;

    public void Tracer(Vector2 a, Vector2 b) => _tracers.Add(new TracerFx { A = a, B = b, T = 0.06f });
    public void MuzzleFlash(Vector2 p, float ang) => _flashes.Add(new Flash { P = p, Ang = ang, T = 0.05f });
    public void Spark(Vector2 p) => _sparks.Add(new Flash { P = p, Ang = GD.Randf() * Mathf.Tau, T = 0.12f });
    public void FloatText(Vector2 p, string s, Color c) => _texts.Add(new Text { P = p, S = s, C = c, T = 1.6f });

    public override void _Process(double delta)
    {
        float dt = (float)delta;
        Age(_tracers, dt, t => t.T, (t, v) => { t.T = v; return t; });
        Age(_flashes, dt, t => t.T, (t, v) => { t.T = v; return t; });
        Age(_sparks, dt, t => t.T, (t, v) => { t.T = v; return t; });
        for (int i = _texts.Count - 1; i >= 0; i--)
        {
            var t = _texts[i];
            t.T -= dt; t.P += new Vector2(0, -12f * dt);
            if (t.T <= 0) _texts.RemoveAt(i); else _texts[i] = t;
        }
        QueueRedraw();
    }

    private static void Age<T>(List<T> list, float dt, System.Func<T, float> get, System.Func<T, float, T> set)
    {
        for (int i = list.Count - 1; i >= 0; i--)
        {
            float v = get(list[i]) - dt;
            if (v <= 0) list.RemoveAt(i); else list[i] = set(list[i], v);
        }
    }

    public override void _Draw()
    {
        foreach (var t in _tracers)
        {
            float a = t.T / 0.06f;
            var mid = t.A.Lerp(t.B, 0.35f + 0.5f * (1 - a));
            DrawLine(mid, t.B.Lerp(mid, 0.5f), new Color(1f, 0.85f, 0.5f, 0.55f * a), 1f);
            DrawLine(t.A, mid, new Color(1f, 0.9f, 0.6f, 0.25f * a), 1f);
        }
        foreach (var f in _flashes)
        {
            var d = Vector2.FromAngle(f.Ang);
            var n = new Vector2(-d.Y, d.X);
            DrawColoredPolygon(new[] { f.P - n * 2f, f.P + d * 7f, f.P + n * 2f }, new Color(1f, 0.95f, 0.6f, 0.95f));
            DrawCircle(f.P, 2f, new Color(1f, 1f, 0.85f));
        }
        foreach (var s in _sparks)
        {
            float a = s.T / 0.12f;
            for (int k = 0; k < 3; k++)
            {
                var d = Vector2.FromAngle(s.Ang + k * 2.1f) * (1 - a) * 5f;
                DrawRect(new Rect2(s.P + d, Vector2.One), new Color(1f, 0.8f, 0.4f, a));
            }
        }
        foreach (var t in _texts)
        {
            float a = Mathf.Clamp(t.T / 0.5f, 0f, 1f);
            var c = t.C; c.A = a;
            var size = _font.GetStringSize(t.S, HorizontalAlignment.Left, -1, 8);
            DrawStringOutline(_font, t.P - new Vector2(size.X / 2, 0), t.S, HorizontalAlignment.Left, -1, 8, 2, new Color(0, 0, 0, a));
            DrawString(_font, t.P - new Vector2(size.X / 2, 0), t.S, HorizontalAlignment.Left, -1, 8, c);
        }
    }
}
