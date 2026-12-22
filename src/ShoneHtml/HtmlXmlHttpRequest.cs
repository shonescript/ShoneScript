using System.Runtime.CompilerServices;
using ShoneJs.Runtime;

namespace ShoneHtml;

internal sealed partial class HtmlScriptHost
{
    private void BindXmlHttpRequest()
    {
        // Keep the existing EventTarget brand and listener implementation on both engines.
        var prototype = new JsObject { Prototype = _eventTargetPrototype };
        var states = new ConditionalWeakTable<StandaloneEventTarget, Xhr>();
        Xhr State(JsValue receiver) => receiver.Data is StandaloneEventTarget target && states.TryGetValue(target, out var state)
            ? state : throw TypeError("Expected an XMLHttpRequest");
        Constructor("XMLHttpRequest", 0, _ =>
        {
            var target = new StandaloneEventTarget { Prototype = prototype };
            states.Add(target, new Xhr(this, target));
            return JsValue.From(target);
        }, prototype);
        var constructor = (JsObject)_engine.GetGlobal("XMLHttpRequest").Data!;
        string[] names = ["UNSENT", "OPENED", "HEADERS_RECEIVED", "LOADING", "DONE"];
        for (var i = 0; i < names.Length; i++)
        {
            constructor.DefineOwnProperty(names[i], PropertyDescriptor.Data(JsValue.From((double)i)));
            prototype.DefineOwnProperty(names[i], PropertyDescriptor.Data(JsValue.From((double)i)));
        }
        foreach (var type in new[] { "readystatechange", "loadstart", "progress", "load", "error", "abort", "loadend" })
            prototype.DefineOwnProperty("on" + type, PropertyDescriptor.Data(JsValue.Null, writable: true, configurable: true));

        Accessor(prototype, "readyState", e => JsValue.From((double)State(e).ReadyState));
        Accessor(prototype, "status", e => JsValue.From((double)(State(e).Response?.Status ?? 0)));
        Accessor(prototype, "statusText", e => JsValue.From(State(e).Response?.StatusText ?? ""));
        Accessor(prototype, "responseURL", e => JsValue.From(State(e).Response?.Url ?? ""));
        Accessor(prototype, "responseText", e => JsValue.From(State(e).Text));
        Accessor(prototype, "response", e => JsValue.From(State(e).Text));
        Accessor(prototype, "responseType", e => JsValue.From(State(e).ResponseType), (e, value) =>
        {
            var type = value.ToJsString();
            var state = State(e);
            if (state.ReadyState >= 3) throw Xhr.InvalidState();
            if (type is not ("" or "text")) throw TypeError("Only text XMLHttpRequest responses are supported");
            state.ResponseType = type;
        });
        Accessor(prototype, "withCredentials", e => JsValue.From(State(e).WithCredentials),
            (e, value) => State(e).WithCredentials = value.ToBoolean());
        Method(prototype, "open", 2, (e, args) => { State(e).Open(args); return JsValue.Undefined; });
        Method(prototype, "setRequestHeader", 2, (e, args) =>
        {
            if (args.Length < 2) throw TypeError("Expected a header name and value");
            State(e).UnsentRequest().Headers.SetField(args[0], args[1], append: true);
            return JsValue.Undefined;
        });
        Method(prototype, "send", 0, (e, args) => { State(e).Send(Arg(args, 0)); return JsValue.Undefined; });
        Method(prototype, "abort", 0, (e, _) => { State(e).Abort(); return JsValue.Undefined; });
        Method(prototype, "getResponseHeader", 1, (e, args) =>
            NullableString(State(e).Response?.Headers.Fields.GetValueOrDefault(Arg(args, 0).ToJsString())));
        Method(prototype, "getAllResponseHeaders", 0, (e, _) => State(e).Response is { } response
            ? JsValue.From(string.Concat(response.Headers.Fields.OrderBy(h => h.Key, StringComparer.Ordinal).Select(h => $"{h.Key}: {h.Value}\r\n")))
            : JsValue.From(""));
    }

    private sealed class Xhr(HtmlScriptHost host, StandaloneEventTarget target)
    {
        private RequestObject? _request;
        private bool _sending;
        private bool _synchronous;
        public int ReadyState { get; private set; }
        public ResponseObject? Response { get; private set; }
        public string Text => ReadyState >= 3 ? Response?.Text ?? "" : "";
        public string ResponseType = "";
        public bool WithCredentials
        {
            get;
            set
            {
                if (_sending || ReadyState > 1) throw InvalidState();
                field = value;
            }
        }

        public static JsException InvalidState() => new(Error("InvalidStateError", "Invalid XMLHttpRequest state"));
        public RequestObject UnsentRequest() => ReadyState == 1 && !_sending ? _request! : throw InvalidState();

        public void Open(JsValue[] args)
        {
            if (args.Length < 2) throw TypeError("Expected a method and URL");
            var synchronous = Arg(args, 2).Type != JsType.Undefined && !args[2].ToBoolean();
            if (args.Skip(3).Take(2).Any(v => v.Type is not (JsType.Null or JsType.Undefined))) throw TypeError("Credentials are not supported");
            var init = new JsObject();
            init.DefineOwnProperty("method", PropertyDescriptor.Data(JsValue.From(args[0].ToJsString())));
            var request = host.CreateRequest(JsValue.From(args[1].ToJsString()), JsValue.From(init));
            if (synchronous) host.RequireSynchronousXhrBrowser(request.Address);
            if (_sending) _request!.Signal.Cancel(AbortReason(JsValue.Undefined));
            _request = request;
            _synchronous = synchronous;
            _sending = false;
            Response = null;
            if (ReadyState != 1) ChangeState(1);
        }

        public void Send(JsValue body)
        {
            var opened = UnsentRequest();
            var init = new JsObject();
            if (opened.Method is not ("GET" or "HEAD")) init.DefineOwnProperty("body", PropertyDescriptor.Data(body));
            // Re-create through fetch so even headers added since open() are filtered before use.
            var request = host.CreateRequest(JsValue.From(opened), JsValue.From(init));
            if (opened != _request) return;
            _request = request;
            _sending = true;
            if (_synchronous)
            {
                // Synchronous send skips intermediate events. Network errors throw instead of
                // dispatching error/loadend, and a successful load may itself reopen this XHR.
                try { Response = host.FetchSynchronously(request, WithCredentials); }
                catch
                {
                    _sending = false;
                    ReadyState = 4;
                    throw;
                }
                Finish(request, "load");
                return;
            }
            Fire("loadstart");
            if (_request != request || !_sending) return;
            try { host.StartFetch(request, value => Complete(request, AsResponse(value)), _ => Complete(request, null), withCredentials: WithCredentials); }
            catch (JsException) { host.PostTask("XMLHttpRequest", () => Complete(request, null)); }
        }

        private void Complete(RequestObject request, ResponseObject? response)
        {
            // Fetch buffers the body. A handler can abort or reuse this XHR at any transition.
            if (_request != request || !_sending) return;
            Response = response;
            if (response is not null)
            {
                ChangeState(2);
                if (_request != request || !_sending) return;
                if (!string.IsNullOrEmpty(response.Text))
                {
                    ChangeState(3);
                    if (_request != request || !_sending) return;
                    Fire("progress");
                    if (_request != request || !_sending) return;
                }
            }
            Finish(request, response is null ? "error" : "load");
        }

        public void Abort()
        {
            if (_sending)
            {
                var request = _request!;
                request.Signal.Cancel(AbortReason(JsValue.Undefined));
                Response = null;
                Finish(request, "abort");
                if (_request != request) return;
            }
            if (ReadyState == 4)
            {
                ReadyState = 0;
                Response = null;
                _request = null;
            }
        }

        private void Finish(RequestObject request, string type)
        {
            _sending = false;
            ChangeState(4);
            if (_request == request) Fire(type);
            if (_request == request) Fire("loadend");
        }

        private void ChangeState(int state)
        {
            ReadyState = state;
            Fire("readystatechange");
        }

        private void Fire(string type) => host.Dispatch(target, host.NewEvent(type, bubbles: false, cancelable: false));
    }
}
