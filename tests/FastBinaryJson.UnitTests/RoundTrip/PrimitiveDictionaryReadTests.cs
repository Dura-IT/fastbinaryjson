// ReSharper disable UnusedAutoPropertyAccessor.Global - reflection-only models: the serializer reads and writes these members, nothing calls them
// ReSharper disable CollectionNeverQueried.Global - the same models: their dictionaries are written by the serializer and compared as a whole
using System;
using System.Collections.Generic;
using System.Linq;
using AwesomeAssertions;
using DuraIT.FastBinaryJson;
using NUnit.Framework;

namespace FastBinaryJson.UnitTests.RoundTrip
{
    /*
     * A Dictionary<string, T> of a primitive T used to be parsed into a Dictionary<string, object>, boxing each
     * value, and then copied into the real dictionary one box at a time. When every value carries T's own token it
     * is now read straight into the Dictionary<string, T>. Anything else - another width, a null, a key written
     * twice, damaged bytes - rewinds and is read the old way, so the two paths must agree on every input: the same
     * dictionary, or both failing alike.
     */
    [TestFixture]
    [TestOf(typeof(TypedReader))]
    public sealed class PrimitiveDictionaryReadTests
    {
        // No $type in the payload, so the reader builds the type it is asked for and meets the values as written.
        private static readonly BjsonParameters Untyped = new BjsonParameters { UseExtensions = false, UsingGlobalTypes = false };

        private static IEnumerable<TestCaseData> WriterSettings()
        {
            yield return new TestCaseData(new BjsonParameters()).SetArgDisplayNames("UTF-16 names");
            yield return new TestCaseData(new BjsonParameters { UseUnicodeStrings = false }).SetArgDisplayNames("UTF-8 names");
        }

        [TestCaseSource(nameof(WriterSettings))]
        public void ToObject_Member_ReadsTheSameAsTheBoxingPath(BjsonParameters parameters)
        {
            DictionariesHolder original = DictionariesHolder.Create();
            byte[] bytes = Bjson.ToBjson(original, parameters);

            DictionariesHolder direct = (DictionariesHolder)Read(bytes, typeof(DictionariesHolder), parameters, primitive: true, out int directReads)!;
            DictionariesHolder boxing = (DictionariesHolder)Read(bytes, typeof(DictionariesHolder), parameters, primitive: false, out int boxingReads)!;

            // Every dictionary in the holder but the ones of sbyte and of strings.
            directReads.Should().Be(17);
            boxingReads.Should().Be(0);
            direct.Should().BeEquivalentTo(original, o => o.WithStrictOrdering());
            direct.Should().BeEquivalentTo(boxing, o => o.WithStrictOrdering());
            Bjson.ToBjson(direct, parameters).Should().Equal(bytes);
        }

        [TestCaseSource(nameof(WriterSettings))]
        public void ToObject_Root_ReadsTheSameAsTheBoxingPath(BjsonParameters parameters)
        {
            Dictionary<string, decimal> original = Enumerable.Range(0, 50).ToDictionary(i => "key" + i, i => i + 0.25m);
            byte[] bytes = Bjson.ToBjson(original, parameters);

            object direct = Read(bytes, typeof(Dictionary<string, decimal>), parameters, primitive: true, out int directReads)!;
            object boxing = Read(bytes, typeof(Dictionary<string, decimal>), parameters, primitive: false, out int boxingReads)!;

            directReads.Should().Be(1);
            boxingReads.Should().Be(0);
            direct.Should().BeOfType<Dictionary<string, decimal>>().Which.Should().Equal(original);
            direct.Should().BeEquivalentTo(boxing);
            Bjson.ToBjson(direct, parameters).Should().Equal(bytes);
        }

        [TestCaseSource(nameof(WriterSettings))]
        public void ToObject_KeyOfAtLeast256Bytes_IsReadDirectly(BjsonParameters parameters)
        {
            // Long enough for the four-byte length form of a name in both encodings.
            string key = new string('k', 300);
            IntDictionaryHolder original = new IntDictionaryHolder { Items = { [key] = 1, ["short"] = 2 } };
            byte[] bytes = Bjson.ToBjson(original, parameters);

            IntDictionaryHolder direct = (IntDictionaryHolder)Read(bytes, typeof(IntDictionaryHolder), parameters, primitive: true, out int directReads)!;

            directReads.Should().Be(1);
            direct.Items.Should().Equal(original.Items);
        }

        [Test]
        public void ToObject_EmptyDictionary_IsAnEmptyDictionaryOfTheMembersType()
        {
            byte[] bytes = Bjson.ToBjson(new IntDictionaryHolder());

            IntDictionaryHolder direct = (IntDictionaryHolder)
                Read(bytes, typeof(IntDictionaryHolder), new BjsonParameters(), primitive: true, out int directReads)!;

            directReads.Should().Be(1);
            direct.Items.Should().BeOfType<Dictionary<string, int>>().And.BeEmpty();
        }

        [Test]
        public void ToObject_ValueOfAnotherWidth_GivesTheBoxingPathsOutcome()
        {
            byte[] longs = Bjson.ToBjson(new ObjectDictionaryHolder { Items = { ["a"] = 1L, ["b"] = 2L } }, Untyped);

            AssertSameOutcome(longs);
        }

        [Test]
        public void ToObject_MixedValues_GivesTheBoxingPathsOutcome()
        {
            byte[] mixed = Bjson.ToBjson(
                new ObjectDictionaryHolder
                {
                    Items =
                    {
                        ["a"] = 1,
                        ["b"] = "two",
                        ["c"] = 3,
                    },
                },
                Untyped
            );

            AssertSameOutcome(mixed);
        }

        [Test]
        public void ToObject_NullValue_GivesTheBoxingPathsOutcome()
        {
            byte[] withNull = Bjson.ToBjson(
                new ObjectDictionaryHolder
                {
                    Items =
                    {
                        ["a"] = 1,
                        ["b"] = null!,
                        ["c"] = 3,
                    },
                },
                new BjsonParameters
                {
                    UseExtensions = false,
                    UsingGlobalTypes = false,
                    SerializeNulls = true,
                }
            );

            Try(withNull, typeof(IntDictionaryHolder), primitive: true, out int directReads);

            directReads.Should().Be(0);
            AssertSameOutcome(withNull);
        }

        [Test]
        public void ToObject_KeyWrittenTwice_GivesTheBoxingPathsOutcome()
        {
            // Same length keys, so renaming the second one to the first leaves every offset where it was.
            byte[] bytes = Bjson.ToBjson(new IntDictionaryHolder { Items = { ["aa"] = 1, ["bb"] = 2 } }, Untyped);
            byte[] second = System.Text.Encoding.Unicode.GetBytes("bb");
            int at = bytes.AsSpan().IndexOf(second);
            at.Should().BePositive("the payload holds the second key");
            System.Text.Encoding.Unicode.GetBytes("aa").CopyTo(bytes, at);

            Try(bytes, typeof(IntDictionaryHolder), primitive: false, out _).Error.Should().NotBeNull("the parser rejects a key written twice");
            Try(bytes, typeof(IntDictionaryHolder), primitive: true, out int directReads);
            directReads.Should().Be(0);
            AssertSameOutcome(bytes);
        }

        [Test]
        public void ToObject_DoubledComma_GivesTheBoxingPathsOutcome()
        {
            byte[] clean = Bjson.ToBjson(new IntDictionaryHolder { Items = { ["a"] = 1, ["b"] = 2 } }, Untyped);
            int comma = Array.IndexOf(clean, Tokens.Comma);
            comma.Should().BePositive();
            byte[] doubled = new byte[clean.Length + 1];
            Array.Copy(clean, doubled, comma + 1);
            doubled[comma + 1] = Tokens.Comma;
            Array.Copy(clean, comma + 1, doubled, comma + 2, clean.Length - comma - 1);

            IntDictionaryHolder direct = (IntDictionaryHolder)Try(doubled, typeof(IntDictionaryHolder), primitive: true, out int directReads).Value!;

            directReads.Should().Be(0, "the entries were not separated as the direct path expects");
            direct.Items.Should().Equal(new Dictionary<string, int> { ["a"] = 1, ["b"] = 2 });
            AssertSameOutcome(doubled);
        }

        [Test]
        public void ToObject_MemberDeclaredAsTheInterface_IsLeftToTheBoxingPath()
        {
            // Classified like Dictionary<string, int>, but the long way builds the declared type itself.
            byte[] bytes = Bjson.ToBjson(new InterfaceDictionaryHolder { Items = { ["a"] = 1 } }, Untyped);

            Try(bytes, typeof(InterfaceDictionaryHolder), primitive: true, out int directReads);

            directReads.Should().Be(0);
            AssertSameOutcome(bytes, typeof(InterfaceDictionaryHolder));
        }

        [Test]
        public void ToObject_SeededDamagedBytes_BothPathsThrowOrAgree()
        {
            byte[] bytes = Bjson.ToBjson(DictionariesHolder.Create());
            Random random = new Random(20261210);

            for (int round = 0; round < 600; round++)
            {
                byte[] damaged = (byte[])bytes.Clone();
                if (round % 3 == 0)
                    damaged = damaged.AsSpan(0, random.Next(1, damaged.Length)).ToArray();
                else
                    damaged[random.Next(damaged.Length)] = (byte)random.Next(256);

                Outcome direct = Try(damaged, typeof(DictionariesHolder), primitive: true, out _);
                Outcome boxing = Try(damaged, typeof(DictionariesHolder), primitive: false, out _);

                (direct.Error is null).Should().Be(boxing.Error is null, "round {0}: one path read what the other rejected", round);
                direct.Error?.GetType().Should().Be(boxing.Error?.GetType(), "round {0}: the paths failed differently", round);
                if (direct.Error is null)
                    Bjson.ToBjson(direct.Value).Should().Equal(Bjson.ToBjson(boxing.Value), "round {0}", round);
            }
        }

        [Test]
        public void ToObject_DictionaryOfDecimal_DoesNotBoxEachValue()
        {
            DecimalDictionaryHolder holder = new DecimalDictionaryHolder();
            for (int i = 0; i < 1000; i++)
                holder.Items.Add("k" + i, i + 0.5m);
            byte[] bytes = Bjson.ToBjson(holder);

            long boxing = AllocationProbe.PerCall(() => Read(bytes, typeof(DecimalDictionaryHolder), new BjsonParameters(), primitive: false, out _));
            long direct = AllocationProbe.PerCall(() => Read(bytes, typeof(DecimalDictionaryHolder), new BjsonParameters(), primitive: true, out _));

            // A boxed decimal is 32 bytes, and the staging dictionary holds an entry for each besides.
            (boxing - direct).Should().BeGreaterThan(32 * 1000, "the direct path allocated {0} bytes less than the boxing one", boxing - direct);
        }

        private static void AssertSameOutcome(byte[] bytes) => AssertSameOutcome(bytes, typeof(IntDictionaryHolder));

        private static void AssertSameOutcome(byte[] bytes, Type type)
        {
            Outcome direct = Try(bytes, type, primitive: true, out _);
            Outcome boxing = Try(bytes, type, primitive: false, out _);

            (direct.Error is null).Should().Be(boxing.Error is null, "one path read what the other rejected");
            direct.Error?.GetType().Should().Be(boxing.Error?.GetType());
            if (direct.Error is null)
                Bjson.ToBjson(direct.Value).Should().Equal(Bjson.ToBjson(boxing.Value));
        }

        private static object? Read(byte[] bytes, Type type, BjsonParameters parameters, bool primitive, out int primitiveDictionaries)
        {
            Deserializer deserializer = new Deserializer(parameters) { DirectPrimitiveReads = primitive };
            try
            {
                return deserializer.ToObject(bytes, type);
            }
            finally
            {
                primitiveDictionaries = deserializer.PrimitiveDictionariesRead;
            }
        }

        private static Outcome Try(byte[] bytes, Type type, bool primitive, out int primitiveDictionaries)
        {
            primitiveDictionaries = 0;
            try
            {
                return new Outcome(Read(bytes, type, new BjsonParameters(), primitive, out primitiveDictionaries), null);
            }
#pragma warning disable CA1031 // Any failure is the outcome being compared: the two paths must fail alike.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                return new Outcome(null, ex);
            }
        }

        private sealed record Outcome(object? Value, Exception? Error);

        public sealed class ObjectDictionaryHolder
        {
            public Dictionary<string, object> Items { get; set; } = new Dictionary<string, object>();
        }

        public sealed class IntDictionaryHolder
        {
            public Dictionary<string, int> Items { get; set; } = new Dictionary<string, int>();
        }

        public sealed class InterfaceDictionaryHolder
        {
            public IDictionary<string, int> Items { get; set; } = new Dictionary<string, int>();
        }

        public sealed class DecimalDictionaryHolder
        {
            public Dictionary<string, decimal> Items { get; set; } = new Dictionary<string, decimal>();
        }

        public sealed class DictionariesHolder
        {
            public Dictionary<string, int> Ints { get; set; } = new Dictionary<string, int>();

            public Dictionary<string, uint> UInts { get; set; } = new Dictionary<string, uint>();

            public Dictionary<string, long> Longs { get; set; } = new Dictionary<string, long>();

            public Dictionary<string, ulong> ULongs { get; set; } = new Dictionary<string, ulong>();

            public Dictionary<string, short> Shorts { get; set; } = new Dictionary<string, short>();

            public Dictionary<string, ushort> UShorts { get; set; } = new Dictionary<string, ushort>();

            public Dictionary<string, byte> Bytes { get; set; } = new Dictionary<string, byte>();

            public Dictionary<string, sbyte> SBytes { get; set; } = new Dictionary<string, sbyte>();

            public Dictionary<string, bool> Bools { get; set; } = new Dictionary<string, bool>();

            public Dictionary<string, char> Chars { get; set; } = new Dictionary<string, char>();

            public Dictionary<string, float> Floats { get; set; } = new Dictionary<string, float>();

            public Dictionary<string, double> Doubles { get; set; } = new Dictionary<string, double>();

            public Dictionary<string, decimal> Decimals { get; set; } = new Dictionary<string, decimal>();

            public Dictionary<string, Guid> Guids { get; set; } = new Dictionary<string, Guid>();

            public Dictionary<string, TimeSpan> Spans { get; set; } = new Dictionary<string, TimeSpan>();

            public Dictionary<string, DateTime> Times { get; set; } = new Dictionary<string, DateTime>();

            public Dictionary<string, DateTimeOffset> Offsets { get; set; } = new Dictionary<string, DateTimeOffset>();

            public Dictionary<string, int> Empty { get; set; } = new Dictionary<string, int>();

            public Dictionary<string, string> Strings { get; set; } = new Dictionary<string, string>();

            internal static DictionariesHolder Create()
            {
                return new DictionariesHolder
                {
                    Ints =
                    {
                        ["min"] = int.MinValue,
                        ["zero"] = 0,
                        ["max"] = int.MaxValue,
                    },
                    UInts = { ["zero"] = 0u, ["max"] = uint.MaxValue },
                    Longs = { ["min"] = long.MinValue, ["max"] = long.MaxValue },
                    ULongs = { ["max"] = ulong.MaxValue },
                    Shorts = { ["min"] = short.MinValue, ["max"] = short.MaxValue },
                    UShorts = { ["max"] = ushort.MaxValue },
                    Bytes = { ["zero"] = 0, ["max"] = byte.MaxValue },
                    SBytes = { ["min"] = sbyte.MinValue },
                    Bools = { ["yes"] = true, ["no"] = false },
                    Chars =
                    {
                        ["a"] = 'a',
                        ["nul"] = '\0',
                        ["e"] = 'é',
                    },
                    Floats = { ["min"] = float.MinValue, ["nan"] = float.NaN },
                    Doubles = { ["tenth"] = 0.1d, ["-inf"] = double.NegativeInfinity },
                    Decimals = { ["max"] = decimal.MaxValue, ["scaled"] = 100.00m },
                    Guids = { ["empty"] = Guid.Empty, ["one"] = new Guid("0f8fad5b-d9cb-469f-a165-70867728950e") },
                    Spans = { ["day"] = TimeSpan.FromDays(1) },
                    Times = { ["then"] = new DateTime(2026, 12, 10, 10, 0, 0, DateTimeKind.Local) },
                    Offsets = { ["then"] = new DateTimeOffset(2026, 12, 10, 10, 0, 0, TimeSpan.FromHours(1)) },
                    Strings = { ["a"] = "one" },
                };
            }
        }
    }
}
