using System.Collections.Concurrent;
using Spgn;

namespace SpgnWriter;

/// <summary>
/// Append-only journal of encoded records for a run in progress. A journal file is the records' CBOR maps
/// concatenated, nothing else. Records are written and flushed to disk one at a time on a background thread,
/// so the game thread never waits on disk I/O and a crash loses at most the records still queued.
/// </summary>
public sealed class JournalWriter : IDisposable
{
    private readonly BlockingCollection<byte[]> _queue;
    private readonly Thread _thread;
    private readonly FileStream _stream;
    private readonly ManualResetEventSlim _idle = new(true);
    private int _pending;
    private volatile bool _disposed;

    public JournalWriter(string path, int queueBound = 8192)
    {
        Path = path;
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        _stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read, 1 << 16);
        _queue = new BlockingCollection<byte[]>(queueBound);
        _thread = new Thread(Run) { IsBackground = true, Name = "cairn-recorder journal" };
        _thread.Start();
    }

    public string Path { get; }

    /// <summary>True after a write failed or the queue overflowed; the tape is then marked incomplete.</summary>
    public bool Degraded { get; private set; }

    public string? LastError { get; private set; }

    /// <summary>Queues one encoded record. Returns false when the journal can no longer accept records.</summary>
    public bool Append(byte[] record)
    {
        if (_disposed || Degraded) return false;
        Interlocked.Increment(ref _pending);
        _idle.Reset();
        if (_queue.TryAdd(record)) return true;
        Done();
        Degraded = true;
        LastError = "journal queue full";
        return false;
    }

    /// <summary>Blocks until every queued record is on disk, or the timeout passes.</summary>
    public bool Drain(TimeSpan timeout) => _idle.Wait(timeout);

    private void Run()
    {
        foreach (byte[] record in _queue.GetConsumingEnumerable())
        {
            try
            {
                if (!Degraded)
                {
                    _stream.Write(record);
                    _stream.Flush(flushToDisk: true);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ObjectDisposedException)
            {
                Degraded = true;
                LastError = ex.Message;
            }
            finally
            {
                Done();
            }
        }
    }

    private void Done()
    {
        if (Interlocked.Decrement(ref _pending) == 0) _idle.Set();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _queue.CompleteAdding();
        _thread.Join(TimeSpan.FromSeconds(10));
        try { _stream.Dispose(); }
        catch (IOException) { }
        _queue.Dispose();
    }
}

/// <summary>Reads a journal back into its records.</summary>
public static class JournalReader
{
    public sealed record Result(List<byte[]> Records, List<CborMap> Maps, int DroppedTailBytes);

    /// <summary>
    /// Splits a journal into records. A record cut off by a crash at the end of the file is dropped and
    /// reported in <see cref="Result.DroppedTailBytes"/>; anything that is not a CBOR map ends the scan the same way.
    /// </summary>
    public static Result Read(byte[] bytes)
    {
        var records = new List<byte[]>();
        var maps = new List<CborMap>();
        int pos = 0;
        while (pos < bytes.Length)
        {
            var reader = new CborReader(bytes, pos);
            object? item;
            try { item = reader.Read(); }
            catch (Exception ex) when (ex is IndexOutOfRangeException or ArgumentException or FormatException or OverflowException)
            {
                break;
            }
            if (item is not Dictionary<object, object?> map || reader.Position > bytes.Length) break;
            records.Add(bytes[pos..reader.Position]);
            maps.Add(new CborMap(map));
            pos = reader.Position;
        }
        return new Result(records, maps, bytes.Length - pos);
    }

    public static Result Read(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return Read(memory.ToArray());
    }
}
