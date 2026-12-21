namespace BitTorrent;

/// <summary>Read-only view of a stream that fails once more than the allowed number of bytes has been read.</summary>
internal sealed class BoundedReadStream(Stream inner, long maximumBytes) : Stream
{
    private long total;

    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => total;
        set => throw new NotSupportedException();
    }

    public override int ReadByte()
    {
        int value = inner.ReadByte();
        if (value >= 0)
        {
            Count(1);
        }

        return value;
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        int read = inner.Read(buffer, offset, count);
        Count(read);
        return read;
    }

    public override void Flush()
    {
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    private void Count(int read)
    {
        total += read;
        if (total > maximumBytes)
        {
            throw new TorrentException($"Bencoded data exceeds the {maximumBytes}-byte limit.");
        }
    }
}
