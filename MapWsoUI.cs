using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using NuclearOption.UIStyleSystem;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace NOMADD.WSO
{
    public class MapWsoUI : MonoBehaviour
    {
        private const int FixedLeftSlotIndex = 4; // 0-based slot 5 (one bezel button below AP's slot 4)
        private const float BorderThickness = 1.5f;
        private const float LabelColWidth = 98f;
        private const float ValueBoxWidth = 46f;
        private const float DropdownFontSize = 15.5f;
        private static readonly Color DropdownCharcoal = new Color(0.05f, 0.06f, 0.07f, 0.92f);
        private static readonly Color SliderFillGreen = new Color(0.25f, 0.95f, 0.50f, 0.18f);
        private static readonly Color SliderHandleGreen = new Color(0.42f, 1f, 0.62f, 0.92f);
        private static readonly Vector2[] ReadoutOutlineOffsets =
        {
            new Vector2(-1.25f, 0f), new Vector2(1.25f, 0f), new Vector2(0f, -1.25f), new Vector2(0f, 1.25f),
            new Vector2(-1.25f, -1.25f), new Vector2(-1.25f, 1.25f), new Vector2(1.25f, -1.25f), new Vector2(1.25f, 1.25f)
        };

        private class HollowBorderBox : MonoBehaviour
        {
            public Image Top;
            public Image Bottom;
            public Image Left;
            public Image Right;

            public void SetColor(Color col)
            {
                if (Top != null) Top.color = col;
                if (Bottom != null) Bottom.color = col;
                if (Left != null) Left.color = col;
                if (Right != null) Right.color = col;
            }
        }

        private class SliderReadout
        {
            public RectTransform Root;
            public TextMeshProUGUI Face;
            public TextMeshProUGUI[] Outline;
            public HollowBorderBox Border;

            public void SetText(string text)
            {
                string value = text ?? string.Empty;
                if (Face != null) Face.text = value;
                if (Outline == null) return;
                for (int i = 0; i < Outline.Length; i++)
                {
                    if (Outline[i] != null) Outline[i].text = value;
                }
            }
        }

        private static readonly FieldInfo LeftButtonsField = AccessTools.Field(typeof(VirtualMFD), "leftButtons");
        private static readonly FieldInfo LeftScreensField = AccessTools.Field(typeof(VirtualMFD), "leftScreens");

        public static bool IsPointerOverPanel { get; private set; }
        public static bool IsTypingInInputField => false;

        private WsoSettings _settings;
        private AirfieldAnchorService _anchors;
        private WsoVoiceEngine _voice;

        private VirtualMFD _boundMfd;
        private Button _wsoBezelButton;
        private MFDScreen _wsoMfdScreen;
        private RectTransform _panelRect;
        private HollowBorderBox _outerBorderBox;
        private Image _dividerLine;
        private TextMeshProUGUI _titleText;
        private TextMeshProUGUI _footerText;

        private Button _btnMaster, _btnVoice, _btnHud, _btnTx, _btnRx, _btnTest;
        private Button _btnSurv, _btnRwr, _btnPic, _btnSys, _btnSortie, _btnApSync;
        private Button _btnPriority;
        private TMP_Dropdown _refDropdown;
        private TMP_Dropdown _picRangeDropdown;
        private Slider _spdSlider;
        private Slider _volSlider;
        private SliderReadout _spdSliderValue;
        private SliderReadout _volSliderValue;
        private Image _spdSliderFill;
        private Image _volSliderFill;
        private Image _spdSliderHandle;
        private Image _volSliderHandle;
        private HollowBorderBox _refDropdownBorder;
        private HollowBorderBox _spdSliderBorder;
        private HollowBorderBox _volSliderBorder;
        private HollowBorderBox _picRangeDropdownBorder;
        private readonly List<string> _refOptionIds = new List<string>(32);
        private readonly List<int> _picRangeValues = new List<int>(18);
        private string _refOptionsSignature = string.Empty;
        private string _picRangeSignature = string.Empty;
        private bool _suppressRefDropdown;
        private bool _suppressSpdSlider;
        private bool _suppressVolSlider;
        private bool _suppressPicRangeDropdown;

        public void Initialize(WsoSettings settings, AirfieldAnchorService anchors, WsoVoiceEngine voice)
        {
            _settings = settings;
            _anchors = anchors;
            _voice = voice;
            _settings.OnSettingsChanged += RefreshVisuals;
            ThemeManager.ThemeGroupChanged.AddListener(this, RefreshVisuals);
        }

        private void OnDestroy()
        {
            if (_settings != null) _settings.OnSettingsChanged -= RefreshVisuals;
            ThemeManager.ThemeGroupChanged.RemoveListener(this);
        }

        private void Update()
        {
            if (!DynamicMap.mapMaximized)
            {
                IsPointerOverPanel = false;
                return;
            }

            if (_boundMfd == null || _wsoMfdScreen == null)
            {
                DynamicMap map = SceneSingleton<DynamicMap>.i;
                VirtualMFD mfd = map != null && map.maximizedMapCanvas != null
                    ? map.maximizedMapCanvas.GetComponentInChildren<VirtualMFD>(true)
                    : FindFirstObjectByType<VirtualMFD>();
                if (mfd != null)
                {
                    RegisterWithVirtualMfd(mfd);
                }
            }

            if (_wsoMfdScreen != null && _wsoMfdScreen.isActive && _panelRect != null && _panelRect.gameObject.activeInHierarchy)
            {
                IsPointerOverPanel = RectTransformUtility.RectangleContainsScreenPoint(_panelRect, Input.mousePosition, null);
                RebuildRefDropdownIfNeeded();
                RebuildValueControls();
                RefreshTelemetryLabels();
                ApplyDropdownChrome();
                ApplySliderChrome();
            }
            else
            {
                IsPointerOverPanel = false;
            }

            if (Plugin.ToggleMenuKey != null && Plugin.ToggleMenuKey.Value != KeyCode.None &&
                Input.GetKeyDown(Plugin.ToggleMenuKey.Value) &&
                _boundMfd != null && _wsoBezelButton != null)
            {
                _boundMfd.PressLeftButton(_wsoBezelButton);
            }
        }

        public void RegisterWithVirtualMfd(VirtualMFD mfd)
        {
            if (mfd == null) return;
            if (_boundMfd == mfd && _wsoMfdScreen != null) return;

            var leftButtons = LeftButtonsField?.GetValue(mfd) as List<Button>;
            var leftScreens = LeftScreensField?.GetValue(mfd) as List<MFDScreen>;
            if (leftButtons == null || leftScreens == null)
            {
                Plugin.Log?.LogWarning("[UI] VirtualMFD leftButtons/leftScreens unavailable.");
                return;
            }

            Plugin.Log?.LogInfo($"[UI] VirtualMFD leftButtons={leftButtons.Count} leftScreens={leftScreens.Count}.");

            MFDScreen templateScreen = null;
            int templateIdx = -1;
            for (int i = 0; i < leftScreens.Count; i++)
            {
                if (leftScreens[i] != null && leftScreens[i].displayPanel != null)
                {
                    templateScreen = leftScreens[i];
                    templateIdx = i;
                    break;
                }
            }
            if (templateScreen == null)
            {
                Plugin.Log?.LogWarning("[UI] No template MFDScreen available for WSO panel.");
                return;
            }

            Button slotBtn = EnsureWsoBezelButton(leftButtons, leftScreens);
            if (slotBtn == null)
            {
                Plugin.Log?.LogWarning("[UI] Could not claim or clone VirtualMFD left slot 5 for WSO.");
                return;
            }

            Button templateBtn = templateIdx >= 0 && templateIdx < leftButtons.Count ? leftButtons[templateIdx] : null;
            ResolveBezelButtonParts(slotBtn, templateBtn, templateScreen,
                out TextMeshProUGUI bezelLabel, out Image bezelHighlight);

            MFDScreen screen = BuildWsoScreen(templateScreen, bezelLabel, bezelHighlight);

            while (leftScreens.Count <= FixedLeftSlotIndex) leftScreens.Add(null);
            leftScreens[FixedLeftSlotIndex] = screen;

            screen.Setup(mfd, "WSO");
            slotBtn.enabled = true;
            slotBtn.interactable = true;
            Image rootImg = slotBtn.GetComponent<Image>();
            if (rootImg != null) rootImg.raycastTarget = true;
            slotBtn.onClick.RemoveAllListeners();
            if (slotBtn.onClick.GetPersistentEventCount() == 0)
            {
                slotBtn.onClick.AddListener(() => mfd.PressLeftButton(slotBtn));
            }

            Vector3 hidePos = Screen.width * Vector3.right;
            screen.CloseScreen(-hidePos);

            _boundMfd = mfd;
            _wsoBezelButton = slotBtn;
            _wsoMfdScreen = screen;

            RefreshVisuals();
            Plugin.Log?.LogInfo("[UI] Registered fixed left slot 5 'WSO' MFDScreen.");
        }

        private static Button EnsureWsoBezelButton(List<Button> leftButtons, List<MFDScreen> leftScreens)
        {
            if (leftButtons.Count > FixedLeftSlotIndex)
            {
                return leftButtons[FixedLeftSlotIndex];
            }

            if (leftButtons.Count == 0)
            {
                return null;
            }

            Button templateBtn = leftButtons[Mathf.Min(3, leftButtons.Count - 1)];
            if (templateBtn == null)
            {
                return null;
            }

            GameObject clone = UnityEngine.Object.Instantiate(templateBtn.gameObject, templateBtn.transform.parent);
            clone.name = "NOMADD_WSO_Bezel";
            clone.SetActive(true);

            RectTransform srcRt = templateBtn.GetComponent<RectTransform>();
            RectTransform dstRt = clone.GetComponent<RectTransform>();
            if (srcRt != null && dstRt != null)
            {
                float step = Mathf.Abs(srcRt.rect.height) + 8f;
                if (step < 12f) step = 36f;
                dstRt.anchoredPosition = srcRt.anchoredPosition + new Vector2(0f, -step);
            }

            Button cloned = clone.GetComponent<Button>();
            if (cloned == null)
            {
                UnityEngine.Object.Destroy(clone);
                return null;
            }

            cloned.enabled = true;
            cloned.interactable = true;
            cloned.onClick.RemoveAllListeners();

            while (leftButtons.Count <= FixedLeftSlotIndex)
            {
                leftButtons.Add(null);
            }
            leftButtons[FixedLeftSlotIndex] = cloned;

            while (leftScreens.Count <= FixedLeftSlotIndex)
            {
                leftScreens.Add(null);
            }

            Plugin.Log?.LogInfo("[UI] Cloned VirtualMFD left bezel into slot 5 for WSO.");
            return cloned;
        }

        private static void ResolveBezelButtonParts(
            Button slotBtn,
            Button templateBtn,
            MFDScreen templateScreen,
            out TextMeshProUGUI outLabel,
            out Image outHighlight)
        {
            outLabel = slotBtn.GetComponentInChildren<TextMeshProUGUI>(true);
            outHighlight = null;

            if (templateBtn != null && templateScreen != null && templateScreen.highlight != null)
            {
                if (templateScreen.highlight.transform == templateBtn.transform)
                {
                    outHighlight = null;
                }
                else
                {
                    Transform tChild = templateScreen.highlight.transform;
                    int siblingIdx = tChild.GetSiblingIndex();
                    if (tChild.parent == templateBtn.transform && siblingIdx < slotBtn.transform.childCount)
                    {
                        outHighlight = slotBtn.transform.GetChild(siblingIdx).GetComponent<Image>();
                    }
                }
            }

            if (outHighlight == null)
            {
                Image btnRootImg = slotBtn.GetComponent<Image>();
                Image[] imgs = slotBtn.GetComponentsInChildren<Image>(true);
                for (int i = 0; i < imgs.Length; i++)
                {
                    if (imgs[i] != btnRootImg)
                    {
                        outHighlight = imgs[i];
                        break;
                    }
                }
            }

            if (outHighlight == null)
            {
                GameObject hlGo = new GameObject("WSO_HighlightBorder", typeof(RectTransform));
                hlGo.transform.SetParent(slotBtn.transform, false);
                RectTransform rt = hlGo.GetComponent<RectTransform>();
                rt.anchorMin = Vector2.zero;
                rt.anchorMax = Vector2.one;
                rt.offsetMin = Vector2.zero;
                rt.offsetMax = Vector2.zero;
                outHighlight = CreateHollowBorderEdge(hlGo.transform, "Top", new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0f, -1.5f), Vector2.zero, GetThemeAllClear());
                outHighlight.enabled = false;
            }
        }

        private MFDScreen BuildWsoScreen(MFDScreen templateScreen, TextMeshProUGUI bezelLabel, Image bezelHighlight)
        {
            GameObject screenRoot = new GameObject("NOMADD_MFDScreen_WSO", typeof(RectTransform));
            screenRoot.transform.SetParent(templateScreen.transform.parent, false);
            CopyRect(templateScreen.GetComponent<RectTransform>(), screenRoot.GetComponent<RectTransform>());

            GameObject displayPanel = new GameObject("DisplayPanel", typeof(RectTransform));
            displayPanel.transform.SetParent(screenRoot.transform, false);
            RectTransform dpRect = displayPanel.GetComponent<RectTransform>();
            CopyRect(templateScreen.displayPanel.GetComponent<RectTransform>(), dpRect);

            if (dpRect.anchorMin.x == dpRect.anchorMax.x && dpRect.sizeDelta.x < 380f)
                dpRect.sizeDelta = new Vector2(384f, dpRect.sizeDelta.y);
            if (dpRect.anchorMin.y == dpRect.anchorMax.y && dpRect.sizeDelta.y < 515f)
                dpRect.sizeDelta = new Vector2(dpRect.sizeDelta.x, 520f);

            GameObject innerBg = new GameObject("InnerBackdrop", typeof(RectTransform), typeof(Image));
            innerBg.transform.SetParent(displayPanel.transform, false);
            RectTransform irt = innerBg.GetComponent<RectTransform>();
            irt.anchorMin = Vector2.zero;
            irt.anchorMax = Vector2.one;
            irt.offsetMin = new Vector2(BorderThickness, BorderThickness);
            irt.offsetMax = new Vector2(-BorderThickness, -BorderThickness);
            Image dpImg = innerBg.GetComponent<Image>();
            dpImg.color = new Color(0.042f, 0.047f, 0.052f, 0.72f);
            dpImg.raycastTarget = true;

            Color borderCol = GetTacScreenBorderColor();
            _outerBorderBox = AttachHollowBorder(displayPanel, BorderThickness, borderCol);

            const float headerHeight = 30f;
            GameObject headerBar = new GameObject("HeaderBar", typeof(RectTransform));
            headerBar.transform.SetParent(innerBg.transform, false);
            RectTransform hbrt = headerBar.GetComponent<RectTransform>();
            hbrt.anchorMin = new Vector2(0f, 1f);
            hbrt.anchorMax = new Vector2(1f, 1f);
            hbrt.pivot = new Vector2(0.5f, 1f);
            hbrt.anchoredPosition = Vector2.zero;
            hbrt.sizeDelta = new Vector2(0f, headerHeight);

            TextMeshProUGUI sampleTmp = SceneSingleton<TargetListSelector>.i?.screen?.displayPanel?.GetComponentInChildren<TextMeshProUGUI>(true)
                                     ?? templateScreen.displayPanel.GetComponentInChildren<TextMeshProUGUI>(true)
                                     ?? templateScreen.label;
            TMP_FontAsset font = sampleTmp != null ? sampleTmp.font : null;
            Material fontMat = sampleTmp != null ? sampleTmp.fontSharedMaterial : null;
            Color rowLabelCol = new Color(0.84f, 0.87f, 0.89f, 1f);

            _titleText = CreateText(headerBar.transform, "WSO", font, fontMat, 19f, Color.white, TextAlignmentOptions.Center);
            RectTransform titleRt = _titleText.rectTransform;
            titleRt.anchorMin = Vector2.zero;
            titleRt.anchorMax = Vector2.one;
            titleRt.offsetMin = Vector2.zero;
            titleRt.offsetMax = Vector2.zero;

            GameObject divGo = new GameObject("HeaderDivider", typeof(RectTransform), typeof(Image));
            divGo.transform.SetParent(innerBg.transform, false);
            RectTransform divRt = divGo.GetComponent<RectTransform>();
            divRt.anchorMin = new Vector2(0f, 1f);
            divRt.anchorMax = new Vector2(1f, 1f);
            divRt.pivot = new Vector2(0.5f, 1f);
            divRt.anchoredPosition = new Vector2(0f, -headerHeight);
            divRt.sizeDelta = new Vector2(0f, BorderThickness);
            _dividerLine = divGo.GetComponent<Image>();
            _dividerLine.color = borderCol;
            _dividerLine.raycastTarget = false;

            _panelRect = dpRect;

            GameObject content = new GameObject("Content", typeof(RectTransform), typeof(VerticalLayoutGroup));
            content.transform.SetParent(innerBg.transform, false);
            RectTransform crt = content.GetComponent<RectTransform>();
            crt.anchorMin = Vector2.zero;
            crt.anchorMax = Vector2.one;
            crt.offsetMin = new Vector2(8f, 6f);
            crt.offsetMax = new Vector2(-8f, -(headerHeight + 7f));

            VerticalLayoutGroup vlg = content.GetComponent<VerticalLayoutGroup>();
            vlg.padding = new RectOffset(0, 0, 0, 0);
            vlg.spacing = 4f;
            vlg.childAlignment = TextAnchor.UpperCenter;
            vlg.childControlWidth = true;
            vlg.childControlHeight = true;
            vlg.childForceExpandWidth = true;
            vlg.childForceExpandHeight = false;

            var rowMaster = CreateRow(content.transform, 27f, 4f);
            _btnMaster = CreateMfdButton(rowMaster, "MASTER", font, fontMat, () => _settings.ToggleMaster());
            _btnVoice = CreateMfdButton(rowMaster, "VOICE", font, fontMat, () => _settings.ToggleVoice());
            _btnHud = CreateMfdButton(rowMaster, "HUD TEXT", font, fontMat, () => _settings.ToggleHudText());

            var rowComms = CreateRow(content.transform, 27f, 4f);
            _btnTx = CreateMfdButton(rowComms, "TX", font, fontMat, () => _settings.ToggleTx());
            _btnRx = CreateMfdButton(rowComms, "CHAT RX", font, fontMat, () => _settings.ToggleChatRx());
            _btnTest = CreateMfdButton(rowComms, "TEST VOICE", font, fontMat, () => _voice.SpeakTestVoice());

            var rowCat1 = CreateRow(content.transform, 27f, 4f);
            _btnSurv = CreateMfdButton(rowCat1, "SURVIVAL", font, fontMat, () => _settings.ToggleSurvival());
            _btnRwr = CreateMfdButton(rowCat1, "RWR", font, fontMat, () => _settings.ToggleRwr());
            _btnPic = CreateMfdButton(rowCat1, "PICTURE", font, fontMat, () => _settings.TogglePicture());

            var rowCat2 = CreateRow(content.transform, 27f, 4f);
            _btnSys = CreateMfdButton(rowCat2, "SYSTEMS", font, fontMat, () => _settings.ToggleSystems());
            _btnSortie = CreateMfdButton(rowCat2, "SORTIE", font, fontMat, () => _settings.ToggleSortieChat());
            _btnApSync = CreateMfdButton(rowCat2, "AP SYNC", font, fontMat, () => _settings.ToggleApSync());

            var rowRef = CreateRow(content.transform, 27f, 4f);
            var refLbl = CreateText(rowRef, "REFERENCE", font, fontMat, DropdownFontSize, rowLabelCol, TextAlignmentOptions.MidlineLeft);
            SetFixedWidth(refLbl.gameObject, LabelColWidth);
            FitLabelText(refLbl, LabelColWidth);
            _refDropdown = CreateStockStyleDropdown(rowRef, font, fontMat, "RefAirfieldDropdown", out _refDropdownBorder);
            _refDropdown.onValueChanged.AddListener(OnRefDropdownChanged);

            var rowPic = CreateRow(content.transform, 27f, 4f);
            var picLbl = CreateText(rowPic, "PICTURE", font, fontMat, DropdownFontSize, rowLabelCol, TextAlignmentOptions.MidlineLeft);
            SetFixedWidth(picLbl.gameObject, LabelColWidth);
            FitLabelText(picLbl, LabelColWidth);
            _picRangeDropdown = CreateStockStyleDropdown(rowPic, font, fontMat, "PicRangeDropdown", out _picRangeDropdownBorder);
            _picRangeDropdown.onValueChanged.AddListener(OnPicRangeDropdownChanged);

            var rowSpd = CreateRow(content.transform, 27f, 4f);
            var spdLbl = CreateText(rowSpd, "SPEED", font, fontMat, DropdownFontSize, rowLabelCol, TextAlignmentOptions.MidlineLeft);
            SetFixedWidth(spdLbl.gameObject, LabelColWidth);
            FitLabelText(spdLbl, LabelColWidth);
            _spdSliderValue = CreateValueBox(rowSpd, font, fontMat, "+2");
            _spdSlider = CreateValueSlider(rowSpd, "SpdSlider", -10f, 10f, out _spdSliderFill, out _spdSliderHandle, out _spdSliderBorder);
            _spdSlider.onValueChanged.AddListener(OnSpdSliderChanged);

            var rowVol = CreateRow(content.transform, 27f, 4f);
            var volLbl = CreateText(rowVol, "VOLUME", font, fontMat, DropdownFontSize, rowLabelCol, TextAlignmentOptions.MidlineLeft);
            SetFixedWidth(volLbl.gameObject, LabelColWidth);
            FitLabelText(volLbl, LabelColWidth);
            _volSliderValue = CreateValueBox(rowVol, font, fontMat, "80%");
            _volSlider = CreateValueSlider(rowVol, "VolSlider", 0f, 100f, out _volSliderFill, out _volSliderHandle, out _volSliderBorder);
            _volSlider.onValueChanged.AddListener(OnVolSliderChanged);

            var rowMode = CreateRow(content.transform, 27f, 4f);
            _btnPriority = CreateMfdButton(rowMode, "PRIORITY", font, fontMat, () => _settings.ToggleOverlapMode());

            var rowFoot = CreateRow(content.transform, 20f, 0f);
            _footerText = CreateText(rowFoot, "WSO", font, fontMat, 13.5f, Color.grey, TextAlignmentOptions.Center);

            MFDScreen screen = screenRoot.AddComponent<MFDScreen>();
            screen.label = bezelLabel;
            screen.highlight = bezelHighlight;
            screen.shortName = "WSO";
            screen.displayPanel = displayPanel;
            screen.aircraftOnly = false;
            screen.isActive = false;

            RebuildRefDropdownIfNeeded();
            RebuildValueControls();
            RefreshVisuals();
            return screen;
        }

        private TMP_Dropdown CreateStockStyleDropdown(Transform parent, TMP_FontAsset font, Material fontMat, string name, out HollowBorderBox border)
        {
            Color charcoal = DropdownCharcoal;
            GameObject go = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(TMP_Dropdown));
            go.transform.SetParent(parent, false);
            go.transform.localScale = Vector3.one;

            Image rootImg = go.GetComponent<Image>();
            rootImg.sprite = null;
            rootImg.color = charcoal;

            TMP_Dropdown dd = go.GetComponent<TMP_Dropdown>();
            dd.transition = Selectable.Transition.None;
            ColorBlock cb = dd.colors;
            cb.normalColor = Color.white;
            cb.highlightedColor = Color.white;
            cb.pressedColor = Color.white;
            cb.selectedColor = Color.white;
            cb.disabledColor = Color.white;
            cb.colorMultiplier = 1f;
            dd.colors = cb;

            TextMeshProUGUI capTmp = CreateText(go.transform, "AUTO", font, fontMat, DropdownFontSize, Color.white, TextAlignmentOptions.Center);
            capTmp.raycastTarget = false;
            capTmp.enableAutoSizing = false;
            capTmp.fontSize = DropdownFontSize;
            RectTransform cRt = capTmp.rectTransform;
            cRt.anchorMin = Vector2.zero;
            cRt.anchorMax = Vector2.one;
            cRt.offsetMin = new Vector2(8f, 1f);
            cRt.offsetMax = new Vector2(-8f, -1f);
            cRt.localScale = Vector3.one;
            dd.captionText = capTmp;

            GameObject tmpl = new GameObject("Template", typeof(RectTransform), typeof(Image), typeof(ScrollRect));
            tmpl.transform.SetParent(go.transform, false);
            tmpl.transform.localScale = Vector3.one;
            RectTransform tmplRt = tmpl.GetComponent<RectTransform>();
            tmplRt.anchorMin = new Vector2(0f, 0f);
            tmplRt.anchorMax = new Vector2(1f, 0f);
            tmplRt.pivot = new Vector2(0.5f, 1f);
            tmplRt.anchoredPosition = Vector2.zero;
            tmplRt.sizeDelta = new Vector2(0f, 208f);
            Image tmplImg = tmpl.GetComponent<Image>();
            tmplImg.sprite = null;
            tmplImg.color = new Color(0.045f, 0.050f, 0.056f, 0.96f);

            GameObject viewport = new GameObject("Viewport", typeof(RectTransform), typeof(Image), typeof(RectMask2D));
            viewport.transform.SetParent(tmpl.transform, false);
            RectTransform vpRt = viewport.GetComponent<RectTransform>();
            vpRt.anchorMin = Vector2.zero;
            vpRt.anchorMax = Vector2.one;
            vpRt.offsetMin = Vector2.zero;
            vpRt.offsetMax = Vector2.zero;
            Image vpImg = viewport.GetComponent<Image>();
            vpImg.sprite = null;
            vpImg.color = new Color(1f, 1f, 1f, 0.01f);

            GameObject content = new GameObject("Content", typeof(RectTransform));
            content.transform.SetParent(viewport.transform, false);
            RectTransform contentRt = content.GetComponent<RectTransform>();
            contentRt.anchorMin = new Vector2(0f, 1f);
            contentRt.anchorMax = new Vector2(1f, 1f);
            contentRt.pivot = new Vector2(0.5f, 1f);
            contentRt.anchoredPosition = Vector2.zero;
            contentRt.sizeDelta = new Vector2(0f, 26f);

            GameObject item = new GameObject("Item", typeof(RectTransform), typeof(Toggle));
            item.transform.SetParent(content.transform, false);
            RectTransform itemRt = item.GetComponent<RectTransform>();
            itemRt.anchorMin = new Vector2(0f, 0.5f);
            itemRt.anchorMax = new Vector2(1f, 0.5f);
            itemRt.pivot = new Vector2(0.5f, 0.5f);
            itemRt.sizeDelta = new Vector2(0f, 26f);

            GameObject itemBg = new GameObject("Item Background", typeof(RectTransform), typeof(Image));
            itemBg.transform.SetParent(item.transform, false);
            RectTransform itemBgRt = itemBg.GetComponent<RectTransform>();
            itemBgRt.anchorMin = Vector2.zero;
            itemBgRt.anchorMax = Vector2.one;
            itemBgRt.offsetMin = Vector2.zero;
            itemBgRt.offsetMax = Vector2.zero;
            Image itemBgImg = itemBg.GetComponent<Image>();
            itemBgImg.sprite = null;
            itemBgImg.color = charcoal;

            TextMeshProUGUI itemTmp = CreateText(item.transform, "AUTO", font, fontMat, DropdownFontSize, Color.white, TextAlignmentOptions.MidlineLeft);
            itemTmp.enableAutoSizing = false;
            itemTmp.fontSize = DropdownFontSize;
            RectTransform itemTmpRt = itemTmp.rectTransform;
            itemTmpRt.anchorMin = Vector2.zero;
            itemTmpRt.anchorMax = Vector2.one;
            itemTmpRt.offsetMin = new Vector2(8f, 1f);
            itemTmpRt.offsetMax = new Vector2(-8f, -1f);
            itemTmpRt.localScale = Vector3.one;

            Toggle itemToggle = item.GetComponent<Toggle>();
            itemToggle.targetGraphic = itemBgImg;
            itemToggle.isOn = true;

            ScrollRect scroll = tmpl.GetComponent<ScrollRect>();
            scroll.content = contentRt;
            scroll.viewport = vpRt;
            scroll.horizontal = false;
            scroll.vertical = true;
            scroll.movementType = ScrollRect.MovementType.Clamped;

            Canvas canvas = tmpl.AddComponent<Canvas>();
            canvas.overrideSorting = true;
            canvas.sortingOrder = 80;
            tmpl.AddComponent<GraphicRaycaster>();

            tmpl.SetActive(false);
            dd.template = tmplRt;
            dd.itemText = itemTmp;
            dd.captionText = capTmp;

            border = AttachHollowBorder(go, BorderThickness, new Color(0.36f, 0.39f, 0.42f, 0.78f));

            LayoutElement le = go.GetComponent<LayoutElement>() ?? go.AddComponent<LayoutElement>();
            le.flexibleWidth = 1f;
            le.minWidth = 96f;
            le.minHeight = 26f;

            dd.ClearOptions();
            dd.AddOptions(new List<string> { "AUTO" });
            dd.SetValueWithoutNotify(0);
            dd.RefreshShownValue();
            FitDropdownText(capTmp, go.GetComponent<RectTransform>());
            FitDropdownText(itemTmp, go.GetComponent<RectTransform>());
            return dd;
        }

        private Slider CreateValueSlider(
            Transform parent,
            string name,
            float min,
            float max,
            out Image fillImg,
            out Image handleImg,
            out HollowBorderBox border)
        {
            GameObject go = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(Slider));
            go.transform.SetParent(parent, false);
            go.transform.localScale = Vector3.one;

            Image rootImg = go.GetComponent<Image>();
            rootImg.sprite = null;
            rootImg.color = DropdownCharcoal;
            rootImg.raycastTarget = true;

            GameObject fillGo = new GameObject("Fill", typeof(RectTransform), typeof(Image));
            fillGo.transform.SetParent(go.transform, false);
            RectTransform fillRt = fillGo.GetComponent<RectTransform>();
            fillRt.anchorMin = Vector2.zero;
            fillRt.anchorMax = new Vector2(0f, 1f);
            fillRt.offsetMin = new Vector2(BorderThickness, BorderThickness);
            fillRt.offsetMax = new Vector2(0f, -BorderThickness);
            fillImg = fillGo.GetComponent<Image>();
            fillImg.sprite = null;
            fillImg.color = SliderFillGreen;
            fillImg.raycastTarget = false;

            GameObject handleGo = new GameObject("Handle", typeof(RectTransform), typeof(Image));
            handleGo.transform.SetParent(go.transform, false);
            RectTransform handleRt = handleGo.GetComponent<RectTransform>();
            handleRt.anchorMin = new Vector2(0f, 0f);
            handleRt.anchorMax = new Vector2(0f, 1f);
            handleRt.pivot = new Vector2(0.5f, 0.5f);
            handleRt.sizeDelta = new Vector2(6f, -4f);
            handleImg = handleGo.GetComponent<Image>();
            handleImg.sprite = null;
            handleImg.color = SliderHandleGreen;
            handleImg.raycastTarget = false;

            Slider slider = go.GetComponent<Slider>();
            slider.transition = Selectable.Transition.None;
            slider.direction = Slider.Direction.LeftToRight;
            slider.minValue = min;
            slider.maxValue = max;
            slider.wholeNumbers = true;
            slider.fillRect = fillRt;
            slider.handleRect = handleRt;
            slider.targetGraphic = rootImg;
            ColorBlock cb = slider.colors;
            cb.normalColor = Color.white;
            cb.highlightedColor = Color.white;
            cb.pressedColor = Color.white;
            cb.selectedColor = Color.white;
            cb.disabledColor = Color.white;
            cb.colorMultiplier = 1f;
            slider.colors = cb;

            border = AttachHollowBorder(go, BorderThickness, new Color(0.36f, 0.39f, 0.42f, 0.78f));

            LayoutElement le = go.GetComponent<LayoutElement>() ?? go.AddComponent<LayoutElement>();
            le.flexibleWidth = 1f;
            le.minWidth = 96f;
            le.minHeight = 26f;
            return slider;
        }

        private static SliderReadout CreateValueBox(Transform parent, TMP_FontAsset font, Material fontMat, string text)
        {
            GameObject go = new GameObject("ValueBox", typeof(RectTransform), typeof(Image));
            go.transform.SetParent(parent, false);
            Image img = go.GetComponent<Image>();
            img.sprite = null;
            img.color = DropdownCharcoal;
            img.raycastTarget = false;

            SetFixedWidth(go, ValueBoxWidth);
            LayoutElement le = go.GetComponent<LayoutElement>();
            le.minHeight = 26f;

            SliderReadout readout = CreateOutlinedReadout(go.transform, font, fontMat, text);
            readout.Border = AttachHollowBorder(go, BorderThickness, new Color(0.36f, 0.39f, 0.42f, 0.78f));
            readout.Root.SetAsLastSibling();
            return readout;
        }

        private static SliderReadout CreateOutlinedReadout(Transform parent, TMP_FontAsset font, Material fontMat, string text)
        {
            GameObject root = new GameObject("Readout", typeof(RectTransform));
            root.transform.SetParent(parent, false);
            RectTransform rootRt = root.GetComponent<RectTransform>();
            rootRt.anchorMin = Vector2.zero;
            rootRt.anchorMax = Vector2.one;
            rootRt.offsetMin = new Vector2(3f, 1f);
            rootRt.offsetMax = new Vector2(-3f, -1f);
            rootRt.localScale = Vector3.one;

            var outline = new TextMeshProUGUI[ReadoutOutlineOffsets.Length];
            for (int i = 0; i < ReadoutOutlineOffsets.Length; i++)
            {
                outline[i] = CreateReadoutGlyph(root.transform, text, font, fontMat, Color.black, ReadoutOutlineOffsets[i]);
            }

            TextMeshProUGUI face = CreateReadoutGlyph(root.transform, text, font, fontMat, Color.white, Vector2.zero);
            face.transform.SetAsLastSibling();

            return new SliderReadout
            {
                Root = rootRt,
                Face = face,
                Outline = outline
            };
        }

        private static TextMeshProUGUI CreateReadoutGlyph(
            Transform parent, string text, TMP_FontAsset font, Material fontMat, Color color, Vector2 offset)
        {
            TextMeshProUGUI tmp = CreateText(parent, text, font, fontMat, DropdownFontSize, color, TextAlignmentOptions.Center);
            tmp.raycastTarget = false;
            tmp.fontStyle = FontStyles.Bold;
            tmp.enableAutoSizing = false;
            tmp.fontSize = DropdownFontSize;
            tmp.color = color;
            RectTransform rt = tmp.rectTransform;
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;
            rt.anchoredPosition = offset;
            rt.localScale = Vector3.one;
            return tmp;
        }

        private static void FitLabelText(TMP_Text tmp, float boxWidth)
        {
            if (tmp == null) return;
            tmp.enableAutoSizing = false;
            tmp.overflowMode = TextOverflowModes.Overflow;
            tmp.textWrappingMode = TextWrappingModes.NoWrap;
            float size = DropdownFontSize;
            tmp.fontSize = size;
            float maxW = boxWidth - 4f;
            tmp.ForceMeshUpdate();
            while (size > 12f && tmp.preferredWidth > maxW)
            {
                size -= 0.5f;
                tmp.fontSize = size;
                tmp.ForceMeshUpdate();
            }
        }

        private void OnRefDropdownChanged(int idx)
        {
            if (_suppressRefDropdown || _settings == null) return;
            string id = idx >= 0 && idx < _refOptionIds.Count ? _refOptionIds[idx] : string.Empty;
            _settings.SetPinnedAirfieldId(id);
        }

        private void OnSpdSliderChanged(float value)
        {
            if (_suppressSpdSlider || _settings == null) return;
            _settings.SetTtsSpeed(Mathf.RoundToInt(value));
            RefreshSliderReadout(_spdSlider, _spdSliderValue, FormatSpeedReadout(_settings.TtsSpeed));
        }

        private void OnVolSliderChanged(float value)
        {
            if (_suppressVolSlider || _settings == null) return;
            _settings.SetTtsVolume(Mathf.RoundToInt(value));
            RefreshSliderReadout(_volSlider, _volSliderValue, FormatVolumeReadout(_settings.TtsVolume));
        }

        private void OnPicRangeDropdownChanged(int idx)
        {
            if (_suppressPicRangeDropdown || _settings == null) return;
            if (idx >= 0 && idx < _picRangeValues.Count) _settings.SetPictureRangeUnits(_picRangeValues[idx]);
        }

        private bool AnyDropdownExpanded()
        {
            return (_refDropdown != null && _refDropdown.IsExpanded) ||
                   (_picRangeDropdown != null && _picRangeDropdown.IsExpanded);
        }

        private void RebuildValueControls()
        {
            if (_settings == null || AnyDropdownExpanded()) return;

            string unit = BraaFormat.RangeUnitLabel;
            string picSig = unit;
            if (_picRangeDropdown != null && picSig != _picRangeSignature)
            {
                var labels = new List<string>(18) { "ALL" };
                _picRangeValues.Clear();
                _picRangeValues.Add(0);
                for (int v = 5; v <= 80; v += 5)
                {
                    _picRangeValues.Add(v);
                    labels.Add($"{v} {unit}");
                }
                _picRangeSignature = picSig;
                _suppressPicRangeDropdown = true;
                _picRangeDropdown.ClearOptions();
                _picRangeDropdown.AddOptions(labels);
                _suppressPicRangeDropdown = false;
            }

            SyncValueSlider(_spdSlider, _settings.TtsSpeed, ref _suppressSpdSlider);
            SyncValueSlider(_volSlider, _settings.TtsVolume, ref _suppressVolSlider);
            RefreshSliderReadout(_spdSlider, _spdSliderValue, FormatSpeedReadout(_settings.TtsSpeed));
            RefreshSliderReadout(_volSlider, _volSliderValue, FormatVolumeReadout(_settings.TtsVolume));
            SyncValueDropdown(_picRangeDropdown, _picRangeValues, _settings.PictureRangeUnits, ref _suppressPicRangeDropdown);
        }

        private static void SyncValueSlider(Slider slider, int current, ref bool suppress)
        {
            if (slider == null) return;
            if (!Mathf.Approximately(slider.value, current))
            {
                suppress = true;
                slider.SetValueWithoutNotify(current);
                suppress = false;
            }
        }

        private static void RefreshSliderReadout(Slider slider, SliderReadout valueText, string text)
        {
            if (valueText != null)
            {
                valueText.SetText(text);
                if (valueText.Root != null) valueText.Root.SetAsLastSibling();
                if (valueText.Face != null)
                {
                    FitDropdownText(valueText.Face, valueText.Root);
                    if (valueText.Outline != null)
                    {
                        for (int i = 0; i < valueText.Outline.Length; i++)
                        {
                            if (valueText.Outline[i] != null) valueText.Outline[i].fontSize = valueText.Face.fontSize;
                        }
                    }
                    valueText.Face.transform.SetAsLastSibling();
                }
            }
            if (slider != null && slider.fillRect != null)
            {
                Image fill = slider.fillRect.GetComponent<Image>();
                if (fill != null) fill.color = SliderFillGreen;
            }
        }

        private static string FormatSpeedReadout(int speed)
        {
            return speed.ToString("+0;-0;0");
        }

        private static string FormatVolumeReadout(int volume)
        {
            return $"{Mathf.Clamp(volume, 0, 100)}%";
        }

        private static void SyncValueDropdown(TMP_Dropdown dd, List<int> values, int current, ref bool suppress)
        {
            if (dd == null || values == null || values.Count == 0) return;
            int idx = 0;
            for (int i = 0; i < values.Count; i++)
            {
                if (values[i] == current)
                {
                    idx = i;
                    break;
                }
            }
            if (dd.value != idx)
            {
                suppress = true;
                dd.SetValueWithoutNotify(idx);
                suppress = false;
            }
            dd.RefreshShownValue();
            if (dd.captionText != null)
            {
                dd.captionText.color = Color.white;
                dd.captionText.enabled = true;
            }
        }

        private void RebuildRefDropdownIfNeeded()
        {
            if (_refDropdown == null || _anchors == null) return;
            if (AnyDropdownExpanded()) return;

            _anchors.EnsureFresh();
            var sig = new System.Text.StringBuilder(128);
            sig.Append(_anchors.Anchors.Count);
            for (int i = 0; i < _anchors.Anchors.Count; i++)
            {
                sig.Append('|').Append(_anchors.Anchors[i].Id);
            }
            string nextSig = sig.ToString();
            if (nextSig == _refOptionsSignature && _refOptionIds.Count > 0)
            {
                SyncRefDropdownSelection();
                return;
            }

            _refOptionsSignature = nextSig;
            _refOptionIds.Clear();
            var labels = new List<string>(1 + _anchors.Anchors.Count) { "AUTOMATIC" };
            _refOptionIds.Add(string.Empty);
            for (int i = 0; i < _anchors.Anchors.Count; i++)
            {
                AnchorEntry e = _anchors.Anchors[i];
                _refOptionIds.Add(e.Id);
                labels.Add(string.IsNullOrWhiteSpace(e.DisplayName) ? e.Id : e.DisplayName);
            }

            _suppressRefDropdown = true;
            _refDropdown.ClearOptions();
            _refDropdown.AddOptions(labels);
            _suppressRefDropdown = false;
            SyncRefDropdownSelection();
            _refDropdown.RefreshShownValue();
            if (_refDropdown.captionText != null)
            {
                _refDropdown.captionText.color = Color.white;
                _refDropdown.captionText.enabled = true;
            }
        }

        private void SyncRefDropdownSelection()
        {
            if (_refDropdown == null || _settings == null) return;
            string pinned = _settings.PinnedAirfieldId ?? string.Empty;
            int idx = 0;
            for (int i = 0; i < _refOptionIds.Count; i++)
            {
                if (string.Equals(_refOptionIds[i], pinned, StringComparison.Ordinal))
                {
                    idx = i;
                    break;
                }
            }
            if (_refDropdown.value != idx)
            {
                _suppressRefDropdown = true;
                _refDropdown.SetValueWithoutNotify(idx);
                _suppressRefDropdown = false;
            }
            _refDropdown.RefreshShownValue();
            if (_refDropdown.captionText != null)
            {
                _refDropdown.captionText.color = Color.white;
                _refDropdown.captionText.enabled = true;
            }
        }

        public void RefreshVisuals()
        {
            if (_settings == null) return;
            Color onCol = GetThemeAllClear();
            Color offText = new Color(0.62f, 0.65f, 0.68f, 1f);
            Color offBorder = new Color(0.36f, 0.39f, 0.42f, 0.75f);
            Color offBg = new Color(0.055f, 0.062f, 0.070f, 0.72f);

            if (_outerBorderBox != null) _outerBorderBox.SetColor(GetTacScreenBorderColor());
            if (_dividerLine != null) _dividerLine.color = GetTacScreenBorderColor();
            if (_titleText != null) _titleText.color = Color.white;
            Color idleBorder = offBorder;
            if (_refDropdownBorder != null)
            {
                _refDropdownBorder.SetColor(string.IsNullOrEmpty(_settings.PinnedAirfieldId)
                    ? idleBorder
                    : onCol.WithAlpha(0.95f));
            }
            _spdSliderBorder?.SetColor(idleBorder);
            _volSliderBorder?.SetColor(idleBorder);
            if (_spdSliderFill != null) _spdSliderFill.color = SliderFillGreen;
            if (_volSliderFill != null) _volSliderFill.color = SliderFillGreen;
            if (_spdSliderHandle != null) _spdSliderHandle.color = SliderHandleGreen;
            if (_volSliderHandle != null) _volSliderHandle.color = SliderHandleGreen;
            if (_picRangeDropdownBorder != null)
            {
                _picRangeDropdownBorder.SetColor(_settings.PictureRangeUnits > 0 ? onCol.WithAlpha(0.95f) : idleBorder);
            }

            StyleToggle(_btnMaster, _settings.MasterEnabled, onCol, offText, offBorder, offBg);
            StyleToggle(_btnVoice, _settings.VoiceEnabled, onCol, offText, offBorder, offBg);
            StyleToggle(_btnHud, _settings.HudTextEnabled, onCol, offText, offBorder, offBg);
            StyleToggle(_btnTx, _settings.TxEnabled, onCol, offText, offBorder, offBg);
            StyleToggle(_btnRx, _settings.ChatRxEnabled, onCol, offText, offBorder, offBg);
            StyleToggle(_btnTest, true, onCol, offText, offBorder, offBg);
            StyleToggle(_btnSurv, _settings.SurvivalEnabled, onCol, offText, offBorder, offBg);
            StyleToggle(_btnRwr, _settings.RwrEnabled, onCol, offText, offBorder, offBg);
            StyleToggle(_btnPic, _settings.PictureEnabled, onCol, offText, offBorder, offBg);
            StyleToggle(_btnSys, _settings.SystemsEnabled, onCol, offText, offBorder, offBg);
            StyleToggle(_btnSortie, _settings.SortieChatEnabled, onCol, offText, offBorder, offBg);
            StyleToggle(_btnApSync, _settings.ApSyncEnabled, onCol, offText, offBorder, offBg);

            bool priority = _settings.OverlapMode == VoiceOverlapMode.PriorityOwnCockpit;
            StyleToggle(_btnPriority, true, onCol, offText, offBorder, offBg);
            TMP_Text priTxt = _btnPriority != null ? _btnPriority.GetComponentInChildren<TMP_Text>() : null;
            if (priTxt != null) priTxt.text = priority ? "PRIORITY" : "SIMULTANEOUS";

            RebuildRefDropdownIfNeeded();
            RebuildValueControls();
            RefreshTelemetryLabels();
        }

        private void RefreshTelemetryLabels()
        {
            if (_settings == null) return;
            Color accent = GetThemeAllClear();
            if (_footerText != null)
            {
                _footerText.text = _settings.MasterEnabled ? "WSO ON" : "WSO OFF";
                _footerText.color = _settings.MasterEnabled ? accent : new Color(0.60f, 0.63f, 0.66f, 1f);
            }
            ApplyDropdownChrome();
            ApplySliderChrome();
        }

        private void ApplyDropdownChrome()
        {
            StyleDropdown(_refDropdown);
            StyleDropdown(_picRangeDropdown);
        }

        private void ApplySliderChrome()
        {
            StyleValueSlider(_spdSlider, _spdSliderFill, _spdSliderHandle, _spdSliderValue);
            StyleValueSlider(_volSlider, _volSliderFill, _volSliderHandle, _volSliderValue);
        }

        private static void StyleValueSlider(Slider slider, Image fill, Image handle, SliderReadout valueText)
        {
            if (slider == null) return;
            Image root = slider.GetComponent<Image>();
            if (root != null)
            {
                root.sprite = null;
                root.color = DropdownCharcoal;
            }
            if (fill != null)
            {
                fill.sprite = null;
                fill.color = SliderFillGreen;
            }
            if (handle != null)
            {
                handle.sprite = null;
                handle.color = SliderHandleGreen;
            }
            slider.transform.localScale = Vector3.one;
            if (valueText != null)
            {
                if (valueText.Border != null) valueText.Border.SetColor(new Color(0.36f, 0.39f, 0.42f, 0.78f));
                if (valueText.Root != null) valueText.Root.SetAsLastSibling();
                if (valueText.Face != null) valueText.Face.transform.SetAsLastSibling();
            }
        }

        private static void StyleDropdown(TMP_Dropdown dd)
        {
            if (dd == null) return;
            Image[] images = dd.GetComponentsInChildren<Image>(true);
            for (int i = 0; i < images.Length; i++)
            {
                if (images[i] == null) continue;
                if (images[i].GetComponent<HollowBorderBox>() != null) continue;
                string n = images[i].gameObject.name;
                if (n == "Top" || n == "Bottom" || n == "Left" || n == "Right") continue;
                images[i].sprite = null;
                images[i].color = DropdownCharcoal;
            }

            dd.transform.localScale = Vector3.one;
            RectTransform ddRt = dd.GetComponent<RectTransform>();
            TMP_Text[] texts = dd.GetComponentsInChildren<TMP_Text>(true);
            for (int i = 0; i < texts.Length; i++)
            {
                if (texts[i] == null) continue;
                texts[i].transform.localScale = Vector3.one;
                texts[i].color = Color.white;
                texts[i].fontStyle = FontStyles.Bold;
                texts[i].enableAutoSizing = false;
                texts[i].fontSize = DropdownFontSize;
                FitDropdownText(texts[i], ddRt);
            }
        }

        private static void FitDropdownText(TMP_Text tmp, RectTransform box)
        {
            if (tmp == null) return;
            tmp.enableAutoSizing = false;
            tmp.overflowMode = TextOverflowModes.Overflow;
            tmp.textWrappingMode = TextWrappingModes.NoWrap;
            float size = DropdownFontSize;
            tmp.fontSize = size;
            if (box == null) return;

            float maxW = Mathf.Abs(box.rect.width) - 26f;
            if (maxW < 40f) return;

            tmp.ForceMeshUpdate();
            while (size > 12f && tmp.preferredWidth > maxW)
            {
                size -= 0.5f;
                tmp.fontSize = size;
                tmp.ForceMeshUpdate();
            }
        }

        private static void StyleToggle(Button btn, bool isOn, Color onCol, Color offText, Color offBorder, Color offBg)
        {
            if (btn == null) return;
            Image img = btn.GetComponent<Image>();
            if (img != null) img.color = offBg;
            HollowBorderBox hb = btn.GetComponentInChildren<HollowBorderBox>();
            hb?.SetColor(isOn ? onCol.WithAlpha(0.95f) : offBorder);
            TMP_Text txt = btn.GetComponentInChildren<TMP_Text>();
            if (txt != null) txt.color = isOn ? onCol : offText;
        }

        private static Color GetThemeAllClear() =>
            ThemeManager.Active != null ? ThemeManager.Active.ColorTheme.AllClear : new Color(0.25f, 1f, 0.55f, 1f);

        private static Color GetTacScreenBorderColor()
        {
            if (ThemeManager.Active != null && ThemeManager.Active.TacScreenTheme != null &&
                ThemeManager.Active.TacScreenTheme.ImageStyles != null &&
                ThemeManager.Active.TacScreenTheme.ImageStyles.Count > 0)
            {
                Color c = ThemeManager.Active.TacScreenTheme.ImageStyles[0].Style.Color;
                if (c.r > 0.01f || c.g > 0.01f || c.b > 0.01f)
                    return c.WithAlpha(0.88f);
            }
            return GetThemeAllClear().WithAlpha(0.88f);
        }

        private static Image CreateHollowBorderEdge(Transform parent, string name, Vector2 anchorMin, Vector2 anchorMax, Vector2 offsetMin, Vector2 offsetMax, Color col)
        {
            GameObject edgeGo = new GameObject(name, typeof(RectTransform), typeof(Image));
            edgeGo.transform.SetParent(parent, false);
            RectTransform rt = edgeGo.GetComponent<RectTransform>();
            rt.anchorMin = anchorMin;
            rt.anchorMax = anchorMax;
            rt.offsetMin = offsetMin;
            rt.offsetMax = offsetMax;
            Image img = edgeGo.GetComponent<Image>();
            img.color = col;
            img.raycastTarget = false;
            return img;
        }

        private static HollowBorderBox AttachHollowBorder(GameObject target, float bw, Color col)
        {
            Outline[] outlines = target.GetComponents<Outline>();
            for (int i = 0; i < outlines.Length; i++)
            {
                if (outlines[i] != null) DestroyImmediate(outlines[i]);
            }

            GameObject frameGo = new GameObject("HollowBorder", typeof(RectTransform), typeof(HollowBorderBox), typeof(LayoutElement));
            frameGo.transform.SetParent(target.transform, false);
            LayoutElement le = frameGo.GetComponent<LayoutElement>();
            le.ignoreLayout = true;

            RectTransform rt = frameGo.GetComponent<RectTransform>();
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;

            HollowBorderBox box = frameGo.GetComponent<HollowBorderBox>();
            box.Top = CreateHollowBorderEdge(frameGo.transform, "Top", new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0f, -bw), Vector2.zero, col);
            box.Bottom = CreateHollowBorderEdge(frameGo.transform, "Bottom", new Vector2(0f, 0f), new Vector2(1f, 0f), Vector2.zero, new Vector2(0f, bw), col);
            box.Left = CreateHollowBorderEdge(frameGo.transform, "Left", new Vector2(0f, 0f), new Vector2(0f, 1f), new Vector2(0f, bw), new Vector2(bw, -bw), col);
            box.Right = CreateHollowBorderEdge(frameGo.transform, "Right", new Vector2(1f, 0f), new Vector2(1f, 1f), new Vector2(-bw, bw), new Vector2(0f, -bw), col);
            return box;
        }

        private static RectTransform CreateRow(Transform parent, float height, float spacing)
        {
            GameObject go = new GameObject("Row", typeof(RectTransform), typeof(HorizontalLayoutGroup), typeof(LayoutElement));
            go.transform.SetParent(parent, false);
            LayoutElement le = go.GetComponent<LayoutElement>();
            le.preferredHeight = height;
            le.minHeight = height;

            HorizontalLayoutGroup hlg = go.GetComponent<HorizontalLayoutGroup>();
            hlg.spacing = spacing;
            hlg.childAlignment = TextAnchor.MiddleCenter;
            hlg.childControlWidth = true;
            hlg.childControlHeight = true;
            hlg.childForceExpandWidth = true;
            hlg.childForceExpandHeight = true;
            return go.GetComponent<RectTransform>();
        }

        private static void SetFixedWidth(GameObject go, float width)
        {
            LayoutElement le = go.GetComponent<LayoutElement>() ?? go.AddComponent<LayoutElement>();
            le.preferredWidth = width;
            le.minWidth = width;
            le.flexibleWidth = 0f;
        }

        private static TextMeshProUGUI CreateText(
            Transform parent, string text, TMP_FontAsset font, Material fontMat,
            float size, Color color, TextAlignmentOptions align)
        {
            GameObject go = new GameObject("Text", typeof(RectTransform), typeof(TextMeshProUGUI));
            go.transform.SetParent(parent, false);
            TextMeshProUGUI tmp = go.GetComponent<TextMeshProUGUI>();
            if (font != null) tmp.font = font;
            if (fontMat != null) tmp.fontSharedMaterial = fontMat;
            tmp.text = text;
            tmp.fontSize = size;
            tmp.fontStyle = FontStyles.Bold;
            tmp.color = color;
            tmp.alignment = align;
            tmp.textWrappingMode = TextWrappingModes.NoWrap;
            tmp.overflowMode = TextOverflowModes.Overflow;
            tmp.raycastTarget = false;
            return tmp;
        }

        private static Button CreateMfdButton(Transform parent, string label, TMP_FontAsset font, Material fontMat, Action onClick, float fontSize = 15.5f)
        {
            GameObject go = new GameObject($"Btn_{label}", typeof(RectTransform), typeof(Image), typeof(Button));
            go.transform.SetParent(parent, false);

            Image img = go.GetComponent<Image>();
            img.color = new Color(0.055f, 0.062f, 0.070f, 0.72f);

            AttachHollowBorder(go, BorderThickness, new Color(0.36f, 0.39f, 0.42f, 0.75f));

            Button btn = go.GetComponent<Button>();
            btn.targetGraphic = img;
            btn.onClick.AddListener(() => onClick?.Invoke());

            TextMeshProUGUI tmp = CreateText(go.transform, label, font, fontMat, fontSize, Color.grey, TextAlignmentOptions.Center);
            RectTransform trt = tmp.rectTransform;
            trt.anchorMin = Vector2.zero;
            trt.anchorMax = Vector2.one;
            trt.offsetMin = new Vector2(2f, 0f);
            trt.offsetMax = new Vector2(-2f, 0f);
            return btn;
        }

        private static void CopyRect(RectTransform src, RectTransform dst)
        {
            if (src == null || dst == null) return;
            dst.anchorMin = src.anchorMin;
            dst.anchorMax = src.anchorMax;
            dst.pivot = src.pivot;
            dst.anchoredPosition = src.anchoredPosition;
            dst.sizeDelta = src.sizeDelta;
            dst.localRotation = src.localRotation;
            dst.localScale = src.localScale;
        }
    }
}
