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
        readonly WorldAccessor _world;
        readonly DeferredSetAccessor<T> _deferred;

        internal SetAccessor(WorldAccessor world)
        {
            _world = world;
            _deferred = new DeferredSetAccessor<T>(world);
        }

        /// <inheritdoc cref="DeferredSetAccessor{T}.DeferredAdd(EntityIndex)"/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void DeferredAdd(EntityIndex entityIndex) => _deferred.DeferredAdd(entityIndex);

        /// <inheritdoc cref="DeferredSetAccessor{T}.DeferredAdd(EntityHandle)"/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void DeferredAdd(EntityHandle entityHandle) => _deferred.DeferredAdd(entityHandle);

        /// <inheritdoc cref="DeferredSetAccessor{T}.DeferredRemove(EntityIndex)"/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void DeferredRemove(EntityIndex entityIndex) =>
            _deferred.DeferredRemove(entityIndex);

        /// <inheritdoc cref="DeferredSetAccessor{T}.DeferredRemove(EntityHandle)"/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void DeferredRemove(EntityHandle entityHandle) =>
            _deferred.DeferredRemove(entityHandle);

        /// <inheritdoc cref="DeferredSetAccessor{T}.DeferredClear"/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void DeferredClear() => _deferred.DeferredClear();

        /// <summary>
        /// Synchronous read view. Waits for the jobs that write the set, once.
        /// </summary>
        public SetRead<T> Read
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => new(_world.ToConcurrent(), _world.SyncSetForRead(SetId<T>.Value));
        }

        /// <summary>
        /// Synchronous read and write view. Waits for all jobs that use the set, once.
        /// </summary>
        public SetWrite<T> Write
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => new(_world.ToConcurrent(), _world.SyncSetForWrite(SetId<T>.Value));
        }
    }
}
