using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using Microsoft.Win32.SafeHandles;
using Xunit;

namespace UsageGadget.Tests;

public class ConPtyTests
{
    /// <summary>A pipe read through a FileStream, as ConPty reads the pseudo console output.</summary>
    private sealed class Pipe : IDisposable
    {
        private readonly AnonymousPipeServerStream _server = new(PipeDirection.In);
        public AnonymousPipeClientStream Writer { get; }
        public FileStream Reader { get; }

        public Pipe()
        {
            Writer = new AnonymousPipeClientStream(PipeDirection.Out, _server.ClientSafePipeHandle);
            Reader = new FileStream(new SafeFileHandle(_server.SafePipeHandle.DangerousGetHandle(), ownsHandle: false),
                FileAccess.Read, 4096, isAsync: false);
        }

        public void Write(string text)
        {
            Writer.Write(Encoding.UTF8.GetBytes(text));
            Writer.Flush();
        }

        public void Dispose()
        {
            Writer.Dispose();
            _server.Dispose();
        }
    }

    private static void WaitUntil(Func<bool> condition)
    {
        var sw = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), "condition not met within 5 s");
            Thread.Sleep(10);
        }
    }

    [Fact]
    public void Reader_survives_its_stream_being_disposed_while_blocked_in_read()
    {
        // The 0.2.0 crash: a timeout disposed the stream while the reader sat in Read. Late output
        // then woke the read, the next Read threw ObjectDisposedException and the thread died
        // with it, which ends the process. If the reader let that escape, this test host would
        // crash instead of failing.
        using var pipe = new Pipe();
        var reader = ConPty.OutputReader.Start(pipe.Reader);
        pipe.Write("early");
        WaitUntil(() => reader.Text() == "early");
        Thread.Sleep(100); // now blocked in Read with nothing to read

        pipe.Reader.Dispose();
        pipe.Write("late");

        Assert.True(reader.WaitForEnd(TimeSpan.FromSeconds(5)));
        Assert.IsType<ObjectDisposedException>(reader.Fault);
        Assert.StartsWith("early", reader.Text());
    }

    [Fact]
    public void Timed_out_teardown_leaves_a_blocked_reader_to_end_on_its_own()
    {
        using var pipe = new Pipe();
        var reader = ConPty.OutputReader.Start(pipe.Reader);
        pipe.Write("partial ");
        WaitUntil(() => reader.Text() == "partial ");

        // Run's grace period runs out while a console client still holds the pipe open.
        Assert.False(reader.WaitForEnd(TimeSpan.FromMilliseconds(100)));
        Assert.Equal("partial ", reader.Text());
        Assert.True(pipe.Reader.CanRead); // the caller has not disposed it under the reader

        // The last client goes away: EOF, the reader ends cleanly and disposes the stream itself.
        pipe.Write("rest");
        pipe.Writer.Dispose();
        Assert.True(reader.WaitForEnd(TimeSpan.FromSeconds(5)));
        Assert.Null(reader.Fault);
        Assert.Equal("partial rest", reader.Text());
        Assert.False(pipe.Reader.CanRead);
    }

    private static readonly string Ping = Path.Combine(Environment.SystemDirectory, "PING.EXE");

    [Fact]
    public void Run_kills_a_process_that_times_out()
    {
        var sw = Stopwatch.StartNew();
        var r = ConPty.Run(Ping, ["-n", "30", "127.0.0.1"], Path.GetTempPath(),
            new Dictionary<string, string>(), TimeSpan.FromSeconds(1));
        Assert.True(r.TimedOut);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10), $"took {sw.Elapsed}");
    }

    [Fact]
    public void Run_returns_output_and_exit_code_of_a_normal_exit()
    {
        var r = ConPty.Run(Ping, ["-n", "1", "127.0.0.1"], Path.GetTempPath(),
            new Dictionary<string, string>(), TimeSpan.FromSeconds(20));
        Assert.False(r.TimedOut);
        Assert.Equal(0u, r.ExitCode);
        Assert.Contains("127.0.0.1", r.Output);
    }
}
