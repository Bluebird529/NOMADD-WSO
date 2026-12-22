using System;
using UnityEngine;

namespace NOMADD.WSO
{
    public enum VoiceOverlapMode
    {
        PriorityOwnCockpit = 0,
        Simultaneous = 1
    }

    public enum WsoPriority
    {
        P1_Critical = 1,
        P2_High = 2,
        P3_Medium = 3,
        P4_Low = 4
    }

    public class WsoSettings : MonoBehaviour
    {
        public bool MasterEnabled { get; private set; } = true;
        public bool VoiceEnabled { get; private set; } = true;
        public bool HudTextEnabled { get; private set; } = true;
        public bool TxEnabled { get; private set; } = true;
        public bool ChatRxEnabled { get; private set; } = true;

        public bool SurvivalEnabled { get; private set; } = true;
        public bool RwrEnabled { get; private set; } = true;
        public bool PictureEnabled { get; private set; } = true;
        public bool SystemsEnabled { get; private set; } = true;

        public bool SortieChatEnabled { get; private set; } = true;
        public bool ApSyncEnabled { get; private set; } = true;

        public int TtsSpeed { get; private set; } = 1;
        public int TtsVolume { get; private set; } = 80;
        public VoiceOverlapMode OverlapMode { get; private set; } = VoiceOverlapMode.PriorityOwnCockpit;
        public string PinnedAirfieldId { get; private set; } = string.Empty;
        public int PictureRangeUnits { get; private set; } = 40;

        public event Action OnSettingsChanged;

        public void Initialize()
        {
            MasterEnabled = Plugin.MasterEnabled?.Value ?? true;
            VoiceEnabled = Plugin.VoiceEnabled?.Value ?? true;
            HudTextEnabled = Plugin.HudTextEnabled?.Value ?? true;
            TxEnabled = Plugin.TxEnabled?.Value ?? true;
            ChatRxEnabled = Plugin.ChatRxEnabled?.Value ?? true;

            SurvivalEnabled = Plugin.SurvivalEnabled?.Value ?? true;
            RwrEnabled = Plugin.RwrEnabled?.Value ?? true;
            PictureEnabled = Plugin.PictureEnabled?.Value ?? true;
            SystemsEnabled = Plugin.SystemsEnabled?.Value ?? true;

            SortieChatEnabled = Plugin.SortieChatEnabled?.Value ?? true;
            ApSyncEnabled = Plugin.ApSyncEnabled?.Value ?? true;

            TtsSpeed = Mathf.Clamp(Plugin.TtsSpeed?.Value ?? 1, -10, 10);
            TtsVolume = Mathf.Clamp(Plugin.TtsVolume?.Value ?? 80, 0, 100);
            OverlapMode = Plugin.OverlapMode?.Value ?? VoiceOverlapMode.PriorityOwnCockpit;
            PinnedAirfieldId = Plugin.PinnedAirfieldId?.Value ?? string.Empty;
            PictureRangeUnits = SnapRangeUnits(Plugin.PictureRangeUnits?.Value ?? 40);
        }

        public static int SnapRangeUnits(int units)
        {
            if (units <= 0) return 0;
            int snapped = Mathf.Clamp(Mathf.RoundToInt(units / 5f) * 5, 5, 80);
            return snapped;
        }

        public bool IsInsidePictureRange(float meters)
        {
            if (PictureRangeUnits <= 0) return true;
            return meters <= BraaFormat.RangeUnitsToMeters(PictureRangeUnits);
        }

        public void ToggleMaster()
        {
            MasterEnabled = !MasterEnabled;
            if (Plugin.MasterEnabled != null) Plugin.MasterEnabled.Value = MasterEnabled;
            SaveAndNotify();
        }

        public void ToggleVoice()
        {
            VoiceEnabled = !VoiceEnabled;
            if (Plugin.VoiceEnabled != null) Plugin.VoiceEnabled.Value = VoiceEnabled;
            SaveAndNotify();
        }

        public void ToggleHudText()
        {
            HudTextEnabled = !HudTextEnabled;
            if (Plugin.HudTextEnabled != null) Plugin.HudTextEnabled.Value = HudTextEnabled;
            SaveAndNotify();
        }

        public void ToggleTx()
        {
            TxEnabled = !TxEnabled;
            if (Plugin.TxEnabled != null) Plugin.TxEnabled.Value = TxEnabled;
            SaveAndNotify();
        }

        public void ToggleChatRx()
        {
            ChatRxEnabled = !ChatRxEnabled;
            if (Plugin.ChatRxEnabled != null) Plugin.ChatRxEnabled.Value = ChatRxEnabled;
            SaveAndNotify();
        }

        public void ToggleSurvival()
        {
            SurvivalEnabled = !SurvivalEnabled;
            if (Plugin.SurvivalEnabled != null) Plugin.SurvivalEnabled.Value = SurvivalEnabled;
            SaveAndNotify();
        }

        public void ToggleRwr()
        {
            RwrEnabled = !RwrEnabled;
            if (Plugin.RwrEnabled != null) Plugin.RwrEnabled.Value = RwrEnabled;
            SaveAndNotify();
        }

        public void TogglePicture()
        {
            PictureEnabled = !PictureEnabled;
            if (Plugin.PictureEnabled != null) Plugin.PictureEnabled.Value = PictureEnabled;
            SaveAndNotify();
        }

        public void ToggleSystems()
        {
            SystemsEnabled = !SystemsEnabled;
            if (Plugin.SystemsEnabled != null) Plugin.SystemsEnabled.Value = SystemsEnabled;
            SaveAndNotify();
        }

        public void ToggleSortieChat()
        {
            SortieChatEnabled = !SortieChatEnabled;
            if (Plugin.SortieChatEnabled != null) Plugin.SortieChatEnabled.Value = SortieChatEnabled;
            SaveAndNotify();
        }

        public void ToggleApSync()
        {
            ApSyncEnabled = !ApSyncEnabled;
            if (Plugin.ApSyncEnabled != null) Plugin.ApSyncEnabled.Value = ApSyncEnabled;
            SaveAndNotify();
        }

        public void SetTtsSpeed(int speed)
        {
            int clamped = Mathf.Clamp(speed, -10, 10);
            if (TtsSpeed == clamped) return;
            TtsSpeed = clamped;
            if (Plugin.TtsSpeed != null) Plugin.TtsSpeed.Value = clamped;
            SaveAndNotify();
        }

        public void SetTtsVolume(int volume)
        {
            int clamped = Mathf.Clamp(volume, 0, 100);
            if (TtsVolume == clamped) return;
            TtsVolume = clamped;
            if (Plugin.TtsVolume != null) Plugin.TtsVolume.Value = clamped;
            SaveAndNotify();
        }

        public void SetOverlapMode(VoiceOverlapMode mode)
        {
            if (OverlapMode == mode) return;
            OverlapMode = mode;
            if (Plugin.OverlapMode != null) Plugin.OverlapMode.Value = mode;
            SaveAndNotify();
        }

        public void ToggleOverlapMode()
        {
            SetOverlapMode(OverlapMode == VoiceOverlapMode.PriorityOwnCockpit
                ? VoiceOverlapMode.Simultaneous
                : VoiceOverlapMode.PriorityOwnCockpit);
        }

        public void SetPinnedAirfieldId(string id)
        {
            PinnedAirfieldId = id ?? string.Empty;
            if (Plugin.PinnedAirfieldId != null) Plugin.PinnedAirfieldId.Value = PinnedAirfieldId;
            SaveAndNotify();
        }

        public void SetPictureRangeUnits(int units)
        {
            int snapped = SnapRangeUnits(units);
            if (PictureRangeUnits == snapped) return;
            PictureRangeUnits = snapped;
            if (Plugin.PictureRangeUnits != null) Plugin.PictureRangeUnits.Value = snapped;
            SaveAndNotify();
        }

        private void SaveAndNotify()
        {
            Plugin.Instance?.Config.Save();
            OnSettingsChanged?.Invoke();
        }
    }
}
