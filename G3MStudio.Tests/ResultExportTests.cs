using G3MStudio.Core.Workspace;

namespace G3MStudio.Tests;

public sealed class ResultExportTests
{
    private static readonly string[] Header = ["Kind", "Name", "ID", "Where"];

    [Fact]
    public void CsvQuotesOnlyTheFieldsThatNeedItAndDoublesQuotes()
    {
        string[][] rows = [["Code", "gml_Script_a", "3", "12: draw(1, \"x\")"], ["Objects", "obj_0", "0", "line one\nline two"], ["", "plain", "", ""]];
        Assert.Equal(
            "Kind,Name,ID,Where\r\nCode,gml_Script_a,3,\"12: draw(1, \"\"x\"\")\"\r\nObjects,obj_0,0,\"line one\nline two\"\r\n,plain,,\r\n",
            ResultExport.ToCsv(Header, rows));
    }

    [Fact]
    public void CsvKeepsAFormulaFromTheGameAsTextAndNumbersAsTheyAre()
    {
        string[][] rows = [["Code", "=HYPERLINK(\"x\")", "-1", "+5"], ["Code", "@cmd", "12", "-x = 1;"], ["Code", "\tname", "1.5e3", "\rline"]];
        Assert.Equal(
            "Kind,Name,ID,Where\r\nCode,\"'=HYPERLINK(\"\"x\"\")\",-1,+5\r\nCode,'@cmd,12,'-x = 1;\r\nCode,'\tname,1.5e3,\"'\rline\"\r\n",
            ResultExport.ToCsv(Header, rows));
    }

    [Fact]
    public void MarkdownEscapesPipesAndKeepsEachRowOnOneLine()
    {
        string[][] rows = [["Code", "gml_Script_a", "3", "12: a = b | c;"], ["Objects", "obj_0", "0", "one\r\ntwo \\ three"]];
        Assert.Equal(
            "Places that use x: 2.\n\n| Kind | Name | ID | Where |\n| --- | --- | --- | --- |\n| Code | gml_Script_a | 3 | 12: a = b \\| c; |\n| Objects | obj_0 | 0 | one<br>two \\\\ three |\n",
            ResultExport.ToMarkdown("Places that use x: 2.", Header, rows));
    }

    [Theory]
    [InlineData("list.md", true)]
    [InlineData("LIST.MARKDOWN", true)]
    [InlineData("list.csv", false)]
    [InlineData("list", false)]
    public void TheFileNameChoosesTheForm(string path, bool markdown)
    {
        Assert.Equal(markdown, ResultExport.IsMarkdown(path));
        Assert.Equal(markdown, ResultExport.For(path, "Title", Header, []).StartsWith("Title", StringComparison.Ordinal));
    }
}
