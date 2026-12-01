using Crafty.Core;
using Crafty.Helpers;
using Crafty.SDK.Client;
using Crafty.SDK.Client.Blocks;
using CraftyNative.ThreeD.Meshes;

namespace Crafty.MeshBuilding;

public static class ItemsMeshBuilder
{
    public static Mesh BuildItemMesh(Item item)
    {
        if (item.Texture is not { } texture)
            return new Mesh([], [], vertexStride: 24);

        var atlas = ChunkTextureAtlasBuilder.Build(new HashSet<string> { texture.Path }, 32);

        var region = atlas.Get(texture.Path);
        var mesh = new MeshData();

        AddItemFace(
            ref mesh,
            -0.5f, -0.5f, 0f,
             0.5f, -0.5f, 0f,
             0.5f, 0.5f, 0f,
            -0.5f, 0.5f, 0f);

        AddItemFace(
            ref mesh,
            -0.5f, -0.5f, 0f,
            -0.5f, 0.5f, 0f,
             0.5f, 0.5f, 0f,
             0.5f, -0.5f, 0f);

        return new Mesh(mesh.Vertices, mesh.Indices, atlas.Image, vertexStride: 24);
    }

    public static Mesh BuildBlockMesh(uint blockId)
    {
        var model = GameAPIs.BlockRegistry.Get(blockId).Model;

        if (model.Elements.Count == 0)
            return new Mesh([], [], vertexStride: 24);

        var atlas = MeshBuilder.GlobalAtlas;
        var mesh = new MeshData();

        foreach (var element in model.Elements)
            AddElement(ref mesh, 0, 0, 0, element, 0, atlas);

        return new Mesh(mesh.Vertices, mesh.Indices, atlas.Image, vertexStride: 24);
    }

    private static void AddItemFace(
        ref MeshData mesh,
        float x0, float y0, float z0,
        float x1, float y1, float z1,
        float x2, float y2, float z2,
        float x3, float y3, float z3)
    {
        var i = (uint)(mesh.Vertices.Count / 6);

        mesh.Vertices.AddRange([
            x0, y0, z0, 0f, 1f, 1f,
            x1, y1, z1, 1f, 1f, 1f,
            x2, y2, z2, 1f, 0f, 1f,
            x3, y3, z3, 0f, 0f, 1f
        ]);

        mesh.Indices.AddRange([
            i, i + 1, i + 2,
            i, i + 2, i + 3
        ]);
    }

    private static void AddElement(ref MeshData mesh, int x, int y, int z, BlockElement element, byte state, ChunkTextureAtlas atlas)
    {
        foreach (var face in Enum.GetValues<Face>())
            MeshBuilder.AddElementFace(ref mesh, x, y, z, face, element, state, atlas);
    }
}
