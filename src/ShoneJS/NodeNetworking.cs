// Copyright (c) 2026 Shone
// SPDX-License-Identifier: MIT

using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using ShoneJs.Runtime;

namespace ShoneJs;

/// <summary>Managed implementations of the commonly used Node net/http modules.</summary>
internal static class NodeNetworking
{
    private static readonly HttpClient Http = new();

    internal static JsValue Require(JsEngine engine, string name, TextWriter output, TextWriter error)
    {
        return name switch
        {
            "net" => JsValue.From(CreateNetModule(engine, output, error)),
            "http" => JsValue.From(CreateHttpModule(engine, output, error, secure: false)),
            "https" => JsValue.From(CreateHttpModule(engine, output, error, secure: true)),
            _ => throw new JsException(JsValue.From(new JsError("Error", $"Cannot find module '{name}'")))
        };
    }

    private static JsObject CreateNetModule(JsEngine engine, TextWriter output, TextWriter error)
    {
        var module = new JsObject();
        module.DefineOwnProperty("createConnection", PropertyDescriptor.Data(JsValue.From(new JsFunction((receiver, args) =>
        {
            var (port, host, callback) = ParseConnectionArgs(args);
            var socket = new NodeSocket(engine, output, error);
            if (callback is not null) socket.On("connect", callback);
            socket.ConnectAsync(host, port).GetAwaiter().GetResult();
            return JsValue.From(socket.Object);
        })), writable: true, configurable: true));
        module.DefineOwnProperty("connect", PropertyDescriptor.Data(module.GetOwnProperty("createConnection")!.Value!.Value));
        module.DefineOwnProperty("Socket", PropertyDescriptor.Data(JsValue.From(new JsFunction(_ => JsValue.From(new NodeSocket(engine, output, error).Object))), writable: true, configurable: true));
        return module;
    }

    private static JsObject CreateHttpModule(JsEngine engine, TextWriter output, TextWriter error, bool secure)
    {
        var module = new JsObject();
        module.DefineOwnProperty("get", PropertyDescriptor.Data(JsValue.From(new JsFunction((_, args) =>
        {
            var request = NodeHttpRequest.Create(engine, output, error, secure, args, get: true);
            request.Start();
            return JsValue.From(request.Object);
        })), writable: true, configurable: true));
        module.DefineOwnProperty("request", PropertyDescriptor.Data(JsValue.From(new JsFunction((_, args) =>
        {
            var request = NodeHttpRequest.Create(engine, output, error, secure, args, get: false);
            return JsValue.From(request.Object);
        })), writable: true, configurable: true));
        module.DefineOwnProperty("METHODS", PropertyDescriptor.Data(JsValue.From(new JsArray())));
        return module;
    }

    private static (int Port, string Host, JsFunction? Callback) ParseConnectionArgs(JsValue[] args)
    {
        if (args.Length == 0) throw JsException.TypeError("net.createConnection requires a port");
        var port = (int)args[0].ToNumber();
        var host = args.Length > 1 && args[1].Type == JsType.String ? (string)args[1].Data! : "127.0.0.1";
        var callback = args.LastOrDefault().Data as JsFunction;
        return (port, host, callback);
    }

    private sealed class NodeSocket
    {
        private readonly JsEngine _engine;
        private readonly TextWriter _output;
        private readonly TextWriter _error;
        private readonly Dictionary<string, List<JsFunction>> _events = new(StringComparer.Ordinal);
        private TcpClient? _client;
        private NetworkStream? _stream;
        internal JsObject Object { get; } = new();

        internal NodeSocket(JsEngine engine, TextWriter output, TextWriter error)
        {
            _engine = engine;
            _output = output;
            _error = error;
            Object.DefineOwnProperty("on", PropertyDescriptor.Data(JsValue.From(new JsFunction((_, args) =>
            {
                if (args.Length >= 2 && args[0].Type == JsType.String && args[1].Data is JsFunction callback) On((string)args[0].Data!, callback);
                return JsValue.From(Object);
            })), writable: true, configurable: true));
            Object.DefineOwnProperty("once", PropertyDescriptor.Data(Object.GetOwnProperty("on")!.Value!.Value));
            Object.DefineOwnProperty("write", PropertyDescriptor.Data(JsValue.From(new JsFunction((_, args) =>
            {
                Write(args.Length == 0 ? "" : args[0].ToJsString());
                return JsValue.From(true);
            })), writable: true, configurable: true));
            Object.DefineOwnProperty("end", PropertyDescriptor.Data(JsValue.From(new JsFunction((_, _) =>
            {
                _ = CloseAsync();
                return JsValue.From(Object);
            })), writable: true, configurable: true));
        }

        internal void On(string name, JsFunction callback) => (_events.TryGetValue(name, out var list) ? list : _events[name] = []).Add(callback);

        internal async Task ConnectAsync(string host, int port)
        {
            try
            {
                _client = new TcpClient();
                await _client.ConnectAsync(host, port).ConfigureAwait(false);
                _stream = _client.GetStream();
                Queue("connect");
                _ = ReadLoopAsync();
            }
            catch (Exception exception)
            {
                Queue("error", JsValue.From(exception.Message));
            }
        }

        private async Task ReadLoopAsync()
        {
            if (_stream is null) return;
            var buffer = new byte[16 * 1024];
            try
            {
                while (true)
                {
                    var count = await _stream.ReadAsync(buffer).ConfigureAwait(false);
                    if (count == 0) break;
                    Queue("data", JsValue.From(Encoding.UTF8.GetString(buffer, 0, count)));
                }
                Queue("end");
            }
            catch (Exception exception) { Queue("error", JsValue.From(exception.Message)); }
        }

        private void Write(string text)
        {
            if (_stream is null) throw new JsException(JsValue.From(new JsError("Error", "Socket is not connected")));
            var bytes = Encoding.UTF8.GetBytes(text);
            _stream.Write(bytes);
        }

        private async Task CloseAsync()
        {
            if (_stream is not null) await _stream.DisposeAsync().ConfigureAwait(false);
            _client?.Dispose();
            Queue("close");
        }

        private void Queue(string name, params JsValue[] args)
        {
            if (!_events.TryGetValue(name, out var callbacks)) return;
            foreach (var callback in callbacks.ToArray())
                _engine.EnqueueMicrotask(() => _engine.Invoke(callback, JsValue.From(Object), args));
        }
    }

    private sealed class NodeHttpRequest
    {
        private readonly JsEngine _engine;
        private readonly TextWriter _output;
        private readonly TextWriter _error;
        private readonly bool _secure;
        private readonly bool _get;
        private readonly Dictionary<string, List<JsFunction>> _events = new(StringComparer.Ordinal);
        private readonly string _url;
        private readonly HttpMethod _method;
        private string? _body;
        internal JsObject Object { get; } = new();

        private NodeHttpRequest(JsEngine engine, TextWriter output, TextWriter error, bool secure, bool get, string url, HttpMethod method)
        {
            _engine = engine; _output = output; _error = error; _secure = secure; _get = get; _url = url; _method = method;
            Object.DefineOwnProperty("on", PropertyDescriptor.Data(JsValue.From(new JsFunction((_, args) =>
            {
                if (args.Length >= 2 && args[0].Type == JsType.String && args[1].Data is JsFunction callback)
                    (_events.TryGetValue((string)args[0].Data!, out var list) ? list : _events[(string)args[0].Data!] = []).Add(callback);
                return JsValue.From(Object);
            })), writable: true, configurable: true));
            Object.DefineOwnProperty("write", PropertyDescriptor.Data(JsValue.From(new JsFunction((_, args) => { _body = (_body ?? "") + (args.Length == 0 ? "" : args[0].ToJsString()); return JsValue.From(true); })), writable: true, configurable: true));
            Object.DefineOwnProperty("end", PropertyDescriptor.Data(JsValue.From(new JsFunction((_, args) => { if (args.Length > 0) _body = (_body ?? "") + args[0].ToJsString(); Start(); return JsValue.Undefined; })), writable: true, configurable: true));
        }

        internal static NodeHttpRequest Create(JsEngine engine, TextWriter output, TextWriter error, bool secure, JsValue[] args, bool get)
        {
            var url = args.Length > 0 && args[0].Type == JsType.String ? (string)args[0].Data! : "";
            var callback = args.LastOrDefault().Data as JsFunction;
            var request = new NodeHttpRequest(engine, output, error, secure, get, url, get ? HttpMethod.Get : HttpMethod.Post);
            if (callback is not null) request.OnResponse(callback);
            return request;
        }

        private void OnResponse(JsFunction callback) => (_events.TryGetValue("response", out var list) ? list : _events["response"] = []).Add(callback);

        // The host command runner drains JavaScript jobs immediately after the
        // script returns. Finish the request before returning so response
        // callbacks are queued in time for that drain, while socket reads stay
        // asynchronous after the connection is established.
        internal void Start() => SendAsync().GetAwaiter().GetResult();

        private async Task SendAsync()
        {
            try
            {
                var request = new HttpRequestMessage(_method, _url);
                if (_body is not null) request.Content = new StringContent(_body, Encoding.UTF8, "application/json");
                var response = await Http.SendAsync(request).ConfigureAwait(false);
                var stream = new JsObject();
                stream.DefineOwnProperty("statusCode", PropertyDescriptor.Data(JsValue.From((double)(int)response.StatusCode), writable: false));
                var headers = new JsObject();
                foreach (var header in response.Headers.Concat(response.Content.Headers)) headers.DefineOwnProperty(header.Key.ToLowerInvariant(), PropertyDescriptor.Data(JsValue.From(string.Join(", ", header.Value)), writable: true, enumerable: true, configurable: true));
                stream.DefineOwnProperty("headers", PropertyDescriptor.Data(JsValue.From(headers), writable: false));
                var body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                Queue("response", JsValue.From(stream));
                Queue("data", JsValue.From(body));
                Queue("end");
            }
            catch (Exception exception) { Queue("error", JsValue.From(exception.Message)); }
        }

        private void Queue(string name, params JsValue[] args)
        {
            if (!_events.TryGetValue(name, out var callbacks)) return;
            foreach (var callback in callbacks.ToArray()) _engine.EnqueueMicrotask(() => _engine.Invoke(callback, JsValue.From(Object), args));
        }
    }
}
