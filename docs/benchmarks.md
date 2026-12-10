# Benchmark: this package against upstream fastBinaryJSON 1.6.1 and System.Text.Json

Measured 2026-10-13 with BenchmarkDotNet 0.15.8 (3 launches, 3 warmups, 5 iterations each) on an Apple M5 Pro,
.NET 10.0.12, Arm64, the net10.0 build of 0.4.2 (`38b7a1c`), on an otherwise idle machine
kept awake for the whole run. Upstream is the 1.6.1 package from NuGet and System.Text.Json uses its default options (`JsonSerializerDefaults.General`). This package and
upstream write the same bytes for every payload below. The corpus and the benchmark classes are in
`benchmarks/FastBinaryJson.Benchmarks`.

Reproduce:

```
dotnet run -c Release -f net10.0 --project benchmarks/FastBinaryJson.Benchmarks -- bench --filter '*ThroughputBenchmarks*'
dotnet run -c Release -f net10.0 --project benchmarks/FastBinaryJson.Benchmarks -- sizes
```

Arms: `fbj-utf16` is this package at its defaults and `fbj-utf8` the same with `UseUnicodeStrings = false`;
`upstream-utf16` and `upstream-utf8` are the original with the same two settings; `stj` is System.Text.Json and
`msgpack` is MessagePack-CSharp. MessagePack's GuidDense deserialize (190 us) is far slower than its other cases: MessagePack-CSharp 3.1.11
writes a Guid as a 36-character string, and reading 1,600 of them took about 233 us in isolation against 17 us for
`Guid.Parse`, so the cost is in that arm's Guid handling, not in this benchmark's harness.

Two cells carry wide error margins in this run and are best read as a range: this package's FlatPrimitives
serialize and upstream's LargeCollection serialize (the error column is about 22% of the mean for both). An earlier
full run on the same code, taken while other programs were running, was 4% to 21% slower on every arm including the
unchanged controls, and was discarded for that reason. This corpus has no `List<primitive>` member, so it does not
measure the primitive-list reader; allocation is identical to the run before it was added. The separate list
benchmark below does measure it.

```
| Method      | Payload         | Arm            | Mean         | Error         | StdDev        | Gen0     | Gen1     | Gen2     | Allocated |
|------------ |---------------- |--------------- |-------------:|--------------:|--------------:|---------:|---------:|---------:|----------:|
| Serialize   | FlatPrimitives  | fbj-utf16      |     256.0 ns |      57.03 ns |      53.34 ns |   0.1299 |        - |        - |    1088 B |
| Deserialize | FlatPrimitives  | fbj-utf16      |     231.3 ns |       6.82 ns |       6.04 ns |   0.0947 |        - |        - |     792 B |
| Serialize   | FlatPrimitives  | fbj-utf8       |     222.3 ns |       1.89 ns |       1.58 ns |   0.0908 |        - |        - |     760 B |
| Deserialize | FlatPrimitives  | fbj-utf8       |     255.1 ns |       1.96 ns |       1.64 ns |   0.0944 |        - |        - |     792 B |
| Serialize   | FlatPrimitives  | msgpack        |     152.3 ns |       2.02 ns |       1.79 ns |   0.0401 |        - |        - |     336 B |
| Deserialize | FlatPrimitives  | msgpack        |     229.2 ns |       5.88 ns |       5.50 ns |   0.0267 |        - |        - |     224 B |
| Serialize   | FlatPrimitives  | stj            |     266.6 ns |       1.10 ns |       1.03 ns |   0.0515 |        - |        - |     432 B |
| Deserialize | FlatPrimitives  | stj            |     463.3 ns |       3.31 ns |       3.09 ns |   0.0267 |        - |        - |     224 B |
| Serialize   | FlatPrimitives  | upstream-utf16 |     606.6 ns |       1.77 ns |       1.57 ns |   0.6666 |   0.0038 |        - |    5576 B |
| Deserialize | FlatPrimitives  | upstream-utf16 |     739.3 ns |       2.59 ns |       2.30 ns |   0.5598 |   0.0067 |        - |    4688 B |
| Serialize   | FlatPrimitives  | upstream-utf8  |     618.2 ns |       4.59 ns |       4.29 ns |   0.4635 |   0.0019 |        - |    3880 B |
| Deserialize | FlatPrimitives  | upstream-utf8  |     773.0 ns |      13.13 ns |      10.25 ns |   0.5598 |   0.0067 |        - |    4688 B |
| Serialize   | GuidDense       | fbj-utf16      |  25,012.6 ns |     664.75 ns |     555.10 ns |  38.4521 |  38.4521 |  38.4521 |  122298 B |
| Deserialize | GuidDense       | fbj-utf16      |  20,509.4 ns |     517.32 ns |     458.59 ns |   4.8828 |   0.5798 |        - |   40928 B |
| Serialize   | GuidDense       | fbj-utf8       |  21,998.3 ns |   2,104.80 ns |   1,865.85 ns |   9.5215 |        - |        - |   80072 B |
| Deserialize | GuidDense       | fbj-utf8       |  20,149.3 ns |     792.80 ns |     702.79 ns |   4.8828 |   0.5798 |        - |   40928 B |
| Serialize   | GuidDense       | msgpack        |  28,949.6 ns |   1,913.00 ns |   1,597.44 ns |   9.2468 |        - |        - |   77904 B |
| Deserialize | GuidDense       | msgpack        | 190,454.7 ns |   2,436.01 ns |   2,159.46 ns |   3.6621 |   0.2441 |        - |   32056 B |
| Serialize   | GuidDense       | stj            |  18,711.7 ns |     255.04 ns |     238.56 ns |   9.9792 |        - |        - |   84032 B |
| Deserialize | GuidDense       | stj            |  59,655.6 ns |     255.50 ns |     238.99 ns |   4.1504 |   0.4272 |        - |   35136 B |
| Serialize   | GuidDense       | upstream-utf16 |  88,438.5 ns |     293.87 ns |     245.40 ns |  79.9561 |  79.9561 |  79.9561 |  683774 B |
| Deserialize | GuidDense       | upstream-utf16 |  93,294.5 ns |     757.66 ns |     671.64 ns |  59.8145 |   0.4883 |        - |  500544 B |
| Serialize   | GuidDense       | upstream-utf8  |  75,971.7 ns |     628.39 ns |     524.74 ns |  83.2520 |  41.6260 |  41.6260 |  599948 B |
| Deserialize | GuidDense       | upstream-utf8  |  97,745.7 ns |   1,335.58 ns |   1,183.96 ns |  59.8145 |   0.4883 |        - |  500544 B |
| Serialize   | LargeCollection | fbj-utf16      | 117,957.2 ns |     440.14 ns |     411.70 ns | 123.0469 | 122.8027 | 122.8027 |  583927 B |
| Deserialize | LargeCollection | fbj-utf16      | 101,248.8 ns |     127.04 ns |     106.08 ns |  34.0576 |  11.3525 |        - |  285224 B |
| Serialize   | LargeCollection | fbj-utf8       | 130,250.8 ns |     922.67 ns |     817.92 ns |  83.0078 |  83.0078 |  83.0078 |  333289 B |
| Deserialize | LargeCollection | fbj-utf8       | 120,970.9 ns |   3,217.93 ns |   2,852.61 ns |  34.0576 |  11.3525 |        - |  285224 B |
| Serialize   | LargeCollection | msgpack        |  63,310.8 ns |     925.83 ns |     773.11 ns |  47.6074 |  47.6074 |  47.6074 |  157024 B |
| Deserialize | LargeCollection | msgpack        | 117,556.1 ns |     558.81 ns |     495.37 ns |  30.0293 |   9.7656 |        - |  251680 B |
| Serialize   | LargeCollection | stj            | 170,726.4 ns |     970.84 ns |     860.63 ns |  62.2559 |  62.2559 |  62.2559 |  208343 B |
| Deserialize | LargeCollection | stj            | 280,111.2 ns |   1,079.26 ns |     956.73 ns |  30.7617 |  10.2539 |        - |  260696 B |
| Serialize   | LargeCollection | upstream-utf16 | 646,740.6 ns | 144,749.47 ns | 113,010.86 ns | 649.4141 | 498.0469 | 484.3750 | 3928737 B |
| Deserialize | LargeCollection | upstream-utf16 | 466,188.0 ns |   3,082.72 ns |   2,574.21 ns | 228.5156 | 113.7695 |        - | 1913112 B |
| Serialize   | LargeCollection | upstream-utf8  | 425,710.8 ns |   1,359.20 ns |   1,135.00 ns | 374.5117 | 374.5117 | 374.5117 | 2379564 B |
| Deserialize | LargeCollection | upstream-utf8  | 504,157.5 ns |   2,538.01 ns |   2,119.35 ns | 228.5156 | 113.2813 |        - | 1913112 B |
| Serialize   | NestedOrder     | fbj-utf16      |   2,410.2 ns |       6.20 ns |       5.50 ns |   1.0147 |        - |        - |    8512 B |
| Deserialize | NestedOrder     | fbj-utf16      |   3,086.4 ns |      16.52 ns |      14.64 ns |   0.9842 |   0.0229 |        - |    8248 B |
| Serialize   | NestedOrder     | fbj-utf8       |   2,828.1 ns |      25.40 ns |      23.75 ns |   0.6447 |        - |        - |    5416 B |
| Deserialize | NestedOrder     | fbj-utf8       |   3,679.6 ns |       8.81 ns |       7.36 ns |   0.9842 |   0.0229 |        - |    8248 B |
| Serialize   | NestedOrder     | msgpack        |   1,600.2 ns |      18.81 ns |      15.70 ns |   0.3624 |        - |        - |    3032 B |
| Deserialize | NestedOrder     | msgpack        |   3,181.6 ns |      13.22 ns |      11.72 ns |   0.7439 |   0.0153 |        - |    6240 B |
| Serialize   | NestedOrder     | stj            |   2,434.2 ns |      24.96 ns |      23.35 ns |   0.4616 |        - |        - |    3864 B |
| Deserialize | NestedOrder     | stj            |   5,391.5 ns |      90.83 ns |      75.85 ns |   0.8392 |   0.0153 |        - |    7080 B |
| Serialize   | NestedOrder     | upstream-utf16 |   8,134.9 ns |      41.79 ns |      34.90 ns |   8.1177 |   0.4730 |        - |   68152 B |
| Deserialize | NestedOrder     | upstream-utf16 |   9,329.7 ns |      35.58 ns |      29.71 ns |   5.0354 |   0.5341 |        - |   42240 B |
| Serialize   | NestedOrder     | upstream-utf8  |   8,626.7 ns |      96.43 ns |      80.52 ns |   5.4626 |   0.2136 |        - |   45792 B |
| Deserialize | NestedOrder     | upstream-utf8  |  10,150.8 ns |      97.52 ns |      81.44 ns |   5.0354 |   0.5341 |        - |   42240 B |
```

## Lists and arrays of primitives

Measured 2026-12-10 with the same job settings on the same machine, .NET 10.0.15, on the branch that became
0.4.3 (the array reader on top of `7c9b0a4`), kept awake for the whole run. **NumericSeries** is one object with
a `List<int>`, a `List<double>` and a `List<decimal>` of 1000 elements each; **NumericArrays** is the same data
as `int[]`, `double[]` and `decimal[]` members. All arms use UTF-16 where they have the setting.

Reproduce:

```
dotnet run -c Release -f net10.0 --project benchmarks/FastBinaryJson.Benchmarks -- bench --filter '*PrimitiveListBenchmarks*'
```

`fbj-utf16-boxing` is `fbj-utf16` with only the internal direct read of `List<T>` and `T[]` members switched
off, so they take the boxing path every version before 0.4.2 (lists) and 0.4.3 (arrays) used. It builds its
reader the same way the public `Bjson.ToObject` does, and the benchmark's setup fails unless that arm reads 0
lists or arrays directly and the normal path reads all 3. Its Serialize runs the same code as `fbj-utf16` and is
there as a control: the 15.6 against 14.0 us on NumericArrays is within that cell's error.

Before this run, the shared token switch (#27) was timed A-B-A-B against `719eee5` on every payload of the main
benchmark and on NumericSeries, with identical allocation and no difference outside the run-to-run spread.

```
| Method      | Payload       | Arm              | Mean      | Error     | StdDev    | Gen0    | Gen1    | Allocated |
|------------ |-------------- |----------------- |----------:|----------:|----------:|--------:|--------:|----------:|
| Serialize   | NumericArrays | fbj-utf16        | 15.649 us | 1.2492 us | 1.1685 us |  4.1962 |       - |  34.46 KB |
| Deserialize | NumericArrays | fbj-utf16        |  9.264 us | 0.0800 us | 0.0668 us |  3.5095 |  0.3357 |  28.76 KB |
| Serialize   | NumericArrays | fbj-utf16-boxing | 14.034 us | 0.6617 us | 0.6189 us |  4.1962 |       - |  34.46 KB |
| Deserialize | NumericArrays | fbj-utf16-boxing | 39.493 us | 0.0879 us | 0.0779 us | 19.0430 |  3.1738 | 155.63 KB |
| Serialize   | NumericArrays | msgpack          | 19.637 us | 0.4009 us | 0.3750 us |  2.5635 |       - |  21.13 KB |
| Deserialize | NumericArrays | msgpack          | 26.139 us | 0.5300 us | 0.4699 us |  3.3569 |  0.2747 |  27.51 KB |
| Serialize   | NumericArrays | stj              | 77.024 us | 0.4070 us | 0.3608 us |  3.9063 |       - |  32.56 KB |
| Deserialize | NumericArrays | stj              | 87.972 us | 0.3007 us | 0.2666 us | 10.2539 |  1.2207 |  84.59 KB |
| Serialize   | NumericArrays | upstream-utf16   | 54.599 us | 0.3155 us | 0.2635 us | 52.6123 |       - | 430.25 KB |
| Deserialize | NumericArrays | upstream-utf16   | 44.677 us | 5.0835 us | 4.7552 us | 19.2261 |  4.7607 | 157.54 KB |
| Serialize   | NumericSeries | fbj-utf16        | 13.631 us | 0.1631 us | 0.1446 us |  4.1199 |       - |  33.83 KB |
| Deserialize | NumericSeries | fbj-utf16        | 13.198 us | 0.4226 us | 0.3300 us |  7.0190 |  0.7782 |  57.44 KB |
| Serialize   | NumericSeries | fbj-utf16-boxing | 14.210 us | 0.9331 us | 0.7792 us |  4.1199 |       - |  33.83 KB |
| Deserialize | NumericSeries | fbj-utf16-boxing | 37.740 us | 1.1792 us | 1.1031 us | 18.9209 |  3.4180 | 155.09 KB |
| Serialize   | NumericSeries | msgpack          | 19.718 us | 0.0602 us | 0.0534 us |  2.5635 |       - |  21.13 KB |
| Deserialize | NumericSeries | msgpack          | 27.767 us | 0.0883 us | 0.0690 us |  3.3569 |  0.2747 |   27.7 KB |
| Serialize   | NumericSeries | stj              | 78.351 us | 1.5490 us | 1.4490 us |  3.9063 |       - |  32.56 KB |
| Deserialize | NumericSeries | stj              | 87.608 us | 0.3226 us | 0.3018 us |  6.9580 |  0.6104 |  57.27 KB |
| Serialize   | NumericSeries | upstream-utf16   | 60.844 us | 0.7392 us | 0.6173 us | 52.3682 | 10.7422 | 428.86 KB |
| Deserialize | NumericSeries | upstream-utf16   | 46.476 us | 0.4026 us | 0.3766 us | 19.1650 |  5.8594 | 156.92 KB |
```

Encoded size, lists: this package and upstream 34,416 bytes (UTF-8 34,234), System.Text.Json 33,002,
MessagePack 21,602. Arrays: this package and upstream 35,061 bytes (UTF-8 34,879), System.Text.Json 33,002,
MessagePack 21,602. On arrays this package
now allocates about as little as MessagePack on the read side (28.8 against 27.5 KB) and reads them 2.8 times
faster.

## Notes

- The payloads are synthetic and small. Your own data decides the result, so measure it.
- System.Text.Json writes no type information, so it cannot read back a polymorphic graph without extra
  configuration. This package can, which these benchmarks do not measure.
- Timings on a shared CI runner are noisier than on an idle workstation. A .NET Framework 4.8 run is available
  through the `benchmark-net48` workflow; give it a `baseline` ref (a tag or a branch) to run that ref and the
  checked-out one interleaved, baseline, head, baseline, head, on the same runner.
- On .NET Framework 4.8, reading primitive members is 2 to 5% slower than in 0.4.2 on FlatPrimitives and GuidDense
  (measured 2026-12-10 with that interleaved run; NestedOrder and LargeCollection within 3% either way). 0.4.3 moved
  the member reader onto the per-type readers shared with lists and arrays; the likely cost is the virtual call per
  value, which the .NET Framework JIT keeps. .NET 10 shows no difference. On the same runtime an array member of
  primitives reads 3.4 times faster than on the boxing path 0.4.2 used for it, so this was accepted rather than
  keeping a second member reader for one target.
- The size tables are in the README; the `sizes` command above prints them, along with the cases where this
  package's bytes differ from upstream's (for example a dictionary key of 256 encoded bytes or more).
