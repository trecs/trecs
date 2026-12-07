using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;

namespace Trecs
{
    /// <summary>
    /// Independent disable channels for non-deterministic system toggles.
    /// A system runs only when no channel has it disabled.
    /// <para>
    /// Channel state is ephemeral: defaults to "all enabled" at world init,
    /// is not part of snapshot/restore, and is not part of recording/playback
    /// state. Use <see cref="WorldAccessor.SetSystemPaused"/> for pauses that
    /// must be deterministic.
    /// </para>
    /// </summary>
    /// <remarks>
    /// Each channel is independently controlled by a different concern:
    /// <list type="bullet">
    /// <item><c>Editor</c> — toggled by the Trecs Hierarchy inspector.</item>
    /// <item><c>Playback</c> — toggled by recording playback to silence input systems.</item>
    /// <item><c>User</c> — toggled by application-side user code (debug menus, kill switches).</item>
    /// </list>
    /// </remarks>
    [Flags]
    public enum EnableChannel
    {
        Editor = 1 << 0,
        Playback = 1 << 1,
        User = 1 << 2,
    }
}

namespace Trecs.Internal
{
    /// <summary>
    /// Owns per-system enable state used by <c>SystemRunner</c> to skip systems.
    /// Two independent layers, both keyed by stable system index:
    /// <list type="bullet">
    /// <item>Channels (<see cref="EnableChannel"/>): non-deterministic, ephemeral, not serialized.</item>
    /// <item>Paused: deterministic, included in world snapshot/recording state.</item>
    /// </list>
    /// </summary>
    /// <summary>
    /// Which systems run: for C# and Burst code. Veto bits: a set bit is a channel or a pause
    /// that blocks the system, so independent callers (Editor / Playback / User) never clobber
    /// each other. Copies share the arrays.
    /// </summary>
    internal struct SystemEnableBits
    {
        const int BitsPerWord = 64;
        const int WordMask = BitsPerWord - 1;

        public NativeArray<int> ChannelMasks;
        public NativeArray<ulong> PausedWords;

        public SystemEnableBits(int systemCount)
        {
            ChannelMasks = new NativeArray<int>(
                systemCount,
                Allocator.Persistent,
                NativeArrayOptions.ClearMemory
            );
            // At least one word, so the buffer is valid for an empty world.
            PausedWords = new NativeArray<ulong>(
                Math.Max((systemCount + BitsPerWord - 1) / BitsPerWord, 1),
                Allocator.Persistent,
                NativeArrayOptions.ClearMemory
            );
        }

        public readonly int SystemCount => ChannelMasks.Length;

        public readonly int WordCount => PausedWords.Length;

        public readonly bool IsEnabled(int systemIndex, EnableChannel channel)
        {
            AssertValidIndex(systemIndex);
            return (ChannelMasks[systemIndex] & (int)channel) == 0;
        }

        public void SetEnabled(int systemIndex, EnableChannel channel, bool enabled)
        {
            AssertValidIndex(systemIndex);
            ChannelMasks[systemIndex] = enabled
                ? ChannelMasks[systemIndex] & ~(int)channel
                : ChannelMasks[systemIndex] | (int)channel;
        }

        public readonly bool IsPaused(int systemIndex)
        {
            AssertValidIndex(systemIndex);
            return (PausedWords[systemIndex / BitsPerWord] & (1ul << (systemIndex & WordMask)))
                != 0;
        }

        public void SetPaused(int systemIndex, bool paused)
        {
            AssertValidIndex(systemIndex);
            int word = systemIndex / BitsPerWord;
            ulong mask = 1ul << (systemIndex & WordMask);
            PausedWords[word] = paused ? PausedWords[word] | mask : PausedWords[word] & ~mask;
        }

        // Once per system per tick.
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly bool ShouldSkip(int systemIndex) =>
            ChannelMasks[systemIndex] != 0
            || (PausedWords[systemIndex / BitsPerWord] & (1ul << (systemIndex & WordMask))) != 0;

        public readonly bool IsEffectivelyEnabled(int systemIndex)
        {
            AssertValidIndex(systemIndex);
            return !ShouldSkip(systemIndex);
        }

        public void Dispose()
        {
            ChannelMasks.Dispose();
            PausedWords.Dispose();
        }

        readonly void AssertValidIndex(int systemIndex) =>
            TrecsAssert.That(
                (uint)systemIndex < (uint)ChannelMasks.Length,
                "System index out of range"
            );
    }

    [EditorBrowsable(EditorBrowsableState.Never)]
    public sealed class SystemEnableState
    {
        SystemEnableBits _bits;
        bool _isInitialized;
        bool _isDisposed;

        internal SystemEnableBits Bits => _bits;

        public void Initialize(int systemCount)
        {
            TrecsDebugAssert.That(!_isInitialized);
            TrecsDebugAssert.That(!_isDisposed);
            TrecsDebugAssert.That(systemCount >= 0);
            _bits = new SystemEnableBits(systemCount);
            _isInitialized = true;
        }

        public void Dispose()
        {
            TrecsDebugAssert.That(!_isDisposed);

            if (_isInitialized)
            {
                _bits.Dispose();
            }

            _isDisposed = true;
        }

        public int SystemCount
        {
            get
            {
                TrecsDebugAssert.That(_isInitialized);
                return _bits.SystemCount;
            }
        }

        public bool IsSystemEnabled(int systemIndex, EnableChannel channel) =>
            _bits.IsEnabled(systemIndex, channel);

        public void SetSystemEnabled(int systemIndex, EnableChannel channel, bool enabled) =>
            _bits.SetEnabled(systemIndex, channel, enabled);

        public bool IsSystemPaused(int systemIndex) => _bits.IsPaused(systemIndex);

        public void SetSystemPaused(int systemIndex, bool paused) =>
            _bits.SetPaused(systemIndex, paused);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool ShouldSkipSystem(int systemIndex) => _bits.ShouldSkip(systemIndex);

        public bool IsSystemEffectivelyEnabled(int systemIndex) =>
            _bits.IsEffectivelyEnabled(systemIndex);

        public unsafe void Serialize(ISerializationWriter writer)
        {
            TrecsDebugAssert.That(_isInitialized);

            // Channels are intentionally NOT serialized — they're ephemeral
            // and reapplied by their respective owners (BundleReplayer for
            // EnableChannel.Playback, the editor for EnableChannel.Editor,
            // and application code for EnableChannel.User) on each session.
            writer.Write("SystemCount", _bits.SystemCount);
            writer.Write("WordCount", _bits.WordCount);
            writer.BlitWriteRawBytes(
                "PausedBits",
                NativeArrayUnsafeUtility.GetUnsafeReadOnlyPtr(_bits.PausedWords),
                _bits.WordCount * sizeof(ulong)
            );
        }

        public unsafe void Deserialize(ISerializationReader reader)
        {
            TrecsDebugAssert.That(_isInitialized);

            var serializedSystemCount = reader.Read<int>("SystemCount");
            var serializedWordCount = reader.Read<int>("WordCount");

            TrecsDebugAssert.IsEqual(serializedSystemCount, _bits.SystemCount);
            TrecsDebugAssert.IsEqual(serializedWordCount, _bits.WordCount);
            reader.BlitReadRawBytes(
                "PausedBits",
                NativeArrayUnsafeUtility.GetUnsafePtr(_bits.PausedWords),
                _bits.WordCount * sizeof(ulong)
            );
        }
    }
}
