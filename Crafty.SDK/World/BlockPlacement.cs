using System.Runtime.InteropServices;

namespace Crafty.SDK.World;

[StructLayout(LayoutKind.Sequential, Pack = 1)]
public record struct BlockPlacement(uint Id, byte State);