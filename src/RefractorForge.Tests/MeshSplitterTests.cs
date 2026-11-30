using System.Linq;
using RefractorForge.Formats.Geometry;
using RefractorForge.Formats.Mesh;
using RefractorForge.Formats.Rfa;
using Xunit;

namespace RefractorForge.Tests;

/// <summary>MeshSplitter: the pieces together are exactly the original's triangles, about equal in area, each with its
/// own lightmap unwrap, and only piece 0 carries the collision.</summary>
public class MeshSplitterTests
{
    // A 40 x 10 m floor of 1 m quads in one material - a corridor, so the cuts should all go across its length.
    private static StandardMesh Corridor(byte[]? collision)
    {
        var pos = new List<Vec3>(); var nrm = new List<Vec3>(); var uv = new List<(float, float)>(); var faces = new List<(int, int, int)>();
        for (int z = 0; z < 10; z++)
            for (int x = 0; x < 40; x++)
            {
                int b = pos.Count;
                foreach (var (dx, dz) in new[] { (0, 0), (1, 0), (1, 1), (0, 1) })
                { pos.Add(new Vec3(x + dx, 0, z + dz)); nrm.Add(new Vec3(0, 1, 0)); uv.Add((dx, dz)); }
                faces.Add((b, b + 2, b + 1)); faces.Add((b, b + 3, b + 2));
            }
        var sec = new StandardMeshWriter.LitSection("Floor", pos, nrm, uv, System.Array.Empty<(float, float)>(), faces);
        var bytes = StandardMeshWriter.WriteLit(new[] { sec }, StandardMeshWriter.LitLayout.Lightmap40, false,
                                                new float[] { 0, 0, 0, 40, 0, 10 }, collision);
        return StandardMesh.Parse(bytes);
    }

    [Fact]
    public void Pieces_hold_every_triangle_once_and_equal_area()
    {
        var mesh = Corridor(null);
        var assign = MeshSplitter.Partition(mesh, 4);
        var counts = assign[0].GroupBy(p => p).ToDictionary(g => g.Key, g => g.Count());
        Assert.Equal(4, counts.Count);
        Assert.All(counts.Values, c => Assert.InRange(c, 190, 210));   // 800 triangles of equal area -> 200 each
    }

    [Fact]
    public void Split_keeps_geometry_and_puts_collision_on_piece_zero()
    {
        var collision = new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 };
        var mesh = Corridor(collision);
        var r = MeshSplitter.Split(mesh, 4);
        Assert.True(r.Ok, r.Error);
        Assert.Equal(4, r.Pieces.Count);
        Assert.Equal(800, r.Pieces.Sum(p => p.Triangles));
        Assert.Equal(400f, r.Pieces.Sum(p => p.AreaSqM), 2);
        for (int i = 0; i < r.Pieces.Count; i++)
        {
            var back = StandardMesh.Parse(r.Pieces[i].Sm);
            Assert.Equal(i == 0 ? 1 : 0, back.CollisionSections.Count);
            Assert.True(back.QFlag == 1);                                   // a real unwrap
            var m = back.Lods[0][0];
            Assert.Equal("Floor", m.Name);
            Assert.Equal(40u, m.VertexByteSize);
            Assert.Contains(m.LightmapUvs, t => t.U > 0.01f || t.V > 0.01f);
        }
        Assert.Equal(collision, StandardMesh.Parse(r.Pieces[0].Sm).CollisionSections[0]);
    }
}
