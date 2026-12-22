using System.Globalization;
using System.Net;
using System.Text;
using ShoneJs.Runtime;
using ShoneJs.Runtime.Builtins;

namespace ShoneHtml;

internal sealed partial class HtmlScriptHost
{
    private JsObject _headersPrototype = null!, _requestPrototype = null!, _responsePrototype = null!, _signalPrototype = null!;
    private JsSymbol? _headersIteratorSymbol;
    private int _fetches;
    // Never use ambient OS/browser credentials. Explicit XHR jars are page-local and origin-partitioned.
    private readonly Dictionary<string, CookieContainer> _xhrCookies = new(StringComparer.Ordinal);
    private static readonly HashSet<string> SafeResponseHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "cache-control", "content-language", "content-length", "content-type", "expires", "last-modified", "pragma"
    };

    private void BindFetch()
    {
        if (_engine.GetGlobal("JSON").Data is JsObject json)
            foreach (var name in new[] { "parse", "stringify" }) if (json.Get(name).Data is JsFunction fn) _jsonMethods.Add(name, fn);
        _headersPrototype = NewObject();
        Method(_headersPrototype, "get", 1, (e, a) => NullableString(AsHeaders(e).Fields.GetValueOrDefault(HeaderName(Arg(a, 0)))));
        Method(_headersPrototype, "has", 1, (e, a) => JsValue.From(AsHeaders(e).Fields.ContainsKey(HeaderName(Arg(a, 0)))));
        Method(_headersPrototype, "append", 2, (e, a) => { AsHeaders(e).SetField(Arg(a, 0), Arg(a, 1), append: true); return JsValue.Undefined; });
        Method(_headersPrototype, "set", 2, (e, a) => { AsHeaders(e).SetField(Arg(a, 0), Arg(a, 1), append: false); return JsValue.Undefined; });
        Method(_headersPrototype, "delete", 1, (e, a) =>
        {
            var obj = AsHeaders(e); if (obj.Immutable) throw TypeError("Headers are immutable"); obj.Fields.Remove(HeaderName(Arg(a, 0))); return JsValue.Undefined;
        });
        Method(_headersPrototype, "forEach", 1, (e, a) =>
        {
            if (Arg(a, 0).Data is not JsFunction fn) throw TypeError("Expected a callback");
            foreach (var (name, value) in AsHeaders(e).Fields.OrderBy(entry => entry.Key, StringComparer.Ordinal).ToArray()) fn.Call(Arg(a, 1), [JsValue.From(value), JsValue.From(name), e]);
            return JsValue.Undefined;
        });
        foreach (var kind in new[] { "keys", "values", "entries" })
            Method(_headersPrototype, kind, 0, (e, _) => CreateHeadersIterator(AsHeaders(e), kind));
        if (_projected is null)
        {
            _headersIteratorSymbol = (JsSymbol)((JsObject)_engine.GetGlobal("Symbol").Data!).Get("iterator").Data!;
            _headersPrototype.DefineOwnProperty(_headersIteratorSymbol, _headersPrototype.GetOwnProperty("entries")!);
        }
        Constructor("Headers", 0, a => JsValue.From(CreateHeaders(Arg(a, 0))), _headersPrototype);

        BindAbort();

        _requestPrototype = NewObject();
        Accessor(_requestPrototype, "url", e => JsValue.From(AsRequest(e).Address.AbsoluteUri));
        Accessor(_requestPrototype, "method", e => JsValue.From(AsRequest(e).Method));
        Accessor(_requestPrototype, "mode", e => JsValue.From(AsRequest(e).Mode));
        Accessor(_requestPrototype, "redirect", e => JsValue.From(AsRequest(e).Redirect));
        Accessor(_requestPrototype, "credentials", e => JsValue.From(AsRequest(e).Credentials));
        Accessor(_requestPrototype, "referrer", e => JsValue.From(AsRequest(e).Referrer));
        Accessor(_requestPrototype, "referrerPolicy", e => JsValue.From(AsRequest(e).ReferrerPolicy));
        Accessor(_requestPrototype, "signal", e => JsValue.From(AsRequest(e).Signal));
        BindBody(_requestPrototype);
        Constructor("Request", 1, a => JsValue.From(CreateRequest(Arg(a, 0), Arg(a, 1))), _requestPrototype);

        _responsePrototype = NewObject();
        Accessor(_responsePrototype, "url", e => JsValue.From(AsResponse(e).Url));
        Accessor(_responsePrototype, "status", e => JsValue.From((double)AsResponse(e).Status));
        Accessor(_responsePrototype, "statusText", e => JsValue.From(AsResponse(e).StatusText));
        Accessor(_responsePrototype, "ok", e => JsValue.From(AsResponse(e).Status is >= 200 and <= 299));
        Accessor(_responsePrototype, "redirected", e => JsValue.From(AsResponse(e).Redirected));
        Accessor(_responsePrototype, "type", e => JsValue.From(AsResponse(e).Type));
        BindBody(_responsePrototype);
        Constructor("Response", 0, a =>
        {
            var input = Arg(a, 0);
            var data = ReadBody(input);
            var bytes = input.Data is TypedArrayBuiltins.ViewObject or TypedArrayBuiltins.BufferObject ? ReadChunkBytes(input) : data.Text is null ? null : Encoding.UTF8.GetBytes(data.Text);
            var init = Arg(a, 1).Data as JsObject;
            var status = (int)(init?.Get("status") is { Type: not JsType.Undefined } value ? value.ToNumber() : 200);
            if (status is < 200 or > 599) throw new JsException(Error("RangeError", "Invalid response status"));
            if (bytes is not null && status is 204 or 205 or 304) throw TypeError("Response status cannot have a body");
            var statusText = init?.Get("statusText") is { Type: not JsType.Undefined } text ? text.ToJsString() : "";
            if (statusText.IndexOfAny(['\r', '\n', '\0']) >= 0) throw TypeError("Invalid HTTP status text");
            var headers = CreateHeaders(init?.Get("headers") ?? JsValue.Undefined);
            if (data.Type is { } media) headers.Fields.TryAdd("content-type", media);
            return JsValue.From(new ResponseObject(bytes, headers, "", status, statusText, false, "default") { Prototype = _responsePrototype });
        }, _responsePrototype);

        Global("fetch", 1, (receiver, args) =>
        {
            var promise = _engine.CreatePromise(out var resolve, out var reject);
            try
            {
                var request = CreateRequest(Arg(args, 0), Arg(args, 1));
                StartFetch(request, resolve, reject, Arg(args, 0).Data as RequestObject,
                    withCredentials: request.Credentials == "include");
            }
            catch (JsException error) { reject(error.Value); }
            return promise;
        });
    }

    private void StartFetch(RequestObject request, Action<JsValue> resolve, Action<JsValue> reject, RequestObject? original = null,
        bool withCredentials = false)
    {
        if (request.Signal.Canceled) { reject(request.Signal.Reason); return; }
        var renderer = Renderer;
        var browser = _page.Browser;
        var origin = renderer?.Origin ?? _page.Address;
        if ((renderer is null && browser is null) || origin is null) throw TypeError("Fetch requires a browser document with an HTTP(S) origin");
        var cross = !HtmlResources.SameOrigin(origin, request.Address);
        var headers = new Dictionary<string, string>(request.Headers.Fields, StringComparer.OrdinalIgnoreCase);
        if (withCredentials && (renderer is not null || !HtmlResources.IsHttpAddress(origin)))
            throw TypeError("Credentialed requests require a trusted HTTP(S) page");
        var trusted = !withCredentials && renderer is null && browser?.AllowsTrustedCrossOriginRequests == true;
        if (cross && request.Mode == "same-origin") throw TypeError("Request requires a same-origin URL");
        var preflight = false;
        if (cross && !trusted && !IsSimpleRequest(request.Method, headers))
        {
            if (renderer is not null) throw TypeError("This cross-origin request would require unsupported CORS preflight");
            preflight = true;
        }
        if (renderer is null && cross) headers["origin"] = UrlPart(origin, "origin");
        if (renderer is not null) ValidateRendererFetch(request, headers);
        CookieContainer? jar = null;
        if (withCredentials)
        {
            if (browser is not null)
                jar = browser.Resources.Cookies;
            else
            {
                var key = request.Address.GetLeftPart(UriPartial.Authority);
                if (!_xhrCookies.TryGetValue(key, out jar))
                {
                    if (_xhrCookies.Count >= 32) throw BudgetError("Page XHR origin limit exceeded");
                    _xhrCookies[key] = jar = new CookieContainer(20, 20, 4096);
                }
            }
        }
        ReserveFetch();
        if (original is not null && request.Text is not null) original.Used = true;
        _ = FetchAsync(browser, renderer, origin, request, headers, cross, trusted, preflight, resolve, reject, jar);
    }

    private void ReserveFetch()
    {
        if (Interlocked.Increment(ref _fetches) <= 64) return;
        Interlocked.Decrement(ref _fetches);
        throw BudgetError("Page fetch limit exceeded");
    }

    private HtmlBrowser RequireSynchronousXhrBrowser(Uri address)
    {
        if (!IsTrustedInProcess || _page.Browser is not { } browser || _page.Address is not { } origin ||
            !HtmlResources.IsHttpAddress(origin) || !HtmlResources.SameOrigin(origin, address))
            throw new JsException(NewDomException("SecurityError", "Synchronous XMLHttpRequest requires a trusted same-origin HTTP(S) page"));
        return browser;
    }

    private ResponseObject FetchSynchronously(RequestObject request, bool withCredentials)
    {
        var browser = RequireSynchronousXhrBrowser(request.Address);
        ReserveFetch();
        try
        {
            if (!_page.ReserveImageRequest(browser.Options.MaximumPageResources))
                throw new HttpRequestException("Page resource count limit exceeded");
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(_page.Lifetime, _activeScript, request.Signal.Token);
            // Wait only on the context-free HTTP transport (ConfigureAwait(false) throughout
            // HtmlResources). Never wait for a posted fetch completion or pump unrelated JS.
            var response = browser.Resources.LoadAsync(request.Address, linked.Token, new HttpMethod(request.Method),
                request.Bytes, headers: request.Headers.Fields,
                allowRedirect: (_, next) => !withCredentials && request.Redirect == "follow" && HtmlResources.SameOrigin(request.Address, next),
                xhrCookies: withCredentials ? browser.Resources.Cookies : null, includeCookies: false,
                referrer: RequestReferrer(request)).GetAwaiter().GetResult();
            linked.Token.ThrowIfCancellationRequested();
            if (!_page.CountResourceBytes(response.Bytes.Length, browser.Options.MaximumPageResourceBytes))
                throw new HttpRequestException("Page resource byte limit exceeded");
            return CreateFetchResponse(response, FetchResponseBody(response, request.Method), "basic");
        }
        catch (Exception error) when (error is HttpRequestException or IOException or ArgumentException or InvalidOperationException)
        {
            throw new JsException(NewDomException("NetworkError", error.Message));
        }
        finally { Interlocked.Decrement(ref _fetches); }
    }

    private void BindBody(JsObject prototype)
    {
        Accessor(prototype, "headers", e => JsValue.From(AsBody(e).Headers));
        Accessor(prototype, "bodyUsed", e => JsValue.From(AsBody(e).Used));
        Accessor(prototype, "body", e => BodyStream(AsBody(e)));
        Method(prototype, "arrayBuffer", 0, (e, _) => Consume(AsBody(e), "buffer"));
        Method(prototype, "text", 0, (e, _) => Consume(AsBody(e), "text"));
        Method(prototype, "json", 0, (e, _) => Consume(AsBody(e), "json"));
        Method(prototype, "clone", 0, (e, _) =>
        {
            var body = AsBody(e);
            if (body.Used) throw TypeError("Body has already been consumed");
            return body is RequestObject ? JsValue.From(CreateRequest(e, JsValue.Undefined)) : JsValue.From(AsResponse(e).Clone());
        });
    }

    private JsValue Consume(BodyObject body, string kind)
    {
        var promise = _engine.CreatePromise(out var resolve, out var reject);
        if (body.Used || body is ResponseObject { BodyStream.Locked: true }) reject(Error("TypeError", "Body has already been consumed"));
        else
        {
            body.Used = true;
            if (body is ResponseObject { BodyStream: { } stream }) stream.Controller.Error(Error("TypeError", "Body has already been consumed"));
            try
            {
                var bytes = body.Bytes ?? [];
                var value = kind switch
                {
                    "buffer" => CreateArrayBuffer(bytes),
                    "json" => Json("parse", JsValue.From(Encoding.UTF8.GetString(bytes))),
                    _ => JsValue.From(Encoding.UTF8.GetString(bytes))
                };
                resolve(value);
            }
            catch (JsException error) { reject(error.Value); }
        }
        return promise;
    }

    private JsValue BodyStream(BodyObject body)
    {
        if (body is RequestObject) return JsValue.Null;
        var response = (ResponseObject)body;
        if (response.Bytes is null) return JsValue.Null;
        if (response.BodyStream is not null) return JsValue.From(response.BodyStream);
        var source = NewObject();
        var emitted = false;
        source.DefineOwnProperty("pull", PropertyDescriptor.Data(JsValue.From(new JsFunction((_, a) =>
        {
            var controller = (ReadableControllerObject)Arg(a, 0).Data!;
            if (!emitted)
            {
                emitted = true;
                if (body.Used) { controller.Error(Error("TypeError", "Body has already been consumed")); return JsValue.Undefined; }
                body.Used = true;
                if (body.Bytes is { Length: > 0 } bytes) controller.Enqueue(CreateUint8Array(bytes));
                controller.Close();
            }
            return JsValue.Undefined;
        }, 1))));
        response.BodyStream = NewReadable(JsValue.From(source));
        return JsValue.From(response.BodyStream);
    }

    private JsValue CreateArrayBuffer(byte[] bytes)
    {
        if (_projected is HtmlJauntScriptHost jaunt) return jaunt.CreateArrayBuffer(bytes);
        var values = new JsArray();
        for (var i = 0; i < bytes.Length; i++) values.DefineOwnProperty(i.ToString(CultureInfo.InvariantCulture), PropertyDescriptor.Data(JsValue.From((double)bytes[i]), enumerable: true));
        var temp = "__shoneResponseBuffer" + Guid.NewGuid().ToString("N");
        _engine.SetGlobal(temp, JsValue.From(values));
        _engine.Execute("response-array-buffer", $"globalThis.{temp}=new Uint8Array(globalThis.{temp}).buffer;");
        var result = _engine.GetGlobal(temp);
        _engine.SetGlobal(temp, JsValue.Undefined);
        return result;
    }

    private static void ValidateRendererFetch(RequestObject request, Dictionary<string, string> headers)
    {
        if (request.Address.AbsoluteUri.Length > 8192 || request.Method is not ("GET" or "HEAD" or "POST" or "PUT" or "DELETE" or "PATCH" or "OPTIONS") ||
            request.Text is { } text && (text.Length > 256 * 1024 || Encoding.UTF8.GetByteCount(text) > 256 * 1024) || headers.Count > 32)
            throw TypeError("Fetch exceeds the public request limits");
    }

    private HtmlReferrer RequestReferrer(RequestObject request)
    {
        if (request.Referrer.Length == 0) return default;
        var document = _page.ReferrerFor();
        var source = request.Referrer == "about:client" ? document.Source : new Uri(request.Referrer);
        return new(source, request.ReferrerPolicy.Length == 0 ? document.Policy : request.ReferrerPolicy);
    }

    private async Task FetchAsync(HtmlBrowser? browser, HtmlRendererDocument? renderer, Uri origin, RequestObject request,
        Dictionary<string, string> headers, bool cross, bool trusted, bool preflight, Action<JsValue> resolve, Action<JsValue> reject, CookieContainer? jar)
    {
        bool AllowRedirect(Uri current, Uri next)
        {
            if (request.Redirect != "follow" || jar is not null) return false;
            // A no-cors response stays opaque even if a later hop returns to the original site.
            cross |= !HtmlResources.SameOrigin(origin, next);
            return !cross || trusted && request.Mode != "same-origin";
        }

        var referrer = RequestReferrer(request);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(_page.Lifetime, request.Signal.Token);
        try
        {
            if (preflight)
            {
                var originText = UrlPart(origin, "origin");
                var requestedHeaders = request.Headers.Fields
                    .Where(pair => !IsCorsSafelistedHeader(pair.Key, pair.Value))
                    .Select(pair => pair.Key.ToLowerInvariant())
                    .Distinct(StringComparer.Ordinal)
                    .Order(StringComparer.Ordinal)
                    .ToArray();
                var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["Origin"] = originText,
                    ["Access-Control-Request-Method"] = request.Method
                };
                if (requestedHeaders.Length > 0) options["Access-Control-Request-Headers"] = string.Join(", ", requestedHeaders);
                var checkedResponse = await browser!.Resources.LoadAsync(request.Address, linked.Token, HttpMethod.Options,
                    headers: options, allowRedirect: (_, _) => false, includeCookies: false, referrer: referrer).ConfigureAwait(false);
                ValidatePreflight(checkedResponse, originText, request.Address, request.Method, requestedHeaders, jar is not null);
            }
            var body = request.Text is null ? null : Encoding.UTF8.GetBytes(request.Text);
            var response = renderer is not null
                ? await renderer.LoadAsync(new(HtmlPublicRequestKind.Fetch, request.Address.AbsoluteUri, request.Method, body, headers,
                    request.Mode, request.Redirect), linked.Token).ConfigureAwait(false)
                : await browser!.Resources.LoadAsync(request.Address, linked.Token, new HttpMethod(request.Method), body, headers: headers,
                    allowRedirect: AllowRedirect, xhrCookies: jar, referrer: referrer,
                    includeCookies: request.Credentials == "include" || request.Credentials == "same-origin" && !cross).ConfigureAwait(false);
            if (renderer is not null && (!HtmlResources.SameOrigin(request.Address, response.Address) ||
                response.Redirected && (cross || request.Redirect == "error"))) throw new HttpRequestException("Redirect blocked by fetch policy");
            bool opaque = cross && request.Mode == "no-cors";
            var enforceCors = cross && !trusted;
            var permitted = !enforceCors || opaque || response.Headers.TryGetValue("Access-Control-Allow-Origin", out var allow) &&
                (allow == "*" && jar is null || allow == (renderer is null ? UrlPart(origin, "origin") : origin.GetLeftPart(UriPartial.Authority))) &&
                (jar is null || response.Headers.TryGetValue("Access-Control-Allow-Credentials", out var credentials) && credentials == "true");
            if (!permitted) throw new HttpRequestException("Response is not exposed by CORS policy");
            if (jar is not null)
            {
                foreach (var field in response.CookieFields)
                {
                    if (cross)
                    {
                        var attributes = field.Split(';', StringSplitOptions.TrimEntries).Skip(1).ToHashSet(StringComparer.OrdinalIgnoreCase);
                        if (response.Address.Scheme != "https" || !attributes.Contains("SameSite=None") || !attributes.Contains("Secure")) continue;
                    }
                    try { jar.SetCookies(response.Address, field); }
                    catch (CookieException) { /* Ignore malformed Set-Cookie fields. */ }
                }
            }
            var exposed = enforceCors && response.Headers.TryGetValue("Access-Control-Expose-Headers", out var names)
                ? names.Split(',').Select(n => n.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase) : null;
            var data = opaque ? null : FetchResponseBody(response, request.Method);
            var type = opaque ? "opaque" : cross ? "cors" : "basic";
            bool Expose(string name) => !enforceCors || SafeResponseHeaders.Contains(name) || exposed?.Contains(name) == true ||
                jar is null && exposed?.Contains("*") == true;
            Post(() => resolve(JsValue.From(CreateFetchResponse(response, data, type, Expose))));
        }
        catch (OperationCanceledException) when (linked.IsCancellationRequested) { Post(() => reject(request.Signal.Reason)); }
        catch (Exception error) when (error is HttpRequestException or IOException or ArgumentException or InvalidOperationException)
            { Post(() => reject(Error("TypeError", error.Message))); }

        void Post(Action settle)
        {
            if (!PostTask("fetch", () =>
            {
                Interlocked.Decrement(ref _fetches);
                if (request.Signal.Canceled) reject(request.Signal.Reason); else settle();
            })) Interlocked.Decrement(ref _fetches);
        }
    }

    private static byte[]? FetchResponseBody(HtmlResource response, string method) =>
        method == "HEAD" || (int)response.Status is 204 or 205 or 304 ? null : response.Bytes.ToArray();

    private ResponseObject CreateFetchResponse(HtmlResource response, byte[]? data, string type, Func<string, bool>? expose = null)
    {
        var opaque = type == "opaque";
        var outputHeaders = new HeadersObject { Prototype = _headersPrototype, Immutable = true };
        if (!opaque)
            foreach (var (name, value) in response.Headers)
                if (!IsCookieHeader(name) && (expose is null || expose(name)))
                    outputHeaders.Fields[name.ToLowerInvariant()] = value;
        return new ResponseObject(data, outputHeaders, opaque ? "" : HtmlResources.WithoutFragment(response.Address).AbsoluteUri,
            opaque ? 0 : (int)response.Status, opaque ? "" : StatusText(response.Status), !opaque && response.Redirected, type)
            { Prototype = _responsePrototype };
    }

    private RequestObject CreateRequest(JsValue input, JsValue options)
    {
        var existing = input.Data as RequestObject;
        if (existing?.Used == true) throw TypeError("Request body has already been consumed");
        var init = options.Data as JsObject;
        JsValue Read(string name) => init?.Get(name) ?? JsValue.Undefined;
        string ReadText(string name, string fallback) => Read(name) is { Type: not JsType.Undefined } v ? v.ToJsString() : fallback;
        var address = existing?.Address ?? (input.Data is UrlObject url ? url.Address : _page.ResolveAddress(input.ToJsString()));
        if (!HtmlResources.IsHttpAddress(address)) throw TypeError("Invalid request URL");
        var method = ReadText("method", existing?.Method ?? "GET");
        var upper = method.ToUpperInvariant();
        if (!IsToken(method) || upper is "CONNECT" or "TRACE" or "TRACK") throw TypeError("Invalid or forbidden HTTP method");
        if (upper is "DELETE" or "GET" or "HEAD" or "OPTIONS" or "POST" or "PUT" || Renderer is not null && upper == "PATCH") method = upper;
        var mode = ReadText("mode", existing?.Mode ?? "cors");
        var redirect = ReadText("redirect", existing?.Redirect ?? "follow");
        if (mode is not ("cors" or "same-origin" or "no-cors") || redirect is not ("follow" or "error")) throw TypeError("Unsupported fetch mode or redirect policy");
        if (ReadText("credentials", existing?.Credentials ?? "omit") is not ("omit" or "same-origin" or "include"))
            throw TypeError("Unsupported fetch credentials mode");
        var headers = CreateHeaders(Read("headers") is { Type: not JsType.Undefined } explicitHeaders ? explicitHeaders :
            existing is null ? JsValue.Undefined : JsValue.From(existing.Headers));
        (string? Text, string? Type) body = Read("body") is { Type: not (JsType.Undefined or JsType.Null) } value ? ReadBody(value) : (existing?.Text, null);
        if (body.Text is not null && method is "GET" or "HEAD") throw TypeError("GET and HEAD requests cannot have a body");
        if (body.Type is { } media) headers.Fields.TryAdd("content-type", media);
        foreach (var name in headers.Fields.Keys.Where(IsForbiddenRequestHeader).ToArray()) headers.Fields.Remove(name);
        if (mode == "no-cors" && !IsSimpleRequest(method, headers.Fields)) throw TypeError("Request is not permitted in no-cors mode");
        var signal = Read("signal") is { Type: not (JsType.Undefined or JsType.Null) } signalValue ? AsSignal(signalValue) : existing?.Signal ?? NewSignal();
        var policy = ReadText("referrerPolicy", existing?.ReferrerPolicy ?? "");
        if (policy.Length != 0 && HtmlReferrer.ParsePolicy(policy) != policy) throw TypeError("Invalid referrer policy");
        var referrer = ReadText("referrer", existing?.Referrer ?? "about:client");
        if (referrer is not ("" or "about:client"))
        {
            if (!Uri.TryCreate(_page.BaseAddress, referrer, out var source)) throw TypeError("Invalid referrer URL");
            referrer = HtmlResources.IsHttpAddress(source) && _page.Address is { } page && HtmlResources.SameOrigin(page, source)
                ? source.AbsoluteUri : "about:client";
        }
        return new RequestObject(body.Text, headers, address!, method, mode, redirect, signal)
        {
            Referrer = referrer, ReferrerPolicy = policy,
            Credentials = ReadText("credentials", existing?.Credentials ?? "omit"),
            Prototype = _requestPrototype
        };
    }

    private JsValue CreateHeadersIterator(HeadersObject source, string kind)
    {
        var entries = source.Fields.OrderBy(entry => entry.Key, StringComparer.Ordinal).ToArray();
        var iterator = new HeadersIterator { Prototype = _engine.Prototype("Object") };
        int index = 0;
        Method(iterator, "next", 0, (_, _) =>
        {
            var result = NewObject();
            bool done = index >= entries.Length;
            var value = JsValue.Undefined;
            if (!done)
            {
                var (name, headerValue) = entries[index++];
                if (kind == "entries")
                {
                    var pair = NewArray();
                    pair.Add(JsValue.From(name));
                    pair.Add(JsValue.From(headerValue));
                    value = JsValue.From(pair);
                }
                else value = JsValue.From(kind == "keys" ? name : headerValue);
            }
            result.Set("value", value);
            result.Set("done", JsValue.From(done));
            return JsValue.From(result);
        });
        if (_headersIteratorSymbol is not null)
            iterator.DefineOwnProperty(_headersIteratorSymbol, PropertyDescriptor.Data(HostFunction((self, _) => self, 0)));
        return JsValue.From(iterator);
    }

    private sealed class HeadersIterator : JsObject
    {
        public override string HostObjectTag => "Headers Iterator";
    }

    private HeadersObject CreateHeaders(JsValue input)
    {
        var result = new HeadersObject { Prototype = _headersPrototype };
        if (input.Data is HeadersObject existing)
        {
            foreach (var (name, value) in existing.Fields) result.Fields.Add(name, value);
        }
        else if (input.Data is JsArray array)
        {
            for (var i = 0; i < array.Length; i++)
            {
                if (array.Get(i.ToString(CultureInfo.InvariantCulture)).Data is not JsArray { Length: 2 } pair) throw TypeError("Expected header name/value pairs");
                result.SetField(pair.Get("0"), pair.Get("1"), append: true);
            }
        }
        else if (input.Data is JsObject record)
        {
            foreach (var name in record.OwnPropertyKeys()) if (record.GetOwnProperty(name)?.Enumerable == true) result.SetField(JsValue.From(name), record.Get(name), append: true);
        }
        else if (input.Type is not (JsType.Undefined or JsType.Null)) throw TypeError("Invalid headers initializer");
        return result;
    }

    private static (string? Text, string? Type) ReadBody(JsValue value) => value.Data is UrlParams p ? (p.Encode(), "application/x-www-form-urlencoded;charset=UTF-8")
        : value.Type is JsType.Undefined or JsType.Null ? (null, null) : (value.ToJsString(), "text/plain;charset=UTF-8");

    private static bool IsSimpleRequest(string method, IReadOnlyDictionary<string, string> headers) =>
        method is "GET" or "HEAD" or "POST" && headers.All(header => IsCorsSafelistedHeader(header.Key, header.Value));

    private static bool IsCorsSafelistedHeader(string name, string value) => value.Length <= 128 && name.ToLowerInvariant() switch
    {
        "accept" => !value.Any(IsCorsUnsafeByte),
        "accept-language" or "content-language" => value.All(c => char.IsAsciiLetterOrDigit(c) || " *,-.;=".Contains(c)),
        "content-type" => !value.Any(IsCorsUnsafeByte) && value.Split(';', 2)[0].Trim().ToLowerInvariant() is
            "application/x-www-form-urlencoded" or "multipart/form-data" or "text/plain",
        _ => false
    };

    private static void ValidatePreflight(HtmlResource response, string origin, Uri requestAddress, string method, string[] headers, bool credentials)
    {
        if (!response.IsSuccess || response.Redirected || !Uri.Equals(HtmlResources.WithoutFragment(response.Address), HtmlResources.WithoutFragment(requestAddress)))
            throw new HttpRequestException("CORS preflight failed");
        var allow = response.Headers.TryGetValue("Access-Control-Allow-Origin", out var allowedOrigin) ? allowedOrigin.Trim() : "";
        if (allow.Length == 0 || allow == "*" && credentials || allow != "*" && !string.Equals(allow, origin, StringComparison.Ordinal))
            throw new HttpRequestException("Response is not exposed by CORS policy");
        if (credentials && (!response.Headers.TryGetValue("Access-Control-Allow-Credentials", out var allowedCredentials) ||
            !string.Equals(allowedCredentials.Trim(), "true", StringComparison.OrdinalIgnoreCase)))
            throw new HttpRequestException("Response is not exposed by CORS policy");
        if (method is not ("GET" or "HEAD" or "POST"))
        {
            var allowedMethods = response.Headers.TryGetValue("Access-Control-Allow-Methods", out var methods)
                ? methods.Split(',').Select(item => item.Trim()).ToArray() : [];
            if (!allowedMethods.Contains(method, StringComparer.Ordinal) && !(!credentials && allowedMethods.Contains("*")))
                throw new HttpRequestException("Response is not exposed by CORS policy");
        }
        if (headers.Length > 0)
        {
            var allowedHeaders = response.Headers.TryGetValue("Access-Control-Allow-Headers", out var names)
                ? names.Split(',').Select(item => item.Trim()).ToArray() : [];
            if (headers.Any(name => !allowedHeaders.Contains(name, StringComparer.OrdinalIgnoreCase) &&
                !(!credentials && !name.Equals("authorization", StringComparison.OrdinalIgnoreCase) && allowedHeaders.Contains("*"))))
                throw new HttpRequestException("Response is not exposed by CORS policy");
        }
    }

    private static bool IsCorsUnsafeByte(char c) => c < ' ' && c != '\t' || c == 127 || "\"():<>?@[\\]{}".Contains(c);
    private static bool IsCookieHeader(string name) => name.Equals("set-cookie", StringComparison.OrdinalIgnoreCase) || name.Equals("set-cookie2", StringComparison.OrdinalIgnoreCase);
    private static bool IsForbiddenRequestHeader(string name) => name.StartsWith("sec-", StringComparison.Ordinal) || name.StartsWith("proxy-", StringComparison.Ordinal) || name is
        "accept-charset" or "accept-encoding" or "access-control-request-headers" or "access-control-request-method" or "connection" or
        "content-length" or "cookie" or "cookie2" or "date" or "dnt" or "expect" or "host" or "keep-alive" or "origin" or "referer" or
        "set-cookie" or "te" or "trailer" or "transfer-encoding" or "upgrade" or "via" or "x-http-method" or "x-http-method-override" or "x-method-override";
    private static string StatusText(HttpStatusCode code) => code switch
    {
        HttpStatusCode.OK => "OK", HttpStatusCode.NotFound => "Not Found", HttpStatusCode.BadRequest => "Bad Request", HttpStatusCode.NoContent => "No Content",
        HttpStatusCode.InternalServerError => "Internal Server Error", _ => code.ToString()
    };
    private static bool IsToken(string value) => value.Length != 0 && value.All(c => char.IsAsciiLetterOrDigit(c) || "!#$%&'*+-.^_`|~".Contains(c));
    private static string HeaderName(JsValue name) => name.ToJsString() is var text && IsToken(text) ? text.ToLowerInvariant() : throw TypeError("Invalid HTTP header name");
    private static HeadersObject AsHeaders(JsValue value) => value.Data as HeadersObject ?? throw TypeError("Expected Headers");
    private static BodyObject AsBody(JsValue value) => value.Data as BodyObject ?? throw TypeError("Expected a request or response");
    private static RequestObject AsRequest(JsValue value) => value.Data as RequestObject ?? throw TypeError("Expected a Request");
    private static ResponseObject AsResponse(JsValue value) => value.Data as ResponseObject ?? throw TypeError("Expected a Response");
    private static AbortController AsController(JsValue value) => value.Data as AbortController ?? throw TypeError("Expected an AbortController");
    private static AbortSignal AsSignal(JsValue value) => value.Data as AbortSignal ?? throw TypeError("Expected an AbortSignal");
    private AbortSignal NewSignal() => new() { Prototype = _signalPrototype };

    private sealed class HeadersObject : JsObject
    {
        public Dictionary<string, string> Fields { get; } = new(StringComparer.OrdinalIgnoreCase);
        public bool Immutable { get; init; }
        public void SetField(JsValue rawName, JsValue rawValue, bool append)
        {
            if (Immutable) throw TypeError("Headers are immutable");
            var name = HeaderName(rawName);
            var value = rawValue.ToJsString().Trim(' ', '\t', '\r', '\n');
            if (value.Any(c => c > 255 || c < ' ' && c != '\t' || c == 127)) throw TypeError("Invalid HTTP header value");
            if (Fields.Count >= 256 && !Fields.ContainsKey(name) || value.Length > 8192) throw TypeError("HTTP header limit exceeded");
            if (append && Fields.TryGetValue(name, out var previous))
            {
                if (previous.Length + value.Length + 2 > 8192) throw TypeError("HTTP header limit exceeded");
                value = previous + ", " + value;
            }
            Fields[name] = value;
        }
    }

    private abstract class BodyObject(string? text, HeadersObject headers) : JsObject
    {
        public string? Text { get; } = text;
        public virtual byte[]? Bytes { get; init; } = text is null ? null : Encoding.UTF8.GetBytes(text);
        public HeadersObject Headers { get; } = headers;
        public bool Used;
    }
    private sealed class RequestObject(string? text, HeadersObject headers, Uri address, string method, string mode, string redirect, AbortSignal signal) : BodyObject(text, headers)
    {
        public Uri Address { get; } = address;
        public string Method { get; } = method;
        public string Mode { get; } = mode;
        public string Redirect { get; } = redirect;
        public string Credentials { get; init; } = "omit";
        public string Referrer { get; init; } = "about:client";
        public string ReferrerPolicy { get; init; } = "";
        public AbortSignal Signal { get; } = signal;
    }
    private sealed class ResponseObject(byte[]? bytes, HeadersObject headers, string url, int status, string statusText, bool redirected, string type) : BodyObject(null, headers)
    {
        public override byte[]? Bytes { get; init; } = bytes;
        public new string? Text => Bytes is null ? null : Encoding.UTF8.GetString(Bytes);
        public ReadableStreamObject? BodyStream;
        public string Url { get; } = url;
        public int Status { get; } = status;
        public string StatusText { get; } = statusText;
        public bool Redirected { get; } = redirected;
        public string Type { get; } = type;
        public ResponseObject Clone()
        {
            var copy = new HeadersObject { Prototype = Headers.Prototype, Immutable = Headers.Immutable };
            foreach (var (name, value) in Headers.Fields) copy.Fields.Add(name, value);
            return new ResponseObject(Bytes?.ToArray(), copy, Url, Status, StatusText, Redirected, Type) { Prototype = Prototype };
        }
    }
    private sealed class AbortController(AbortSignal signal) : JsObject { public AbortSignal Signal { get; } = signal; }
    private sealed class AbortSignal : JsObject
    {
        private CancellationTokenSource? _source;
        public CancellationToken Token => (_source ??= new CancellationTokenSource()).Token;
        public bool Canceled => _source?.IsCancellationRequested == true;
        public JsValue Reason = JsValue.Undefined;
        public AbortSignal[]? Sources;
        public List<WeakReference<AbortSignal>>? Dependents;
        public void Cancel(JsValue reason)
        {
            Reason = reason;
            (_source ??= new CancellationTokenSource()).Cancel();
        }
    }
}
