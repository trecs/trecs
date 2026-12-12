using System;
using System.Runtime.InteropServices;
using Trecs.Internal;

namespace Trecs
{
    /// <summary>
    /// Opaque 32-bit handle to a heap or blob-cache slot. A zero value is null.
    /// Top 2 bits encode allocation scope: 0 = World, 1 = Input, 2 = Cache.
    /// </summary>
    [TypeId(604918273)]
    [StructLayout(LayoutKind.Sequential)]
    public readonly struct PtrHandle : IEquatable<PtrHandle>
    {
        internal const int ScopeShift = 30;
        internal const uint PayloadMask = (1u << ScopeShift) - 1u;
        internal const uint ScopeWorld = 0u;
        internal const uint ScopeInput = 1u;
        internal const uint ScopeCache = 2u;

        public readonly uint Value;

        /// <summary>
        /// Sentinel value representing a null handle. <see cref="IsNull"/> returns <c>true</c> for this value.
        /// </summary>
        public static readonly PtrHandle Null;

        public PtrHandle(uint value)
        {
            Value = value;
        }

        public readonly bool IsNull
        {
            get { return Value == 0; }
        }

        internal readonly bool IsWorld => Value != 0 && (Value >> ScopeShift) == ScopeWorld;
        internal readonly bool IsInput => (Value >> ScopeShift) == ScopeInput;
        internal readonly bool IsCache => (Value >> ScopeShift) == ScopeCache;

        internal static PtrHandle FromInput(uint rawId)
        {
            TrecsAssert.That(
                rawId != 0 && (rawId & ~PayloadMask) == 0,
                "PtrHandle.FromInput rawId {0} out of range [1, {1}]",
                rawId,
                PayloadMask
            );
            return new((ScopeInput << ScopeShift) | rawId);
        }

        internal static PtrHandle FromCache(uint rawId)
        {
            TrecsAssert.That(
                rawId != 0 && (rawId & ~PayloadMask) == 0,
                "PtrHandle.FromCache rawId {0} out of range [1, {1}]",
                rawId,
                PayloadMask
            );
            return new((ScopeCache << ScopeShift) | rawId);
        }

        public readonly bool Equals(PtrHandle other)
        {
            return Value == other.Value;
        }

        public override readonly bool Equals(object obj)
        {
            return obj is PtrHandle other && Equals(other);
        }

        // Stable hash across sessions.
        public override readonly int GetHashCode()
        {
            return unchecked((int)Value);
        }

        public static bool operator ==(PtrHandle left, PtrHandle right)
        {
            return left.Equals(right);
        }

        public static bool operator !=(PtrHandle left, PtrHandle right)
        {
            return !left.Equals(right);
        }

        public override readonly string ToString()
        {
            return Value.ToString();
        }
    }
}
