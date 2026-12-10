using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Data;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Text;
using System.Text.RegularExpressions;

namespace DuraIT.FastBinaryJson.Internal
{
    internal struct Getters
    {
        public string Name;
        public string? MemberName;
        public TypeReflector.GenericGetter Getter;
        public bool ReadOnly;

        /*
         * The member's key and colon as the writer writes them, per encoding, filled on first use.
         * Getters arrays are cached per type and shared between threads; a race only encodes the same
         * bytes twice. Internal because this struct is public and these are not part of it.
         */
        internal byte[]? KeyUtf16;
        internal byte[]? KeyUtf8;

        /*
         * The writer's boxing-free getter: a TypeReflector.TypedGetter<T> for a member whose type is
         * exactly the primitive T, and TypedToken, the token WriteValue writes T with. Null on every
         * other member, which keeps the boxing Getter.
         */
        internal Delegate? TypedGetter;
        internal byte TypedToken;
    }

    internal enum PropertyKind
    {
        Int,
        Long,
        String,
        Bool,
        DateTime,
        Enum,
        Guid,

        Array,
        ByteArray,
        Dictionary,
        StringKeyDictionary,
        NameValue,
        StringDictionary,
        Hashtable,
        DataSet,
        DataTable,
        Custom,
        Unknown,

        /*
         * Appended rather than grouped with the other primitives on purpose: this enum is public,
         * so inserting a member would renumber every one after it for anything already compiled
         * against the previous version.
         *
         * SByte is here because an sbyte property has to be told what to do with a byte. A stream
         * written before Tokens.SByte existed carries BYTE, and an unconverted byte cannot be
         * assigned to an sbyte property at all.
         */
        SByte,
    }

    internal sealed class PropertyMetadata
    {
        public Type Pt = null!;
        public Type? Bt;
        public Type? ChangeType;
        public TypeReflector.GenericSetter? Setter;
        public TypeReflector.GenericGetter? Getter;
        public Type[]? GenericTypes;
        public string Name = null!;
        public string? MemberName;
        public PropertyKind Type;
        public bool CanWrite;

        public bool IsClass;
        public bool IsValueType;
        public bool IsGenericType;
        public bool IsStruct;
        public bool IsInterface;

        /*
         * The one-step reader's boxing-free setter: a reader that parses the member's primitive type T
         * and sets it through a TypeReflector.TypedSetter<T> (for T or T?), and TypedToken, the token T
         * is written with. Null on everything else - non-primitive members, struct targets, static
         * members - which only ever take the boxing setter. Internal because this class is public and
         * these are not part of it.
         */
        internal PrimitiveMemberReader? PrimitiveReader;
        internal byte TypedToken;
    }

    internal sealed class TypeReflector
    {
        // Singleton pattern 4 from : http://csharpindepth.com/articles/general/singleton.aspx
        private static readonly TypeReflector SingleInstance = new TypeReflector();

        // Explicit static constructor to tell C# compiler
        // not to mark type as beforefieldinit
        static TypeReflector() { }

        private TypeReflector() { }

        public static TypeReflector Instance
        {
            get { return SingleInstance; }
        }

        public delegate object GenericSetter(object target, object value);
        internal delegate void TypedSetter<in T>(object target, T value);
        internal delegate T TypedGetter<out T>(object target);
        public delegate object? GenericGetter(object obj);
        private delegate object CreateObject();
        private delegate object CreateList(int capacity);

        private SafeDictionary<Type, string> _tyname = new SafeDictionary<Type, string>(10);
        private SafeDictionary<string, Type?> _typecache = new SafeDictionary<string, Type?>(10);
        private SafeDictionary<Type, CreateObject> _constrcache = new SafeDictionary<Type, CreateObject>(10);
        private readonly SafeDictionary<Type, CreateList?> _conlistcache = new SafeDictionary<Type, CreateList?>(10);
        private SafeDictionary<Type, Getters[]> _getterscache = new SafeDictionary<Type, Getters[]>(10);
        private SafeDictionary<string, Dictionary<string, PropertyMetadata>> _propertycache = new SafeDictionary<string, Dictionary<string, PropertyMetadata>>(
            10
        );

        /*
         * What a type exposes depends on ShowReadOnlyProperties, so the member metadata is kept per setting. One cache
         * keyed by type name alone gave whichever call touched a type first the last word for the rest of the process.
         */
        private SafeDictionary<string, Dictionary<string, PropertyMetadata>> _propertycacheReadOnly = new SafeDictionary<
            string,
            Dictionary<string, PropertyMetadata>
        >(10);

        // Companions of _propertycache and _propertycacheReadOnly, same keys, reset wherever they are.
        private SafeDictionary<string, WireNameMap> _wirenamecache = new SafeDictionary<string, WireNameMap>(10);
        private SafeDictionary<string, WireNameMap> _wirenamecacheReadOnly = new SafeDictionary<string, WireNameMap>(10);
        private SafeDictionary<Type, Type[]> _genericTypes = new SafeDictionary<Type, Type[]>(10);
        private SafeDictionary<Type, Type> _genericTypeDef = new SafeDictionary<Type, Type>(10);
        private static SafeDictionary<short, OpCode>? _opCodes;
        private static List<string> _blacklistTypes = new List<string>()
        {
            "system.configuration.install.assemblyinstaller",
            "system.activities.presentation.workflowdesigner",
            "system.windows.resourcedictionary",
            "system.windows.data.objectdataprovider",
            "system.windows.forms.bindingsource",
            "microsoft.exchange.management.systemmanager.winforms.exchangesettingsprovider",
        };

        private static bool TryGetOpCode(short code, out OpCode opCode)
        {
            if (_opCodes != null)
                return _opCodes.TryGetValue(code, out opCode);
            var dict = new SafeDictionary<short, OpCode>();
            foreach (var fi in typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
            {
                if (!typeof(OpCode).IsAssignableFrom(fi.FieldType))
                    continue;
                var innerOpCode = (OpCode)fi.GetValue(null)!;
                if (innerOpCode.OpCodeType != OpCodeType.Nternal)
                    dict.Add(innerOpCode.Value, innerOpCode);
            }
            _opCodes = dict;
            return _opCodes.TryGetValue(code, out opCode);
        }

        #region bjson custom types
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding();

        public static byte[] Utf8GetBytes(string str)
        {
            return Utf8.GetBytes(str);
        }

        /*
         * Overloads over the SAME encoder instance as Utf8GetBytes, so invalid surrogates get the same
         * replacement fallback and the bytes cannot drift between the paths.
         */
        internal static int Utf8GetByteCount(string str) => Utf8.GetByteCount(str);

        internal static int Utf8GetBytes(string str, byte[] destination, int offset) => Utf8.GetBytes(str, 0, str.Length, destination, offset);

#if NET10_0_OR_GREATER
        internal static int Utf8GetBytes(string str, Span<byte> destination) => Utf8.GetBytes(str, destination);

        internal static int Utf8GetChars(ReadOnlySpan<byte> bytes, Span<char> destination) => Utf8.GetChars(bytes, destination);
#endif

        public static string Utf8GetString(byte[] bytes, int offset, int len)
        {
            return Utf8.GetString(bytes, offset, len);
        }

        public static byte[] UnicodeGetBytes(string str)
        {
            return MemoryMarshal.AsBytes(str.AsSpan()).ToArray();
        }

        public static string UnicodeGetString(byte[] b)
        {
            return UnicodeGetString(b, 0, b.Length);
        }

        public static string UnicodeGetString(byte[] bytes, int offset, int buflen)
        {
            // Bounds are checked here so a length running past the payload cannot be read as text.
            if (offset < 0 || buflen < 0 || offset > bytes.Length - buflen)
                throw new ArgumentOutOfRangeException(nameof(buflen));

            // One allocation on both targets: the string is built straight from the bytes, and an odd
            // trailing byte is dropped.
            return MemoryMarshal.Cast<byte, char>(new ReadOnlySpan<byte>(bytes, offset, buflen & ~1)).ToString();
        }

        #endregion

        #region json custom types
        // JSON custom
        internal SafeDictionary<Type, CustomTypeSerializer> CustomSerializer = new SafeDictionary<Type, CustomTypeSerializer>();
        internal SafeDictionary<Type, CustomTypeDeserializer> CustomDeserializer = new SafeDictionary<Type, CustomTypeDeserializer>();

        /*
         * Resolution results per exact type, misses included, so the base-chain walk below is paid
         * once per type instead of on every value written.
         *
         * This matters on the hot path rather than in theory: IsTypeRegistered is consulted for
         * every object that reaches the fallback in WriteValue, so without a cache a deep hierarchy
         * with any registration present would walk its whole chain per object, every time.
         */
        private SafeDictionary<Type, CustomTypeSerializer?> _serializerForType = new SafeDictionary<Type, CustomTypeSerializer?>();
        private SafeDictionary<Type, CustomTypeDeserializer?> _deserializerForType = new SafeDictionary<Type, CustomTypeDeserializer?>();

        internal object CreateCustom(string v, Type type)
        {
            TryGetCustomDeserializer(type, out CustomTypeDeserializer? d);
            return d!(v);
        }

        internal void RegisterCustomType(Type type, CustomTypeSerializer serializer, CustomTypeDeserializer deserializer)
        {
            CustomSerializer.Add(type, serializer);
            CustomDeserializer.Add(type, deserializer);
            // A new registration can shadow a base one and can turn an earlier miss into a hit,
            // so the resolved results are no longer trustworthy.
            _serializerForType = new SafeDictionary<Type, CustomTypeSerializer?>();
            _deserializerForType = new SafeDictionary<Type, CustomTypeDeserializer?>();
            _writeKinds = new SafeDictionary<Type, WriteKind>();
            // reset property cache
            Instance.ResetPropertyCache();
        }

        internal bool TryGetCustomSerializer(Type t, out CustomTypeSerializer? serializer)
        {
            serializer = null;
            if (CustomSerializer.Count() == 0)
                return false;

            if (!_serializerForType.TryGetValue(t, out serializer))
            {
                serializer = Resolve(t, CustomSerializer);
                _serializerForType.Add(t, serializer);
            }

            return serializer != null;
        }

        internal bool TryGetCustomDeserializer(Type t, out CustomTypeDeserializer? deserializer)
        {
            deserializer = null;
            if (CustomDeserializer.Count() == 0)
                return false;

            if (!_deserializerForType.TryGetValue(t, out deserializer))
            {
                deserializer = Resolve(t, CustomDeserializer);
                _deserializerForType.Add(t, deserializer);
            }

            return deserializer != null;
        }

        /// <summary>
        /// Finds the registration for <paramref name="t"/> or, failing that, for its nearest
        /// registered base type.
        /// </summary>
        /// <remarks>
        /// Upstream matched the exact runtime type only, which silently skipped every derived
        /// instance - including the framework's own, since IPAddress.Loopback returns a private
        /// ReadOnlyIPAddress subclass on .NET.
        ///
        /// Base classes only. Interfaces are not walked: a type can implement several registered
        /// interfaces with no defensible way to choose between them, and the exact match never
        /// covered them either. Walking stops naturally at object, which nothing sane registers.
        /// </remarks>
        private static TRegistration? Resolve<TRegistration>(Type t, SafeDictionary<Type, TRegistration> registrations)
            where TRegistration : class
        {
            Type? candidate = t;
            while (candidate != null)
            {
                if (registrations.TryGetValue(candidate, out TRegistration? found))
                    return found;

                candidate = candidate.BaseType;
            }

            return null;
        }

        /// <summary>
        /// Forgets every registered custom type.
        /// </summary>
        /// <remarks>
        /// Deliberately not folded into ClearReflectionCache, which consumers call to drop cached
        /// reflection: dropping their registrations as a side effect of that would be a behaviour
        /// change. This exists so a test that registers a type can undo it - registration is
        /// process-wide and there was previously no way back, which made every custom-type test
        /// dependent on the order NUnit happened to run the fixtures in.
        /// </remarks>
        internal void ClearCustomTypes()
        {
            CustomSerializer = new SafeDictionary<Type, CustomTypeSerializer>();
            CustomDeserializer = new SafeDictionary<Type, CustomTypeDeserializer>();
            _serializerForType = new SafeDictionary<Type, CustomTypeSerializer?>();
            _deserializerForType = new SafeDictionary<Type, CustomTypeDeserializer?>();
            _writeKinds = new SafeDictionary<Type, WriteKind>();
            ResetPropertyCache();
        }

        private static bool NameContainsDictionary(Type t)
        {
#if NET10_0_OR_GREATER
            return t.Name.Contains("Dictionary", StringComparison.Ordinal);
#else
            return t.Name.IndexOf("Dictionary", StringComparison.Ordinal) >= 0;
#endif
        }

        internal bool IsTypeRegistered(Type t)
        {
            return TryGetCustomSerializer(t, out _);
        }

        /*
         * How WriteValue writes a value of this exact type, decided once per type with the same questions,
         * in the same order, as the chain of `is` tests it replaces: the interface casts in that chain are
         * the slow part, and an ordinary object used to pay all of them. Reset whenever a registration
         * changes the answer.
         */
        private SafeDictionary<Type, WriteKind> _writeKinds = new SafeDictionary<Type, WriteKind>();

        internal int WriteKindCacheCount => _writeKinds.Count();

        internal WriteKind GetWriteKind(Type t)
        {
            // One reading of the field for the whole call: a registration replaces it, and an answer worked
            // out before that must go into the dictionary it was asked of, not into the fresh one.
            SafeDictionary<Type, WriteKind> cache = _writeKinds;
            if (cache.TryGetValue(t, out WriteKind kind))
                return kind;

            kind = ClassifyForWrite(t);
            cache.Add(t, kind);
            return kind;
        }

        private WriteKind ClassifyForWrite(Type t)
        {
            if (typeof(System.Dynamic.ExpandoObject).IsAssignableFrom(t))
                return WriteKind.ExpandoDictionary;
            if (typeof(IDictionary).IsAssignableFrom(t))
                return t.IsGenericType && t.GetGenericArguments()[0] == typeof(string) ? WriteKind.StringKeyedDictionary : WriteKind.Dictionary;
            if (typeof(DataSet).IsAssignableFrom(t))
                return WriteKind.DataSet;
            if (typeof(DataTable).IsAssignableFrom(t))
                return WriteKind.DataTable;
            if (t == typeof(byte[]))
                return WriteKind.Bytes;
            if (typeof(StringDictionary).IsAssignableFrom(t))
                return WriteKind.StringDictionary;
            if (typeof(NameValueCollection).IsAssignableFrom(t))
                return WriteKind.NameValueCollection;
            if (typeof(Array).IsAssignableFrom(t))
                return WriteKind.Array;
            if (typeof(IEnumerable).IsAssignableFrom(t))
                return WriteKind.Sequence;
            if (typeof(Enum).IsAssignableFrom(t))
                return WriteKind.Enum;
            if (IsTypeRegistered(t))
                return WriteKind.Custom;
            if (t == typeof(DateTimeOffset))
                return WriteKind.DateTimeOffset;
            return WriteKind.Object;
        }
        #endregion

        public Type GetGenericTypeDefinition(Type t)
        {
            Type? tt;
            if (_genericTypeDef.TryGetValue(t, out tt))
                return tt!;
            else
            {
                tt = t.GetGenericTypeDefinition();
                _genericTypeDef.Add(t, tt);
                return tt;
            }
        }

        public Type[] GetGenericArguments(Type t)
        {
            Type[]? tt;
            if (_genericTypes.TryGetValue(t, out tt))
                return tt!;
            else
            {
                tt = t.GetGenericArguments();
                _genericTypes.Add(t, tt);
                return tt;
            }
        }

        public Dictionary<string, PropertyMetadata> Getproperties(Type type, string typename, bool showReadOnlyProperties)
        {
            Dictionary<string, PropertyMetadata>? sd;
            SafeDictionary<string, Dictionary<string, PropertyMetadata>> cache = showReadOnlyProperties ? _propertycacheReadOnly : _propertycache;
            if (cache.TryGetValue(typename, out sd))
            {
                return sd!;
            }
            else
            {
                sd = new Dictionary<string, PropertyMetadata>(10, StringComparer.OrdinalIgnoreCase);
                /*
                 * Lookups ignore case because a wire key is matched whatever case it was written in. A [DataMember(Name = ...)] member is keyed under that name, and also under
                 * its C# name as an alias: the writer only started writing DataMember names in this
                 * fork, so everything stored before that carries the C# name. Aliases go in after
                 * every primary key and only where the key is still free, so an alias can never take
                 * a name that belongs to another member.
                 */
                List<KeyValuePair<string, PropertyMetadata>> aliases = new List<KeyValuePair<string, PropertyMetadata>>();
                var bf = BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static;
                foreach (PropertyInfo p in type.GetProperties(bf))
                {
                    if (p.GetIndexParameters().Length > 0) // Property is an indexer
                        continue;

                    AddMemberKeys(sd, aliases, CreatePropertyMetadata(type, p, showReadOnlyProperties), p.Name);
                }

                foreach (FieldInfo f in type.GetFields(bf).Where(f => !f.IsLiteral))
                {
                    AddMemberKeys(sd, aliases, CreateFieldMetadata(type, f, showReadOnlyProperties), f.Name);
                }

                foreach (KeyValuePair<string, PropertyMetadata> alias in aliases.Where(alias => !sd.ContainsKey(alias.Key)))
                {
                    sd.Add(alias.Key, alias.Value);
                }

                cache.Add(typename, sd);
                return sd;
            }
        }

        private PropertyMetadata CreatePropertyMetadata(Type type, PropertyInfo p, bool showReadOnlyProperties)
        {
            PropertyMetadata d = CreateMyProp(p.PropertyType, p.Name);
            d.Setter = TypeReflector.CreateSetMethod(type, p, showReadOnlyProperties);
            if (d.Setter != null)
            {
                d.CanWrite = true;
                AddTypedSetter(d, type, p, showReadOnlyProperties);
            }

            d.Getter = TypeReflector.CreateGetMethod(type, p);
            d.MemberName = DataMemberName(p);
            return d;
        }

        private PropertyMetadata CreateFieldMetadata(Type type, FieldInfo f, bool showReadOnlyProperties)
        {
            PropertyMetadata d = CreateMyProp(f.FieldType, f.Name);
            // A readonly field is restored only when read-only members are asked for, like a get-only property.
            if (!f.IsInitOnly || showReadOnlyProperties)
                d.Setter = TypeReflector.CreateSetField(type, f);
            if (d.Setter != null)
            {
                d.CanWrite = true;
                AddTypedSetter(d, type, f);
            }

            d.Getter = TypeReflector.CreateGetField(type, f);
            d.MemberName = DataMemberName(f);
            return d;
        }

        /// <summary>
        /// The [DataMember(Name = ...)] of a member, when it has a non-empty one; the last such attribute wins.
        /// </summary>
        private static string? DataMemberName(MemberInfo member)
        {
            string? name = null;
            foreach (object at in member.GetCustomAttributes(true))
            {
                if (at is DataMemberAttribute dm && !string.IsNullOrEmpty(dm.Name))
                    name = dm.Name;
            }

            return name;
        }

        private static void AddMemberKeys(
            Dictionary<string, PropertyMetadata> sd,
            List<KeyValuePair<string, PropertyMetadata>> aliases,
            PropertyMetadata d,
            string name
        )
        {
            if (d.MemberName == null)
            {
                sd.Add(name, d);
                return;
            }

            sd.Add(d.MemberName, d);
            aliases.Add(new KeyValuePair<string, PropertyMetadata>(name, d));
        }

        internal WireNameMap GetWireNameMap(Type type, string typename, bool showReadOnlyProperties)
        {
            SafeDictionary<string, WireNameMap> cache = showReadOnlyProperties ? _wirenamecacheReadOnly : _wirenamecache;
            if (cache.TryGetValue(typename, out WireNameMap? map))
                return map!;

            map = new WireNameMap(Getproperties(type, typename, showReadOnlyProperties));
            cache.Add(typename, map);
            return map;
        }

        private PropertyMetadata CreateMyProp(Type t, string name)
        {
            PropertyMetadata d = new PropertyMetadata();
            PropertyKind dType = ClassifyScalar(t);
            if (dType == PropertyKind.Unknown)
                dType = ClassifyComposite(t, d);

            if (t.IsValueType && !t.IsPrimitive && !t.IsEnum && t != typeof(decimal))
                d.IsStruct = true;

            d.IsInterface = t.IsInterface;
            d.IsClass = t.IsClass;
            d.IsValueType = t.IsValueType;
            if (t.IsGenericType)
            {
                d.IsGenericType = true;
                d.Bt = TypeReflector.Instance.GetGenericArguments(t)[0];
            }

            d.Pt = t;
            d.Name = name;
            d.ChangeType = GetChangeType(t);
            d.Type = dType;

            return d;
        }

        private static bool IsOrNullable<T>(Type t)
            where T : struct => t == typeof(T) || t == typeof(T?);

        private static PropertyKind ClassifyScalar(Type t)
        {
            if (IsOrNullable<int>(t))
                return PropertyKind.Int;
            if (IsOrNullable<long>(t))
                return PropertyKind.Long;
            if (t == typeof(string))
                return PropertyKind.String;
            if (IsOrNullable<bool>(t))
                return PropertyKind.Bool;
            if (IsOrNullable<DateTime>(t))
                return PropertyKind.DateTime;
            if (t.IsEnum)
                return PropertyKind.Enum;
            if (IsOrNullable<Guid>(t))
                return PropertyKind.Guid;
            if (IsOrNullable<sbyte>(t))
                return PropertyKind.SByte;

            return PropertyKind.Unknown;
        }

        private PropertyKind ClassifyComposite(Type t, PropertyMetadata d)
        {
            if (t == typeof(StringDictionary))
                return PropertyKind.StringDictionary;
            if (t == typeof(NameValueCollection))
                return PropertyKind.NameValue;
            if (t.IsArray)
            {
                d.Bt = t.GetElementType();
                return t == typeof(byte[]) ? PropertyKind.ByteArray : PropertyKind.Array;
            }

            if (NameContainsDictionary(t))
            {
                d.GenericTypes = TypeReflector.Instance.GetGenericArguments(t);
                return d.GenericTypes.Length > 0 && d.GenericTypes[0] == typeof(string) ? PropertyKind.StringKeyDictionary : PropertyKind.Dictionary;
            }

            if (t == typeof(Hashtable))
                return PropertyKind.Hashtable;
            if (t == typeof(DataSet))
                return PropertyKind.DataSet;
            if (t == typeof(DataTable))
                return PropertyKind.DataTable;

            return IsTypeRegistered(t) ? PropertyKind.Custom : PropertyKind.Unknown;
        }

        private static Type GetChangeType(Type conversionType)
        {
            if (conversionType.IsGenericType && conversionType.GetGenericTypeDefinition().Equals(typeof(Nullable<>)))
                return TypeReflector.Instance.GetGenericArguments(conversionType)[0];

            return conversionType;
        }

        #region [   PROPERTY GET SET   ]

        public string GetTypeAssemblyName(Type t)
        {
            string? val;
            if (_tyname.TryGetValue(t, out val))
                return val!;
            else
            {
                string s = t == typeof(DatasetSchema) ? UpstreamDatasetSchemaName : t.AssemblyQualifiedName!;
                _tyname.Add(t, s);
                return s;
            }
        }

        /*
         * The embedded DataSet/DataTable schema is a DatasetSchema object, so its $type is a library type name.
         * Upstream wrote its own; this package has another assembly name. Writing upstream's name and
         * resolving it back to this type keeps DataSet and DataTable payloads readable in both directions.
         */
        private const string UpstreamDatasetSchemaPrefix = "fastBinaryJSON.DatasetSchema,";

        private const string UpstreamDatasetSchemaName =
            "fastBinaryJSON.DatasetSchema, fastBinaryJSON, Version=1.5.0.0, Culture=neutral, PublicKeyToken=6b75a806b86095cd";

        internal Type? GetTypeFromCache(string typename, bool blacklistChecking)
        {
            Type? val;
            if (_typecache.TryGetValue(typename, out val))
                return val;
            else
            {
                // check for BLACK LIST types -> more secure when using $type
                if (blacklistChecking)
                {
                    var tn = typename.Trim();
                    if (_blacklistTypes.Any(s => tn.StartsWith(s, StringComparison.OrdinalIgnoreCase)))
                        throw new BjsonException("Black list type encountered, possible attack vector when using $type : " + typename);
                }

                Type? t = typename.StartsWith(UpstreamDatasetSchemaPrefix, StringComparison.Ordinal) ? typeof(DatasetSchema) : Type.GetType(typename);
                if (t == null)
                {
                    string? bare = WithoutCoreLibrary(typename);
                    if (bare != null)
                        t = Type.GetType(bare);
                }

                _typecache.Add(typename, t);
                return t;
            }
        }

        /*
         * A name written on .NET Core qualifies framework types with System.Private.CoreLib, which .NET
         * Framework does not have: its core library is mscorlib. Without the qualifier a framework type
         * name resolves in whichever core library is running, so a typed array written on one runtime
         * reads on the other. Only the qualifier of that one assembly is dropped, so a name that carries
         * any other assembly is resolved exactly as written.
         */
        private static readonly Regex CoreLibraryQualifier = new Regex(
            @", System\.Private\.CoreLib(, Version=[^,\]]+)?(, Culture=[^,\]]+)?(, PublicKeyToken=[^,\]]+)?",
            RegexOptions.CultureInvariant | RegexOptions.Compiled,
            TimeSpan.FromSeconds(1)
        );

        internal static string? WithoutCoreLibrary(string typename)
        {
            string bare = CoreLibraryQualifier.Replace(typename, string.Empty);
            return bare.Length == typename.Length ? null : bare;
        }

        internal object FastCreateList(Type objtype, int capacity)
        {
            try
            {
                int count = 10;
                if (capacity > 10)
                    count = capacity;
                CreateList? c;
                if (_conlistcache.TryGetValue(objtype, out c))
                {
                    if (c != null) // kludge : non capacity lists
                        return c(count);
                    else
                        return FastCreateInstance(objtype);
                }
                else
                {
                    var cinfo = objtype.GetConstructor(new[] { typeof(int) });
                    if (cinfo != null)
                    {
                        DynamicMethod dynMethod = new DynamicMethod("_fcil", objtype, new[] { typeof(int) }, true);
                        ILGenerator ilGen = dynMethod.GetILGenerator();
                        ilGen.Emit(OpCodes.Ldarg_0);
                        ilGen.Emit(OpCodes.Newobj, objtype.GetConstructor(new[] { typeof(int) })!);
                        ilGen.Emit(OpCodes.Ret);
                        c = (CreateList)dynMethod.CreateDelegate(typeof(CreateList));
                        _conlistcache.Add(objtype, c);
                        return c(count);
                    }
                    else
                    {
                        _conlistcache.Add(objtype, null); // kludge : non capacity lists
                        return FastCreateInstance(objtype);
                    }
                }
            }
            catch (Exception exc)
            {
                throw new BjsonException(
                    string.Format(
                        CultureInfo.InvariantCulture,
                        "Failed to fast create instance for type '{0}' from assembly '{1}'",
                        objtype.FullName,
                        objtype.AssemblyQualifiedName
                    ),
                    exc
                );
            }
        }

        internal object FastCreateInstance(Type objtype)
        {
            try
            {
                CreateObject? c;
                if (_constrcache.TryGetValue(objtype, out c))
                {
                    return c!();
                }
                else
                {
                    if (objtype.IsClass)
                    {
                        DynamicMethod dynMethod = new DynamicMethod("_fcic", objtype, null, true);
                        ILGenerator ilGen = dynMethod.GetILGenerator();
                        ilGen.Emit(OpCodes.Newobj, objtype.GetConstructor(Type.EmptyTypes)!);
                        ilGen.Emit(OpCodes.Ret);
                        c = (CreateObject)dynMethod.CreateDelegate(typeof(CreateObject));
                        _constrcache.Add(objtype, c);
                    }
                    else // structs
                    {
                        DynamicMethod dynMethod = new DynamicMethod("_fcis", typeof(object), null, true);
                        ILGenerator ilGen = dynMethod.GetILGenerator();
                        var lv = ilGen.DeclareLocal(objtype);
                        ilGen.Emit(OpCodes.Ldloca_S, lv);
                        ilGen.Emit(OpCodes.Initobj, objtype);
                        ilGen.Emit(OpCodes.Ldloc_0);
                        ilGen.Emit(OpCodes.Box, objtype);
                        ilGen.Emit(OpCodes.Ret);
                        c = (CreateObject)dynMethod.CreateDelegate(typeof(CreateObject));
                        _constrcache.Add(objtype, c);
                    }
                    return c();
                }
            }
            catch (Exception exc)
            {
                throw new BjsonException(
                    string.Format(
                        CultureInfo.InvariantCulture,
                        "Failed to fast create instance for type '{0}' from assembly '{1}'",
                        objtype.FullName,
                        objtype.AssemblyQualifiedName
                    ),
                    exc
                );
            }
        }

        // Writes through what CreateSetMethod writes through: the set method, or the backing field it falls back to.
        private static void AddTypedSetter(PropertyMetadata d, Type type, PropertyInfo property, bool showReadOnlyProperties)
        {
            MethodInfo? setMethod = property.GetSetMethod(showReadOnlyProperties);
            if (setMethod == null)
            {
                FieldInfo? backingField = showReadOnlyProperties ? GetGetterBackingField(property) : null;
                if (backingField != null)
                    AddTypedSetter(d, type, backingField);
                return;
            }

            if (!setMethod.IsStatic)
                BuildTypedSetter(d, type, property.PropertyType, property.DeclaringType!, setMethod, null);
        }

        private static void AddTypedSetter(PropertyMetadata d, Type type, FieldInfo field)
        {
            if (!field.IsStatic)
                BuildTypedSetter(d, type, field.FieldType, field.DeclaringType!, null, field);
        }

        /// <summary>
        /// Builds the boxing-free setter the one-step reader uses for a primitive member of a class.
        /// </summary>
        /// <remarks>
        /// The IL is the class branch of CreateSetMethod / CreateSetField with the argument typed
        /// instead of unboxed, plus - for a T? member - the Nullable constructor that unbox.any to T?
        /// runs implicitly. Struct targets are left out: their boxing setter copies the struct out of
        /// its box and boxes it again per member, so an unboxed value would save nothing there.
        /// </remarks>
        private static void BuildTypedSetter(PropertyMetadata d, Type type, Type memberType, Type declaringType, MethodInfo? setMethod, FieldInfo? field)
        {
            if (!type.IsClass)
                return;

            Type? underlying = Nullable.GetUnderlyingType(memberType);
            Type valueType = underlying ?? memberType;
            byte token = TypedToken(valueType);
            if (token == 0)
                return;

            DynamicMethod method = new DynamicMethod("_cts", typeof(void), new[] { typeof(object), valueType }, type, true);
            ILGenerator il = method.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Castclass, declaringType);
            il.Emit(OpCodes.Ldarg_1);
            if (underlying != null)
                il.Emit(OpCodes.Newobj, memberType.GetConstructor(new[] { valueType })!);
            if (setMethod != null)
                il.EmitCall(OpCodes.Callvirt, setMethod, null);
            else
                il.Emit(OpCodes.Stfld, field!);
            il.Emit(OpCodes.Ret);

            PrimitiveMemberReader.Factory factory = new PrimitiveMemberReader.Factory(method.CreateDelegate(typeof(TypedSetter<>).MakeGenericType(valueType)));
            d.PrimitiveReader = PrimitiveDispatch.Accept<PrimitiveMemberReader.Factory, PrimitiveMemberReader?>(token, ref factory);
            d.TypedToken = token;
        }

        /*
         * The token each primitive is written with, which is the one token the parser turns into
         * exactly that type. 0 for every type the one-step reader leaves to the boxing setter: sbyte
         * and enums, because ConvertValue converts them; strings and everything else, because they
         * are references and were never boxed. bool is keyed on TRUE and stands for FALSE too.
         */
        private static readonly Dictionary<Type, byte> TypedTokens = new Dictionary<Type, byte>
        {
            [typeof(int)] = Tokens.Int32,
            [typeof(long)] = Tokens.Int64,
            [typeof(bool)] = Tokens.True,
            [typeof(DateTime)] = Tokens.DateTime,
            [typeof(Guid)] = Tokens.Guid,
            [typeof(double)] = Tokens.Double,
            [typeof(float)] = Tokens.Single,
            [typeof(decimal)] = Tokens.Decimal,
            [typeof(short)] = Tokens.Int16,
            [typeof(ushort)] = Tokens.UInt16,
            [typeof(uint)] = Tokens.UInt32,
            [typeof(ulong)] = Tokens.UInt64,
            [typeof(byte)] = Tokens.Byte,
            [typeof(char)] = Tokens.Char,
            [typeof(TimeSpan)] = Tokens.TimeSpan,
            [typeof(DateTimeOffset)] = Tokens.DateTimeOffset,
        };

        internal static byte TypedToken(Type t) => TypedTokens.TryGetValue(t, out byte token) ? token : (byte)0;

        /// <summary>
        /// Builds the boxing-free getter the writer uses for a primitive member of a class.
        /// </summary>
        /// <remarks>
        /// The class branch of CreateGetMethod / CreateGetField without the box. Struct targets and
        /// static members keep the boxing getter only, as they do for the typed setters.
        /// </remarks>
        private static void BuildTypedGetter(ref Getters getter, Type type, Type memberType, Type declaringType, MethodInfo? getMethod, FieldInfo? field)
        {
            if (!type.IsClass || getMethod?.IsStatic == true || field?.IsStatic == true)
                return;

            byte token = WrittenToken(memberType);
            if (token == 0)
                return;

            DynamicMethod method = new DynamicMethod("_ctg", memberType, new[] { typeof(object) }, type, true);
            ILGenerator il = method.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Castclass, declaringType);
            if (getMethod != null)
                il.EmitCall(OpCodes.Callvirt, getMethod, null);
            else
                il.Emit(OpCodes.Ldfld, field!);
            il.Emit(OpCodes.Ret);

            getter.TypedGetter = method.CreateDelegate(typeof(TypedGetter<>).MakeGenericType(memberType));
            getter.TypedToken = token;
        }

        /*
         * The token WriteValue writes a value of exactly this type with. Every type here is matched
         * by its own branch of WriteValue's chain, ahead of the custom-type check, so a boxed value of
         * it can only take that branch. 0 for everything else: nullables (they can be null), enums,
         * strings, and DateTimeOffset, which WriteValue checks after custom types.
         */
        private static byte WrittenToken(Type t)
        {
            if (t == typeof(sbyte))
                return Tokens.SByte;
            if (t == typeof(DateTimeOffset))
                return 0;

            return TypedToken(t);
        }

        internal static GenericSetter CreateSetField(Type type, FieldInfo fieldInfo)
        {
            Type[] arguments = new Type[2];
            arguments[0] = arguments[1] = typeof(object);

            DynamicMethod dynamicSet = new DynamicMethod("_csf", typeof(object), arguments, type, true);

            ILGenerator il = dynamicSet.GetILGenerator();

            if (!type.IsClass) // structs
            {
                var lv = il.DeclareLocal(type);
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Unbox_Any, type);
                il.Emit(OpCodes.Stloc_0);
                il.Emit(OpCodes.Ldloca_S, lv);
                il.Emit(OpCodes.Ldarg_1);
                if (fieldInfo.FieldType.IsClass)
                    il.Emit(OpCodes.Castclass, fieldInfo.FieldType);
                else
                    il.Emit(OpCodes.Unbox_Any, fieldInfo.FieldType);
                il.Emit(OpCodes.Stfld, fieldInfo);
                il.Emit(OpCodes.Ldloc_0);
                il.Emit(OpCodes.Box, type);
                il.Emit(OpCodes.Ret);
            }
            else
            {
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldarg_1);
                if (fieldInfo.FieldType.IsValueType)
                    il.Emit(OpCodes.Unbox_Any, fieldInfo.FieldType);
                il.Emit(OpCodes.Stfld, fieldInfo);
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ret);
            }
            return (GenericSetter)dynamicSet.CreateDelegate(typeof(GenericSetter));
        }

        internal static FieldInfo? GetGetterBackingField(PropertyInfo autoProperty)
        {
            var getMethod = autoProperty.GetGetMethod();
            // Restrict operation to auto properties to avoid risking errors if a getter does not contain exactly one field read instruction (such as with calculated properties).
            if (!getMethod!.IsDefined(typeof(System.Runtime.CompilerServices.CompilerGeneratedAttribute), false))
                return null;

            var byteCode = getMethod.GetMethodBody()?.GetILAsByteArray() ?? Array.Empty<byte>();
            int pos = 0;
            // Find the first LdFld instruction and parse its operand to a FieldInfo object.
            while (pos < byteCode.Length)
            {
                // Read and parse the OpCode (it can be 1 or 2 bytes in size).
                byte code = byteCode[pos++];
                if (!(TryGetOpCode(code, out var opCode) || pos < byteCode.Length && TryGetOpCode((short)(code * 0x100 + byteCode[pos++]), out opCode)))
                    throw new NotSupportedException("Unknown IL code detected.");
                // If it is a LdFld, read its operand, parse it to a FieldInfo and return it.
                if (opCode == OpCodes.Ldfld && opCode.OperandType == OperandType.InlineField && pos + sizeof(int) <= byteCode.Length)
                {
                    return getMethod.Module.ResolveMember(BitConverter.ToInt32(byteCode, pos), getMethod.DeclaringType?.GetGenericArguments(), null)
                        as FieldInfo;
                }
                // Otherwise, set the current position to the start of the next instruction, if any (we need to know how much bytes are used by operands).
                pos += opCode.OperandType switch
                {
                    OperandType.InlineNone => 0,
                    OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
                    OperandType.InlineVar => 2,
                    OperandType.InlineI8 or OperandType.InlineR => 8,
                    OperandType.InlineSwitch => 4 * (BitConverter.ToInt32(byteCode, pos) + 1),
                    _ => 4,
                };
            }
            return null;
        }

        internal static GenericSetter? CreateSetMethod(Type type, PropertyInfo propertyInfo, bool showReadOnlyProperties)
        {
            MethodInfo? setMethod = propertyInfo.GetSetMethod(showReadOnlyProperties);
            if (setMethod == null)
            {
                if (!showReadOnlyProperties)
                    return null;
                // If the property has no setter and it is an auto property, try and create a setter for its backing field instead
                var fld = GetGetterBackingField(propertyInfo);
                return fld != null ? CreateSetField(type, fld) : null;
            }

            Type[] arguments = new Type[2];
            arguments[0] = arguments[1] = typeof(object);

            DynamicMethod setter = new DynamicMethod("_csm", typeof(object), arguments, true); // !setMethod.IsPublic); // fix: skipverify
            ILGenerator il = setter.GetILGenerator();

            if (!type.IsClass) // structs
            {
                var lv = il.DeclareLocal(type);
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Unbox_Any, type);
                il.Emit(OpCodes.Stloc_0);
                il.Emit(OpCodes.Ldloca_S, lv);
                il.Emit(OpCodes.Ldarg_1);
                EmitCastToMemberType(il, propertyInfo.PropertyType);
                il.EmitCall(OpCodes.Call, setMethod, null);
                il.Emit(OpCodes.Ldloc_0);
                il.Emit(OpCodes.Box, type);
            }
            else
            {
                if (!setMethod.IsStatic)
                {
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Castclass, propertyInfo.DeclaringType!);
                    il.Emit(OpCodes.Ldarg_1);
                    EmitCastToMemberType(il, propertyInfo.PropertyType);
                    il.EmitCall(OpCodes.Callvirt, setMethod, null);
                    il.Emit(OpCodes.Ldarg_0);
                }
                else
                {
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Ldarg_1);
                    EmitCastToMemberType(il, propertyInfo.PropertyType);
                    il.Emit(OpCodes.Call, setMethod);
                }
            }

            il.Emit(OpCodes.Ret);

            return (GenericSetter)setter.CreateDelegate(typeof(GenericSetter));
        }

        private static void EmitCastToMemberType(ILGenerator il, Type memberType) =>
            il.Emit(memberType.IsClass ? OpCodes.Castclass : OpCodes.Unbox_Any, memberType);

        internal static GenericGetter CreateGetField(Type type, FieldInfo fieldInfo)
        {
            DynamicMethod dynamicGet = new DynamicMethod("_cgf", typeof(object), new[] { typeof(object) }, type, true);

            ILGenerator il = dynamicGet.GetILGenerator();

            if (!type.IsClass) // structs
            {
                var lv = il.DeclareLocal(type);
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Unbox_Any, type);
                il.Emit(OpCodes.Stloc_0);
                il.Emit(OpCodes.Ldloca_S, lv);
                il.Emit(OpCodes.Ldfld, fieldInfo);
                if (fieldInfo.FieldType.IsValueType)
                    il.Emit(OpCodes.Box, fieldInfo.FieldType);
            }
            else
            {
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldfld, fieldInfo);
                if (fieldInfo.FieldType.IsValueType)
                    il.Emit(OpCodes.Box, fieldInfo.FieldType);
            }

            il.Emit(OpCodes.Ret);

            return (GenericGetter)dynamicGet.CreateDelegate(typeof(GenericGetter));
        }

        internal static GenericGetter? CreateGetMethod(Type type, PropertyInfo propertyInfo)
        {
            MethodInfo? getMethod = propertyInfo.GetGetMethod();
            if (getMethod == null)
                return null;

            DynamicMethod getter = new DynamicMethod("_cgm", typeof(object), new[] { typeof(object) }, type, true);

            ILGenerator il = getter.GetILGenerator();

            if (!type.IsClass) // structs
            {
                var lv = il.DeclareLocal(type);
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Unbox_Any, type);
                il.Emit(OpCodes.Stloc_0);
                il.Emit(OpCodes.Ldloca_S, lv);
                il.EmitCall(OpCodes.Call, getMethod, null);
                if (propertyInfo.PropertyType.IsValueType)
                    il.Emit(OpCodes.Box, propertyInfo.PropertyType);
            }
            else
            {
                if (!getMethod.IsStatic)
                {
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Castclass, propertyInfo.DeclaringType!);
                    il.EmitCall(OpCodes.Callvirt, getMethod, null);
                }
                else
                    il.Emit(OpCodes.Call, getMethod);

                if (propertyInfo.PropertyType.IsValueType)
                    il.Emit(OpCodes.Box, propertyInfo.PropertyType);
            }

            il.Emit(OpCodes.Ret);

            return (GenericGetter)getter.CreateDelegate(typeof(GenericGetter));
        }

        private static bool IsIgnored(MemberInfo member, IList<Type>? ignoreAttributes) =>
            ignoreAttributes != null && ignoreAttributes.Any(ignoreAttr => member.IsDefined(ignoreAttr, false));

        public Getters[] GetGetters(
            Type type, /*bool showReadOnlyProperties,*/
            IList<Type> ignoreAttributes
        )
        {
            Getters[]? val;
            if (_getterscache.TryGetValue(type, out val))
                return val!;

            // Built apart from the lookup: the closures below would otherwise be allocated on every call, hits included.
            val = BuildGetters(type, ignoreAttributes);
            _getterscache.Add(type, val);
            return val;
        }

        private static Getters[] BuildGetters(Type type, IList<Type> ignoreAttributes)
        {
            var bf = BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static;
            List<Getters> getters = new List<Getters>();
            foreach (PropertyInfo p in type.GetProperties(bf))
            {
                if (p.GetIndexParameters().Length > 0 || IsIgnored(p, ignoreAttributes))
                    continue;

                string? memberName = DataMemberName(p);
                GenericGetter? g = CreateGetMethod(type, p);
                if (g != null)
                {
                    Getters getter = new Getters
                    {
                        Getter = g,
                        Name = p.Name,
                        MemberName = memberName,
                        ReadOnly = !p.CanWrite,
                    };
                    BuildTypedGetter(ref getter, type, p.PropertyType, p.DeclaringType!, p.GetGetMethod(), null);
                    getters.Add(getter);
                }
            }

            foreach (FieldInfo f in type.GetFields(bf).Where(f => !IsIgnored(f, ignoreAttributes) && !f.IsLiteral))
            {
                string? memberName = DataMemberName(f);
                Getters getter = new Getters
                {
                    Getter = CreateGetField(type, f),
                    Name = f.Name,
                    MemberName = memberName,
                    ReadOnly = f.IsInitOnly,
                };
                BuildTypedGetter(ref getter, type, f.FieldType, f.DeclaringType!, null, f);
                getters.Add(getter);
            }

            return getters.ToArray();
        }
        #endregion

        internal void ResetPropertyCache()
        {
            _propertycache = new SafeDictionary<string, Dictionary<string, PropertyMetadata>>();
            _propertycacheReadOnly = new SafeDictionary<string, Dictionary<string, PropertyMetadata>>();
            _wirenamecache = new SafeDictionary<string, WireNameMap>();
            _wirenamecacheReadOnly = new SafeDictionary<string, WireNameMap>();
        }

        internal void ClearReflectionCache()
        {
            _tyname = new SafeDictionary<Type, string>(10);
            _typecache = new SafeDictionary<string, Type?>(10);
            _constrcache = new SafeDictionary<Type, CreateObject>(10);
            _getterscache = new SafeDictionary<Type, Getters[]>(10);
            _propertycache = new SafeDictionary<string, Dictionary<string, PropertyMetadata>>(10);
            _propertycacheReadOnly = new SafeDictionary<string, Dictionary<string, PropertyMetadata>>(10);
            _wirenamecache = new SafeDictionary<string, WireNameMap>(10);
            _wirenamecacheReadOnly = new SafeDictionary<string, WireNameMap>(10);
            _writeKinds = new SafeDictionary<Type, WriteKind>();
            _genericTypes = new SafeDictionary<Type, Type[]>(10);
            _genericTypeDef = new SafeDictionary<Type, Type>(10);
        }
    }
}
