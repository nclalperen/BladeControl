using System.Diagnostics;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using BladeControl.UI.Services;

namespace BladeControl.UI.Tests;

/// <summary>
/// Opening BladeControl again brings the open one to the front. Real pipes, all in this process; the
/// real program is in <see cref="OneAppProcessTests"/>.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class OneAppTests
{
    /// <summary>For questions that get an answer: never reached, also on a slow machine.</summary>
    private static readonly TimeSpan Long = TimeSpan.FromSeconds(20);

    private static readonly TimeSpan Short = TimeSpan.FromMilliseconds(600);

    /// <summary>Far below <see cref="Long"/>, and enough for a slow machine.</summary>
    private static readonly TimeSpan AtOnce = TimeSpan.FromSeconds(8);

    private readonly string _name = $"BladeControl.UI.Test.{Guid.NewGuid():N}";

    [TestMethod]
    public void AStartBesideAnOpenAppEndsAndTheOpenOneComesToTheFront()
    {
        var front = new Front();
        using OneApp? open = OneApp.Start(_name, front.Come, Long);
        Assert.IsNotNull(open);

        AssertEnds();
        Assert.AreEqual(1, front.Asked);
        AssertEnds();
        Assert.AreEqual(2, front.Asked);
    }

    [TestMethod]
    public void OfEightStartsAtTheSameMomentOneOpens()
    {
        var apps = new OneApp?[8];
        using var together = new Barrier(apps.Length);
        Thread[] starts = [.. Enumerable.Range(0, apps.Length).Select(index => new Thread(() =>
        {
            together.SignalAndWait();
            apps[index] = OneApp.Start(_name, new Front().Come, Long);
        }))];
        foreach (Thread start in starts)
        {
            start.Start();
        }

        foreach (Thread start in starts)
        {
            Assert.IsTrue(start.Join(Long + Long), "A start did not come to an end.");
        }

        int opened = apps.Count(app => app is not null);
        foreach (OneApp? app in apps)
        {
            app?.Dispose();
        }

        Assert.AreEqual(1, opened);
    }

    /// <summary>The open app is still starting: it answers once its window is there.</summary>
    [TestMethod]
    public void AStartWaitsForALateAnswer()
    {
        TimeSpan late = TimeSpan.FromSeconds(1);
        using OneApp? open = OneApp.Start(
            _name,
            async token =>
            {
                await Task.Delay(late, token);
                return true;
            },
            Long);
        Assert.IsNotNull(open);

        var clock = Stopwatch.StartNew();
        AssertEnds();
        AssertAtLeast(late, clock.Elapsed);
    }

    /// <summary>The open app hangs. It must not jump to the front once it goes on.</summary>
    [TestMethod]
    public void WithoutAnAnswerItOpensAfterTheLimitAndNothingComesToTheFrontLater()
    {
        var hanging = new Hanging();
        using OneApp? open = OneApp.Start(_name, hanging.Come, Long);
        Assert.IsNotNull(open);

        var clock = Stopwatch.StartNew();
        using OneApp? second = OneApp.Start(_name, MustNotBeAsked, Short);
        TimeSpan waited = clock.Elapsed;
        Assert.IsNotNull(second);
        AssertAtLeast(Short, waited);
        AssertBelow(AtOnce, waited);
        Assert.IsTrue(hanging.Asked.Wait(AtOnce), "The open app was not asked.");
        Assert.IsTrue(hanging.TakenBack.Wait(AtOnce), "The window would still come to the front.");
    }

    [TestMethod]
    public void AfterANoItOpensAtOnce()
    {
        using OneApp? open = OneApp.Start(_name, _ => Task.FromResult(false), Long);
        Assert.IsNotNull(open);
        AssertOpensAtOnce();
    }

    [TestMethod]
    public void AfterAFailureInTheOpenAppItOpensAtOnce()
    {
        using OneApp? open = OneApp.Start(
            _name,
            _ => Task.FromException<bool>(new InvalidOperationException("No window.")),
            Long);
        Assert.IsNotNull(open);
        AssertOpensAtOnce();
        AssertOpensAtOnce();
    }

    [TestMethod]
    public void WhenTheOpenAppClosesDuringTheQuestionTheNewOneOpensAtOnceAndIsTheOneApp()
    {
        var closing = new Hanging();
        OneApp? open = OneApp.Start(_name, closing.Come, Long);
        Assert.IsNotNull(open);
        var closer = new Thread(() =>
        {
            closing.Asked.Wait(Long);
            open?.Dispose();
        });
        closer.Start();

        var front = new Front();
        var clock = Stopwatch.StartNew();
        using OneApp? second = OneApp.Start(_name, front.Come, Long);
        TimeSpan waited = clock.Elapsed;
        closer.Join();
        Assert.IsNotNull(second);
        AssertBelow(AtOnce, waited);
        Assert.IsTrue(closing.Asked.IsSet, "It closed before it was asked, so nothing was checked.");

        AssertEnds();
        Assert.AreEqual(1, front.Asked);
    }

    [TestMethod]
    public void WhenTheOpenAppMayNotBeReachedItOpensAtOnce()
    {
        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            PipeAccessRights.FullControl,
            AccessControlType.Allow));
        using NamedPipeServerStream closed = NamedPipeServerStreamAcl.Create(
            _name,
            PipeDirection.InOut,
            1,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous,
            0,
            0,
            security);
        AssertOpensAtOnce();
    }

    [TestMethod]
    public void TheDesignPreviewNeitherAsksNorAnswers()
    {
        Assert.IsNull(OneApp.NameFor(["--design"]));
        Assert.IsNull(OneApp.NameFor(["--emergency", "--DESIGN"]));
        string? name = OneApp.NameFor([]);
        Assert.IsNotNull(name, "A normal start has a name.");
        Assert.AreEqual(name, OneApp.NameFor(["--emergency"]), "Without --design the word does nothing.");

        // Before the open app, so that a preview that answers would be met by it.
        using OneApp? first = OneApp.Start(OneApp.NameFor(["--design"]), MustNotBeAsked, Long);
        Assert.IsNotNull(first);
        var front = new Front();
        using OneApp? open = OneApp.Start(name, front.Come, Long);
        Assert.IsNotNull(open);
        using OneApp? second = OneApp.Start(OneApp.NameFor(["--design"]), MustNotBeAsked, Long);
        Assert.IsNotNull(second);
        Assert.AreEqual(0, front.Asked);

        Assert.IsNull(OneApp.Start(name, MustNotBeAsked, Long));
        Assert.AreEqual(1, front.Asked);
    }

    [TestMethod]
    public void AnotherSessionUserBuildOrOtherRightsAreAnotherApp()
    {
        string build = Guid.NewGuid().ToString("N");
        string own = OneApp.Name(build, 1, "S-1-5-21-1", isAdministrator: false);
        var front = new Front();
        using OneApp? open = OneApp.Start(own, front.Come, Long);
        Assert.IsNotNull(open);

        foreach (string other in new[]
        {
            OneApp.Name(build, 2, "S-1-5-21-1", isAdministrator: false),
            OneApp.Name(build, 1, "S-1-5-21-2", isAdministrator: false),
            OneApp.Name(build, 1, "S-1-5-21-1", isAdministrator: true),
            OneApp.Name(build + "0", 1, "S-1-5-21-1", isAdministrator: false)
        })
        {
            Assert.AreNotEqual(own, other);
            using OneApp? beside = OneApp.Start(other, MustNotBeAsked, Long);
            Assert.IsNotNull(beside, other);
        }

        Assert.AreEqual(0, front.Asked);
    }

    [TestMethod]
    public void AfterDisposeTheNameIsFreeAtOnce()
    {
        OneApp? open = OneApp.Start(_name, MustNotBeAsked, Long);
        Assert.IsNotNull(open);
        open?.Dispose();

        var front = new Front();
        using OneApp? next = OneApp.Start(_name, front.Come, Long);
        Assert.IsNotNull(next);
        open?.Dispose();
        AssertEnds();
        Assert.AreEqual(1, front.Asked);
    }

    [TestMethod]
    public void AnAppThatOpenedBesideAHungOneIsTheOneAppOnceThatIsGone()
    {
        var hanging = new Hanging();
        OneApp? hung = OneApp.Start(_name, hanging.Come, Long);
        Assert.IsNotNull(hung);
        var front = new Front();
        using OneApp? second = OneApp.Start(_name, front.Come, Short, retry: TimeSpan.FromMilliseconds(50));
        Assert.IsNotNull(second);
        hung?.Dispose();
        Thread.Sleep(TimeSpan.FromSeconds(3));

        AssertEnds();
        Assert.AreEqual(1, front.Asked);
    }

    /// <summary>Whoever connects and leaves, or says nothing, does not take the answer from others.</summary>
    [TestMethod]
    public void AfterABrokenConnectionItStillAnswers()
    {
        var front = new Front();
        using OneApp? open = OneApp.Start(_name, front.Come, Short);
        Assert.IsNotNull(open);
        for (int time = 0; time < 5; time++)
        {
            using var broken = new NamedPipeClientStream(".", _name, PipeDirection.InOut);
            broken.Connect((int)Long.TotalMilliseconds);
        }

        using var silent = new NamedPipeClientStream(".", _name, PipeDirection.InOut);
        silent.Connect((int)Long.TotalMilliseconds);
        AssertEnds();
        Assert.AreEqual(1, front.Asked);
    }

    private static Task<bool> MustNotBeAsked(CancellationToken token) =>
        throw new AssertFailedException("This app must not be asked.");

    private static void AssertAtLeast(TimeSpan least, TimeSpan waited) => Assert.IsTrue(
        waited > least - TimeSpan.FromMilliseconds(50),
        $"It waited only {waited.TotalMilliseconds:0} ms.");

    private static void AssertBelow(TimeSpan most, TimeSpan waited) =>
        Assert.IsTrue(waited < most, $"It waited {waited.TotalMilliseconds:0} ms.");

    private void AssertEnds()
    {
        using OneApp? next = OneApp.Start(_name, MustNotBeAsked, Long);
        Assert.IsNull(next, "One more app opened.");
    }

    private void AssertOpensAtOnce()
    {
        var clock = Stopwatch.StartNew();
        using OneApp? next = OneApp.Start(_name, _ => Task.FromResult(false), Long);
        TimeSpan waited = clock.Elapsed;
        Assert.IsNotNull(next, "It did not open.");
        AssertBelow(AtOnce, waited);
    }

    /// <summary>An open app whose window comes to the front when it is asked to.</summary>
    private sealed class Front
    {
        private int _asked;

        public int Asked => Volatile.Read(ref _asked);

        public Task<bool> Come(CancellationToken token)
        {
            Interlocked.Increment(ref _asked);
            return Task.FromResult(true);
        }
    }

    /// <summary>An open app whose window thread does not get to the question.</summary>
    private sealed class Hanging
    {
        public ManualResetEventSlim Asked { get; } = new();

        public ManualResetEventSlim TakenBack { get; } = new();

        public async Task<bool> Come(CancellationToken token)
        {
            Asked.Set();
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
            }
            finally
            {
                TakenBack.Set();
            }

            return true;
        }
    }
}
