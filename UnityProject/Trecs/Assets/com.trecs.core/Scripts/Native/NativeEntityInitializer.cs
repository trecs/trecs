using System;
using System.Runtime.CompilerServices;
using Trecs.Internal;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;

namespace Trecs
{
    // Builder returned by NativeWorldAccessor.AddEntity. Writes each .Set<T>
    // component into a fixed offset within the entity's pre-reserved slot in the
    // PerGroupAddBags cell — no variable-length tail, no per-component TypeId tag.
    //
    // The slot's `setMask` (TemplateComponentMask, 256-bit) tracks which
    // component slots the user wrote explicitly. The drain pipeline branches
    // per component:
    //   - If the corresponding bit is set in setMask → MemCpy from this slot.
    //   - Else, if the component's bit is set in the template's ZeroDefaultMask
    //     → MemClear in the destination.
    //   - Else → MemCpy from the template's default-bytes prototype.
    //
    // The struct stores raw pointers because it's a ref-struct returned by a
    // Burst-compiled job-safe method; bounds-checked NativeArray indexer access
    // would force the indexer through its safety handle on every .Set call.
    public readonly unsafe ref struct NativeEntityInitializer
    {
        readonly byte* _slotComponentBytes;
        readonly TemplateComponentMask* _setMaskPtr;
        readonly NativeComponentLayoutEntry* _layoutEntriesBase;
        readonly int _firstEntryIndex;
        readonly int _componentCount;
        readonly TemplateComponentMask _requiredMask;
        readonly UnsafeHashMap<long, int> _typeIdToCi;
        readonly long _groupKeyPrefix;
        readonly EntityHandle _handle;

        internal NativeEntityInitializer(
            byte* slotComponentBytes,
            TemplateComponentMask* setMaskPtr,
            NativeComponentLayoutEntry* layoutEntriesBase,
            in NativeTemplateLayoutHeader layout,
            UnsafeHashMap<long, int> typeIdToCi,
            long groupKeyPrefix,
            EntityHandle handle
        )
        {
            _slotComponentBytes = slotComponentBytes;
            _setMaskPtr = setMaskPtr;
            _layoutEntriesBase = layoutEntriesBase;
            _firstEntryIndex = layout.FirstComponentIndex;
            _componentCount = layout.ComponentCount;
            _requiredMask = layout.RequiredMask;
            _typeIdToCi = typeIdToCi;
            _groupKeyPrefix = groupKeyPrefix;
            _handle = handle;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public NativeEntityInitializer Set<T>(in T component)
            where T : unmanaged, IEntityComponent
        {
            int typeIdValue = TypeId<T>.Value.Value;
            // Composite key mirrors WorldComponentLayouts.MakeKey. Inlined here
            // so the hot path doesn't reach across files.
            long key = _groupKeyPrefix | (uint)typeIdValue;
            bool found = _typeIdToCi.TryGetValue(key, out int ci);
#if ENABLE_UNITY_COLLECTIONS_CHECKS || UNITY_DOTS_DEBUG
            if (!found)
            {
                throw new InvalidOperationException(
                    "Component type not found in template layout for AddEntity"
                );
            }
#endif
            var entry = _layoutEntriesBase[_firstEntryIndex + ci];
            *(T*)(_slotComponentBytes + entry.ByteOffset) = component;
            TemplateComponentMask.SetUnsafe(_setMaskPtr, ci);
            return this;
        }

        public EntityHandle Handle => _handle;

        /// <summary>Throws if a component without a default is not set. Debug only.</summary>
        public NativeEntityInitializer AssertComplete()
        {
#if (ENABLE_UNITY_COLLECTIONS_CHECKS || UNITY_DOTS_DEBUG) && !TRECS_IS_PROFILING
            for (int ci = 0; ci < _componentCount; ci++)
            {
                if (_requiredMask.IsSet(ci) && !_setMaskPtr->IsSet(ci))
                {
                    int typeId = _layoutEntriesBase[_firstEntryIndex + ci].TypeIdValue;
                    var message = (FixedString64Bytes)"AddEntity: component not set, type id ";
                    message.Append(typeId);
                    UnityEngine.Debug.LogError(message);
                    throw new InvalidOperationException(
                        "AddEntity: a component without a default was not set"
                    );
                }
            }
#endif
            return this;
        }
    }
}
