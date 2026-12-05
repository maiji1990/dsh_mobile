#region

using DshMobile.Agent.Domain;
using DshMobile.Agent.Engines;
using DshMobile.Agent.Tests.Quality;
using System.Text.Json;

#endregion

namespace DshMobile.Agent.Tests.Engines;

/// <summary>
///     DSH 会话操作权限归位：验证 `permission/preset`、`sandbox/mode`、`approval/policy`
///     不再被静默吞掉，而是收敛到 <see cref="ChatSnapshot.PermissionPreset" /> / <see cref="ChatSnapshot.ApprovalPolicy" />。
/// </summary>
public sealed class TranscriptPermissionPresetTests
{
    private static readonly SessionKey Scope = new("rt-permission", "web", "s-permission");

    [Fact]
    public void Reducer_ParsesPermissionSandboxAndApprovalEvents_WithExplicitPresetAuthoritative()
    {
        var reducer = new TranscriptReducer(Scope);

        // 仅收到 sandbox/mode 时按对应值推导权限预设。
        Apply(reducer, "sandbox/mode", 0, """{"mode":"workspace-write"}""");
        var derived = reducer.DeriveSnapshot(0, 0, 0);
        Assert.Equal(PermissionPresets.WorkspaceWrite, derived.PermissionPreset);
        Assert.Null(derived.ApprovalPolicy);

        // 审批策略独立记录，不影响权限预设。
        Apply(reducer, "approval/policy", 1, """{"policy":"ask"}""");
        var withPolicy = reducer.DeriveSnapshot(0, 0, 0);
        Assert.Equal(PermissionPresets.WorkspaceWrite, withPolicy.PermissionPreset);
        Assert.Equal("ask", withPolicy.ApprovalPolicy);

        // 显式 permission/preset 覆盖此前由 sandbox/mode 推导的值。
        Apply(reducer, "permission/preset", 2, """{"preset":"read-only"}""");
        Assert.Equal(PermissionPresets.ReadOnly, reducer.DeriveSnapshot(0, 0, 0).PermissionPreset);

        // 已有显式预设后，后续 sandbox/mode 不再反向覆盖。
        Apply(reducer, "sandbox/mode", 3, """{"mode":"danger-full-access"}""");
        Assert.Equal(PermissionPresets.ReadOnly, reducer.DeriveSnapshot(0, 0, 0).PermissionPreset);

        // 未知预设必须被忽略，不能伪造成功。
        Apply(reducer, "permission/preset", 4, """{"preset":"root-unlimited"}""");
        Assert.Equal(PermissionPresets.ReadOnly, reducer.DeriveSnapshot(0, 0, 0).PermissionPreset);

        // 合法的显式切换仍然生效。
        Apply(reducer, "permission/preset", 5, """{"preset":"danger-full-access"}""");
        Assert.Equal(PermissionPresets.DangerFullAccess, reducer.DeriveSnapshot(0, 0, 0).PermissionPreset);
    }

    [Fact]
    public void SandboxMode_KeepsUpdatingUntilExplicitPermissionPresetArrives()
    {
        var reducer = new TranscriptReducer(Scope);

        Apply(reducer, "sandbox/mode", 0, """{"mode":"workspace-write"}""");
        Assert.Equal(PermissionPresets.WorkspaceWrite, reducer.DeriveSnapshot(0, 0, 0).PermissionPreset);

        // 尚未收到显式 permission/preset 时，沙箱模式变化仍应同步到权限预设。
        Apply(reducer, "sandbox/mode", 1, """{"mode":"read-only"}""");
        Assert.Equal(PermissionPresets.ReadOnly, reducer.DeriveSnapshot(0, 0, 0).PermissionPreset);

        // 显式事件之后，sandbox/mode 不再反向覆盖。
        Apply(reducer, "permission/preset", 2, """{"preset":"danger-full-access"}""");
        Apply(reducer, "sandbox/mode", 3, """{"mode":"read-only"}""");
        Assert.Equal(PermissionPresets.DangerFullAccess, reducer.DeriveSnapshot(0, 0, 0).PermissionPreset);
    }

    [Fact]
    public void Reducer_ResetsPermissionStateOnSessionReconcile()
    {
        var reducer = new TranscriptReducer(Scope);
        Apply(reducer, "permission/preset", 0, """{"preset":"danger-full-access"}""");
        Apply(reducer, "approval/policy", 1, """{"policy":"never"}""");
        Assert.Equal(PermissionPresets.DangerFullAccess, reducer.DeriveSnapshot(0, 0, 0).PermissionPreset);

        // 会话重放快照应清空旧会话权限，再以新事件重新建立。
        reducer.ApplyReconciledSnapshot
            (
             10,
             [
                 new SessionWireEventView
                     ("permission/preset", 9, 100, JsonElement.Parse("""{"preset":"workspace-write"}"""))
             ]
            );
        var reconciled = reducer.DeriveSnapshot(0, 0, 0);
        Assert.Equal(PermissionPresets.WorkspaceWrite, reconciled.PermissionPreset);
        Assert.Null(reconciled.ApprovalPolicy);

        // 新会话没有权限事件时保持 null，不继承上一会话。
        reducer.ApplyReconciledSnapshot(20, []);
        var reset = reducer.DeriveSnapshot(0, 0, 0);
        Assert.Null(reset.PermissionPreset);
        Assert.Null(reset.ApprovalPolicy);
    }

    [Fact]
    public void GoldenFixture_PermissionSandboxAndApprovalEvents_ReachSnapshot()
    {
        var fixturePath = Path.Combine
            (
             RepoLocator.FindRepoRoot(), "tests", "DshMobile.Agent.Tests", "Fixtures",
             "route-b-golden-v0.2.2-rc.5.json"
            );
        using var document = JsonDocument.Parse(File.ReadAllText(fixturePath));
        var records = document.RootElement
                              .GetProperty("sessionEvents")
                              .GetProperty("result")
                              .GetProperty("value")
                              .GetProperty("records");

        var reducer = new TranscriptReducer(new SessionKey("rt-golden", "web", "s-golden"));
        foreach (var record in records.EnumerateArray())
        {
            var wire = record.GetProperty("event");
            Assert.True
                (
                 reducer.ApplyWireEvent
                     (
                      reducer.Scope, new SessionWireEventView
                          (
                           wire.GetProperty("type").GetString()!,
                           wire.GetProperty("seq").GetInt64(),
                           wire.GetProperty("time").GetInt64(),
                           wire.GetProperty("data").Clone()
                          )
                     )
                );
        }

        var snapshot = reducer.DeriveSnapshot(0, 0, 0);
        Assert.Equal(PermissionPresets.WorkspaceWrite, snapshot.PermissionPreset);
        Assert.Equal("ask", snapshot.ApprovalPolicy);
    }

    private static void Apply(TranscriptReducer reducer, string type, long seq, string dataJson)
    {
        Assert.True
            (
             reducer.ApplyWireEvent
                 (Scope, new SessionWireEventView(type, seq, 100 + seq, JsonElement.Parse(dataJson)))
            );
    }
}
