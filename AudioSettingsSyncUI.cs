using System;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;

namespace NOMADD.WSO
{
    public class AudioSettingsSyncUI : MonoBehaviour
    {
        private WsoSettings _settings;
        private WsoVoiceEngine _voice;

        private Slider _volSlider;
        private Text _volValue;
        private Slider _spdSlider;
        private Text _spdValue;
        private Toggle _overlapToggle;
        private RectTransform _overlapControl;
        private RectTransform _testControl;
        private RectTransform _overlapSlot;
        private RectTransform _testSlot;
        private bool _syncing;

        public void Initialize(WsoSettings settings, WsoVoiceEngine voice)
        {
            _settings = settings;
            _voice = voice;
            _settings.OnSettingsChanged += SyncControlsFromSettings;
        }

        private void OnDestroy()
        {
            if (_settings != null) _settings.OnSettingsChanged -= SyncControlsFromSettings;
        }

        public void AttachToAudioMenu(AudioMenu menu)
        {
            if (menu == null || _settings == null) return;

            if (MenuHasWsoRows(menu))
            {
                RebindExistingRows(menu);
                SyncControlsFromSettings();
                return;
            }

            Slider jammed = Traverse.Create(menu).Field("jammedNoiseVolumeSlider").GetValue<Slider>();
            if (jammed == null)
            {
                Slider[] sliders = menu.GetComponentsInChildren<Slider>(true);
                if (sliders == null || sliders.Length == 0) return;
                jammed = sliders[sliders.Length - 1];
            }

            if (!TryResolveLayout(jammed.transform, out Transform templateRow, out Transform container))
            {
                Plugin.Log?.LogWarning("[AudioUI] Could not find AudioMenu layout group to append WSO rows.");
                return;
            }

            GameObject headerRow = CloneRow(templateRow, container, "WSO_AudioHeader");
            ConvertRowToLabelOnly(headerRow, "NOMADD WSO VOICE");
            MatchRowLayout(headerRow, templateRow);

            GameObject volRow = CloneRow(templateRow, container, "WSO_VoiceVolume");
            WireSliderRow(volRow, "WSO Voice Volume", 0f, 100f, true, out _volSlider, out _volValue,
                v =>
                {
                    if (_syncing) return;
                    _settings.SetTtsVolume(Mathf.RoundToInt(v));
                });
            MatchRowLayout(volRow, templateRow);
            MatchSliderLayout(_volSlider, jammed);

            GameObject spdRow = CloneRow(templateRow, container, "WSO_VoiceSpeed");
            WireSliderRow(spdRow, "WSO Voice Speed", -10f, 10f, true, out _spdSlider, out _spdValue,
                v =>
                {
                    if (_syncing) return;
                    _settings.SetTtsSpeed(Mathf.RoundToInt(v));
                });
            MatchRowLayout(spdRow, templateRow);
            MatchSliderLayout(_spdSlider, jammed);

            GameObject overlapRow = CloneRow(templateRow, container, "WSO_VoiceOverlap");
            ConvertRowToOverlapToggle(overlapRow, "WSO Voice Overlap");
            MatchRowLayout(overlapRow, templateRow);

            GameObject testRow = CloneRow(templateRow, container, "WSO_TestVoice");
            ConvertRowToTestButton(testRow, "Test WSO Voice");
            MatchRowLayout(testRow, templateRow);

            if (container is RectTransform containerRt)
            {
                LayoutRebuilder.ForceRebuildLayoutImmediate(containerRt);
            }

            MatchSliderLayout(_volSlider, jammed);
            MatchSliderLayout(_spdSlider, jammed);
            PlaceInControlSlot(_overlapControl, _overlapSlot, 28f, 28f);
            PlaceInControlSlot(_testControl, _testSlot, 120f, 28f);
            SyncControlsFromSettings();
            Plugin.Log?.LogInfo("[AudioUI] Appended WSO voice rows under AudioMenu sliders.");
        }

        private static bool MenuHasWsoRows(AudioMenu menu)
        {
            return FindNamedChild(menu != null ? menu.transform : null, "WSO_VoiceVolume") != null;
        }

        private void RebindExistingRows(AudioMenu menu)
        {
            Transform vol = FindNamedChild(menu.transform, "WSO_VoiceVolume");
            Transform spd = FindNamedChild(menu.transform, "WSO_VoiceSpeed");
            Transform overlap = FindNamedChild(menu.transform, "WSO_VoiceOverlap");

            _volSlider = vol != null ? vol.GetComponentInChildren<Slider>(true) : null;
            _spdSlider = spd != null ? spd.GetComponentInChildren<Slider>(true) : null;
            ResolveRowTexts(vol != null ? vol.gameObject : null, out _, out _volValue);
            ResolveRowTexts(spd != null ? spd.gameObject : null, out _, out _spdValue);
            _overlapToggle = overlap != null ? overlap.GetComponentInChildren<Toggle>(true) : null;
            _overlapControl = _overlapToggle != null ? _overlapToggle.transform as RectTransform : null;
            Transform test = FindNamedChild(menu.transform, "WSO_TestVoice");
            Button testBtn = test != null ? test.GetComponentInChildren<Button>(true) : null;
            _testControl = testBtn != null ? testBtn.transform as RectTransform : null;
        }

        private static Transform FindNamedChild(Transform root, string name)
        {
            if (root == null || string.IsNullOrEmpty(name)) return null;
            if (root.name == name) return root;
            for (int i = 0; i < root.childCount; i++)
            {
                Transform found = FindNamedChild(root.GetChild(i), name);
                if (found != null) return found;
            }
            return null;
        }

        private static bool TryResolveLayout(Transform from, out Transform templateRow, out Transform container)
        {
            templateRow = null;
            container = null;
            Transform walk = from;
            for (int i = 0; i < 8 && walk != null; i++)
            {
                Transform parent = walk.parent;
                if (parent != null && parent.GetComponent<LayoutGroup>() != null)
                {
                    templateRow = walk;
                    container = parent;
                    return true;
                }
                walk = parent;
            }
            return false;
        }

        private static GameObject CloneRow(Transform templateRow, Transform container, string name)
        {
            GameObject row = UnityEngine.Object.Instantiate(templateRow.gameObject, container, false);
            row.name = name;
            row.SetActive(true);
            return row;
        }

        private static void WireSliderRow(
            GameObject row,
            string labelText,
            float min,
            float max,
            bool wholeNumbers,
            out Slider outSlider,
            out Text outValue,
            Action<float> onChanged)
        {
            ResolveRowTexts(row, out Text label, out Text value);
            SetText(label, labelText, TextAnchor.MiddleLeft);
            SetText(value, string.Empty, TextAnchor.MiddleCenter);
            outValue = value;

            outSlider = row.GetComponentInChildren<Slider>(true);
            if (outSlider == null)
            {
                return;
            }

            outSlider.gameObject.SetActive(true);
            outSlider.interactable = true;
            outSlider.onValueChanged.RemoveAllListeners();
            outSlider.minValue = min;
            outSlider.maxValue = max;
            outSlider.wholeNumbers = wholeNumbers;
            outSlider.onValueChanged.AddListener(val => onChanged?.Invoke(val));
        }

        private static void ConvertRowToLabelOnly(GameObject row, string labelText)
        {
            ResolveRowTexts(row, out Text label, out Text value);
            SetText(label, labelText, TextAnchor.MiddleLeft);
            SetText(value, string.Empty, TextAnchor.MiddleCenter);

            foreach (Slider slider in row.GetComponentsInChildren<Slider>(true))
            {
                slider.gameObject.SetActive(false);
            }
        }

        private void ConvertRowToOverlapToggle(GameObject row, string labelText)
        {
            ResolveRowTexts(row, out Text label, out Text value);
            SetText(label, labelText, TextAnchor.MiddleLeft);
            SetText(value, string.Empty, TextAnchor.MiddleCenter);

            Slider slider = row.GetComponentInChildren<Slider>(true);
            _overlapSlot = slider != null ? slider.transform as RectTransform : row.transform as RectTransform;
            Transform parent = _overlapSlot != null && _overlapSlot.parent != null ? _overlapSlot.parent : row.transform;
            if (slider != null) slider.gameObject.SetActive(false);

            _overlapToggle = CreateSettingsToggle(parent, _overlapSlot, label);
            _overlapControl = _overlapToggle.transform as RectTransform;
            _overlapToggle.onValueChanged.RemoveAllListeners();
            _overlapToggle.onValueChanged.AddListener(on =>
            {
                if (_syncing) return;
                _settings.SetOverlapMode(on ? VoiceOverlapMode.Simultaneous : VoiceOverlapMode.PriorityOwnCockpit);
            });
        }

        private void ConvertRowToTestButton(GameObject row, string labelText)
        {
            ResolveRowTexts(row, out Text label, out Text value);
            SetText(label, labelText, TextAnchor.MiddleLeft);
            SetText(value, string.Empty, TextAnchor.MiddleCenter);

            Slider slider = row.GetComponentInChildren<Slider>(true);
            _testSlot = slider != null ? slider.transform as RectTransform : row.transform as RectTransform;
            Transform parent = _testSlot != null && _testSlot.parent != null ? _testSlot.parent : row.transform;
            if (slider != null) slider.gameObject.SetActive(false);

            Button button = CreateSettingsButton(parent, _testSlot, label, "PLAY");
            _testControl = button.transform as RectTransform;
            button.onClick.RemoveAllListeners();
            button.onClick.AddListener(() => _voice?.SpeakTestVoice());
        }

        private static Toggle CreateSettingsToggle(Transform row, RectTransform slot, Text styleSource)
        {
            GameObject root = new GameObject("WSO_OverlapToggle", typeof(RectTransform), typeof(Toggle), typeof(Image));
            root.transform.SetParent(row, false);
            RectTransform rt = root.GetComponent<RectTransform>();
            PlaceInControlSlot(rt, slot, 28f, 28f);

            Image box = root.GetComponent<Image>();
            box.color = new Color(0.78f, 0.80f, 0.82f, 0.95f);
            box.raycastTarget = true;

            GameObject inner = new GameObject("Inner", typeof(RectTransform), typeof(Image));
            inner.transform.SetParent(root.transform, false);
            RectTransform innerRt = inner.GetComponent<RectTransform>();
            innerRt.anchorMin = Vector2.zero;
            innerRt.anchorMax = Vector2.one;
            innerRt.offsetMin = new Vector2(2f, 2f);
            innerRt.offsetMax = new Vector2(-2f, -2f);
            Image innerImg = inner.GetComponent<Image>();
            innerImg.color = new Color(0.08f, 0.09f, 0.10f, 0.95f);
            innerImg.raycastTarget = false;

            GameObject checkGo = new GameObject("Checkmark", typeof(RectTransform), typeof(Image));
            checkGo.transform.SetParent(root.transform, false);
            RectTransform checkRt = checkGo.GetComponent<RectTransform>();
            checkRt.anchorMin = Vector2.zero;
            checkRt.anchorMax = Vector2.one;
            checkRt.offsetMin = new Vector2(6f, 6f);
            checkRt.offsetMax = new Vector2(-6f, -6f);
            Image check = checkGo.GetComponent<Image>();
            check.color = new Color(0.35f, 0.95f, 0.42f, 1f);
            check.raycastTarget = false;

            Toggle toggle = root.GetComponent<Toggle>();
            toggle.targetGraphic = box;
            toggle.graphic = check;
            toggle.transition = Selectable.Transition.None;
            toggle.isOn = false;
            return toggle;
        }

        private static Button CreateSettingsButton(Transform row, RectTransform slot, Text styleSource, string caption)
        {
            GameObject root = new GameObject("WSO_TestButton", typeof(RectTransform), typeof(Image), typeof(Button));
            root.transform.SetParent(row, false);
            RectTransform rt = root.GetComponent<RectTransform>();
            PlaceInControlSlot(rt, slot, 120f, 28f);

            Image bg = root.GetComponent<Image>();
            bg.color = new Color(0.18f, 0.20f, 0.22f, 0.95f);
            bg.raycastTarget = true;

            GameObject textGo = new GameObject("Label", typeof(RectTransform), typeof(Text));
            textGo.transform.SetParent(root.transform, false);
            RectTransform textRt = textGo.GetComponent<RectTransform>();
            textRt.anchorMin = Vector2.zero;
            textRt.anchorMax = Vector2.one;
            textRt.offsetMin = Vector2.zero;
            textRt.offsetMax = Vector2.zero;
            Text text = textGo.GetComponent<Text>();
            CopyTextStyle(styleSource, text);
            text.text = caption;
            text.alignment = TextAnchor.MiddleCenter;
            text.color = Color.white;
            text.raycastTarget = false;

            Button button = root.GetComponent<Button>();
            button.targetGraphic = bg;
            button.transition = Selectable.Transition.ColorTint;
            ColorBlock colors = button.colors;
            colors.normalColor = Color.white;
            colors.highlightedColor = new Color(0.85f, 1f, 0.88f, 1f);
            colors.pressedColor = new Color(0.65f, 0.90f, 0.70f, 1f);
            button.colors = colors;
            return button;
        }

        private static void PlaceInControlSlot(RectTransform control, RectTransform slot, float width, float height)
        {
            if (control == null) return;

            if (slot != null)
            {
                if (control.parent != slot.parent && slot.parent != null)
                {
                    control.SetParent(slot.parent, false);
                }

                control.anchorMin = slot.anchorMin;
                control.anchorMax = slot.anchorMax;
                control.pivot = slot.pivot;
                control.anchoredPosition = slot.anchoredPosition;
                control.sizeDelta = slot.sizeDelta;
                control.offsetMin = slot.offsetMin;
                control.offsetMax = slot.offsetMax;

                float slotWidth = control.rect.width;
                float slotHeight = control.rect.height;
                float left = control.anchoredPosition.x - control.pivot.x * slotWidth;
                float centerY = control.anchoredPosition.y + (0.5f - control.pivot.y) * slotHeight;

                control.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, width);
                control.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, height);
                control.anchoredPosition = new Vector2(
                    left + control.pivot.x * width,
                    centerY - (0.5f - control.pivot.y) * height);
            }
            else
            {
                control.anchorMin = new Vector2(1f, 0.5f);
                control.anchorMax = new Vector2(1f, 0.5f);
                control.pivot = new Vector2(0f, 0.5f);
                control.sizeDelta = new Vector2(width, height);
                control.anchoredPosition = new Vector2(-220f, 0f);
            }

            LayoutElement layout = control.gameObject.GetComponent<LayoutElement>();
            if (layout == null) layout = control.gameObject.AddComponent<LayoutElement>();
            layout.ignoreLayout = true;
            layout.minWidth = width;
            layout.minHeight = height;
            layout.preferredWidth = width;
            layout.preferredHeight = height;
        }

        private static void MatchRowLayout(GameObject row, Transform templateRow)
        {
            if (row == null || templateRow == null) return;

            RectTransform src = templateRow as RectTransform;
            RectTransform dst = row.transform as RectTransform;
            if (src != null && dst != null)
            {
                dst.anchorMin = src.anchorMin;
                dst.anchorMax = src.anchorMax;
                dst.pivot = src.pivot;
                dst.sizeDelta = src.sizeDelta;
            }

            LayoutElement srcLayout = templateRow.GetComponent<LayoutElement>();
            LayoutElement dstLayout = row.GetComponent<LayoutElement>();
            if (srcLayout != null)
            {
                if (dstLayout == null) dstLayout = row.AddComponent<LayoutElement>();
                dstLayout.minWidth = srcLayout.minWidth;
                dstLayout.preferredWidth = srcLayout.preferredWidth;
                dstLayout.flexibleWidth = srcLayout.flexibleWidth;
                dstLayout.minHeight = srcLayout.minHeight;
                dstLayout.preferredHeight = srcLayout.preferredHeight;
                dstLayout.flexibleHeight = srcLayout.flexibleHeight;
            }
            else
            {
                if (dstLayout == null) dstLayout = row.AddComponent<LayoutElement>();
                dstLayout.flexibleWidth = 1f;
            }
        }

        private static void MatchSliderLayout(Slider ours, Slider template)
        {
            if (ours == null || template == null) return;

            RectTransform src = template.transform as RectTransform;
            RectTransform dst = ours.transform as RectTransform;
            if (src == null || dst == null) return;

            dst.anchorMin = src.anchorMin;
            dst.anchorMax = src.anchorMax;
            dst.pivot = src.pivot;
            dst.anchoredPosition = src.anchoredPosition;
            dst.sizeDelta = src.sizeDelta;
            dst.offsetMin = src.offsetMin;
            dst.offsetMax = src.offsetMax;

            LayoutElement srcLayout = template.GetComponent<LayoutElement>();
            LayoutElement dstLayout = ours.GetComponent<LayoutElement>();
            if (srcLayout != null)
            {
                if (dstLayout == null) dstLayout = ours.gameObject.AddComponent<LayoutElement>();
                dstLayout.minWidth = srcLayout.minWidth;
                dstLayout.preferredWidth = srcLayout.preferredWidth;
                dstLayout.flexibleWidth = srcLayout.flexibleWidth > 0f ? srcLayout.flexibleWidth : 1f;
                dstLayout.minHeight = srcLayout.minHeight;
                dstLayout.preferredHeight = srcLayout.preferredHeight;
                dstLayout.flexibleHeight = srcLayout.flexibleHeight;
            }
            else if (src.rect.width > 1f)
            {
                if (dstLayout == null) dstLayout = ours.gameObject.AddComponent<LayoutElement>();
                dstLayout.minWidth = src.rect.width;
                dstLayout.preferredWidth = src.rect.width;
                dstLayout.flexibleWidth = 1f;
            }
        }

        private static void ResolveRowTexts(GameObject row, out Text label, out Text value)
        {
            label = null;
            value = null;
            if (row == null) return;

            Text[] texts = row.GetComponentsInChildren<Text>(true);
            if (texts == null || texts.Length == 0) return;

            Text leftmost = texts[0];
            Text rightmost = texts[0];
            float leftX = GetTextX(texts[0]);
            float rightX = leftX;
            for (int i = 1; i < texts.Length; i++)
            {
                if (texts[i] == null) continue;
                float x = GetTextX(texts[i]);
                if (x < leftX)
                {
                    leftX = x;
                    leftmost = texts[i];
                }
                if (x > rightX)
                {
                    rightX = x;
                    rightmost = texts[i];
                }
            }

            label = leftmost;
            value = rightmost != leftmost ? rightmost : null;
        }

        private static float GetTextX(Text text)
        {
            if (text == null) return 0f;
            RectTransform rt = text.rectTransform;
            if (rt != null) return rt.TransformPoint(rt.rect.center).x;
            return text.transform.position.x;
        }

        private static void SetText(Text text, string value, TextAnchor align)
        {
            if (text == null) return;
            text.text = value ?? string.Empty;
            text.horizontalOverflow = HorizontalWrapMode.Overflow;
            text.verticalOverflow = VerticalWrapMode.Overflow;
            text.resizeTextForBestFit = false;
            text.alignment = align;
            text.raycastTarget = false;
        }

        private static void CopyTextStyle(Text source, Text dest)
        {
            if (dest == null) return;
            if (source != null)
            {
                dest.font = source.font;
                dest.fontSize = source.fontSize;
                dest.fontStyle = source.fontStyle;
                dest.color = source.color;
            }
            dest.horizontalOverflow = HorizontalWrapMode.Overflow;
            dest.verticalOverflow = VerticalWrapMode.Overflow;
            dest.resizeTextForBestFit = false;
        }

        public void SyncControlsFromSettings()
        {
            if (_settings == null) return;
            _syncing = true;
            try
            {
                if (_volSlider != null) _volSlider.SetValueWithoutNotify(_settings.TtsVolume);
                if (_volValue != null) _volValue.text = $"{_settings.TtsVolume}%";
                if (_spdSlider != null) _spdSlider.SetValueWithoutNotify(_settings.TtsSpeed);
                if (_spdValue != null) _spdValue.text = $"{_settings.TtsSpeed:+0;-0;0}";
                if (_overlapToggle != null)
                {
                    _overlapToggle.SetIsOnWithoutNotify(_settings.OverlapMode == VoiceOverlapMode.Simultaneous);
                }
            }
            finally
            {
                _syncing = false;
            }
        }
    }
}
