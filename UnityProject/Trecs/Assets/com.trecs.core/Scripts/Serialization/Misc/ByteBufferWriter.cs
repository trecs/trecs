using System;
using System.Buffers;
using System.ComponentModel;

namespace Trecs.Internal
{
    /// <summary>
    /// Growable byte buffer for serialization. Unlike <see cref="ArrayBufferWriter{T}"/>,
    /// <see cref="Clear"/> keeps the old bytes instead of zeroing them: a writer reused for
    /// megabyte snapshots would otherwise clear the previous snapshot on every start. Bytes
    /// past <see cref="WrittenCount"/> are undefined.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public sealed class ByteBufferWriter : IBufferWriter<byte>
    {
        byte[] _buffer;
        int _count;

        public ByteBufferWriter(int initialCapacity)
        {
            TrecsAssert.That(initialCapacity > 0, "ByteBufferWriter: capacity must be positive");
            _buffer = new byte[initialCapacity];
        }

        public int WrittenCount => _count;

        // For pinning; valid until the next write that grows the buffer.
        internal byte[] Buffer => _buffer;

        public ReadOnlySpan<byte> WrittenSpan => new(_buffer, 0, _count);

        public void Clear() => _count = 0;

        public void Advance(int count)
        {
            TrecsDebugAssert.That(
                count >= 0 && _count + count <= _buffer.Length,
                "ByteBufferWriter.Advance: {0} bytes past the requested span",
                count
            );
            _count += count;
        }

        public Memory<byte> GetMemory(int sizeHint = 0)
        {
            Reserve(sizeHint);
            return new Memory<byte>(_buffer, _count, _buffer.Length - _count);
        }

        public Span<byte> GetSpan(int sizeHint = 0)
        {
            Reserve(sizeHint);
            return new Span<byte>(_buffer, _count, _buffer.Length - _count);
        }

        void Reserve(int sizeHint)
        {
            int needed = _count + Math.Max(sizeHint, 1);
            if (needed <= _buffer.Length)
            {
                return;
            }

            var grown = new byte[Math.Max(needed, _buffer.Length * 2)];
            System.Buffer.BlockCopy(_buffer, 0, grown, 0, _count);
            _buffer = grown;
        }
    }
}
