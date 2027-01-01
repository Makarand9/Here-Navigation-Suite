using System;
using System.Threading.Tasks;
using Windows.Media.SpeechSynthesis;
using Windows.UI.Xaml.Controls;
using HereNavigationSuite.Core;

namespace HereNavigationSuite.Services
{
    public static class VoiceTtsService
    {
        private static SpeechSynthesizer _synth;

        public static async Task SpeakAsync(MediaElement player, string text)
        {
            if (!AppSettings.VoiceGuidanceEnabled || player == null || string.IsNullOrWhiteSpace(text)) return;
            try
            {
                if (_synth == null) _synth = new SpeechSynthesizer();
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
}
