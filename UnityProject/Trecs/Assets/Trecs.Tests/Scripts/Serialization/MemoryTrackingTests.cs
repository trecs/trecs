#if ENABLE_UNITY_COLLECTIONS_CHECKS || UNITY_DOTS_DEBUG
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using UnityEngine;
using Trecs;
using Trecs.Internal;
using Trecs.Collections;
using Trecs.Serialization;

namespace Trecs.Tests
{
    [TestFixture]
    public class MemoryTrackingTests
    {
        SerializerRegistry _serializerRegistry;
        BinarySerializationWriter _writer;
        MemoryStream _memoryStream;

        [SetUp]
        public void Setup()
        {
            _serializerRegistry = new SerializerRegistry();
            DefaultTrecsSerializers.RegisterCommonTrecsSerializers(_serializerRegistry);

            // Register test-specific serializers
            _serializerRegistry.RegisterSerializer(new ListSerializer<int>());
            _serializerRegistry.RegisterSerializer(new IterableDictionarySerializer<int, string>());

            _writer = new BinarySerializationWriter(_serializerRegistry);
            _memoryStream = new MemoryStream();
        }

        [TearDown]
        public void TearDown()
        {
            _memoryStream?.Dispose();
        }

        [Test]
        public void TestMemoryTrackingReport()
        {
            // Reset the writer
            _writer.Start(
                TestConstants.Version,
                includeTypeChecks: true,
                flags: 0L,
                enableMemoryTracking: true
            );

            // Write some test data
            _writer.Write("PlayerPosition", new Vector3(1, 2, 3));
            _writer.Write("PlayerHealth", 100);
            _writer.WriteString("PlayerName", "TestPlayer");

            // Create a list of items
            var items = new List<int> { 1, 2, 3, 4, 5 };
            _writer.Write("Inventory", items);

            // Create a dictionary
            var stats = new IterableDictionary<int, string>(3);
            stats.Add(1, "a");
            stats.Add(2, "b");
            stats.Add(3, "c");
            _writer.Write("PlayerStats", stats);

            // Finalize the write
            _writer.Complete(_memoryStream);

            // Get the memory report
            var report = _writer.GetMemoryReport();

            // Print the report
            Debug.Log(report);

            // Verify the report contains expected sections
            NUnit.Framework.Assert.That(
                report,
                Does.Contain("=== Serialization Memory Breakdown ===")
            );
            NUnit.Framework.Assert.That(report, Does.Contain("Total:"));
            NUnit.Framework.Assert.That(report, Does.Contain("Header & Metadata:"));
            NUnit.Framework.Assert.That(report, Does.Contain("Serialized Data:"));

            NUnit.Framework.Assert.That(report, Does.Contain("Type IDs:"));

            // Verify specific fields are tracked
            NUnit.Framework.Assert.That(report, Does.Contain("PlayerPosition"));
            NUnit.Framework.Assert.That(report, Does.Contain("PlayerHealth"));
            NUnit.Framework.Assert.That(report, Does.Contain("PlayerName"));
            NUnit.Framework.Assert.That(report, Does.Contain("Inventory"));
            NUnit.Framework.Assert.That(report, Does.Contain("PlayerStats"));
        }

        [Test]
        public void TestMemoryTrackingDisabled()
        {
            _writer.Start(
                TestConstants.Version,
                includeTypeChecks: true,
                flags: 0L,
                enableMemoryTracking: false
            );
            _writer.Write("Test", 42);
            _writer.Complete(_memoryStream);

            var report = _writer.GetMemoryReport();
            NUnit.Framework.Assert.That(report, Is.EqualTo("Memory tracking is disabled"));
        }

        [Test]
        public void TestMemoryTrackingWithDelta()
        {
            // Enable memory tracking
            // Reset the writer
            _writer.Start(
                TestConstants.Version,
                includeTypeChecks: true,
                flags: 0L,
                enableMemoryTracking: true
            );

            // Write some delta data
            var value = new Vector3(1, 2, 3);
            var baseValue = new Vector3(1, 2, 2); // Different Z value

            _writer.WriteDelta("Position", value, baseValue);

            // Write identical values (should be optimized)
            _writer.WriteDelta("Rotation", Vector3.zero, Vector3.zero);

            // Finalize
            _writer.Complete(_memoryStream);

            // Get report
            var report = _writer.GetMemoryReport();
            Debug.Log(report);

            // Verify delta fields are tracked
            NUnit.Framework.Assert.That(report, Does.Contain("Position"));

            // Zero-byte entries (like unchanged rotation) should be filtered out
            NUnit.Framework.Assert.That(report, Does.Not.Contain("Rotation"));
        }

        [Test]
        public void TestMemoryTrackingFiltersZeroByteEntries()
        {
            // Reset the writer
            _writer.Start(
                TestConstants.Version,
                includeTypeChecks: true,
                flags: 0L,
                enableMemoryTracking: true
            );

            // Write some data that will have zero bytes (identical values in delta)
            var value1 = new Vector3(1, 2, 3);
            var value2 = new Vector3(1, 2, 3); // Identical - should result in 0 bytes for delta

            _writer.WriteDelta("UnchangedField", value1, value2);
            _writer.Write("NormalField", 42);

            // Finalize
            _writer.Complete(_memoryStream);

            // Get report
            var report = _writer.GetMemoryReport();
            Debug.Log(report);

            // Zero-byte entries should be filtered out
            NUnit.Framework.Assert.That(report, Does.Not.Contain("UnchangedField"));
            NUnit.Framework.Assert.That(report, Does.Contain("NormalField"));
        }
    }
}
#endif
