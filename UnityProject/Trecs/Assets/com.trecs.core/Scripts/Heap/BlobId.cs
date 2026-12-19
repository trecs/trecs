using System;

namespace Trecs
{
    /// <summary>
    /// Identifier for a shared blob allocation in <see cref="BlobRef{T}"/> and
    /// <see cref="NativeBlobRef{T}"/> heaps. Callers always supply an explicit
    /// <see cref="BlobId"/> for persistent allocations — construct one directly
    /// or use <see cref="BlobIdGenerator.FromKey"/>,
    /// <see cref="BlobIdGenerator.FromBytes"/>, or <see cref="UniqueHashGenerator"/>
    /// to obtain one with the semantics you want. A zero value represents a null
    /// (unallocated) blob.
    /// </summary>
    [TypeId(283746019)]
    public readonly struct BlobId : IEquatable<BlobId>, IComparable<BlobId>
    {
        public readonly long Value;

        public BlobId(long value)
        {
            Value = value;
        }

        public static readonly BlobId Null = default;

        public bool IsNull
        {
            get { return Value == 0; }
        }

        public bool Equals(BlobId other)
        {
            return Value == other.Value;
        }

        public override bool Equals(object obj)
        {
            return obj is BlobId other && Equals(other);
        }

        // Stable hash across sessions.
        public override int GetHashCode()
        {
            return Value.GetHashCode();
        }

        // Null (0) does not sort first: content-hash ids can be negative.
        public int CompareTo(BlobId other)
        {
            return Value.CompareTo(other.Value);
        }

        public static bool operator ==(BlobId left, BlobId right)
        {
            return left.Equals(right);
        }

        public static bool operator !=(BlobId left, BlobId right)
        {
            return !left.Equals(right);
        }

        public override string ToString()
        {
            return Value.ToString();
        }
    }
}
