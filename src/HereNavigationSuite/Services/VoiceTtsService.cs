using System;
using System.Linq;
using System.Threading.Tasks;
using Windows.Media.SpeechRecognition;
using Windows.Media.SpeechSynthesis;
using Windows.UI.Xaml.Controls;
using HereNavigationSuite.Core;

namespace HereNavigationSuite.Services
{
    public static class VoiceTtsService
    {
        private static SpeechSynthesizer _synth;

        private static void SelectPreferredVoice()
        {
            if (_synth == null) return;
            try
            {
                string lang = (AppSettings.PreferredLanguage ?? "en").Trim().ToLowerInvariant();
                var voices = SpeechSynthesizer.AllVoices;
                if (voices == null || voices.Count == 0) return;

                // 1. Prefer female voice matching preferred language
                VoiceInformation match = voices.FirstOrDefault(v =>
                    v.Language != null &&
                    v.Language.ToLowerInvariant().StartsWith(lang) &&
                    v.Gender == VoiceGender.Female);

                // 2. Fallback to any voice matching preferred language
                if (match == null)
                {
                    match = voices.FirstOrDefault(v =>
                        v.Language != null &&
                        v.Language.ToLowerInvariant().StartsWith(lang));
                }

                // 3. Fallback to DefaultVoice, then any Female voice (default natural female fallback)
                if (match == null)
                {
                    match = SpeechSynthesizer.DefaultVoice ?? voices.FirstOrDefault(v => v.Gender == VoiceGender.Female);
                }

                if (match != null)
                {
                    _synth.Voice = match;
                }
            }
            catch { }
        }

        public static async Task SpeakAsync(MediaElement player, string text)
        {
            if (!AppSettings.VoiceGuidanceEnabled || player == null || string.IsNullOrWhiteSpace(text)) return;
            try
            {
                if (_synth == null) _synth = new SpeechSynthesizer();
                SelectPreferredVoice();
                SpeechSynthesisStream stream = await _synth.SynthesizeTextToStreamAsync(text);
                player.SetSource(stream, stream.ContentType);
                player.Play();
            }
            catch (Exception ex)
            {
                DiagLog.Warn("TTS", "Speech skipped: " + ex.Message);
            }
        }
    }

    public class VoiceInputResult
    {
        public bool Success { get; set; }
        public string Text { get; set; }
        public string StatusMessage { get; set; }
    }

    public static class VoiceInputService
    {
        public static async Task<VoiceInputResult> RecognizeQueryAsync()
        {
            try
            {
                using (var recognizer = new SpeechRecognizer())
                {
                    recognizer.UIOptions.AudiblePrompt = "Say a place, street, or city";
                    recognizer.UIOptions.ExampleText = "e.g. Mumbai, Pune, Fuel station";
                    recognizer.UIOptions.IsReadBackEnabled = false;
                    recognizer.UIOptions.ShowConfirmation = false;

                    await recognizer.CompileConstraintsAsync();
                    SpeechRecognitionResult res = await recognizer.RecognizeWithUIAsync();
                    if (res != null && res.Status == SpeechRecognitionResultStatus.Success && !string.IsNullOrWhiteSpace(res.Text))
                    {
                        string cleaned = res.Text.Trim().TrimEnd('.', ',', '!', '?');
                        DiagLog.Info("VOICE", "Recognized voice query: " + cleaned);
                        return new VoiceInputResult { Success = true, Text = cleaned, StatusMessage = "Heard: " + cleaned };
                    }
                    return new VoiceInputResult
                    {
                        Success = false,
                        Text = "",
                        StatusMessage = "No speech captured (" + (res != null ? res.Status.ToString() : "cancelled") + ")."
                    };
                }
            }
            catch (Exception ex)
            {
                DiagLog.Warn("VOICE", "Voice input unavailable: " + ex.Message);
                return new VoiceInputResult
                {
                    Success = false,
                    Text = "",
                    StatusMessage = "Mic/Speech unavailable on device (" + ex.Message + ")"
                };
            }
        }
    }
}
