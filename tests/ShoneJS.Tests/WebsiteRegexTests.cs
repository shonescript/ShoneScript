// Copyright (c) 2026 Shone
// SPDX-License-Identifier: MIT

using ShoneJs.Parsing;
using ShoneJs.Runtime;

namespace ShoneJs.Tests;

public class WebsiteRegexTests
{
    [Fact]
    public void JQueryCommentPatternPreservesEscapedSlashesAndExecutes()
    {
        const string source = """
            var r = /\/\*[.\s\S]*\*\//g;
            var input = 'before/* first\r\n\u2028\uFEFF\u0085 second */after';
            var result = r.exec(input);
            result[0] === '/* first\r\n\u2028\uFEFF\u0085 second */' &&
                result.index === 6 && result.input === input &&
                r.lastIndex === input.length - 5 &&
                r.exec(input) === null && r.lastIndex === 0 &&
                r.source === '\\/\\*[.\\s\\S]*\\*\\/' && r.flags === 'g';
            """;

        var token = Assert.Single(new Lexer(source).Scan(), token => token.Kind == TokenKind.RegExp);
        Assert.Equal(@"\/\*[.\s\S]*\*\/", token.Text);
        Assert.Equal(@"/\/\*[.\s\S]*\*\//g", token.Raw);
        Assert.Equal("true", new JsEngine().Evaluate(source).ToJsString());
    }

    [Fact]
    public void CommentPatternsWorkThroughConstructorsMatchAndReplace()
    {
        Assert.Equal("true", new JsEngine().Evaluate("""
            var input = 'a/* one */b/* two\nthree */c';
            var literal = /\/\*[.\s\S]*?\*\//g;
            var constructed = new RegExp('\\/\\*[.\\s\\S]*?\\*\\/', 'g');
            var matches = input.match(literal);
            matches.length === 2 && matches[0] === '/* one */' &&
                matches[1] === '/* two\nthree */' &&
                input.replace(constructed, '') === 'abc' && constructed.lastIndex === 0 &&
                /\/\*[.\s\S]*\*\//.exec(input)[0] === '/* one */b/* two\nthree */';
            """).ToJsString());
    }

    [Theory]
    [InlineData(@"/[.\s\S]/")]
    [InlineData(@"/[.\S\s]/")]
    [InlineData(@"/[\S]/")]
    [InlineData(@"/[^\S]/")]
    [InlineData(@"/[a\S]/")]
    [InlineData(@"/[\S/]/")]
    [InlineData(@"/[\S\]]/")]
    [InlineData(@"/\/\*[.\s\S]*\*\//g")]
    public void ValidWebsitePatternsParseAndConstruct(string literal)
    {
        var engine = new JsEngine();
        engine.ParseScript("function probe() { return " + literal + "; }");
        engine.SetGlobal("pattern", JsValue.From(literal[1..literal.LastIndexOf('/')]));
        engine.SetGlobal("flags", JsValue.From(literal[(literal.LastIndexOf('/') + 1)..]));
        Assert.Equal("true", engine.Evaluate("new RegExp(pattern, flags) instanceof RegExp").ToJsString());
    }

    [Theory]
    [InlineData(@"[\S", "")]
    [InlineData(@"[.\s\S", "")]
    [InlineData(@"[z-a\S]", "")]
    [InlineData(@"[\S])", "")]
    [InlineData(@"[\S]**", "")]
    [InlineData(@"[\S]", "gg")]
    [InlineData(@"[\S]", "z")]
    public void InvalidWebsitePatternsKeepSyntaxErrors(string pattern, string flags)
    {
        var engine = new JsEngine();
        Assert.Throws<JsSyntaxException>(() => engine.ParseScript("function probe() { return /" + pattern + "/" + flags + "; }"));
        engine.SetGlobal("pattern", JsValue.From(pattern));
        engine.SetGlobal("flags", JsValue.From(flags));
        Assert.Equal("SyntaxError", engine.Evaluate("try { new RegExp(pattern, flags); 'accepted'; } catch (error) { error.name; }").ToJsString());
    }

    [Theory]
    [InlineData(@"/^<(\w+)\s*\/?>(?:<\/\1>|)$/", "<div></div>", "<div></span>")]
    [InlineData("""/require\(\s*(['"])([^'"]+)\1\s*\)/g""", "require('module')", "require('module\")")]
    [InlineData(@"/^<([a-z][^\/\0>:\x20\t\r\n\f]*)[\x20\t\r\n\f]*\/?>(?:<\/\1>|)$/i", "<DIV></div>", "<div></span>")]
    [InlineData("""/\.|\[(?:[^[\]]*|(["'])(?:(?!\1)[^\\]|\\.)*?\1)\]/""", "['a\\'b']", "[")]
    public void CachedWebsiteBackreferencesParseAndExecute(string literal, string matching, string missing)
    {
        var engine = new JsEngine();
        engine.ParseScript("function probe() { return " + literal + "; }");
        engine.SetGlobal("matching", JsValue.From(matching));
        engine.SetGlobal("missing", JsValue.From(missing));
        Assert.Equal("true", engine.Evaluate("var regex = " + literal + "; regex.test(matching) && (regex.lastIndex = 0, !regex.test(missing))").ToJsString());
    }

    [Theory]
    [InlineData(@"/^(a)\1$/", "aa", true)]
    [InlineData(@"/^(a)\1$/", "ab", false)]
    [InlineData(@"/^\1(a)$/", "a", true)]
    [InlineData(@"/^(a\1)$/", "a", true)]
    [InlineData(@"/^(a|(b))\2c$/", "ac", true)]
    [InlineData(@"/^(a|(b))\2c$/", "bbc", true)]
    [InlineData(@"/^(a)?\1$/", "", true)]
    [InlineData(@"/^(a)+\1$/", "aaa", true)]
    [InlineData(@"/^(a)\1{2}$/", "aaa", true)]
    [InlineData(@"/^(?!a(b))\1c$/", "c", true)]
    [InlineData(@"/^(a)\1$/i", "aA", true)]
    [InlineData(@"/^\2(a)(b)$/", "ab", true)]
    [InlineData(@"/^(a)(b)(c)(d)(e)(f)(g)(h)(i)(j)\10$/", "abcdefghijj", true)]
    [InlineData(@"/^\1$/", "\u0001", true)]
    [InlineData(@"/^\11$/", "\t", true)]
    [InlineData(@"/^\118$/", "\t8", true)]
    [InlineData(@"/^(a)\11$/", "a\t", true)]
    [InlineData(@"/^[\1]$/", "\u0001", true)]
    [InlineData(@"/^(a)[\1]$/", "a\u0001", true)]
    [InlineData(@"/^\377$/", "\u00FF", true)]
    [InlineData(@"/^\400$/", " 0", true)]
    [InlineData(@"/^\08\9$/", "\u000089", true)]
    [InlineData(@"/^\\1$/", @"\1", true)]
    public void NumericReferencesAndLegacyEscapesPreserveJavaScriptMatching(string literal, string input, bool expected)
    {
        var engine = new JsEngine();
        engine.SetGlobal("input", JsValue.From(input));
        Assert.Equal(expected, engine.Evaluate(literal + ".test(input)").ToBoolean());
    }

    [Theory]
    [InlineData(@"(a|(b))+\2", "bb")]
    [InlineData(@"(?:(a)?b)+\1", "abb")]
    [InlineData(@"(a\1)+", "a")]
    [InlineData(@"(?<name>a)(b)\1", "aba")]
    public void NumericReferencesWorkWithNamedAndRepeatedCaptures(string pattern, string input)
    {
        var engine = new JsEngine();
        Assert.NotNull(engine.ParseScript("var regex = /" + pattern + "/;"));
        engine.SetGlobal("pattern", JsValue.From(pattern));
        engine.SetGlobal("input", JsValue.From(input));
        Assert.Equal("accepted", engine.Evaluate("try { RegExp(pattern).test(input) ? 'accepted' : 'miss'; } catch (error) { error.name; }").ToJsString());
    }

    [Theory]
    [InlineData(@"\p{L}\2(a)", "u")]
    [InlineData(@"\p{L}\01", "u")]
    [InlineData(@"\p{L}[\1]", "u")]
    [InlineData(@"\p{L}\8", "v")]
    [InlineData(@"\p{L}\08", "v")]
    public void UnicodePatternsRejectLegacyDecimalEscapes(string pattern, string flags)
    {
        var engine = new JsEngine();
        Assert.Throws<JsSyntaxException>(() => engine.ParseScript("var regex = /" + pattern + "/" + flags + ";"));
        engine.SetGlobal("pattern", JsValue.From(pattern));
        engine.SetGlobal("flags", JsValue.From(flags));
        Assert.Equal("SyntaxError", engine.Evaluate("try { RegExp(pattern, flags); 'accepted'; } catch (error) { error.name; }").ToJsString());
    }

    [Fact]
    public void NumericReferencesPreserveCapturesReplacementAndSupportedUnicodeProperties()
    {
        Assert.Equal("true", new JsEngine().Evaluate("""
            var match = /^(a)?(b)\1\2$/.exec('bb');
            match.length === 3 && match[1] === undefined && match[2] === 'b' &&
                'aabb'.replace(/(a)\1(b)\2/, '$2$1') === 'ba' &&
                /^(\p{L})\1$/u.test('aa') && /^(\p{L})\1$/v.test('aa') &&
                /(?<name>a)/.test('a');
            """).ToJsString());
    }

    [Fact]
    public void CurrentUiArcWebpackPhonePrefixPatternCompilesAndExecutesOffline()
    {
        // Captured from the homepage-loaded webpack-fd6a60a8dfbc42a4.js bundle.
        var pattern = string.Concat(
            "^(1(0(9(03|07|27)|009|091|26|286|351|425|469|58|717|73|877)|1(6(29|85|9)|957)|2(39[13]|55[59]|[18]49|017|035|164|213|420|714|887)|3(009|231|413|555|77|874)|4(6(16|64|73)|053|152|47|514|964)|5(21[57]|8(39|61|67|7)|9(1|5|75)|(18|4|70)7|019|175|39|445|522|721)|6([14]00|(|72|77)3|191|546|689|847)|7(6(3|35|44)|7(|35|95)|295|512|577|993)|8((1|34|92)3|204|309|506|901)|9(234|35|48|589|619|818|917|97))|2(0(5(12|69|9)|(14|4|41)3|(25|32|99)0|268|666|904)|1(3(47|51|88)|8(11|41|49)|(27|60|76)1|193|240|416|6)|2(8(58|71|83)|061|144|192|206|271|435|473|594|907)|3(07(|3)|154|283|315|749|795|803|857)|4(8(07|47|64)|344|411|549|579|601|713|984)|5(7(79|81|97)|9(22|27|91)|001|184|379|400|555|849)|6(1(29|4|71|87)|7(06|51|55)|9(23|39|53|72)|029|243|51|549|872)|7(8(3|40|86)|(12|25|58)3|295|441|478|721|994)|8(08[37]|279|5|697|789|825|961)|9((08|25|27)5|038|141|447|509|63|858))|3(0(08[15]|1(45|71|75)|5(1|21|65)|297|31|335|423|652|743|85|988)|1(205|491|52|738|851|882|974)|2(1(03|21|80)|24[47]|9(03|56|91)|(35|48|63)9|043|44|515)|3(043|289|324|477|49|536|795|965)|4(169|329|43|727|992)|5((07|36|71)5|[68]44|31|580|592|768)|6(2(51|85|88)|5(07|31|71)|(09|63|92)1|728|749)|7(0(41|67|77|86)|1(04|35|97)|2(15|31|42)|9(62|8|81)|559|66)|8(2(58|59|86)|181|420|913)|9(6(2|29|31|76)|[79]31|244|257|507|559|883|989))|4(0(070|139|377|544|585|91|933)|1(072|18|296|369|695|791|939|952)|2(5(15|40|47)|7(01|45|65)|054|091|108|151|838|866|915)|3(149|491|937)|4(596|675|945)|5(1(|63|79)|[48]91|277|307|315|569|733)|6(0(04|41|49)|6(19|59|75)|179|353|933|971)|7(3(47|53|98)|5(13|55|89)|8(11|9|96)|9(11|23|36|53)|(13|75|79)9|067|103|23|66)|8((27|34|43)0|099|403|595|861)|9(010|178|328|899))|5(0(36[78]|013|189|407|547|621|65|91|994)|1(93[59]|403|722)|2((06|72|88)9|041|104|170|235|390|523|696|831|97)|3((66|71|77|87|89)9|075|311|455|987)|4(211|491|679|829)|5(3(18|24|7)|(41|46|50)9|14|22|583|652|731)|6(08[37]|(12|17|96)6|595|600|855)|7(003|030|181|629)|8(3(07|19|40)|7(52|65|88)|(05|49|5)1|139|225|506|882|914)|9((49|59|88)3|067|099|395|721|787|931|96))|6(0(0(55|61|73)|3(23|65|87)|(55|7|72|87)7|121|135|641|655|820)|1(79[14]|(27|40|85)9|328|651|842|993)|2(3(3|30|91)|4(03|37|97)|[27]43|(51|52|85)1|116|129)|3(1(10|67|88)|027|381|518|686|713)|4(81[07]|(12|35|50)7|011|274|324|429|519|731|793)|5(4(43|50|97)|258|370)|6(2(27|70|75|90)|(06|07|53|94)4|109|428|472|517|733|759)|7(101|128|389|476|535)|8((07|42|89)9|396|472|65|683|707|747)|9(0(31|59|83|85)|46[13]|8(25|51|52)|269|505|586|626|967))|7(0(9(|07|11|40)|[08]02|067|154|239|691)|1(0(07|09|43)|1(26|39|48)|52(|5)|306|446|451|718|753|95)|2((40|64|90)7|173|330|734|812|835|922)|3([34]19|075|214|23|938|952)|4(9(31|51|67)|(23|30|61)5|(28|39|60)3|507|87)|5(2(70|79|87)|76[69]|(31|52|62|91)9|025|613|843)|6([07]85|041|152|328|443|579)|7(1(89|97|99)|245|425|434|61|774)|8(30[35]|89[37]|(01|52|62)1|068|457|552|665)|9(2(11|3|35)|9(07|34|70)|051|129|519|533|727|806))|8(0(1(17|63|87)|2(57|75|91)|(43|80|96)9|318)|1((33|50|71)5|038|093|136|230|407|443|534|799|809|974)|2((24|84|96)1|073|455|659)|3(8(23|87|99)|(00|60|98)9|233|391|724)|4(4(10|53|63)|[36]99|12|253|802|858|995)|5(071|275|468|5|587|682|763)|6((20|54|61)3|029|139|326|685)|7((5|69|79)7|262|502|643|703)|8(7(21|46|47)|8(22|28|69|73|84)|013|191|274|303|395|647)|9(1(35|96|97)|437|544|711|85))|9(0(0(28|62|7|92)|(31|48|88)6|349|435|57|599|651|763|774|82|991)|1(7(3|62|71)|[48]33|169|317|587|600|911)|2((13|26|67)6|(1|56|60|73)9|217|355)|3(26[57]|7(25|31|43)|9(25|49|90|97)|(01|19|57)7|[08]71|169|379|396|64)|4((0|40|59)2|031|241|315|499)|5(0(3|30|43)|2(|34|66)|6(0|15|49|59)|(17|39|59)3|487|586|705|827)|6((00|47|69)5|162|20|526|582|739|797)|7(3(39|48|50)|(|6)20|054|679|725|783|857|933)|8((08|6|71|87)3|107|185|380|499|759|816|97|988)|9(2(47|73|98)|145|747|857|869|904|99)))$");

        var engine = new JsEngine();
        engine.SetGlobal("pattern", JsValue.From(pattern));
        Assert.Equal("true", engine.Evaluate("var regex = new RegExp(pattern); regex.test('10903') && regex.exec('10903').length === 223 && !regex.test('11009')").ToJsString());
    }

    [Fact]
    public void GeneratedPatternsAllowManyCapturesButStayBounded()
    {
        const int supportedCaptures = 256;
        var engine = new JsEngine();
        var pattern = string.Concat(Enumerable.Repeat("(a)", supportedCaptures));
        engine.SetGlobal("pattern", JsValue.From(pattern));
        engine.SetGlobal("input", JsValue.From(new string('a', supportedCaptures)));

        Assert.Equal("true", engine.Evaluate("var match = new RegExp(pattern).exec(input); match.length === 257 && match[0] === input && match[256] === 'a'").ToJsString());

        engine.SetGlobal("overLimit", JsValue.From(pattern + "(a)"));
        Assert.Equal("SyntaxError", engine.Evaluate("try { new RegExp(overLimit); 'accepted'; } catch (error) { error.name; }").ToJsString());
    }

    [Fact]
    public void NonWhitespaceClassUsesJavaScriptWhitespaceAtEveryUtf16Boundary()
    {
        const string whitespace = "\u0009\u000A\u000B\u000C\u000D\u0020\u00A0\u1680\u2000\u2001\u2002\u2003\u2004\u2005\u2006\u2007\u2008\u2009\u200A\u2028\u2029\u202F\u205F\u3000\uFEFF";
        var boundaries = new SortedSet<char> { '\u0000', '\uFFFF', '\u0085', '\uD800', '\uDFFF' };
        foreach (var ch in whitespace)
        {
            boundaries.Add((char)(ch - 1));
            boundaries.Add(ch);
            boundaries.Add((char)(ch + 1));
        }
        var engine = new JsEngine();
        engine.SetGlobal("whitespace", JsValue.From(whitespace));
        engine.SetGlobal("boundaries", JsValue.From(new string(boundaries.ToArray())));
        Assert.Equal("true", engine.Evaluate("""
            var correct = true;
            for (var i = 0; i < boundaries.length; i++) {
                var ch = boundaries[i];
                var isWhitespace = whitespace.indexOf(ch) >= 0;
                correct = correct && /^[\S]$/.test(ch) === !isWhitespace &&
                    /^[^\S]$/.test(ch) === isWhitespace &&
                    /^[.\s\S]$/.test(ch) && /^[.\S\s]$/.test(ch) &&
                    /^[a\S]$/.test(ch) === (!isWhitespace || ch === 'a') &&
                    /^[^\S\u0020]$/.test(ch) === (isWhitespace && ch !== ' ');
            }
            correct;
            """).ToJsString());
    }
}
