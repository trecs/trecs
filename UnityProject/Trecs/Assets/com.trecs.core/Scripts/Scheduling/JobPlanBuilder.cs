using System.Collections.Generic;
using System.ComponentModel;
using Unity.Collections.LowLevel.Unsafe;

namespace Trecs.Internal
{
    /// <summary>
    /// Records the fields of one job type at load, for its plans. Source-generated code names the
    /// fields to fill.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public sealed class JobPlanBuilder
    {
        readonly List<JobFieldSpec> _fields = new();
        QueryTerms _ownQuery;

        // Of the next field: Tags runs just before the call that adds it.
        int _tagParameter = -1;

        internal JobPlanBuilder() { }

        internal List<JobFieldSpec> Fields => _fields;

        internal QueryTerms OwnQuery => _ownQuery;

        /// <summary>The start of the job's own query, without a world.</summary>
        public SystemQuery Query() => default;

        public void Iterate(SystemQuery own) => _ownQuery = own.Terms;

        /// <param name="parameter">Among the tag parameters of the schedule call.</param>
        /// <param name="own">Of the field itself.</param>
        public TagSet Tags(int parameter, TagSet own = default)
        {
            _tagParameter = parameter;
            return own;
        }

        public void IterationRead<TJob, T>(ref TJob job, ref NativeComponentBufferRead<T> field)
            where TJob : struct
            where T : unmanaged, IEntityComponent =>
            Add<TJob, NativeComponentBufferRead<T>, T>(
                JobFieldKind.IterationRead,
                ref job,
                ref field,
                default,
                GetBufferSafetyId<T>(isWrite: false)
            );

        public void IterationWrite<TJob, T>(ref TJob job, ref NativeComponentBufferWrite<T> field)
            where TJob : struct
            where T : unmanaged, IEntityComponent =>
            Add<TJob, NativeComponentBufferWrite<T>, T>(
                JobFieldKind.IterationWrite,
                ref job,
                ref field,
                default,
                GetBufferSafetyId<T>(isWrite: true)
            );

        public void IterationGroup<TJob>(ref TJob job, ref GroupIndex field)
            where TJob : struct => Add(JobFieldKind.IterationGroup, ref job, ref field);

        public void IterationHandles<TJob>(ref TJob job, ref NativeEntityHandleBuffer field)
            where TJob : struct => Add(JobFieldKind.IterationHandles, ref job, ref field);

        public void IterationOffset<TJob>(ref TJob job, ref int field)
            where TJob : struct => Add(JobFieldKind.IterationOffset, ref job, ref field);

        public void BufferRead<TJob, T>(
            ref TJob job,
            ref NativeComponentBufferRead<T> field,
            TagSet tags
        )
            where TJob : struct
            where T : unmanaged, IEntityComponent =>
            Add<TJob, NativeComponentBufferRead<T>, T>(
                JobFieldKind.BufferRead,
                ref job,
                ref field,
                tags,
                GetBufferSafetyId<T>(isWrite: false)
            );

        public void BufferWrite<TJob, T>(
            ref TJob job,
            ref NativeComponentBufferWrite<T> field,
            TagSet tags
        )
            where TJob : struct
            where T : unmanaged, IEntityComponent =>
            Add<TJob, NativeComponentBufferWrite<T>, T>(
                JobFieldKind.BufferWrite,
                ref job,
                ref field,
                tags,
                GetBufferSafetyId<T>(isWrite: true)
            );

        public void Group<TJob>(ref TJob job, ref GroupIndex field, TagSet tags)
            where TJob : struct => Add(JobFieldKind.Group, ref job, ref field, tags);

        public void Handles<TJob>(ref TJob job, ref NativeEntityHandleBuffer field, TagSet tags)
            where TJob : struct => Add(JobFieldKind.Handles, ref job, ref field, tags);

        public void SingleRead<TJob, T>(ref TJob job, ref NativeComponentRead<T> field, TagSet tags)
            where TJob : struct
            where T : unmanaged, IEntityComponent =>
            Add<TJob, NativeComponentRead<T>, T>(
                JobFieldKind.SingleRead,
                ref job,
                ref field,
                tags,
                GetBufferSafetyId<T>(isWrite: false)
            );

        public void SingleWrite<TJob, T>(
            ref TJob job,
            ref NativeComponentWrite<T> field,
            TagSet tags
        )
            where TJob : struct
            where T : unmanaged, IEntityComponent =>
            Add<TJob, NativeComponentWrite<T>, T>(
                JobFieldKind.SingleWrite,
                ref job,
                ref field,
                tags,
                GetBufferSafetyId<T>(isWrite: true)
            );

        public void LookupRead<TJob, T>(
            ref TJob job,
            ref NativeComponentLookupRead<T> field,
            TagSet tags
        )
            where TJob : struct
            where T : unmanaged, IEntityComponent
        {
            int staticSafetyId = 0;
#if ENABLE_UNITY_COLLECTIONS_CHECKS
            staticSafetyId = NativeComponentLookupRead<T>.StaticSafetyId;
#endif
            Add<TJob, NativeComponentLookupRead<T>, T>(
                JobFieldKind.LookupRead,
                ref job,
                ref field,
                tags,
                staticSafetyId
            );
        }

        public void LookupWrite<TJob, T>(
            ref TJob job,
            ref NativeComponentLookupWrite<T> field,
            TagSet tags
        )
            where TJob : struct
            where T : unmanaged, IEntityComponent
        {
            int staticSafetyId = 0;
#if ENABLE_UNITY_COLLECTIONS_CHECKS
            staticSafetyId = NativeComponentLookupWrite<T>.StaticSafetyId;
#endif
            Add<TJob, NativeComponentLookupWrite<T>, T>(
                JobFieldKind.LookupWrite,
                ref job,
                ref field,
                tags,
                staticSafetyId
            );
        }

        public void NativeWorld<TJob>(ref TJob job, ref NativeWorldAccessor field)
            where TJob : struct => Add(JobFieldKind.World, ref job, ref field);

        void Add<TJob, TField, T>(
            JobFieldKind kind,
            ref TJob job,
            ref TField field,
            TagSet tags,
            int staticSafetyId
        )
            where TJob : struct
            where TField : struct
            where T : unmanaged, IEntityComponent =>
            Add(kind, ref job, ref field, tags, TypeId<T>.Value, staticSafetyId);

        unsafe void Add<TJob, TField>(
            JobFieldKind kind,
            ref TJob job,
            ref TField field,
            TagSet tags = default,
            TypeId component = default,
            int staticSafetyId = 0
        )
            where TJob : struct
            where TField : struct
        {
            _fields.Add(
                new JobFieldSpec
                {
                    Kind = kind,
                    Offset = (int)(
                        (byte*)UnsafeUtility.AddressOf(ref field)
                        - (byte*)UnsafeUtility.AddressOf(ref job)
                    ),
                    StaticSafetyId = staticSafetyId,
                    Component = component,
                    Tags = tags,
                    TagParameter = _tagParameter,
                }
            );
            _tagParameter = -1;
        }

        static int GetBufferSafetyId<T>(bool isWrite)
            where T : unmanaged, IEntityComponent
        {
#if ENABLE_UNITY_COLLECTIONS_CHECKS
            return isWrite
                ? NativeComponentBufferWrite<T>.StaticSafetyId
                : NativeComponentBufferRead<T>.StaticSafetyId;
#else
            return 0;
#endif
        }
    }
}
