// Copyright (c) 2026 Shone
// SPDX-License-Identifier: MIT

using ShoneJs.Runtime;

namespace ShoneJs.Tests;

public sealed class PrimitiveDateStringBuiltinTests
{
    [Theory]
    [InlineData("String.fromCharCode(65, 66)", "AB")]
    [InlineData("String.fromCodePoint(0x1f600)", "😀")]
    [InlineData("String.raw({raw:['a','b']}, 7)", "a7b")]
    [InlineData("'abcdef'.substr(-3, 2)", "de")]
    [InlineData("'Hello'.toLocaleLowerCase()", "hello")]
    [InlineData("'a'.localeCompare('b') < 0", "true")]
    [InlineData("'😀'.codePointAt(0)", "128512")]
    [InlineData("new Date(0).getUTCFullYear() + ':' + new Date(0).getUTCMonth() + ':' + new Date(0).getUTCDay()", "1970:0:4")]
    [InlineData("let d = new Date(0); d.setUTCHours(1); d.toISOString()", "1970-01-01T01:00:00.000Z")]
    [InlineData("new Date(0).toJSON()", "1970-01-01T00:00:00.000Z")]
    [InlineData("new Date(1970, 0, 1).toDateString()", "Thu Jan 01 1970")]
    [InlineData("Date.UTC(2000, 0, 1)", "946684800000")]
    [InlineData("Date.parse('1970-01-02T00:00:00Z')", "86400000")]
    [InlineData("new Date(2020, 0, 1, 24).getTime() === new Date(2020, 0, 2).getTime()", "true")]
    [InlineData("let d = new Date(0); d.setUTCHours(24); d.toISOString()", "1970-01-02T00:00:00.000Z")]
    [InlineData("let d = new Date(0); d.setUTCHours(1, 2, 3, 4); d.toISOString()", "1970-01-01T01:02:03.004Z")]
    [InlineData("new Date(0).toLocaleTimeString() !== new Date(0).toLocaleString()", "true")]
    [InlineData("new Date(0).toTimeString().includes('GMT')", "true")]
    [InlineData("new Date(-1).getUTCFullYear() + ':' + new Date(-1).getUTCMonth() + ':' + new Date(-1).getUTCDate() + ':' + new Date(-1).getUTCHours() + ':' + new Date(-1).getUTCMinutes() + ':' + new Date(-1).getUTCSeconds() + ':' + new Date(-1).getUTCMilliseconds()", "1969:11:31:23:59:59:999")]
    [InlineData("Date.UTC()", "NaN")]
    [InlineData("Date.UTC(2020, 13, 1)", "1612137600000")]
    [InlineData("Date.parse('not a date')", "NaN")]
    [InlineData("new Date(NaN).getFullYear()", "NaN")]
    [InlineData("new Date(NaN).toJSON()", "null")]
    [InlineData("let d = new Date(0); d.setUTCHours(NaN); d.getTime()", "NaN")]
    [InlineData("new Date(2020, NaN).getTime()", "NaN")]
    public void SupportsReportedStringAndDateBuiltins(string script, string expected) =>
        Assert.Equal(expected, new JsEngine().Evaluate(script).ToJsString());

    [Theory]
    [InlineData("String.fromCodePoint(0x110000)")]
    [InlineData("String.fromCodePoint(1.5)")]
    public void RejectsInvalidCodePoints(string script) =>
        Assert.True(new JsEngine().Evaluate($"try {{ {script}; false; }} catch (e) {{ e instanceof RangeError; }}").ToBoolean());
}
