using System;
using System.Globalization;
using BenchmarkDotNet.Attributes;
using FastBinaryJson.Benchmarks.Corpus;

namespace FastBinaryJson.Benchmarks.Benchmarks
{
    /*
     * Same job settings as ThroughputBenchmarks, for the same reason (LaunchCount 3). Kept out of that
     * class so the published four-payload tables stay comparable with earlier runs.
     */
    /// <summary>
    /// Lists, arrays and string-keyed dictionaries of primitives as object members: this package with and
    /// without the direct List of T (0.4.2), T[] (0.4.3) and Dictionary of string and T reads, against upstream,
    /// System.Text.Json and MessagePack.
    /// The boxing arm's Serialize is a control - it writes through the same code as fbj-utf16 and
    /// should time the same.
    /// </summary>
    [MemoryDiagnoser]
    [SimpleJob(launchCount: 3, warmupCount: 3, iterationCount: 5)]
    public class PrimitiveListBenchmarks
    {
        private const int SeriesInPayload = 3;

        private IPayloadCase _payload = null!;
        private ISerializerArm _arm = null!;
        private byte[] _encoded = null!;

        [Params("NumericSeries", "NumericArrays", "NumericMaps")]
        public string Payload { get; set; } = string.Empty;

        [Params("fbj-utf16", "fbj-utf16-boxing", "upstream-utf16", "stj", "msgpack")]
        public string Arm { get; set; } = string.Empty;

        [GlobalSetup]
        public void Setup()
        {
            _payload = Payloads.ByName(Payload);
            _arm = Payloads.ArmByKey(Arm);
            _encoded = _payload.Serialize(_arm);

            if (!_payload.TryRoundTrip(_arm, out string failure))
            {
                throw new InvalidOperationException(string.Concat(Arm, " does not round-trip ", Payload, ": ", failure));
            }

            if (_arm is FastBinaryJsonBoxingListsArm boxing)
            {
                RequireDirectReads(boxing, primitiveListReads: true, SeriesInPayload);
                RequireDirectReads(boxing, primitiveListReads: false, 0);
            }
        }

        [Benchmark]
        public byte[] Serialize() => _payload.Serialize(_arm);

        [Benchmark]
        public object Deserialize() => _payload.Deserialize(_arm, _encoded);

        private void RequireDirectReads(FastBinaryJsonBoxingListsArm arm, bool primitiveListReads, int expected)
        {
            int actual = Payload switch
            {
                "NumericArrays" => arm.CountDirectReads<NumericArrays>(_encoded, primitiveListReads),
                "NumericMaps" => arm.CountDirectReads<NumericMaps>(_encoded, primitiveListReads),
                _ => arm.CountDirectReads<NumericSeries>(_encoded, primitiveListReads),
            };
            if (actual != expected)
            {
                throw new InvalidOperationException(
                    string.Concat(
                        "DirectPrimitiveReads=",
                        primitiveListReads.ToString(CultureInfo.InvariantCulture),
                        " read ",
                        actual.ToString(CultureInfo.InvariantCulture),
                        " lists, arrays and dictionaries directly, expected ",
                        expected.ToString(CultureInfo.InvariantCulture)
                    )
                );
            }
        }
    }
}
