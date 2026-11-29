using G3MLib.DataFile;
using G3MLib.DataFile.Models;
using G3MLib.Modding.Integrity;
using G3MStudio.Core.Workspace;

namespace G3MStudio.Tests;

public sealed class IntegrityTests
{
    // A child code entry that points at its parent while the parent does not list it.
    private static (GameMakerData Data, GameMakerCode Parent, GameMakerCode Child) Broken()
    {
        var data = TestData.Create(1, withCode: true);
        var parent = data.Code.First(c => c.ParentEntry is null);
        var child = new GameMakerCode { Name = data.Strings.MakeString("gml_Script_probe_child"), ParentEntry = parent };
        data.Code.Add(child);
        return (data, parent, child);
    }

    [Fact]
    public void ABrokenLinkIsReportedWithItsResourceAndRepairedAsOneUndoableStep()
    {
        var (data, parent, child) = Broken();
        using (data)
        {
            var rows = IntegrityProblems.From(DataIntegrityService.ValidateOnly(data).Issues);
            var row = Assert.Single(rows, r => r.Code == "CODE.ParentLacksChild");
            Assert.Equal("code:gml_Script_probe_child", row.Resource);

            var history = new EditHistory(data);
            history.Execute(new RepairDataCommand());
            Assert.Contains(child, parent.ChildEntries);
            Assert.True(DataIntegrityService.ValidateOnly(data).Success);

            history.Undo();
            Assert.DoesNotContain(child, parent.ChildEntries);
            Assert.False(DataIntegrityService.ValidateOnly(data).Success);
        }
    }

    [Fact]
    public void RepairingAHealthyFileChangesNothing()
    {
        using var data = TestData.Create(1);
        DataRepair.RestoreMissingCodeLocals(data, null, TestContext.Current.CancellationToken);
        DataRepair.ApplyVariableCounters(data);
        var history = new EditHistory(data);
        Assert.Throws<NothingToRepairException>(() => history.Execute(new RepairDataCommand()));
    }

    [Fact]
    public void RecomputeSetsTheCountersAndUndoPutsThemBack()
    {
        using var data = TestData.Create(1, withCode: true);
        (data.VarCount1, data.VarCount2, data.MaxLocalVarCount) = (999, 999, 999);
        var expected = DataRepair.RecomputeVariableCounters(data);
        var history = new EditHistory(data);
        history.Execute(new VariableCountsCommand(expected.VarCount1, expected.VarCount2, expected.MaxLocalVarCount));
        Assert.Equal((expected.VarCount1, expected.VarCount2, expected.MaxLocalVarCount), (data.VarCount1, data.VarCount2, data.MaxLocalVarCount));
        history.Undo();
        Assert.Equal((999u, 999u, 999u), (data.VarCount1, data.VarCount2, data.MaxLocalVarCount));
    }
}
