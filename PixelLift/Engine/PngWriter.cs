using System.Buffers.Binary;
using System.IO.Compression;
using System.IO.Hashing;

namespace PixelLift.Engine;

// Stream stripes directly to PNG. A 24 MP original would otherwise need a
// second contiguous 1.5 GB buffer just for the uncompressed 4x output.
internal sealed partial class PngWriter : IDisposable
{
    private readonly Stream _output;
    private readonly byte[] _row;
    private readonly MemoryStream _pending = new();
    private readonly ZLibStream _compress;
    private int _remaining;

    public PngWriter(Stream stream, int width, int height)
    {
        _output = stream;
        _remaining = height;
        _row = new byte[1 + width * 4];
        _row[0] = 1; // PNG Sub filter with four bytes per pixel
        _compress = new ZLibStream(_pending, CompressionLevel.Fastest, leaveOpen: true);
        stream.Write([137, 80, 78, 71, 13, 10, 26, 10]);
        Span<byte> header = stackalloc byte[13];
        header.Clear();
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header[4..], height);
        header[8] = 8;
        header[9] = 6; // 8-bit RGBA
        WriteChunk("IHDR"u8, header);
    }

    public void WriteRow(ReadOnlySpan<byte> rgba)
    {
        if (_remaining == 0 || rgba.Length != _row.Length - 1) throw new InvalidDataException();
        rgba[..4].CopyTo(_row.AsSpan(1));
        for (int i = 4; i < rgba.Length; i++)
            _row[i + 1] = unchecked((byte)(rgba[i] - rgba[i - 4]));
        _compress.Write(_row);
        if (_pending.Length >= 65536) FlushData();
        _remaining--;
    }

    public void Finish()
    {
        if (_remaining != 0) throw new InvalidDataException();
        _compress.Dispose();
        FlushData();
        WriteChunk("IEND"u8, []);
    }

    private void FlushData()
    {
        if (_pending.Length == 0) return;
        WriteChunk("IDAT"u8, _pending.GetBuffer().AsSpan(0, (int)_pending.Length));
        _pending.SetLength(0);
    }

    private void WriteChunk(ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        Span<byte> value = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(value, data.Length);
        _output.Write(value);
        _output.Write(type);
        _output.Write(data);
        var crc = new Crc32();
        crc.Append(type);
        crc.Append(data);
        BinaryPrimitives.WriteUInt32BigEndian(value, crc.GetCurrentHashAsUInt32());
        _output.Write(value);
    }

    public void Dispose()
    {
        _compress.Dispose();
        _pending.Dispose();
    }
}
