namespace Crafty.MeshBuilding;

public struct MeshData
{
    public List<float> Vertices;
    public List<uint> Indices;

    public MeshData()
    {
        Vertices = [];
        Indices = [];
    }
}
