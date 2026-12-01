using Crafty.ChunkGeneration.World;
using Crafty.Core;
using Crafty.Helpers;
using Crafty.SDK.Client.Blocks;
using CraftyNative.ThreeD.Meshes;
using CraftyNative.ThreeD.World;
using System.Collections.Concurrent;
using System.Numerics;

namespace Crafty.MeshBuilding;

public enum Face
{
    Left,
    Right,
    Bottom,
    Top,
    Front,
    Back
}

public static class MeshBuilder
{
    // ------------------------------------------------------------------
    // Global atlas: built once, shared by every section, block icon and
    // therefore by exactly one GPU material.
    // ------------------------------------------------------------------

    private static ChunkTextureAtlas? _atlas;
    private static readonly object _atlasLock = new();

    public static ChunkTextureAtlas GlobalAtlas
    {
        get
        {
            if (_atlas is { } existing)
                return existing;

            lock (_atlasLock)
                return _atlas ??= BuildGlobalAtlas();
        }
    }

    private static ChunkTextureAtlas BuildGlobalAtlas()
    {
        var textures = new HashSet<string>();

        foreach (var block in GameAPIs.BlockRegistry.All)
            foreach (var element in block.Model.Elements)
                foreach (var face in element.Faces)
                    textures.Add(face.Texture);

        return ChunkTextureAtlasBuilder.Build(textures, 32);
    }

    // ------------------------------------------------------------------
    // Per-block render info (cached: the world calls this a lot)
    // ------------------------------------------------------------------

    private static readonly ConcurrentDictionary<uint, (bool Opaque, bool Translucent)> _renderInfo = new();

    private static (bool Opaque, bool Translucent) RenderInfo(uint id)
    {
        if (id == 0)
            return (false, false);

        return _renderInfo.GetOrAdd(id, static blockId =>
        {
            var properties = GameAPIs.BlockRegistry.Get(blockId).Properties;
            return (properties.Opaque, properties.Transparent);
        });
    }

    /// <summary>
    /// Should the face of block <paramref name="selfId"/> that touches
    /// <paramref name="neighborId"/> be drawn?
    /// </summary>
    private static bool ShouldDrawFace(uint selfId, uint neighborId, bool isTransparent)
    {
        if (neighborId == 0)
            return true;

        if (isTransparent)
            return true;

        if (!RenderInfo(neighborId).Opaque)
            return selfId != neighborId;

        return false;
    }

    // ------------------------------------------------------------------
    // Lighting
    // ------------------------------------------------------------------

    private static float GetBrightness(World world, int x, int y, int z)
    {
        const int worldHeight = SectionCoordinate.SectionsY * SectionCoordinate.SectionSize;

        if (y < 0)
            return 0f;

        if (y >= worldHeight)
            return 1f;

        int chunkX = Math.DivRem(x, Chunk.Size, out int localX);
        int chunkZ = Math.DivRem(z, Chunk.Size, out int localZ);

        if (localX < 0)
        {
            chunkX--;
            localX += Chunk.Size;
        }

        if (localZ < 0)
        {
            chunkZ--;
            localZ += Chunk.Size;
        }

        var chunk = world.GetChunk(chunkX, chunkZ);

        if (chunk is null)
            return 0f;

        byte skyLight = chunk.GetSkyLight(localX, y, localZ);
        byte blockLight = chunk.GetBlockLight(localX, y, localZ);

        return Math.Max(skyLight, blockLight) / 15f;
    }

    // ------------------------------------------------------------------
    // Section meshing
    // ------------------------------------------------------------------

    public static SectionMeshes BuildSectionMesh(World world, int sectionX, int sectionY, int sectionZ, int chunkX, int chunkZ)
    {
        const int worldHeight = SectionCoordinate.SectionsY * SectionCoordinate.SectionSize;

        int startX = chunkX * Chunk.Size + sectionX * SectionCoordinate.SectionSize;
        int startY = sectionY * SectionCoordinate.SectionSize;
        int startZ = chunkZ * Chunk.Size + sectionZ * SectionCoordinate.SectionSize;

        int endX = startX + SectionCoordinate.SectionSize;
        int endY = startY + SectionCoordinate.SectionSize;
        int endZ = startZ + SectionCoordinate.SectionSize;

        var atlas = GlobalAtlas;
        var opaque = new MeshData();
        var translucent = new MeshData();

        uint[] aoIds = new uint[27];
        int[] aoStamps = new int[27];
        int aoStamp = 0;

        for (int x = startX; x < endX; x++)
        {
            for (int z = startZ; z < endZ; z++)
            {
                for (int y = startY; y < endY; y++)
                {
                    var block = world.GetBlock(x, y, z);

                    if (block.Id == 0)
                        continue;

                    var blockDef = GameAPIs.BlockRegistry.Get(block.Id);
                    var model = blockDef.Model;
                    bool transparent = blockDef.Properties.Transparent;

                    ref var target = ref (RenderInfo(block.Id).Translucent ? ref translucent : ref opaque);

                    // Get neighboring blocks once, not once per model element.
                    var left = world.GetBlock(x - 1, y, z);
                    var right = world.GetBlock(x + 1, y, z);
                    var bottom = y == 0 ? default : world.GetBlock(x, y - 1, z);
                    var top = y + 1 >= worldHeight ? default : world.GetBlock(x, y + 1, z);
                    var front = world.GetBlock(x, y, z - 1);
                    var back = world.GetBlock(x, y, z + 1);

                    bool drawLeft = ShouldDrawFace(block.Id, left.Id, transparent);
                    bool drawRight = ShouldDrawFace(block.Id, right.Id, transparent);
                    bool drawBottom = y > 0 && ShouldDrawFace(block.Id, bottom.Id, transparent);
                    bool drawTop = y + 1 >= worldHeight || ShouldDrawFace(block.Id, top.Id, transparent);
                    bool drawFront = ShouldDrawFace(block.Id, front.Id, transparent);
                    bool drawBack = ShouldDrawFace(block.Id, back.Id, transparent);

                    // Brightness is also calculated once per visible face.
                    float leftLight = drawLeft ? GetBrightness(world, x - 1, y, z) * 0.8f : 0f;

                    float rightLight = drawRight ? GetBrightness(world, x + 1, y, z) * 0.8f : 0f;

                    float bottomLight = drawBottom ? GetBrightness(world, x, y - 1, z) * 0.5f : 0f;

                    float topLight = drawTop ? GetBrightness(world, x, y + 1, z) : 0f;

                    float frontLight = drawFront ? GetBrightness(world, x, y, z - 1) * 0.65f : 0f;

                    float backLight = drawBack ? GetBrightness(world, x, y, z + 1) * 0.65f : 0f;

                    int localX = x - startX;
                    int localY = y - startY;
                    int localZ = z - startZ;

                    int currentAOStamp = ++aoStamp;

                    foreach (var element in model.Elements)
                    {
                        if (drawLeft)
                        {
                            AddElementFace(
                                ref target, localX, localY, localZ,
                                Face.Left, element, block.State, atlas,
                                leftLight, world, x, y, z,
                                aoIds, aoStamps, currentAOStamp);
                        }

                        if (drawRight)
                        {
                            AddElementFace(
                                ref target, localX, localY, localZ,
                                Face.Right, element, block.State, atlas,
                                rightLight, world, x, y, z,
                                aoIds, aoStamps, currentAOStamp);
                        }

                        if (drawBottom)
                        {
                            AddElementFace(
                                ref target, localX, localY, localZ,
                                Face.Bottom, element, block.State, atlas,
                                bottomLight, world, x, y, z,
                                aoIds, aoStamps, currentAOStamp);
                        }

                        if (drawTop)
                        {
                            AddElementFace(
                                ref target, localX, localY, localZ,
                                Face.Top, element, block.State, atlas,
                                topLight, world, x, y, z,
                                aoIds, aoStamps, currentAOStamp);
                        }

                        if (drawFront)
                        {
                            AddElementFace(
                                ref target, localX, localY, localZ,
                                Face.Front, element, block.State, atlas,
                                frontLight, world, x, y, z,
                                aoIds, aoStamps, currentAOStamp);
                        }

                        if (drawBack)
                        {
                            AddElementFace(
                                ref target, localX, localY, localZ,
                                Face.Back, element, block.State, atlas,
                                backLight, world, x, y, z,
                                aoIds, aoStamps, currentAOStamp);
                        }
                    }
                }
            }
        }

        return new SectionMeshes(Wrap(opaque, atlas), Wrap(translucent, atlas));
    }

    private static Mesh Wrap(MeshData data, ChunkTextureAtlas atlas)
    {
        if (data.Vertices.Count == 0)
            return new Mesh([], [], vertexStride: 24);

        return new Mesh(data.Vertices, data.Indices, atlas.Image, vertexStride: 24);
    }

    public static void AddElementFace(
        ref MeshData mesh,
        int x, int y, int z,
        Face face, BlockElement element,
        byte state, ChunkTextureAtlas atlas,
        float light = 1f, World? aoWorld = null,
        int worldX = 0, int worldY = 0, int worldZ = 0,
        uint[]? aoIds = null, int[]? aoStamps = null, int aoStamp = 0)
    {
        var direction = ToBlockFaceDirection(face);
        var modelFace = GetModelFace(element, direction);
        var region = atlas.Get(modelFace.Texture);

        Vector3 min = element.Min;
        Vector3 max = element.Max;

        Vector3 v0, v1, v2, v3;
        float u0, v_0, u1, v_1, u2, v_2, u3, v_3;

        switch (face)
        {
            case Face.Left:
                v0 = new(min.X, min.Y, min.Z);
                v1 = new(min.X, max.Y, min.Z);
                v2 = new(min.X, max.Y, max.Z);
                v3 = new(min.X, min.Y, max.Z);

                u0 = 1f; v_0 = 1f;
                u1 = 1f; v_1 = 0f;
                u2 = 0f; v_2 = 0f;
                u3 = 0f; v_3 = 1f;
                break;

            case Face.Right:
                v0 = new(max.X, min.Y, max.Z);
                v1 = new(max.X, max.Y, max.Z);
                v2 = new(max.X, max.Y, min.Z);
                v3 = new(max.X, min.Y, min.Z);

                u0 = 1f; v_0 = 1f;
                u1 = 1f; v_1 = 0f;
                u2 = 0f; v_2 = 0f;
                u3 = 0f; v_3 = 1f;
                break;

            case Face.Bottom:
                v0 = new(min.X, min.Y, max.Z);
                v1 = new(min.X, min.Y, min.Z);
                v2 = new(max.X, min.Y, min.Z);
                v3 = new(max.X, min.Y, max.Z);

                u0 = 0f; v_0 = 1f;
                u1 = 1f; v_1 = 1f;
                u2 = 1f; v_2 = 0f;
                u3 = 0f; v_3 = 0f;
                break;

            case Face.Top:
                v0 = new(min.X, max.Y, min.Z);
                v1 = new(min.X, max.Y, max.Z);
                v2 = new(max.X, max.Y, max.Z);
                v3 = new(max.X, max.Y, min.Z);

                u0 = 0f; v_0 = 1f;
                u1 = 1f; v_1 = 1f;
                u2 = 1f; v_2 = 0f;
                u3 = 0f; v_3 = 0f;
                break;

            case Face.Front:
                v0 = new(max.X, min.Y, min.Z);
                v1 = new(max.X, max.Y, min.Z);
                v2 = new(min.X, max.Y, min.Z);
                v3 = new(min.X, min.Y, min.Z);

                u0 = 1f; v_0 = 1f;
                u1 = 1f; v_1 = 0f;
                u2 = 0f; v_2 = 0f;
                u3 = 0f; v_3 = 1f;
                break;

            case Face.Back:
                v0 = new(min.X, min.Y, max.Z);
                v1 = new(min.X, max.Y, max.Z);
                v2 = new(max.X, max.Y, max.Z);
                v3 = new(max.X, min.Y, max.Z);

                u0 = 1f; v_0 = 1f;
                u1 = 1f; v_1 = 0f;
                u2 = 0f; v_2 = 0f;
                u3 = 0f; v_3 = 1f;
                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(face), face, null);
        }

        float ao0 = 1f, ao1 = 1f, ao2 = 1f, ao3 = 1f;

        if (aoWorld is not null)
        {
            if (aoIds is null || aoStamps is null)
                throw new ArgumentNullException(nameof(aoIds));

            ao0 = GetVertexAO(
                aoWorld, worldX, worldY, worldZ,
                face, v0, aoIds, aoStamps, aoStamp);

            ao1 = GetVertexAO(
                aoWorld, worldX, worldY, worldZ,
                face, v1, aoIds, aoStamps, aoStamp);

            ao2 = GetVertexAO(
                aoWorld, worldX, worldY, worldZ,
                face, v2, aoIds, aoStamps, aoStamp);

            ao3 = GetVertexAO(
                aoWorld, worldX, worldY, worldZ,
                face, v3, aoIds, aoStamps, aoStamp);
        }

        if (state != 0)
        {
            v0 = RotateY(v0, state);
            v1 = RotateY(v1, state);
            v2 = RotateY(v2, state);
            v3 = RotateY(v3, state);
        }

        var offset = new Vector3(x, y, z);

        v0 += offset;
        v1 += offset;
        v2 += offset;
        v3 += offset;

        var i = (uint)(mesh.Vertices.Count / 6);

        AddVertex(ref mesh, v0.X, v0.Y, v0.Z, U(u0, region), V(v_0, region), light * ao0);
        AddVertex(ref mesh, v1.X, v1.Y, v1.Z, U(u1, region), V(v_1, region), light * ao1);
        AddVertex(ref mesh, v2.X, v2.Y, v2.Z, U(u2, region), V(v_2, region), light * ao2);
        AddVertex(ref mesh, v3.X, v3.Y, v3.Z, U(u3, region), V(v_3, region), light * ao3);

        if (face is Face.Left or Face.Right or Face.Front or Face.Back)
        {
            mesh.Indices.Add(i);
            mesh.Indices.Add(i + 2);
            mesh.Indices.Add(i + 1);

            mesh.Indices.Add(i);
            mesh.Indices.Add(i + 3);
            mesh.Indices.Add(i + 2);
        }
        else
        {
            mesh.Indices.Add(i);
            mesh.Indices.Add(i + 1);
            mesh.Indices.Add(i + 2);

            mesh.Indices.Add(i);
            mesh.Indices.Add(i + 2);
            mesh.Indices.Add(i + 3);
        }
    }

    private static float GetVertexAO(World world, int x, int y, int z, Face face, Vector3 vertex, uint[] aoIds, int[] aoStamps, int stamp)
    {
        int sx = vertex.X < 0.5f ? -1 : 1;
        int sy = vertex.Y < 0.5f ? -1 : 1;
        int sz = vertex.Z < 0.5f ? -1 : 1;

        int nx = 0, ny = 0, nz = 0;
        int ax = 0, ay = 0, az = 0;
        int bx = 0, by = 0, bz = 0;

        switch (face)
        {
            case Face.Left:
                nx = -1; ay = sy; bz = sz;
                break;

            case Face.Right:
                nx = 1; ay = sy; bz = sz;
                break;

            case Face.Bottom:
                ny = -1; ax = sx; bz = sz;
                break;

            case Face.Top:
                ny = 1; ax = sx; bz = sz;
                break;

            case Face.Front:
                nz = -1; ax = sx; by = sy;
                break;

            case Face.Back:
                nz = 1; ax = sx; by = sy;
                break;
        }

        bool side1 = IsAOBlock(
            world, x, y, z,
            nx + ax, ny + ay, nz + az,
            aoIds, aoStamps, stamp);

        bool side2 = IsAOBlock(
            world, x, y, z,
            nx + bx, ny + by, nz + bz,
            aoIds, aoStamps, stamp);

        bool corner = IsAOBlock(
            world, x, y, z,
            nx + ax + bx,
            ny + ay + by,
            nz + az + bz,
            aoIds, aoStamps, stamp);

        int ao = side1 && side2 ? 0 : 3 - (side1 ? 1 : 0) - (side2 ? 1 : 0) - (corner ? 1 : 0);

        return 0.55f + ao * 0.15f;
    }

    private static bool IsAOBlock(World world, int x, int y, int z, int dx, int dy, int dz, uint[] aoIds, int[] aoStamps, int stamp)
    {
        const int worldHeight =
            SectionCoordinate.SectionsY * SectionCoordinate.SectionSize;

        int worldY = y + dy;

        if (worldY < 0 || worldY >= worldHeight)
            return false;

        int index = (dx + 1) * 9 + (dy + 1) * 3 + (dz + 1);

        if (aoStamps[index] != stamp)
        {
            uint id = world.GetBlock(x + dx, worldY, z + dz).Id;

            aoIds[index] = id;
            aoStamps[index] = stamp;
        }

        uint blockId = aoIds[index];

        return blockId != 0 && RenderInfo(blockId).Opaque;
    }

    private static Vector3 RotateY(Vector3 position, byte state)
    {
        position -= new Vector3(0.5f);

        position = state switch
        {
            0 => position, // none
            1 => position, // north
            2 => new Vector3(-position.X, position.Y, -position.Z), // south
            3 => new Vector3(position.Z, position.Y, -position.X), // east
            4 => new Vector3(-position.Z, position.Y, position.X), // west

            _ => position
        };

        return position + new Vector3(0.5f);
    }

    private static void AddVertex(ref MeshData mesh, float x, float y, float z, float u, float v, float light)
    {
        var vertices = mesh.Vertices;

        vertices.Add(x);
        vertices.Add(y);
        vertices.Add(z);
        vertices.Add(u);
        vertices.Add(v);
        vertices.Add(light);
    }

    private static float U(float u, AtlasRegion region)
    {
        return region.U0 + u * (region.U1 - region.U0);
    }

    private static float V(float v, AtlasRegion region)
    {
        return region.V0 + v * (region.V1 - region.V0);
    }

    private static BlockFace GetModelFace(BlockElement element, BlockFaceDirection face)
    {
        return element.Faces.First(x => x.Direction == face);
    }

    private static BlockFaceDirection ToBlockFaceDirection(Face face)
    {
        return face switch
        {
            Face.Left => BlockFaceDirection.West,
            Face.Right => BlockFaceDirection.East,
            Face.Bottom => BlockFaceDirection.Bottom,
            Face.Top => BlockFaceDirection.Top,
            Face.Front => BlockFaceDirection.North,
            Face.Back => BlockFaceDirection.South,
            _ => throw new ArgumentOutOfRangeException(nameof(face), face, null)
        };
    }
}