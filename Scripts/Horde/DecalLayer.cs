using Godot;
using Ketchup.Art;

namespace Ketchup.Horde;

/// <summary>
/// Taches de sang et cadavres persistants au sol : un seul MultiMeshInstance2D en tampon circulaire
/// (un draw call, quelle que soit la quantité de carnage).
/// </summary>
public partial class DecalLayer : Node2D
{
    [Export] public int Capacity = 6000;

    private MultiMesh _mm;
    private int _next, _count;

    public static ArrayMesh Quad(float w, float h, float ox, float oy)
    {
        var verts = new[] { new Vector2(ox, oy), new Vector2(ox + w, oy), new Vector2(ox + w, oy + h), new Vector2(ox, oy + h) };
        var uvs = new[] { new Vector2(0, 0), new Vector2(1, 0), new Vector2(1, 1), new Vector2(0, 1) };
        var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = verts;
        arrays[(int)Mesh.ArrayType.TexUV] = uvs;
        arrays[(int)Mesh.ArrayType.Index] = new[] { 0, 1, 2, 0, 2, 3 };
        var mesh = new ArrayMesh();
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        return mesh;
    }

    public override void _Ready()
    {
        _mm = new MultiMesh
        {
            TransformFormat = MultiMesh.TransformFormatEnum.Transform2D,
            UseColors = true,
            UseCustomData = true,
            Mesh = Quad(CharacterArt.DecalCell, CharacterArt.DecalCell, -CharacterArt.DecalCell / 2f, -CharacterArt.DecalCell / 2f),
        };
        _mm.InstanceCount = Capacity;
        _mm.VisibleInstanceCount = 0;
        var mat = new ShaderMaterial { Shader = GD.Load<Shader>("res://Shaders/atlas_instanced.gdshader") };
        mat.SetShaderParameter("atlas_cells", new Vector2(CharacterArt.DecalCols, CharacterArt.DecalRows));
        var mmi = new MultiMeshInstance2D { Multimesh = _mm, Texture = CharacterArt.DecalAtlas, Material = mat, Name = "DecalsMultiMesh", LightMask = LightMask };
        AddChild(mmi);
    }

    /// <summary>Ajoute un décal (row 0 = éclaboussures, row 1 = cadavres).</summary>
    public void Add(int col, int row, Vector2 pos, float rot, float scale = 1f, float alpha = 1f)
    {
        int i = _next;
        _next = (_next + 1) % Capacity;
        _count = Mathf.Min(_count + 1, Capacity);
        var xf = new Transform2D(rot, new Vector2(scale, scale), 0f, pos);
        _mm.SetInstanceTransform2D(i, xf);
        _mm.SetInstanceColor(i, new Color(1, 1, 1, alpha));
        _mm.SetInstanceCustomData(i, new Color(col, row, GD.Randf() < 0.5f ? 1 : 0, 0));
        _mm.VisibleInstanceCount = _count;
    }

    public void Blood(Vector2 pos, bool big = false)
    {
        int col = big ? 4 + (int)(GD.Randi() % 4) : (int)(GD.Randi() % 4);
        Add(col, 0, pos, GD.Randf() * Mathf.Tau, big ? 1f : 0.8f, 0.9f);
    }
}
