using AkashicRecords.Sync;

namespace AkashicRecords.Infrastructure.Storage;

/// <summary>
/// A read-only, seekable view of an object kept on the hub (its encrypted bytes), fetched by HTTP Range in blocks of
/// <see cref="BlockSize"/> as they are read: a few blocks stay in memory, never the whole object. Under
/// SlotFile.OpenRead a read of a range of the content then fetches only the chunks that hold it.
/// </summary>
public sealed class HubRangeStream : Stream
{
    public const int BlockSize = 1024 * 1024;
    private const int KeptBlocks = 4;

    private readonly Func<long, int, byte[]?> _fetch;
    private readonly long _length;
    private readonly LinkedList<(long Index, byte[] Bytes)> _blocks = new();
    private long _position;

    /// <param name="fetch">(offset, count) to the bytes of the object there (fewer at its end), null when unavailable.</param>
    public HubRangeStream(long length, Func<long, int, byte[]?> fetch)
    {
        _length = length;
        _fetch = fetch;
    }

    /// <summary>Over a hub object, through the cache store client (blocking calls, off the caller's context).</summary>
    public static HubRangeStream Over(CacheClient client, string name, long length) => new(length, (offset, count) =>
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        return Task.Run(() => client.GetRangeAsync(name, offset, count, cts.Token)).GetAwaiter().GetResult();
    });

    /// <summary>How many blocks were fetched (tests).</summary>
    public int Fetches { get; private set; }

    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => false;
    public override long Length => _length;

    public override long Position
    {
        get => _position;
        set => _position = value < 0 ? throw new ArgumentOutOfRangeException(nameof(value)) : value;
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        var total = 0;
        while (buffer.Length > 0 && _position < _length)
        {
            var index = _position / BlockSize;
            var block = Block(index);
            var inBlock = (int)(_position - index * BlockSize);
            if (inBlock >= block.Length) break;
            var n = Math.Min(buffer.Length, block.Length - inBlock);
            block.AsSpan(inBlock, n).CopyTo(buffer);
            buffer = buffer[n..];
            _position += n;
            total += n;
        }
        return total;
    }

    private byte[] Block(long index)
    {
        for (var node = _blocks.First; node is not null; node = node.Next)
        {
            if (node.Value.Index != index) continue;
            _blocks.Remove(node);
            _blocks.AddFirst(node);
            return node.Value.Bytes;
        }
        var offset = index * BlockSize;
        var count = (int)Math.Min(BlockSize, _length - offset);
        var bytes = _fetch(offset, count) ?? throw new IOException("Fichier indisponible pour l'instant (hub injoignable).");
        if (bytes.Length != count) throw new IOException("Fichier incomplet sur le hub.");
        Fetches++;
        _blocks.AddFirst((index, bytes));
        if (_blocks.Count > KeptBlocks) _blocks.RemoveLast();
        return bytes;
    }

    public override long Seek(long offset, SeekOrigin origin) => Position = origin switch
    {
        SeekOrigin.Begin => offset,
        SeekOrigin.Current => _position + offset,
        _ => _length + offset,
    };

    public override void Flush() { }
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing) _blocks.Clear();
        base.Dispose(disposing);
    }
}
