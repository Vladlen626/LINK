using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Link.Desktop.Models;
using Link.Desktop.Services;

namespace Link.Desktop.Tests;

internal static class VoiceSessionTests
{
    public static async Task RunAsync()
    {
        await LiveDraftAsync();

        var rig = new Rig();
        rig.Session.StartListening();
        rig.Session.SendWhenTranscribed();
        var transcript = await rig.Session.FinishListeningAsync();
        Program.Equal("send pressed while dictating is kept", transcript?.SendRequested, true);
        Program.Equal("link.log tells how long it listened and how long the transcript took",
            rig.Log.Any(line => line.StartsWith("[Voice] listened ", StringComparison.Ordinal) &&
                                line.Contains(" transcribed ", StringComparison.Ordinal)), true);
        rig.Session.StartListening();
        transcript = await rig.Session.FinishListeningAsync();
        Program.Equal("send request is used once", transcript?.SendRequested, false);

        rig = new Rig();
        rig.Recorder.Recording = rig.Recorder.Recording with { Duration = TimeSpan.FromMilliseconds(100) };
        rig.Session.StartListening();
        Program.Equal("too short recording has no transcript", await rig.Session.FinishListeningAsync(), null);

        rig = new Rig();
        rig.Recorder.Recording = rig.Recorder.Recording with { PeakLevel = 0.001 };
        rig.Session.StartListening();
        await Program.ThrowsAsync<InvalidOperationException>("silent recording is an error",
            () => rig.Session.FinishListeningAsync());
        Program.Equal("idle after a failed recording", rig.Session.Phase, VoicePhase.Idle);
        Announcements();
    }

    /// <summary>An agent's "started" or "finished" is said without taking the floor, and gives way to the microphone.</summary>
    private static void Announcements()
    {
        var rig = new Rig();
        rig.Settings.VoiceLanguage = VoiceLanguage.Russian;
        rig.Session.Announce("Claude начал работу.", "Claude started.");
        Program.Equal("announcement: said in the user's language, the voice stays idle",
            (rig.Speech.Said, rig.Session.Phase, rig.Session.CanStartListening, rig.Session.IsSpeaking),
            ("Claude начал работу.", VoicePhase.Idle, true, true));
        rig.Session.Announce("Claude закончил работу.", "Claude finished.");
        Program.Equal("announcement: one at a time", rig.Speech.Said, "Claude начал работу.");
        rig.Session.StartListening();
        Program.Equal("announcement: push-to-talk silences it at once", rig.Speech.Cancelled, true);

        rig = new Rig();
        rig.Session.Announce("Claude закончил работу.", "Claude finished.");
        rig.Session.StopSpeaking();
        Program.Equal("announcement: Esc silences it", rig.Speech.Cancelled, true);

        rig = new Rig();
        rig.Settings.VoiceReplies = false;
        rig.Session.Announce("Codex закончил работу.", "Codex finished.");
        Program.Equal("announcement: none with voice replies off", rig.Speech.Said, string.Empty);
    }

    /// <summary>While the key is held the live words show; speech detection decides whether Whisper runs.</summary>
    private static async Task LiveDraftAsync()
    {
        var rig = new Rig();
        var drafts = new List<string>();
        rig.Session.DraftChanged += drafts.Add;
        rig.Session.StartListening();
        var live = rig.Streaming.Last!;
        rig.Recorder.Capture(new float[800]);
        Program.Equal("the live side hears the one microphone session", live.Samples, 800);
        live.Draft("почему у");
        live.Draft("почему у меня");
        Program.Equal("drafts come while listening", string.Join(" | ", drafts), "почему у | почему у меня");
        var transcript = await rig.Session.FinishListeningAsync();
        live.Draft("почему у меня материал");
        Program.Equal("a draft after the key is dropped", drafts.Count, 2);
        Program.Equal("the transcript comes from the final pass", transcript?.Text, "Как дела?");
        rig.Recorder.Capture(new float[800]);
        Program.Equal("the live side stops with the key", (live.Samples, live.Disposed), (800, true));

        rig = new Rig();
        rig.Streaming.Heard = false;
        rig.Session.StartListening();
        Program.Equal("a recording without speech has no transcript", await rig.Session.FinishListeningAsync(), null);
        Program.Equal("a recording without speech skips Whisper", rig.SpeechToText.Calls, 0);

        rig = new Rig();
        rig.Streaming.Heard = null;
        await rig.DictateAsync();
        Program.Equal("without a detector Whisper runs", rig.SpeechToText.Calls, 1);

        rig = new Rig();
        rig.Settings.LiveTranscription = false;
        rig.Streaming.Note = "live text model is downloading (28 MB, once)";
        rig.Session.StartListening();
        Program.Equal("live text off asks for no draft", rig.Streaming.Starts[0].Draft, false);
        Program.Equal("why the draft is missing is told", rig.Session.DraftNote, "live text model is downloading (28 MB, once)");

        rig = new Rig();
        rig.SpeechToText.Text = "How are you?";
        await rig.DictateAsync();
        rig.Session.StartListening();
        Program.Equal("under Auto the draft follows the last dictation", rig.Streaming.Starts[1].Language, VoiceLanguage.English);
        await rig.Session.FinishListeningAsync();
        rig.Settings.VoiceLanguage = VoiceLanguage.Russian;
        rig.Session.StartListening();
        Program.Equal("a chosen language is kept", rig.Streaming.Starts[2].Language, VoiceLanguage.Russian);

        rig = new Rig();
        rig.Recorder.FailStart = true;
        await Program.ThrowsAsync<InvalidOperationException>("a microphone that fails to open is reported", () =>
        {
            rig.Session.StartListening();
            return Task.CompletedTask;
        });
        Program.Equal("a failed start lets the live side go", (rig.Streaming.Last!.Disposed, rig.Session.Phase),
            (true, VoicePhase.Idle));
    }

    private sealed class Rig
    {
        public Rig() => Session = new VoiceSession(Settings, Recorder, Streaming, SpeechToText, Speech, TimeProvider.System, line =>
        {
            lock (Log) Log.Add(line);
        });

        /// <summary>What the session wrote to link.log.</summary>
        public List<string> Log { get; } = [];

        public AppSettings Settings { get; } = new();
        public FakeRecorder Recorder { get; } = new();
        public FakeStreaming Streaming { get; } = new();
        public FakeSpeechToText SpeechToText { get; } = new();
        public FakeTextToSpeech Speech { get; } = new();
        public VoiceSession Session { get; }

        public async Task DictateAsync()
        {
            Session.StartListening();
            await Session.FinishListeningAsync();
        }
    }

    private sealed class FakeRecorder : IAudioRecorder
    {
        // Nothing lives here, so deleting the "recording" touches no real file.
        public AudioRecording Recording { get; set; } =
            new(Path.Combine(Path.GetTempPath(), "link-tests-missing", "voice.wav"), TimeSpan.FromSeconds(2), 0.5);

        public bool IsRecording { get; private set; }

        public bool FailStart { get; set; }

        public event Action<double>? LevelChanged
        {
            add { }
            remove { }
        }

        public event Action<float[]>? SamplesCaptured;

        /// <summary>A block arrives from the microphone, as it would on the capture thread.</summary>
        public void Capture(float[] samples) => SamplesCaptured?.Invoke(samples);

        public bool Start(string? deviceId)
        {
            if (FailStart) throw new InvalidOperationException("The microphone did not respond.");
            IsRecording = true;
            Starts++;
            return true;
        }

        public int Starts { get; private set; }

        public AudioRecording Stop(bool save = true)
        {
            IsRecording = false;
            return Recording;
        }

        public void Cancel() => IsRecording = false;

        public void Dispose()
        {
        }
    }

    private sealed class FakeSpeechToText : ISpeechToText
    {
        public string Text { get; set; } = "Как дела?";
        public int Calls { get; private set; }

        public bool IsModelReady => true;

        public string? Note => null;

        public Task<string> TranscribeAsync(string waveFile, VoiceLanguage language, CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult(Text);
        }
    }

    /// <summary>Live recognition whose drafts the test says and whose speech detection it decides.</summary>
    private sealed class FakeStreaming : IStreamingSpeechToText
    {
        public bool? Heard { get; set; } = true;
        public string? Note { get; set; }
        public List<(VoiceLanguage Language, bool Draft)> Starts { get; } = [];
        public FakeTranscription? Last { get; private set; }

        public IStreamingTranscription Start(VoiceLanguage language, bool draft)
        {
            Starts.Add((language, draft));
            Last = new FakeTranscription(Heard, Note);
            return Last;
        }
    }

    private sealed class FakeTranscription(bool? heard, string? note) : IStreamingTranscription
    {
        public event Action<string>? DraftChanged;

        public string? Note => note;
        public int Samples { get; private set; }
        public bool Disposed { get; private set; }

        public void Draft(string words) => DraftChanged?.Invoke(words);

        public void Accept(float[] samples) => Samples += samples.Length;

        public Task<bool?> FinishAsync() => Task.FromResult(heard);

        public void Dispose() => Disposed = true;
    }

    /// <summary>A voice that says each part until it is silenced.</summary>
    private sealed class FakeTextToSpeech : ITextToSpeech
    {
        private readonly List<string> _said = [];

        public string Said => string.Join(" | ", _said);

        public bool Cancelled { get; private set; }

        public bool IsSpeaking => false;

        public Task SpeakAsync(string text, SpeechOptions options, CancellationToken cancellationToken)
        {
            _said.Add(text);
            var part = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            cancellationToken.Register(() =>
            {
                Cancelled = true;
                part.TrySetCanceled(cancellationToken);
            });
            return part.Task;
        }

        public void Stop()
        {
        }

        public void Dispose()
        {
        }
    }
}
