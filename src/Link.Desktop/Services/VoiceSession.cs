using System.Diagnostics;
using System.Globalization;
using Link.Desktop.Models;

namespace Link.Desktop.Services;

/// <summary>What a voice interaction is doing now; Link's window and its sounds follow this one value.</summary>
public enum VoicePhase
{
    Idle,

    /// <summary>The microphone is open.</summary>
    Listening,

    /// <summary>The recording is being turned into text.</summary>
    Finalizing
}

/// <summary>A finished utterance and whether Send was pressed while it was spoken or transcribed.</summary>
public sealed record VoiceTranscript(string Text, bool SendRequested);

/// <summary>
/// The one owner of voice state: the microphone, local transcription with its live draft, and Link's short spoken
/// words about its agents. It has no UI; the window renders <see cref="Phase"/>. Used on the UI thread, with the live settings that the Settings window
/// edits in place.
/// </summary>
public sealed class VoiceSession
{
    private static readonly TimeSpan MinimumSpeechDuration = TimeSpan.FromMilliseconds(300);
    private readonly AppSettings _settings;
    private readonly IAudioRecorder _recorder;
    private readonly IStreamingSpeechToText _streaming;
    private readonly ISpeechToText _speechToText;
    private readonly ITextToSpeech _textToSpeech;
    private readonly TimeProvider _time;
    private readonly Action<string> _log;
    private IStreamingTranscription? _live;
    // The thread listening started on: drafts come back to it.
    private SynchronizationContext? _context;
    private long _openedAt;
    // Link's processor time when the microphone opened, for link.log.
    private TimeSpan _processorAtOpen;
    // Link's own short word (see Announce): it never holds the floor, so it has a token of its own.
    private CancellationTokenSource? _announcing;
    // Under Auto the live draft needs a language before anything is said: the one spoken last, at first Windows'.
    private VoiceLanguage _spokenLanguage = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ru"
        ? VoiceLanguage.Russian
        : VoiceLanguage.English;
    private bool _sendRequested;

    public VoiceSession(
        AppSettings settings,
        IAudioRecorder recorder,
        IStreamingSpeechToText streaming,
        ISpeechToText speechToText,
        ITextToSpeech textToSpeech,
        TimeProvider time,
        Action<string>? log = null)
    {
        _settings = settings;
        _recorder = recorder;
        _streaming = streaming;
        _speechToText = speechToText;
        _textToSpeech = textToSpeech;
        _time = time;
        _log = log ?? (_ => { });
    }

    /// <summary>Raised after <see cref="Phase"/> changed, with the phase it left.</summary>
    public event Action<VoicePhase>? PhaseChanged;

    /// <summary>
    /// The words recognized so far while the microphone is open, raised on the thread that started listening.
    /// Each draft replaces the previous one, and the transcript replaces the last.
    /// </summary>
    public event Action<string>? DraftChanged;

    public VoicePhase Phase { get; private set; }

    /// <summary>Why the current utterance misses the live draft that is on, e.g. while its model downloads.</summary>
    public string? DraftNote { get; private set; }

    /// <summary>Push-to-talk starts when the microphone is free; it interrupts Link while it talks.</summary>
    public bool CanStartListening => Phase == VoicePhase.Idle;

    /// <summary>Link is saying one of its short words (see <see cref="Announce"/>).</summary>
    public bool IsSpeaking => _announcing is not null;

    public bool IsSpeechModelReady => _speechToText.IsModelReady;

    /// <summary>What the final pass is waiting on for a better model, e.g. its download; null when nothing.</summary>
    public string? FinalNote => _speechToText.Note;

    /// <summary>
    /// Push-to-talk: silences Link and opens the microphone. False: the selected microphone is not connected, so the
    /// Windows default one listens.
    /// </summary>
    public bool StartListening()
    {
        if (!CanStartListening) throw new InvalidOperationException("Voice input is busy.");
        return Open();
    }

    /// <summary>
    /// Closes the microphone and transcribes locally; null when the recording was too short or held no speech.
    /// </summary>
    public async Task<VoiceTranscript?> FinishListeningAsync()
    {
        if (Phase != VoicePhase.Listening) throw new InvalidOperationException("Voice input is not listening.");
        var listening = DescribeListening();
        var finishing = _time.GetTimestamp();
        SetPhase(VoicePhase.Finalizing);
        var live = _live!;
        _live = null;
        string? audioPath = null;
        try
        {
            AudioRecording recording;
            try
            {
                recording = _recorder.Stop();
            }
            finally
            {
                // Stop returns after the last block, so the live side has heard everything by now.
                _recorder.SamplesCaptured -= live.Accept;
            }

            audioPath = recording.FilePath!;
            var heard = await live.FinishAsync();
            // Whisper invents phrases for silence and noise, so nothing is transcribed without a signal or speech.
            if (recording.Duration < MinimumSpeechDuration || recording.IsSilent || heard == false)
            {
                DeleteRecording(audioPath);
                audioPath = null;
                _log($"[Voice] {listening}, no speech");
                if (recording.IsSilent)
                {
                    throw new InvalidOperationException(
                        "No sound from the microphone. Check the input device in Settings → Microphone.");
                }

                return null;
            }

            var text = await _speechToText.TranscribeAsync(audioPath, _settings.VoiceLanguage);
            _log($"[Voice] {listening}, {recording.Duration.TotalSeconds:0.0} s of it transcribed " +
                 $"{_time.GetElapsedTime(finishing).TotalMilliseconds:0} ms after listening ended");
            // The transcript has one canonical home, the prompt: raw audio is never sent.
            DeleteRecording(audioPath);
            _spokenLanguage = SpeechText.IsRussian(text) ? VoiceLanguage.Russian : VoiceLanguage.English;
            return new VoiceTranscript(text, _sendRequested);
        }
        catch (Exception exception) when (audioPath is not null)
        {
            throw new InvalidOperationException($"{exception.Message} Recording was kept locally.", exception);
        }
        finally
        {
            live.Dispose();
            _sendRequested = false;
            SetPhase(VoicePhase.Idle);
        }
    }

    /// <summary>Send was pressed while the user speaks: the transcript goes out as soon as it is ready.</summary>
    public void SendWhenTranscribed()
    {
        if (Phase is VoicePhase.Listening or VoicePhase.Finalizing) _sendRequested = true;
    }

    /// <summary>
    /// A short word of Link's own, such as an agent that started or finished, in the language the user speaks. It is
    /// said only while the voice is idle and never takes the floor: the phase stays Idle, so Send and push-to-talk work
    /// as if it were silent, and either silences it.
    /// </summary>
    public void Announce(string russian, string english)
    {
        if (!_settings.VoiceReplies || Phase != VoicePhase.Idle || _announcing is not null) return;
        var announcing = new CancellationTokenSource();
        _announcing = announcing;
        _ = AnnounceAsync(DraftLanguage() == VoiceLanguage.Russian ? (russian, "ru") : (english, "en"), announcing);
    }

    private async Task AnnounceAsync((string Text, string Language) words, CancellationTokenSource announcing)
    {
        try
        {
            await _textToSpeech.SpeakAsync(words.Text, SpeechOptions.From(_settings, words.Language), announcing.Token);
        }
        catch (OperationCanceledException)
        {
            // Silenced by whatever came next.
        }
        catch (Exception exception)
        {
            _log($"[Voice] announcement not said: {exception.Message}");
        }
        finally
        {
            if (_announcing == announcing) _announcing = null;
            announcing.Dispose();
        }
    }

    /// <summary>Esc or the Send hotkey while Link talks.</summary>
    public void StopSpeaking() => _announcing?.Cancel();

    /// <summary>Opens the microphone with recognition listening along; the phase says Listening once it is open.</summary>
    private bool Open()
    {
        IStreamingTranscription? live = null;
        try
        {
            // Drafts come from another thread; this session belongs to the one it runs on.
            _context = SynchronizationContext.Current;
            live = StartLive();
            var usedSelectedMicrophone = _recorder.Start(_settings.MicrophoneDeviceId);
            _openedAt = _time.GetTimestamp();
            _processorAtOpen = ProcessorTime();
            SetPhase(VoicePhase.Listening);
            return usedSelectedMicrophone;
        }
        catch
        {
            if (live is not null)
            {
                _recorder.SamplesCaptured -= live.Accept;
                live.Dispose();
            }

            _live = null;
            SetPhase(VoicePhase.Idle);
            throw;
        }
    }

    /// <summary>Starts recognition that listens along with the microphone and hands its drafts to this thread.</summary>
    private IStreamingTranscription StartLive()
    {
        var live = _streaming.Start(DraftLanguage(), _settings.LiveTranscription);
        live.DraftChanged += draft => Post(() => ShowDraft(live, draft));
        _live = live;
        DraftNote = live.Note;
        // The one microphone session feeds the recording and the live recognition alike.
        _recorder.SamplesCaptured += live.Accept;
        return live;
    }

    private void Post(Action action)
    {
        if (_context is null) action();
        else _context.Post(_ => action(), null);
    }

    /// <summary>
    /// For link.log: how long the microphone listened and how busy Link was meanwhile, e.g. "listened 42.0 s,
    /// Link CPU 1.9% of one core".
    /// </summary>
    private string DescribeListening()
    {
        var listened = _time.GetElapsedTime(_openedAt);
        var how = $"listened {listened.TotalSeconds:0.0} s";
        // Over a moment the CPU says more about what happened just before than about listening.
        if (listened < TimeSpan.FromSeconds(2)) return how;
        return $"{how}, Link CPU {(ProcessorTime() - _processorAtOpen) / listened * 100:0.0}% of one core";
    }

    private static TimeSpan ProcessorTime()
    {
        using var process = Process.GetCurrentProcess();
        return process.TotalProcessorTime;
    }

    /// <summary>The live draft's language: the chosen one, or under Auto the language of the last dictation.</summary>
    private VoiceLanguage DraftLanguage() =>
        _settings.VoiceLanguage == VoiceLanguage.Auto ? _spokenLanguage : _settings.VoiceLanguage;

    private void ShowDraft(IStreamingTranscription live, string draft)
    {
        // A draft that arrives after the key was released would overwrite the transcript.
        if (live == _live && Phase == VoicePhase.Listening) DraftChanged?.Invoke(draft);
    }

    private void SetPhase(VoicePhase phase)
    {
        if (phase == Phase) return;
        // An announcement gives way to the microphone.
        if (phase != VoicePhase.Idle) _announcing?.Cancel();
        var previous = Phase;
        Phase = phase;
        PhaseChanged?.Invoke(previous);
    }

    private static void DeleteRecording(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The recorder keeps only the latest recordings, so a file Windows still holds is pruned later.
        }
    }
}
