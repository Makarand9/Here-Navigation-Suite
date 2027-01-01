using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading.Tasks;
using Windows.Data.Json;
using Windows.Media.Capture;
using Windows.Media.MediaProperties;
using Windows.Media.SpeechRecognition;
using Windows.Media.SpeechSynthesis;
using Windows.Storage.Streams;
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

                VoiceInformation match = voices.FirstOrDefault(v =>
                    v.Language != null &&
                    v.Language.ToLowerInvariant().StartsWith(lang) &&
                    v.Gender == VoiceGender.Female);

                if (match == null)
                {
                    match = voices.FirstOrDefault(v =>
                        v.Language != null &&
                        v.Language.ToLowerInvariant().StartsWith(lang));
                }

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
        public bool FallbackToKeyboardMic { get; set; }
        public string Text { get; set; }
        public string StatusMessage { get; set; }
    }

    public static class VoiceInputService
    {
        private static readonly HttpClient SttHttp = new HttpClient { Timeout = TimeSpan.FromSeconds(18) };

        /// <summary>
        /// 3-Tier W10M Microphone Engine (Bypasses retired Cortana cloud servers):
        /// 1) Direct hardware MediaCapture WAV -> Groq Whisper (when free Groq key set in Settings)
        /// 2) 100% On-Device Local SpeechRecognitionListConstraint (works offline without Cortana!)
        /// 3) Instant Keyboard Mic handoff (InputScope=Search)
        /// </summary>
        public static async Task<VoiceInputResult> RecognizeQueryAsync(IEnumerable<string> extraHints = null)
        {
            // TIER 1: Direct Lumia 930 hardware mic (MediaCapture) -> Groq Whisper STT (Zero Cortana!)
            if (!string.IsNullOrWhiteSpace(AppSettings.GroqApiKey))
            {
                VoiceInputResult whisperRes = await CaptureAndTranscribeGroqAsync();
                if (whisperRes != null) return whisperRes;
            }

            // TIER 2: Local On-Device W10M SpeechRecognitionListConstraint (Zero cloud dependency!)
            try
            {
                var phrases = new List<string>
                {
                    "Fuel", "Petrol pump", "Gas station", "ATM", "Bank",
                    "Hospital", "Pharmacy", "Food", "Restaurant", "Hotel",
                    "Mumbai", "Pune", "Nashik", "Nagpur", "Jalgaon", "Bhusawal",
                    "Sakli", "Aurangabad", "Thane", "Surat", "Indore", "Delhi",
                    "Bengaluru", "Hyderabad", "Chennai", "Kolkata", "Goa", "Home", "Work"
                };
                if (extraHints != null)
                {
                    foreach (string h in extraHints)
                    {
                        if (!string.IsNullOrWhiteSpace(h) && !phrases.Contains(h.Trim()))
                            phrases.Add(h.Trim());
                    }
                }

                using (var recognizer = new SpeechRecognizer())
                {
                    recognizer.Constraints.Add(new SpeechRecognitionListConstraint(phrases, "localPlaces"));
                    recognizer.UIOptions.AudiblePrompt = "Say a place or category (Fuel, ATM, Hospital, City)";
                    recognizer.UIOptions.ExampleText = "e.g. Petrol pump, ATM, Mumbai, Pune";
                    recognizer.UIOptions.IsReadBackEnabled = false;
                    recognizer.UIOptions.ShowConfirmation = false;

                    SpeechRecognitionCompilationResult comp = await recognizer.CompileConstraintsAsync();
                    if (comp.Status == SpeechRecognitionResultStatus.Success)
                    {
                        SpeechRecognitionResult res = await recognizer.RecognizeWithUIAsync();
                        if (res != null && res.Status == SpeechRecognitionResultStatus.Success && !string.IsNullOrWhiteSpace(res.Text))
                        {
                            string cleaned = res.Text.Trim().TrimEnd('.', ',', '!', '?');
                            DiagLog.Info("VOICE", "Local W10M speech recognized: " + cleaned);
                            return new VoiceInputResult { Success = true, Text = cleaned, StatusMessage = "Heard: " + cleaned };
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                DiagLog.Warn("VOICE", "Local W10M speech fallback: " + ex.Message);
            }

            // TIER 3: Seamless Keyboard Mic Handoff
            return new VoiceInputResult
            {
                Success = false,
                FallbackToKeyboardMic = true,
                Text = "",
                StatusMessage = "Type below or add a free Groq Whisper key in Settings for full multilingual voice."
            };
        }

        private static async Task<VoiceInputResult> CaptureAndTranscribeGroqAsync()
        {
            MediaCapture capture = null;
            InMemoryRandomAccessStream audioStream = null;
            try
            {
                capture = new MediaCapture();
                var settings = new MediaCaptureInitializationSettings
                {
                    StreamingCaptureMode = StreamingCaptureMode.Audio
                };
                await capture.InitializeAsync(settings);

                audioStream = new InMemoryRandomAccessStream();
                MediaEncodingProfile profile = MediaEncodingProfile.CreateWav(AudioEncodingQuality.Low);
                await capture.StartRecordToStreamAsync(profile, audioStream);
                await Task.Delay(4200);
                await capture.StopRecordAsync();

                audioStream.Seek(0);
                byte[] wavBytes = new byte[audioStream.Size];
                using (var reader = new DataReader(audioStream.GetInputStreamAt(0)))
                {
                    await reader.LoadAsync((uint)audioStream.Size);
                    reader.ReadBytes(wavBytes);
                }

                using (var req = new HttpRequestMessage(HttpMethod.Post, "https://api.groq.com/openai/v1/audio/transcriptions"))
                {
                    req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", AppSettings.GroqApiKey.Trim());
                    using (var form = new MultipartFormDataContent())
                    {
                        var fileContent = new ByteArrayContent(wavBytes);
                        fileContent.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
                        form.Add(fileContent, "file", "voice.wav");
                        form.Add(new StringContent("whisper-large-v3-turbo"), "model");
                        if (!string.IsNullOrWhiteSpace(AppSettings.PreferredLanguage))
                        {
                            form.Add(new StringContent(AppSettings.PreferredLanguage.Trim()), "language");
                        }
                        req.Content = form;

                        HttpResponseMessage resp = await SttHttp.SendAsync(req);
                        string body = await resp.Content.ReadAsStringAsync();
                        if (resp.IsSuccessStatusCode)
                        {
                            JsonObject obj = JsonObject.Parse(body);
                            string text = obj.GetNamedString("text", "").Trim().TrimEnd('.', ',', '!', '?');
                            if (!string.IsNullOrWhiteSpace(text))
                            {
                                DiagLog.Info("VOICE", "Groq Whisper heard: " + text);
                                return new VoiceInputResult { Success = true, Text = text, StatusMessage = "Heard: " + text };
                            }
                        }
                        else
                        {
                            DiagLog.Warn("VOICE", "Groq Whisper HTTP " + (int)resp.StatusCode + ": " + body);
                        }
                    }
                }
                return new VoiceInputResult
                {
                    Success = false,
                    FallbackToKeyboardMic = true,
                    Text = "",
                    StatusMessage = "Could not hear clearly — try again or type below."
                };
            }
            catch (Exception ex)
            {
                DiagLog.Warn("VOICE", "MediaCapture/Groq error: " + ex.Message);
                return null;
            }
            finally
            {
                if (capture != null) { try { capture.Dispose(); } catch { } }
                if (audioStream != null) { try { audioStream.Dispose(); } catch { } }
            }
        }
    }
}
