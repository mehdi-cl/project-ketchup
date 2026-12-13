using System.Linq;
using Godot;
using Ketchup.Art;
using Ketchup.Gameplay;
using Ketchup.Horde;
using Ketchup.World;

namespace Ketchup.UI;

/// <summary>
/// HUD minimaliste : en bas à gauche, 4 portraits + barres de vie (TextureProgressBar), munitions du soldat actif
/// (icônes de balles + compteur 30/120) et matériaux ; en haut à droite, la minimap ; infos et aide en haut à gauche.
/// </summary>
public partial class Hud : CanvasLayer
{
    public SquadController Squad;
    public HordeManager Horde;
    public BuildManager Build;
    public CityGrid Grid;
    public int Seed;

    private readonly TextureRect[] _portraits = new TextureRect[4];
    private readonly TextureProgressBar[] _bars = new TextureProgressBar[4];
    private readonly ColorRect[] _selFrames = new ColorRect[4];
    private readonly Label[] _num = new Label[4];
    private Label _ammo, _mats, _info, _mode, _help, _center;
    private AmmoStrip _strip;
    private Minimap _minimap;
    private float _infoT;
    private bool _showHelp = true;

    public Minimap Minimap => _minimap;

    private static LabelSettings LS(int size, Color c) => new() { FontSize = size, FontColor = c, OutlineSize = 3, OutlineColor = new Color(0, 0, 0, 0.9f) };

    public override void _Ready()
    {
        Layer = 10;
        var root = new Control { Name = "Root", MouseFilter = Control.MouseFilterEnum.Ignore };
        root.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        AddChild(root);

        // ---------- bas gauche
        var panel = new ColorRect { Color = new Color(0.02f, 0.03f, 0.04f, 0.72f), Position = new Vector2(4, 360 - 38), Size = new Vector2(212, 34), MouseFilter = Control.MouseFilterEnum.Ignore };
        root.AddChild(panel);
        var under = Solid(new Color(0.15f, 0.04f, 0.04f));
        var prog = Solid(Colors.White);
        for (int i = 0; i < 4; i++)
        {
            float x = 4 + i * 24;
            _selFrames[i] = new ColorRect { Color = new Color(0.4f, 1f, 0.5f), Position = new Vector2(x - 1, 2), Size = new Vector2(22, 22), Visible = false, MouseFilter = Control.MouseFilterEnum.Ignore };
            panel.AddChild(_selFrames[i]);
            _portraits[i] = new TextureRect { Texture = CharacterArt.Portraits[i], Position = new Vector2(x, 3), Size = new Vector2(20, 20), MouseFilter = Control.MouseFilterEnum.Ignore };
            panel.AddChild(_portraits[i]);
            _bars[i] = new TextureProgressBar
            {
                TextureUnder = under, TextureProgress = prog, NinePatchStretch = true,
                Position = new Vector2(x, 26), Size = new Vector2(20, 4), MinValue = 0, MaxValue = 100, Value = 100,
                MouseFilter = Control.MouseFilterEnum.Ignore,
            };
            panel.AddChild(_bars[i]);
            _num[i] = new Label { Text = (i + 1).ToString(), Position = new Vector2(x + 1, 1), LabelSettings = LS(7, new Color(1, 1, 1, 0.85f)), MouseFilter = Control.MouseFilterEnum.Ignore };
            panel.AddChild(_num[i]);
        }
        _strip = new AmmoStrip { Position = new Vector2(102, 4), Size = new Vector2(64, 14), MouseFilter = Control.MouseFilterEnum.Ignore };
        panel.AddChild(_strip);
        _ammo = new Label { Position = new Vector2(102, 15), LabelSettings = LS(9, new Color(0.95f, 0.9f, 0.75f)), MouseFilter = Control.MouseFilterEnum.Ignore };
        panel.AddChild(_ammo);
        panel.AddChild(new TextureRect { Texture = CharacterArt.PlankIcon, Position = new Vector2(170, 6), Size = new Vector2(10, 8), MouseFilter = Control.MouseFilterEnum.Ignore });
        _mats = new Label { Position = new Vector2(182, 2), LabelSettings = LS(9, new Color(0.9f, 0.75f, 0.5f)), MouseFilter = Control.MouseFilterEnum.Ignore };
        panel.AddChild(_mats);

        // ---------- haut droite : minimap
        _minimap = new Minimap { Position = new Vector2(640 - 4 - 110, 6), Size = new Vector2(110, 80) };
        root.AddChild(_minimap);

        // ---------- haut gauche : infos / aide
        _info = new Label { Position = new Vector2(6, 4), LabelSettings = LS(8, new Color(0.85f, 0.88f, 0.9f)), MouseFilter = Control.MouseFilterEnum.Ignore };
        root.AddChild(_info);
        _help = new Label
        {
            Position = new Vector2(6, 16), LabelSettings = LS(7, new Color(0.75f, 0.8f, 0.85f, 0.9f)), MouseFilter = Control.MouseFilterEnum.Ignore,
            Text = "ZQSD : se déplacer   Souris : viser   Clic G : tirer   R : recharger   C : fusil / silencieux (toute l'escouade)   Escaliers : à pied   Ascenseur : E / A\n" +
                   "Escouade : 1-3 sélection (Maj = ajout, ² = tous, Ctrl+glisser)   Clic D : envoyer   F : suivez-moi   Espace : tenez la position\n" +
                   "B : construction (molette/Tab, clic G)   Molette : zoom   PgUp/PgDn : étage affiché\n" +
                   "F5 : nouvelle ville   F2 : capture   H : aide",
        };
        root.AddChild(_help);
        _mode = new Label { Position = new Vector2(0, 360 - 56), Size = new Vector2(640, 12), HorizontalAlignment = HorizontalAlignment.Center, LabelSettings = LS(9, new Color(1f, 0.85f, 0.4f)), MouseFilter = Control.MouseFilterEnum.Ignore };
        root.AddChild(_mode);
        _center = new Label { Position = new Vector2(0, 150), Size = new Vector2(640, 40), HorizontalAlignment = HorizontalAlignment.Center, LabelSettings = LS(16, new Color(1f, 0.3f, 0.25f)), Visible = false, MouseFilter = Control.MouseFilterEnum.Ignore };
        root.AddChild(_center);
    }

    private static ImageTexture Solid(Color c)
    {
        var p = new PixelCanvas(1, 1);
        p.Set(0, 0, c);
        return p.ToTexture();
    }

    public override void _UnhandledInput(InputEvent e)
    {
        if (e is InputEventKey k && k.Pressed && !k.Echo && k.PhysicalKeycode == Key.H)
        {
            _showHelp = !_showHelp;
            _help.Visible = _showHelp;
        }
    }

    public override void _Process(double delta)
    {
        if (Squad == null) return;
        for (int i = 0; i < 4 && i < Squad.Soldiers.Count; i++)
        {
            var s = Squad.Soldiers[i];
            _bars[i].Value = s.Hp;
            _bars[i].TintProgress = s.Hp > 60 ? new Color(0.35f, 0.85f, 0.35f) : s.Hp > 30 ? new Color(0.95f, 0.75f, 0.2f) : new Color(0.95f, 0.25f, 0.2f);
            _portraits[i].Modulate = s.Alive ? Colors.White : new Color(0.45f, 0.15f, 0.15f);
            _selFrames[i].Visible = s.Selected;
            _selFrames[i].Color = new Color(0.4f, 1f, 0.5f);
            if (s == Squad.Player) { _selFrames[i].Visible = s.Alive; _selFrames[i].Color = new Color(1f, 0.85f, 0.4f); }
            int mi = Squad.Mates.ToList().IndexOf(s);
            _num[i].Text = s == Squad.Player ? "Toi" : (mi + 1).ToString();
        }
        var leader = Squad.Leader;
        if (leader != null)
        {
            _ammo.Text = leader.Reloading ? $"--/{leader.Reserve}" : $"{leader.Mag}/{leader.Reserve}";
            _ammo.Text = (leader.Weapon == 1 ? "SIL " : "FUS ") + _ammo.Text + (Squad.WeaponsFree ? "  FEU" : "");
            _strip.Mag = leader.Reloading ? 0 : leader.Mag;
            _strip.MagSize = leader.MagSize;
            _strip.QueueRedraw();
        }
        _mats.Text = Squad.Materials.ToString();

        if (Build != null && Build.Active)
        {
            int k = (int)Build.Current;
            _mode.Text = $"CONSTRUCTION : {BuildManager.Names[k]} ({BuildManager.Costs[k]} mat.)" + (Build.LastError.Length > 0 ? $"  -  {Build.LastError}" : "");
        }
        else _mode.Text = Squad.Leader?.StairHint() ?? "";

        _infoT -= (float)delta;
        if (_infoT <= 0 && Horde != null)
        {
            _infoT = 0.25f;
            _info.Text = $"{GameConst.LevelName(Squad.ViewLevel)}   Zombies {Horde.Count} (ici {Horde.CountOnLevel(Squad.ViewLevel)})   Tués {Horde.Kills}   FPS {Engine.GetFramesPerSecond()}   Horde {Horde.LastUpdateMs:0.0} ms   FlowField {Horde.Flow.LastComputeMs:0.0} ms   Seed {Seed}";
        }
        bool allDead = Squad.Soldiers.Count > 0 && Squad.Soldiers.All(s => !s.Alive);
        _center.Visible = allDead;
        if (allDead) _center.Text = "ESCOUADE ANÉANTIE\nF5 : nouveau niveau";
    }

    /// <summary>Rangée d'icônes de balles du chargeur.</summary>
    private partial class AmmoStrip : Control
    {
        public int Mag, MagSize = 30;

        public override void _Draw()
        {
            int perRow = 15;
            for (int i = 0; i < MagSize; i++)
            {
                int col = i % perRow, row = i / perRow;
                var pos = new Vector2(col * 4, row * 5);
                if (i < Mag) DrawTextureRect(CharacterArt.BulletIcon, new Rect2(pos, new Vector2(3, 4)), false);
                else DrawRect(new Rect2(pos + new Vector2(0, 1), new Vector2(3, 3)), new Color(0.25f, 0.22f, 0.18f, 0.7f));
            }
        }
    }
}
