using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Link.Desktop.Models;
using Link.Desktop.Services;

namespace Link.Desktop;

public partial class MainWindow
{
    private readonly PromptDraft _draft = new();

    // The box the phrase goes into (the card's goal, a task's composer), chosen when the key is pressed.
    private TextBox? _studioBox;

    /// <summary>Push-to-talk pressed: Link stops talking and listens right away.</summary>
    public void StartPushToTalk()
    {
        if (!_voice.CanStartListening) return;

        try
        {
            ShowPassive();
            if (ChooseVoiceBox() is null)
            {
                SetError("No box takes the words: open a task or the new task's card");
                return;
            }

            var usedSelectedMicrophone = _voice.StartListening();
            _cues.Play(SoundCue.Listening);
            SetStatus(!usedSelectedMicrophone
                ? "Selected microphone is not connected — listening on the Windows default"
                : _voice.DraftNote is { } note ? $"Listening — {note}" : "Listening — release to finish");
        }
        catch (Exception exception)
        {
            SetError(exception.Message);
        }
    }

    /// <summary>
    /// The words go into the box in view, the card's goal or the task's composer; over the task list there is none, so a new
    /// task's card opens for them.
    /// </summary>
    private TextBox? ChooseVoiceBox()
    {
        if (_agentPanel?.DictationBox is null) OpenAgentCard(TakeSnapshot(_projects.ActiveProject));

        return _studioBox = _agentPanel?.DictationBox;
    }

    public async Task StopPushToTalkAsync()
    {
        if (_voice.Phase != VoicePhase.Listening) return;
        await TranscribeAndSendAsync();
    }

    /// <summary>Turns the phrase into text in the prompt; it goes out when Send was pressed while the user spoke.</summary>
    private async Task TranscribeAndSendAsync()
    {
        VoiceTranscript? transcript;
        try
        {
            transcript = await _voice.FinishListeningAsync();
        }
        catch (Exception exception)
        {
            // The live words may be all that is left of the dictation, so they stay as typed text.
            _draft.Keep();
            SetError(exception.Message);
            return;
        }

        if (_studioBox is not { } box) return;
        // The final pass replaces the live words instead of adding a second version of them.
        ShowVoiceText(box, _draft.Commit(box.Text, transcript?.Text ?? string.Empty));
        if (transcript is null)
        {
            SetStatus("No speech heard — hold the key while speaking");
            return;
        }

        SetStatus("Voice transcribed");
        _agentPanel?.TakeDictation(box, transcript.SendRequested);
    }

    /// <summary>The Send hotkey: silences Link, sends the words once they are written, or sends the box in view.</summary>
    public void SendFromHotkey()
    {
        if (_voice.IsSpeaking) _voice.StopSpeaking();
        else if (_voice.Phase is VoicePhase.Listening or VoicePhase.Finalizing) _voice.SendWhenTranscribed();
        else if (_agentPanel?.DictationBox is { } box) _agentPanel.TakeDictation(box, send: true);
    }

    private void OnVoiceDraftChanged(string words)
    {
        if (_studioBox is { } box) ShowVoiceText(box, _draft.Show(box.Text, words));
    }

    /// <summary>Another voice stands in for the chosen one, e.g. after Gemini's free limit.</summary>
    public void ShowVoiceNotice(string message)
    {
        if (_voice.Phase is VoicePhase.Listening or VoicePhase.Finalizing) return;
        SetStatus(message);
    }

    private static void ShowVoiceText(TextBox box, string text)
    {
        if (box.Text == text) return;
        box.Text = text;
        // Dictated words arrive at the end: keep them in view.
        box.CaretIndex = text.Length;
        box.ScrollToEnd();
    }

    /// <summary>Typing into words that are still being recognized would mix with them, so the box they go into waits.</summary>
    private void UpdatePromptReadOnly()
    {
        if (_studioBox is { } box) box.IsReadOnly = _voice.Phase is VoicePhase.Listening or VoicePhase.Finalizing;
    }

    private void OnVoicePhaseChanged(VoicePhase previous)
    {
        var listening = _voice.Phase == VoicePhase.Listening;
        UpdatePromptReadOnly();
        ShellRim.BorderBrush = (Brush)FindResource(listening ? "RecordingRimBrush" : "RimLightBrush");
        LinkGlyph.Foreground = (Brush)FindResource(listening ? "SuccessBrush" : "BrandBrush");
        AnimateVoiceGlyph(start: listening);
        _agentPanel?.ShowVoice(listening, _voice.CanStartListening || listening);
        if (_voice.Phase == VoicePhase.Finalizing)
        {
            SetStatus(!_voice.IsSpeechModelReady ? "Downloading local speech model (first use)…"
                : _voice.FinalNote is { } note ? $"Transcribing locally… · {note}"
                : "Transcribing locally…");
        }
    }

    private void AnimateVoiceGlyph(bool start)
    {
        if (LinkGlyph.RenderTransform is not ScaleTransform scale) return;
        if (!start)
        {
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            scale.ScaleX = 1;
            scale.ScaleY = 1;
            return;
        }

        var pulse = new DoubleAnimation(1, 1.09, TimeSpan.FromMilliseconds(620))
        {
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
        };
        // Each frame of the pulse redraws the window while the microphone listens: a low frame rate keeps it cheap.
        Timeline.SetDesiredFrameRate(pulse, 24);
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, pulse);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, pulse.Clone());
    }
}
