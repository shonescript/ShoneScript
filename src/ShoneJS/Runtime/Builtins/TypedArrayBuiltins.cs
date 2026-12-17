// Copyright (c) 2026 Shone
// SPDX-License-Identifier: MIT

using System.Globalization;
using Sdcb.Arithmetic;

namespace ShoneJs.Runtime.Builtins;

public static class TypedArrayBuiltins
{
    /// <summary>Fixed-size byte storage shared by typed-array views.</summary>
    public sealed class BufferObject : JsObject
    {
        internal BufferObject(int size)
        {
            if (size < 0) throw JsException.RangeError("ArrayBuffer byte length limit exceeded");
            Interpreter.ChargeNativeWork((size + 15L) / 16);
            if (size > 64 * 1024 * 1024) throw JsException.RangeError("ArrayBuffer byte length limit exceeded");
            Bytes = new byte[size];
        }
        internal byte[] Bytes { get; }
        public int ByteLength => Bytes.Length;
        public override PropertyDescriptor? GetOwnProperty(string key) => key == "byteLength"
            ? PropertyDescriptor.Data(JsValue.From((double)ByteLength))
            : base.GetOwnProperty(key);
    }

    /// <summary>A fixed-length typed view; subarrays share the underlying buffer.</summary>
    public sealed class ViewObject : JsObject
    {
        internal ViewObject(BufferObject buffer, int length, Kind kind, JsObject? prototype, int byteOffset = 0)
        {
            Buffer = buffer; Length = length; ElementKind = kind; ByteOffset = byteOffset; Prototype = prototype;
        }
        public BufferObject Buffer { get; }
        public int Length { get; }
        public int ByteOffset { get; }
        public Kind ElementKind { get; }
        public int BytesPerElement => Size(ElementKind);

        /// <summary>Returns the mutable byte window of a clamped byte view for native interop.</summary>
        public Span<byte> GetClampedBytes() => ElementKind == Kind.Uint8Clamped
            ? Buffer.Bytes.AsSpan(ByteOffset, Length)
            : throw new InvalidOperationException("Expected a clamped byte view");

        public override PropertyDescriptor? GetOwnProperty(string key)
        {
            if (key == "length") return PropertyDescriptor.Data(JsValue.From((double)Length));
            if (key == "byteLength") return PropertyDescriptor.Data(JsValue.From((double)(Length * BytesPerElement)));
            if (key == "byteOffset") return PropertyDescriptor.Data(JsValue.From((double)ByteOffset));
            if (key == "buffer") return PropertyDescriptor.Data(JsValue.From(Buffer));
            if (TryIndex(key, out var i) && i < Length) return PropertyDescriptor.Data(Read(i), enumerable: true);
            return base.GetOwnProperty(key);
        }
        public override bool Set(string key, JsValue value, JsValue receiver)
        {
            if (TryIndex(key, out var i)) { if (i < Length) Write(i, value); return true; }
            return base.Set(key, value, receiver);
        }
        public override bool DefineOwnProperty(string key, PropertyDescriptor descriptor)
        {
            if (TryIndex(key, out var i)) { if (i >= Length || descriptor.IsAccessorDescriptor) return false; if (descriptor.Value is { } v) Write(i, v); return true; }
            if (key is "length" or "byteLength" or "byteOffset" or "buffer") return false;
            return base.DefineOwnProperty(key, descriptor);
        }
        // Integer element reads are converted to JS Number; BigInt views retain BigInt values.
        internal JsValue Read(int index)
        {
            var offset = ByteOffset + index * BytesPerElement;
            var span = Buffer.Bytes.AsSpan(offset, BytesPerElement);
            return ElementKind switch
            {
                Kind.Int8 => JsValue.From((double)(sbyte)span[0]), Kind.Uint8 or Kind.Uint8Clamped => JsValue.From((double)span[0]),
                Kind.Int16 => JsValue.From((double)BitConverter.ToInt16(span)), Kind.Uint16 => JsValue.From((double)BitConverter.ToUInt16(span)),
                Kind.Int32 => JsValue.From((double)BitConverter.ToInt32(span)), Kind.Uint32 => JsValue.From((double)BitConverter.ToUInt32(span)),
                Kind.Float32 => JsValue.From((double)BitConverter.ToSingle(span)), Kind.Float64 => JsValue.From(BitConverter.ToDouble(span)),
                Kind.BigInt64 => JsValue.From(new BigInt(BitConverter.ToInt64(span))),
                Kind.BigUint64 => JsValue.From(new BigInt(BitConverter.ToUInt64(span))),
                _ => throw new InvalidOperationException("Unknown typed array element kind")
            };
        }
        // Writes apply the element kind's conversion, wrapping integer values or clamping Uint8Clamped.
        internal void Write(int index, JsValue value)
        {
            var offset = ByteOffset + index * BytesPerElement;
            var span = Buffer.Bytes.AsSpan(offset, BytesPerElement);
            value = AbstractOperations.ToPrimitive(value);
            if (ElementKind is Kind.BigInt64 or Kind.BigUint64)
            {
                var integer = value.Type switch
                {
                    JsType.BigInt => (BigInt)value.Data!,
                    JsType.Boolean => value.ToBoolean() ? BigInt.One : BigInt.Zero,
                    JsType.String when AbstractOperations.TryParseBigInt((string)value.Data!, out var parsed) => parsed,
                    JsType.String => throw new JsException(JsValue.From(new JsError("SyntaxError", "Invalid BigInt string"))),
                    _ => throw JsException.TypeError("Cannot convert typed array element to BigInt")
                };
                BitConverter.TryWriteBytes(span, (ulong)(integer & new BigInt(ulong.MaxValue)));
                return;
            }
            var n = value.ToNumber();
            switch (ElementKind)
            {
                case Kind.Int8 or Kind.Uint8: span[0] = (byte)WrapInteger(n, 8); break;
                case Kind.Uint8Clamped: span[0] = (byte)Math.Clamp(double.IsNaN(n) ? 0 : Math.Round(n, MidpointRounding.ToEven), 0, 255); break;
                case Kind.Int16 or Kind.Uint16: BitConverter.TryWriteBytes(span, (ushort)WrapInteger(n, 16)); break;
                case Kind.Int32 or Kind.Uint32: BitConverter.TryWriteBytes(span, WrapInteger(n, 32)); break;
                case Kind.Float32: BitConverter.TryWriteBytes(span, (float)n); break;
                case Kind.Float64: BitConverter.TryWriteBytes(span, n); break;
            }
        }
    }

    public enum Kind { Int8, Uint8, Uint8Clamped, Int16, Uint16, Int32, Uint32, Float32, Float64, BigInt64, BigUint64 }
    private static int Size(Kind kind) => kind switch { Kind.Int8 or Kind.Uint8 or Kind.Uint8Clamped => 1, Kind.Int16 or Kind.Uint16 => 2, Kind.Int32 or Kind.Uint32 or Kind.Float32 => 4, _ => 8 };

    /// <summary>Creates zero-initialized clamped byte storage for a native host object.</summary>
    public static ViewObject CreateClampedBytes(int length, JsObject viewPrototype, JsObject bufferPrototype)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        var buffer = new BufferObject(length) { Prototype = bufferPrototype };
        return new ViewObject(buffer, length, Kind.Uint8Clamped, viewPrototype);
    }

    /// <summary>Creates a Uint8Array view containing a copy of host-provided bytes.</summary>
    public static ViewObject CreateBytes(byte[] bytes, JsObject viewPrototype, JsObject bufferPrototype)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        var buffer = new BufferObject(bytes.Length) { Prototype = bufferPrototype };
        bytes.CopyTo(buffer.Bytes, 0);
        return new ViewObject(buffer, bytes.Length, Kind.Uint8, viewPrototype);
    }

    /// <summary>Copies the addressed bytes from an ArrayBuffer or byte typed-array view.</summary>
    public static byte[] CopyBytes(JsValue value, int maximumLength = int.MaxValue)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maximumLength);
        if (value.Data is BufferObject buffer)
        {
            if (buffer.ByteLength > maximumLength) throw JsException.RangeError("Byte input exceeds the configured limit");
            return (byte[])buffer.Bytes.Clone();
        }
        if (value.Data is ViewObject view && view.ElementKind is Kind.Uint8 or Kind.Uint8Clamped)
        {
            if (view.Length > maximumLength) throw JsException.RangeError("Byte input exceeds the configured limit");
            return view.Buffer.Bytes.AsSpan(view.ByteOffset, view.Length).ToArray();
        }
        throw JsException.TypeError("Expected an ArrayBuffer or byte typed-array view");
    }

    public sealed class DataViewObject : JsObject
    {
        public DataViewObject(BufferObject buffer, int byteOffset, int byteLength, JsObject prototype)
        {
            Buffer = buffer; ByteOffset = byteOffset; ByteLength = byteLength; Prototype = prototype;
        }
        public BufferObject Buffer { get; }
        public int ByteOffset { get; }
        public int ByteLength { get; }
        public override PropertyDescriptor? GetOwnProperty(string key) => key switch
        {
            "buffer" => PropertyDescriptor.Data(JsValue.From(Buffer)),
            "byteOffset" => PropertyDescriptor.Data(JsValue.From((double)ByteOffset)),
            "byteLength" => PropertyDescriptor.Data(JsValue.From((double)ByteLength)),
            _ => base.GetOwnProperty(key)
        };
    }

    public static JsObject Install(Action<string, JsValue> setGlobal, JsObject objectPrototype) =>
        Install(setGlobal, objectPrototype, null);

    internal static JsObject Install(Action<string, JsValue> setGlobal, JsObject objectPrototype, Func<JsValue[], JsValue>? arrayFrom)
    {
        var prototypes = new Dictionary<Kind, JsObject>();
        var bufferPrototype = new JsObject { Prototype = objectPrototype };
        var common = new JsObject { Prototype = objectPrototype };
        Define(common, "at", 1, (self, a) => { var v = RequireView(self); var i = (int)Integer(Arg(a, 0)); if (i < 0) i += v.Length; return (uint)i < (uint)v.Length ? v.Read(i) : JsValue.Undefined; });
        Define(common, "set", 1, (self, a) => { var v = RequireView(self); if (Arg(a, 0).Data is not JsObject source) throw JsException.TypeError("Source must be array-like"); var offset = Math.Max(0, (int)Integer(Arg(a, 1))); var count = (int)Math.Clamp(Integer(source.Get("length")), 0, int.MaxValue); if (offset + count > v.Length) throw JsException.RangeError("Source is too large"); var copy = Enumerable.Range(0, count).Select(i => source.Get(i.ToString(CultureInfo.InvariantCulture))).ToArray(); for (var i = 0; i < count; i++) v.Write(offset + i, copy[i]); return JsValue.Undefined; });
        Define(common, "slice", 2, (self, a) => { var v = RequireView(self); var (start, end) = Bounds(v.Length, a); var result = NewView(v.ElementKind, end - start, prototypes[v.ElementKind]); for (var i = start; i < end; i++) result.Write(i - start, v.Read(i)); return JsValue.From(result); });
        Define(common, "subarray", 2, (self, a) => { var v = RequireView(self); var (start, end) = Bounds(v.Length, a); var result = new ViewObject(v.Buffer, end - start, v.ElementKind, prototypes[v.ElementKind], v.ByteOffset + start * v.BytesPerElement); return JsValue.From(result); });
        Define(common, "fill", 1, (self,a) => { var v=RequireView(self); var (s,e)=Bounds(v.Length,[Arg(a,1),Arg(a,2)]); for(var i=s;i<e;i++) v.Write(i,Arg(a,0)); return JsValue.From(v); });
        Define(common, "copyWithin", 2, (self,a) => { var v=RequireView(self); var target=Index(Arg(a,0),v.Length); var start=Index(Arg(a,1),v.Length); var end=a.Length<3?v.Length:Index(Arg(a,2),v.Length); var count=Math.Min(Math.Max(end-start,0),v.Length-target); var temp=Enumerable.Range(0,count).Select(i=>v.Read(start+i)).ToArray(); for(var i=0;i<count;i++)v.Write(target+i,temp[i]); return JsValue.From(v); });
        Define(common, "includes", 1, (self,a) => { var v=RequireView(self); var start=Math.Max(0,Index(Arg(a,1),v.Length)); for(var i=start;i<v.Length;i++) if(SameValueZero(v.Read(i),Arg(a,0)))return JsValue.From(true); return JsValue.From(false); });
        Define(common, "indexOf", 1, (self,a) => { var v=RequireView(self); for(var i=Math.Max(0,Index(Arg(a,1),v.Length));i<v.Length;i++)if(AbstractOperations.StrictEqual(v.Read(i),Arg(a,0)))return JsValue.From((double)i);return JsValue.From(-1d); });
        Define(common, "join", 1, (self,a) => { var v=RequireView(self); var sep=Arg(a,0).Type==JsType.Undefined?",":Arg(a,0).ToJsString(); return JsValue.From(string.Join(sep,Enumerable.Range(0,v.Length).Select(i=>v.Read(i).ToJsString()))); });
        Define(common, "forEach", 1, (self,a)=>Iterate(self,a,"forEach")); Define(common,"map",1,(self,a)=>Iterate(self,a,"map")); Define(common,"filter",1,(self,a)=>Iterate(self,a,"filter")); Define(common,"every",1,(self,a)=>Iterate(self,a,"every")); Define(common,"some",1,(self,a)=>Iterate(self,a,"some")); Define(common,"find",1,(self,a)=>Iterate(self,a,"find")); Define(common,"findIndex",1,(self,a)=>Iterate(self,a,"findIndex"));
        Define(common, "findLast", 1, (self, args) => FindLast(self, args, returnIndex: false));
        Define(common, "findLastIndex", 1, (self, args) => FindLast(self, args, returnIndex: true));
        Define(common, "reverse", 0, (self, _) => { var v = RequireView(self); for (var i = 0; i < v.Length / 2; i++) { var j = v.Length - i - 1; var x = v.Read(i); v.Write(i, v.Read(j)); v.Write(j, x); } return JsValue.From(v); });
        Define(common, "toReversed", 0, (self, _) => { var v = RequireView(self); var r = NewView(v.ElementKind, v.Length, prototypes[v.ElementKind]); for (var i = 0; i < v.Length; i++) r.Write(i, v.Read(v.Length-i-1)); return JsValue.From(r); });
        Define(common, "toSorted", 1, (self,a)=>{var v=RequireView(self);var r=NewView(v.ElementKind,v.Length,prototypes[v.ElementKind]);for(var i=0;i<v.Length;i++)r.Write(i,v.Read(i));Sort(r,Arg(a,0));return JsValue.From(r);});
        Define(common, "sort", 1, (self,a)=>{var v=RequireView(self);Sort(v,Arg(a,0));return JsValue.From(v);});
        Define(common, "with", 2, (self, a) => { var v = RequireView(self); var i = (int)Integer(Arg(a, 0)); if (i < 0) i += v.Length; if ((uint)i >= (uint)v.Length) throw JsException.RangeError("Invalid typed array index"); var r = NewView(v.ElementKind, v.Length, prototypes[v.ElementKind]); for (var j=0;j<v.Length;j++) r.Write(j,j==i?Arg(a,1):v.Read(j)); return JsValue.From(r); });
        var dataViewPrototype = new JsObject { Prototype = objectPrototype };
        JsValue CreateDataView(JsValue[] args)
        {
            if (Arg(args, 0).Data is not BufferObject buffer) throw JsException.TypeError("DataView requires an ArrayBuffer");
            var offset = ToIndex(Arg(args, 1));
            if (offset > buffer.ByteLength) throw JsException.RangeError("DataView constructor is outside the buffer bounds");
            var length = Arg(args, 2).Type == JsType.Undefined ? buffer.ByteLength - offset : ToIndex(Arg(args, 2));
            if (offset > buffer.ByteLength || length > buffer.ByteLength - offset) throw JsException.RangeError("DataView constructor is outside the buffer bounds");
            return JsValue.From(new DataViewObject(buffer, offset, length, dataViewPrototype));
        }
        var dataViewCtor = new JsFunction(CreateDataView, 1) { Prototype = objectPrototype, NativeConstruct = CreateDataView };
        dataViewCtor.DefineOwnProperty("prototype", PropertyDescriptor.Data(JsValue.From(dataViewPrototype)));
        dataViewPrototype.DefineOwnProperty("constructor", PropertyDescriptor.Data(JsValue.From(dataViewCtor), writable: true, configurable: true));
        foreach (var (method, size, kind, write) in DataViewMethods())
        {
            Define(dataViewPrototype, method, write ? 3 : 2, (self, args) =>
            {
                var view = self.Data as DataViewObject ?? throw JsException.TypeError("DataView method called on incompatible receiver");
                var offset = ToIndex(Arg(args, 0));
                if (offset > view.ByteLength - size) throw JsException.RangeError("DataView access is outside the buffer bounds");
                var little = size == 1 || (write ? Arg(args, 2) : Arg(args, 1)).ToBoolean();
                var span = view.Buffer.Bytes.AsSpan(view.ByteOffset + offset, size);
                if (!write) return ReadDataView(span, kind, little);
                WriteDataView(span, kind, little, Arg(args, 1));
                return JsValue.Undefined;
            });
        }
        setGlobal("DataView", JsValue.From(dataViewCtor));
        Define(bufferPrototype, "resize", 1, (_, _) => throw JsException.TypeError("Resizable ArrayBuffer is not available"));
        Define(bufferPrototype, "transfer", 1, (_, _) => throw JsException.TypeError("ArrayBuffer transfer is not available"));
        JsValue CreateBuffer(JsValue[] args) { var n = Integer(Arg(args, 0)); if (!double.IsFinite(n) || n < 0 || n > int.MaxValue) throw JsException.RangeError("Invalid ArrayBuffer length"); return JsValue.From(new BufferObject((int)n) { Prototype = bufferPrototype }); }
        var bufferCtor = new JsFunction(CreateBuffer, 1) { Prototype = objectPrototype, NativeConstruct = CreateBuffer };
        bufferCtor.DefineOwnProperty("prototype", PropertyDescriptor.Data(JsValue.From(bufferPrototype)));
        Define(bufferCtor, "isView", 1, (_, args) => JsValue.From(Arg(args, 0).Data is ViewObject or DataViewObject));
        bufferPrototype.DefineOwnProperty("constructor", PropertyDescriptor.Data(JsValue.From(bufferCtor), writable: true, configurable: true));
        setGlobal("ArrayBuffer", JsValue.From(bufferCtor));
        foreach (Kind kind in Enum.GetValues<Kind>())
        {
            var prototype = new JsObject { Prototype = common }; prototypes[kind] = prototype;
            var captured = kind; var name = captured.ToString() switch { "Uint8" => "Uint8Array", "Uint8Clamped" => "Uint8ClampedArray", "Uint16" => "Uint16Array", "Uint32" => "Uint32Array", "Float32" => "Float32Array", "Float64" => "Float64Array", _ => captured + "Array" };
            JsValue Construct(JsValue[] args)
            {
                var input = Arg(args, 0);
                if (input.Data is BufferObject buffer)
                {
                    var offset = ToIndex(Arg(args, 1));
                    var size = Size(captured);
                    var hasLength = Arg(args, 2).Type != JsType.Undefined;
                    if (offset % size != 0 || offset > buffer.ByteLength || !hasLength && buffer.ByteLength % size != 0)
                        throw JsException.RangeError("Invalid typed array byte offset or length");
                    var remaining = buffer.ByteLength - offset;
                    var length = hasLength ? ToIndex(args[2]) : remaining / size;
                    if ((long)length * size > remaining) throw JsException.RangeError("Typed array view is outside the buffer bounds");
                    return JsValue.From(new ViewObject(buffer, length, captured, prototype, offset));
                }
                var source = input.ObjectValue;
                if (source is not null and not (JsArray or ViewObject) && arrayFrom is not null)
                    source = arrayFrom([input]).ObjectValue;
                var count = ToIndex(source?.Get("length") ?? input);
                var view = NewView(captured, count, prototype);
                if (source is not null)
                {
                    Interpreter.ChargeNativeWork(count);
                    for (var i = 0; i < count; i++) view.Write(i, source.Get(i.ToString(CultureInfo.InvariantCulture)));
                }
                return JsValue.From(view);
            }
            var ctor = new JsFunction(Construct, 1) { Prototype = objectPrototype, NativeConstruct = Construct };
            ctor.DefineOwnProperty("name", PropertyDescriptor.Data(JsValue.From(name), configurable: true));
            ctor.DefineOwnProperty("prototype", PropertyDescriptor.Data(JsValue.From(prototype)));
            prototype.DefineOwnProperty("constructor", PropertyDescriptor.Data(JsValue.From(ctor), writable: true, configurable: true));
            var bytesPerElement = PropertyDescriptor.Data(JsValue.From((double)Size(captured)));
            ctor.DefineOwnProperty("BYTES_PER_ELEMENT", bytesPerElement);
            prototype.DefineOwnProperty("BYTES_PER_ELEMENT", bytesPerElement);
            if (arrayFrom is not null) Define(ctor, "from", 1, (_, args) => Construct([arrayFrom(args)]));
            Define(ctor, "of", 0, (_, args) =>
            {
                var view = NewView(captured, args.Length, prototype);
                for (var i = 0; i < args.Length; i++) view.Write(i, args[i]);
                return JsValue.From(view);
            });
            if (name == "Uint8Array") Define(ctor, "fromBase64", 1, (_, _) => throw JsException.TypeError("Base64 conversion is not available"));
            setGlobal(name, JsValue.From(ctor));
        }
        return common;

        ViewObject NewView(Kind kind, int length, JsObject proto)
        {
            var bytes = (long)length * Size(kind);
            if (bytes > int.MaxValue) throw JsException.RangeError("Invalid typed array length");
            return new(new BufferObject((int)bytes) { Prototype = bufferPrototype }, length, kind, proto);
        }
    }

    private static IEnumerable<(string Name, int Size, Kind Kind, bool Write)> DataViewMethods()
    {
        foreach (var (suffix, kind, size) in new[]
        {
            ("Int8", Kind.Int8, 1), ("Uint8", Kind.Uint8, 1), ("Int16", Kind.Int16, 2), ("Uint16", Kind.Uint16, 2),
            ("Int32", Kind.Int32, 4), ("Uint32", Kind.Uint32, 4), ("Float32", Kind.Float32, 4), ("Float64", Kind.Float64, 8),
            ("BigInt64", Kind.BigInt64, 8), ("BigUint64", Kind.BigUint64, 8)
        })
        {
            yield return ("get" + suffix, size, kind, false);
            yield return ("set" + suffix, size, kind, true);
        }
    }

    private static JsValue ReadDataView(Span<byte> bytes, Kind kind, bool littleEndian)
    {
        Span<byte> native = stackalloc byte[8];
        bytes.CopyTo(native);
        if (littleEndian != BitConverter.IsLittleEndian) native[..bytes.Length].Reverse();
        return kind switch
        {
            Kind.Int8 => JsValue.From((double)(sbyte)native[0]), Kind.Uint8 => JsValue.From((double)native[0]),
            Kind.Int16 => JsValue.From((double)BitConverter.ToInt16(native)), Kind.Uint16 => JsValue.From((double)BitConverter.ToUInt16(native)),
            Kind.Int32 => JsValue.From((double)BitConverter.ToInt32(native)), Kind.Uint32 => JsValue.From((double)BitConverter.ToUInt32(native)),
            Kind.Float32 => JsValue.From((double)BitConverter.ToSingle(native)), Kind.Float64 => JsValue.From(BitConverter.ToDouble(native)),
            Kind.BigInt64 => JsValue.From(new BigInt(BitConverter.ToInt64(native))), Kind.BigUint64 => JsValue.From(new BigInt(BitConverter.ToUInt64(native))),
            _ => throw new InvalidOperationException()
        };
    }

    private static void WriteDataView(Span<byte> bytes, Kind kind, bool littleEndian, JsValue value)
    {
        Span<byte> native = stackalloc byte[8];
        if (kind is Kind.BigInt64 or Kind.BigUint64)
        {
            value = AbstractOperations.ToPrimitive(value);
            var integer = value.Type switch
            {
                JsType.BigInt => (BigInt)value.Data!,
                JsType.Boolean => value.ToBoolean() ? BigInt.One : BigInt.Zero,
                JsType.String when AbstractOperations.TryParseBigInt((string)value.Data!, out var parsed) => parsed,
                JsType.String => throw new JsException(JsValue.From(new JsError("SyntaxError", "Invalid BigInt string"))),
                _ => throw JsException.TypeError("Cannot convert DataView value to BigInt")
            };
            BitConverter.TryWriteBytes(native, (ulong)(integer & new BigInt(ulong.MaxValue)));
        }
        var number = kind is Kind.BigInt64 or Kind.BigUint64 ? 0 : value.ToNumber();
        switch (kind)
        {
            case Kind.Int8: native[0] = (byte)WrapInteger(number, 8); break;
            case Kind.Uint8: native[0] = (byte)WrapInteger(number, 8); break;
            case Kind.Int16: BitConverter.TryWriteBytes(native, (short)WrapInteger(number, 16)); break;
            case Kind.Uint16: BitConverter.TryWriteBytes(native, (ushort)WrapInteger(number, 16)); break;
            case Kind.Int32: BitConverter.TryWriteBytes(native, unchecked((int)WrapInteger(number, 32))); break;
            case Kind.Uint32: BitConverter.TryWriteBytes(native, WrapInteger(number, 32)); break;
            case Kind.Float32: BitConverter.TryWriteBytes(native, (float)number); break;
            case Kind.Float64: BitConverter.TryWriteBytes(native, number); break;
        }
        if (littleEndian != BitConverter.IsLittleEndian) native[..bytes.Length].Reverse();
        native[..bytes.Length].CopyTo(bytes);
    }

    private static int ToIndex(JsValue value)
    {
        var number = Math.Truncate(AbstractOperations.ToPrimitive(value).ToNumber());
        if (double.IsNaN(number)) return 0;
        if (!double.IsFinite(number) || number < 0 || number > int.MaxValue)
            throw JsException.RangeError("Index is outside the supported range");
        return (int)number;
    }

    private static JsValue Iterate(JsValue receiver, JsValue[] args, string operation)
    {
        var v=RequireView(receiver); var callback=Arg(args,0).Data as JsFunction ?? throw JsException.TypeError("Callback must be callable"); var output=new List<JsValue>();
        for(var i=0;i<v.Length;i++){var x=v.Read(i);var r=callback.Call(Arg(args,1),[x,JsValue.From((double)i),receiver]); if(operation=="map") output.Add(r); if(operation=="filter"&&r.ToBoolean())output.Add(x); if(operation=="every"&&!r.ToBoolean())return JsValue.From(false);if(operation=="some"&&r.ToBoolean())return JsValue.From(true);if(operation=="find"&&r.ToBoolean())return x;if(operation=="findIndex"&&r.ToBoolean())return JsValue.From((double)i);}
        if(operation=="every")return JsValue.From(true);if(operation=="some")return JsValue.From(false);if(operation=="findIndex")return JsValue.From(-1d);if(operation is "find" or "forEach")return JsValue.Undefined;
        var kind=v.ElementKind;var b=new BufferObject(output.Count*Size(kind));var result=new ViewObject(b,output.Count,kind,v.Prototype);for(var i=0;i<output.Count;i++)result.Write(i,output[i]);return JsValue.From(result);
    }
    private static JsValue FindLast(JsValue receiver, JsValue[] args, bool returnIndex)
    {
        var view = RequireView(receiver);
        if (Arg(args, 0).Data is not JsFunction callback)
            throw JsException.TypeError("Callback must be callable");
        for (var i = view.Length - 1; i >= 0; i--)
        {
            var value = view.Read(i);
            var index = JsValue.From((double)i);
            if (callback.Call(Arg(args, 1), [value, index, receiver]).ToBoolean())
                return returnIndex ? index : value;
        }
        return returnIndex ? JsValue.From(-1d) : JsValue.Undefined;
    }

    private static void Sort(ViewObject view, JsValue comparator)
    {
        var callback = comparator.Data as JsFunction;
        if (callback is null && comparator.Type != JsType.Undefined)
            throw JsException.TypeError("Comparator must be callable");

        Interpreter.ChargeNativeWork(view.Length);
        var values = Enumerable.Range(0, view.Length).Select(view.Read).ToArray();
        var scratch = new JsValue[values.Length];
        MergeSort(0, values.Length);
        for (var i = 0; i < values.Length; i++) view.Write(i, values[i]);

        void MergeSort(int start, int end)
        {
            if (end - start < 2) return;
            var middle = start + (end - start) / 2;
            MergeSort(start, middle);
            MergeSort(middle, end);
            var left = start;
            var right = middle;
            for (var i = start; i < end; i++)
            {
                Interpreter.ChargeNativeWork();
                scratch[i] = right == end || (left < middle && Compare(values[left], values[right]) <= 0)
                    ? values[left++] : values[right++];
            }
            Array.Copy(scratch, start, values, start, end - start);
        }

        int Compare(JsValue x, JsValue y)
        {
            if (callback is not null)
            {
                var order = AbstractOperations.ToPrimitive(callback.Call(JsValue.Undefined, [x, y])).ToNumber();
                return order < 0 ? -1 : order > 0 ? 1 : 0;
            }
            if (x.Data is BigInt leftInteger && y.Data is BigInt rightInteger)
                return leftInteger.CompareTo(rightInteger);
            var a = x.ToNumber();
            var b = y.ToNumber();
            if (double.IsNaN(a)) return double.IsNaN(b) ? 0 : 1;
            if (double.IsNaN(b)) return -1;
            if (a == 0 && b == 0) return BitConverter.DoubleToInt64Bits(a).CompareTo(BitConverter.DoubleToInt64Bits(b));
            return a.CompareTo(b);
        }
    }
    private static int Index(JsValue value,int length){var n=Integer(value);return (int)Math.Clamp(n<0?length+n:n,0,length);}
    private static bool SameValueZero(JsValue x,JsValue y)=>AbstractOperations.StrictEqual(x,y)||(x.Type==JsType.Number&&y.Type==JsType.Number&&double.IsNaN(x.ToNumber())&&double.IsNaN(y.ToNumber()));
    private static bool TryIndex(string key, out int index) => int.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out index) && index >= 0 && index.ToString(CultureInfo.InvariantCulture) == key;
    private static void Define(JsObject target,string name,int arity,Func<JsValue,JsValue[],JsValue> call) { target.DefineOwnProperty(name,PropertyDescriptor.Data(JsValue.From(new JsFunction(call,arity)),writable:true,configurable:true)); }
    private static JsValue Arg(JsValue[] a,int i)=>i<a.Length?a[i]:JsValue.Undefined;
    private static ViewObject RequireView(JsValue v)=>v.Data as ViewObject??throw JsException.TypeError("TypedArray method called on incompatible receiver");
    private static double Integer(double n)=>double.IsNaN(n)||n==0?0:Math.Truncate(n);
    private static double Integer(JsValue v)=>Integer(v.ToNumber());
    private static uint WrapInteger(double value, int bits)
    {
        if (!double.IsFinite(value)) return 0;
        double modulus = 1UL << bits;
        var remainder = Math.Truncate(value) % modulus;
        return (uint)(remainder < 0 ? remainder + modulus : remainder);
    }
    private static (int Start,int End) Bounds(int length,JsValue[] a) { var s=(int)Integer(Arg(a,0)); var e=Arg(a,1).Type==JsType.Undefined?length:(int)Integer(Arg(a,1)); return (Math.Clamp(s<0?length+s:s,0,length),Math.Clamp(e<0?length+e:e,0,length)); }
}