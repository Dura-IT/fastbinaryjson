// ReSharper disable UnusedAutoPropertyAccessor.Global - reflection-only models: the serializer reads and writes these members, nothing calls them
// ReSharper disable CollectionNeverQueried.Global - same reason: the serializer reads these lists by reflection
using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace FastBinaryJson.Benchmarks.Corpus
{
    /*
     * Some shapes here look duplicated in tests/FastBinaryJson.UnitTests - CharHolder, and the
     * Shape/Circle/Rectangle trio. They are deliberately NOT shared.
     *
     * The test-side versions are golden-fixture types, and every committed .bjson file embeds
     * their AssemblyQualifiedName, which carries the TEST assembly's name and version. Moving them
     * anywhere else, or referencing them from here, would bind those bytes to this project's
     * identity instead. The fixture types have to stay in the assembly the fixtures were generated
     * under.
     *
     * The types here exist to give the benchmark corpus a comparable shape, and are free to change
     * without invalidating anything.
     */
    /*
     * House convention prefers `record` for immutable data models. These are deliberately
     * mutable classes with implicit parameterless constructors instead: fastBinaryJSON is a
     * 2010-era reflection/Reflection.Emit serializer that instantiates via a parameterless
     * constructor and writes through property setters. A positional record exposes neither,
     * so the corpus would fail to round-trip and the benchmark would measure nothing.
     *
     * The corpus is authored here in full. No externally sourced payload, schema or sample
     * data enters this repository - see the evidence rule in the project plan.
     */

    /// <summary>
    /// Every primitive the serializer handles, in one flat object with no nesting.
    /// `char` is deliberately absent - see <see cref="CharHolder"/> for why.
    /// </summary>
    public sealed class FlatPrimitives
    {
        public int Int32Value { get; set; }
        public long Int64Value { get; set; }
        public short Int16Value { get; set; }
        public byte ByteValue { get; set; }
        public bool BoolValue { get; set; }
        public double DoubleValue { get; set; }
        public float SingleValue { get; set; }
        public decimal DecimalValue { get; set; }
        public string StringValue { get; set; } = string.Empty;
        public DateTime DateTimeValue { get; set; }
        public TimeSpan TimeSpanValue { get; set; }
        public Guid GuidValue { get; set; }
        public int? NullableIntValue { get; set; }
    }

    /// <summary>
    /// Deeply nested object graph: order to customer to address, plus a nested line collection.
    /// </summary>
#pragma warning disable CA1724 // Renaming would change the type name every Order payload embeds, and so its size.
    public sealed class Order
    {
        public Guid OrderId { get; set; }
        public DateTime PlacedUtc { get; set; }
        public string Reference { get; set; } = string.Empty;
        public Customer? Customer { get; set; }
        public List<OrderLine> Lines { get; set; } = new List<OrderLine>();
        public decimal Total { get; set; }
    }
#pragma warning restore CA1724

    public sealed class Customer
    {
        public Guid CustomerId { get; set; }
        public string DisplayName { get; set; } = string.Empty;
        public string Email { get; set; } = string.Empty;
        public Address? Billing { get; set; }
        public Address? Shipping { get; set; }
        public List<string> Tags { get; set; } = new List<string>();
    }

    public sealed class Address
    {
        public string Line1 { get; set; } = string.Empty;
        public string Line2 { get; set; } = string.Empty;
        public string PostalCode { get; set; } = string.Empty;
        public string City { get; set; } = string.Empty;
        public string CountryCode { get; set; } = string.Empty;
    }

    public sealed class OrderLine
    {
        public int LineNumber { get; set; }
        public string Sku { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public int Quantity { get; set; }
        public decimal UnitPrice { get; set; }
    }

    /// <summary>
    /// Element of a large homogeneous collection - the shape where per-item overhead dominates.
    /// </summary>
    public sealed class LogEntry
    {
        public long Sequence { get; set; }
        public DateTime TimestampUtc { get; set; }
        public int Level { get; set; }
        public string Source { get; set; } = string.Empty;
        public string Message { get; set; } = string.Empty;
        public bool Succeeded { get; set; }
        public double DurationMs { get; set; }
    }

    /// <summary>
    /// GUID-dense record - GUIDs are 16 raw bytes binary but 36 characters as text, so this is
    /// the shape where a binary format should win hardest against a text one.
    /// </summary>
    public sealed class CorrelationRecord
    {
        public Guid Id { get; set; }
        public Guid TraceId { get; set; }
        public Guid SpanId { get; set; }
        public Guid ParentSpanId { get; set; }
        public Guid TenantId { get; set; }
        public Guid SessionId { get; set; }
        public Guid RequestId { get; set; }
        public Guid CorrelationId { get; set; }
        public int Sequence { get; set; }
    }

    /// <summary>
    /// Three long lists of primitives behind one object - the shape where reading each element
    /// straight into List of T, instead of boxing it first, pays off.
    /// </summary>
    public sealed class NumericSeries
    {
        public string SensorId { get; set; } = string.Empty;
        public List<int> Counts { get; set; } = new List<int>();
        public List<double> Readings { get; set; } = new List<double>();
        public List<decimal> Amounts { get; set; } = new List<decimal>();
    }

    /// <summary>
    /// The same three series as <see cref="NumericSeries"/>, held in arrays: the shape where reading
    /// each element straight into T[], instead of boxing it first, pays off.
    /// </summary>
    public sealed class NumericArrays
    {
        public string SensorId { get; set; } = string.Empty;
#pragma warning disable CA1819 // Array members are what this payload measures.
        public int[] Counts { get; set; } = Array.Empty<int>();
        public double[] Readings { get; set; } = Array.Empty<double>();
        public decimal[] Amounts { get; set; } = Array.Empty<decimal>();
#pragma warning restore CA1819
    }

    /// <summary>
    /// The same three series as <see cref="NumericSeries"/>, keyed by a timestamp-like string: the shape where
    /// reading each value straight into Dictionary of string and T, instead of boxing it first, pays off.
    /// </summary>
    public sealed class NumericMaps
    {
        public string SensorId { get; set; } = string.Empty;
        public Dictionary<string, int> Counts { get; set; } = new Dictionary<string, int>();
        public Dictionary<string, double> Readings { get; set; } = new Dictionary<string, double>();
        public Dictionary<string, decimal> Amounts { get; set; } = new Dictionary<string, decimal>();
    }

    /*
     * Polymorphic hierarchy. fastBinaryJSON handles this natively by embedding the full
     * AssemblyQualifiedName in a $type field. System.Text.Json needs the derived types
     * declared, hence the attributes - without them it would serialize only the base
     * surface and the comparison would be dishonest.
     */

    [JsonDerivedType(typeof(Circle), nameof(Circle))]
    [JsonDerivedType(typeof(Rectangle), nameof(Rectangle))]
    [JsonDerivedType(typeof(Triangle), nameof(Triangle))]
    public abstract class Shape
    {
        public int Id { get; set; }
        public string Label { get; set; } = string.Empty;
    }

    public sealed class Circle : Shape
    {
        public double Radius { get; set; }
    }

    public sealed class Rectangle : Shape
    {
        public double Width { get; set; }
        public double Height { get; set; }
    }

    public sealed class Triangle : Shape
    {
        public double BaseLength { get; set; }
        public double Height { get; set; }
        public double Skew { get; set; }
    }

    /// <summary>
    /// Wrapper so the polymorphic payload is a single root object rather than a bare list.
    /// </summary>
    public sealed class ShapeCatalogue
    {
        public string Name { get; set; } = string.Empty;
        public List<Shape> Shapes { get; set; } = new List<Shape>();
    }

    /// <summary>
    /// Isolates a defect, not a shape. fastBinaryJSON writes `char` as a short (WriteChar) but
    /// ParseChar returns that short unconverted, so a typed round trip throws InvalidCastException
    /// and an untyped Bjson.Parse silently yields a boxed short instead of a char.
    ///
    /// Present since the commit that introduced char support (v1.4.11) and unchanged in every
    /// release after it. Kept in the corpus so the compatibility matrix records it as a standing
    /// FAIL, and so it becomes the red test when the fix lands.
    /// </summary>
    public sealed class CharHolder
    {
        public char Value { get; set; }
        public string Context { get; set; } = string.Empty;
    }
}
