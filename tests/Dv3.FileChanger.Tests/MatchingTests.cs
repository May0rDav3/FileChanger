using Dv3.FileChanger.Core.IO;
using Dv3.FileChanger.Core.Matching;
using Dv3.FileChanger.Core.Models;
using Dv3.FileChanger.Core.Text;

namespace Dv3.FileChanger.Tests;

public class MatchingTests
{
    private static string Run(ReplaceMode mode, string text, string find, string replace, RuleOptions? options = null)
    {
        var list = new RuleList { Mode = mode, Options = options ?? new RuleOptions(), Pairs = { new RulePair(find, replace) } };
        return EditApplier.ApplyAll(text, MatcherFactory.Compile(list), CancellationToken.None).Text;
    }

    [Fact]
    public void Standard_is_literal()
    {
        Assert.Equal("a+b=X", Run(ReplaceMode.Standard, "a+b=c.*", "c.*", "X"));
        Assert.Equal("cost $1", Run(ReplaceMode.Standard, "cost 1", "1", "$1"));
    }

    [Fact]
    public void Standard_options_case_and_whole_word()
    {
        var o = new RuleOptions { MatchCase = false, WholeWord = true };
        Assert.Equal("X cats X", Run(ReplaceMode.Standard, "Cat cats cat", "cat", "X", o));
    }

    [Fact]
    public void Extended_understands_escapes()
    {
        Assert.Equal("a\nb\nc", Run(ReplaceMode.Extended, "a\r\nb\r\nc", @"\r\n", @"\n"));
        Assert.Equal("A|B", Run(ReplaceMode.Extended, "A\tB", @"\x09", "|"));
        Assert.Equal("A-B", Run(ReplaceMode.Extended, "A\u00e9B", @"\u00E9", "-"));
        Assert.Equal("A", Run(ReplaceMode.Extended, "\u0041", @"\d065", "A"));
        Assert.Equal("[Z]", Run(ReplaceMode.Extended, "[\u0001]", @"\o001", "Z"));
        Assert.Equal("ok", Run(ReplaceMode.Extended, "\0", @"\0", "ok"));
    }

    [Fact]
    public void Extended_bad_escape_is_reported()
    {
        var list = new RuleList { Mode = ReplaceMode.Extended, Pairs = { new RulePair(@"\xZZ", "") } };
        Assert.Throws<RuleCompileException>(() => MatcherFactory.Compile(list));
    }

    [Fact]
    public void Regex_with_groups_and_escapes()
    {
        Assert.Equal("Smith, John", Run(ReplaceMode.Regex, "John Smith", @"(\w+) (\w+)", "$2, $1"));
        Assert.Equal("a\tb", Run(ReplaceMode.Regex, "a b", " ", @"\t"));
        Assert.Equal("x=1\ny=1", Run(ReplaceMode.Regex, "x=0\ny=5", @"^(\w)=\d$", "$1=1"));
    }

    [Fact]
    public void Invalid_regex_is_reported_with_pair_number()
    {
        var list = new RuleList { Mode = ReplaceMode.Regex, Pairs = { new RulePair("ok", ""), new RulePair("(unclosed", "") } };
        var ex = Assert.Throws<RuleCompileException>(() => MatcherFactory.Compile(list));
        Assert.Equal(1, ex.PairIndex);
    }

    [Fact]
    public void Pairs_apply_in_sequence()
    {
        var list = Rules.Of(ReplaceMode.Standard, ("a", "b"), ("b", "c"));
        Assert.Equal("cc", EditApplier.ApplyAll("ab", MatcherFactory.Compile(list), CancellationToken.None).Text);
    }

    private const string Xml =
        "<?xml version='1.0' encoding='utf-8'?>\r\n" +
        "<!-- keep me -->\r\n" +
        "<configuration>\r\n" +
        "  <appSettings>\r\n" +
        "    <add key='Server'   value='old-host' />\r\n" +
        "    <add key=\"Port\" value=\"80\"/>\r\n" +
        "  </appSettings>\r\n" +
        "  <name>Old &amp; busted</name>\r\n" +
        "  <empty/>\r\n" +
        "</configuration>\r\n";

    [Fact]
    public void XPath_attribute_is_changed_surgically()
    {
        var result = Run(ReplaceMode.XPath, Xml, "//add[@key='Server']/@value", "new&host");
        Assert.Equal(Xml.Replace("value='old-host'", "value='new&amp;host'"), result);
    }

    [Fact]
    public void XPath_element_text_and_value_token()
    {
        var result = Run(ReplaceMode.XPath, Xml, "/configuration/name", "[{value}]");
        Assert.Equal(Xml.Replace("<name>Old &amp; busted</name>", "<name>[Old &amp; busted]</name>"), result);
    }

    [Fact]
    public void XPath_text_node_and_self_closing_element()
    {
        var r1 = Run(ReplaceMode.XPath, Xml, "//name/text()", "A < B");
        Assert.Contains("<name>A &lt; B</name>", r1);
        var r2 = Run(ReplaceMode.XPath, Xml, "//empty", "<child a='1'/>");
        Assert.Contains("<empty><child a='1'/></empty>", r2);
        Assert.StartsWith("<?xml version='1.0' encoding='utf-8'?>\r\n<!-- keep me -->", r2);
    }

    [Fact]
    public void XPath_with_default_namespace_uses_ns_prefix()
    {
        var xml = "<Project xmlns=\"http://schemas.microsoft.com/developer/msbuild/2003\"><PropertyGroup><Version>1.0</Version></PropertyGroup></Project>";
        Assert.Contains("<Version>2.0</Version>", Run(ReplaceMode.XPath, xml, "//ns:Version", "2.0"));
    }

    [Fact]
    public void XPath_on_non_xml_is_not_applicable()
    {
        var list = new RuleList { Mode = ReplaceMode.XPath, Pairs = { new RulePair("//a", "b") } };
        var m = MatcherFactory.Compile(list)[0];
        Assert.Throws<DocumentNotApplicableException>(() => m.FindEdits("not xml"));
    }

    [Theory]
    [InlineData("*.config", "app.config", true)]
    [InlineData("*.config", "sub/web.config", true)]
    [InlineData("*.config", "app.json", false)]
    [InlineData("*inthefilename*.*", "my_inthefilename_x.txt", true)]
    [InlineData("*inthefilename*.*", "INTHEFILENAME", true)]
    [InlineData("*.*", "README", true)]
    [InlineData("conf/*.xml", "conf/a.xml", true)]
    [InlineData("conf/*.xml", "other/conf/a.xml", false)]
    [InlineData("**/conf/*.xml", "other/conf/a.xml", true)]
    public void Wildcards(string pattern, string path, bool expected) =>
        Assert.Equal(expected, new FileFilter(pattern, null).IsMatch(path));

    [Fact]
    public void Exclude_and_folder_exclude()
    {
        var f = new FileFilter("*.*", "*.dll;bin/");
        Assert.False(f.IsMatch("a.dll"));
        Assert.True(f.IsMatch("a.cs"));
        Assert.True(f.IsDirectoryExcluded("src/bin"));
        Assert.False(f.IsDirectoryExcluded("src/binary"));
    }

    [Fact]
    public void Escape_visualize()
    {
        Assert.Equal(@"a\r\nb\t", EscapeSequences.Visualize("a\r\nb\t"));
    }
}
