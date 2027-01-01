using GodotMcp.Server.Session;
using GodotMcp.Server.Wire;
using GodotMcp.Tests.Wire;
using GodotMcp.TestSupport;

namespace GodotMcp.Tests.Session;

/// <summary>What a call says of a launched run whose bridge connection ended while its process runs on.</summary>
public sealed partial class StopKilledGameTests
{
    [Fact]
    public async Task ACallAfterARunningGamesBridgeClosedSaysTheBridgeIsLost()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The stand-in processes are cmd.exe and ping.exe.");
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        FakeBridge bridge = await LaunchAsync(Project("game"), NoProcessId);
        GodotSession session = _sessions.Resolve("server");
        BridgeConnection connection = session.CurrentRun!.Connection!;
        bridge.Dispose();
        await connection.Closed.WaitAsync(RegistryHarness.HangGuard, cancellation);

        SessionException refused = await Assert.ThrowsAsync<SessionException>(() =>
            session.SendAsync("ping", null, RegistryHarness.HangGuard, cancellation)
        );

        Assert.Equal(GodotSession.BridgeLost, refused.Message);
    }
}
