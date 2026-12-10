using System;
using System.Diagnostics;
using Unity.Burst;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using UnityEngine;

namespace Trecs.Internal
{
    /// <summary>
    /// Makes what the scheduler meets for the first time: queries, plans, and the columns of
    /// main-thread access. Burst code and C# call the same code.
    /// </summary>
    internal static class JobPlanner
    {
        /// <returns>Its index among the queries.</returns>
        public static int MakeQuery(ref JobSchedulerData data, int world, in QueryTerms terms)
        {
            int start = data.Groups.Length;
            for (int g = 0; g < data.Facts.Count; g++)
            {
                var group = GroupIndex.FromIndex(g);
                if (Matches(ref data, terms, group))
                {
                    AssertCanQuery(ref data, world, group);
                    data.Groups.Add(
                        new JobPlanGroup
                        {
                            Group = group,
                            CountColumn = data.Table.FindFirst(group),
                        }
                    );
                }
            }

            data.Queries.Add(new RangeInt(start, data.Groups.Length - start));
            return data.Queries.Length - 1;
        }

        /// <returns>Its index among the plans.</returns>
        public static int MakePlan(ref JobSchedulerData data, in JobPlanKey key)
        {
            var type = NativeJobTypes.Shared.Get(key.JobType);
            var groups = default(RangeInt);
            if (key.Query != JobSchedulerData.OwnQuery)
            {
                groups = data.Queries[key.Query];
            }
            else if (!type.OwnQuery.IsEmpty)
            {
                groups = data.Queries[data.GetQuery(key.World, type.OwnQuery)];
            }

            var plan = new JobPlan
            {
                ReflectionData = type.ReflectionData,
                Fields = new RangeInt(data.Fields.Length, type.Fields.length),
                Groups = groups,
                NameId = -key.JobType,
                World = key.World,
            };
            for (int f = type.Fields.start; f < type.Fields.end; f++)
            {
                var spec = NativeJobTypes.Shared.Fields[f];
                data.Fields.Add(MakeField(ref data, key, plan, spec));
            }

            data.Plans.Add(plan);
            return data.Plans.Length - 1;
        }

        /// <returns>The column of a component in a group, with the role rules checked. NoColumn: the group lacks the component.</returns>
        public static int FindColumn(
            ref JobSchedulerData data,
            int world,
            GroupIndex group,
            TypeId component,
            bool isWrite
        )
        {
            int column = data.Table.Find(component, group);
            if (column != ComponentTable.NoColumn)
            {
                AssertCanAccess(ref data, world, column, isWrite);
                data.LogAccess(world, group, component, isWrite);
            }

            return column;
        }

        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        public static void CheckAndLogColumnAccess(
            ref JobSchedulerData data,
            int world,
            int column,
            bool isWrite
        )
        {
            ref var col = ref data.Table[column];
            var key = new ColumnKey
            {
                World = world,
                Group = col.Group,
                Component = col.Component,
                IsWrite = (byte)(isWrite ? 1 : 0),
            };
            if (!data.AccessColumns.ContainsKey(key))
            {
                AssertCanAccess(ref data, world, column, isWrite);
                data.LogAccess(world, col.Group, col.Component, isWrite);
                data.AccessColumns.Add(key, column);
            }
        }

        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        public static void CheckAndLogLookupAccess(
            ref JobSchedulerData data,
            int world,
            int lookup,
            bool isWrite
        )
        {
            var columns = data.Lookups[lookup].Columns;
            for (int i = columns.start; i < columns.end; i++)
            {
                CheckAndLogColumnAccess(ref data, world, data.ColumnIndices[i], isWrite);
            }
        }

        static JobField MakeField(
            ref JobSchedulerData data,
            in JobPlanKey key,
            in JobPlan plan,
            in JobFieldSpec spec
        )
        {
            var field = new JobField
            {
                Kind = spec.Kind,
                Offset = spec.Offset,
                StaticSafetyId = spec.StaticSafetyId,
                Columns = new RangeInt(data.ColumnIndices.Length, 0),
                Found = ComponentTable.NoColumn,
            };
            var tags =
                spec.TagParameter < 0
                    ? spec.Tags
                    : new TagSet(
                        NativeTypeIdSets.Shared.Combine(
                            spec.Tags.Id,
                            key.Tags[spec.TagParameter].Id
                        )
                    );
            bool isWrite =
                spec.Kind
                is JobFieldKind.IterationWrite
                    or JobFieldKind.BufferWrite
                    or JobFieldKind.SingleWrite
                    or JobFieldKind.LookupWrite;
            switch (spec.Kind)
            {
                case JobFieldKind.IterationRead:
                case JobFieldKind.IterationWrite:
                    for (int g = plan.Groups.start; g < plan.Groups.end; g++)
                    {
                        var group = data.Groups[g].Group;
                        int column = FindColumn(
                            ref data,
                            key.World,
                            group,
                            spec.Component,
                            isWrite
                        );
                        if (column == ComponentTable.NoColumn && plan.IsCallback)
                        {
                            FailMissing(
                                ref data,
                                plan,
                                group,
                                spec.Component,
                                "a group that the entity callback matches lacks a component that it iterates. Narrow it via tags, or set MatchByComponents = true on its [ForEachEntity]. Group: "
                            );
                        }

                        AddColumn(ref data, ref field, column);
                    }

                    break;
                case JobFieldKind.BufferRead:
                case JobFieldKind.BufferWrite:
                {
                    var group = FindSingleGroup(ref data, tags, plan);
                    int column = FindColumn(ref data, key.World, group, spec.Component, isWrite);
                    if (column == ComponentTable.NoColumn)
                    {
                        FailMissing(
                            ref data,
                            plan,
                            group,
                            spec.Component,
                            "the group lacks the component. Group: "
                        );
                    }

                    AddColumn(ref data, ref field, column);
                    break;
                }
                case JobFieldKind.Group:
                case JobFieldKind.Handles:
                    field.Group = FindSingleGroup(ref data, tags, plan);
                    break;
                case JobFieldKind.SingleRead:
                case JobFieldKind.SingleWrite:
                {
                    int resource = data.Table.GetResource(spec.Component);
                    for (int g = 0; g < data.Facts.Count; g++)
                    {
                        var group = GroupIndex.FromIndex(g);
                        if (data.Facts.HasTags(group, tags))
                        {
                            int column = data.Table.Find(resource, group);
                            if (column != ComponentTable.NoColumn)
                            {
                                AddColumn(ref data, ref field, column);
                            }
                        }
                    }

                    break;
                }
                case JobFieldKind.LookupRead:
                case JobFieldKind.LookupWrite:
                    field.Lookup = data.GetLookup(data.Table.GetResource(spec.Component), tags);
                    CheckAndLogLookupAccess(ref data, key.World, field.Lookup, isWrite);
                    break;
            }

            return field;
        }

        static void AddColumn(ref JobSchedulerData data, ref JobField field, int column)
        {
            data.ColumnIndices.Add(column);
            field.Columns.length++;
        }

        static bool Matches(ref JobSchedulerData data, in QueryTerms terms, GroupIndex group)
        {
            ref var facts = ref data.Facts;
            for (int i = 0; i < terms.Count; i++)
            {
                int id = terms.GetId(i);
                bool isMatch = terms.GetKind(i) switch
                {
                    QueryTermKind.Tag => facts.HasTag(group, id),
                    QueryTermKind.NoTag => !facts.HasTag(group, id),
                    QueryTermKind.Component => HasComponent(ref data, group, id),
                    QueryTermKind.NoComponent => !HasComponent(ref data, group, id),
                    QueryTermKind.Tags => facts.HasTags(group, new TagSet(id)),
                    QueryTermKind.NoTags => !facts.HasAnyTag(group, new TagSet(id)),
                    QueryTermKind.Components => HasComponents(ref data, group, id, isAll: true),
                    _ => !HasComponents(ref data, group, id, isAll: false),
                };
                if (!isMatch)
                {
                    return false;
                }
            }

            return true;
        }

        static bool HasComponent(ref JobSchedulerData data, GroupIndex group, int component) =>
            data.Table.Find(new TypeId(component), group) != ComponentTable.NoColumn;

        // isAll: whether it has all of the set, else whether it has any.
        static bool HasComponents(ref JobSchedulerData data, GroupIndex group, int set, bool isAll)
        {
            foreach (int component in NativeTypeIdSets.Shared.GetMembers(set))
            {
                if (HasComponent(ref data, group, component) != isAll)
                {
                    return !isAll;
                }
            }

            return isAll;
        }

        // Of the groups with the tags: the one, or else the one with the fewest tags, which must
        // be of the same template as the others and have a subset of the tags of each of them.
        static GroupIndex FindSingleGroup(ref JobSchedulerData data, TagSet tags, in JobPlan plan)
        {
            ref var facts = ref data.Facts;
            var found = GroupIndex.Null;
            int foundTags = int.MaxValue;
            int template = -1;
            bool isAmbiguous = false;
            for (int g = 0; g < facts.Count; g++)
            {
                var group = GroupIndex.FromIndex(g);
                if (!facts.HasTags(group, tags))
                {
                    continue;
                }

                if (template >= 0 && facts.GetTemplate(group) != template)
                {
                    FailGroup(
                        ref data,
                        plan,
                        tags,
                        "its tags match groups of more than one template. Add a tag that only the template you mean has."
                    );
                }

                template = facts.GetTemplate(group);
                int count = facts.GetTagCount(group);
                isAmbiguous = count == foundTags || (isAmbiguous && count > foundTags);
                if (count < foundTags)
                {
                    found = group;
                    foundTags = count;
                }
            }

            if (found.IsNull)
            {
                FailGroup(ref data, plan, tags, "no group has its tags.");
            }

            if (isAmbiguous)
            {
                FailGroup(
                    ref data,
                    plan,
                    tags,
                    "more than one group with its tags has the fewest tags. Narrow it with another tag."
                );
            }

#if ENABLE_UNITY_COLLECTIONS_CHECKS || UNITY_DOTS_DEBUG
            for (int g = 0; g < facts.Count; g++)
            {
                var group = GroupIndex.FromIndex(g);
                if (facts.HasTags(group, tags) && !facts.IsSubset(found, group))
                {
                    FailGroup(
                        ref data,
                        plan,
                        tags,
                        "the groups with its tags are not each a subset of the next. Narrow it with another tag."
                    );
                }
            }
#endif

            return found;
        }

        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        static void AssertCanQuery(ref JobSchedulerData data, int world, GroupIndex group)
        {
            if (IsFixed(data.Worlds[world]) && data.Facts.IsVariableUpdateOnly(group))
            {
                FixedString512Bytes message =
                    "A query of a Fixed-role accessor matches a group of a [VariableUpdateOnly] template, which holds render-rate state. Narrow it, for example with WithoutTags, or query from a Variable system. Group: ";
                message.Append(data.Facts.GetName(group));
                SchedulerFailure.Throw(message);
            }
        }

        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        static void AssertCanAccess(ref JobSchedulerData data, int world, int column, bool isWrite)
        {
            var accessor = data.Worlds[world];
            var flags = data.Table[column].Flags;
            bool isVariableOnly = (flags & ColumnFlags.VariableUpdateOnly) != 0;
            bool isUnrestricted = accessor.CanMutateSimulation && accessor.CanUseVariableData;
            FixedString512Bytes problem = default;
            if (!isWrite)
            {
                if (IsFixed(accessor) && isVariableOnly)
                {
                    problem =
                        "A Fixed-role accessor reads a [VariableUpdateOnly] component, which holds render-rate state that would leak into the simulation. Component: ";
                }
            }
            else if ((flags & ColumnFlags.Constant) != 0)
            {
                problem =
                    "A [Constant] component cannot change after the entity is made. Set it at AddEntity. Component: ";
            }
            else if (isUnrestricted) { }
            else if ((flags & ColumnFlags.Input) != 0)
            {
                problem =
                    "Only World.AddInput, in an Input-phase system, writes an [Input] component, so that recording and playback can replay it. Component: ";
            }
            else if (IsFixed(accessor) && isVariableOnly)
            {
                problem =
                    "A Fixed-role accessor writes a [VariableUpdateOnly] component, which holds render-rate state. Component: ";
            }
            else if (!IsFixed(accessor) && !isVariableOnly)
            {
                problem =
                    "A Variable-role accessor writes simulation state. Declare the component [VariableUpdateOnly], or write it from a Fixed system. Component: ";
            }

            if (problem.Length > 0)
            {
                problem.Append(data.Facts.GetComponentName(data.Table[column].Component));
                problem.Append((FixedString32Bytes)", group: ");
                problem.Append(data.Facts.GetName(data.Table[column].Group));
                SchedulerFailure.Throw(problem);
            }
        }

        static bool IsFixed(in ConcurrentWorld accessor) =>
            accessor.CanMutateSimulation && !accessor.CanUseVariableData;

        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        static void FailMissing(
            ref JobSchedulerData data,
            in JobPlan plan,
            GroupIndex group,
            TypeId component,
            in FixedString512Bytes problem
        )
        {
            var details = problem;
            details.Append(data.Facts.GetName(group));
            details.Append((FixedString32Bytes)", component: ");
            details.Append(data.Facts.GetComponentName(component));
            SchedulerFailure.ThrowOfJob(plan, details);
        }

        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        static void FailGroup(
            ref JobSchedulerData data,
            in JobPlan plan,
            TagSet tags,
            in FixedString512Bytes problem
        )
        {
            FixedString512Bytes details = "A field asks for the one group of a tag set, but ";
            details.Append(problem);
            details.Append((FixedString32Bytes)" Tag set id: ");
            details.Append(tags.Id);
            SchedulerFailure.ThrowOfJob(plan, details);
        }
    }

    /// <summary>
    /// A check of the caller's code that the scheduler fails, in Burst code or C#. Gated like
    /// TrecsAssert.
    /// </summary>
    internal static class SchedulerFailure
    {
        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        public static void ThrowOfJob(in JobPlan plan, in FixedString512Bytes problem)
        {
            FixedString512Bytes message = "Job ";
            message.Append(NativeJobTypes.Shared.Get(-plan.NameId).Name);
            message.Append((FixedString32Bytes)": ");
            message.Append(problem);
            Throw(message);
        }

        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        public static void Throw(in FixedString512Bytes message)
        {
            // Burst takes a FixedString as an interpolation argument, not as a string.
            throw new InvalidOperationException($"{message}");
        }
    }
}
