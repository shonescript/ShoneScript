// Copyright (c) 2026 Shone
// SPDX-License-Identifier: MIT

using ShoneJs.Parsing;

namespace ShoneJs;

/// <summary>The exact depth or managed-stack guard that stopped execution.</summary>
public enum JsDepthGuard
{
    InterpreterStack,
    FunctionCallDepth,
    GeneratorCallDepth,
    AsyncGeneratorCallDepth,
    NativeFunctionForwarding
}

/// <summary>The queue operation that owns a running job.</summary>
public enum JsJobKind
{
    HostMicrotask,
    PromiseThenable,
    PromiseFulfillReaction,
    PromiseRejectReaction,
    ModuleImport,
    AsyncGenerator
}

/// <summary>Identifies an enqueued job in this engine's FIFO.</summary>
public readonly record struct JsJobDiagnostic(JsJobKind Kind, long Sequence);

/// <summary>JavaScript function and available source location, without reading script properties.</summary>
public readonly record struct JsDepthFrame(string FunctionName, string? ScriptUrl, SourceSpan? Span);

/// <summary>Opt-in, bounded diagnostic from a depth guard. Frames are ordered newest first.</summary>
public sealed record JsDepthDiagnostic(JsDepthGuard Guard, int CallDepth, int ExecutionDepth, JsJobDiagnostic? Job,
    string? ScriptUrl, IReadOnlyList<JsDepthFrame> Frames)
{
    private static readonly object DataKey = new();

    /// <summary>Reads the snapshot attached to the original guard exception, if enabled.</summary>
    public static JsDepthDiagnostic? FromException(Exception exception) => exception.Data[DataKey] as JsDepthDiagnostic;

    /// <summary>Identifies an engine depth guard even when snapshots were disabled.</summary>
    public static bool IsDepthGuardFailure(Exception exception) => exception.Data[DataKey] is JsDepthGuard or JsDepthDiagnostic;

    internal static void Attach(Exception exception, JsDepthGuard guard, JsDepthDiagnostic? diagnostic = null) =>
        exception.Data[DataKey] = (object?)diagnostic ?? guard;
}
