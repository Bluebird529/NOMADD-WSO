using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text.RegularExpressions;
using HarmonyLib;
using SpeechLib;
using UnityEngine;

namespace NOMADD.WSO
{
    public class WsoVoiceEngine : MonoBehaviour
    {
        private struct QueuedUtterance
        {
            public WsoPriority Priority;
            public string SpokenText;
            public float EnqueueTime;
            public float MaxAgeSeconds;
            public bool IsOwnCockpit;
        }

        private WsoSettings _settings;
        private WindowsTTS _persistentTts;
        private readonly List<WindowsTTS> _overlapTts = new List<WindowsTTS>(4);
        private readonly List<QueuedUtterance> _queue = new List<QueuedUtterance>(16);
        private static SpObjectToken _preferredVoice;
        private static string _preferredVoiceName;
        private static bool _preferredVoiceResolved;
        private static bool _preferredVoiceLogged;

        private WsoPriority _activePriority = WsoPriority.P4_Low;
        private bool _activeIsOwnCockpit;
        private float _activeSpeakEndEstimate;
        private float _lastExternalChatSpeechTime;

        private static readonly FieldInfo TtsVoiceField = AccessTools.Field(typeof(WindowsTTS), "voice");

        private bool _pausedSpeech;
        private bool _allowTestWhilePaused;

        public bool IsSpeakingOwnCockpit =>
            _settings != null &&
            _settings.OverlapMode == VoiceOverlapMode.PriorityOwnCockpit &&
            (_activeIsOwnCockpit && (Time.unscaledTime < _activeSpeakEndEstimate || (_persistentTts != null && _persistentTts.IsPlaying())));

        public void Initialize(WsoSettings settings)
        {
            _settings = settings;
            try
            {
                _persistentTts = CreateConfiguredTts();
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"[Voice] Persistent WindowsTTS unavailable: {ex.Message}");
                _persistentTts = null;
            }
        }

        public void NotifyExternalChatSpeechStarted()
        {
            _lastExternalChatSpeechTime = Time.unscaledTime;
        }

        public bool ShouldSuppressVanillaChatTts()
        {
            if (_settings == null) return false;
            if (_settings.OverlapMode == VoiceOverlapMode.Simultaneous) return false;
            if (!_settings.MasterEnabled || !_settings.VoiceEnabled) return false;

            if (IsSpeakingOwnCockpit) return true;
            for (int i = 0; i < _queue.Count; i++)
            {
                if (_queue[i].IsOwnCockpit && (int)_queue[i].Priority <= 2)
                {
                    return true;
                }
            }
            return false;
        }

        public static bool IsSimPaused() => Time.timeScale <= 0.001f;

        public void Enqueue(WsoPriority priority, string rawText, float maxAgeSeconds = 5f, bool isOwnCockpit = true)
        {
            if (_settings == null || !_settings.MasterEnabled || !_settings.VoiceEnabled) return;
            if (string.IsNullOrWhiteSpace(rawText)) return;

            string spoken = FormatForSpeech(rawText);
            if (string.IsNullOrEmpty(spoken)) return;

            if (priority == WsoPriority.P1_Critical && isOwnCockpit)
            {
                for (int i = _queue.Count - 1; i >= 0; i--)
                {
                    if (_queue[i].Priority != WsoPriority.P1_Critical)
                    {
                        _queue.RemoveAt(i);
                    }
                }
                if (IsSimPaused())
                {
                    _queue.Insert(0, new QueuedUtterance
                    {
                        Priority = priority,
                        SpokenText = spoken,
                        EnqueueTime = Time.unscaledTime,
                        MaxAgeSeconds = Mathf.Max(maxAgeSeconds, 8f),
                        IsOwnCockpit = isOwnCockpit
                    });
                    return;
                }
                SpeakImmediate(priority, spoken, isOwnCockpit);
                return;
            }

            if (_settings.OverlapMode == VoiceOverlapMode.PriorityOwnCockpit && isOwnCockpit && priority == WsoPriority.P2_High)
            {
                for (int i = _queue.Count - 1; i >= 0; i--)
                {
                    if (!_queue[i].IsOwnCockpit || (int)_queue[i].Priority > 2)
                    {
                        _queue.RemoveAt(i);
                    }
                }
            }

            for (int i = 0; i < _queue.Count; i++)
            {
                if (string.Equals(_queue[i].SpokenText, spoken, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }
            }

            if (_queue.Count >= 12)
            {
                _queue.RemoveAt(_queue.Count - 1);
            }

            _queue.Add(new QueuedUtterance
            {
                Priority = priority,
                SpokenText = spoken,
                EnqueueTime = Time.unscaledTime,
                MaxAgeSeconds = maxAgeSeconds,
                IsOwnCockpit = isOwnCockpit
            });

            _queue.Sort((a, b) =>
            {
                int p = ((int)a.Priority).CompareTo((int)b.Priority);
                return p != 0 ? p : a.EnqueueTime.CompareTo(b.EnqueueTime);
            });
        }

        public void SpeakTestVoice()
        {
            int speed = _settings != null ? _settings.TtsSpeed : 1;
            int vol = _settings != null ? _settings.TtsVolume : 80;
            _allowTestWhilePaused = true;
            SpeakImmediate(WsoPriority.P2_High, FormatForSpeech("WSO voice check. Systems nominal."), true, speed, vol);
        }

        private void Update()
        {
            if (_settings == null || !_settings.MasterEnabled || !_settings.VoiceEnabled)
            {
                _queue.Clear();
                return;
            }

            if (IsSimPaused() && !_allowTestWhilePaused)
            {
                PauseActiveSpeech();
                return;
            }

            if (_pausedSpeech)
            {
                ResumeActiveSpeech();
            }

            float now = Time.unscaledTime;
            for (int i = _queue.Count - 1; i >= 0; i--)
            {
                if (now - _queue[i].EnqueueTime > _queue[i].MaxAgeSeconds)
                {
                    _queue.RemoveAt(i);
                }
            }

            if (_queue.Count == 0) return;

            bool busy = _persistentTts != null ? _persistentTts.IsPlaying() : (now < _activeSpeakEndEstimate);
            if (busy) return;

            if (_settings.OverlapMode == VoiceOverlapMode.PriorityOwnCockpit && !_queue[0].IsOwnCockpit)
            {
                if (now - _activeSpeakEndEstimate < 0.8f) return;
            }

            QueuedUtterance next = _queue[0];
            _queue.RemoveAt(0);
            SpeakImmediate(next.Priority, next.SpokenText, next.IsOwnCockpit);
        }

        private void SpeakImmediate(WsoPriority priority, string spoken, bool isOwnCockpit, int? overrideSpeed = null, int? overrideVolume = null)
        {
            bool testSpeak = _allowTestWhilePaused;
            _allowTestWhilePaused = false;
            if (IsSimPaused() && !testSpeak) return;

            int speed = overrideSpeed ?? (_settings != null ? _settings.TtsSpeed : 1);
            int volume = overrideVolume ?? (_settings != null ? _settings.TtsVolume : 80);

            _activePriority = priority;
            _activeIsOwnCockpit = isOwnCockpit;
            float estSeconds = Mathf.Clamp(spoken.Length * 0.065f, 0.9f, 8.0f);
            _activeSpeakEndEstimate = Time.unscaledTime + estSeconds;

            try
            {
                if (_settings != null && _settings.OverlapMode == VoiceOverlapMode.Simultaneous)
                {
                    WindowsTTS overlap = CreateConfiguredTts();
                    _overlapTts.Add(overlap);
                    overlap.Speak(speed, volume, spoken, false);
                    PruneOverlapTts();
                    return;
                }

                if (_persistentTts == null)
                {
                    _persistentTts = CreateConfiguredTts();
                }
                else
                {
                    ApplyPreferredVoice(_persistentTts);
                }

                // WindowsTTS.Speak uses SVSFlagsAsync | SVSFPurgeBeforeSpeak (flags = 3), preempting prior speech
                _persistentTts.Speak(speed, volume, spoken, false);
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"[Voice] Speak error: {ex.Message}");
            }
        }

        private static WindowsTTS CreateConfiguredTts()
        {
            WindowsTTS tts = new WindowsTTS();
            ApplyPreferredVoice(tts);
            return tts;
        }

        private static void ApplyPreferredVoice(WindowsTTS tts)
        {
            if (tts == null) return;
            try
            {
                SpObjectToken token = ResolvePreferredVoice();
                if (token == null) return;

                object voiceObj = TtsVoiceField?.GetValue(tts);
                ISpeechVoice voice = voiceObj as ISpeechVoice;
                if (voice == null) return;
                voice.Voice = token;

                if (!_preferredVoiceLogged)
                {
                    _preferredVoiceLogged = true;
                    Plugin.Log?.LogInfo($"[Voice] Using Windows natural voice: {_preferredVoiceName}");
                }
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"[Voice] Natural voice select failed: {ex.Message}");
            }
        }

        private static SpObjectToken ResolvePreferredVoice()
        {
            if (_preferredVoiceResolved) return _preferredVoice;
            _preferredVoiceResolved = true;

            _preferredVoice = CreateOneCoreToken(
                @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Speech_OneCore\Voices\Tokens\MSTTS_V110_enUS_MarkM",
                "Microsoft Mark");
            if (_preferredVoice == null)
            {
                _preferredVoice = CreateOneCoreToken(
                    @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Speech_OneCore\Voices\Tokens\MSTTS_V110_enUS_DavidM",
                    "Microsoft David");
            }
            if (_preferredVoice == null)
            {
                Plugin.Log?.LogWarning("[Voice] No Windows natural male voice found; keeping the default SAPI voice.");
            }
            return _preferredVoice;
        }

        private static SpObjectToken CreateOneCoreToken(string tokenId, string displayName)
        {
            if (string.IsNullOrEmpty(tokenId)) return null;
            try
            {
                SpObjectToken token = (SpObjectToken)new SpObjectTokenClass();
                token.SetId(tokenId, "", false);
                _preferredVoiceName = displayName;
                try
                {
                    string desc = token.GetDescription(0);
                    if (!string.IsNullOrEmpty(desc)) _preferredVoiceName = desc;
                }
                catch
                {
                    // Description is optional; the token itself is enough to select the voice.
                }
                return token;
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"[Voice] Could not open {displayName}: {ex.Message}");
                return null;
            }
        }

        private void PruneOverlapTts()
        {
            for (int i = _overlapTts.Count - 1; i >= 0; i--)
            {
                WindowsTTS tts = _overlapTts[i];
                if (tts == null || !tts.IsPlaying())
                {
                    _overlapTts.RemoveAt(i);
                }
            }
        }

        private void PauseActiveSpeech()
        {
            if (_pausedSpeech || _persistentTts == null) return;
            try
            {
                object voice = TtsVoiceField?.GetValue(_persistentTts);
                if (voice == null) return;
                MethodInfo pause = AccessTools.Method(voice.GetType(), "Pause");
                if (pause != null)
                {
                    pause.Invoke(voice, null);
                    _pausedSpeech = true;
                    return;
                }

                MethodInfo speak = AccessTools.Method(voice.GetType(), "Speak");
                if (speak != null)
                {
                    var parms = speak.GetParameters();
                    if (parms.Length >= 2)
                    {
                        object flags = Enum.ToObject(parms[1].ParameterType, 2);
                        speak.Invoke(voice, new object[] { string.Empty, flags });
                    }
                }
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"[Voice] Pause failed: {ex.Message}");
            }
        }

        private void ResumeActiveSpeech()
        {
            if (!_pausedSpeech || _persistentTts == null)
            {
                _pausedSpeech = false;
                return;
            }
            try
            {
                object voice = TtsVoiceField?.GetValue(_persistentTts);
                MethodInfo resume = voice != null ? AccessTools.Method(voice.GetType(), "Resume") : null;
                resume?.Invoke(voice, null);
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"[Voice] Resume failed: {ex.Message}");
            }
            _pausedSpeech = false;
        }

        public static string FormatForSpeech(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return string.Empty;
            string s = Regex.Replace(raw, "<[^>]+>", " ");
            s = s.Replace("—", ", ").Replace("|", ", ").Replace("°", " degrees");
            s = Regex.Replace(s, @"\bnm\b", " nautical miles", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"\bkm/h\b", " kilometers per hour", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"\bkm\b", " kilometers", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"\bft\b", " feet", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"\bkt\b", " knots", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"\bm/s\b", " meters per second", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"\bWSO1?\b", "Wizzo", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"\s+", " ").Trim();
            return s;
        }
    }
}
