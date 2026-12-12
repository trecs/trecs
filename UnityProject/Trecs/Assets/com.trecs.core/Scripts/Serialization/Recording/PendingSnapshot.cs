using System;
using Trecs.Internal;
using Unity.Collections;
using Unity.Jobs;

namespace Trecs
{
    /// <summary>
    /// A capture from <see cref="SnapshotSerializer.BeginSaveSnapshot"/> whose jobs may still
    /// run. <see cref="Payload"/> has its final length now and its bytes after
    /// <see cref="Complete"/>.
    /// </summary>
    public sealed class PendingSnapshot
    {
        readonly PinnedBytes _pinnedPayload;
        readonly JobHandle _handle;
        readonly NativeReference<ulong> _checksum;
        bool _isCompleted;

        internal PendingSnapshot(
            int fixedFrame,
            ReadOnlyMemory<byte> payload,
            PinnedBytes pinnedPayload,
            JobHandle handle,
            NativeReference<ulong> checksum
        )
        {
            FixedFrame = fixedFrame;
            Payload = payload;
            _pinnedPayload = pinnedPayload;
            _handle = handle;
            _checksum = checksum;
        }

        public int FixedFrame { get; }

        public ReadOnlyMemory<byte> Payload { get; }

        /// <summary>Waits for the jobs, unpins the payload and returns its checksum. Once only.</summary>
        public ulong Complete()
        {
            TrecsAssert.That(!_isCompleted, "PendingSnapshot.Complete: already completed");
            _isCompleted = true;
            _handle.Complete();
            ulong checksum = _checksum.Value;
            _checksum.Dispose();
            _pinnedPayload.Dispose();
            return checksum;
        }
    }
}
