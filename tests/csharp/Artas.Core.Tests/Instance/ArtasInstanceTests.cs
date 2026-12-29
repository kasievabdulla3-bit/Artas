using Artas.Infrastructure.Instance;

namespace Artas.Core.Tests.Instance;

public sealed class ArtasInstanceTests
{
    [Fact]
    public void InstanceNames_AreStableBoundedAndDoNotLeakDataDirectory()
    {
        var dataDirectory = Path.Combine(Path.GetTempPath(), "artas instance data", "secret-profile-name");

        var mutexName = ArtasInstanceNaming.MutexName(dataDirectory);
        var repeatedMutexName = ArtasInstanceNaming.MutexName(dataDirectory);
        var pipeName = ArtasInstanceNaming.ActivationPipeName(dataDirectory);

        Assert.Equal(mutexName, repeatedMutexName);
        Assert.DoesNotContain("secret-profile-name", mutexName, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("secret-profile-name", pipeName, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain('/', mutexName);
        Assert.DoesNotContain('\\', mutexName);
        Assert.DoesNotContain('/', pipeName);
        Assert.DoesNotContain('\\', pipeName);
        Assert.InRange(mutexName.Length, 1, 80);
        Assert.InRange(pipeName.Length, 1, 80);
    }

    [Fact]
    public void InstanceGuard_RejectsSecondOwnerAndCanBeReacquiredAfterDispose()
    {
        var dataDirectory = Path.Combine(Path.GetTempPath(), "artas-instance-test-" + Guid.NewGuid().ToString("N"));
        var first = ArtasInstanceGuard.TryAcquirePrimary(dataDirectory);
        Assert.Equal(ArtasInstanceAcquireStatus.Acquired, first.Status);
        Assert.NotNull(first.Guard);

        var second = ArtasInstanceGuard.TryAcquirePrimary(dataDirectory);
        Assert.Equal(ArtasInstanceAcquireStatus.AlreadyRunning, second.Status);
        Assert.Null(second.Guard);

        first.Guard!.Dispose();
        var reacquired = ArtasInstanceGuard.TryAcquirePrimary(dataDirectory);
        Assert.Equal(ArtasInstanceAcquireStatus.Acquired, reacquired.Status);
        reacquired.Guard?.Dispose();
    }

    [Fact]
    public async Task ActivationServer_ConcurrentClientsReceiveAcknowledgementAndRaiseActivation()
    {
        var pipeName = "artas-test-" + Guid.NewGuid().ToString("N");
        using var server = new InstanceActivationServer(pipeName);
        var activationCount = 0;
        server.ActivationRequested += (_, _) => Interlocked.Increment(ref activationCount);
        server.Start();

        var results = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => InstanceActivationClient.TryActivateAsync(pipeName, CancellationToken.None)));

        Assert.All(results, Assert.True);
        var deadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(2);
        while (Volatile.Read(ref activationCount) < 4 && DateTimeOffset.UtcNow < deadline)
        {
            await Task.Delay(10);
        }

        Assert.Equal(4, Volatile.Read(ref activationCount));
    }


    [Fact]
    public async Task ActivationServer_CanBeRecreatedOnSamePipeAfterDispose()
    {
        var pipeName = "artas-test-restart-" + Guid.NewGuid().ToString("N");
        using (var first = new InstanceActivationServer(pipeName))
        {
            first.Start();
            Assert.True(await InstanceActivationClient.TryActivateAsync(pipeName, CancellationToken.None, attempts: 2));
        }

        using var second = new InstanceActivationServer(pipeName);
        var activated = 0;
        second.ActivationRequested += (_, _) => Interlocked.Increment(ref activated);
        second.Start();

        Assert.True(await InstanceActivationClient.TryActivateAsync(pipeName, CancellationToken.None, attempts: 2));
        var deadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(2);
        while (Volatile.Read(ref activated) == 0 && DateTimeOffset.UtcNow < deadline)
        {
            await Task.Delay(10);
        }

        Assert.Equal(1, Volatile.Read(ref activated));
    }


    [Fact]
    public async Task ActivationServer_DisposeWithoutStartDoesNotPokeExistingPipe()
    {
        var pipeName = "artas-test-unstarted-" + Guid.NewGuid().ToString("N");
        using var running = new InstanceActivationServer(pipeName);
        var activationCount = 0;
        running.ActivationRequested += (_, _) => Interlocked.Increment(ref activationCount);
        running.Start();

        using (var unstarted = new InstanceActivationServer(pipeName))
        {
        }

        await Task.Delay(100);
        Assert.Equal(0, Volatile.Read(ref activationCount));
    }

    [Fact]
    public async Task ActivationClient_MissingServerFailsWithoutThrowing()
    {
        var pipeName = "artas-test-missing-" + Guid.NewGuid().ToString("N");

        var activated = await InstanceActivationClient.TryActivateAsync(pipeName, CancellationToken.None, attempts: 1);

        Assert.False(activated);
    }
}
