using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using UnityEngine;

namespace Trecs.Internal
{
    /// <summary>
    /// What queries and plans read of the groups of a world, for Burst code. Fixed once the world is
    /// built.
    /// </summary>
    internal struct GroupFacts : IDisposable
    {
        // [group]: into _tags, sorted.
        UnsafeList<RangeInt> _tagRanges;
        UnsafeList<int> _tags;

        // [group]: its template, by the template's position among those of the world.
        UnsafeList<int> _templates;

        // [group]: 1 where its template is [VariableUpdateOnly].
        UnsafeList<byte> _isVariableUpdateOnly;

        // [group]: the template and the tags, for messages.
        UnsafeList<FixedString128Bytes> _names;

        // TypeId value: the component's name, for messages.
        UnsafeHashMap<int, FixedString64Bytes> _componentNames;

        public GroupIndex Global;

        public GroupFacts(WorldInfo worldInfo, AllocatorManager.AllocatorHandle allocator)
        {
            int count = worldInfo.AllGroups.Count;
            _tagRanges = new(count, allocator);
            _tags = new(count * 4, allocator);
            _templates = new(count, allocator);
            _isVariableUpdateOnly = new(count, allocator);
            _names = new(count, allocator);
            _componentNames = new(256, allocator);
            Global = worldInfo.GlobalGroup;

            var templates = new Dictionary<Template, int>();
            for (int g = 0; g < count; g++)
            {
                var group = GroupIndex.FromIndex(g);
                var tags = NativeTypeIdSets.Shared.GetMembers(worldInfo.ToTagSet(group).Id);
                _tagRanges.Add(new RangeInt(_tags.Length, tags.Length));
                foreach (int tag in tags)
                {
                    _tags.Add(tag);
                }

                var resolved = worldInfo.GetResolvedTemplateForGroup(group);
                if (!templates.TryGetValue(resolved.Template, out int template))
                {
                    template = templates.Count;
                    templates.Add(resolved.Template, template);
                }

                _templates.Add(template);
                _isVariableUpdateOnly.Add((byte)(resolved.VariableUpdateOnly ? 1 : 0));
                var name = new FixedString128Bytes();
                name.CopyFromTruncated(
                    $"{resolved.Template.DebugName}[{worldInfo.ToTagSet(group)}]"
                );
                _names.Add(name);
                foreach (var builder in resolved.ComponentBuilders)
                {
                    var componentName = new FixedString64Bytes();
                    componentName.CopyFromTruncated(builder.ComponentType.Name);
                    _componentNames.TryAdd(builder.TypeId.Value, componentName);
                }
            }
        }

        public void Dispose()
        {
            _tagRanges.Dispose();
            _tags.Dispose();
            _templates.Dispose();
            _isVariableUpdateOnly.Dispose();
            _names.Dispose();
            _componentNames.Dispose();
        }

        public readonly bool IsCreated => _tags.IsCreated;

        public readonly int Count => _tagRanges.Length;

        public readonly int GetTagCount(GroupIndex group) => _tagRanges[group.Index].length;

        public readonly int GetTemplate(GroupIndex group) => _templates[group.Index];

        public readonly bool IsVariableUpdateOnly(GroupIndex group) =>
            _isVariableUpdateOnly[group.Index] != 0;

        public readonly FixedString128Bytes GetName(GroupIndex group) => _names[group.Index];

        public readonly FixedString64Bytes GetComponentName(TypeId component) =>
            _componentNames.TryGetValue(component.Value, out var name)
                ? name
                : "(no template has it)";

        public readonly bool HasTag(GroupIndex group, int tag)
        {
            var range = _tagRanges[group.Index];
            for (int i = range.start; i < range.end; i++)
            {
                if (_tags[i] == tag)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>The group has every tag of the set.</summary>
        public readonly bool HasTags(GroupIndex group, TagSet tags)
        {
            foreach (int tag in NativeTypeIdSets.Shared.GetMembers(tags.Id))
            {
                if (!HasTag(group, tag))
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>The group has a tag of the set.</summary>
        public readonly bool HasAnyTag(GroupIndex group, TagSet tags)
        {
            foreach (int tag in NativeTypeIdSets.Shared.GetMembers(tags.Id))
            {
                if (HasTag(group, tag))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>The tags of one group are all tags of the other.</summary>
        public readonly bool IsSubset(GroupIndex group, GroupIndex other)
        {
            var range = _tagRanges[group.Index];
            for (int i = range.start; i < range.end; i++)
            {
                if (!HasTag(other, _tags[i]))
                {
                    return false;
                }
            }

            return true;
        }
    }
}
