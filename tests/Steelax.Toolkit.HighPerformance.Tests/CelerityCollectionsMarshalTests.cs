using System.Runtime.CompilerServices;
using Celerity.Collections;
using Celerity.Hashing;
using Steelax.Toolkit.HighPerformance;

namespace Steelax.Toolkit.HighPerformance.Tests;

public static class CelerityCollectionsMarshalTests
{
    private struct Counter
    {
        public int Value;
    }

    private sealed class MutableCounter
    {
        public int Value;
    }

    public sealed class GetValueRefOrNullRef
    {
        [Fact]
        public void ExistingKey_ReturnsRefIntoStorage()
        {
            var dict = new SwissDictionary<string, int, DefaultHasher<string>> { ["alpha"] = 1 };

            ref int value = ref dict.GetValueRefOrNullRef("alpha");

            Assert.False(Unsafe.IsNullRef(ref value));
            Assert.Equal(1, value);

            value = 42;

            Assert.Equal(42, dict["alpha"]);
            Assert.Single(dict);
        }

        [Fact]
        public void MissingKey_ReturnsNullRef()
        {
            var dict = new SwissDictionary<string, int, DefaultHasher<string>>();

            ref int value = ref dict.GetValueRefOrNullRef("absent");

            Assert.True(Unsafe.IsNullRef(ref value));
        }

        [Fact]
        public void ExistingDefaultKey_ReturnsDefaultKeyRef()
        {
            var dict = new SwissDictionary<int, string, DefaultHasher<int>>();
            dict.Add(0, "zero");

            ref string? value = ref dict.GetValueRefOrNullRef(0);

            Assert.False(Unsafe.IsNullRef(ref value));
            Assert.Equal("zero", value);

            value = "updated";
            Assert.Equal("updated", dict[0]);
        }

        [Fact]
        public void MissingDefaultKey_ReturnsNullRef()
        {
            var dict = new SwissDictionary<int, string, DefaultHasher<int>>();

            ref string? value = ref dict.GetValueRefOrNullRef(0);

            Assert.True(Unsafe.IsNullRef(ref value));
        }

        [Fact]
        public void ExistingKey_WithStructValue_MutatesInPlace()
        {
            var dict = new SwissDictionary<string, Counter, DefaultHasher<string>>();
            dict["alpha"] = new Counter();

            ref Counter value = ref dict.GetValueRefOrNullRef("alpha");

            Assert.False(Unsafe.IsNullRef(ref value));
            value.Value = 7;

            Assert.Equal(7, dict["alpha"].Value);
        }

        [Fact]
        public void NullDictionary_ThrowsArgumentNullException()
        {
            SwissDictionary<string, int, DefaultHasher<string>>? dict = null;

            Assert.Throws<ArgumentNullException>(() => _ = dict!.GetValueRefOrNullRef("key"));
        }
    }

    public sealed class GetValueRefOrAddDefault
    {
        [Fact]
        public void MissingKey_AddsDefaultEntry()
        {
            var dict = new SwissDictionary<string, int, DefaultHasher<string>>();

            ref int value = ref dict.GetValueRefOrAddDefault("alpha", out bool exists);

            Assert.False(exists);
            Assert.False(Unsafe.IsNullRef(ref value));
            Assert.Equal(0, value);
            Assert.Single(dict);
            Assert.True(dict.ContainsKey("alpha"));

            value = 7;
            Assert.Equal(7, dict["alpha"]);
        }

        [Fact]
        public void ExistingKey_DoesNotOverwriteValue()
        {
            var dict = new SwissDictionary<string, int, DefaultHasher<string>> { ["alpha"] = 5 };

            ref int value = ref dict.GetValueRefOrAddDefault("alpha", out bool exists);

            Assert.True(exists);
            Assert.Equal(5, value);
            Assert.Equal(5, dict["alpha"]);
            Assert.Single(dict);
        }

        [Fact]
        public void ExistingDefaultKey_DoesNotReinsert()
        {
            var dict = new SwissDictionary<int, string, DefaultHasher<int>>();
            dict.Add(0, "zero");

            ref string? value = ref dict.GetValueRefOrAddDefault(0, out bool exists);

            Assert.True(exists);
            Assert.Equal("zero", value);
            Assert.Single(dict);
        }

        [Fact]
        public void MissingDefaultKey_AddsDefaultKeyEntry()
        {
            var dict = new SwissDictionary<int, string, DefaultHasher<int>>();

            ref string? value = ref dict.GetValueRefOrAddDefault(0, out bool exists);

            Assert.False(exists);
            Assert.Null(value);
            Assert.Single(dict);
            Assert.True(dict.ContainsKey(0));

            value = "created";
            Assert.Equal("created", dict[0]);
        }

        [Fact]
        public void MissingGuidDefaultKey_AddsGuidEmptyEntry()
        {
            var dict = new SwissDictionary<Guid, int, DefaultHasher<Guid>>();

            ref int value = ref dict.GetValueRefOrAddDefault(Guid.Empty, out bool exists);

            Assert.False(exists);
            Assert.Equal(0, value);
            Assert.Single(dict);

            value = 5;
            Assert.Equal(5, dict[Guid.Empty]);
        }

        [Fact]
        public void AddDefault_AcrossResize_ReturnsValidRef()
        {
            var dict = new SwissDictionary<int, int, DefaultHasher<int>>();

            for (int i = 1; i < 100; i++)
                dict[i] = i;

            ref int value = ref dict.GetValueRefOrAddDefault(1000, out bool exists);

            Assert.False(exists);
            Assert.False(Unsafe.IsNullRef(ref value));
            Assert.Equal(100, dict.Count);
            Assert.Equal(0, value);

            value = 123;
            Assert.Equal(123, dict[1000]);
        }

        [Fact]
        public void AddDefault_AfterRemove_ReusesTombstone()
        {
            var dict = new SwissDictionary<string, int, DefaultHasher<string>>();
            dict["alpha"] = 1;
            dict["beta"] = 2;
            dict.Remove("alpha");

            ref int value = ref dict.GetValueRefOrAddDefault("alpha", out bool exists);

            Assert.False(exists);
            Assert.False(Unsafe.IsNullRef(ref value));
            Assert.Equal(2, dict.Count);

            value = 42;
            Assert.Equal(42, dict["alpha"]);
        }

        [Fact]
        public void MissingKey_WithStructValue_ReturnsZeroedSlot()
        {
            var dict = new SwissDictionary<string, Counter, DefaultHasher<string>>();

            ref Counter value = ref dict.GetValueRefOrAddDefault("alpha", out bool exists);

            Assert.False(exists);
            Assert.False(Unsafe.IsNullRef(ref value));
            Assert.Equal(0, value.Value);

            value.Value = 10;
            Assert.Equal(10, dict["alpha"].Value);
        }

        [Fact]
        public void MissingKey_WithReferenceValue_AssignsThroughRef()
        {
            var dict = new SwissDictionary<string, MutableCounter, DefaultHasher<string>>();

            ref MutableCounter? counter = ref dict.GetValueRefOrAddDefault("alpha", out bool exists);

            Assert.False(exists);
            Assert.Null(counter);

            counter = new MutableCounter();
            counter.Value = 10;

            Assert.Equal(10, dict["alpha"]!.Value);
        }

        [Fact]
        public void NullDictionary_ThrowsArgumentNullException()
        {
            SwissDictionary<string, int, DefaultHasher<string>>? dict = null;

            Assert.Throws<ArgumentNullException>(() => _ = dict!.GetValueRefOrAddDefault("key", out _));
        }
    }
}
