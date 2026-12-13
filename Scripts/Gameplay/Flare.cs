using Godot;
using Ketchup.Art;

namespace Ketchup.Gameplay;

/// <summary>Fusée de détresse rouge : halo pulsant (PointLight2D + ombres), fumée et étincelles (GPUParticles2D).</summary>
public partial class Flare : Node2D
{
    [Export] public float Radius = 170f;
    [Export] public float BaseEnergy = 1.5f;

    private PointLight2D _light;
    private float _t;

    public override void _Ready()
    {
        var stick = new PixelCanvas(6, 4);
        stick.Rect(0, 1, 5, 2, new Color(0.7f, 0.1f, 0.08f));
        stick.Set(5, 1, new Color(1f, 0.9f, 0.7f)); stick.Set(5, 2, new Color(1f, 0.6f, 0.4f));
        AddChild(new Sprite2D { Texture = stick.ToTexture(), Rotation = -0.4f });

        _light = new PointLight2D
        {
            Texture = CharacterArt.RadialTex,
            TextureScale = Radius / 128f,
            Color = new Color(1f, 0.16f, 0.1f),
            Energy = BaseEnergy,
            ShadowEnabled = true,
            ShadowFilter = Light2D.ShadowFilterEnum.Pcf5,
            ShadowFilterSmooth = 2f,
            Position = new Vector2(2, -2),
        };
        AddChild(_light);

        AddChild(MakeSmoke());
        AddChild(MakeSparks());
    }

    private static GpuParticles2D MakeSmoke()
    {
        var ramp = new Gradient();
        ramp.SetColor(0, new Color(0.75f, 0.7f, 0.7f, 0.0f));
        ramp.SetColor(1, new Color(0.5f, 0.5f, 0.52f, 0.0f));
        ramp.AddPoint(0.12f, new Color(0.8f, 0.75f, 0.75f, 0.55f));
        ramp.AddPoint(0.6f, new Color(0.55f, 0.55f, 0.57f, 0.3f));
        var scale = new Curve();
        scale.AddPoint(new Vector2(0, 0.6f));
        scale.AddPoint(new Vector2(1, 2.6f));
        var mat = new ParticleProcessMaterial
        {
            Direction = new Vector3(0.15f, -1, 0),
            Spread = 18f,
            InitialVelocityMin = 10f,
            InitialVelocityMax = 20f,
            Gravity = new Vector3(5f, -3f, 0),
            ScaleMin = 2.2f,
            ScaleMax = 3.4f,
            ScaleCurve = new CurveTexture { Curve = scale },
            ColorRamp = new GradientTexture1D { Gradient = ramp },
            ParticleFlagDisableZ = true,
            EmissionShape = ParticleProcessMaterial.EmissionShapeEnum.Sphere,
            EmissionSphereRadius = 2f,
        };
        return new GpuParticles2D
        {
            ProcessMaterial = mat,
            Texture = CharacterArt.SoftDotTex,
            Amount = 70,
            Lifetime = 5.0,
            Preprocess = 5.0,
            LocalCoords = false,
            VisibilityRect = new Rect2(-120, -260, 260, 300),
            ZIndex = 5,
        };
    }

    private static GpuParticles2D MakeSparks()
    {
        var mat = new ParticleProcessMaterial
        {
            Direction = new Vector3(0, -1, 0),
            Spread = 70f,
            InitialVelocityMin = 15f,
            InitialVelocityMax = 40f,
            Gravity = new Vector3(0, 60f, 0),
            ScaleMin = 0.15f,
            ScaleMax = 0.3f,
            Color = new Color(1f, 0.6f, 0.4f),
            ParticleFlagDisableZ = true,
        };
        return new GpuParticles2D
        {
            ProcessMaterial = mat,
            Texture = CharacterArt.SoftDotTex,
            Amount = 24,
            Lifetime = 0.5,
            VisibilityRect = new Rect2(-40, -40, 80, 60),
        };
    }

    public override void _Process(double delta)
    {
        _t += (float)delta;
        float pulse = 0.82f + 0.12f * Mathf.Sin(_t * 9f) + 0.08f * Mathf.Sin(_t * 23.7f) + (GD.Randf() - 0.5f) * 0.1f;
        _light.Energy = BaseEnergy * pulse;
        _light.TextureScale = Radius / 128f * (0.96f + 0.04f * pulse);
    }

    /// <summary>Pluie en espace écran (CanvasLayer séparé, non assombri par le CanvasModulate).</summary>
    public static GpuParticles2D MakeRain(Vector2 screen)
    {
        var drop = new PixelCanvas(1, 6);
        for (int y = 0; y < 6; y++) drop.Set(0, y, new Color(0.65f, 0.75f, 0.9f, 0.15f + y * 0.05f));
        var mat = new ParticleProcessMaterial
        {
            EmissionShape = ParticleProcessMaterial.EmissionShapeEnum.Box,
            EmissionBoxExtents = new Vector3(screen.X * 0.6f, 4, 0),
            Direction = new Vector3(-0.18f, 1, 0),
            Spread = 2f,
            InitialVelocityMin = 380f,
            InitialVelocityMax = 460f,
            Gravity = Vector3.Zero,
            ParticleFlagDisableZ = true,
            Color = new Color(1, 1, 1, 0.55f),
        };
        return new GpuParticles2D
        {
            ProcessMaterial = mat,
            Texture = drop.ToTexture(),
            Amount = 260,
            Lifetime = 1.0,
            Preprocess = 1.0,
            Position = new Vector2(screen.X * 0.55f, -10),
            VisibilityRect = new Rect2(-screen.X, -20, screen.X * 2, screen.Y + 60),
        };
    }
}
