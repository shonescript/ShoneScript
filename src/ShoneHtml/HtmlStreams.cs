using System.Globalization;
using ShoneJs.Runtime;
using ShoneJs.Runtime.Builtins;

namespace ShoneHtml;

internal sealed partial class HtmlScriptHost
{
    private const int MaximumStreamBytes = 4 * 1024 * 1024;
    private JsObject _readablePrototype = null!, _readerPrototype = null!, _readableControllerPrototype = null!;
    private JsObject _writablePrototype = null!, _writerPrototype = null!, _writableControllerPrototype = null!;
    private JsObject _transformPrototype = null!, _transformControllerPrototype = null!;

    private void BindStreams()
    {
        var objectPrototype = _engine.Prototype("Object");
        _readablePrototype = new JsObject { Prototype = objectPrototype };
        _readerPrototype = new JsObject { Prototype = objectPrototype };
        _readableControllerPrototype = new JsObject { Prototype = objectPrototype };
        _writablePrototype = new JsObject { Prototype = objectPrototype };
        _writerPrototype = new JsObject { Prototype = objectPrototype };
        _writableControllerPrototype = new JsObject { Prototype = objectPrototype };
        _transformPrototype = new JsObject { Prototype = objectPrototype };
        _transformControllerPrototype = new JsObject { Prototype = objectPrototype };

        Accessor(_readablePrototype, "locked", e => JsValue.From(((ReadableStreamObject)e.Data!).Locked));
        Method(_readablePrototype, "getReader", 0, (e, _) => JsValue.From(GetReader((ReadableStreamObject)e.Data!)));
        Method(_readablePrototype, "cancel", 1, (e, a) => CancelReadable((ReadableStreamObject)e.Data!, Arg(a, 0)));
        Method(_readablePrototype, "pipeTo", 1, (e, a) => PipeTo((ReadableStreamObject)e.Data!, AsWritable(Arg(a, 0))));
        Method(_readablePrototype, "pipeThrough", 1, (e, a) =>
        {
            var pair = Arg(a, 0).Data as TransformStreamObject ?? throw TypeError("Expected a TransformStream");
            _ = PipeTo((ReadableStreamObject)e.Data!, pair.Writable);
            return JsValue.From(pair.Readable);
        });
        Constructor("ReadableStream", 0, a => JsValue.From(NewReadable(Arg(a, 0))), _readablePrototype);
        Accessor(_readerPrototype, "closed", e => ((ReaderObject)e.Data!).ClosedPromise);
        Method(_readerPrototype, "read", 0, (e, _) => Read((ReaderObject)e.Data!));
        Method(_readerPrototype, "cancel", 1, (e, a) => CancelReadable(((ReaderObject)e.Data!).Stream, Arg(a, 0), fromReader: true));
        Method(_readerPrototype, "releaseLock", 0, (e, _) =>
        {
            if (!((ReaderObject)e.Data!).Release()) throw TypeError("Cannot release a reader with pending reads");
            return JsValue.Undefined;
        });
        Method(_readableControllerPrototype, "enqueue", 1, (e, a) => { ((ReadableControllerObject)e.Data!).Enqueue(Arg(a, 0)); return JsValue.Undefined; });
        Method(_readableControllerPrototype, "close", 0, (e, _) => { ((ReadableControllerObject)e.Data!).Close(); return JsValue.Undefined; });
        Method(_readableControllerPrototype, "error", 1, (e, a) => { ((ReadableControllerObject)e.Data!).Error(Arg(a, 0)); return JsValue.Undefined; });

        Accessor(_writablePrototype, "locked", e => JsValue.From(((WritableStreamObject)e.Data!).Locked));
        Method(_writablePrototype, "getWriter", 0, (e, _) => JsValue.From(GetWriter((WritableStreamObject)e.Data!)));
        Method(_writablePrototype, "abort", 1, (e, a) => AbortWritable((WritableStreamObject)e.Data!, Arg(a, 0)));
        Method(_writablePrototype, "close", 0, (e, _) => CloseWritable((WritableStreamObject)e.Data!));
        Constructor("WritableStream", 0, a => JsValue.From(NewWritable(Arg(a, 0))), _writablePrototype);
        Accessor(_writerPrototype, "closed", _ => Resolved(JsValue.Undefined));
        Accessor(_writerPrototype, "ready", _ => Resolved(JsValue.Undefined));
        Accessor(_writerPrototype, "desiredSize", e => JsValue.From((double)(((WriterObject)e.Data!).Stream.Closed ? 0 : 1)));
        Method(_writerPrototype, "write", 1, (e, a) => Write((WriterObject)e.Data!, Arg(a, 0)));
        Method(_writerPrototype, "close", 0, (e, _) => CloseWritable(((WriterObject)e.Data!).Stream));
        Method(_writerPrototype, "abort", 1, (e, a) => AbortWritable(((WriterObject)e.Data!).Stream, Arg(a, 0)));
        Method(_writerPrototype, "releaseLock", 0, (e, _) => { ((WriterObject)e.Data!).Release(); return JsValue.Undefined; });
        Method(_writableControllerPrototype, "error", 1, (e, a) => { ((WritableControllerObject)e.Data!).Error(Arg(a, 0)); return JsValue.Undefined; });

        Accessor(_transformPrototype, "readable", e => JsValue.From(((TransformStreamObject)e.Data!).Readable));
        Accessor(_transformPrototype, "writable", e => JsValue.From(((TransformStreamObject)e.Data!).Writable));
        Constructor("TransformStream", 0, a => JsValue.From(NewTransform(Arg(a, 0))), _transformPrototype);
        Method(_transformControllerPrototype, "enqueue", 1, (e, a) => { ((TransformControllerObject)e.Data!).Enqueue(Arg(a, 0)); return JsValue.Undefined; });
        Method(_transformControllerPrototype, "error", 1, (e, a) => { ((TransformControllerObject)e.Data!).Error(Arg(a, 0)); return JsValue.Undefined; });
        Method(_transformControllerPrototype, "terminate", 0, (e, _) => { ((TransformControllerObject)e.Data!).Terminate(); return JsValue.Undefined; });
    }

    private ReadableStreamObject NewReadable(JsValue sourceValue)
    {
        var source = sourceValue.Data as JsObject;
        var stream = new ReadableStreamObject { Prototype = _readablePrototype, Source = source };
        stream.Controller = new ReadableControllerObject(stream, BudgetError, ResolveReaderWaiters) { Prototype = _readableControllerPrototype };
        if (source?.Get("start").Data is JsFunction start)
        {
            var result = start.Call(sourceValue, [JsValue.From(stream.Controller)]);
            if (IsPromise(result))
            {
                stream.Started = false;
                Then(result, _ => { stream.Started = true; Pull(stream); }, error => stream.Controller.Error(error));
            }
        }
        return stream;
    }

    private WriterObject GetWriter(WritableStreamObject stream)
    {
        if (stream.Locked) throw TypeError("WritableStream is locked");
        stream.Locked = true;
        return new WriterObject(stream) { Prototype = _writerPrototype };
    }

    private ReaderObject GetReader(ReadableStreamObject stream)
    {
        if (stream.Locked) throw TypeError("ReadableStream is locked");
        stream.Locked = true;
        var closed = _engine.CreatePromise(out var resolve, out var reject);
        var reader = new ReaderObject(stream, closed, resolve, reject) { Prototype = _readerPrototype };
        stream.Reader = reader;
        if (stream.ErrorValue is { } error) reject(error);
        else if (stream.Closed) resolve(JsValue.Undefined);
        return reader;
    }

    private JsValue Read(ReaderObject reader)
    {
        if (reader.Released) throw TypeError("Reader has been released");
        if (reader.Stream.ErrorValue is { } error) return Rejected(error);
        if (reader.Stream.Queue.TryDequeue(out var chunk))
        {
            reader.Stream.QueuedBytes -= ChunkSize(chunk);
            ResolveReaderWaiters(reader.Stream);
            Pull(reader.Stream);
            return Resolved(ReadResult(chunk, false));
        }
        if (reader.Stream.Closed || reader.Stream.Canceled)
        {
            reader.ResolveClosed(JsValue.Undefined);
            return Resolved(ReadResult(JsValue.Undefined, true));
        }
        var promise = _engine.CreatePromise(out var resolve, out var reject);
        reader.Pending.Enqueue(new(resolve, reject));
        Pull(reader.Stream);
        return promise;
    }

    private void Pull(ReadableStreamObject stream)
    {
        if (!stream.Started || stream.PullPending || stream.Queue.Count != 0 || stream.Closed || stream.Canceled || stream.ErrorValue is not null ||
            stream.Source?.Get("pull").Data is not JsFunction pull) return;
        stream.PullPending = true;
        try
        {
            var result = pull.Call(JsValue.From(stream.Source), [JsValue.From(stream.Controller)]);
            if (IsPromise(result))
                Then(result, _ => { stream.PullPending = false; ResolveReaderWaiters(stream); },
                    error => { stream.PullPending = false; stream.Controller.Error(error); });
            else
            {
                stream.PullPending = false;
                ResolveReaderWaiters(stream);
            }
        }
        catch (JsException error)
        {
            stream.PullPending = false;
            stream.Controller.Error(error.Value);
        }
    }

    private void ResolveReaderWaiters(ReadableStreamObject stream)
    {
        var reader = stream.Reader;
        if (reader is null) return;
        while (reader.Pending.TryDequeue(out var pending))
        {
            if (stream.ErrorValue is { } error) { pending.Reject(error); continue; }
            if (stream.Queue.TryDequeue(out var chunk))
            {
                stream.QueuedBytes -= ChunkSize(chunk);
                pending.Resolve(ReadResult(chunk, false));
                continue;
            }
            if (stream.Closed || stream.Canceled) pending.Resolve(ReadResult(JsValue.Undefined, true));
            else { reader.Pending.Enqueue(pending); break; }
        }
        if (stream.ErrorValue is { } failure) reader.RejectClosed(failure);
        else if (stream.Closed && stream.Queue.Count == 0) reader.ResolveClosed(JsValue.Undefined);
    }

    private bool IsPromise(JsValue value) => value.Data is JsObject obj && obj.Get("then").Data is JsFunction;

    private void Then(JsValue promise, Action<JsValue> fulfilled, Action<JsValue> rejected)
    {
        if (promise.Data is not JsObject obj || obj.Get("then").Data is not JsFunction then)
        {
            fulfilled(promise);
            return;
        }
        then.Call(promise, new JsValue[]
        {
            JsValue.From(new JsFunction((_, args) => { fulfilled(Arg(args, 0)); return JsValue.Undefined; })),
            JsValue.From(new JsFunction((_, args) => { rejected(Arg(args, 0)); return JsValue.Undefined; }))
        });
    }

    private JsValue ReadResult(JsValue value, bool done)
    {
        var result = NewObject();
        result.DefineOwnProperty("value", PropertyDescriptor.Data(value, enumerable: true));
        result.DefineOwnProperty("done", PropertyDescriptor.Data(JsValue.From(done), enumerable: true));
        return JsValue.From(result);
    }

    private JsValue PipeTo(ReadableStreamObject readable, WritableStreamObject writable)
    {
        if (readable.Locked || writable.Locked) return Rejected(Error("TypeError", "A stream is locked"));
        var reader = GetReader(readable);
        var writer = GetWriter(writable);
        var completion = _engine.CreatePromise(out var resolve, out var reject);
        var finished = false;
        void Finish(bool success, JsValue reason)
        {
            if (finished) return;
            finished = true;
            reader.Release();
            writer.Release();
            if (success) resolve(reason); else reject(reason);
        }
        void Pump()
        {
            try
            {
                Then(Read(reader), result =>
                {
                    if (result.Data is not JsObject record) { Finish(false, Error("TypeError", "Invalid stream read result")); return; }
                    if (record.Get("done").ToBoolean())
                    {
                        Then(CloseWritable(writable), value => Finish(true, value), error => Finish(false, error));
                        return;
                    }
                    Then(Write(writer, record.Get("value")), _ => Pump(), error => Finish(false, error));
                }, error => Finish(false, error));
            }
            catch (JsException error) { Finish(false, error.Value); }
        }
        Pump();
        return completion;
    }

    private JsValue CancelReadable(ReadableStreamObject stream, JsValue reason, bool fromReader = false)
    {
        if (stream.Locked && !fromReader) return Rejected(Error("TypeError", "ReadableStream is locked"));
        if (stream.Closed || stream.Canceled) return Resolved(JsValue.Undefined);
        stream.Canceled = stream.Closed = true;
        stream.Queue.Clear(); stream.QueuedBytes = 0;
        ResolveReaderWaiters(stream);
        try
        {
            if (stream.Source?.Get("cancel").Data is JsFunction cancel)
            {
                var result = cancel.Call(JsValue.From(stream.Source), [reason]);
                return IsPromise(result) ? result : Resolved(JsValue.Undefined);
            }
            return Resolved(JsValue.Undefined);
        }
        catch (JsException error) { return Rejected(error.Value); }
    }

    private WritableStreamObject NewWritable(JsValue sinkValue)
    {
        var sink = sinkValue.Data as JsObject;
        var stream = new WritableStreamObject { Prototype = _writablePrototype, Sink = sink };
        stream.Controller = new WritableControllerObject(stream) { Prototype = _writableControllerPrototype };
        if (sink?.Get("start").Data is JsFunction start) start.Call(sinkValue, [JsValue.From(stream.Controller)]);
        return stream;
    }

    private JsValue Write(WriterObject writer, JsValue chunk)
    {
        var stream = writer.Stream;
        if (writer.Released || stream.Closed || stream.ErrorValue is { }) return Rejected(stream.ErrorValue ?? Error("TypeError", "WritableStream is closed"));
        try
        {
            var result = stream.Sink?.Get("write").Data is JsFunction write
                ? write.Call(JsValue.From(stream.Sink), [chunk, JsValue.From(stream.Controller)]) : JsValue.Undefined;
            if (!IsPromise(result)) return Resolved(JsValue.Undefined);
            var completion = _engine.CreatePromise(out var resolve, out var reject);
            Then(result, _ => resolve(JsValue.Undefined), error => { stream.ErrorValue = error; reject(error); });
            return completion;
        }
        catch (JsException ex) { stream.ErrorValue = ex.Value; return Rejected(ex.Value); }
    }

    private JsValue CloseWritable(WritableStreamObject stream)
    {
        if (stream.Closed) return Rejected(Error("TypeError", "WritableStream is closed"));
        try
        {
            var result = stream.Sink?.Get("close").Data is JsFunction close
                ? close.Call(JsValue.From(stream.Sink), []) : JsValue.Undefined;
            if (!IsPromise(result)) { stream.Closed = true; return Resolved(JsValue.Undefined); }
            var completion = _engine.CreatePromise(out var resolve, out var reject);
            Then(result, _ => { stream.Closed = true; resolve(JsValue.Undefined); }, error => { stream.ErrorValue = error; reject(error); });
            return completion;
        }
        catch (JsException ex) { stream.ErrorValue = ex.Value; return Rejected(ex.Value); }
    }

    private JsValue AbortWritable(WritableStreamObject stream, JsValue reason)
    {
        try
        {
            var result = stream.Sink?.Get("abort").Data is JsFunction abort
                ? abort.Call(JsValue.From(stream.Sink), [reason]) : JsValue.Undefined;
            stream.Closed = true;
            return IsPromise(result) ? result : Resolved(JsValue.Undefined);
        }
        catch (JsException error) { stream.ErrorValue = error.Value; return Rejected(error.Value); }
    }

    private TransformStreamObject NewTransform(JsValue transformerValue)
    {
        var transformer = transformerValue.Data as JsObject;
        var transform = new TransformStreamObject { Prototype = _transformPrototype };
        transform.Readable = NewReadable(JsValue.Undefined);
        transform.Writable = NewWritable(JsValue.Undefined);
        transform.TransformController = new TransformControllerObject(transform) { Prototype = _transformControllerPrototype };
        transform.Writable.Sink = new JsObject();
        var sink = transform.Writable.Sink;
        sink.DefineOwnProperty("write", PropertyDescriptor.Data(JsValue.From(new JsFunction((_, a) =>
        {
            if (transformer?.Get("transform").Data is JsFunction callback)
                return callback.Call(transformerValue, [Arg(a, 0), JsValue.From(transform.TransformController)]);
            transform.TransformController.Enqueue(Arg(a, 0));
            return JsValue.Undefined;
        }, 2))));
        sink.DefineOwnProperty("close", PropertyDescriptor.Data(JsValue.From(new JsFunction((_, _) =>
        {
            if (transformer?.Get("flush").Data is JsFunction flush)
            {
                var result = flush.Call(transformerValue, [JsValue.From(transform.TransformController)]);
                if (IsPromise(result))
                {
                    var completion = _engine.CreatePromise(out var resolve, out var reject);
                    Then(result, _ => { transform.Readable.Controller.Close(); resolve(JsValue.Undefined); },
                        error => { transform.Readable.Controller.Error(error); reject(error); });
                    return completion;
                }
            }
            transform.Readable.Controller.Close();
            return JsValue.Undefined;
        }, 0))));
        return transform;
    }

    private JsValue Resolved(JsValue value)
    {
        var promise = _engine.CreatePromise(out var resolve, out _); resolve(value); return promise;
    }
    private JsValue Rejected(JsValue value)
    {
        var promise = _engine.CreatePromise(out _, out var reject); reject(value); return promise;
    }

    private static WritableStreamObject AsWritable(JsValue value) => value.Data as WritableStreamObject ?? throw TypeError("Expected a WritableStream");
    private static int ChunkSize(JsValue chunk) => chunk.Data switch { TypedArrayBuiltins.ViewObject view => checked(view.Length * view.BytesPerElement), TypedArrayBuiltins.BufferObject buffer => buffer.ByteLength, _ => Math.Min(chunk.ToJsString().Length * 2, MaximumStreamBytes + 1) };

    private sealed class ReadableStreamObject : JsObject
    {
        public Queue<JsValue> Queue { get; } = new(); public int QueuedBytes; public bool Locked, Closed, Canceled, Started = true, PullPending; public JsValue? ErrorValue; public JsObject? Source; public ReadableControllerObject Controller = null!; public ReaderObject? Reader;
    }
    private sealed class ReadableControllerObject(ReadableStreamObject stream, Func<string, Exception> budget, Action<ReadableStreamObject> drain) : JsObject
    {
        public void Enqueue(JsValue value)
        {
            if (stream.Closed || stream.Canceled || stream.ErrorValue is not null) throw TypeError("Cannot enqueue into a closed ReadableStream");
            var size = ChunkSize(value);
            if (stream.QueuedBytes + size > MaximumStreamBytes) throw budget("ReadableStream queue limit exceeded");
            stream.Queue.Enqueue(value); stream.QueuedBytes += size; drain(stream);
        }
        public void Close()
        {
            if (stream.Closed || stream.Canceled || stream.ErrorValue is not null) throw TypeError("ReadableStream is already closed");
            stream.Closed = true; drain(stream);
        }
        public void Error(JsValue reason)
        {
            stream.ErrorValue = reason; stream.Queue.Clear(); stream.QueuedBytes = 0; drain(stream);
        }
    }
    private sealed class ReaderObject(ReadableStreamObject stream, JsValue closed, Action<JsValue> resolveClosed, Action<JsValue> rejectClosed) : JsObject
    {
        public ReadableStreamObject Stream { get; } = stream; public JsValue ClosedPromise { get; } = closed; public bool Released;
        private Action<JsValue> OnClosed { get; } = resolveClosed; private Action<JsValue> OnClosedError { get; } = rejectClosed;
        public Queue<(Action<JsValue> Resolve, Action<JsValue> Reject)> Pending { get; } = new();
        public void ResolveClosed(JsValue value) => OnClosed(value);
        public void RejectClosed(JsValue error) => OnClosedError(error);
        public bool Release() { if (Pending.Count != 0) return false; Released = true; Stream.Locked = false; Stream.Reader = null; return true; }
    }
    private sealed class WritableStreamObject : JsObject { public bool Locked, Closed; public JsValue? ErrorValue; public JsObject? Sink; public WritableControllerObject Controller = null!; }
    private sealed class WritableControllerObject(WritableStreamObject stream) : JsObject { public void Error(JsValue reason) => stream.ErrorValue = reason; }
    private sealed class WriterObject(WritableStreamObject stream) : JsObject { public WritableStreamObject Stream { get; } = stream; public bool Released; public void Release() { Released = true; Stream.Locked = false; } }
    private sealed class TransformStreamObject : JsObject { public ReadableStreamObject Readable = null!; public WritableStreamObject Writable = null!; public TransformControllerObject TransformController = null!; }
    private sealed class TransformControllerObject(TransformStreamObject stream) : JsObject
    {
        public void Enqueue(JsValue value) => stream.Readable.Controller.Enqueue(value);
        public void Error(JsValue reason) => stream.Readable.Controller.Error(reason);
        public void Terminate() => stream.Readable.Controller.Close();
    }
}
