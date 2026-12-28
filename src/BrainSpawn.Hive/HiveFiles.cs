using System.Buffers.Binary;
using System.Collections.Concurrent;
using BrainSpawn.Brain;
using SpawnDev.Swarm.Registry;
using SpawnDev.Swarm.Transport;

namespace BrainSpawn.Hive;

/// <summary>How a piece of a file goes over a session. In a browser it stays outside .NET, and on the desktop it is in .NET's memory.</summary>
public interface IPieceWire
{
    /// <param name="arrived">Gets each piece and disposes it. The next one waits until its task ends, so whoever writes slowly is not flooded.</param>
    void Register(SwarmSession session, ushort type, Func<IPiece, Task> arrived);
    Task SendAsync(SwarmSession session, ushort type, IPiece piece, CancellationToken stop);
}

/// <summary>The desktop's.</summary>
public sealed class BytesWire : IPieceWire
{
    public void Register(SwarmSession session, ushort type, Func<IPiece, Task> arrived) => session.Register(type, SwarmRole.Worker, message => arrived(new Bytes(message.Payload)));
    public Task SendAsync(SwarmSession session, ushort type, IPiece piece, CancellationToken stop) => session.SendAsync(type, ((Bytes)piece).Data, SwarmChannelKind.Bulk, stop);
}

/// <summary>The connection ended while a file was on its way.</summary>
sealed class GoneException(Exception? inner = null) : IOException("The other device disconnected.", inner);

/// <summary>
/// Files on their way between this device and one other, beside what the two say to each other. Each piece is two messages: which file it belongs to, and the piece as it is. Nothing is taken
/// that was not expected, and no more of it than was said before.
/// </summary>
sealed class HiveFiles
{
    // SpawnDev.AI.Hive has 0x100 to 0x1FF, SpawnGen 0x200 to 0x2FF, SpawnDev.Hive 0x400 to 0x4FF.
    const ushort WhichType = 0x500, PieceType = 0x501, LastType = 0x5FF;
    const int WhichLength = 20;

    readonly SwarmSession _session;
    readonly IPieceWire _wire;
    readonly ConcurrentDictionary<(Guid Job, int File), Arriving> _expected = [];
    readonly SemaphoreSlim _sending = new(1);
    (Guid, int) _next;

    /// <summary>Has to be made before the session starts.</summary>
    public HiveFiles(SwarmSession session, IPieceWire wire)
    {
        (_session, _wire) = (session, wire);
        session.ReserveRange(WhichType, LastType); // what a newer version sends beside them does not end the session
        session.Register(WhichType, SwarmRole.Worker, message =>
        {
            _next = message.Payload is { Length: WhichLength } which ? (new(which.AsSpan(0, 16)), BinaryPrimitives.ReadInt32LittleEndian(which.AsSpan(16))) : default;
            return Task.CompletedTask;
        });
        wire.Register(session, PieceType, async piece =>
        {
            if (_expected.TryGetValue(_next, out var file)) await file.TakeAsync(piece);
            else piece.Dispose(); // of something that was stopped
        });
    }

    /// <summary>Sends a piece, as fast as the other device takes it. The piece stays the caller's. One that was begun is sent whole: the other device would keep the half of it until the end of the session.</summary>
    public async Task SendAsync(Guid job, int file, IPiece piece, CancellationToken stop)
    {
        var which = new byte[WhichLength];
        job.TryWriteBytes(which);
        BinaryPrimitives.WriteInt32LittleEndian(which.AsSpan(16), file);
        await _sending.WaitAsync(stop); // the two messages belong together
        try
        {
            stop.ThrowIfCancellationRequested();
            await _session.SendAsync(WhichType, which, SwarmChannelKind.Bulk, CancellationToken.None);
            await _wire.SendAsync(_session, PieceType, piece, CancellationToken.None);
        }
        catch (InvalidOperationException ex) { throw new GoneException(ex); } // a session says so once it is closed
        finally { _sending.Release(); }
    }

    /// <summary>From now on this file may come. Dispose what this returns, and it may not any more.</summary>
    /// <param name="most">Bytes that may come at most.</param>
    /// <param name="write">Gets the pieces in their order, and disposes them.</param>
    /// <param name="failed">Told once when no more of it is taken: it could not be written, or there was too much of it.</param>
    public Arriving Expect(Guid job, int file, long most, Func<IPiece, Task> write, Action? failed = null) => _expected[(job, file)] = new(this, (job, file), most, write, failed);

    /// <summary>A file that comes from the other device.</summary>
    public sealed class Arriving(HiveFiles files, (Guid, int) key, long most, Func<IPiece, Task> write, Action? failed) : IDisposable
    {
        TaskCompletionSource _change = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Exception? _failed;
        long _got;
        const string TooMuch = "The other device sent more data than expected.";

        /// <summary>Why no more of it is taken. Null: nothing is wrong.</summary>
        public IOException? Wrong => Volatile.Read(ref _failed) is { } why ? why as IOException ?? new(why.Message, why) : null;

        internal async Task TakeAsync(IPiece piece)
        {
            // It is the session that calls this. What goes wrong here is this file's, and must not end the session.
            try
            {
                if (_failed is not null) { piece.Dispose(); return; }
                if (_got + piece.Length > most) throw new IOException(TooMuch);
                var length = piece.Length;
                await write(piece);
                Interlocked.Add(ref _got, length);
            }
            catch (Exception ex)
            {
                piece.Dispose();
                Volatile.Write(ref _failed, ex);
                failed?.Invoke();
            }
            Interlocked.Exchange(ref _change, new(TaskCreationOptions.RunContinuationsAsynchronously)).TrySetResult();
        }

        /// <summary>Waits until all of it is here.</summary>
        /// <param name="length">In bytes, as the other device has said.</param>
        public async Task WholeAsync(long length, CancellationToken stop)
        {
            while (true)
            {
                var change = Volatile.Read(ref _change).Task; // before the look
                if (Wrong is { } wrong) throw wrong;
                if (Interlocked.Read(ref _got) is var got && got == length) return;
                if (got > length) throw new IOException(TooMuch);
                if (await Task.WhenAny(change, files._session.Closed).WaitAsync(stop) != change && !change.IsCompleted) throw new GoneException();
            }
        }

        public void Dispose() => files._expected.TryRemove(key, out _);
    }
}
