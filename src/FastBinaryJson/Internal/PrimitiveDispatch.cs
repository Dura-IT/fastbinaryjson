using System;

namespace DuraIT.FastBinaryJson.Internal
{
    /// <summary>
    /// Reads one primitive T from the parser, whose token was just read.
    /// </summary>
    /// <remarks>
    /// Implemented by empty structs so that every generic method taking one is compiled once per T, with the
    /// parse call inlined: the same code a hand-written switch case gives, without a delegate call per value.
    /// </remarks>
    internal interface IPrimitiveParser<out T>
    {
        T Parse(BjsonParser parser, byte token);
    }

    /// <summary>
    /// What to do with a primitive type, once <see cref="PrimitiveDispatch.Accept{TVisitor, TResult}" /> has picked its parser.
    /// </summary>
    internal interface IPrimitiveVisitor<out TResult>
    {
        TResult Visit<T, TParser>()
            where TParser : struct, IPrimitiveParser<T>;

        /// <summary>
        /// The token is not one a primitive reader exists for.
        /// </summary>
        TResult Unsupported(byte typedToken);
    }

    /// <summary>
    /// The one switch from a primitive's token to the code that reads it, shared by every reader that reads
    /// primitives without boxing them.
    /// </summary>
    internal static class PrimitiveDispatch
    {
        /// <summary>
        /// Calls the visitor with the type and parser for <paramref name="typedToken" />, the token
        /// TypeReflector.TypedToken gives a primitive type (bool is keyed on TRUE and stands for FALSE too).
        /// </summary>
        internal static TResult Accept<TVisitor, TResult>(byte typedToken, ref TVisitor visitor)
            where TVisitor : struct, IPrimitiveVisitor<TResult>
        {
            switch (typedToken)
            {
                case Tokens.Int32:
                    return visitor.Visit<int, Int32Parser>();
                case Tokens.Int64:
                    return visitor.Visit<long, Int64Parser>();
                case Tokens.True:
                    return visitor.Visit<bool, BooleanParser>();
                case Tokens.DateTime:
                    return visitor.Visit<DateTime, DateTimeParser>();
                case Tokens.Guid:
                    return visitor.Visit<Guid, GuidParser>();
                case Tokens.Double:
                    return visitor.Visit<double, DoubleParser>();
                case Tokens.Single:
                    return visitor.Visit<float, SingleParser>();
                case Tokens.Decimal:
                    return visitor.Visit<decimal, DecimalParser>();
                case Tokens.Int16:
                    return visitor.Visit<short, Int16Parser>();
                case Tokens.UInt16:
                    return visitor.Visit<ushort, UInt16Parser>();
                case Tokens.UInt32:
                    return visitor.Visit<uint, UInt32Parser>();
                case Tokens.UInt64:
                    return visitor.Visit<ulong, UInt64Parser>();
                case Tokens.Byte:
                    return visitor.Visit<byte, ByteParser>();
                case Tokens.Char:
                    return visitor.Visit<char, CharParser>();
                case Tokens.TimeSpan:
                    return visitor.Visit<TimeSpan, TimeSpanParser>();
                case Tokens.DateTimeOffset:
                    return visitor.Visit<DateTimeOffset, DateTimeOffsetParser>();
                default:
                    return visitor.Unsupported(typedToken);
            }
        }

        // An element or member token matches its type's token; bool's TRUE stands for FALSE too.
        internal static bool IsValueToken(byte next, byte typedToken) => next == typedToken || (typedToken == Tokens.True && next == Tokens.False);

        private readonly struct Int32Parser : IPrimitiveParser<int>
        {
            public int Parse(BjsonParser parser, byte token) => parser.ParseInt();
        }

        private readonly struct Int64Parser : IPrimitiveParser<long>
        {
            public long Parse(BjsonParser parser, byte token) => parser.ParseLong();
        }

        private readonly struct BooleanParser : IPrimitiveParser<bool>
        {
            public bool Parse(BjsonParser parser, byte token) => token == Tokens.True;
        }

        private readonly struct DateTimeParser : IPrimitiveParser<DateTime>
        {
            public DateTime Parse(BjsonParser parser, byte token) => parser.ParseDateTime();
        }

        private readonly struct GuidParser : IPrimitiveParser<Guid>
        {
            public Guid Parse(BjsonParser parser, byte token) => parser.ParseGuid();
        }

        private readonly struct DoubleParser : IPrimitiveParser<double>
        {
            public double Parse(BjsonParser parser, byte token) => parser.ParseDouble();
        }

        private readonly struct SingleParser : IPrimitiveParser<float>
        {
            public float Parse(BjsonParser parser, byte token) => parser.ParseFloat();
        }

        private readonly struct DecimalParser : IPrimitiveParser<decimal>
        {
            public decimal Parse(BjsonParser parser, byte token) => parser.ParseDecimal();
        }

        private readonly struct Int16Parser : IPrimitiveParser<short>
        {
            public short Parse(BjsonParser parser, byte token) => parser.ParseShort();
        }

        private readonly struct UInt16Parser : IPrimitiveParser<ushort>
        {
            public ushort Parse(BjsonParser parser, byte token) => parser.ParseUShort();
        }

        private readonly struct UInt32Parser : IPrimitiveParser<uint>
        {
            public uint Parse(BjsonParser parser, byte token) => parser.ParseUint();
        }

        private readonly struct UInt64Parser : IPrimitiveParser<ulong>
        {
            public ulong Parse(BjsonParser parser, byte token) => parser.ParseULong();
        }

        private readonly struct ByteParser : IPrimitiveParser<byte>
        {
            public byte Parse(BjsonParser parser, byte token) => parser.ParseByte();
        }

        private readonly struct CharParser : IPrimitiveParser<char>
        {
            public char Parse(BjsonParser parser, byte token) => parser.ParseChar();
        }

        private readonly struct TimeSpanParser : IPrimitiveParser<TimeSpan>
        {
            public TimeSpan Parse(BjsonParser parser, byte token) => parser.ParsTimeSpan();
        }

        private readonly struct DateTimeOffsetParser : IPrimitiveParser<DateTimeOffset>
        {
            public DateTimeOffset Parse(BjsonParser parser, byte token) => parser.ParseDateTimeOffset();
        }
    }
}
