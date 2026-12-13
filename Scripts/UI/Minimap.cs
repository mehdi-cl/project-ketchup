using Godot;
using Ketchup.Art;
using Ketchup.Gameplay;
using Ketchup.Horde;
using Ketchup.World;

namespace Ketchup.UI;

/// <summary>
/// Minimap temps réel (contrôle personnalisé) : tracé organique des rues et bâtiments, barricades,
/// cônes de vision des soldats (vert), densité de la horde (rouge), cadre de la caméra. Clic = déplacer la caméra.
/// </summary>
public partial class Minimap : Control
{
    public CityGrid Grid;
    public HordeManager Horde;
    public SquadController Squad;
    public Camera2D Cam;
    public Vector2 FlarePos;

    private Image _baseImg, _hordeImg;
    private ImageTexture _baseTex, _hordeTex;
    private byte[] _base, _hordePx, _density;
    private float _baseT, _hordeT;

    public override void _Ready()
    {
        MouseFilter = MouseFilterEnum.Stop;
        TextureFilter = TextureFilterEnum.Linear;
    }

    public void Init()
    {
        int w = Grid.W, h = Grid.H;
        _base = new byte[w * h * 4];
        _hordePx = new byte[w * h * 4];
        _density = new byte[w * h];
        _baseImg = Image.CreateFromData(w, h, false, Image.Format.Rgba8, _base);
        _hordeImg = Image.CreateFromData(w, h, false, Image.Format.Rgba8, _hordePx);
        _baseTex = ImageTexture.CreateFromImage(_baseImg);
        _hordeTex = ImageTexture.CreateFromImage(_hordeImg);
        RebuildBase();
    }

    /// <summary>Outil de test (--dump-map) : plan de la ville en PNG, 4 px par cellule.</summary>
    public void SaveBase(string path)
    {
        var img = (Image)_baseImg.Duplicate();
        img.Resize(img.GetWidth() * 4, img.GetHeight() * 4, Image.Interpolation.Nearest);
        img.SavePng(path);
    }

    private void RebuildBase()
    {
        int w = Grid.W, h = Grid.H;
        for (int i = 0; i < w * h; i++)
        {
            Color c = GroundTiles.MiniColor[(int)Grid.GroundFam[i]];
            if (Grid.BuildingId[i] >= 0) c = c.Lerp(new Color(0.35f, 0.35f, 0.38f), 0.5f);
            var s = Grid.Structs[i];
            if (s != null)
            {
                if (s.State == StructState.Destroyed) c = new Color(0.45f, 0.3f, 0.25f);
                else c = s.Kind switch
                {
                    StructKind.Wall => new Color(0.75f, 0.75f, 0.72f),
                    StructKind.Door => new Color(0.6f, 0.42f, 0.25f),
                    StructKind.Window => new Color(0.4f, 0.6f, 0.75f),
                    StructKind.Fence => new Color(0.45f, 0.47f, 0.5f),
                    StructKind.Bars => new Color(0.5f, 0.5f, 0.55f),
                    _ => new Color(0.95f, 0.75f, 0.2f), // barricades du joueur
                };
                if (s.Boarded) c = new Color(0.95f, 0.75f, 0.2f);
            }
            else if (Grid.PropBlock[i] != 0) c = c.Darkened(0.35f);
            c = c.Lightened(0.08f);
            _base[i * 4] = (byte)(c.R * 255); _base[i * 4 + 1] = (byte)(c.G * 255); _base[i * 4 + 2] = (byte)(c.B * 255); _base[i * 4 + 3] = 255;
        }
        _baseImg.SetData(w, h, false, Image.Format.Rgba8, _base);
        _baseTex.Update(_baseImg);
    }

    public override void _Process(double delta)
    {
        if (Grid == null) return;
        float dt = (float)delta;
        _baseT -= dt; _hordeT -= dt;
        if (Grid.MinimapDirty && _baseT <= 0) { Grid.MinimapDirty = false; _baseT = 0.4f; RebuildBase(); }
        if (_hordeT <= 0 && Horde != null)
        {
            _hordeT = 0.2f;
            Horde.FillDensity(_density);
            for (int i = 0; i < _density.Length; i++)
            {
                int d = _density[i];
                int o = i * 4;
                if (d == 0) { _hordePx[o + 3] = 0; continue; }
                _hordePx[o] = 255; _hordePx[o + 1] = (byte)(40 - Mathf.Min(d, 8) * 4); _hordePx[o + 2] = 30;
                _hordePx[o + 3] = (byte)Mathf.Min(255, 150 + d * 25);
            }
            _hordeImg.SetData(Grid.W, Grid.H, false, Image.Format.Rgba8, _hordePx);
            _hordeTex.Update(_hordeImg);
        }
        QueueRedraw();
    }

    private Vector2 ToMini(Vector2 world) => new(world.X / (Grid.W * 16f) * Size.X, world.Y / (Grid.H * 16f) * Size.Y);

    public override void _Draw()
    {
        if (Grid == null) return;
        var r = new Rect2(Vector2.Zero, Size);
        DrawRect(r.Grow(2), new Color(0, 0, 0, 0.75f));
        DrawTextureRect(_baseTex, r, false, new Color(0.8f, 0.8f, 0.85f));
        DrawTextureRect(_hordeTex, r, false);

        // Fusée
        DrawCircle(ToMini(FlarePos), 1.5f, new Color(1f, 0.2f, 0.15f));

        if (Squad != null)
            foreach (var s in Squad.Soldiers)
            {
                if (!s.Alive) continue;
                var p = ToMini(s.GlobalPosition);
                float len = s.Range / (Grid.W * 16f) * Size.X;
                float half = Mathf.DegToRad(27f);
                var a = p + Vector2.FromAngle(s.AimAngle - half) * len;
                var b = p + Vector2.FromAngle(s.AimAngle + half) * len;
                DrawColoredPolygon(new[] { p, a, b }, new Color(0.3f, 1f, 0.4f, 0.28f));
                DrawRect(new Rect2(p - Vector2.One, new Vector2(2, 2)), s.Selected ? new Color(0.6f, 1f, 0.6f) : new Color(0.2f, 0.9f, 0.3f));
            }
        if (Cam != null)
        {
            var vs = GetViewport().GetVisibleRect().Size / Cam.Zoom;
            var tl = ToMini(Cam.GetScreenCenterPosition() - vs / 2);
            var br = ToMini(Cam.GetScreenCenterPosition() + vs / 2);
            DrawRect(new Rect2(tl, br - tl), new Color(1, 1, 1, 0.7f), false, 1f);
        }
        DrawRect(r, new Color(0.5f, 0.52f, 0.5f), false, 1f);
    }

    public override void _GuiInput(InputEvent e)
    {
        if (Grid == null) return;
        if (e is InputEventMouseButton mb && mb.Pressed)
        {
            // Clic droit sur la minimap : envoyer l'escouade (rez-de-chaussée). Le clic gauche est absorbé (pas de tir).
            if (mb.ButtonIndex == MouseButton.Right && Squad != null)
            {
                var lp = GetLocalMousePosition();
                Squad.IssueMove(new Vector2I((int)(lp.X / Size.X * Grid.W), (int)(lp.Y / Size.Y * Grid.H)), 0);
            }
            AcceptEvent();
        }
    }
}
