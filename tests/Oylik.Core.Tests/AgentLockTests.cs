using Oylik.Data;
using Oylik.Data.Agent;

namespace Oylik.Core.Tests;

/// <summary>Bitta papka (agent.db) uchun faqat bitta agent jarayoni — nomli mutex.</summary>
public sealed class AgentLockTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "oylik-agentlock-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public void Agent_lock_is_single_per_folder_and_released_on_dispose()
    {
        var paths = new AppPaths(_root);
        var other = new AppPaths(Path.Combine(_root, "other"));
        AgentLock.IsHeld(paths).Should().BeFalse();
        using (var first = AgentLock.TryAcquire(paths))
        {
            first.Should().NotBeNull();
            AgentLock.IsHeld(paths).Should().BeTrue();
            AgentLock.TryAcquire(paths).Should().BeNull("shu papka uchun ikkinchi agent ishga tushmaydi");
            AgentLock.IsHeld(other).Should().BeFalse("boshqa OYLIK_HOME — boshqa mutex");
        }
        AgentLock.IsHeld(paths).Should().BeFalse();
        AgentLock.BaseName(paths).Should().StartWith("Oylik.TerminalPoller.");
    }
}
