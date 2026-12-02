#region

using DshMobile.Application.Ui;
using DshMobile.Runtime;

#endregion

namespace DshMobile.Application.Tests;

/// <summary>ADR-0021: the home status card is a pure function of the journal and the running / last operation.</summary>
public sealed class HomeStatusTests
{
    private static readonly DateTimeOffset At = new(2026, 11, 15, 0, 0, 0, TimeSpan.Zero);

    private static RuntimeSnapshot Snap
    (
        RuntimeState state,
        HarnessState harness = HarnessState.Stopped,
        string? code = null,
        string? version = "0.2.1-rc.5"
    )
    {
        return new RuntimeSnapshot(state, harness, 1, version, code, code is null ? null : "why", At);
    }

    private static OperationOutcome Outcome(string op, bool ok, string code = "OK")
    {
        return new OperationOutcome(op, ok, code, ok ? null : "message", At);
    }

    [Theory]
    [InlineData
        (
            RuntimeState.NotInstalled, HarnessState.Stopped, HomePhase.NotInstalled, HomeAction.OnlineInstall,
            HomeAction.ImportRuntime
        )]
    [InlineData(RuntimeState.Staging, HarnessState.Stopped, HomePhase.Busy, HomeAction.None, HomeAction.None)]
    [InlineData(RuntimeState.Ready, HarnessState.Stopped, HomePhase.Stopped, HomeAction.Start, HomeAction.None)]
    [InlineData(RuntimeState.Starting, HarnessState.Starting, HomePhase.Starting, HomeAction.None, HomeAction.Stop)]
    [InlineData(RuntimeState.Recovering, HarnessState.Stopped, HomePhase.Starting, HomeAction.None, HomeAction.Stop)]
    [InlineData(RuntimeState.Running, HarnessState.Ready, HomePhase.Ready, HomeAction.OpenChat, HomeAction.Stop)]
    [InlineData(RuntimeState.Running, HarnessState.Running, HomePhase.WaitingForDsh, HomeAction.None, HomeAction.Stop)]
    [InlineData(RuntimeState.Running, HarnessState.Starting, HomePhase.WaitingForDsh, HomeAction.None, HomeAction.Stop)]
    [InlineData(RuntimeState.Running, HarnessState.Failed, HomePhase.Failed, HomeAction.Start, HomeAction.Stop)]
    [InlineData(RuntimeState.Running, HarnessState.Stopped, HomePhase.Failed, HomeAction.Start, HomeAction.Stop)]
    [InlineData(RuntimeState.Stopping, HarnessState.Ready, HomePhase.Stopping, HomeAction.None, HomeAction.None)]
    [InlineData(RuntimeState.Failed, HarnessState.Stopped, HomePhase.Failed, HomeAction.Start, HomeAction.None)]
    public void Journal_MapsToOneCard
        (RuntimeState state, HarnessState harness, HomePhase phase, HomeAction primary, HomeAction secondary)
    {
        var s = HomeStatus.From(Snap(state, harness), null, null);

        Assert.Equal(phase, s.Phase);
        Assert.Equal(primary, s.Primary);
        Assert.Equal(secondary, s.Secondary);
        Assert.Equal("0.2.1-rc.5", s.DshVersion);
    }

    [Fact]
    public void EveryJournalState_HasACard()
    {
        foreach (var state in Enum.GetValues<RuntimeState>())
        foreach (var harness in Enum.GetValues<HarnessState>())
            Assert.True(Enum.IsDefined(HomeStatus.From(Snap(state, harness), null, null).Phase));
    }

    [Fact]
    public void ReadyWithoutADshLayer_OffersOnlineInstallAndLocalImport_ADR0027_ADR0029()
    {
        // 主体已装但缺少 DSH 层时，主按钮提供在线下载 DSH，次级按钮保留本地导入兜底。
        var s = HomeStatus.From(Snap(RuntimeState.Ready, version: null), null, null);
        Assert.Equal(HomePhase.Stopped, s.Phase);
        Assert.Equal(HomeAction.OnlineInstall, s.Primary);
        Assert.Equal(HomeAction.ImportDsh, s.Secondary);
        Assert.Null(s.DshVersion);
    }

    [Theory]
    [InlineData(HomeStatus.StartOperation, HomePhase.Starting)]
    [InlineData(HomeStatus.StopOperation, HomePhase.Stopping)]
    [InlineData(HomeStatus.ImportOperation, HomePhase.Busy)]
    [InlineData(HomeStatus.ImportDshOperation, HomePhase.Busy)]
    [InlineData("diagnostics", HomePhase.Busy)]
    public void RunningOperation_WinsOverTheJournal_AndOffersNoButtons(string operation, HomePhase phase)
    {
        var s = HomeStatus.From(Snap(RuntimeState.Ready), operation, Outcome("start", false));

        Assert.Equal(phase, s.Phase);
        Assert.Equal(HomeAction.None, s.Primary);
        Assert.Equal(HomeAction.None, s.Secondary);
        Assert.Equal(operation, s.Operation);
        Assert.Null(s.FailedOperation); // stale while something runs
    }

    [Fact]
    public void FailedJournal_KeepsItsCode_AndRetriesTheImportThatFailed()
    {
        var afterImport = HomeStatus.From
            (
             Snap(RuntimeState.Failed, code: "RUNTIME_IMPORT_UNVERIFIED"), null,
             Outcome(HomeStatus.ImportOperation, false, "RUNTIME_IMPORT_UNVERIFIED")
            );
        var afterDshImport = HomeStatus.From
            (
             Snap(RuntimeState.Failed, code: "DSH_BUNDLE_INVALID"), null,
             Outcome(HomeStatus.ImportDshOperation, false, "DSH_BUNDLE_INVALID")
            );
        var afterOnline = HomeStatus.From
            (
             Snap(RuntimeState.Failed, code: "UPDATE_HEALTH_FAILED"), null,
             Outcome(HomeStatus.UpdateInstallOperation, false, "UPDATE_HEALTH_FAILED")
            );
        var afterStart = HomeStatus.From
            (
             Snap(RuntimeState.Failed, code: "DSH_EXITED"), null,
             Outcome(HomeStatus.StartOperation, false, "DSH_EXITED")
            );

        Assert.Equal
            (("RUNTIME_IMPORT_UNVERIFIED", HomeAction.ImportRuntime), (afterImport.ErrorCode, afterImport.Primary));
        Assert.Equal(("DSH_BUNDLE_INVALID", HomeAction.ImportDsh), (afterDshImport.ErrorCode, afterDshImport.Primary));
        Assert.Equal(("UPDATE_HEALTH_FAILED", HomeAction.OnlineInstall), (afterOnline.ErrorCode, afterOnline.Primary));
        Assert.Equal(("DSH_EXITED", HomeAction.Start), (afterStart.ErrorCode, afterStart.Primary));
        // The journal already shows the failure; the card does not repeat it as a separate notice.
        Assert.Null(afterImport.FailedOperation);
        Assert.Null(afterStart.FailedOperation);
    }

    [Fact]
    public void FailedOperation_TheJournalDoesNotShow_IsReportedUnderTheCard()
    {
        var refused = Outcome(HomeStatus.StartOperation, false, "INVALID_TRANSITION");

        var s = HomeStatus.From(Snap(RuntimeState.Ready), null, refused);

        Assert.Equal(HomePhase.Stopped, s.Phase);
        Assert.Same(refused, s.FailedOperation);
        Assert.Null(HomeStatus.From(Snap(RuntimeState.Ready), null, Outcome("start", true)).FailedOperation);
    }
}
