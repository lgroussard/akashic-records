using System.Buffers.Binary;
using System.Security.Cryptography;

namespace AkashicRecords.Infrastructure.Storage;

/// <summary>
/// At-rest format of a file kept in a profile slot (media, settings). Chunked AES-256-GCM so a reader can seek
/// without decrypting the whole file. Layout (all integers little-endian unless said otherwise):
/// <code>
/// header, 32 bytes:
///   0..3    magic  "AKPS" (0x41 0x4B 0x50 0x53)
///   4       version = 1
///   5..7    zero
///   8..19   file nonce, 12 random bytes (new for every write)
///   20..27  plaintext length, uint64 LE
///   28..31  chunk size, uint32 LE (65536 when written here; readers take it from the header, 1..16 MiB)
/// then ceil(length / chunkSize) chunks, chunk i (from 0) = ciphertext (chunkSize bytes, the last one shorter) || 16-byte tag
///   key   = fileKey (ProfileSlotKey)
///   nonce = file nonce with bytes 8..11 XORed with uint32 BIG-endian i
///   AAD   = the 32 header bytes
/// </code>
/// An empty file is the header alone. Chunk i starts at 32 + i * (chunkSize + 16). A file that does not start
/// with the magic is not in this format.
/// </summary>
public static class SlotFile
{
    public const int HeaderSize = 32;
    public const int TagSize = 16;
    public const int DefaultChunkSize = 64 * 1024;
    public const byte Version = 1;
    private const int MaxChunkSize = 16 * 1024 * 1024;
    private static ReadOnlySpan<byte> Magic => "AKPS"u8;

    /// <summary>True when the file exists and starts with this format's magic and version.</summary>
    public static bool HasHeader(string path)
    {
        try
        {
            using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1);
            Span<byte> head = stackalloc byte[5];
            return f.ReadAtLeast(head, 5, throwOnEndOfStream: false) == 5 && head[..4].SequenceEqual(Magic) && head[4] == Version;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Encrypts `length` bytes of `source` into `destination`, chunk by chunk.</summary>
    public static void Encrypt(Stream source, long length, Stream destination, byte[] key)
    {
        var header = new byte[HeaderSize];
        Magic.CopyTo(header);
        header[4] = Version;
        RandomNumberGenerator.Fill(header.AsSpan(8, 12));
        BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(20), (ulong)length);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(28), DefaultChunkSize);
        destination.Write(header);

        using var aes = new AesGcm(key, TagSize);
        var plain = new byte[DefaultChunkSize];
        var cipher = new byte[DefaultChunkSize];
        var tag = new byte[TagSize];
        var nonce = new byte[12];
        long done = 0;
        for (uint i = 0; done < length; i++)
        {
            var n = (int)Math.Min(DefaultChunkSize, length - done);
            source.ReadExactly(plain, 0, n);
            ChunkNonce(header, i, nonce);
            aes.Encrypt(nonce, plain.AsSpan(0, n), cipher.AsSpan(0, n), tag, header);
            destination.Write(cipher, 0, n);
            destination.Write(tag);
            done += n;
        }
        CryptographicOperations.ZeroMemory(plain);
    }

    public static byte[] Encrypt(ReadOnlySpan<byte> plain, byte[] key)
    {
        using var output = new MemoryStream(plain.Length + HeaderSize + TagSize * (plain.Length / DefaultChunkSize + 1));
        using var input = new MemoryStream(plain.ToArray(), writable: false);
        Encrypt(input, plain.Length, output, key);
        return output.ToArray();
    }

    /// <summary>Writes `plain` encrypted at `path` (replacing it).</summary>
    public static void WriteAllBytes(string path, ReadOnlySpan<byte> plain, byte[] key) =>
        File.WriteAllBytes(path, Encrypt(plain, key));

    /// <summary>A read-only, seekable stream of the decrypted content. Throws CryptographicException on tampering.</summary>
    public static Stream OpenRead(string path, byte[] key) =>
        new SlotReadStream(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1), key);

    /// <summary>The same over bytes already in memory (an object fetched from the hub). Takes ownership of `source`.</summary>
    public static Stream OpenRead(Stream source, byte[] key) => new SlotReadStream(source, key);

    public static byte[] ReadAllBytes(Stream source, byte[] key)
    {
        using var s = OpenRead(source, key);
        var result = new byte[s.Length];
        s.ReadExactly(result);
        return result;
    }

    public static byte[] ReadAllBytes(string path, byte[] key)
    {
        using var s = OpenRead(path, key);
        var result = new byte[s.Length];
        s.ReadExactly(result);
        return result;
    }

    internal static void ChunkNonce(ReadOnlySpan<byte> header, uint index, Span<byte> nonce)
    {
        header.Slice(8, 12).CopyTo(nonce);
        var counter = BinaryPrimitives.ReadUInt32BigEndian(nonce[8..]) ^ index;
        BinaryPrimitives.WriteUInt32BigEndian(nonce[8..], counter);
    }

    private sealed class SlotReadStream : Stream
    {
        private readonly Stream _file;
        private readonly AesGcm _aes;
        private readonly byte[] _header = new byte[HeaderSize];
        private readonly int _chunkSize;
        private readonly long _length;
        private readonly byte[] _cipher;
        private readonly byte[] _plain;
        private readonly byte[] _tag = new byte[TagSize];
        private readonly byte[] _nonce = new byte[12];
        private long _loadedChunk = -1;
        private int _loadedLength;
        private long _position;

        public SlotReadStream(Stream file, byte[] key)
        {
            _file = file;
            try
            {
                file.ReadExactly(_header);
                if (!_header.AsSpan(0, 4).SequenceEqual(Magic) || _header[4] != Version) throw new CryptographicException("not a slot file");
                _length = (long)BinaryPrimitives.ReadUInt64LittleEndian(_header.AsSpan(20));
                _chunkSize = (int)BinaryPrimitives.ReadUInt32LittleEndian(_header.AsSpan(28));
                if (_chunkSize is <= 0 or > MaxChunkSize || _length < 0) throw new CryptographicException("bad slot file header");
                var chunks = (_length + _chunkSize - 1) / _chunkSize;
                if (file.Length != HeaderSize + _length + chunks * TagSize) throw new CryptographicException("slot file truncated");
                _cipher = new byte[_chunkSize];
                _plain = new byte[_chunkSize];
                _aes = new AesGcm(key, TagSize);
            }
            catch
            {
                file.Dispose();
                throw;
            }
        }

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
                var chunk = _position / _chunkSize;
                Load(chunk);
                var inChunk = (int)(_position - chunk * _chunkSize);
                var n = Math.Min(buffer.Length, _loadedLength - inChunk);
                _plain.AsSpan(inChunk, n).CopyTo(buffer);
                buffer = buffer[n..];
                _position += n;
                total += n;
            }
            return total;
        }

        private void Load(long chunk)
        {
            if (chunk == _loadedChunk) return;
            var n = (int)Math.Min(_chunkSize, _length - chunk * _chunkSize);
            _file.Position = HeaderSize + chunk * (_chunkSize + (long)TagSize);
            _file.ReadExactly(_cipher, 0, n);
            _file.ReadExactly(_tag);
            ChunkNonce(_header, (uint)chunk, _nonce);
            _loadedChunk = -1;
            _aes.Decrypt(_nonce, _cipher.AsSpan(0, n), _tag, _plain.AsSpan(0, n), _header);
            _loadedChunk = chunk;
            _loadedLength = n;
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
            if (disposing)
            {
                _file.Dispose();
                _aes?.Dispose();
                CryptographicOperations.ZeroMemory(_plain);
            }
            base.Dispose(disposing);
        }
    }
}
