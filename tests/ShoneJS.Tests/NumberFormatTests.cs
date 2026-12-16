// Copyright (c) 2026 Shone
// SPDX-License-Identifier: MIT

using ShoneJs.Runtime;

namespace ShoneJs.Tests;

public class NumberFormatTests
{
    [Theory]
    [InlineData("let nf = new Intl.NumberFormat('en-US'); nf instanceof Intl.NumberFormat && nf.constructor === Intl.NumberFormat")]
    [InlineData("let nf = Intl.NumberFormat(); let f = nf.format; f === nf.format && f !== Intl.NumberFormat().format && f.length === 1 && f(1234.5) === '1,234.5'")]
    [InlineData("let f = Intl.NumberFormat('de-DE').format; Reflect.apply(f, null, [1234.5]) === '1.234,5'")]
    [InlineData("let d = Object.getOwnPropertyDescriptor(Intl.NumberFormat.prototype, 'format'); d.configurable && !d.enumerable && d.set === undefined && typeof d.get === 'function'")]
    [InlineData("let opt = {minimumFractionDigits: 2}; let nf = Intl.NumberFormat('en-US', opt); opt.minimumFractionDigits = 0; nf.format(2) === '2.00' && nf.resolvedOptions().minimumFractionDigits === 2")]
    public void CreatesFormatterWithBoundAccessor(string script) => Assert.True(new JsEngine().Evaluate(script).ToBoolean());

    [Theory]
    [InlineData("new Intl.NumberFormat('en-US', {maximumFractionDigits: 2}).format(1.005)", "1.01")]
    [InlineData("Intl.NumberFormat('en-US', {maximumFractionDigits: 0}).format(-999.5)", "-1,000")]
    [InlineData("Intl.NumberFormat('en-US', {minimumIntegerDigits: 5, useGrouping: false, signDisplay: 'always'}).format(4)", "+00004")]
    [InlineData("Intl.NumberFormat(['en-US'], {style: 'currency', currency: 'usd'}).format(1234.5)", "$1,234.50")]
    [InlineData("Intl.NumberFormat('en-US', {style: 'currency', currency: 'JPY'}).format(12.6)", "¥13")]
    [InlineData("Intl.NumberFormat('en-US', {style: 'percent', maximumFractionDigits: 1}).format(0.12345)", "12.3%")]
    [InlineData("Intl.NumberFormat('en-US').format('1200.50')", "1,200.5")]
    [InlineData("Intl.NumberFormat('en-US').format(12345678901234567890n)", "12,345,678,901,234,567,890")]
    [InlineData("Intl.NumberFormat('en-US').format(-0)", "-0")]
    [InlineData("Intl.NumberFormat('en-US').format()", "NaN")]
    [InlineData("Intl.NumberFormat('en-US').format(Infinity)", "∞")]
    public void FormatsNumbers(string script, string expected) => Assert.Equal(expected, new JsEngine().Evaluate(script).ToJsString());

    [Theory]
    [InlineData("Intl.NumberFormat.prototype.format", "TypeError")]
    [InlineData("Object.create(Intl.NumberFormat.prototype).resolvedOptions()", "TypeError")]
    [InlineData("Intl.NumberFormat('en-US', {style: 'currency'})", "TypeError")]
    [InlineData("Intl.NumberFormat('en-US', {currency: 'US'})", "RangeError")]
    [InlineData("Intl.NumberFormat('en-US', {minimumFractionDigits: 3, maximumFractionDigits: 2})", "RangeError")]
    [InlineData("Intl.NumberFormat('en-US', {minimumIntegerDigits: 0})", "RangeError")]
    [InlineData("Intl.NumberFormat().format(Symbol())", "TypeError")]
    public void RejectsInvalidUsage(string script, string name) =>
        Assert.Equal(name, Assert.Throws<JsException>(() => new JsEngine().Evaluate(script)).ErrorName);
}
