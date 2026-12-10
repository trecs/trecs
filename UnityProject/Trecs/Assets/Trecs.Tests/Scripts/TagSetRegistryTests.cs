using System;
using NUnit.Framework;
using NAssert = NUnit.Framework.Assert;

namespace Trecs.Tests
{
    // Verifies the TagSetRegistry's hash-collision guard. TagSet identity is
    // the XOR of member tag GUIDs, which is non-injective: two distinct sets
    // can XOR to the same int. Without the guard, the second registration
    // silently returns a TagSet aliased to the first set's contents — a
    // particularly nasty bug because queries and group lookups would
    // confidently return wrong results. The guard converts the collision
    // into a loud TrecsException at the second registration.
    //
    // We construct adversarial tags via the public `Tag(int, string)` constructor,
    // which bypasses TagFactory.CreateTag (the hashed-ID path) but still
    // registers a debug name (required for safe Tag.ToString in the
    // collision-throw diagnostic). The GUIDs are chosen at the far end of
    // the int range so they're vanishingly unlikely to collide with FNV-1a
    // hashes of real test-tag type names.
    //
    // Tag instances are declared as static fields so the debug-name
    // registration happens exactly once per AppDomain — repeated test runs
    // pollute the global TagSetRegistry, but each Tag instance is
    // idempotent.
    [TestFixture]
    public class TagSetRegistryTests
    {
        // Pair (A=0x70000001, B=0x70000002): XOR = 0x70000003.
        // Pair (C=0x70000005, D=0x70000006): XOR = 0x70000003 also — same
        // last-two-bits trick that bit the migration's TestPartition guids.
        static readonly Tag TagA = new(0x70000001);
        static readonly Tag TagB = new(0x70000002);
        static readonly Tag TagC = new(0x70000005);
        static readonly Tag TagD = new(0x70000006);

        // Cross-arity inputs: XGuid = aGuid XOR bGuid by construction.
        static readonly Tag CrossArityA = new(0x70000013 ^ 0x12345678);
        static readonly Tag CrossArityB = new(0x12345678);
        static readonly Tag CrossArityX = new(0x70000013);

        [Test]
        public void TagsToTagSet_SameTagsTwice_ReturnsSameId()
        {
            // Sanity: cache-hit on the SAME tags must succeed. The guard's
            // happy path is exercised here — different ordering still hashes
            // to the same id and the existing entry matches.
            var first = TagSet.FromTags(TagA, TagB);
            var second = TagSet.FromTags(TagB, TagA); // reversed; XOR is commutative
            NAssert.AreEqual(first.Id, second.Id);
        }

        [Test]
        public void TagsToTagSet_ColludingPairs_Throws()
        {
            // Register A^B first, then attempt C^D (same XOR). The guard
            // must surface this as a TrecsException rather than silently
            // returning a TagSet aliased to {A,B}.

            // Self-check: confirm the adversarial pair actually collides on XOR.
            NAssert.AreEqual(
                TagA.Value ^ TagB.Value,
                TagC.Value ^ TagD.Value,
                "Test inputs no longer collide; pick new guids."
            );

            // First registration succeeds and claims the slot (or it was already
            // claimed by a prior test run — either way the second registration
            // with mismatched tags must throw).
            TagSet.FromTags(TagA, TagB);

            // Second registration with different tags must throw.
            var ex = NAssert.Throws<InvalidOperationException>(() => TagSet.FromTags(TagC, TagD));
            StringAssert.Contains("the XOR of their members collides", ex.Message);
        }

        [Test]
        public void TagsToTagSet_SingleTagWithColludingSetId_Throws()
        {
            // Cross-arity collision: a singleton set {X} has id = X.Value;
            // a two-element set {A, B} has id = A.Value ^ B.Value. If those
            // happen to be equal, both register at the same id slot.
            NAssert.AreEqual(CrossArityA.Value ^ CrossArityB.Value, CrossArityX.Value);

            TagSet.FromTags(CrossArityA, CrossArityB);
            var ex = NAssert.Throws<InvalidOperationException>(() => TagSet.FromTags(CrossArityX));
            StringAssert.Contains("the XOR of their members collides", ex.Message);
        }

        // ── BurstableFromTags equivalence ────────────────────────────────────
        //
        // The Burst-safe XOR-based factory must produce the same TagSet.Id as
        // the registry-routed managed TagSet<T...>.Value for every input. If it
        // diverges, every Burst-job AddEntity<T...> call lands in the wrong
        // group (or fails to resolve). These are the foundational correctness
        // tests for the Burst-side fast path.

        [Test]
        public void BurstableFromTags_OneArg_MatchesGenericTagSet()
        {
            NAssert.AreEqual(TagSet<TestAlpha>.Value, TagSet.BurstableFromTags<TestAlpha>());
        }

        [Test]
        public void BurstableFromTags_TwoArgs_MatchesGenericTagSet()
        {
            NAssert.AreEqual(
                TagSet<TestAlpha, TestBeta>.Value,
                TagSet.BurstableFromTags<TestAlpha, TestBeta>()
            );
        }

        [Test]
        public void BurstableFromTags_ThreeArgs_MatchesGenericTagSet()
        {
            NAssert.AreEqual(
                TagSet<TestAlpha, TestBeta, TestGamma>.Value,
                TagSet.BurstableFromTags<TestAlpha, TestBeta, TestGamma>()
            );
        }

        [Test]
        public void BurstableFromTags_FourArgs_MatchesGenericTagSet()
        {
            NAssert.AreEqual(
                TagSet<TestAlpha, TestBeta, TestGamma, TestDelta>.Value,
                TagSet.BurstableFromTags<TestAlpha, TestBeta, TestGamma, TestDelta>()
            );
        }

        [Test]
        public void CompareTo_ReturnsCorrectOrdering()
        {
            var tagSetA = TagSet<TestAlpha>.Value;
            var tagSetB = TagSet<TestBeta>.Value;

            if (tagSetA.Id < tagSetB.Id)
            {
                NAssert.Less(
                    tagSetA.CompareTo(tagSetB),
                    0,
                    "CompareTo should return negative when this.Id < other.Id"
                );
                NAssert.Greater(
                    tagSetB.CompareTo(tagSetA),
                    0,
                    "CompareTo should return positive when this.Id > other.Id"
                );
            }
            else
            {
                NAssert.Greater(
                    tagSetA.CompareTo(tagSetB),
                    0,
                    "CompareTo should return positive when this.Id > other.Id"
                );
                NAssert.Less(
                    tagSetB.CompareTo(tagSetA),
                    0,
                    "CompareTo should return negative when this.Id < other.Id"
                );
            }

            NAssert.AreEqual(
                0,
                tagSetA.CompareTo(tagSetA),
                "CompareTo should return 0 for equal TagSets"
            );
        }

#if ENABLE_UNITY_COLLECTIONS_CHECKS || UNITY_DOTS_DEBUG
        [Test]
        public void BurstableFromTags_DuplicateTypeArgs_AssertsInDebug()
        {
            // XOR cancels duplicates, so the resulting id would diverge from
            // the managed-side dedup path. The assert catches the
            // misuse loudly.
            NAssert.Catch(() => TagSet.BurstableFromTags<TestAlpha, TestAlpha>());
            NAssert.Catch(() => TagSet.BurstableFromTags<TestAlpha, TestBeta, TestAlpha>());
            NAssert.Catch(() =>
                TagSet.BurstableFromTags<TestAlpha, TestBeta, TestGamma, TestAlpha>()
            );
        }
#endif

        [Test]
        public void Add_WhenExistingSetXorNormalizedToOne_MatchesCombine()
        {
            // Three tags whose XOR is 0 (normalized to 1), plus a fourth tag.
            var t1 = new Tag(0x71000001);
            var t2 = new Tag(0x72000002);
            var t3 = new Tag(t1.Value ^ t2.Value);
            var t4 = new Tag(0x74000010);

            NAssert.AreEqual(0, t1.Value ^ t2.Value ^ t3.Value);
            var zeroXorSet = TagSet.FromTags(t1, t2, t3);
            NAssert.AreEqual(1, zeroXorSet.Id);

            var viaAdd = TagSet.FromTags(t1, t2, t3, t4);
            var viaCombine = zeroXorSet.CombineWith(TagSet.FromTags(t2, t4));
            NAssert.AreEqual(t4.Value, viaAdd.Id);
            NAssert.AreEqual(viaCombine.Id, viaAdd.Id);
        }
    }
}
