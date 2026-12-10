// ReSharper disable UnusedAutoPropertyAccessor.Global - reflection-only models: the serializer reads and writes these members, nothing calls them
// ReSharper disable CollectionNeverQueried.Global - the same models: their lists are written by the serializer and compared as a whole
using System;
using System.Collections.Generic;
using System.Linq;
using AwesomeAssertions;
using DuraIT.FastBinaryJson;
using DuraIT.FastBinaryJson.Internal;
using NUnit.Framework;

namespace FastBinaryJson.UnitTests.RoundTrip
{
    /*
     * A T[] member of a primitive T used to be read into a List<object>, boxing each element, and then copied
     * into the array one SetValue at a time. When every element carries T's own token it is now read straight
     * into a T[]. Anything else - another width, a null, a mixed array, damaged bytes - rewinds and is read the
     * old way, so the two paths must agree on every input: the same array, or both failing.
     */
    [TestFixture]
    [TestOf(typeof(TypedReader))]
    public sealed class PrimitiveArrayReadTests
    {
        // No $type in the payload, so the reader builds the type it is asked for and meets the elements as written.
        private static readonly BjsonParameters Untyped = new BjsonParameters { UseExtensions = false, UsingGlobalTypes = false };

        private static IEnumerable<TestCaseData> WriterSettings()
        {
            yield return new TestCaseData(new BjsonParameters()).SetArgDisplayNames("typed arrays");
            yield return new TestCaseData(new BjsonParameters { UseV14TypedArray = true }).SetArgDisplayNames("typed arrays, 1.4 names");
            yield return new TestCaseData(new BjsonParameters { UseTypedArrays = false }).SetArgDisplayNames("plain arrays");
        }

        [TestCaseSource(nameof(WriterSettings))]
        public void ToObject_Member_ReadsTheSameAsTheBoxingPath(BjsonParameters parameters)
        {
            ArraysHolder original = ArraysHolder.Create();
            byte[] bytes = Bjson.ToBjson(original, parameters);

            ArraysHolder direct = (ArraysHolder)Read(bytes, typeof(ArraysHolder), parameters, primitive: true, out int directArrays)!;
            ArraysHolder boxing = (ArraysHolder)Read(bytes, typeof(ArraysHolder), parameters, primitive: false, out int boxingArrays)!;

            // Every array in the holder but the ones of sbyte and of strings.
            directArrays.Should().Be(18);
            boxingArrays.Should().Be(0);
            direct.Should().BeEquivalentTo(original, o => o.WithStrictOrdering());
            direct.Should().BeEquivalentTo(boxing, o => o.WithStrictOrdering());
            Bjson.ToBjson(direct, parameters).Should().Equal(bytes);
        }

        private static IEnumerable<TestCaseData> RootArrays()
        {
            ArraysHolder holder = ArraysHolder.Create();
            foreach (System.Reflection.PropertyInfo property in typeof(ArraysHolder).GetProperties())
            {
                // sbyte has no direct reader and string is no primitive: both are read the long way, as members are.
                if (property.PropertyType == typeof(sbyte[]) || property.PropertyType == typeof(string[]))
                    continue;

                Array array = (Array)property.GetValue(holder)!;
                yield return new TestCaseData(array, new BjsonParameters()).SetArgDisplayNames(property.Name, "typed arrays");
                yield return new TestCaseData(array, new BjsonParameters { UseV14TypedArray = true }).SetArgDisplayNames(property.Name, "1.4 names");
            }
        }

        [TestCaseSource(nameof(RootArrays))]
        public void ToObject_RootTypedArray_ReadsTheSameAsTheBoxingPath(Array original, BjsonParameters parameters)
        {
            Guard.NotNull(original, nameof(original));
            Type type = original.GetType();
            byte[] bytes = Bjson.ToBjson(original, parameters);

            object direct = Read(bytes, type, parameters, primitive: true, out int directArrays)!;
            object boxing = Read(bytes, type, parameters, primitive: false, out int boxingArrays)!;

            directArrays.Should().Be(1);
            boxingArrays.Should().Be(0);
            direct.Should().BeOfType(type);
            direct.Should().BeEquivalentTo(boxing, o => o.WithStrictOrdering());
            Bjson.ToBjson(direct, parameters).Should().Equal(bytes);
        }

        [Test]
        public void ToObject_RootPlainArray_IsLeftToTheBoxingPath()
        {
            // Without typed arrays the long way hands back the parsed List<object> for a root, which ToObject<int[]> fails to cast.
            byte[] bytes = Bjson.ToBjson(Enumerable.Range(1, 3).ToArray(), new BjsonParameters { UseTypedArrays = false });

            object direct = Read(bytes, typeof(int[]), new BjsonParameters(), primitive: true, out int directArrays)!;

            directArrays.Should().Be(0);
            direct.Should().BeOfType<List<object>>();
            AssertSameOutcome(bytes, typeof(int[]));
        }

        [Test]
        public void ToObject_RootTypedArrayNamingAnotherType_GivesTheBoxingPathsOutcome()
        {
            byte[] bytes = WithElementTypeName(Bjson.ToBjson(Enumerable.Range(1, 3).ToArray()), typeof(long).AssemblyQualifiedName!);

            // The long way builds what the name says, a long[], which ToObject<int[]> then fails to cast.
            object direct = Read(bytes, typeof(int[]), new BjsonParameters(), primitive: true, out int directArrays)!;

            directArrays.Should().Be(0);
            direct.Should().BeOfType<long[]>();
            AssertSameOutcome(bytes, typeof(int[]));
        }

        [Test]
        public void ToObject_RootTypedArrayWithAnotherSpellingOfTheName_IsReadTheLongWay()
        {
            byte[] bytes = WithElementTypeName(Bjson.ToBjson(Enumerable.Range(1, 3).ToArray()), "System.Int32");

            int[] direct = (int[])Read(bytes, typeof(int[]), new BjsonParameters(), primitive: true, out int directArrays)!;

            directArrays.Should().Be(0);
            direct.Should().Equal(1, 2, 3);
            AssertSameOutcome(bytes, typeof(int[]));
        }

        [Test]
        public void ToObject_RootSeededDamagedBytes_BothPathsThrowOrAgree()
        {
            byte[] bytes = Bjson.ToBjson(Enumerable.Range(-20, 50).ToArray());
            Random random = new Random(20261210);

            for (int round = 0; round < 300; round++)
            {
                byte[] damaged = (byte[])bytes.Clone();
                if (round % 3 == 0)
                    damaged = damaged.AsSpan(0, random.Next(1, damaged.Length)).ToArray();
                else
                    damaged[random.Next(damaged.Length)] = (byte)random.Next(256);

                Outcome direct = Try(damaged, typeof(int[]), primitive: true);
                Outcome boxing = Try(damaged, typeof(int[]), primitive: false);

                (direct.Error is null).Should().Be(boxing.Error is null, "round {0}: one path read what the other rejected", round);
                direct.Error?.GetType().Should().Be(boxing.Error?.GetType(), "round {0}: the paths failed differently", round);
                if (direct.Error is null)
                    direct.Value.Should().BeEquivalentTo(boxing.Value, o => o.WithStrictOrdering(), "round {0}", round);
            }
        }

        [Test]
        public void ToObject_TypedArrayNamingAnotherType_GivesTheBoxingPathsOutcome()
        {
            // int elements under the name of long: the long way builds a long[], which the int[] member rejects.
            // The elements alone would pass for an int[], so only the name keeps the direct path from reading one.
            byte[] bytes = WithElementTypeName(
                Bjson.ToBjson(new IntArrayHolder { Items = Enumerable.Range(1, 3).ToArray() }),
                typeof(long).AssemblyQualifiedName!
            );

            Try(bytes, typeof(IntArrayHolder), primitive: false).Error.Should().NotBeNull("the long way cannot fill an int[] from a long[]");
            AssertSameOutcome(bytes);
        }

        [Test]
        public void ToObject_TypedArrayWithAnotherSpellingOfTheName_IsReadTheLongWay()
        {
            // Another runtime or an older writer names int differently; the long way still resolves it.
            byte[] bytes = WithElementTypeName(Bjson.ToBjson(new IntArrayHolder { Items = Enumerable.Range(1, 3).ToArray() }, Untyped), "System.Int32");

            IntArrayHolder direct = (IntArrayHolder)Read(bytes, typeof(IntArrayHolder), primitive: true, out int directArrays)!;

            directArrays.Should().Be(0);
            direct.Items.Should().Equal(1, 2, 3);
            AssertSameOutcome(bytes);
        }

        // Swaps the element type name of the one typed array in the payload; the name is UTF-16 after a length byte.
        private static byte[] WithElementTypeName(byte[] bytes, string name)
        {
            byte[] old = System.Text.Encoding.Unicode.GetBytes(typeof(int).AssemblyQualifiedName!);
            byte[] replacement = System.Text.Encoding.Unicode.GetBytes(name);
            int at = bytes.AsSpan().IndexOf(old);
            at.Should().BePositive("the payload holds int's name");
            bytes[at - 1].Should().Be((byte)old.Length);

            byte[] changed = new byte[bytes.Length - old.Length + replacement.Length];
            Array.Copy(bytes, changed, at);
            changed[at - 1] = (byte)replacement.Length;
            replacement.CopyTo(changed, at);
            Array.Copy(bytes, at + old.Length, changed, at + replacement.Length, bytes.Length - at - old.Length);
            return changed;
        }

        [TestCase(-1)]
        [TestCase(1)]
        public void ToObject_TypedArrayWhoseCountIsWrong_GivesTheBoxingPathsOutcome(int delta)
        {
            byte[] bytes = Bjson.ToBjson(new IntArrayHolder { Items = Enumerable.Range(1, 3).ToArray() });
            byte[] name = System.Text.Encoding.Unicode.GetBytes(typeof(int).AssemblyQualifiedName!);
            int countAt = bytes.AsSpan().IndexOf(name) + name.Length;
            BitConverter.ToInt32(bytes, countAt).Should().Be(3, "the count follows the element type's name");
            byte[] changed = (byte[])bytes.Clone();
            BitConverter.GetBytes(3 + delta).CopyTo(changed, countAt);

            // A count one short makes the long way throw; one over, it pads with default(int). Either way, the same.
            AssertSameOutcome(changed);
        }

        [Test]
        public void ToObject_EmptyArray_IsAnEmptyArrayOfTheMembersType()
        {
            byte[] bytes = Bjson.ToBjson(new IntArrayHolder { Items = Array.Empty<int>() });

            IntArrayHolder direct = (IntArrayHolder)Read(bytes, typeof(IntArrayHolder), primitive: true, out int directArrays)!;

            directArrays.Should().Be(1);
            direct.Items.Should().BeOfType<int[]>().And.BeEmpty();
        }

        [Test]
        public void ToObject_MemberOfAnotherWidth_GivesTheBoxingPathsOutcome()
        {
            byte[] longs = Bjson.ToBjson(new ObjectHolder { Items = { 1L, 2L, 3L } }, Untyped);

            AssertSameOutcome(longs);
        }

        [Test]
        public void ToObject_MixedArray_GivesTheBoxingPathsOutcome()
        {
            byte[] mixed = Bjson.ToBjson(new ObjectHolder { Items = { 1, "two", 3 } }, Untyped);

            AssertSameOutcome(mixed);
        }

        [Test]
        public void ToObject_ArrayWithANull_GivesTheBoxingPathsOutcome()
        {
            // The long way leaves a null element as 0; the direct path must hand the whole array to it.
            byte[] withNull = Bjson.ToBjson(new ObjectHolder { Items = { 1, null!, 3 } }, Untyped);

            IntArrayHolder direct = (IntArrayHolder)Read(withNull, typeof(IntArrayHolder), primitive: true, out int directArrays)!;

            directArrays.Should().Be(0);
            direct.Items.Should().Equal(1, 0, 3);
            AssertSameOutcome(withNull);
        }

        [Test]
        public void ToObject_ArrayWhoseLastElementIsAnotherWidth_GivesTheBoxingPathsOutcome()
        {
            // The first 5,000 elements are read straight into the list before the mismatch turns up.
            ObjectHolder late = new ObjectHolder();
            for (int i = 0; i < 5000; i++)
                late.Items.Add(i);
            late.Items.Add(5000L);
            byte[] bytes = Bjson.ToBjson(late, Untyped);

            AssertSameOutcome(bytes);
        }

        [Test]
        public void ToObject_ArrayWithATrailingComma_GivesTheBoxingPathsOutcome()
        {
            byte[] clean = Bjson.ToBjson(new IntArrayHolder { Items = Enumerable.Range(1, 3).ToArray() }, Untyped);
            int end = Array.LastIndexOf(clean, Tokens.ArrayEnd);
            byte[] trailing = new byte[clean.Length + 1];
            Array.Copy(clean, trailing, end);
            trailing[end] = Tokens.Comma;
            Array.Copy(clean, end, trailing, end + 1, clean.Length - end);

            IntArrayHolder direct = (IntArrayHolder)Read(trailing, typeof(IntArrayHolder), primitive: true, out int directArrays)!;

            directArrays.Should().Be(0, "the array did not end where the direct path expects");
            direct.Items.Should().Equal(1, 2, 3);
            AssertSameOutcome(trailing);
        }

        [Test]
        public void ToObject_SeededDamagedBytes_BothPathsThrowOrAgree()
        {
            byte[] bytes = Bjson.ToBjson(ArraysHolder.Create());
            Random random = new Random(20261209);

            for (int round = 0; round < 600; round++)
            {
                byte[] damaged = (byte[])bytes.Clone();
                if (round % 3 == 0)
                    damaged = damaged.AsSpan(0, random.Next(1, damaged.Length)).ToArray();
                else
                    damaged[random.Next(damaged.Length)] = (byte)random.Next(256);

                Outcome direct = Try(damaged, typeof(ArraysHolder), primitive: true);
                Outcome boxing = Try(damaged, typeof(ArraysHolder), primitive: false);

                (direct.Error is null).Should().Be(boxing.Error is null, "round {0}: one path read what the other rejected", round);
                direct.Error?.GetType().Should().Be(boxing.Error?.GetType(), "round {0}: the paths failed differently", round);
                if (direct.Error is null)
                    Bjson.ToBjson(direct.Value).Should().Equal(Bjson.ToBjson(boxing.Value), "round {0}", round);
            }
        }

        [Test]
        public void ToObject_ArrayOfDecimal_DoesNotBoxEachElement()
        {
            DecimalArrayHolder holder = new DecimalArrayHolder { Items = Enumerable.Range(0, 1000).Select(i => i + 0.5m).ToArray() };
            byte[] bytes = Bjson.ToBjson(holder);

            long boxing = Allocated(bytes, typeof(DecimalArrayHolder), primitive: false);
            long direct = Allocated(bytes, typeof(DecimalArrayHolder), primitive: true);

            // A boxed decimal is 32 bytes, and the staging list holds a reference to each besides.
            (boxing - direct).Should().BeGreaterThan(24 * 1000, "the direct path allocated {0} bytes less than the boxing one", boxing - direct);
        }

        private static void AssertSameOutcome(byte[] bytes) => AssertSameOutcome(bytes, typeof(IntArrayHolder));

        private static void AssertSameOutcome(byte[] bytes, Type type)
        {
            Outcome direct = Try(bytes, type, primitive: true);
            Outcome boxing = Try(bytes, type, primitive: false);

            (direct.Error is null).Should().Be(boxing.Error is null, "one path read what the other rejected");
            direct.Error?.GetType().Should().Be(boxing.Error?.GetType());
            if (direct.Error is null)
                Bjson.ToBjson(direct.Value).Should().Equal(Bjson.ToBjson(boxing.Value));
        }

        private static object? Read(byte[] bytes, Type type, bool primitive) => Read(bytes, type, new BjsonParameters(), primitive, out _);

        private static object? Read(byte[] bytes, Type type, bool primitive, out int primitiveArrays) =>
            Read(bytes, type, new BjsonParameters(), primitive, out primitiveArrays);

        private static object? Read(byte[] bytes, Type type, BjsonParameters parameters, bool primitive, out int primitiveArrays)
        {
            Deserializer deserializer = new Deserializer(parameters) { DirectPrimitiveReads = primitive };
            object? read = deserializer.ToObject(bytes, type);
            primitiveArrays = deserializer.PrimitiveArraysRead;
            return read;
        }

        private static Outcome Try(byte[] bytes, Type type, bool primitive)
        {
            try
            {
                return new Outcome(Read(bytes, type, primitive), null);
            }
#pragma warning disable CA1031 // Any failure is the outcome being compared: the two paths must fail alike.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                return new Outcome(null, ex);
            }
        }

        private static long Allocated(byte[] bytes, Type type, bool primitive) => AllocationProbe.PerCall(() => Read(bytes, type, primitive));

        private sealed record Outcome(object? Value, Exception? Error);

        public sealed class ObjectHolder
        {
            public List<object> Items { get; set; } = new List<object>();
        }

        public sealed class IntArrayHolder
        {
            public int[] Items { get; set; } = Array.Empty<int>();
        }

        public sealed class DecimalArrayHolder
        {
            public decimal[] Items { get; set; } = Array.Empty<decimal>();
        }

        public sealed class ArraysHolder
        {
            public int[] Ints { get; set; } = Array.Empty<int>();

            public uint[] UInts { get; set; } = Array.Empty<uint>();

            public long[] Longs { get; set; } = Array.Empty<long>();

            public ulong[] ULongs { get; set; } = Array.Empty<ulong>();

            public short[] Shorts { get; set; } = Array.Empty<short>();

            public ushort[] UShorts { get; set; } = Array.Empty<ushort>();

            public sbyte[] SBytes { get; set; } = Array.Empty<sbyte>();

            public bool[] Bools { get; set; } = Array.Empty<bool>();

            public char[] Chars { get; set; } = Array.Empty<char>();

            public float[] Floats { get; set; } = Array.Empty<float>();

            public double[] Doubles { get; set; } = Array.Empty<double>();

            public decimal[] Decimals { get; set; } = Array.Empty<decimal>();

            public Guid[] Guids { get; set; } = Array.Empty<Guid>();

            public TimeSpan[] Spans { get; set; } = Array.Empty<TimeSpan>();

            public DateTime[] Times { get; set; } = Array.Empty<DateTime>();

            public DateTimeOffset[] Offsets { get; set; } = Array.Empty<DateTimeOffset>();

            public int[] One { get; set; } = Array.Empty<int>();

            public int[] Empty { get; set; } = Array.Empty<int>();

            public long[] EmptyLongs { get; set; } = Array.Empty<long>();

            public string?[] Strings { get; set; } = Array.Empty<string?>();

            internal static ArraysHolder Create()
            {
                return new ArraysHolder
                {
                    Ints = new[] { int.MinValue, -1, 0, 1, int.MaxValue },
                    UInts = new[] { 0u, 1u, uint.MaxValue },
                    Longs = new[] { long.MinValue, 0L, long.MaxValue },
                    ULongs = new[] { 0UL, ulong.MaxValue },
                    Shorts = new[] { short.MinValue, (short)0, short.MaxValue },
                    UShorts = new[] { (ushort)0, ushort.MaxValue },
                    SBytes = new[] { sbyte.MinValue, (sbyte)0, sbyte.MaxValue },
                    Bools = new[] { true, false, true },
                    Chars = new[] { 'a', '\0', 'é' },
                    Floats = new[] { float.MinValue, -0f, 0.1f, float.NaN },
                    Doubles = new[] { double.MinValue, 0.1d, double.NegativeInfinity },
                    Decimals = new[] { 0m, -1.5m, 100.00m, decimal.MaxValue },
                    Guids = new[] { Guid.Empty, new Guid("0f8fad5b-d9cb-469f-a165-70867728950e") },
                    Spans = new[] { TimeSpan.Zero, TimeSpan.MinValue, TimeSpan.FromMilliseconds(1234.5) },
                    Times = new[] { new DateTime(2026, 12, 9, 9, 30, 0, DateTimeKind.Utc), DateTime.MinValue },
                    Offsets = new[] { new DateTimeOffset(2026, 12, 9, 9, 30, 0, TimeSpan.FromHours(1)), DateTimeOffset.MaxValue },
                    One = new[] { 7 },
                    Strings = new[] { "a", null, "c" },
                };
            }
        }
    }
}
