using EelDitor.App.Services;

namespace EelDitor.App.Tests;

public class SingleInstanceTests
{
    [Fact]
    public async Task SecondStart_HandsItsFilesToTheRunningInstance()
    {
        string pipe = "EelT-" + Guid.NewGuid().ToString("N")[..12];
        using var stop = new CancellationTokenSource();
        var received = new TaskCompletionSource<string[]>();
        SingleInstance.Listen(files => received.TrySetResult(files), stop.Token, pipe);
        Thread.Sleep(200);

        string file = Path.Combine(Path.GetTempPath(), "zażółć gęślą.txt");
        string repository = Path.Combine("test", "repo z Git");
        string gitTarget = SingleInstance.GitArgumentPrefix + repository;
        Assert.True(SingleInstance.TryHandOver([file, "--some-switch", gitTarget], pipe, checkMutex: false));
        var files = await received.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal([Path.GetFullPath(file), SingleInstance.GitArgumentPrefix + Path.GetFullPath(repository)], files);

        Assert.False(SingleInstance.TryHandOver([file, SingleInstance.NewWindowSwitch], pipe, checkMutex: false));
        stop.Cancel();
    }

    [Fact]
    public async Task AStartThatConnectsAndSendsNothing_DoesNotStopLaterHandOvers()
    {
        // One synchronous read without a time limit on the only pipe instance: a start that connected and sent
        // nothing (hung, a debugger) made every later start wait 3 s and open a window of its own.
        string pipe = "EelT-" + Guid.NewGuid().ToString("N")[..12];
        using var stop = new CancellationTokenSource();
        var received = new TaskCompletionSource<string[]>();
        SingleInstance.Listen(files => received.TrySetResult(files), stop.Token, pipe);
        using var silent = new System.IO.Pipes.NamedPipeClientStream(".", pipe, System.IO.Pipes.PipeDirection.InOut);
        silent.Connect(5000);

        string file = Path.Combine(Path.GetTempPath(), "later.txt");
        var sw = System.Diagnostics.Stopwatch.StartNew();
        Assert.True(await Task.Run(() => SingleInstance.TryHandOver([file], pipe, checkMutex: false)));
        Assert.Equal([file], await received.Task.WaitAsync(TimeSpan.FromSeconds(3)));
        Assert.True(sw.ElapsedMilliseconds < 2000, $"{sw.ElapsedMilliseconds} ms");
        stop.Cancel();
    }

    [Fact]
    public void WithoutARunningInstance_TheProgramStartsNormally()
    {
        // The first instance takes the mutex and does not wait for a pipe at all.
        var sw = System.Diagnostics.Stopwatch.StartNew();
        Assert.False(SingleInstance.TryHandOver(["x.txt"], "EelDitorTest-" + Guid.NewGuid().ToString("N")));
        Assert.True(sw.ElapsedMilliseconds < 200, $"{sw.ElapsedMilliseconds} ms");
    }

    [Fact]
    public void ThePipeName_IsShortWhateverTheUserName_SoItsSocketFitsOnMacOS()
    {
        // On macOS .NET makes the pipe a socket at $TMPDIR/CoreFxPipe_<name>, at most 104 bytes; TMPDIR alone has
        // about 49 there. The whole user name in the pipe's name made it too long, and the window went down as it
        // opened (reported by a macOS user).
        string macTemp = "/var/folders/zz/zyxvpxvq6csfxvn_n0000000000000/T/";
        foreach (var user in new[] { "a", "marekkowalski", new string('u', 64), "zażółćgęśląjaźń" })
        {
            string name = SingleInstance.PipeNameFor(user, "/Users/" + user + "/.config/Eel-ditor", Guid.NewGuid());
            Assert.Equal(29, name.Length);
            Assert.True(System.Text.Encoding.UTF8.GetByteCount(macTemp + "CoreFxPipe_" + name) < 104);
        }
        // Still one per user, per settings folder and per build.
        var build = Guid.NewGuid();
        Assert.NotEqual(SingleInstance.PipeNameFor("a", "/x", build), SingleInstance.PipeNameFor("b", "/x", build));
        Assert.NotEqual(SingleInstance.PipeNameFor("a", "/x", build), SingleInstance.PipeNameFor("a", "/y", build));
        Assert.NotEqual(SingleInstance.PipeNameFor("a", "/x", build), SingleInstance.PipeNameFor("a", "/x", Guid.NewGuid()));
        Assert.Equal(SingleInstance.PipeNameFor("a", "/X", build), SingleInstance.PipeNameFor("a", "/x", build));
    }

    [Fact]
    public async Task APipeTheSystemRefuses_NeitherStopsTheStartNorTheWindow()
    {
        // A name the system refuses ("anonymous" is reserved on Windows; a socket path too long on macOS) threw out of
        // the hand-over and out of the listening thread, which took the whole program down.
        Assert.False(SingleInstance.TryHandOver(["x.txt"], "anonymous", checkMutex: false));
        using var stop = new CancellationTokenSource();
        SingleInstance.Listen(_ => { }, stop.Token, "anonymous");
        await Task.Delay(300); // an exception on the listening thread would end the test run here
        stop.Cancel();
    }
}
