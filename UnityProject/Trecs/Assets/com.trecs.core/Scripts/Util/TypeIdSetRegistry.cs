using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using Unity.Burst;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace Trecs.Internal
{
    /// <summary>
    /// The members of each interned <see cref="TypeIdSet"/>, sorted by value, for Burst code and C#.
    /// Main thread only. Outlives a domain reload: <see cref="TypeIdSetRegistry"/> clears it.
    /// </summary>
    internal unsafe struct NativeTypeIdSets
    {
        // Id: XOR of the members, 1 where that gives 0. Null.Id: the empty set.
        UnsafeHashMap<int, RangeInt> _ranges;
        UnsafeList<int> _members;

        static readonly SharedStatic<NativeTypeIdSets> _shared =
            SharedStatic<NativeTypeIdSets>.GetOrCreate<NativeTypeIdSets, Key>();

        public static ref NativeTypeIdSets Shared => ref _shared.Data;

        public static void Clear()
        {
            ref var sets = ref Shared;
            if (!sets._members.IsCreated)
            {
                sets._ranges = new(256, Allocator.Persistent);
                sets._members = new(1024, Allocator.Persistent);
            }

            sets._ranges.Clear();
            sets._members.Clear();
            sets._ranges.Add(TypeIdSet.Null.Id, default);
        }

        public readonly bool Contains(int set) => _ranges.ContainsKey(set);

        /// <summary>Sorted. Valid until the next set is made.</summary>
        public readonly UnsafeList<int>.ReadOnly GetMembers(int set)
        {
            var range = GetRange(set);
            return new UnsafeList<int>(_members.Ptr + range.start, range.length).AsReadOnly();
        }

        public readonly bool HasMember(int set, int member)
        {
            foreach (int found in GetMembers(set))
            {
                if (found == member)
                {
                    return true;
                }
            }

            return false;
        }

        public int FromSingle(int member) => Add(TypeIdSet.Null.Id, member);

        /// <returns>The set with the member added.</returns>
        public int Add(int set, int member)
        {
            if (HasMember(set, member))
            {
                return set;
            }

            // By index: appending can move the members.
            var range = GetRange(set);
            int start = _members.Length;
            bool isAdded = false;
            for (int i = range.start; i < range.end; i++)
            {
                int found = _members[i];
                if (!isAdded && member < found)
                {
                    _members.Add(member);
                    isAdded = true;
                }

                _members.Add(found);
            }

            if (!isAdded)
            {
                _members.Add(member);
            }

            return Intern(start, TypeIdSetRegistry.CombineId(set, new TypeId(member)));
        }

        /// <returns>The union.</returns>
        public int Combine(int a, int b)
        {
            if (a == b || b == TypeIdSet.Null.Id)
            {
                return a;
            }

            if (a == TypeIdSet.Null.Id)
            {
                return b;
            }

            var rangeA = GetRange(a);
            var rangeB = GetRange(b);
            int start = _members.Length;
            int ia = rangeA.start;
            int ib = rangeB.start;
            int id = 0;
            while (ia < rangeA.end || ib < rangeB.end)
            {
                int next =
                    ib == rangeB.end ? _members[ia]
                    : ia == rangeA.end ? _members[ib]
                    : Math.Min(_members[ia], _members[ib]);
                if (ia < rangeA.end && _members[ia] == next)
                {
                    ia++;
                }

                if (ib < rangeB.end && _members[ib] == next)
                {
                    ib++;
                }

                _members.Add(next);
                id ^= next;
            }

            return Intern(start, id == 0 ? 1 : id);
        }

        readonly RangeInt GetRange(int set)
        {
            bool isKnown = _ranges.TryGetValue(set, out var range);
            if (!isKnown)
                ThrowSetUnknown(set);
            return range;
        }

        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        static void ThrowSetUnknown(int set) =>
            throw new InvalidOperationException(
                $"Set {set} is a tag or component set that no code made in C#. Make it once in C#, for example as TagSet<A, B>.Value."
            );

        // The members from start on, just appended, are of the set id. Keeps them if the set is new.
        int Intern(int start, int id)
        {
            var range = new RangeInt(start, _members.Length - start);
            if (_ranges.TryGetValue(id, out var existing))
            {
                AssertSameMembers(existing, range);
                _members.Length = start;
                return id;
            }

            _ranges.Add(id, range);
            return id;
        }

        [
            System.Diagnostics.Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"),
            System.Diagnostics.Conditional("UNITY_DOTS_DEBUG")
        ]
        readonly void AssertSameMembers(RangeInt a, RangeInt b)
        {
            bool isSame = a.length == b.length;
            for (int i = 0; isSame && i < a.length; i++)
            {
                isSame = _members[a.start + i] == _members[b.start + i];
            }

            if (!isSame)
                throw new InvalidOperationException(
                    "Two different tag or component sets have the same id: the XOR of their members collides"
                );
        }

        struct Key { }
    }

    /// <summary>
    /// The C# face of <see cref="NativeTypeIdSets"/>: members as <see cref="TypeId"/>s, and names.
    /// Backs both <see cref="ComponentTypeIdSet"/> and <see cref="TagSet"/>.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [NoAutoStaticsCleanup]
    internal static class TypeIdSetRegistry
    {
        static readonly Dictionary<int, TypeId[]> _members = new();
        static readonly Dictionary<int, string> _names = new() { { TypeIdSet.Null.Id, "Null" } };

        static TypeIdSetRegistry() => NativeTypeIdSets.Clear();

        /// <summary>Id of the set with member added, member not yet in it. Null.Id stands for the empty set. Registers nothing.</summary>
        public static int CombineId(int setId, TypeId member)
        {
            int id = setId ^ member.Value;
            return id == 0 ? 1 : id;
        }

        public static TypeIdSet FromSingle(TypeId member) =>
            new(NativeTypeIdSets.Shared.FromSingle(member.Value));

        public static TypeIdSet AddMember(TypeIdSet existing, TypeId member) =>
            new(NativeTypeIdSets.Shared.Add(existing.Id, member.Value));

        public static TypeIdSet Combine(TypeIdSet a, TypeIdSet b) =>
            new(NativeTypeIdSets.Shared.Combine(a.Id, b.Id));

        public static IReadOnlyList<TypeId> GetMembers(TypeIdSet set)
        {
            TrecsAssert.That(UnityThreadHelper.IsMainThread);
            if (!_members.TryGetValue(set.Id, out var members))
            {
                var found = NativeTypeIdSets.Shared.GetMembers(set.Id);
                members = new TypeId[found.Length];
                int i = 0;
                foreach (int member in found)
                {
                    members[i++] = new TypeId(member);
                }

                _members.Add(set.Id, members);
            }

            return members;
        }

        public static string SetToString(TypeIdSet set)
        {
            if (!_names.TryGetValue(set.Id, out var name))
            {
                name = string.Format(
                    "{0} ({1})",
                    GetMembers(set).Select(m => m.ToString()).OrderBy(s => s).Join("-"),
                    set.Id
                );
                _names.Add(set.Id, name);
            }

            return name;
        }
    }
}
