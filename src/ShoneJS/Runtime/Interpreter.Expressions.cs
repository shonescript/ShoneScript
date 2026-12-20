// Copyright (c) 2026 Shone
// SPDX-License-Identifier: MIT

using Sdcb.Arithmetic;
using System.Runtime.CompilerServices;
using System.Text;
using ShoneJs.Parsing;

namespace ShoneJs.Runtime;

public sealed partial class Interpreter
{
    private DerivedConstructorContext? _derivedConstructor;

    private sealed class DerivedConstructorContext(JsValue receiver, Func<JsValue[], JsValue> initializeSuper)
    {
        internal JsValue Receiver = receiver;
        internal readonly Func<JsValue[], JsValue> InitializeSuper = initializeSuper;
        internal bool Initialized;
    }

    private JsValue Eval(Expr expression)
    {
        // Calls often occur in long chains of comma expressions and conditionals.
        // Dispatch them here rather than retaining the general evaluator frame on
        // each call. The selected/tail expression still consumes its own step.
        while (true)
        {
            ConsumeStep();
            switch (expression)
            {
                case CallExpr call:
                    return Call(call.Target, call.Arguments);
                case ConditionalExpr condition:
                    expression = Eval(condition.Test).ToBoolean() ? condition.Then : condition.Else;
                    continue;
                case SequenceExpr sequence:
                    if (sequence.Expressions.Count == 0) return JsValue.Undefined;
                    for (var i = 0; i < sequence.Expressions.Count - 1; i++) Eval(sequence.Expressions[i]);
                    expression = sequence.Expressions[^1];
                    continue;
                default:
                    return EvalOther(expression);
            }
        }
    }

    private JsValue EvalOther(Expr expression) => expression switch
    {
        LiteralExpr literal => literal.Value switch
        {
            null => JsValue.Null,
            string text => JsValue.From(text),
            bool flag => JsValue.From(flag),
            double number => JsValue.From(number),
            JsValue value => value,
            _ => throw new NotSupportedException("Unsupported literal")
        },
        BigIntExpr integer => JsValue.From(integer.Value),
        RegExpLiteralExpr { Definition: { } definition } => _regularExpressions.CreateLiteral(definition),
        RegExpLiteralExpr regex => _regularExpressions.CreateLiteral(regex.Pattern, regex.Flags),
        ThisExpr => GetThis(),
        NewTargetExpr => JsValue.Undefined,
        PrivateNameExpr privateName => ResolvePrivateName(privateName.Name),
        SuperExpr => throw JsException.ReferenceError("super is not available here"),
        SuperCallExpr superCall => CallSuperConstructor(superCall),
        SuperMemberExpr member => Resolve(member).Read(),
        ClassExpr @class => MakeClass(@class),
        ImportMetaExpr => JsValue.From(_activeModule!.Meta),
        IdentifierExpr or MemberExpr or OptionalChainExpr => Resolve(expression).Read(),
        TemplateExpr template => Interpolate(template),
        TaggedTemplateExpr tagged => TaggedTemplate(tagged),
        SpreadExpr spread => Eval(spread.Value),
        DynamicImportExpr import => ImportModule(Eval(import.Specifier), import.Options is null ? JsValue.Undefined : Eval(import.Options)),
        SyntaxOnlyExpr => JsValue.Null,
        UnaryExpr unary => Unary(unary),
        BinaryExpr binary => Binary(binary),
        AssignExpr assignment => Assign(assignment.Target, assignment.Value),
        DestructuringAssignExpr assignment => AssignDestructuring(assignment.Pattern, Eval(assignment.Value)),
        CompoundAssignExpr assignment => Assign(assignment.Target, assignment.Value, assignment.Op),
        UpdateExpr update => Update(update),
        NewExpr call => Construct(call),
        FunctionExpr function => MakeFunction(function.Parameters, function.Body, _env, function.Name, function.IsMethod,
            isAsync: function.IsAsync, isGenerator: function.IsGenerator, restParameterIndex: function.RestParameterIndex,
            firstDefaultParameterIndex: function.FirstDefaultParameterIndex, parameterDefaults: function.ParameterDefaults,
            parameterPatterns: function.ParameterPatterns, sourceText: function.SourceText),
        ArrowFunctionExpr arrow => MakeFunction(arrow.Parameters.Select(parameter => parameter.Name).ToList(), arrow.BlockBody,
            _env, lexicalThis: _this, lexicalDerivedThis: _derivedConstructor, expressionBody: arrow.ExpressionBody, isAsync: arrow.IsAsync,
            restParameterIndex: arrow.RestParameterIndex, firstDefaultParameterIndex: arrow.FirstDefaultParameterIndex,
            parameterDefaults: arrow.Parameters.Select(parameter => parameter.Default).ToArray(), hasArgumentsBinding: false,
            parameterPatterns: arrow.Parameters.Select(parameter => parameter.Pattern ?? new IdentifierBindingPattern(parameter.Name)).ToArray(),
            sourceText: arrow.SourceText),
        ArrayExpr array => MakeArray(array),
        ObjectExpr obj => MakeObject(obj),
        DocumentExpr document => MakeDocument(document),
        YieldExpr => throw JsException.TypeError("yield requires an executing generator"),
        TypeAssertionExpr assertion => Eval(assertion.Expression),
        SatisfiesExpr satisfies => Eval(satisfies.Expression),
        NonNullExpr assertion => Eval(assertion.Expression),
        _ => throw new NotSupportedException($"Unsupported expression {expression.GetType().Name}")
    };

    private JsValue GetThis()
    {
        if (_derivedConstructor is { Initialized: false })
            throw JsException.ReferenceError("Must call super constructor before accessing 'this'");
        return _derivedConstructor is { Initialized: true } derived ? derived.Receiver : _this;
    }

    private Reference ResolveSuperMember(SuperMemberExpr member)
    {
        var binding = _env.ResolveBinding("__shone_super_base", out _);
        if (binding is null) throw JsException.ReferenceError("super is not available here");
        var baseObject = binding.Read("super").ObjectValue ?? throw JsException.TypeError("Cannot read super property");
        var key = Builtins.ObjectBuiltins.ToPropertyKey(Eval(member.Key));
        return new Reference(ReferenceKind.SuperMember, this, key, value: JsValue.From(baseObject), superReceiver: GetThis());
    }

    private JsValue MakeClass(ClassExpr definition)
    {
        var superValue = definition.SuperClass is null ? JsValue.Undefined : Eval(definition.SuperClass);
        JsFunction? superConstructor = null;
        if (definition.SuperClass is not null && superValue.Type != JsType.Null)
        {
            superConstructor = superValue.Data as JsFunction;
            if (superConstructor is null || !superConstructor.IsConstructor)
                throw JsException.TypeError("Class extends value is not a constructor or null");
        }

        JsObject? superPrototype = definition.SuperClass is null ? _objectPrototype : null;
        if (superConstructor is not null)
        {
            var prototypeValue = superConstructor.Get("prototype");
            if (prototypeValue.Type != JsType.Null && prototypeValue.Data is not JsObject)
                throw JsException.TypeError("Superclass prototype must be an object or null");
            superPrototype = prototypeValue.Data as JsObject;
        }
        var classScope = new EnvironmentRecord(_env);
        if (definition.Name is not null) classScope.Create(definition.Name, mutable: false, lexical: true);
        var privateSlots = new Dictionary<string, PrivateNameSlot>(StringComparer.Ordinal);
        foreach (var element in definition.Elements.Where(element => element.IsPrivate))
        {
            var name = ((PrivateNameExpr)element.Key).Name;
            var slot = new PrivateNameSlot(name);
            if (!privateSlots.TryAdd(name, slot)) continue;
            classScope.Declare(PrivateBindingName(name), JsValue.From(slot));
        }
        var instancePrototype = new JsObject { Prototype = superPrototype };
        var instanceFieldScope = new EnvironmentRecord(classScope);
        var staticFieldScope = new EnvironmentRecord(classScope);
        var instanceSuperBase = definition.SuperClass is null ? JsValue.From(_objectPrototype)
            : superPrototype is null ? JsValue.Null : JsValue.From(superPrototype);
        var staticSuperBase = definition.SuperClass is null ? JsValue.From(_objectPrototype)
            : superConstructor is null ? JsValue.Null : JsValue.From(superConstructor);
        instanceFieldScope.Declare("__shone_super_base", instanceSuperBase);
        staticFieldScope.Declare("__shone_super_base", staticSuperBase);
        JsFunction? constructor = null;
        List<(JsPropertyKey Key, JsValue Method)> staticMethods = [];
        List<(JsPropertyKey Key, PropertyDescriptor Descriptor)> staticAccessors = [];
        List<(PrivateNameSlot Slot, JsValue Method)> instancePrivateMethods = [];
        List<(PrivateNameSlot Slot, JsValue Method)> staticPrivateMethods = [];
        List<PrivateNameSlot> instancePrivateAccessors = [];
        List<PrivateNameSlot> staticPrivateAccessors = [];
        var elementKeys = new Dictionary<ClassElement, (JsPropertyKey Key, PrivateNameSlot? PrivateSlot)>(ReferenceEqualityComparer.Instance);
        foreach (var element in definition.Elements)
        {
            ConsumeStep();
            var privateSlot = element.IsPrivate ? privateSlots[((PrivateNameExpr)element.Key).Name] : null;
            var key = privateSlot is null ? Builtins.ObjectBuiltins.ToPropertyKey(Eval(element.Key)) : string.Empty;
            elementKeys[element] = (key, privateSlot);
            if (element.Method is { } method)
            {
                if (element.IsConstructor)
                {
                    var constructorScope = new EnvironmentRecord(classScope);
                    constructorScope.Declare("__shone_super_base", instanceSuperBase);
                    constructor = MakeFunction(method.Parameters, method.Body, constructorScope, isMethod: true,
                        restParameterIndex: method.RestParameterIndex, firstDefaultParameterIndex: method.FirstDefaultParameterIndex, isGenerator: method.IsGenerator,
                        parameterDefaults: method.ParameterDefaults, parameterPatterns: method.ParameterPatterns, isClassMethod: true,
                        isDerivedConstructor: definition.SuperClass is not null).Data as JsFunction;
                    continue;
                }
                var methodScope = new EnvironmentRecord(classScope);
                var superBase = element.IsStatic
                    ? definition.SuperClass is null ? JsValue.From(_objectPrototype) : superConstructor is null ? JsValue.Null : JsValue.From(superConstructor)
                    : definition.SuperClass is null ? JsValue.From(_objectPrototype) : superPrototype is null ? JsValue.Null : JsValue.From(superPrototype);
                methodScope.Declare("__shone_super_base", superBase);
                // A method's name property is not a lexical binding in its body.
                var value = MakeFunction(method.Parameters, method.Body, methodScope, isMethod: true,
                    isAsync: method.IsAsync, isGenerator: method.IsGenerator, restParameterIndex: method.RestParameterIndex, firstDefaultParameterIndex: method.FirstDefaultParameterIndex,
                    parameterDefaults: method.ParameterDefaults, parameterPatterns: method.ParameterPatterns, isClassMethod: true, sourceText: method.SourceText,
                    displayName: privateSlot?.Name ?? key.String ?? $"[Symbol.{key.Symbol!.Description}]");
                if (privateSlot is not null)
                {
                    if (element.AccessorKind is ObjectPropertyKind.Getter or ObjectPropertyKind.Setter)
                    {
                        if (element.AccessorKind == ObjectPropertyKind.Getter) privateSlot.Getter = value;
                        else privateSlot.Setter = value;
                        var accessors = element.IsStatic ? staticPrivateAccessors : instancePrivateAccessors;
                        if (!accessors.Contains(privateSlot)) accessors.Add(privateSlot);
                    }
                    else
                        (element.IsStatic ? staticPrivateMethods : instancePrivateMethods).Add((privateSlot, value));
                    continue;
                }
                if (element.AccessorKind is ObjectPropertyKind.Getter or ObjectPropertyKind.Setter)
                {
                    var accessor = element.AccessorKind == ObjectPropertyKind.Getter
                        ? new PropertyDescriptor { Get = value, Enumerable = false, Configurable = true }
                        : new PropertyDescriptor { Set = value, Enumerable = false, Configurable = true };
                    if (element.IsStatic) staticAccessors.Add((key, accessor));
                    else instancePrototype.DefineOwnProperty(key, accessor);
                }
                else if (element.IsStatic) staticMethods.Add((key, value));
                else instancePrototype.DefineOwnProperty(key, PropertyDescriptor.Data(value, writable: true, enumerable: false, configurable: true));
            }
        }

        JsValue classValue = JsValue.Undefined;
        var classFunction = new JsFunction(_ => throw JsException.TypeError("Class constructor cannot be invoked without 'new'"), constructor?.Arity ?? 0)
        {
            ScriptConstruct = (arguments, newTarget) =>
            {
                var prototype = newTarget.Get("prototype").Data as JsObject ?? instancePrototype;
                var receiver = JsValue.From(new JsObject { Prototype = prototype });
                var result = Initialize(receiver, arguments, newTarget);
                return result.Data is JsObject ? result : receiver;
            },
            SourceText = definition.SourceText,
            ScriptInitialize = Initialize
        };
        classFunction.DefineOwnProperty("prototype", PropertyDescriptor.Data(JsValue.From(instancePrototype), writable: false));
        classFunction.DefineOwnProperty("name", PropertyDescriptor.Data(JsValue.From(definition.Name ?? string.Empty), configurable: true));
        classFunction.Prototype = superConstructor ?? _functionPrototype;
        instancePrototype.DefineOwnProperty("constructor", PropertyDescriptor.Data(JsValue.From(classFunction), writable: true, configurable: true));
        foreach (var (key, method) in staticMethods)
            classFunction.DefineOwnProperty(key, PropertyDescriptor.Data(method, writable: true, enumerable: false, configurable: true));
        foreach (var (key, accessor) in staticAccessors)
            classFunction.DefineOwnProperty(key, accessor);
        classValue = JsValue.From(classFunction);
        if (definition.Name is not null) classScope.Initialize(definition.Name, classValue);

        JsValue Initialize(JsValue receiver, JsValue[] arguments, JsFunction newTarget)
        {
            if (definition.SuperClass is not null && superConstructor is null)
                throw JsException.TypeError("Superclass is not a constructor");
            if (definition.SuperClass is not null && constructor is not null)
            {
                var previous = _derivedConstructor;
                DerivedConstructorContext? context = null;
                context = new DerivedConstructorContext(JsValue.Undefined, superArguments => InitializeSuper(context!, superArguments, newTarget));
                _derivedConstructor = context;
                try
                {
                    var result = constructor.Call(JsValue.Undefined, arguments);
                    if (result.ObjectValue is not null) return result;
                    if (result.Type != JsType.Undefined) throw JsException.TypeError("Derived constructors may only return object or undefined");
                    if (!context.Initialized) throw JsException.ReferenceError("Must call super constructor before accessing 'this' or returning from derived constructor");
                    return context.Receiver;
                }
                finally { _derivedConstructor = previous; }
            }

            if (superConstructor?.ScriptInitialize is { } baseInitialize)
            {
                var baseResult = baseInitialize(receiver, arguments, newTarget);
                if (baseResult.ObjectValue is not null) receiver = baseResult;
            }
            else if (superConstructor is not null)
                receiver = superConstructor.Construct(arguments, newTarget);
            InitializeInstanceElements(receiver);
            var previousThis = _this;
            var previousEnv = _env;
            _this = receiver;
            _env = instanceFieldScope;
            try { return constructor?.Call(receiver, arguments) ?? receiver; }
            finally { _this = previousThis; _env = previousEnv; }
        }

        void InitializeInstanceElements(JsValue receiver)
        {
            if (receiver.ObjectValue is { } initializedInstance)
            {
                foreach (var (slot, method) in instancePrivateMethods)
                    initializedInstance.InitializePrivate(slot, method, writable: false);
                foreach (var slot in instancePrivateAccessors)
                    initializedInstance.InitializePrivate(slot, JsValue.Undefined, writable: false);
            }
            var previousThis = _this;
            var previousEnv = _env;
            var previousDerived = _derivedConstructor;
            _derivedConstructor = null;
            _this = receiver;
            _env = instanceFieldScope;
            try
            {
                foreach (var field in definition.Elements.Where(element => element.Method is null && !element.IsStatic))
                {
                    ConsumeStep();
                    var (key, privateSlot) = elementKeys[field];
                    if (receiver.ObjectValue is { } instance && privateSlot is not null)
                        instance.InitializePrivate(privateSlot, JsValue.Undefined);
                    var value = field.Initializer is null ? JsValue.Undefined : Eval(field.Initializer);
                    if (receiver.ObjectValue is { } target)
                    {
                        if (privateSlot is not null) target.SetPrivate(privateSlot, value);
                        else target.DefineOwnProperty(key, PropertyDescriptor.Data(value, writable: true, enumerable: true, configurable: true));
                    }
                }
            }
            finally { _this = previousThis; _env = previousEnv; _derivedConstructor = previousDerived; }
        }

        JsValue InitializeSuper(DerivedConstructorContext context, JsValue[] superArguments, JsFunction newTarget)
        {
            if (context.Initialized) throw JsException.ReferenceError("Super constructor may only be called once");
            var baseReceiver = JsValue.From(new JsObject { Prototype = newTarget.Get("prototype").Data as JsObject ?? instancePrototype });
            var baseResult = superConstructor!.ScriptInitialize is { } initialize
                ? initialize(baseReceiver, superArguments, newTarget)
                : superConstructor.Construct(superArguments, newTarget);
            if (baseResult.ObjectValue is not null) baseReceiver = baseResult;
            context.Receiver = baseReceiver;
            context.Initialized = true;
            _this = baseReceiver;
            InitializeInstanceElements(baseReceiver);
            return baseReceiver;
        }

        var savedThis = _this;
        var savedEnv = _env;
        _this = classValue;
        _env = staticFieldScope;
        try
        {
            foreach (var (slot, method) in staticPrivateMethods)
                classFunction.InitializePrivate(slot, method, writable: false);
            foreach (var slot in staticPrivateAccessors)
                classFunction.InitializePrivate(slot, JsValue.Undefined, writable: false);
            foreach (var field in definition.Elements.Where(element => element.IsStatic &&
                         (element.StaticBlockBody is not null || element.Method is null)))
            {
                ConsumeStep();
                if (field.StaticBlockBody is { } staticBlock)
                {
                    var previousBlockEnv = _env;
                    _env = new EnvironmentRecord(staticFieldScope);
                    try
                    {
                        PrepareScope(staticBlock.Body, _env, functionScope: true);
                        ExecuteList(staticBlock.Body);
                    }
                    finally { _env = previousBlockEnv; }
                    continue;
                }
                var (key, privateSlot) = elementKeys[field];
                if (privateSlot is not null) classFunction.InitializePrivate(privateSlot, JsValue.Undefined);
                var value = field.Initializer is null ? JsValue.Undefined : Eval(field.Initializer);
                if (privateSlot is not null) classFunction.SetPrivate(privateSlot, value);
                else classFunction.DefineOwnProperty(key, PropertyDescriptor.Data(value, writable: true, enumerable: true, configurable: true));
            }
        }
        finally { _this = savedThis; _env = savedEnv; }
        return classValue;
    }

    private JsValue CallSuperConstructor(SuperCallExpr expression)
    {
        var context = _derivedConstructor ?? throw JsException.ReferenceError("super() is only valid in a derived constructor");
        var arguments = EvaluateArguments(expression.Arguments.ToList());
        return context.InitializeSuper(arguments);
    }

    private static string PrivateBindingName(string name) => "\u0001private:" + name;

    private JsValue ResolvePrivateName(string name)
    {
        var bindingName = PrivateBindingName(name);
        var binding = _env.ResolveBinding(bindingName, out _) ??
            throw JsException.ReferenceError($"Private name '#{name}' is not defined");
        return binding.Read(bindingName);
    }

    private JsValue Interpolate(TemplateExpr template)
    {
        var builder = new StringBuilder();
        for (var i = 0; i < template.Quasis.Count; i++)
        {
            builder.Append(template.Quasis[i].Cooked);
            if (i < template.Expressions.Count)
                builder.Append(AbstractOperations.ToPrimitive(Eval(template.Expressions[i]), preferString: true).ToJsString());
        }
        return JsValue.From(builder.ToString());
    }

    private readonly ConditionalWeakTable<TaggedTemplateExpr, JsArray> _templateSites = new();

    private JsValue TaggedTemplate(TaggedTemplateExpr tagged)
    {
        var reference = IsReference(tagged.Tag) ? Resolve(tagged.Tag) : ValueReference(Eval(tagged.Tag));
        var tag = reference.Read();
        var args = new JsValue[1 + tagged.Template.Expressions.Count];
        if (!_templateSites.TryGetValue(tagged, out var strings))
            _templateSites.Add(tagged, strings = MakeTemplateObject(tagged));
        args[0] = JsValue.From(strings);
        for (var i = 0; i < tagged.Template.Expressions.Count; i++) args[i + 1] = Eval(tagged.Template.Expressions[i]);
        if (tag.Data is not JsFunction { IsCallable: true } function) throw JsException.TypeError("Tagged template target is not callable");
        return function.Call(reference.Receiver, args);
    }

    private JsArray MakeTemplateObject(TaggedTemplateExpr site)
    {
        // Each template site has one frozen cooked array and one frozen raw array per realm.
        var strings = new JsArray { Prototype = _arrayPrototype };
        var raw = new JsArray { Prototype = _arrayPrototype };
        foreach (var quasi in site.Template.Quasis)
        {
            ConsumeStep();
            strings.Add(JsValue.From(quasi.Cooked));
            raw.Add(JsValue.From(quasi.Raw));
        }
        var rawValue = Builtins.ObjectBuiltins.SetIntegrityLevel(JsValue.From(raw), freeze: true);
        strings.DefineOwnProperty("raw", PropertyDescriptor.Data(rawValue));
        Builtins.ObjectBuiltins.SetIntegrityLevel(JsValue.From(strings), freeze: true);
        return strings;
    }

    private enum ReferenceKind { Value, Binding, GlobalBinding, GlobalProperty, WithBinding, Member, SuperMember, PrivateMember }

    private readonly struct Reference(ReferenceKind kind, Interpreter? interpreter = null, JsPropertyKey? key = null,
        EnvironmentRecord.Binding? binding = null, JsValue value = default, JsValue superReceiver = default, PrivateNameSlot? privateName = null)
    {
        public JsValue Receiver => kind switch { ReferenceKind.WithBinding => value, ReferenceKind.Member or ReferenceKind.PrivateMember => value, ReferenceKind.SuperMember => superReceiver, _ => JsValue.Undefined };

        public JsValue Read() => kind switch
        {
            ReferenceKind.Value => value,
            ReferenceKind.Binding => binding!.Read(key!.Value.String!),
            ReferenceKind.GlobalBinding or ReferenceKind.GlobalProperty => interpreter!.GetGlobal(key!.Value.String!),
            ReferenceKind.WithBinding => value.ObjectValue!.Get(key!.Value, value),
            ReferenceKind.SuperMember => value.ObjectValue!.Get(key!.Value, superReceiver),
            ReferenceKind.PrivateMember => value.ObjectValue is { } privateObject
                ? privateObject.GetPrivate(privateName!)
                : throw JsException.TypeError($"Cannot read private member '#{privateName!.Name}' from a non-object"),
            _ => value.ObjectValue is { } obj ? obj.Get(key!.Value, value) : interpreter!._primitives.GetProperty(value, key!.Value)
        };

        public void Write(JsValue result)
        {
            switch (kind)
            {
                case ReferenceKind.Binding:
                    binding!.Write(key!.Value.String!, result);
                    break;
                case ReferenceKind.GlobalBinding:
                    interpreter!.WriteBinding(interpreter._global, key!.Value.String!, result);
                    break;
                case ReferenceKind.GlobalProperty:
                    if (interpreter!._strict && !interpreter._globalObject.HasProperty(key!.Value))
                        throw JsException.ReferenceError($"'{key}' is not defined");
                    interpreter._globalObject.Set(key!.Value, result);
                    break;
                case ReferenceKind.WithBinding:
                    value.ObjectValue!.Set(key!.Value, result, value);
                    break;
                case ReferenceKind.Member:
                    if ((value.ObjectValue is not { } obj || !obj.Set(key!.Value, result, value)) && interpreter!._strict)
                        throw JsException.TypeError($"Cannot assign to property '{key}'");
                    break;
                case ReferenceKind.SuperMember:
                    if ((value.ObjectValue is not { } superBase || !superBase.Set(key!.Value, result, superReceiver)) && interpreter!._strict)
                        throw JsException.TypeError($"Cannot assign to super property '{key}'");
                    break;
                case ReferenceKind.PrivateMember:
                    if (value.ObjectValue is not { } privateTarget)
                        throw JsException.TypeError($"Cannot write private member '#{privateName!.Name}' to a non-object");
                    privateTarget.SetPrivate(privateName!, result);
                    break;
                default:
                    throw new InvalidOperationException("Invalid assignment target");
            }
        }

        public bool Delete() => kind switch
        {
            ReferenceKind.Value => true,
            ReferenceKind.GlobalProperty => interpreter!._globalObject.Delete(key!.Value),
            ReferenceKind.WithBinding => value.ObjectValue?.Delete(key!.Value) ?? true,
            ReferenceKind.Member => value.ObjectValue?.Delete(key!.Value) ?? true,
            ReferenceKind.SuperMember => throw JsException.ReferenceError("Unsupported reference to 'super'"),
            ReferenceKind.PrivateMember => throw JsException.TypeError("Private fields cannot be deleted"),
            _ => false
        };
    }

    private Reference Resolve(Expr expression)
    {
        expression = UnwrapTypeExpression(expression);
        if (expression is IdentifierExpr identifier)
        {
            var name = identifier.Name;
            var binding = _env.ResolveBinding(name, out var environment);
            if (binding is null && environment?.WithBindingObject is { } withObject)
                return new Reference(ReferenceKind.WithBinding, this, name, value: JsValue.From(withObject));
            if (binding is null) return new Reference(ReferenceKind.GlobalProperty, this, name);
            if (environment == _global && !binding.Lexical) return new Reference(ReferenceKind.GlobalBinding, this, name);
            return new Reference(ReferenceKind.Binding, key: name, binding: binding);
        }
        if (expression is MemberExpr member) return MemberReference(Eval(member.Target), Eval(member.Key), member.Span.Start);
        if (expression is SuperMemberExpr superMember) return ResolveSuperMember(superMember);
        if (expression is OptionalChainExpr chain) return ResolveChain(chain);
        throw new InvalidOperationException("Invalid assignment target");
    }

    private Reference MemberReference(JsValue receiver, Expr keyExpression)
    {
        return MemberReference(receiver, Eval(keyExpression));
    }

    private Reference MemberReference(JsValue receiver, JsValue property, SourcePosition start = default)
    {
        if (property.Data is PrivateNameSlot privateName)
            return new Reference(ReferenceKind.PrivateMember, this, value: receiver, privateName: privateName);
        if (AbstractOperations.IsNullish(receiver))
        {
            var name = property.Data is string { Length: <= 80 } text && !text.Any(char.IsControl) ? $" '{text}'" : "";
            var location = start.Line > 0 ? $" at {start.Line}:{start.Column}" : "";
            throw JsException.TypeError($"Cannot access property{name} of {receiver.ToJsString()}{location}");
        }
        var key = Builtins.ObjectBuiltins.ToPropertyKey(property);
        return new Reference(ReferenceKind.Member, this, key, value: receiver);
    }

    private static bool IsReference(Expr expression) => UnwrapTypeExpression(expression) is IdentifierExpr or MemberExpr or SuperMemberExpr or OptionalChainExpr;

    private static Expr UnwrapTypeExpression(Expr expression)
    {
        while (true)
        {
            switch (expression)
            {
                case TypeAssertionExpr assertion: expression = assertion.Expression; break;
                case SatisfiesExpr satisfies: expression = satisfies.Expression; break;
                case NonNullExpr assertion: expression = assertion.Expression; break;
                default: return expression;
            }
        }
    }

    private Reference ResolveChain(OptionalChainExpr chain)
    {
        var current = IsReference(chain.Target) ? Resolve(chain.Target) : ValueReference(Eval(chain.Target));
        foreach (var segment in chain.Segments)
        {
            var value = current.Read();
            if (segment.Optional && AbstractOperations.IsNullish(value)) return ValueReference(JsValue.Undefined);
            current = segment switch
            {
                ChainMember member => MemberReference(value, member.Key),
                ChainCall call => ValueReference(InvokeChain(value, current.Receiver, call.Arguments, chain)),
                _ => throw new NotSupportedException($"Unsupported chain segment {segment.GetType().Name}")
            };
        }
        return current;
    }

    private JsValue InvokeChain(JsValue function, JsValue receiver, List<Expr> arguments, OptionalChainExpr chain)
    {
        var values = EvaluateArguments(arguments);
        if (function.ObjectValue is not JsFunction { IsCallable: true } callable) throw NotCallable(chain, function);
        return callable.Call(receiver, values);
    }

    private static Reference ValueReference(JsValue value) => new(ReferenceKind.Value, value: value);

    private static BindingPattern AssignmentBinding(Expr pattern) => pattern switch
    {
        ArrayExpr { AssignmentPattern: { } binding } => binding,
        ObjectExpr { AssignmentPattern: { } binding } => binding,
        _ => throw JsException.TypeError("Invalid destructuring assignment target")
    };

    private JsValue AssignDestructuring(Expr pattern, JsValue value) => BindPattern(AssignmentBinding(pattern), value).GetResult();

    private JsValue Assign(Expr target, Expr expression, TokenKind? op = null)
    {
        var reference = Resolve(target);
        JsValue value;
        if (op is null) value = Eval(expression);
        else
        {
            var current = reference.Read();
            switch (op.Value)
            {
                case TokenKind.AndAnd:
                    if (!current.ToBoolean()) return current;
                    value = Eval(expression);
                    break;
                case TokenKind.OrOr:
                    if (current.ToBoolean()) return current;
                    value = Eval(expression);
                    break;
                case TokenKind.NullishCoalescing:
                    if (!AbstractOperations.IsNullish(current)) return current;
                    value = Eval(expression);
                    break;
                default:
                    value = ApplyBinary(op.Value, current, Eval(expression));
                    break;
            }
        }
        reference.Write(value);
        return value;
    }

    private JsValue Update(UpdateExpr update) => Update(update, Resolve(update.Target));

    private static JsValue Update(UpdateExpr update, Reference reference)
    {
        var value = AbstractOperations.ToPrimitive(reference.Read());
        if (value.Type != JsType.BigInt) value = JsValue.From(value.ToNumber());
        var increment = update.Op == TokenKind.PlusPlus ? 1 : -1;
        var result = value.Type == JsType.BigInt ? JsValue.From((BigInt)value.Data! + increment) : JsValue.From(value.ToNumber() + increment);
        reference.Write(result);
        return update.Prefix ? result : value;
    }

    private JsValue Unary(UnaryExpr unary)
    {
        if (unary.Op == TokenKind.Typeof && UnwrapTypeExpression(unary.Value) is IdentifierExpr id && _env.ResolveBinding(id.Name, out var environment) is null && environment?.WithBindingObject is null && !_globalObject.HasProperty(id.Name))
            return JsValue.From("undefined");
        if (unary.Op == TokenKind.Delete)
        {
            var deleted = true;
            if (IsReference(unary.Value)) deleted = Resolve(unary.Value).Delete();
            else Eval(unary.Value);
            if (!deleted && _strict) throw JsException.TypeError("Cannot delete property");
            return JsValue.From(deleted);
        }
        var value = Eval(unary.Value);
        if (unary.Op is TokenKind.Plus or TokenKind.Minus or TokenKind.Tilde)
            value = AbstractOperations.ToPrimitive(value);
        return unary.Op switch
        {
            TokenKind.Bang => JsValue.From(!value.ToBoolean()),
            TokenKind.Minus when value.Type == JsType.BigInt => JsValue.From(-(BigInt)value.Data!),
            TokenKind.Minus => JsValue.From(-value.ToNumber()),
            TokenKind.Plus => JsValue.From(value.ToNumber()),
            TokenKind.Tilde when value.Type == JsType.BigInt => JsValue.From(~(BigInt)value.Data!),
            TokenKind.Tilde => JsValue.From((double)~ToInt32(value.ToNumber())),
            TokenKind.Void => JsValue.Undefined,
            TokenKind.Typeof => JsValue.From(value.Type switch { JsType.Null => "object", JsType.BigInt => "bigint", _ => value.Type.ToString().ToLowerInvariant() }),
            _ => throw new NotSupportedException($"Unsupported unary operator {unary.Op}")
        };
    }

    internal static int ToInt32(double value)
    {
        if (!double.IsFinite(value)) return 0;
        return unchecked((int)(long)(Math.Truncate(value) % 4_294_967_296d));
    }

    private JsValue Binary(BinaryExpr binary)
    {
        if (binary.Op == TokenKind.In && Eval(binary.Left).Data is PrivateNameSlot privateName)
        {
            var target = Eval(binary.Right);
            if (target.Data is not JsObject privateObject)
                throw JsException.TypeError("Right-hand side of 'in' must be an object");
            return JsValue.From(privateObject.HasPrivate(privateName));
        }
        var left = Eval(binary.Left);
        return binary.Op switch
        {
            TokenKind.AndAnd => left.ToBoolean() ? Eval(binary.Right) : left,
            TokenKind.OrOr => left.ToBoolean() ? left : Eval(binary.Right),
            TokenKind.NullishCoalescing => AbstractOperations.IsNullish(left) ? Eval(binary.Right) : left,
            _ => ApplyBinary(binary.Op, left, Eval(binary.Right))
        };
    }

    private static JsValue ApplyBinary(TokenKind op, JsValue left, JsValue right)
    {
        switch (op)
        {
            case TokenKind.StrictEqual: return JsValue.From(AbstractOperations.StrictEqual(left, right));
            case TokenKind.StrictNotEqual: return JsValue.From(!AbstractOperations.StrictEqual(left, right));
            case TokenKind.EqualEqual: return JsValue.From(AbstractOperations.LooseEqual(left, right));
            case TokenKind.NotEqual: return JsValue.From(!AbstractOperations.LooseEqual(left, right));
            case TokenKind.Instanceof: return JsValue.From(InstanceOf(left, right));
            case TokenKind.In:
                if (right.Data is not JsObject obj) throw JsException.TypeError("Right operand of 'in' must be an object");
                return JsValue.From(obj.HasProperty(Builtins.ObjectBuiltins.ToPropertyKey(left)));
            case TokenKind.Less or TokenKind.LessEqual or TokenKind.Greater or TokenKind.GreaterEqual:
                var order = Compare(left, right);
                return JsValue.From(op switch { TokenKind.Less => order < 0, TokenKind.LessEqual => order <= 0, TokenKind.Greater => order > 0, _ => order >= 0 });
        }
        left = AbstractOperations.ToPrimitive(left);
        right = AbstractOperations.ToPrimitive(right);
        if (op == TokenKind.Plus && (left.Type == JsType.String || right.Type == JsType.String))
            return JsValue.From(left.ToJsString() + right.ToJsString());
        if (left.Type == JsType.BigInt || right.Type == JsType.BigInt)
        {
            if (left.Data is not BigInt a || right.Data is not BigInt b) throw JsException.TypeError("Cannot mix BigInt and other numeric types");
            if (b.IsZero && op is TokenKind.Slash or TokenKind.Percent) throw JsException.RangeError("Division by zero");
            return JsValue.From(op switch
            {
                TokenKind.Plus => a + b, TokenKind.Minus => a - b, TokenKind.Star => a * b,
                TokenKind.Slash => a / b, TokenKind.Percent => a % b,
                TokenKind.BitwiseAnd => a & b,
                TokenKind.BitwiseOr => a | b,
                TokenKind.BitwiseXor => a ^ b,
                TokenKind.ShiftLeft => ShiftBigInt(a, b),
                TokenKind.ShiftRight => ShiftBigInt(a, -b),
                TokenKind.ShiftUnsignedRight => throw JsException.TypeError("BigInt does not support unsigned right shift"),
                TokenKind.Power => PowerBigInt(a, b),
                _ => throw new NotSupportedException($"Unsupported BigInt operator {op}")
            });
        }
        var x = left.ToNumber();
        var y = right.ToNumber();
        return JsValue.From(op switch
        {
            TokenKind.Plus => x + y, TokenKind.Minus => x - y, TokenKind.Star => x * y,
            TokenKind.Slash => x / y, TokenKind.Percent => x % y,
            TokenKind.BitwiseAnd => ToInt32(x) & ToInt32(y),
            TokenKind.BitwiseOr => ToInt32(x) | ToInt32(y),
            TokenKind.BitwiseXor => ToInt32(x) ^ ToInt32(y),
            TokenKind.ShiftLeft => ToInt32(x) << (ToInt32(y) & 31),
            TokenKind.ShiftRight => ToInt32(x) >> (ToInt32(y) & 31),
            TokenKind.ShiftUnsignedRight => unchecked((uint)ToInt32(x)) >> (ToInt32(y) & 31),
            TokenKind.Power => double.IsInfinity(y) && Math.Abs(x) == 1 ? double.NaN : Math.Pow(x, y),
            _ => throw new NotSupportedException($"Unsupported binary operator {op}")
        });
    }

    private const int MaximumBigIntResultBits = 16 * 1024 * 1024;

    private static BigInt ShiftBigInt(BigInt value, BigInt shift)
    {
        if (value.IsZero) return BigInt.Zero;
        if (shift <= -value.GetBitLength()) return value.Sign < 0 ? BigInt.MinusOne : BigInt.Zero;
        if (shift > MaximumBigIntResultBits - value.GetBitLength()) throw JsException.RangeError("BigInt result is too large");
        return shift.Sign < 0 ? value >> (int)-shift : value << (int)shift;
    }

    private static BigInt PowerBigInt(BigInt value, BigInt exponent)
    {
        if (exponent.Sign < 0) throw JsException.RangeError("BigInt exponent must be nonnegative");
        if (exponent.IsZero) return BigInt.One;
        if (value.IsZero || value.IsOne) return value;
        if (value == BigInt.MinusOne) return exponent.IsEven ? BigInt.One : BigInt.MinusOne;
        if (exponent * BigInt.Abs(value).GetBitLength() > MaximumBigIntResultBits)
            throw JsException.RangeError("BigInt result is too large");
        return BigInt.Pow(value, (uint)exponent);
    }

    private static int? Compare(JsValue left, JsValue right)
    {
        left = AbstractOperations.ToPrimitive(left);
        right = AbstractOperations.ToPrimitive(right);
        if (left.Type == JsType.String && right.Type == JsType.String)
            return string.CompareOrdinal((string)left.Data!, (string)right.Data!);
        if (left.Type == JsType.BigInt)
        {
            var x = (BigInt)left.Data!;
            if (right.Type == JsType.BigInt) return x.CompareTo((BigInt)right.Data!);
            if (right.Type == JsType.String)
                return AbstractOperations.TryParseBigInt((string)right.Data!, out var parsed) ? x.CompareTo(parsed) : null;
            return CompareIntegerAndNumber(x, right.ToNumber());
        }
        if (right.Type == JsType.BigInt) return -Compare(right, left);
        var first = left.ToNumber();
        var second = right.ToNumber();
        return double.IsNaN(first) || double.IsNaN(second) ? null : first.CompareTo(second);
    }

    private static int? CompareIntegerAndNumber(BigInt integer, double number)
    {
        if (double.IsNaN(number)) return null;
        if (double.IsPositiveInfinity(number)) return -1;
        if (double.IsNegativeInfinity(number)) return 1;
        var truncated = Math.Truncate(number);
        var order = integer.CompareTo(new BigInt(truncated));
        return order != 0 ? order : truncated.CompareTo(number);
    }

    private static bool InstanceOf(JsValue left, JsValue right)
    {
        if (right.Data is not JsObject callable) throw JsException.TypeError("Right operand of 'instanceof' is not callable");
        var method = callable.Get(new JsPropertyKey(JsSymbol.HasInstance), right);
        if (!AbstractOperations.IsNullish(method))
        {
            if (method.Data is not JsFunction { IsCallable: true } hasInstance) throw JsException.TypeError("@@hasInstance is not callable");
            return hasInstance.Call(right, [left]).ToBoolean();
        }
        if (right.Data is not JsFunction) throw JsException.TypeError("Right operand of 'instanceof' is not callable");
        return OrdinaryHasInstance(right, left);
    }

    internal static bool OrdinaryHasInstance(JsValue functionValue, JsValue value)
    {
        if (functionValue.Data is not JsFunction function) return false;
        if (function.BoundTarget is { } bound) return InstanceOf(value, JsValue.From(bound));
        if (value.Data is not JsObject instance) return false;
        if (function.Get("prototype").Data is not JsObject prototype) throw JsException.TypeError("Function prototype is not an object");
        for (var current = instance.GetPrototypeOf(); current is not null; current = current.GetPrototypeOf())
        {
            ChargeNativeWork();
            if (ReferenceEquals(current, prototype)) return true;
        }
        return false;
    }

    private JsValue Call(Expr target, List<Expr> arguments)
    {
        var reference = IsReference(target) ? Resolve(target) : ValueReference(Eval(target));
        var function = reference.Read();
        var directEval = target is IdentifierExpr { Name: "eval" } && function.Data is JsFunction eval && ReferenceEquals(eval, _evalFunction);
        var values = EvaluateArguments(arguments);
        if (directEval) return EvaluateEval(values.Length == 0 ? JsValue.Undefined : values[0], direct: true);
        if (function.ObjectValue is not JsFunction { IsCallable: true } callable) throw NotCallable(target, function);
        return callable.Call(reference.Receiver, values);
    }

    private static JsException NotCallable(Expr target, JsValue value, bool construct = false)
    {
        // Never re-evaluate computed keys or stringify arbitrary objects on the error path.
        static string Describe(Expr expression, int depth) => depth == 0 ? "…" : expression switch
        {
            IdentifierExpr id => id.Name.Length > 80 ? id.Name[..80] + "…" : id.Name,
            ThisExpr => "this",
            MemberExpr member => Describe(member.Target, depth - 1) + Key(member.Key),
            CallExpr call => Describe(call.Target, depth - 1) + "()",
            OptionalChainExpr chain => Describe(chain.Target, depth - 1) + string.Concat(chain.Segments.Take(8)
                .Select(s => s is ChainMember m ? Key(m.Key) : "()")),
            _ => "expression"
        };
        static string Key(Expr key) => key is LiteralExpr { Value: string name } && name.Length <= 80 && !name.Any(char.IsControl)
            ? "." + name : "[…]";
        var start = target.Span.Start;
        var expected = construct ? "a constructor" : "callable";
        return JsException.TypeError($"{Describe(target, 6)} is not {expected} ({value.Type}) at {start.Line}:{start.Column}");
    }

    private JsValue Construct(NewExpr expression)
    {
        var value = Eval(expression.Target);
        var args = EvaluateArguments(expression.Arguments);
        if (value.ObjectValue is not JsFunction { IsConstructor: true } constructor)
            throw NotCallable(expression.Target, value, construct: true);
        return constructor.Construct(args);
    }

    private JsValue[] EvaluateArguments(List<Expr> arguments)
    {
        if (arguments.Count == 0) return [];
        // Host functions can retain or mutate the array after the call.
        var values = new List<JsValue>(arguments.Count);
        foreach (var argument in arguments)
        {
            var value = Eval(argument is SpreadExpr spread ? spread.Value : argument);
            if (argument is SpreadExpr) ConsumeIterable(value, values.Add);
            else values.Add(value);
        }
        return values.ToArray();
    }

    private JsValue MakeArray(ArrayExpr array)
    {
        var obj = new JsArray { Prototype = _arrayPrototype };
        foreach (var item in array.Items)
        {
            if (item is ArrayHoleExpr) obj.Set("length", JsValue.From(obj.ArrayLength + 1d));
            else if (item is SpreadExpr spread) ConsumeIterable(Eval(spread.Value), obj.Add);
            else obj.Add(Eval(item));
        }
        return JsValue.From(obj);
    }

    private JsValue MakeObject(ObjectExpr expression)
    {
        var obj = new JsObject { Prototype = _objectPrototype };
        foreach (var property in expression.Properties)
        {
            if (property.Kind == ObjectPropertyKind.Spread)
            {
                SpreadProperties(obj, Eval(property.Value));
                continue;
            }
            var key = Builtins.ObjectBuiltins.ToPropertyKey(Eval(property.Key));
            DefineLiteralProperty(obj, key, Eval(property.Value), property.Kind);
        }
        return JsValue.From(obj);
    }

    private JsValue MakeDocument(DocumentExpr document)
    {
        var result = CreateDocumentObject(document);
        JsArray? children = null;
        foreach (var entry in document.Entries)
            AddDocumentEntry(result, ref children, entry.Key, Eval(entry.Value));
        if (children is not null) DefineLiteralProperty(result, "children", JsValue.From(children), ObjectPropertyKind.Data);
        return JsValue.From(result);
    }

    private JsObject CreateDocumentObject(DocumentExpr document)
    {
        var result = new JsObject { Prototype = _objectPrototype };
        DefineLiteralProperty(result, "type", JsValue.From(document.Type), ObjectPropertyKind.Data);
        if (document.Name is not null)
            DefineLiteralProperty(result, "name", JsValue.From(document.Name), ObjectPropertyKind.Data);
        return result;
    }

    private void AddDocumentEntry(JsObject result, ref JsArray? children, string? key, JsValue value)
    {
        if (key is null)
        {
            children ??= new JsArray { Prototype = _arrayPrototype };
            children.Add(value);
        }
        else DefineLiteralProperty(result, key, value, ObjectPropertyKind.Data);
    }

    private void SpreadProperties(JsObject target, JsValue value)
    {
        if (AbstractOperations.IsNullish(value)) return;
        var source = _primitives.ToObject(value, _objectPrototype);
        foreach (var key in source.OwnPropertyKeysIncludingSymbols())
        {
            ConsumeStep();
            if (source.GetOwnProperty(key)?.Enumerable == true)
                target.DefineOwnProperty(key, PropertyDescriptor.Data(source.Get(key), writable: true, enumerable: true, configurable: true));
        }
    }

    private static void DefineLiteralProperty(JsObject obj, JsPropertyKey key, JsValue value, ObjectPropertyKind kind)
    {
        if (kind == ObjectPropertyKind.Prototype)
        {
            if (value.Data is JsObject prototype) obj.SetPrototypeOf(prototype);
            else if (value.Type == JsType.Null) obj.SetPrototypeOf(null);
            return;
        }
        var descriptor = kind switch
        {
            ObjectPropertyKind.Getter => new PropertyDescriptor { Get = value, Enumerable = true, Configurable = true },
            ObjectPropertyKind.Setter => new PropertyDescriptor { Set = value, Enumerable = true, Configurable = true },
            _ => PropertyDescriptor.Data(value, writable: true, enumerable: true, configurable: true)
        };
        obj.DefineOwnProperty(key, descriptor);
    }
}
