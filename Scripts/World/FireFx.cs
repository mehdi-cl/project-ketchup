using Godot;
using Ketchup.Art;

namespace Ketchup.World;

/// <summary>Flammes + fumée en GPUParticles2D (mélange additif pour les flammes, éclairées par leur propre lumière).</summary>
public static class FireFx
{
    private static ImageTexture _dot;
    private static ParticleProcessMaterial _flameMat, _smokeMat;

    public static Node2D Create(Vector2 pos, float size, int level)
    {
        Init();
        var root = new Node2D { Position = pos, Name = "Fire" };
        var flames = new GpuParticles2D
        {
            ProcessMaterial = _flameMat,
            Texture = _dot,
            Amount = (int)(20 + 26 * size),
            Lifetime = 0.55,
            Preprocess = 1.0,
            Scale = Vector2.One * (0.7f + 0.5f * size),
            Material = new CanvasItemMaterial { BlendMode = CanvasItemMaterial.BlendModeEnum.Add },
            LightMask = GameConst.LightLayer(level),
            VisibilityRect = new Rect2(-24, -48, 48, 56),
        };
        var smoke = new GpuParticles2D
        {
            ProcessMaterial = _smokeMat,
            Texture = CharacterArt.SoftDotTex,
            Amount = (int)(8 + 10 * size),
            Lifetime = 2.6,
            Preprocess = 2.0,
            Position = new Vector2(0, -8),
            LightMask = GameConst.LightLayer(level),
            VisibilityRect = new Rect2(-40, -110, 80, 120),
        };
        root.AddChild(smoke);
        root.AddChild(flames);
        return root;
    }

    private static void Init()
    {
        if (_dot != null) return;
        var c = new PixelCanvas(3, 3);
        c.Rect(0, 0, 3, 3, new Color(1, 1, 1, 0.6f));
        c.Set(1, 1, Colors.White);
        _dot = c.ToTexture();

        var flameRamp = new Gradient();
        flameRamp.SetColor(0, new Color(1f, 0.95f, 0.6f, 1f));
        flameRamp.SetColor(1, new Color(0.8f, 0.1f, 0.02f, 0f));
        flameRamp.AddPoint(0.35f, new Color(1f, 0.6f, 0.15f, 0.9f));
        _flameMat = new ParticleProcessMaterial
        {
            EmissionShape = ParticleProcessMaterial.EmissionShapeEnum.Box,
            EmissionBoxExtents = new Vector3(5, 1.5f, 0),
            Direction = new Vector3(0, -1, 0),
            Spread = 18f,
            InitialVelocityMin = 14f,
            InitialVelocityMax = 30f,
            Gravity = new Vector3(0, -25, 0),
            ScaleMin = 0.8f,
            ScaleMax = 1.8f,
            ColorRamp = new GradientTexture1D { Gradient = flameRamp },
            ParticleFlagDisableZ = true,
        };

        var smokeRamp = new Gradient();
        smokeRamp.SetColor(0, new Color(0.25f, 0.22f, 0.2f, 0f));
        smokeRamp.SetColor(1, new Color(0.3f, 0.3f, 0.32f, 0f));
        smokeRamp.AddPoint(0.25f, new Color(0.25f, 0.23f, 0.22f, 0.35f));
        _smokeMat = new ParticleProcessMaterial
        {
            EmissionShape = ParticleProcessMaterial.EmissionShapeEnum.Sphere,
            EmissionSphereRadius = 4f,
            Direction = new Vector3(0.25f, -1, 0),
            Spread = 15f,
            InitialVelocityMin = 10f,
            InitialVelocityMax = 18f,
            Gravity = new Vector3(4, -6, 0),
            ScaleMin = 0.12f,
            ScaleMax = 0.3f,
            ColorRamp = new GradientTexture1D { Gradient = smokeRamp },
            ParticleFlagDisableZ = true,
        };
        var scaleCurve = new Curve { MaxValue = 2f };
        scaleCurve.AddPoint(new Vector2(0, 0.4f));
        scaleCurve.AddPoint(new Vector2(1, 1.2f));
        _smokeMat.ScaleCurve = new CurveTexture { Curve = scaleCurve };
    }
}
