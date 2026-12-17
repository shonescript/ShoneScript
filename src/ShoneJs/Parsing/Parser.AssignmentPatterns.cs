// Copyright (c) 2026 Shone
// SPDX-License-Identifier: MIT

namespace ShoneJs.Parsing;

public sealed partial class Parser
{
    // ShoneJS object initializers also form valid destructuring defaults when the
    // surrounding assignment or loop delimiter identifies the object as a target.

    private Expr AssignmentPattern(Expr expression, Token delimiter)
    {
        var pattern = ConvertTarget(expression, allowDefault: false);
        return expression switch
        {
            ArrayExpr array => array with { AssignmentPattern = pattern },
            ObjectExpr obj => obj with { AssignmentPattern = pattern },
            _ => throw Error("Expected destructuring target", delimiter)
        };

        BindingPattern ConvertTarget(Expr target, bool allowDefault = true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            switch (target)
            {
                case ArrayExpr array when !array.IsParenthesized:
                {
                    List<BindingPattern?> elements = [];
                    BindingPattern? rest = null;
                    foreach (var item in array.Items)
                    {
                        if (rest is not null) throw Error("Rest element must be last", delimiter);
                        if (item is SpreadExpr spread)
                        {
                            if (array.TrailingComma) throw Error("Unexpected comma after rest element", delimiter);
                            rest = ConvertTarget(spread.Value, allowDefault: false);
                        }
                        else elements.Add(item is ArrayHoleExpr ? null : ConvertTarget(item));
                    }
                    return new ArrayBindingPattern(elements, rest);
                }
                case ObjectExpr obj when !obj.IsParenthesized:
                {
                    List<ObjectBindingProperty> properties = [];
                    BindingPattern? rest = null;
                    foreach (var property in obj.Properties)
                    {
                        if (rest is not null) throw Error("Rest property must be last", delimiter);
                        if (property.Kind == ObjectPropertyKind.Spread)
                        {
                            if (obj.TrailingComma) throw Error("Unexpected comma after rest property", delimiter);
                            ValidateTarget(property.Value, delimiter);
                            rest = new AssignmentTargetPattern(property.Value);
                            continue;
                        }
                        if (property.Kind is not (ObjectPropertyKind.Data or ObjectPropertyKind.Prototype))
                            throw Error("Invalid assignment property", delimiter);
                        if (property.IsShoneInitializer && property.Key is LiteralExpr { Value: string initializerName })
                        {
                            var identifier = new IdentifierExpr(initializerName) { Span = property.Key.Span };
                            properties.Add(new ObjectBindingProperty(property.Key,
                                new DefaultBindingPattern(ConvertTarget(identifier, allowDefault: false), property.Value), Computed: true));
                        }
                        else
                        {
                            properties.Add(new ObjectBindingProperty(property.Key, ConvertTarget(property.Value), Computed: true));
                        }
                    }
                    return new ObjectBindingPattern(properties, rest);
                }
                case AssignExpr assign when allowDefault && !assign.IsParenthesized:
                    return new DefaultBindingPattern(ConvertTarget(assign.Target, false), assign.Value);
                case DestructuringAssignExpr assign when allowDefault && !assign.IsParenthesized:
                    return new DefaultBindingPattern(ConvertTarget(assign.Pattern, false), assign.Value);
                default:
                    ValidateTarget(target, delimiter);
                    return new AssignmentTargetPattern(target);
            }
        }
    }
}
