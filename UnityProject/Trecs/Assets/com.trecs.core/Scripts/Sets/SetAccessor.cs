using System.Runtime.CompilerServices;

namespace Trecs
{
    /// <summary>
    /// Lightweight set gateway returned by <see cref="WorldAccessor.Set{T}"/>.
    /// Selects the set's timing mode:
    /// <list type="bullet">
    ///   <item><description><see cref="DeferredAdd(EntityHandle)"/> / <see cref="DeferredRemove(EntityHandle)"/> / <see cref="DeferredClear"/> — queue for next submission. No sync, no per-call cost beyond an enqueue.</description></item>
    ///   <item><description><see cref="Read"/> — synchronous read view. Syncs outstanding writer jobs once at acquisition.</description></item>
    ///   <item><description><see cref="Write"/> — synchronous read+write view. Syncs outstanding readers and writers once at acquisition.</description></item>
    /// </list>
    /// Cache the returned <c>.Read</c> / <c>.Write</c> view for repeated access in tight loops.
    /// <c>Deferred*</c> methods sit directly on the accessor — there's no state to cache between calls.
    /// </summary>
    public readonly ref struct SetAccessor<T>
        where T : struct, IEntitySet
    {
        readonly SystemWorld _world;

        internal SetAccessor(SystemWorld world)
        {
            _world = world;
        }

        /// <summary>
        /// Queues adding the entity for the next submission.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void DeferredAdd(EntityIndex entityIndex) =>
            _world.ToNative().DeferredSetAdd<T>(entityIndex);

        /// <inheritdoc cref="DeferredAdd(EntityIndex)"/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void DeferredAdd(EntityHandle entityHandle) =>
            _world.ToNative().DeferredSetAdd<T>(entityHandle);

        /// <summary>
        /// Queues removing the entity for the next submission.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void DeferredRemove(EntityIndex entityIndex) =>
            _world.ToNative().DeferredSetRemove<T>(entityIndex);

        /// <inheritdoc cref="DeferredRemove(EntityIndex)"/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void DeferredRemove(EntityHandle entityHandle) =>
            _world.ToNative().DeferredSetRemove<T>(entityHandle);

        /// <summary>
        /// Queues clearing the set for the next submission.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void DeferredClear() => _world.ToNative().DeferredSetClear<T>();

        /// <summary>
        /// Synchronous read view. Waits for the jobs that write the set, once.
        /// </summary>
        public SetRead<T> Read
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => new(_world.ToNative(), _world.SyncSetForRead(SetId<T>.Value));
        }

        /// <summary>
        /// Synchronous read and write view. Waits for all jobs that use the set, once.
        /// </summary>
        public SetWrite<T> Write
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => new(_world.ToNative(), _world.SyncSetForWrite(SetId<T>.Value));
        }
    }
}
