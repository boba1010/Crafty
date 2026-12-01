using Crafty.ChunkGeneration.World;
using Crafty.Components;
using Crafty.Core;
using Crafty.MeshBuilding;
using CraftyNative.ECS;
using CraftyNative.Scenes;
using CraftyNative.ThreeD;
using CraftyNative.ThreeD.Physics;
using CraftyNative.ThreeD.World;
using System.Numerics;

namespace Crafty.Systems;

public sealed class MobsSpawnSystem : IGameplaySystem
{
    private static readonly Random Random = new();

    private const int MaxMobs = 20;

    private const float SpawnInterval = 2f;
    private float _spawnTimer;

    public void Update(ref Scene scene, double deltaTime)
    {
        _spawnTimer += (float)deltaTime;

        if (_spawnTimer < SpawnInterval)
            return;

        if (scene.GetEntityCount<HostileMob>() >= MaxMobs)
        {
            _spawnTimer = 0f;
            return;
        }

        _spawnTimer = 0f;

        var playerObject = scene.GetEntitiesWith<Player>().FirstOrDefault();
        var playerTransform = scene.GetComponent<Transform>(playerObject);

        if (!TryGetRandomSpawnPosition(playerTransform.Position, out var spawnPosition))
            return;

        var zombieModel = BuildZombieModel(ref scene);
        var zombie = CreateZombie(ref scene, spawnPosition);
        scene.SetParent(zombieModel, zombie);
    }

    private static WorldObject BuildZombieModel(ref Scene scene)
    {
        var mesh = MobMeshBuilder.BuildMesh();

        var zombieModel = scene.CreateObject();

        scene.AddComponent(zombieModel, new Transform
        {
            LockXAxis = true,
            LockZAxis = true,
            LocalPosition = new(0, -0.9f, 0)
        });

        scene.SetRenderable(zombieModel, new(mesh, true));

        return zombieModel;
    }

    private static WorldObject CreateZombie(ref Scene scene, Vector3 position)
    {
        var zombie = scene.CreateObject();

        scene.AddComponent(zombie, new Damageable());
        scene.AddComponent(zombie, new FallDamage());
        scene.AddComponent(zombie, new Attackable());
        scene.AddComponent(zombie, new Attacker()
        {
            Damage = 3,
            Range = 2,
            AttackSpeed = 1.5
        });
        scene.AddComponent(zombie, new AttackTimer());
        scene.AddComponent(zombie, new HostileMob());
        scene.AddComponent(zombie, new Transform
        {
            Position = position
        });
        scene.AddComponent(zombie, new Movement());
        scene.AddComponent(zombie, new Collider(new(0.6f, 1.8f, 0.6f)));
        scene.AddComponent(zombie, new Gravity(40f));

        return zombie;
    }

    private static bool TryGetRandomSpawnPosition(Vector3 playerPosition, out Vector3 spawnPosition)
    {
        float minRadius = Chunk.Size * 2f;
        float maxRadius = WorldConfiguration.SimulationDistance * Chunk.Size;

        float angle = Random.NextSingle() * MathF.Tau;
        float distance = MathF.Sqrt(minRadius * minRadius + Random.NextSingle() * (maxRadius * maxRadius - minRadius * minRadius));

        float x = playerPosition.X + MathF.Cos(angle) * distance;
        float z = playerPosition.Z + MathF.Sin(angle) * distance;

        int chunkX = (int)MathF.Floor(x / Chunk.Size);
        int chunkZ = (int)MathF.Floor(z / Chunk.Size);

        if (!WorldManager.Current.TryGetChunk(chunkX, chunkZ, out _))
        {
            spawnPosition = default;
            return false;
        }

        spawnPosition = new(x, 70, z);
        return true;
    }
}
