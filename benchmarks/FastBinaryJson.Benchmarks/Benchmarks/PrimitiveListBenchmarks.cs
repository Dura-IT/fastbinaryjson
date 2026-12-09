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
    /// Lists of primitives as object members: this package with and without the direct List of T read
    /// (0.4.2), against upstream, System.Text.Json and MessagePack. The boxing arm's Serialize is a
    /// control - it writes through the same code as fbj-utf16 and should time the same.
    /// </summary>
    [MemoryDiagnoser]
    [SimpleJob(launchCount: 3, warmupCount: 3, iterationCount: 5)]
    public class PrimitiveListBenchmarks
    {
        private const int ListsInPayload = 3;

        private IPayloadCase _payload = null!;
        private ISerializerArm _arm = null!;
        private byte[] _encoded = null!;

        [Params("fbj-utf16", "fbj-utf16-boxing", "upstream-utf16", "stj", "msgpack")]
        public string Arm { get; set; } = string.Empty;

        [GlobalSetup]
        public void Setup()
        {
            _payload = Payloads.ByName("NumericSeries");
            _arm = Payloads.ArmByKey(Arm);
            _encoded = _payload.Serialize(_arm);

            if (!_payload.TryRoundTrip(_arm, out string failure))
            {
                throw new InvalidOperationException(string.Concat(Arm, " does not round-trip NumericSeries: ", failure));
            }

            if (_arm is FastBinaryJsonBoxingListsArm boxing)
            {
                RequireDirectReads(boxing, primitiveListReads: true, ListsInPayload);
                RequireDirectReads(boxing, primitiveListReads: false, 0);
            }
        }

        [Benchmark]
        public byte[] Serialize() => _payload.Serialize(_arm);

        [Benchmark]
        public object Deserialize() => _payload.Deserialize(_arm, _encoded);

        private void RequireDirectReads(FastBinaryJsonBoxingListsArm arm, bool primitiveListReads, int expected)
        {
            int actual = arm.CountDirectListReads<NumericSeries>(_encoded, primitiveListReads);
            if (actual != expected)
            {
                throw new InvalidOperationException(
                    string.Concat(
                        "PrimitiveListReads=",
                        primitiveListReads.ToString(CultureInfo.InvariantCulture),
                        " read ",
                        actual.ToString(CultureInfo.InvariantCulture),
                        " lists directly, expected ",
                        expected.ToString(CultureInfo.InvariantCulture)
                    )
                );
            }
        }
    }
}
