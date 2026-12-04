using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;

namespace Link.Desktop.Tests;

/// <summary>Runs every check and prints what failed; the exit code is the number of failures.</summary>
internal static class Program
{
    // The checks take milliseconds; a stuck await must fail the run, not hang CI.
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);
    private static int _checks;
    private static int _failures;

    private static async Task<int> Main(string[] args)
    {
        // The agent checks start this program again as a fake agent CLI.
        if (args is [AgentTests.FakeFlag, var scenario]) return AgentTests.Fake(scenario);
        Console.OutputEncoding = Encoding.UTF8;
        // Claude's endpoint is read from the settings.json of its config folder: the checks must not depend on the one of
        // the machine they run on, which may be another provider's (GLM's).
        Environment.SetEnvironmentVariable("CLAUDE_CONFIG_DIR", Path.Combine(Path.GetTempPath(), "link-tests-claude"));
        Directory.CreateDirectory(Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR")!);
        SpeechTextTests.Run();
        PromptDraftTests.Run();
        PromptRequestTests.Run();
        SoundCueTests.Run();
        HarnessLintTests.Run();
        ViewerTests.Run();
        foreach (var (name, checks) in new (string, Func<Task>)[]
                 {
                     ("voice session", VoiceSessionTests.RunAsync),
                     ("text to speech", TextToSpeechTests.RunAsync),
                     ("embedded chat", EmbeddedChatTests.RunAsync),
                     ("agent", AgentTests.RunAsync),
                     ("remote", RemoteTests.RunAsync),
                     ("capture", CaptureTests.RunAsync)
                 })
        {
            var run = checks();
            if (await Task.WhenAny(run, Task.Delay(Timeout)) != run)
            {
                Console.WriteLine($"FAIL {name} checks did not finish in {Timeout.TotalSeconds} s.");
                return _failures + 1;
            }

            await run;
        }

        CompanionTests.Run();
        Console.WriteLine(_failures == 0
            ? $"All {_checks} checks passed."
            : $"{_failures} of {_checks} checks failed.");
        return _failures;
    }

    public static void Equal<T>(string name, T actual, T expected)
    {
        _checks++;
        if (Equals(actual, expected)) return;
        _failures++;
        Console.WriteLine($"FAIL {name}\n  expected: {expected}\n  actual:   {actual}");
    }

    /// <summary>A check made elsewhere, e.g. in the browser, with what it said when it failed.</summary>
    public static void Record(string description, bool passed)
    {
        _checks++;
        if (passed) return;
        _failures++;
        Console.WriteLine($"FAIL {description}");
    }

    /// <summary>Checks a value that work finishing on another thread (e.g. the end of speech) settles soon.</summary>
    public static async Task EventuallyAsync<T>(string name, Func<T> actual, T expected)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!Equals(actual(), expected) && DateTime.UtcNow < deadline) await Task.Delay(5);
        Equal(name, actual(), expected);
    }

    public static async Task ThrowsAsync<TException>(string name, Func<Task> action) where TException : Exception
    {
        Exception? error = null;
        try
        {
            await action();
        }
        catch (Exception exception)
        {
            error = exception;
        }

        Equal(name, error?.GetType().Name ?? "no exception", typeof(TException).Name);
    }
}
