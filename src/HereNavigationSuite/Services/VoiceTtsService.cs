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

        private static bool IsWhisperHallucination(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return true;
            string low = text.Trim().ToLowerInvariant().Trim('.', ',', '!', '?', ' ');
            if (low.Length < 2) return true;
            string[] junk = new[]
            {
                "thank you", "thanks", "thanks for watching", "thank you for watching",
                "i am sorry", "i'm sorry", "i am sorry, thank you", "i'm sorry, thank you",
                "sorry, thank you", "you", "bye", "goodbye", "subscribe", "like and subscribe",
                "subtitles by", "amara.org", "translated by", "music", "applause"
            };
            for (int i = 0; i < junk.Length; i++)
            {
                if (low == junk[i] || low.StartsWith("thank you for watching") || low.StartsWith("subtitles by"))
                    return true;
            }
            return false;
        }

        private static int AnalyzeAndNormalizeWavPcm16(byte[] wavBytes, out double rms)
        {
            rms = 0.0;
            if (wavBytes == null || wavBytes.Length < 64) return 0;

            int dataOffset = 44;
            int dataLen = wavBytes.Length - 44;
            for (int i = 12; i < Math.Min(wavBytes.Length - 8, 512); i++)
            {
                if (wavBytes[i] == (byte)'d' && wavBytes[i + 1] == (byte)'a' &&
                    wavBytes[i + 2] == (byte)'t' && wavBytes[i + 3] == (byte)'a')
                {
                    int chunkLen = wavBytes[i + 4] | (wavBytes[i + 5] << 8) | (wavBytes[i + 6] << 16) | (wavBytes[i + 7] << 24);
                    dataOffset = i + 8;
                    if (chunkLen > 0 && dataOffset + chunkLen <= wavBytes.Length) dataLen = chunkLen;
                    else dataLen = wavBytes.Length - dataOffset;
                    break;
                }
            }

            int sampleCount = dataLen / 2;
            if (sampleCount <= 0) return 0;

            int peak = 0;
            double sumSq = 0.0;
            for (int s = 0; s < sampleCount; s++)
            {
                int idx = dataOffset + s * 2;
                short sample = (short)(wavBytes[idx] | (wavBytes[idx + 1] << 8));
                int abs = sample == short.MinValue ? 32767 : Math.Abs(sample);
                if (abs > peak) peak = abs;
                sumSq += (double)sample * sample;
            }
            rms = Math.Sqrt(sumSq / sampleCount);

            // Auto-normalize quiet Lumia 930 mic recordings so Whisper hears speech cleanly (max 8x gain)
            if (peak >= 120 && peak < 14000)
            {
                double gain = Math.Min(8.0, 24000.0 / peak);
                for (int s = 0; s < sampleCount; s++)
                {
                    int idx = dataOffset + s * 2;
                    short sample = (short)(wavBytes[idx] | (wavBytes[idx + 1] << 8));
                    int boosted = (int)Math.Round(sample * gain);
                    if (boosted > 32767) boosted = 32767;
                    else if (boosted < -32768) boosted = -32768;
                    wavBytes[idx] = (byte)(boosted & 0xFF);
                    wavBytes[idx + 1] = (byte)((boosted >> 8) & 0xFF);
                }
            }
            return peak;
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
                    StreamingCaptureMode = StreamingCaptureMode.Audio,
                    MediaCategory = MediaCategory.Speech,
                    AudioProcessing = Windows.Media.AudioProcessing.Default
                };
                await capture.InitializeAsync(settings);

                audioStream = new InMemoryRandomAccessStream();
                MediaEncodingProfile profile = MediaEncodingProfile.CreateWav(AudioEncodingQuality.Medium);
                profile.Audio = AudioEncodingProperties.CreatePcm(16000, 1, 16);
                await capture.StartRecordToStreamAsync(profile, audioStream);
                await Task.Delay(4000);
                await capture.StopRecordAsync();

                audioStream.Seek(0);
                byte[] wavBytes = new byte[audioStream.Size];
                using (var reader = new DataReader(audioStream.GetInputStreamAt(0)))
                {
                    await reader.LoadAsync((uint)audioStream.Size);
                    reader.ReadBytes(wavBytes);
                }

                double rms;
                int peak = AnalyzeAndNormalizeWavPcm16(wavBytes, out rms);
                DiagLog.Info("VOICE", "Mic WAV bytes=" + wavBytes.Length + " peak=" + peak + " rms=" + Math.Round(rms, 1));
                if (peak < 120)
                {
                    return new VoiceInputResult
                    {
                        Success = false,
                        FallbackToKeyboardMic = true,
                        Text = "",
                        StatusMessage = "Mic heard silence (peak=" + peak + ") — check Privacy > Microphone or speak closer."
                    };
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
                        form.Add(new StringContent("0"), "temperature");
                        form.Add(new StringContent("Navigation search for cities, streets, and places: Mumbai, Pune, Sakli, Jalgaon, Nashik, petrol pump, ATM, hospital, railway station."), "prompt");
                        string lang = (AppSettings.PreferredLanguage ?? "").Trim().ToLowerInvariant();
                        if (lang.Contains("-")) lang = lang.Split('-')[0];
                        if (lang.Length == 2)
                        {
                            form.Add(new StringContent(lang), "language");
                        }
                        req.Content = form;

                        HttpResponseMessage resp = await SttHttp.SendAsync(req);
                        string body = await resp.Content.ReadAsStringAsync();
                        if (resp.IsSuccessStatusCode)
                        {
                            JsonObject obj = JsonObject.Parse(body);
                            string text = obj.GetNamedString("text", "").Trim().TrimEnd('.', ',', '!', '?');
                            if (!string.IsNullOrWhiteSpace(text) && !IsWhisperHallucination(text))
                            {
                                DiagLog.Info("VOICE", "Groq Whisper heard: " + text);
                                return new VoiceInputResult { Success = true, Text = text, StatusMessage = "Heard: " + text };
                            }
                            DiagLog.Warn("VOICE", "Groq Whisper ignored hallucination/empty: '" + text + "'");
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
                    StatusMessage = "Could not hear clearly — speak closer and try again."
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
