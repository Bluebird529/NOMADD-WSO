using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using HarmonyLib;
using NuclearOption.Chat;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace NOMADD.WSO
{
    public class WsoCommsProtocol : MonoBehaviour
    {
        public const string WirePrefix = "[WSO1] ";
        private const int MaxChatLen = 128;
        private const float DedupWindowSec = 15f;
        private const float RateWindowSec = 30f;
        private const int MaxChatPerWindow = 5;

        private WsoSettings _settings;
        private AirfieldAnchorService _anchors;
        private WsoVoiceEngine _voice;

        private readonly List<float> _txTimestamps = new List<float>(8);
        private readonly Dictionary<string, float> _recentBroadcasts = new Dictionary<string, float>(64, StringComparer.Ordinal);
        private readonly Queue<PendingTx> _queuedTx = new Queue<PendingTx>(16);
        private GameObject _ejectHudRoot;
        private TextMeshProUGUI _ejectHudText;
        private bool _ejectHudActive;
        private float _ejectHudNextFlip;
        private bool _ejectHudRed = true;

        private struct PendingTx
        {
            public WsoPriority Priority;
            public string WirePayload;
            public float EnqueueTime;
        }

        public void Initialize(WsoSettings settings, AirfieldAnchorService anchors, WsoVoiceEngine voice)
        {
            _settings = settings;
            _anchors = anchors;
            _voice = voice;
        }

        public void SetEjectHud(bool active)
        {
            _ejectHudActive = active && _settings != null && _settings.MasterEnabled && _settings.HudTextEnabled;
            if (!_ejectHudActive)
            {
                if (_ejectHudRoot != null) _ejectHudRoot.SetActive(false);
                return;
            }
            EnsureEjectHud();
            ApplyCautionFont();
            if (_ejectHudRoot != null) _ejectHudRoot.SetActive(true);
        }

        private void EnsureEjectHud()
        {
            if (_ejectHudRoot != null) return;
            try
            {
                _ejectHudRoot = new GameObject("NOMADD_WSO_EjectHud", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler));
                UnityEngine.Object.DontDestroyOnLoad(_ejectHudRoot);
                Canvas canvas = _ejectHudRoot.GetComponent<Canvas>();
                canvas.renderMode = RenderMode.ScreenSpaceOverlay;
                canvas.sortingOrder = 400;
                CanvasScaler scaler = _ejectHudRoot.GetComponent<CanvasScaler>();
                scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
                scaler.referenceResolution = new Vector2(1920f, 1080f);

                GameObject textGo = new GameObject("EjectText", typeof(RectTransform), typeof(TextMeshProUGUI));
                textGo.transform.SetParent(_ejectHudRoot.transform, false);
                RectTransform rt = textGo.GetComponent<RectTransform>();
                rt.anchorMin = new Vector2(0.5f, 0.72f);
                rt.anchorMax = new Vector2(0.5f, 0.72f);
                rt.sizeDelta = new Vector2(640f, 90f);
                _ejectHudText = textGo.GetComponent<TextMeshProUGUI>();
                _ejectHudText.text = "EJECT";
                _ejectHudText.alignment = TextAlignmentOptions.Center;
                _ejectHudText.fontStyle = FontStyles.Bold;
                _ejectHudText.fontSize = 64f;
                _ejectHudText.color = Color.red;
                _ejectHudText.raycastTarget = false;
                ApplyCautionFont();
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"[HUD] Eject overlay failed: {ex.Message}");
            }
        }

        private void ApplyCautionFont()
        {
            if (_ejectHudText == null) return;

            TextMeshProUGUI sample = null;
            try
            {
                AircraftActionsReport report = SceneSingleton<AircraftActionsReport>.i;
                if (report != null)
                {
                    sample = Traverse.Create(report).Field("actionsText").GetValue<TextMeshProUGUI>();
                }
            }
            catch { }

            if (sample == null)
            {
                try
                {
                    FlightHud hud = SceneSingleton<FlightHud>.i;
                    if (hud != null) sample = hud.GetComponentInChildren<TextMeshProUGUI>(true);
                }
                catch { }
            }

            if (sample == null) return;
            if (sample.font != null) _ejectHudText.font = sample.font;
            if (sample.fontSharedMaterial != null) _ejectHudText.fontSharedMaterial = sample.fontSharedMaterial;
            _ejectHudText.fontSize = 64f;
        }

        private void TickEjectHud()
        {
            if (!_ejectHudActive || _ejectHudText == null) return;
            if (Time.unscaledTime < _ejectHudNextFlip) return;
            _ejectHudNextFlip = Time.unscaledTime + 0.5f;
            _ejectHudRed = !_ejectHudRed;
            _ejectHudText.color = _ejectHudRed ? Color.red : Color.yellow;
        }

        public void ReportHud(string text, float duration = 4.0f)
        {
            if (_settings == null || !_settings.MasterEnabled || !_settings.HudTextEnabled) return;
            if (string.IsNullOrEmpty(text)) return;

            try
            {
                if (SceneSingleton<AircraftActionsReport>.i != null)
                {
                    SceneSingleton<AircraftActionsReport>.i.ReportText($"WSO: {text}", duration);
                }
            }
            catch { }
        }

        public void BroadcastWire(WsoPriority priority, string dedupKey, string wirePayload)
        {
            if (_settings == null || !_settings.MasterEnabled || !_settings.TxEnabled) return;
            if (string.IsNullOrEmpty(wirePayload)) return;

            float now = Time.unscaledTime;
            PruneOldTimestamps(now);

            if (!string.IsNullOrEmpty(dedupKey) && _recentBroadcasts.TryGetValue(dedupKey, out float lastSent))
            {
                if (now - lastSent < DedupWindowSec) return;
            }

            string full = wirePayload.StartsWith("[WSO1]", StringComparison.Ordinal)
                ? wirePayload
                : WirePrefix + wirePayload;
            if (full.Length > MaxChatLen) full = full.Substring(0, MaxChatLen);

            bool canSendNow = _txTimestamps.Count < (priority == WsoPriority.P1_Critical ? MaxChatPerWindow : MaxChatPerWindow - 1);
            if (!canSendNow)
            {
                if (priority <= WsoPriority.P2_High && _queuedTx.Count < 8)
                {
                    _queuedTx.Enqueue(new PendingTx { Priority = priority, WirePayload = full, EnqueueTime = now });
                }
                return;
            }

            TrySendChat(full, now, dedupKey);
        }

        public void RecordExternalDedupKey(string key)
        {
            if (!string.IsNullOrEmpty(key))
            {
                _recentBroadcasts[key] = Time.unscaledTime;
            }
        }

        private void Update()
        {
            TickEjectHud();
            if (_queuedTx.Count == 0) return;
            float now = Time.unscaledTime;
            PruneOldTimestamps(now);

            if (_txTimestamps.Count >= MaxChatPerWindow - 1) return;

            PendingTx next = _queuedTx.Dequeue();
            if (now - next.EnqueueTime > 12f) return;
            TrySendChat(next.WirePayload, now, null);
        }

        private void TrySendChat(string full, float now, string dedupKey)
        {
            try
            {
                if (!ChatManager.CanSend(full, checkAsServer: false, realSend: false)) return;
                ChatManager.SendChatMessage(full, allChat: false);
                _txTimestamps.Add(now);
                if (!string.IsNullOrEmpty(dedupKey))
                {
                    _recentBroadcasts[dedupKey] = now;
                }
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"[Comms] Chat TX skipped: {ex.Message}");
            }
        }

        private void PruneOldTimestamps(float now)
        {
            for (int i = _txTimestamps.Count - 1; i >= 0; i--)
            {
                if (now - _txTimestamps[i] > RateWindowSec)
                {
                    _txTimestamps.RemoveAt(i);
                }
            }
        }

        public bool TryHandleIncomingChat(string senderName, string rawMessage, bool isOwnTx, out string localizedDisplay, out bool suppressVanillaTts)
        {
            localizedDisplay = rawMessage;
            suppressVanillaTts = false;

            if (string.IsNullOrEmpty(rawMessage) || !rawMessage.StartsWith("[WSO1]", StringComparison.Ordinal))
            {
                return false;
            }

            string body = rawMessage.Substring(6).Trim();
            string[] parts = body.Split('|');
            if (parts.Length >= 2)
            {
                string dedup = $"{parts[0]}|{parts[1]}";
                RecordExternalDedupKey(dedup);
            }

            suppressVanillaTts = true;
            if (_settings == null || !_settings.MasterEnabled || !_settings.ChatRxEnabled)
            {
                return true;
            }

            localizedDisplay = DecodeWireToLocalized(parts);
            if (!isOwnTx)
            {
                SpeakIncomingAsBraa(parts);
            }
            return true;
        }

        private string DecodeWireToLocalized(string[] parts)
        {
            if (parts.Length == 0) return "[WSO]";
            ParseWire(parts, out string tag, out string extra, out string afId, out int brg, out float rngM, out float altM,
                out int track, out string grid, out int moveBrg, out float speedMs, out int groupCount,
                out float deepM, out float wideM, out string split);

            string afName = afId;
            if (_anchors != null && _anchors.TryGetById(afId, out AnchorEntry entry))
            {
                afName = BraaFormat.AbbreviateAirfield(entry.DisplayName);
            }

            var sb = new StringBuilder(120);
            sb.Append("[WSO] ");
            if (groupCount >= 2) sb.Append(groupCount).Append(" BAN");
            else sb.Append(ReadableChatLabel(tag, extra));

            if (!string.IsNullOrEmpty(afName)) sb.Append(' ').Append(afName);
            if (brg >= 0) sb.Append(' ').Append(brg.ToString("000"));
            if (rngM > 0f) sb.Append('/').Append(BraaFormat.RangeShort(rngM));
            if (altM >= 0f && (tag == "AIR" || extra == "FTR" || extra == "HVT" || extra == "MRG" || groupCount >= 2))
            {
                sb.Append('/').Append(BraaFormat.AltShort(altM));
            }
            if (track >= 0 && string.IsNullOrEmpty(split))
            {
                sb.Append(" TRK ").Append(BraaFormat.TrackCardinal(track));
            }
            if (!string.IsNullOrEmpty(split)) sb.Append(' ').Append(split);
            if (deepM >= 0f && wideM >= 0f && string.IsNullOrEmpty(split))
            {
                sb.Append(' ').Append(BraaFormat.HalfUnitShort(deepM)).Append("D ");
                sb.Append(BraaFormat.HalfUnitShort(wideM)).Append('W');
            }
            if (!string.IsNullOrEmpty(grid)) sb.Append(" GRID ").Append(grid);
            if (moveBrg >= 0 && speedMs > 1.5f)
            {
                sb.Append(' ').Append(moveBrg.ToString("000")).Append('/').Append(BraaFormat.SpeedShort(speedMs));
            }

            string text = sb.ToString();
            return text.Length > 128 ? text.Substring(0, 128) : text;
        }

        private void SpeakIncomingAsBraa(string[] parts)
        {
            if (_voice == null || _settings == null || !_settings.VoiceEnabled) return;
            if (!GameManager.GetLocalAircraft(out Aircraft ac) || ac == null || ac.disabled) return;

            ParseWire(parts, out string tag, out string extra, out string afId, out int brg, out float rngM, out float altM,
                out int track, out string grid, out int moveBrg, out float speedMs, out int groupCount,
                out float deepM, out float wideM, out string split);

            if (brg < 0 || rngM <= 0f || string.IsNullOrEmpty(afId) || _anchors == null) return;
            if (!_anchors.TryGetById(afId, out AnchorEntry af)) return;

            GlobalPosition pos = AirfieldAnchorService.OffsetByBearing(af.Position, brg, rngM);
            if (altM >= 0f) pos.y = altM;

            string label = ReadableChatLabel(tag, extra);
            if (groupCount >= 2) label = groupCount + " bandits";
            bool air = tag == "AIR" || extra == "FTR" || extra == "HVT" || groupCount >= 2;
            string speech = BraaFormat.SelfBraaSpeechAt(ac, pos, track >= 0 ? track : 0, label, air, air && track >= 0);
            if (groupCount >= 2 && string.IsNullOrEmpty(split) && track >= 0)
            {
                speech = speech.TrimEnd('.') + $", tracking {BraaFormat.TrackSpeech(track)}, {BraaFormat.HalfUnitSpeech(deepM)} deep, {BraaFormat.HalfUnitSpeech(wideM)} wide.";
            }
            else if (groupCount >= 2 && !string.IsNullOrEmpty(split))
            {
                speech = speech.TrimEnd('.') + ", " + split.Replace(" BAN TRK ", " bandit track ").Replace("N ", "north ").Replace("S ", "south ").Replace("E ", "east ").Replace("W ", "west ") + ".";
            }
            _voice.Enqueue(WsoPriority.P3_Medium, speech, 6f, true);
        }

        private static void ParseWire(string[] parts, out string tag, out string extra, out string afId, out int brg,
            out float rngM, out float altM, out int track, out string grid, out int moveBrg, out float speedMs,
            out int groupCount, out float deepM, out float wideM, out string split)
        {
            tag = parts.Length > 0 ? parts[0] : string.Empty;
            extra = parts.Length > 1 ? parts[1] : string.Empty;
            afId = string.Empty;
            brg = -1;
            rngM = 0f;
            altM = -1f;
            track = -1;
            grid = string.Empty;
            moveBrg = -1;
            speedMs = 0f;
            groupCount = 0;
            deepM = -1f;
            wideM = -1f;
            split = string.Empty;

            if (extra.StartsWith("GRP:", StringComparison.OrdinalIgnoreCase))
            {
                int.TryParse(extra.Substring(4), out groupCount);
            }

            for (int i = 1; i < parts.Length; i++)
            {
                string p = parts[i];
                if (p.StartsWith("AF:", StringComparison.Ordinal)) afId = AirfieldAnchorService.NormalizeAfId(p);
                else if (p.StartsWith("B:", StringComparison.Ordinal) && int.TryParse(p.Substring(2), out int b)) brg = b;
                else if (p.StartsWith("R:", StringComparison.Ordinal) && float.TryParse(p.Substring(2), NumberStyles.Float, CultureInfo.InvariantCulture, out float km)) rngM = km * 1000f;
                else if (p.StartsWith("A:", StringComparison.Ordinal) && float.TryParse(p.Substring(2), NumberStyles.Float, CultureInfo.InvariantCulture, out float a)) altM = a;
                else if (p.StartsWith("T:", StringComparison.Ordinal) && int.TryParse(p.Substring(2), out int t)) track = t;
                else if (p.StartsWith("G:", StringComparison.Ordinal)) grid = p.Substring(2);
                else if (p.StartsWith("M:", StringComparison.Ordinal) && int.TryParse(p.Substring(2), out int m)) moveBrg = m;
                else if (p.StartsWith("S:", StringComparison.Ordinal)) float.TryParse(p.Substring(2), NumberStyles.Float, CultureInfo.InvariantCulture, out speedMs);
                else if (p.StartsWith("D:", StringComparison.Ordinal) && float.TryParse(p.Substring(2), NumberStyles.Float, CultureInfo.InvariantCulture, out float d)) deepM = d;
                else if (p.StartsWith("W:", StringComparison.Ordinal) && float.TryParse(p.Substring(2), NumberStyles.Float, CultureInfo.InvariantCulture, out float w)) wideM = w;
                else if (p.StartsWith("X:", StringComparison.Ordinal)) split = p.Substring(2);
            }
        }

        private static string ReadableChatLabel(string tag, string extra)
        {
            string token = extra ?? string.Empty;
            if (token.StartsWith("CRU", StringComparison.OrdinalIgnoreCase)) return "CRUISE";
            switch (token.ToUpperInvariant())
            {
                case "FTR": return "BANDIT";
                case "HVT": return "HVT";
                case "SAM": return "SAM";
                case "SHP": return "SHIP";
                case "MRG": return "MERGE";
                case "MSL": return "MISSILE";
                case "DMG": return "DAMAGE";
                case "EJT": return "EJECT";
                case "BNG": return "BINGO";
                case "WIN": return "WINCHESTER";
            }

            switch (tag)
            {
                case "NUK": return "NUKE";
                case "MSL": return "MISSILE";
                case "AIR": return "BANDIT";
                case "GND": return "SAM";
                case "NAV": return "SHIP";
                case "DEF": return string.IsNullOrEmpty(token) ? "DEFEND" : token;
                case "STS": return string.IsNullOrEmpty(token) ? "STATUS" : token;
                default: return string.IsNullOrEmpty(token) ? tag : token;
            }
        }
    }
}
