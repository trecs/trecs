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
        public QueryBuilder Query() => default;

        public void Iterate(QueryBuilder own) => _ownQuery = own.Terms;

        /// <param name="parameter">Among the tag parameters of the schedule call.</param>
        /// <param name="own">Of the field itself.</param>
        public TagSet Tags(int parameter, TagSet own = default)
        {
            _tagParameter = parameter;
            return own;
        }

        public void IterationRead<TJob, T>(ref TJob job, ref ComponentBufferRead<T> field)
            where TJob : struct
            where T : unmanaged, IEntityComponent =>
            Add<TJob, ComponentBufferRead<T>, T>(
                JobFieldKind.IterationRead,
                ref job,
                ref field,
                default,
                GetBufferSafetyId<T>(isWrite: false)
            );

        public void IterationWrite<TJob, T>(ref TJob job, ref ComponentBufferWrite<T> field)
            where TJob : struct
            where T : unmanaged, IEntityComponent =>
            Add<TJob, ComponentBufferWrite<T>, T>(
                JobFieldKind.IterationWrite,
                ref job,
                ref field,
                default,
                GetBufferSafetyId<T>(isWrite: true)
            );

        public void IterationGroup<TJob>(ref TJob job, ref GroupIndex field)
            where TJob : struct => Add(JobFieldKind.IterationGroup, ref job, ref field);

        public void IterationHandles<TJob>(ref TJob job, ref EntityHandleBuffer field)
            where TJob : struct => Add(JobFieldKind.IterationHandles, ref job, ref field);

        public void IterationOffset<TJob>(ref TJob job, ref int field)
            where TJob : struct => Add(JobFieldKind.IterationOffset, ref job, ref field);

        public void BufferRead<TJob, T>(ref TJob job, ref ComponentBufferRead<T> field, TagSet tags)
            where TJob : struct
            where T : unmanaged, IEntityComponent =>
            Add<TJob, ComponentBufferRead<T>, T>(
                JobFieldKind.BufferRead,
                ref job,
                ref field,
                tags,
                GetBufferSafetyId<T>(isWrite: false)
            );

        public void BufferWrite<TJob, T>(
            ref TJob job,
            ref ComponentBufferWrite<T> field,
            TagSet tags
        )
            where TJob : struct
            where T : unmanaged, IEntityComponent =>
            Add<TJob, ComponentBufferWrite<T>, T>(
                JobFieldKind.BufferWrite,
                ref job,
                ref field,
                tags,
                GetBufferSafetyId<T>(isWrite: true)
            );

        public void Group<TJob>(ref TJob job, ref GroupIndex field, TagSet tags)
            where TJob : struct => Add(JobFieldKind.Group, ref job, ref field, tags);

        public void Handles<TJob>(ref TJob job, ref EntityHandleBuffer field, TagSet tags)
            where TJob : struct => Add(JobFieldKind.Handles, ref job, ref field, tags);

        public void SingleRead<TJob, T>(ref TJob job, ref ComponentRead<T> field, TagSet tags)
            where TJob : struct
            where T : unmanaged, IEntityComponent =>
            Add<TJob, ComponentRead<T>, T>(
                JobFieldKind.SingleRead,
                ref job,
                ref field,
                tags,
                GetBufferSafetyId<T>(isWrite: false)
            );

        public void SingleWrite<TJob, T>(ref TJob job, ref ComponentWrite<T> field, TagSet tags)
            where TJob : struct
            where T : unmanaged, IEntityComponent =>
            Add<TJob, ComponentWrite<T>, T>(
                JobFieldKind.SingleWrite,
                ref job,
                ref field,
                tags,
                GetBufferSafetyId<T>(isWrite: true)
            );

        public void LookupRead<TJob, T>(ref TJob job, ref ComponentLookupRead<T> field, TagSet tags)
            where TJob : struct
            where T : unmanaged, IEntityComponent
        {
            int staticSafetyId = 0;
#if ENABLE_UNITY_COLLECTIONS_CHECKS
            staticSafetyId = ComponentLookupRead<T>.StaticSafetyId;
#endif
            Add<TJob, ComponentLookupRead<T>, T>(
                JobFieldKind.LookupRead,
                ref job,
                ref field,
                tags,
                staticSafetyId
            );
        }

        public void LookupWrite<TJob, T>(
            ref TJob job,
            ref ComponentLookupWrite<T> field,
            TagSet tags
        )
            where TJob : struct
            where T : unmanaged, IEntityComponent
        {
            int staticSafetyId = 0;
#if ENABLE_UNITY_COLLECTIONS_CHECKS
            staticSafetyId = ComponentLookupWrite<T>.StaticSafetyId;
#endif
            Add<TJob, ComponentLookupWrite<T>, T>(
                JobFieldKind.LookupWrite,
                ref job,
                ref field,
                tags,
                staticSafetyId
            );
        }

        public void World<TJob>(ref TJob job, ref ConcurrentWorld field)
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
                ? ComponentBufferWrite<T>.StaticSafetyId
                : ComponentBufferRead<T>.StaticSafetyId;
#else
            return 0;
#endif
        }
    }
}
