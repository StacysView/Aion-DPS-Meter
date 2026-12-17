using System.Globalization;
using System.Speech.Synthesis;

namespace AionDPS.Ui;

/// <summary>
/// Says a boss mechanic aloud with a Windows voice of the meter's language when there is one (Stacy, 2026-12-17: the cast bar's
/// mechanics, also spoken). A newer mechanic cuts the one still being said, so the voice never lags behind the fight.
/// </summary>
public static class MechanicSpeech
{
    private static SpeechSynthesizer? _voice;
    private static string? _voiceLanguage;
    private static bool _broken;

    public static void Say(string text)
    {
        if (_broken || string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        try
        {
            string language = LocalizationManager.Instance.Language;
            if (_voice is null)
            {
                _voice = new SpeechSynthesizer();
                _voice.SetOutputToDefaultAudioDevice();
                _voice.Rate = 2;
            }

            if (_voiceLanguage != language)
            {
                _voiceLanguage = language;
                InstalledVoice? match = _voice.GetInstalledVoices()
                    .FirstOrDefault(v => v.Enabled && v.VoiceInfo.Culture.TwoLetterISOLanguageName.Equals(language, StringComparison.OrdinalIgnoreCase));
                if (match is not null)
                {
                    _voice.SelectVoice(match.VoiceInfo.Name);
                }
            }

            _voice.SpeakAsyncCancelAll();
            _voice.SpeakAsync(text.Replace("/", ", "));
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            _broken = true; // no speech engine on this PC: the bar keeps working, silent
        }
    }
}
