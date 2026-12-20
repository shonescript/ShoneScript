// Copyright (c) 2026 Shone
// SPDX-License-Identifier: MIT

using ShoneJs.Parsing;

namespace ShoneJs.Runtime;

public sealed partial class Interpreter
{
    private readonly List<DiagnosticFrame>? _diagnosticFrames;
    private readonly record struct DiagnosticFrame(string Name, Uri? ScriptUrl, SourceSpan? Span);
    private DiagnosticFrame? CurrentDiagnosticFrame => _diagnosticFrames is { Count: > 0 } frames ? frames[^1] : null;

    private void PushDiagnosticFrame(string name, Uri? scriptUrl, SourceSpan? span) =>
        _diagnosticFrames?.Add(new(name, scriptUrl, span == default(SourceSpan) ? null : span));

    private void PopDiagnosticFrame()
    {
        if (_diagnosticFrames is { } frames) frames.RemoveAt(frames.Count - 1);
    }

    private InvalidOperationException DepthError(JsDepthGuard guard, string message)
    {
        var error = new InvalidOperationException(message);
        if (_diagnosticFrames is not { } frames)
        {
            JsDepthDiagnostic.Attach(error, guard);
            return error;
        }

        const int maximumFrames = 24;
        var count = Math.Min(maximumFrames, frames.Count);
        var capture = new JsDepthFrame[count];
        for (var i = 0; i < count; i++)
        {
            var frame = frames[frames.Count - i - 1];
            capture[i] = new(Truncate(frame.Name, 128)!, Truncate(frame.ScriptUrl?.OriginalString, 512), frame.Span);
        }
        JsDepthDiagnostic.Attach(error, guard, new(guard, _callDepth, _executionDepth, _promises.CurrentJob,
            Truncate((_activeModule?.Url ?? _scriptUrl)?.OriginalString, 512), Array.AsReadOnly(capture)));
        return error;
    }

    internal static InvalidOperationException NativeForwardingDepthError() =>
        _executingInterpreter?.DepthError(JsDepthGuard.NativeFunctionForwarding, "Execution nesting limit exceeded") ??
        new InvalidOperationException("Execution nesting limit exceeded");

    private static string? Truncate(string? text, int maximum) => text?.Length > maximum ? text[..maximum] : text;
}
