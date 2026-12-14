using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SteamKit2;

namespace FModel.Services.Steam;

internal sealed class ChunkCache(Func<DepotManifest.ChunkData, Task<byte[]>> download)
{
    private readonly ConcurrentDictionary<string, Lazy<Task<byte[]>>> chunks = new();
    private readonly ConcurrentQueue<string> order = new();
    private readonly SemaphoreSlim slots = new(8);
    private long bytes;
    public long Bytes => Interlocked.Read(ref bytes);
    public Action<long> Progress;

    public byte[] Read(DepotManifest.ChunkData chunk)
    {
        var key = Convert.ToHexString(chunk.ChunkID!);
        var item = chunks.GetOrAdd(key, _ => new Lazy<Task<byte[]>>(() => Task.Run(async () =>
        {
            await slots.WaitAsync();
            try
            {
                var data = await download(chunk);
                if (data.Length != chunk.UncompressedLength) throw new InvalidDataException("Short Steam chunk");
                var total = Interlocked.Add(ref bytes, chunk.CompressedLength);
                Progress?.Invoke(total);
                return data;
            }
            finally { slots.Release(); }
        })));
        try
        {
            var data = item.Value.GetAwaiter().GetResult();
            lock (order)
            {
                if (chunks.TryGetValue(key, out var current) && current == item && queued.Add(key))
                {
                    order.Enqueue(key);
                    if (order.Count > 256 && order.TryDequeue(out var old))
                    {
                        chunks.TryRemove(old, out _);
                        queued.Remove(old);
                    }
                }
            }
            return data;
        }
        catch
        {
            chunks.TryRemove(new(key, item));
            throw;
        }
    }

    private readonly System.Collections.Generic.HashSet<string> queued = new();
}

internal sealed class SteamCdnPakStream(DepotManifest.FileData file, ChunkCache cache) : Stream, ICloneable
{
    private readonly DepotManifest.ChunkData[] chunks = file.Chunks.OrderBy(c => c.Offset).ToArray();
    public object Clone() => MemberwiseClone();
    public override long Length { get; } = checked((long)file.TotalSize);
    public override long Position { get; set; }
    public override bool CanRead => true;
    public override bool CanWrite => false;
    public override bool CanSeek => true;

    public override long Seek(long offset, SeekOrigin origin) => Position = checked(offset + (origin switch
    {
        SeekOrigin.Begin => 0L, SeekOrigin.Current => Position, SeekOrigin.End => Length,
        _ => throw new ArgumentOutOfRangeException(nameof(origin))
    }));

    public override int Read(byte[] buffer, int offset, int count)
    {
        ValidateBufferArguments(buffer, offset, count);
        if (Position < 0) throw new IOException("Negative offset");
        int total = 0;
        while (total < count && Position < Length)
        {
            var chunk = FindChunk((ulong)Position) ?? throw new IOException($"No Steam chunk at {Position}");
            var data = cache.Read(chunk);
            var start = (int)(Position - (long)chunk.Offset);
            var size = Math.Min(data.Length - start, count - total);
            Buffer.BlockCopy(data, start, buffer, offset + total, size);
            Position += size;
            total += size;
        }
        return total;
    }

    private DepotManifest.ChunkData FindChunk(ulong offset)
    {
        int lo = 0, hi = chunks.Length - 1;
        while (lo <= hi)
        {
            var mid = lo + (hi - lo) / 2;
            var c = chunks[mid];
            if (offset < c.Offset) hi = mid - 1;
            else if (offset >= c.Offset + c.UncompressedLength) lo = mid + 1;
            else return c;
        }
        return null;
    }

    public override void Flush() { }
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
