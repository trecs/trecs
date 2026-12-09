using System;
using System.Diagnostics;
using Trecs.Internal;

namespace Trecs.Collections
{
    /// <summary>
    /// Deterministic random number generator using xoshiro128** algorithm.
    /// Reference: https://prng.di.unimi.it/ (public domain / CC0)
    /// Seeded via SplitMix64 to expand a single ulong seed into 128-bit state.
    /// A value: a copy draws its own stream. Draw from the world's through a ref
    /// (<c>ref var rng = ref World.FixedRng</c>). Default: invalid, all-zero state.
    /// </summary>
    public struct Rng
    {
        uint _s0,
            _s1,
            _s2,
            _s3;

        public Rng(ulong seed)
        {
            // Use SplitMix64 to expand the seed into 128 bits of state
            ulong sm = seed;
            ulong t0 = SplitMix64(ref sm);
            ulong t1 = SplitMix64(ref sm);
            _s0 = (uint)t0;
            _s1 = (uint)(t0 >> 32);
            _s2 = (uint)t1;
            _s3 = (uint)(t1 >> 32);
            // Ensure state is not all-zero
            if ((_s0 | _s1 | _s2 | _s3) == 0)
            {
                _s1 = 1;
            }
        }

        Rng(uint s0, uint s1, uint s2, uint s3)
        {
            CheckSeed(s0, s1, s2, s3);
            _s0 = s0;
            _s1 = s1;
            _s2 = s2;
            _s3 = s3;
        }

        public static Rng FromState(uint s0, uint s1, uint s2, uint s3)
        {
            return new Rng(s0, s1, s2, s3);
        }

        public readonly (uint s0, uint s1, uint s2, uint s3) GetState()
        {
            return (_s0, _s1, _s2, _s3);
        }

        public void SetState(uint s0, uint s1, uint s2, uint s3)
        {
            CheckSeed(s0, s1, s2, s3);
            _s0 = s0;
            _s1 = s1;
            _s2 = s2;
            _s3 = s3;
        }

        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        static void CheckSeed(uint s0, uint s1, uint s2, uint s3)
        {
            if ((s0 | s1 | s2 | s3) == 0)
                throw new InvalidOperationException("Rng state must not be all-zero");
        }

        public Rng Fork()
        {
            return new Rng(NextUlong());
        }

        static ulong SplitMix64(ref ulong state)
        {
            ulong z = state += 0x9e3779b97f4a7c15ul;
            z = (z ^ (z >> 30)) * 0xbf58476d1ce4e5b9ul;
            z = (z ^ (z >> 27)) * 0x94d049bb133111ebul;
            return z ^ (z >> 31);
        }

        static uint RotateLeft(uint x, int k)
        {
            return (x << k) | (x >> (32 - k));
        }

        uint NextState()
        {
            CheckSeeded();
            uint result = RotateLeft(_s1 * 5, 7) * 9;
            uint t = _s1 << 9;

            _s2 ^= _s0;
            _s3 ^= _s1;
            _s1 ^= _s2;
            _s0 ^= _s3;

            _s2 ^= t;
            _s3 = RotateLeft(_s3, 11);

            return result;
        }

        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        readonly void CheckSeeded()
        {
            if ((_s0 | _s1 | _s2 | _s3) == 0)
                throw new InvalidOperationException(
                    "Rng state is all-zero: a default Rng, not seeded"
                );
        }

        /// <summary>
        /// Random number between 0 and 1
        /// </summary>
        public float Next()
        {
            return (NextUint() >> 8) * (1.0f / 16777216.0f);
        }

        public float NextFloat(float minValue, float maxValue)
        {
            CheckMinMax(minValue, maxValue);
            return minValue + (maxValue - minValue) * Next();
        }

        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        static void CheckMinMax(float minValue, float maxValue)
        {
            if (!(maxValue >= minValue))
                throw new InvalidOperationException(
                    $"maxValue {maxValue} must not be less than minValue {minValue}"
                );
        }

        public long NextLong()
        {
            uint high = NextUint();
            uint low = NextUint();
            return ((long)high << 32) | low;
        }

        public ulong NextUlong()
        {
            uint high = NextUint();
            uint low = NextUint();
            return ((ulong)high << 32) | low;
        }

        public uint NextUint()
        {
            return NextState();
        }

        public uint NextUint(uint exclusiveMax)
        {
            CheckExclusiveMax(exclusiveMax);

            // Debiased modulo reduction
            uint threshold = ((uint)-exclusiveMax) % exclusiveMax;

            while (true)
            {
                uint r = NextUint();

                if (r >= threshold)
                {
                    return r % exclusiveMax;
                }
            }
        }

        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        static void CheckExclusiveMax(uint exclusiveMax)
        {
            if (exclusiveMax == 0)
                throw new InvalidOperationException("exclusiveMax must be positive");
        }

        public bool NextBool()
        {
            return (NextUint() & 1) == 0;
        }

        public int NextInt(int minValue, int maxValueExclusive)
        {
            CheckMinBelowMax(minValue, maxValueExclusive);

            long range = (long)maxValueExclusive - (long)minValue;
            uint boundedRange = range <= uint.MaxValue ? (uint)range : uint.MaxValue - 1;

            return (int)(minValue + NextUint(boundedRange));
        }

        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        static void CheckMinBelowMax(int minValue, int maxValueExclusive)
        {
            if (maxValueExclusive <= minValue)
                throw new InvalidOperationException(
                    $"maxValueExclusive {maxValueExclusive} must be greater than minValue {minValue}"
                );
        }

        public int NextInt()
        {
            return unchecked((int)NextUint());
        }
    }
}
