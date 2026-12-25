using BrainSpawn.Brain;
using BrainSpawn.Hive;
using SpawnDev.SpawnJS.JSObjects;
using SpawnDev.Swarm.Registry;
using SpawnDev.Swarm.Transport;

namespace BrainSpawn.Web.Brain;

/// <summary>Carries pieces of files between this page and another device. They stay in JavaScript's memory: a video would otherwise be copied into .NET's and back.</summary>
public sealed class PageWire : IPieceWire
{
    public void Register(SwarmSession session, ushort type, Func<IPiece, Task> arrived) => session.RegisterInJS(type, SwarmRole.Worker, message => arrived(new ArrayPiece(message.Payload)));

    public async Task SendAsync(SwarmSession session, ushort type, IPiece piece, CancellationToken stop)
    {
        if (piece is Bytes few) { await session.SendAsync(type, few.Data, SwarmChannelKind.Bulk, stop); return; } // the head of a sound file, which is written here
        using var buffer = piece is BlobPiece blob ? await blob.Data.ArrayBuffer() : ((ArrayPiece)piece).Data.Buffer;
        using var bytes = piece is ArrayPiece { Data: var part } ? new Uint8Array(buffer, part.ByteOffset, part.ByteLength) : new Uint8Array(buffer); // sound is made of other numbers than bytes
        await session.SendAsync(type, bytes, SwarmChannelKind.Bulk, stop);
    }
}
