using Crafty.ChunkGeneration.World;
using Crafty.Components;
using Crafty.Jobs;
using CraftyNative;
using CraftyNative.ECS;
using CraftyNative.Scenes;
using CraftyNative.ThreeD;
using CraftyNative.ThreeD.World;
using System.Collections.Concurrent;
using System.Diagnostics;

namespace Crafty.Systems;

public sealed class ChunkStreamingSystem(World world) : IGameplaySystem
{
    public int MaxConcurrentLoads { get; set; } = 2;
    public int MaxConcurrentMeshes { get; set; } = 2;

    private readonly World _world = world;

    private int _lastChunkX;
    private int _lastChunkZ;
    private bool _initialized;

    // Chunks that get a mesh (inside StreamDistance), nearest first.
    private readonly List<(int x, int z, int distance)> _meshOrder = [];
    private readonly HashSet<(int x, int z)> _meshTargets = [];

    // Chunks that must be loaded: the mesh targets plus all their neighbors.
    private readonly HashSet<(int x, int z)> _requiredChunks = [];

    private readonly HashSet<(int x, int z)> _loadingChunks = [];
    private readonly HashSet<(int x, int z)> _readyChunks = [];   // generated and lit
    private readonly HashSet<(int x, int z)> _meshingChunks = [];
    private readonly HashSet<(int x, int z)> _meshedChunks = [];

    private readonly ConcurrentQueue<Chunk> _completedLoads = new();

    private readonly List<(int x, int z, int distance)> _pendingLoads = [];
    private int _pendingLoadIndex;

    private readonly List<(JobFence fence, int x, int z)> _activeMeshJobs = [];

    private readonly List<(int x, int z)> _removals = [];
    private bool _cleanupNeeded;

    private int _loadsInFlight;

    public void Update(ref Scene scene, double deltaTime)
    {
        UpdatePlayerPosition(ref scene);

        ProcessCompletedLoads();
        ProcessCompletedMeshes();

        if (_cleanupNeeded)
            Cleanup();

        PumpLoads();
        PumpMeshes();

        FrameProfiler.Gauge("worldChunks", _world.chunks.Count);
        FrameProfiler.Gauge("meshChunks", WorldMeshManager.Chunks.Count());
        FrameProfiler.Gauge("pendingLoads", _pendingLoads.Count - _pendingLoadIndex);
        FrameProfiler.Gauge("playerX", _lastChunkX);
        FrameProfiler.Gauge("playerZ", _lastChunkZ);
    }

    private void UpdatePlayerPosition(ref Scene scene)
    {
        foreach (var entity in scene.GetEntitiesWith<Player>())
        {
            ref var transform = ref scene.GetComponent<Transform>(entity);

            int chunkX = (int)MathF.Floor(transform.Position.X / Chunk.Size);
            int chunkZ = (int)MathF.Floor(transform.Position.Z / Chunk.Size);

            if (_initialized && chunkX == _lastChunkX && chunkZ == _lastChunkZ)
                return;

            _initialized = true;
            _lastChunkX = chunkX;
            _lastChunkZ = chunkZ;

            UpdateStreaming(chunkX, chunkZ);
            return;
        }
    }

    private void UpdateStreaming(int centerX, int centerZ)
    {
        int radius = WorldConfiguration.StreamDistance;
        int radiusSquared = radius * radius;

        _meshOrder.Clear();
        _meshTargets.Clear();
        _requiredChunks.Clear();

        for (int z = centerZ - radius; z <= centerZ + radius; z++)
        {
            for (int x = centerX - radius; x <= centerX + radius; x++)
            {
                int dx = x - centerX;
                int dz = z - centerZ;
                int distance = dx * dx + dz * dz;

                if (distance > radiusSquared)
                    continue;

                _meshOrder.Add((x, z, distance));
                _meshTargets.Add((x, z));

                for (int nz = -1; nz <= 1; nz++)
                {
                    for (int nx = -1; nx <= 1; nx++)
                        _requiredChunks.Add((x + nx, z + nz));
                }
            }
        }

        _meshOrder.Sort(static (a, b) => a.distance.CompareTo(b.distance));

        _pendingLoads.Clear();
        _pendingLoadIndex = 0;

        foreach (var (x, z) in _requiredChunks)
        {
            if (_readyChunks.Contains((x, z)) || _loadingChunks.Contains((x, z)))
                continue;

            int dx = x - centerX;
            int dz = z - centerZ;

            _pendingLoads.Add((x, z, dx * dx + dz * dz));
        }

        // Nearest chunks are generated first.
        _pendingLoads.Sort(static (a, b) => a.distance.CompareTo(b.distance));

        _cleanupNeeded = true;
    }

    // Runs on the main thread. Both removals are cheap concurrent dictionary operations,
    // and doing them here avoids racing a reload of the same chunk.
    private void Cleanup()
    {
        _cleanupNeeded = false;

        // Remove meshes that are out of range.
        _removals.Clear();

        foreach (var coordinate in _meshedChunks)
        {
            if (!_meshTargets.Contains(coordinate))
                _removals.Add(coordinate);
        }

        foreach (var (x, z) in _removals)
        {
            _meshedChunks.Remove((x, z));
            WorldMeshManager.RemoveChunk(x, z);
        }

        // Unload block data that is no longer needed.
        _removals.Clear();

        foreach (var coordinate in _readyChunks)
        {
            // A running mesh job reads its neighbors, so keep them until it finishes.
            if (!_requiredChunks.Contains(coordinate) && !IsUsedByMeshJob(coordinate))
                _removals.Add(coordinate);
        }

        foreach (var (x, z) in _removals)
        {
            _readyChunks.Remove((x, z));
            _world.UnloadChunk(x, z);
        }
    }

    private bool IsUsedByMeshJob((int x, int z) coordinate)
    {
        foreach (var (_, x, z) in _activeMeshJobs)
        {
            if (Math.Abs(x - coordinate.x) <= 1 && Math.Abs(z - coordinate.z) <= 1)
                return true;
        }

        return false;
    }

    private bool AreNeighborsReady(int x, int z)
    {
        for (int dz = -1; dz <= 1; dz++)
        {
            for (int dx = -1; dx <= 1; dx++)
            {
                if (!_readyChunks.Contains((x + dx, z + dz)))
                    return false;
            }
        }

        return true;
    }

    private void PumpLoads()
    {
        while (_loadsInFlight < MaxConcurrentLoads && _pendingLoadIndex < _pendingLoads.Count)
        {
            var (x, z, distance) = _pendingLoads[_pendingLoadIndex++];

            if (_readyChunks.Contains((x, z)) || !_loadingChunks.Add((x, z)))
                continue;

            _loadsInFlight++;

            SystemAPI.JobSystem.Submit(new LoadChunkJob(_world, x, z, _completedLoads), distance);
        }
    }

    private void ProcessCompletedLoads()
    {
        while (_completedLoads.TryDequeue(out var chunk))
        {
            var coordinate = (chunk.X, chunk.Z);

            _loadingChunks.Remove(coordinate);
            _readyChunks.Add(coordinate);
            _loadsInFlight--;

            if (!_requiredChunks.Contains(coordinate))
                _cleanupNeeded = true;
        }
    }

    // A chunk is meshed only once all 8 neighbors are ready (diagonals are needed for AO).
    // Otherwise unloaded neighbors look like air and produce hidden walls that stay in the mesh.
    private void PumpMeshes()
    {
        foreach (var (x, z, _) in _meshOrder)
        {
            if (_activeMeshJobs.Count >= MaxConcurrentMeshes)
                return;

            var coordinate = (x, z);

            if (_meshedChunks.Contains(coordinate) || _meshingChunks.Contains(coordinate) || !AreNeighborsReady(x, z))
                continue;

            if (_world.GetChunk(x, z) is not { } chunk)
                continue;

            _meshingChunks.Add(coordinate);

            var fence = SystemAPI.JobSystem.CreateFence();

            SystemAPI.JobSystem.Submit(new BuildChunkMeshJob(_world, chunk), fence: fence);

            _activeMeshJobs.Add((fence, x, z));
        }
    }

    private void ProcessCompletedMeshes()
    {
        for (int i = _activeMeshJobs.Count - 1; i >= 0; i--)
        {
            var job = _activeMeshJobs[i];

            if (!job.fence.IsComplete)
                continue;

            var coordinate = (job.x, job.z);

            _meshingChunks.Remove(coordinate);
            _activeMeshJobs.RemoveAt(i);

            // Cleanup removes the mesh again if it went out of range while building.
            _meshedChunks.Add(coordinate);
            _cleanupNeeded = true;
        }
    }
}