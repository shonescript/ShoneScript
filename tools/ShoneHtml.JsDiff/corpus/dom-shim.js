// Engine-neutral, dependency-free DOM/Web API shim used only by the JsDiff harness.
// It is written in conservative ES5 so that parser differences in the engines under
// test are not hidden by the shim itself. The shim gives both engines the SAME host
// surface; any remaining difference is therefore an engine difference.
// Kept at top level (no IIFE call) for maximum engine compatibility.
var root = typeof globalThis !== 'undefined' ? globalThis : this;


  // NOTE: intentionally avoids Function.prototype.call/apply/bind so that the
  // shim itself does not depend on features under comparison (ShoneJs lacks them).
  function InitEvent(event, type, init) {
    init = init || {};
    event.type = String(type);
    event.bubbles = !!init.bubbles;
    event.cancelable = !!init.cancelable;
    event.composed = !!init.composed;
    event.defaultPrevented = false;
    event.target = null;
    event.currentTarget = null;
    event.eventPhase = 0;
    event.isTrusted = false;
  }
  function Event(type, init) { InitEvent(this, type, init); }
  Event.prototype.preventDefault = function () { this.defaultPrevented = true; };
  Event.prototype.stopPropagation = function () {};
  Event.prototype.stopImmediatePropagation = function () {};

  function CustomEvent(type, init) {
    InitEvent(this, type, init);
    this.detail = init && 'detail' in init ? init.detail : null;
  }
  CustomEvent.prototype = Object.create(Event.prototype);
  CustomEvent.prototype.constructor = CustomEvent;

  function EventTarget() { this._listeners = {}; }
  EventTarget.prototype.addEventListener = function (type, handler, options) {
    if (!handler) return;
    var once = !!(options && options.once);
    var capture = !!(options && options.capture);
    var list = this._listeners[type] || (this._listeners[type] = []);
    list.push({ fn: handler, once: once, capture: capture });
  };
  EventTarget.prototype.removeEventListener = function (type, handler) {
    var list = this._listeners[type];
    if (!list) return;
    for (var i = list.length - 1; i >= 0; i--) {
      if (list[i].fn === handler) list.splice(i, 1);
    }
  };
  EventTarget.prototype.dispatchEvent = function (event) {
    event.target = this;
    event.currentTarget = this;
    event.eventPhase = 2;
    var inline = this['on' + event.type];
    if (typeof inline === 'function') inline(event);
    var list = (this._listeners && this._listeners[event.type]) || [];
    var snapshot = list.slice();
    for (var i = 0; i < snapshot.length; i++) {
      var entry = snapshot[i];
      var result;
      if (typeof entry.fn === 'function') result = entry.fn(event);
      else if (entry.fn && typeof entry.fn.handleEvent === 'function') result = entry.fn.handleEvent(event);
      if (entry.once) {
        var index = list.indexOf(entry);
        if (index >= 0) list.splice(index, 1);
      }
      if (result === false && event.cancelable) event.preventDefault();
    }
    return !event.defaultPrevented;
  };

  function DOMTokenList(element, attribute) {
    this._element = element;
    this._attribute = attribute;
  }
  DOMTokenList.prototype._tokens = function () {
    var raw = this._element.getAttribute(this._attribute) || '';
    return raw.split(' ').filter(function (token) { return token.length > 0; });
  };
  DOMTokenList.prototype.contains = function (token) {
    return this._tokens().indexOf(String(token)) >= 0;
  };
  DOMTokenList.prototype.add = function (token, token2) {
    var tokens = this._tokens();
    if (tokens.indexOf(String(token)) < 0) tokens.push(String(token));
    if (token2 !== undefined && tokens.indexOf(String(token2)) < 0) tokens.push(String(token2));
    this._element.setAttribute(this._attribute, tokens.join(' '));
  };
  DOMTokenList.prototype.remove = function (token, token2) {
    var tokens = this._tokens();
    var index = tokens.indexOf(String(token));
    if (index >= 0) tokens.splice(index, 1);
    if (token2 !== undefined) {
      index = tokens.indexOf(String(token2));
      if (index >= 0) tokens.splice(index, 1);
    }
    this._element.setAttribute(this._attribute, tokens.join(' '));
  };
  DOMTokenList.prototype.toggle = function (token, force) {
    var has = this.contains(token);
    var add = force === undefined ? !has : !!force;
    if (add) this.add(token); else this.remove(token);
    return add;
  };

  function Element(tagName) {
    this._listeners = {};
    this.tagName = String(tagName);
    this.localName = String(tagName);
    this.nodeType = 1;
    this.nodeName = this.tagName;
    this.childNodes = [];
    this.parentNode = null;
    this._attributes = {};
    this.style = {};
    this.dataset = {};
    this.value = '';
    this.checked = false;
    this.classList = new DOMTokenList(this, 'class');
  }
  Element.prototype = Object.create(EventTarget.prototype);
  Element.prototype.constructor = Element;
  Element.prototype.getAttribute = function (name) {
    var key = String(name);
    return key in this._attributes ? this._attributes[key] : null;
  };
  Element.prototype.setAttribute = function (name, value) {
    this._attributes[String(name)] = String(value);
  };
  Element.prototype.hasAttribute = function (name) {
    return String(name) in this._attributes;
  };
  Element.prototype.removeAttribute = function (name) {
    delete this._attributes[String(name)];
  };
  Object.defineProperty(Element.prototype, 'id', {
    get: function () { return this.getAttribute('id') || ''; },
    set: function (value) { this.setAttribute('id', value); }
  });
  Object.defineProperty(Element.prototype, 'className', {
    get: function () { return this.getAttribute('class') || ''; },
    set: function (value) { this.setAttribute('class', value); }
  });
  Object.defineProperty(Element.prototype, 'textContent', {
    get: function () {
      var text = '';
      for (var i = 0; i < this.childNodes.length; i++) {
        var child = this.childNodes[i];
        text += child.nodeType === 3 ? child.nodeValue : (child.textContent || '');
      }
      return text;
    },
    set: function (value) {
      this.childNodes = [{ nodeType: 3, nodeValue: String(value), parentNode: this }];
    }
  });
  Object.defineProperty(Element.prototype, 'children', {
    get: function () {
      return this.childNodes.filter(function (node) { return node.nodeType === 1; });
    }
  });
  Object.defineProperty(Element.prototype, 'firstChild', {
    get: function () { return this.childNodes.length ? this.childNodes[0] : null; }
  });
  Object.defineProperty(Element.prototype, 'lastChild', {
    get: function () { return this.childNodes.length ? this.childNodes[this.childNodes.length - 1] : null; }
  });
  Element.prototype.appendChild = function (child) {
    if (!child) throw new TypeError('appendChild: child is null');
    child.parentNode = this;
    this.childNodes.push(child);
    return child;
  };
  Element.prototype.append = function (first, second) {
    if (first === undefined) return;
    if (typeof first === 'string') this.childNodes.push({ nodeType: 3, nodeValue: first, parentNode: this });
    else this.appendChild(first);
    if (second === undefined) return;
    if (typeof second === 'string') this.childNodes.push({ nodeType: 3, nodeValue: second, parentNode: this });
    else this.appendChild(second);
  };
  Element.prototype.removeChild = function (child) {
    var index = this.childNodes.indexOf(child);
    if (index < 0) throw new TypeError('removeChild: not a child');
    this.childNodes.splice(index, 1);
    child.parentNode = null;
    return child;
  };
  Element.prototype.remove = function () {
    if (this.parentNode) this.parentNode.removeChild(this);
  };
  Element.prototype.querySelector = function (selector) {
    var text = String(selector);
    var byId = text.indexOf('#') === 0;
    var wanted = byId ? text.split('#')[1] : text;
    function walk(node) {
      for (var i = 0; i < node.childNodes.length; i++) {
        var child = node.childNodes[i];
        if (child.nodeType !== 1) continue;
        var match = byId ? child.getAttribute('id') === wanted : child.localName === wanted;
        if (match) return child;
        var found = walk(child);
        if (found) return found;
      }
      return null;
    }
    return walk(this);
  };
  Element.prototype.querySelectorAll = function (selector) {
    var text = String(selector);
    var result = [];
    function walk(node) {
      for (var i = 0; i < node.childNodes.length; i++) {
        var child = node.childNodes[i];
        if (child.nodeType !== 1) continue;
        if (child.localName === text) result.push(child);
        walk(child);
      }
    }
    walk(this);
    return result;
  };
  Element.prototype.checkValidity = function () {
    return !this.hasAttribute('required') || String(this.value).length > 0;
  };
  Element.prototype.click = function () {
    return this.dispatchEvent(new MouseEvent('click', { bubbles: true, cancelable: true }));
  };
  Element.prototype.getContext = function (kind) {
    if (kind !== '2d') return null;
    if (this._context2d) return this._context2d;
    var canvas = this;
    this._context2d = {
      canvas: canvas,
      createImageData: function (w, h) { return { width: w, height: h, data: new Uint8ClampedArray(w * h * 4) }; },
      getImageData: function (x, y, w, h) { return { width: w, height: h, data: new Uint8ClampedArray(w * h * 4) }; },
      putImageData: function () {}
    };
    return this._context2d;
  };

  function MouseEvent(type, init) { InitEvent(this, type, init); }
  MouseEvent.prototype = Object.create(Event.prototype);

  function Document() {
    this._listeners = {};
    this.nodeType = 9;
    this.nodeName = '#document';
    this._elements = [];
    this.title = '';
    this.documentElement = new Element('html');
    this.body = new Element('body');
    this.documentElement.appendChild(this.body);
    this._elements.push(this.documentElement, this.body);
  }
  Document.prototype = Object.create(EventTarget.prototype);
  Document.prototype.constructor = Document;
  Document.prototype.createElement = function (tagName) {
    var element = new Element(tagName);
    this._elements.push(element);
    return element;
  };
  Document.prototype.createTextNode = function (text) {
    return { nodeType: 3, nodeValue: String(text), parentNode: null };
  };
  Document.prototype.createDocumentFragment = function () {
    var fragment = new Element('#document-fragment');
    fragment.nodeType = 11;
    return fragment;
  };
  Document.prototype.getElementById = function (id) {
    for (var i = 0; i < this._elements.length; i++) {
      if (this._elements[i].getAttribute('id') === String(id)) return this._elements[i];
    }
    return null;
  };
  Document.prototype.querySelector = function (selector) {
    return this.documentElement.querySelector(selector);
  };
  Document.prototype.querySelectorAll = function (selector) {
    return this.documentElement.querySelectorAll(selector);
  };

  function Storage() { this._data = {}; }
  Storage.prototype.getItem = function (key) {
    key = String(key);
    return key in this._data ? this._data[key] : null;
  };
  Storage.prototype.setItem = function (key, value) { this._data[String(key)] = String(value); };
  Storage.prototype.removeItem = function (key) { delete this._data[String(key)]; };
  Storage.prototype.clear = function () { this._data = {}; };
  Storage.prototype.key = function (index) { return Object.keys(this._data)[index] || null; };
  Object.defineProperty(Storage.prototype, 'length', {
    get: function () { return Object.keys(this._data).length; }
  });

  function URLSearchParams(init) {
    this._pairs = [];
    var self = this;
    if (typeof init === 'string') {
      init.replace('?', '').split('&').forEach(function (pair) {
        if (!pair) return;
        var parts = pair.split('=');
        self._pairs.push([parts[0], parts.slice(1).join('=')]);
      });
    } else if (init && typeof init.length === 'number') {
      for (var i = 0; i < init.length; i++) {
        var entry = init[i];
        self._pairs.push([String(entry[0]), String(entry[1])]);
      }
    } else if (init && typeof init === 'object') {
      Object.keys(init).forEach(function (key) { self._pairs.push([key, String(init[key])]); });
    }
  }
  URLSearchParams.prototype.append = function (key, value) { this._pairs.push([String(key), String(value)]); };
  URLSearchParams.prototype.get = function (key) {
    for (var i = 0; i < this._pairs.length; i++) if (this._pairs[i][0] === String(key)) return this._pairs[i][1];
    return null;
  };
  URLSearchParams.prototype.getAll = function (key) {
    var result = [];
    for (var i = 0; i < this._pairs.length; i++) if (this._pairs[i][0] === String(key)) result.push(this._pairs[i][1]);
    return result;
  };
  URLSearchParams.prototype.has = function (key) { return this.get(key) !== null; };
  URLSearchParams.prototype.set = function (key, value) {
    var result = [], done = false;
    for (var i = 0; i < this._pairs.length; i++) {
      if (this._pairs[i][0] === String(key)) { if (!done) { result.push([String(key), String(value)]); done = true; } }
      else result.push(this._pairs[i]);
    }
    if (!done) result.push([String(key), String(value)]);
    this._pairs = result;
  };
  URLSearchParams.prototype.toString = function () {
    return this._pairs.map(function (pair) {
      return pair[0] + '=' + pair[1];
    }).join('&');
  };
  URLSearchParams.prototype.forEach = function (callback) {
    for (var i = 0; i < this._pairs.length; i++) callback(this._pairs[i][1], this._pairs[i][0], this);
  };

  function URL(href) {
    href = String(href);
    var hashParts = href.split('#');
    this.hash = hashParts.length > 1 ? '#' + hashParts[1] : '';
    var queryParts = hashParts[0].split('?');
    var search = queryParts.length > 1 ? '?' + queryParts[1] : '';
    var base = queryParts[0];
    this.href = base + search + this.hash;
    var schemeParts = base.split('://');
    var rest = schemeParts[schemeParts.length - 1];
    var segments = rest.split('/');
    this.origin = schemeParts[0] + '://' + segments[0];
    this.pathname = '/' + segments.slice(1).join('/');
    this.search = search;
    this.searchParams = new URLSearchParams(search);
  }
  URL.prototype.toString = function () { return this.href; };

  function Headers(init) { this._map = {}; var self = this; if (init) Object.keys(init).forEach(function (k) { self.set(k, init[k]); }); }
  Headers.prototype.get = function (name) { var key = String(name); return key in this._map ? this._map[key] : null; };
  Headers.prototype.set = function (name, value) { this._map[String(name)] = String(value); };
  Headers.prototype.has = function (name) { return String(name) in this._map; };
  Headers.prototype.delete = function (name) { delete this._map[String(name)]; };

  function Response(body, init) {
    this._body = body === undefined ? '' : body;
    this.status = init && init.status ? init.status : 200;
    this.ok = this.status >= 200 && this.status < 300;
    this.headers = new Headers(init && init.headers);
  }
  Response.prototype.text = function () { return Promise.resolve(String(this._body)); };
  Response.prototype.json = function () { return Promise.resolve(JSON.parse(this._body)); };

  function AbortController() {
    var self = this;
    this.signal = new EventTarget();
    this.signal.aborted = false;
    this.signal.reason = undefined;
    this.abort = function (reason) {
      if (self.signal.aborted) return;
      self.signal.aborted = true;
      self.signal.reason = reason;
      self.signal.dispatchEvent(new Event('abort'));
    };
  }

  function MutationObserver(callback) { this._callback = callback; this._targets = []; }
  MutationObserver.prototype.observe = function (target) { this._targets.push(target); };
  MutationObserver.prototype.takeRecords = function () { return []; };
  MutationObserver.prototype.disconnect = function () { this._targets = []; };

  function CustomRegistry() { this._definitions = {}; }
  CustomRegistry.prototype.define = function (name, constructor) { this._definitions[String(name)] = constructor; };
  CustomRegistry.prototype.get = function (name) { return this._definitions[String(name)] || undefined; };

  var document = new Document();
  root.document = document;
  root.window = root;
  root.self = root;
  root.globalThis = root;
  root.Event = Event;
  root.CustomEvent = CustomEvent;
  root.MouseEvent = MouseEvent;
  root.EventTarget = EventTarget;
  root.Element = Element;
  root.HTMLElement = Element;
  root.HTMLInputElement = Element;
  root.HTMLCanvasElement = Element;
  root.Node = Element;
  root.localStorage = new Storage();
  root.sessionStorage = new Storage();
  root.URL = URL;
  root.URLSearchParams = URLSearchParams;
  root.Headers = Headers;
  root.Response = Response;
  root.AbortController = AbortController;
  root.MutationObserver = MutationObserver;
  root.customElements = new CustomRegistry();
  root.navigator = { userAgent: 'JsDiffShim/1.0', language: 'en-US' };
  root.location = { href: 'https://example.test/', origin: 'https://example.test', pathname: '/', search: '', hash: '' };
  root.history = {
    length: 1,
    state: null,
    pushState: function (state, title, url) { this.state = state; this.length++; root.location.href = url || root.location.href; },
    replaceState: function (state, title, url) { this.state = state; root.location.href = url || root.location.href; }
  };
  root.performance = { now: function () { return 0; } };
  function joinTwo(a, b) {
    if (b === undefined) return String(a);
    return String(a) + ' ' + String(b);
  }
  root.console = {
    logs: [],
    log: function (a, b) { this.logs.push(joinTwo(a, b)); },
    warn: function (a, b) { this.logs.push(joinTwo(a, b)); },
    error: function (a, b) { this.logs.push(joinTwo(a, b)); }
  };
  root.queueMicrotask = function (callback) { Promise.resolve().then(callback); };
  root.setTimeout = function (callback) { Promise.resolve().then(callback); return 1; };
  root.clearTimeout = function () {};
  root.setInterval = function () { return 1; };
  root.clearInterval = function () {};
  root.requestAnimationFrame = function (callback) { Promise.resolve().then(callback); return 1; };
  root.cancelAnimationFrame = function () {};
  root.fetch = function (url) { return Promise.resolve(new Response('{"ok":true,"url":"' + url + '"}')); };
  root.addEventListener = EventTarget.prototype.addEventListener;
  root.removeEventListener = EventTarget.prototype.removeEventListener;
  root.dispatchEvent = EventTarget.prototype.dispatchEvent;
  root._listeners = {};
