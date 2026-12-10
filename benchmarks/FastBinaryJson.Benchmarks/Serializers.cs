// ReSharper disable RedundantNameQualifier - both this package and upstream fastBinaryJSON are referenced, so the
// global:: qualifiers are what keep each call on the intended assembly.
using System.Text.Json;
using MessagePack;
using MessagePack.Resolvers;

namespace FastBinaryJson.Benchmarks
{
    /// <summary>
    /// One serializer configuration under measurement.
    /// </summary>
    public interface ISerializerArm
    {
        /// <summary>
        /// Short label used in every report column.
        /// </summary>
        string Name { get; }

        byte[] Serialize<T>(T value);

        T Deserialize<T>(byte[] bytes);
    }

    /// <summary>
    /// fastBinaryJSON at its shipped defaults, parameterised by the one built-in size/speed
    /// lever the library exposes: UseUnicodeStrings (UTF-16, faster) versus UTF-8 (smaller).
    /// </summary>
    public sealed class FastBinaryJsonArm : ISerializerArm
    {
        private readonly global::DuraIT.FastBinaryJson.BjsonParameters _parameters;
        private readonly string _name;

        public FastBinaryJsonArm(bool useUnicodeStrings)
        {
            _name = useUnicodeStrings ? "fastBinaryJSON (UTF-16)" : "fastBinaryJSON (UTF-8)";
            _parameters = new global::DuraIT.FastBinaryJson.BjsonParameters { UseUnicodeStrings = useUnicodeStrings };
        }

        public string Name => _name;

        public byte[] Serialize<T>(T value) => global::DuraIT.FastBinaryJson.Bjson.ToBjson(value!, _parameters);

        public T Deserialize<T>(byte[] bytes) => global::DuraIT.FastBinaryJson.Bjson.ToObject<T>(bytes, _parameters)!;
    }

    /// <summary>
    /// <see cref="FastBinaryJsonArm"/> at UTF-16 with only the direct List of T read switched off, so
    /// lists of primitives take the boxing path every version before 0.4.2 used. Writes are identical.
    /// </summary>
    /// <remarks>
    /// Builds the reader the way Bjson.ToObject does (copy, FixValues, new Deserializer), so the two arms
    /// differ in that one switch. The public method's catch only runs on a failure.
    /// </remarks>
    public sealed class FastBinaryJsonBoxingListsArm : ISerializerArm
    {
        private readonly global::DuraIT.FastBinaryJson.BjsonParameters _parameters;

        public FastBinaryJsonBoxingListsArm()
        {
            _parameters = new global::DuraIT.FastBinaryJson.BjsonParameters { UseUnicodeStrings = true };
        }

        public string Name => "fastBinaryJSON (UTF-16, boxing list and array reads)";

        public byte[] Serialize<T>(T value) => global::DuraIT.FastBinaryJson.Bjson.ToBjson(value!, _parameters);

        public T Deserialize<T>(byte[] bytes) => CreateReader(primitiveListReads: false).ToObject<T>(bytes)!;

        /// <summary>
        /// How many lists and arrays one read of <paramref name="bytes"/> takes straight into List of T
        /// or T[], with the direct read on or off. Lets a benchmark prove its two arms really run
        /// different paths.
        /// </summary>
        public int CountDirectReads<T>(byte[] bytes, bool primitiveListReads)
        {
            global::DuraIT.FastBinaryJson.Deserializer reader = CreateReader(primitiveListReads);
            _ = reader.ToObject<T>(bytes);
            return reader.PrimitiveListsRead + reader.PrimitiveArraysRead + reader.PrimitiveDictionariesRead;
        }

        private global::DuraIT.FastBinaryJson.Deserializer CreateReader(bool primitiveListReads)
        {
            global::DuraIT.FastBinaryJson.BjsonParameters copy = _parameters.MakeCopy();
            copy.FixValues();
            return new global::DuraIT.FastBinaryJson.Deserializer(copy) { DirectPrimitiveReads = primitiveListReads };
        }
    }

    /// <summary>
    /// Upstream fastBinaryJSON 1.6.1 from nuget.org, configured exactly like
    /// <see cref="FastBinaryJsonArm"/> so the two differ only in implementation.
    /// </summary>
    public sealed class UpstreamFastBinaryJsonArm : ISerializerArm
    {
        private readonly global::fastBinaryJSON.BJSONParameters _parameters;
        private readonly string _name;

        public UpstreamFastBinaryJsonArm(bool useUnicodeStrings)
        {
            _name = useUnicodeStrings ? "upstream 1.6.1 (UTF-16)" : "upstream 1.6.1 (UTF-8)";
            _parameters = new global::fastBinaryJSON.BJSONParameters { UseUnicodeStrings = useUnicodeStrings };
        }

        public string Name => _name;

        public byte[] Serialize<T>(T value) => global::fastBinaryJSON.BJSON.ToBJSON(value!, _parameters);

        public T Deserialize<T>(byte[] bytes) => global::fastBinaryJSON.BJSON.ToObject<T>(bytes, _parameters)!;
    }

    /// <summary>
    /// System.Text.Json at defaults - the in-box text baseline every reader will compare against.
    /// </summary>
    public sealed class SystemTextJsonArm : ISerializerArm
    {
        private readonly JsonSerializerOptions _options;

        public SystemTextJsonArm()
        {
            _options = new JsonSerializerOptions(JsonSerializerDefaults.General);
        }

        public string Name => "System.Text.Json";

        public byte[] Serialize<T>(T value) => JsonSerializer.SerializeToUtf8Bytes(value, _options);

        public T Deserialize<T>(byte[] bytes) => JsonSerializer.Deserialize<T>(bytes, _options)!;
    }

    /// <summary>
    /// MessagePack with the contractless resolver, i.e. no attributes on the corpus types - the
    /// closest equivalent to how fastBinaryJSON is used. Note this resolver does not embed type
    /// information, so it cannot reconstruct a polymorphic graph; the compatibility matrix
    /// reports that rather than hiding it.
    /// </summary>
    public sealed class MessagePackArm : ISerializerArm
    {
        private readonly MessagePackSerializerOptions _options;

        public MessagePackArm()
        {
            _options = MessagePackSerializerOptions.Standard.WithResolver(ContractlessStandardResolver.Instance);
        }

        public string Name => "MessagePack";

        public byte[] Serialize<T>(T value) => MessagePackSerializer.Serialize(value, _options);

        public T Deserialize<T>(byte[] bytes) => MessagePackSerializer.Deserialize<T>(bytes, _options);
    }
}
