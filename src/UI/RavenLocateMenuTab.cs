using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using RavenLocate.Config;
using RavenLocate.Tracking;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using ValheimModShared;

namespace RavenLocate.UI
{
    public sealed class RavenLocateMenuTab : IDisposable
    {
        private const string TabId = "ravenlocate";
        private const int Columns = 8;
        private const float SlotSize = 72f;
        private const float SlotSpacing = 8f;

        private static readonly Color TopBarBg = new Color(0.11f, 0.09f, 0.07f, 0.94f);
        private static readonly Color SectionHeaderBg = new Color(0.15f, 0.12f, 0.09f, 0.92f);
        private static readonly Color SlotBgColor = new Color(0.10f, 0.09f, 0.08f, 0.95f);
        private static readonly Color SlotBorderUnselected = new Color(0.28f, 0.24f, 0.20f, 0.75f);
        private static readonly Color TrackedRedBoxColor = new Color(0.92f, 0.16f, 0.16f, 1f);
        private static readonly Color FocusGoldColor = new Color(0.98f, 0.82f, 0.32f, 1f);
        private static readonly Color BodyTextColor = new Color(0.94f, 0.92f, 0.88f, 1f);
        private static readonly Color MutedTextColor = new Color(0.75f, 0.72f, 0.66f, 0.9f);
        private static readonly Color NameStripBg = new Color(0.05f, 0.04f, 0.03f, 0.82f);

        private static readonly Color BtnOnNormal = new Color(0.28f, 0.22f, 0.12f, 1f);
        private static readonly Color BtnOnHighlight = new Color(0.38f, 0.30f, 0.16f, 1f);
        private static readonly Color BtnOffNormal = new Color(0.16f, 0.14f, 0.12f, 0.95f);
        private static readonly Color BtnOffHighlight = new Color(0.24f, 0.21f, 0.18f, 1f);
        private static readonly Color BtnPressed = new Color(0.14f, 0.11f, 0.08f, 1f);

        private static readonly LocateCategory[] OrderedCategories =
        {
            LocateCategory.Dungeon,
            LocateCategory.Resource,
            LocateCategory.RuinOrCamp,
            LocateCategory.StoneOrAltar,
            LocateCategory.Landmark
        };

        private enum ViewFilter
        {
            All = 0,
            Dungeons = 1,
            OtherLocations = 2
        }

        private sealed class TopControlButton
        {
            public Button Button = null!;
            public Image Background = null!;
            public Image FocusFrame = null!;
            public Text Label = null!;
            public Action Activate = null!;
            public Func<bool> IsActive = null!;
            public Func<string> GetLabelText = null!;
            public string Tooltip = string.Empty;
        }

        private sealed class GridSection
        {
            public LocateCategory Category;
            public string Title = string.Empty;
            public readonly List<GridSlot> Slots = new List<GridSlot>();
        }

        private sealed class GridSlot
        {
            public LocateCatalogEntry Entry = null!;
            public GridSection Section = null!;
            public int SectionIndex;
            public int LocalIndex;
            public RectTransform Rect = null!;
            public Image IconImage = null!;
            public Image TrackedRedFrame = null!;
            public Image FocusGoldFrame = null!;
        }

        private readonly LocateConfig _config;
        private readonly LocateDiscoveryTracker _discovery;
        private readonly DiagnosticLogger _logger;

        private readonly List<TopControlButton> _topRow1 = new List<TopControlButton>();
        private readonly List<TopControlButton> _topRow2 = new List<TopControlButton>();
        private readonly List<GridSection> _sections = new List<GridSection>();
        private readonly List<GridSlot> _allSlots = new List<GridSlot>();

        private ScrollRect? _scrollRect;
        private RectTransform? _scrollContent;
        private Text? _detailLabel;
        private Font? _font;
        private Texture2D? _roundedTex;
        private Sprite? _roundedSprite;
        private Texture2D? _frameTex;
        private Sprite? _frameSprite;

        private ViewFilter _viewFilter = ViewFilter.All;
        // Focus zone: 0 = Top Row 1 (Radio + Visited), 1 = Top Row 2 (Sub-category toggles), 2 = Grid
        private int _focusZone = 2;
        private int _focusedTopIndex;
        private int _focusedSlotIndex;
        private bool _disposed;

        public RavenLocateMenuTab(
            LocateConfig config,
            LocateDiscoveryTracker discovery,
            DiagnosticLogger logger)
        {
            _config = config;
            _discovery = discovery;
            _logger = logger;

            MyrkForgeMenu.RegisterTab(
                tabId: TabId,
                tabTitle: "RavenLocate",
                sortOrder: 20,
                buildContent: BuildTabContent,
                onActivated: OnTabActivated,
                onDeactivated: OnTabDeactivated,
                handleCommand: HandleCommand,
                getPromptPairs: GetPromptPairs);
        }

        private void BuildTabContent(Transform root)
        {
            _font = UiComponents.ResolveUiFont(out _);
            _roundedTex = UiComponents.CreateRoundedRectTexture(32, 6);
            _roundedSprite = UiComponents.CreateSlicedSprite(_roundedTex, 6f);
            _frameTex = CreateHollowFrameTexture(32, thickness: 3);
            _frameSprite = UiComponents.CreateSlicedSprite(_frameTex, 5f);

            VerticalLayoutGroup rootLayout = root.gameObject.AddComponent<VerticalLayoutGroup>();
            rootLayout.spacing = 8f;
            rootLayout.childControlWidth = true;
            rootLayout.childControlHeight = true;
            rootLayout.childForceExpandWidth = true;
            rootLayout.childForceExpandHeight = false;

            BuildTopControlsPanel(root);

            // Scrollable inventory-style POI/resource grid
            var scrollGo = new GameObject("ScrollView", typeof(RectTransform));
            scrollGo.transform.SetParent(root, worldPositionStays: false);
            LayoutElement scrollLe = scrollGo.AddComponent<LayoutElement>();
            scrollLe.flexibleHeight = 1f;
            scrollLe.minHeight = 290f;

            Image scrollBg = scrollGo.AddComponent<Image>();
            scrollBg.color = new Color(0.05f, 0.04f, 0.03f, 0.70f);

            _scrollRect = scrollGo.AddComponent<ScrollRect>();
            _scrollRect.horizontal = false;
            _scrollRect.vertical = true;
            _scrollRect.scrollSensitivity = 36f;
            _scrollRect.movementType = ScrollRect.MovementType.Clamped;

            var viewportGo = new GameObject("Viewport", typeof(RectTransform));
            viewportGo.transform.SetParent(scrollGo.transform, worldPositionStays: false);
            RectTransform vpRect = viewportGo.GetComponent<RectTransform>();
            vpRect.anchorMin = Vector2.zero;
            vpRect.anchorMax = Vector2.one;
            vpRect.offsetMin = new Vector2(8f, 6f);
            vpRect.offsetMax = new Vector2(-8f, -6f);
            viewportGo.AddComponent<RectMask2D>();

            var contentGo = new GameObject("Content", typeof(RectTransform));
            contentGo.transform.SetParent(viewportGo.transform, worldPositionStays: false);
            _scrollContent = contentGo.GetComponent<RectTransform>();
            _scrollContent.anchorMin = new Vector2(0f, 1f);
            _scrollContent.anchorMax = new Vector2(1f, 1f);
            _scrollContent.pivot = new Vector2(0.5f, 1f);
            _scrollContent.offsetMin = Vector2.zero;
            _scrollContent.offsetMax = Vector2.zero;

            VerticalLayoutGroup contentLayout = contentGo.AddComponent<VerticalLayoutGroup>();
            contentLayout.spacing = 10f;
            contentLayout.padding = new RectOffset(4, 4, 4, 12);
            contentLayout.childControlWidth = true;
            contentLayout.childControlHeight = true;
            contentLayout.childForceExpandWidth = true;
            contentLayout.childForceExpandHeight = false;

            ContentSizeFitter fitter = contentGo.AddComponent<ContentSizeFitter>();
            fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            _scrollRect.viewport = vpRect;
            _scrollRect.content = _scrollContent;

            // Detail footer
            var detailGo = new GameObject("DetailFooter", typeof(RectTransform));
            detailGo.transform.SetParent(root, worldPositionStays: false);

            Image detailBg = detailGo.AddComponent<Image>();
            detailBg.sprite = _roundedSprite;
            detailBg.type = Image.Type.Sliced;
            detailBg.color = SectionHeaderBg;

            HorizontalLayoutGroup detailLayout = detailGo.AddComponent<HorizontalLayoutGroup>();
            detailLayout.padding = new RectOffset(12, 12, 6, 6);
            detailLayout.childAlignment = TextAnchor.MiddleLeft;
            detailLayout.childControlWidth = true;
            detailLayout.childControlHeight = true;

            LayoutElement detailLe = detailGo.AddComponent<LayoutElement>();
            detailLe.minHeight = 32f;
            detailLe.preferredHeight = 32f;

            _detailLabel = UiComponents.CreateShadowedText(
                detailGo.transform, "DetailText", _font, 14, BodyTextColor, TextAnchor.MiddleLeft, FontStyle.Bold);
            _detailLabel.text = "Select a POI or resource slot to toggle temporary map pins.";
        }

        private void BuildTopControlsPanel(Transform root)
        {
            var topPanel = new GameObject("TopControls", typeof(RectTransform));
            topPanel.transform.SetParent(root, worldPositionStays: false);

            Image bg = topPanel.AddComponent<Image>();
            bg.sprite = _roundedSprite;
            bg.type = Image.Type.Sliced;
            bg.color = TopBarBg;

            VerticalLayoutGroup vLayout = topPanel.AddComponent<VerticalLayoutGroup>();
            vLayout.padding = new RectOffset(10, 10, 8, 8);
            vLayout.spacing = 6f;
            vLayout.childControlWidth = true;
            vLayout.childControlHeight = true;
            vLayout.childForceExpandWidth = true;
            vLayout.childForceExpandHeight = false;

            // Row 1: View Mode Radio Buttons (All / Dungeons / Other Locations) + Visited Dungeons toggle
            Transform row1 = CreateControlRow(topPanel.transform, "FilterRadioRow");
            Text viewLabel = UiComponents.CreateShadowedText(
                row1, "ViewLabel", _font, 12, FocusGoldColor, TextAnchor.MiddleLeft, FontStyle.Bold);
            viewLabel.text = "View:";
            LayoutElement viewLabelLe = viewLabel.gameObject.AddComponent<LayoutElement>();
            viewLabelLe.minWidth = 44f;
            viewLabelLe.preferredWidth = 44f;

            _topRow1.Add(CreateTopControlButton(
                row1, "Radio_All", 72f,
                getLabel: () => _viewFilter == ViewFilter.All ? "(●) All" : "( ) All",
                isActive: () => _viewFilter == ViewFilter.All,
                tooltip: "Show both Dungeons and Other Locations.",
                onActivate: () => SetViewFilter(ViewFilter.All),
                zone: 0, index: 0));

            _topRow1.Add(CreateTopControlButton(
                row1, "Radio_Dungeons", 112f,
                getLabel: () => _viewFilter == ViewFilter.Dungeons ? "(●) Dungeons" : "( ) Dungeons",
                isActive: () => _viewFilter == ViewFilter.Dungeons,
                tooltip: "Filter grid to Dungeons only.",
                onActivate: () => SetViewFilter(ViewFilter.Dungeons),
                zone: 0, index: 1));

            _topRow1.Add(CreateTopControlButton(
                row1, "Radio_OtherLocations", 148f,
                getLabel: () => _viewFilter == ViewFilter.OtherLocations ? "(●) Other Locations" : "( ) Other Locations",
                isActive: () => _viewFilter == ViewFilter.OtherLocations,
                tooltip: "Filter grid to Resources, Ruins & Camps, Stones & Altars, and Landmarks.",
                onActivate: () => SetViewFilter(ViewFilter.OtherLocations),
                zone: 0, index: 2));

            // Flexible spacer pushes the Visited Dungeons toggle to the right side of Row 1
            var spacer = new GameObject("Spacer", typeof(RectTransform));
            spacer.transform.SetParent(row1, worldPositionStays: false);
            LayoutElement spacerLe = spacer.AddComponent<LayoutElement>();
            spacerLe.flexibleWidth = 1f;

            _topRow1.Add(CreateTopControlButton(
                row1, "Toggle_VisitedDungeons", 164f,
                getLabel: () => _config.ShowVisitedDungeons.Value ? "Visited Marker: ON" : "Visited Marker: OFF",
                isActive: () => _config.ShowVisitedDungeons.Value,
                tooltip: "Mark temporary dungeon pins with a subtle visited indicator after you have stepped inside.",
                onActivate: () => ToggleConfigBool(_config.ShowVisitedDungeons),
                zone: 0, index: 3));

            // Row 2: Master Category & Sub-Category Toggles
            Transform row2 = CreateControlRow(topPanel.transform, "CategoryToggleRow");
            Text catLabel = UiComponents.CreateShadowedText(
                row2, "CatLabel", _font, 12, FocusGoldColor, TextAnchor.MiddleLeft, FontStyle.Bold);
            catLabel.text = "Show:";
            LayoutElement catLabelLe = catLabel.gameObject.AddComponent<LayoutElement>();
            catLabelLe.minWidth = 44f;
            catLabelLe.preferredWidth = 44f;

            _topRow2.Add(CreateCategoryToggle(row2, "Cat_Dungeons", "Dungeons", _config.ShowDungeons, 108f, 0));
            _topRow2.Add(CreateCategoryToggle(row2, "Cat_Resources", "Resources", _config.ShowResources, 112f, 1));
            _topRow2.Add(CreateCategoryToggle(row2, "Cat_Ruins", "Ruins & Camps", _config.ShowRuinsAndCamps, 134f, 2));
            _topRow2.Add(CreateCategoryToggle(row2, "Cat_Stones", "Stones & Altars", _config.ShowStonesAndAltars, 140f, 3));
            _topRow2.Add(CreateCategoryToggle(row2, "Cat_Landmarks", "Landmarks", _config.ShowLandmarks, 114f, 4));
        }

        private Transform CreateControlRow(Transform parent, string name)
        {
            var rowGo = new GameObject(name, typeof(RectTransform));
            rowGo.transform.SetParent(parent, worldPositionStays: false);

            HorizontalLayoutGroup layout = rowGo.AddComponent<HorizontalLayoutGroup>();
            layout.spacing = 6f;
            layout.childAlignment = TextAnchor.MiddleLeft;
            layout.childControlWidth = true;
            layout.childControlHeight = true;
            layout.childForceExpandWidth = false;
            layout.childForceExpandHeight = false;

            LayoutElement le = rowGo.AddComponent<LayoutElement>();
            le.minHeight = 26f;
            le.preferredHeight = 26f;

            return rowGo.transform;
        }

        private TopControlButton CreateCategoryToggle(
            Transform parent,
            string objName,
            string shortTitle,
            ConfigEntry<bool> entry,
            float width,
            int index)
        {
            return CreateTopControlButton(
                parent,
                objName,
                width,
                getLabel: () => entry.Value ? $"{shortTitle}: ON" : $"{shortTitle}: OFF",
                isActive: () => entry.Value,
                tooltip: $"Master toggle for temporary {shortTitle} pins on the map.",
                onActivate: () => ToggleConfigBool(entry),
                zone: 1,
                index: index);
        }

        private TopControlButton CreateTopControlButton(
            Transform parent,
            string objName,
            float width,
            Func<string> getLabel,
            Func<bool> isActive,
            string tooltip,
            Action onActivate,
            int zone,
            int index)
        {
            var go = new GameObject(objName, typeof(RectTransform));
            go.transform.SetParent(parent, worldPositionStays: false);

            LayoutElement le = go.AddComponent<LayoutElement>();
            le.minWidth = width;
            le.preferredWidth = width;
            le.minHeight = 24f;
            le.preferredHeight = 24f;

            Image bg = go.AddComponent<Image>();
            bg.sprite = _roundedSprite;
            bg.type = Image.Type.Sliced;
            bg.color = Color.white;
            bg.raycastTarget = true;

            Button btn = go.AddComponent<Button>();
            btn.targetGraphic = bg;
            btn.transition = Selectable.Transition.ColorTint;
            btn.navigation = new Navigation { mode = Navigation.Mode.None };

            Text label = UiComponents.CreateShadowedText(
                go.transform, "Label", _font, 11, BodyTextColor, TextAnchor.MiddleCenter, FontStyle.Bold);
            RectTransform labelRect = label.rectTransform;
            labelRect.anchorMin = Vector2.zero;
            labelRect.anchorMax = Vector2.one;
            labelRect.offsetMin = new Vector2(4f, 0f);
            labelRect.offsetMax = new Vector2(-4f, 0f);

            var focusGo = new GameObject("FocusGoldFrame", typeof(RectTransform));
            focusGo.transform.SetParent(go.transform, worldPositionStays: false);
            RectTransform focusRect = focusGo.GetComponent<RectTransform>();
            focusRect.anchorMin = Vector2.zero;
            focusRect.anchorMax = Vector2.one;
            focusRect.offsetMin = new Vector2(-2f, -2f);
            focusRect.offsetMax = new Vector2(2f, 2f);

            Image focusImg = focusGo.AddComponent<Image>();
            focusImg.sprite = _frameSprite;
            focusImg.type = Image.Type.Sliced;
            focusImg.color = FocusGoldColor;
            focusImg.raycastTarget = false;
            focusImg.enabled = false;

            var ctrl = new TopControlButton
            {
                Button = btn,
                Background = bg,
                FocusFrame = focusImg,
                Label = label,
                Activate = onActivate,
                IsActive = isActive,
                GetLabelText = getLabel,
                Tooltip = tooltip
            };

            btn.onClick.AddListener(() =>
            {
                _focusZone = zone;
                _focusedTopIndex = index;
                onActivate();
                RefreshAllFocusVisuals();
            });

            EventTrigger trigger = go.AddComponent<EventTrigger>();
            var enterEntry = new EventTrigger.Entry { eventID = EventTriggerType.PointerEnter };
            enterEntry.callback.AddListener(_ =>
            {
                _focusZone = zone;
                _focusedTopIndex = index;
                RefreshAllFocusVisuals();
            });
            trigger.triggers.Add(enterEntry);

            return ctrl;
        }

        private void OnTabActivated()
        {
            _discovery.EnsureCatalogEntriesForDiscovered();
            RefreshTopControlVisuals();
            RebuildGrid();

            if (_allSlots.Count == 0)
            {
                _focusZone = 0;
                _focusedTopIndex = 0;
            }
            else if (_focusZone == 2)
            {
                _focusedSlotIndex = Mathf.Clamp(_focusedSlotIndex, 0, _allSlots.Count - 1);
            }

            RefreshAllFocusVisuals();
        }

        private void OnTabDeactivated()
        {
            // Keep filter mode and scroll position ready for next open.
        }

        private string[] GetPromptPairs(bool gamepadActive)
        {
            if (gamepadActive)
            {
                return new[]
                {
                    "D-Pad / LS", "Move",
                    "A", "Toggle",
                    "X", "Toggle Group",
                    "LT / RT", "Jump Group"
                };
            }

            return new[]
            {
                "Arrows / Click", "Select & Toggle",
                "Enter", "Toggle",
                "PgUp / PgDn", "Jump Group"
            };
        }

        private bool HandleCommand(string cmd)
        {
            switch (cmd)
            {
                case "Left":
                    MoveHorizontal(-1);
                    return true;
                case "Right":
                    MoveHorizontal(1);
                    return true;
                case "Up":
                    MoveVertical(-1);
                    return true;
                case "Down":
                    MoveVertical(1);
                    return true;
                case "Confirm":
                    ActivateFocusedItem();
                    return true;
                case "AltX":
                    if (_focusZone == 2 && _allSlots.Count > 0)
                    {
                        _focusedSlotIndex = Mathf.Clamp(_focusedSlotIndex, 0, _allSlots.Count - 1);
                        ToggleWholeSection(_allSlots[_focusedSlotIndex].Section);
                        return true;
                    }
                    return false;
                case "PrevSection":
                    JumpSection(-1);
                    return true;
                case "NextSection":
                    JumpSection(1);
                    return true;
                default:
                    return false;
            }
        }

        private void MoveHorizontal(int delta)
        {
            if (_focusZone == 0)
            {
                _focusedTopIndex = Mathf.Clamp(_focusedTopIndex + delta, 0, _topRow1.Count - 1);
                RefreshAllFocusVisuals();
                return;
            }

            if (_focusZone == 1)
            {
                _focusedTopIndex = Mathf.Clamp(_focusedTopIndex + delta, 0, _topRow2.Count - 1);
                RefreshAllFocusVisuals();
                return;
            }

            if (_allSlots.Count == 0) return;
            _focusedSlotIndex = Mathf.Clamp(_focusedSlotIndex + delta, 0, _allSlots.Count - 1);
            RefreshAllFocusVisuals();
            ScrollSlotIntoView(_allSlots[_focusedSlotIndex]);
        }

        private void MoveVertical(int delta)
        {
            if (_focusZone == 0)
            {
                if (delta > 0)
                {
                    _focusZone = 1;
                    _focusedTopIndex = Mathf.Clamp(_focusedTopIndex, 0, _topRow2.Count - 1);
                    RefreshAllFocusVisuals();
                }
                return;
            }

            if (_focusZone == 1)
            {
                if (delta < 0)
                {
                    _focusZone = 0;
                    _focusedTopIndex = Mathf.Clamp(_focusedTopIndex, 0, _topRow1.Count - 1);
                    RefreshAllFocusVisuals();
                }
                else if (delta > 0 && _allSlots.Count > 0)
                {
                    _focusZone = 2;
                    _focusedSlotIndex = Mathf.Clamp(_focusedSlotIndex, 0, _allSlots.Count - 1);
                    RefreshAllFocusVisuals();
                    ScrollSlotIntoView(_allSlots[_focusedSlotIndex]);
                }
                return;
            }

            // Inside grid (zone 2)
            if (_allSlots.Count == 0)
            {
                _focusZone = 1;
                _focusedTopIndex = 0;
                RefreshAllFocusVisuals();
                return;
            }

            _focusedSlotIndex = Mathf.Clamp(_focusedSlotIndex, 0, _allSlots.Count - 1);
            GridSlot cur = _allSlots[_focusedSlotIndex];
            GridSection sec = cur.Section;
            int col = cur.LocalIndex % Columns;
            int targetLocal = cur.LocalIndex + (delta * Columns);

            if (targetLocal >= 0 && targetLocal < sec.Slots.Count)
            {
                _focusedSlotIndex = _allSlots.IndexOf(sec.Slots[targetLocal]);
                RefreshAllFocusVisuals();
                ScrollSlotIntoView(_allSlots[_focusedSlotIndex]);
                return;
            }

            int curRow = cur.LocalIndex / Columns;
            int lastRow = (sec.Slots.Count - 1) / Columns;
            if (delta > 0 && curRow < lastRow)
            {
                _focusedSlotIndex = _allSlots.IndexOf(sec.Slots[sec.Slots.Count - 1]);
                RefreshAllFocusVisuals();
                ScrollSlotIntoView(_allSlots[_focusedSlotIndex]);
                return;
            }

            int nextSecIdx = cur.SectionIndex + (delta > 0 ? 1 : -1);
            if (nextSecIdx < 0)
            {
                // Step cleanly up into Top Row 2 (sub-category toggles)
                _focusZone = 1;
                _focusedTopIndex = Mathf.Clamp(col, 0, _topRow2.Count - 1);
                RefreshAllFocusVisuals();
                return;
            }

            if (nextSecIdx >= _sections.Count)
            {
                return;
            }

            GridSection nextSec = _sections[nextSecIdx];
            GridSlot targetSlot = delta > 0
                ? nextSec.Slots[Mathf.Min(col, nextSec.Slots.Count - 1)]
                : nextSec.Slots[Mathf.Min((((nextSec.Slots.Count - 1) / Columns) * Columns) + col, nextSec.Slots.Count - 1)];

            _focusedSlotIndex = _allSlots.IndexOf(targetSlot);
            RefreshAllFocusVisuals();
            ScrollSlotIntoView(targetSlot);
        }

        private void ActivateFocusedItem()
        {
            if (_focusZone == 0 && _topRow1.Count > 0)
            {
                int idx = Mathf.Clamp(_focusedTopIndex, 0, _topRow1.Count - 1);
                _topRow1[idx].Activate();
                RefreshAllFocusVisuals();
                return;
            }

            if (_focusZone == 1 && _topRow2.Count > 0)
            {
                int idx = Mathf.Clamp(_focusedTopIndex, 0, _topRow2.Count - 1);
                _topRow2[idx].Activate();
                RefreshAllFocusVisuals();
                return;
            }

            if (_focusZone == 2 && _allSlots.Count > 0)
            {
                _focusedSlotIndex = Mathf.Clamp(_focusedSlotIndex, 0, _allSlots.Count - 1);
                ToggleSlot(_allSlots[_focusedSlotIndex]);
            }
        }

        private void JumpSection(int secDelta)
        {
            if (_sections.Count <= 1 || _allSlots.Count == 0) return;
            _focusZone = 2;
            _focusedSlotIndex = Mathf.Clamp(_focusedSlotIndex, 0, _allSlots.Count - 1);
            GridSlot cur = _allSlots[_focusedSlotIndex];
            int nextSecIdx = Mathf.Clamp(cur.SectionIndex + secDelta, 0, _sections.Count - 1);
            if (nextSecIdx != cur.SectionIndex)
            {
                _focusedSlotIndex = _allSlots.IndexOf(_sections[nextSecIdx].Slots[0]);
                RefreshAllFocusVisuals();
                ScrollSlotIntoView(_allSlots[_focusedSlotIndex]);
            }
        }

        private void SetViewFilter(ViewFilter filter)
        {
            if (_viewFilter == filter)
            {
                return;
            }

            _viewFilter = filter;
            RefreshTopControlVisuals();
            RebuildGrid();
            _logger.Debug($"[Menu] RavenLocate view filter -> {_viewFilter}");
        }

        private void ToggleConfigBool(ConfigEntry<bool> entry)
        {
            entry.Value = !entry.Value;
            RefreshTopControlVisuals();
            UpdateDetailFooter();
        }

        private void ToggleSlot(GridSlot slot)
        {
            bool next = !_config.IsItemSelected(slot.Entry.Key);
            _config.SetItemSelected(slot.Entry.Key, next, saveImmediately: true);
            RefreshSlotVisual(slot, isFocused: _focusZone == 2 && _allSlots[_focusedSlotIndex] == slot);
            UpdateDetailFooter();
        }

        private void ToggleWholeSection(GridSection section)
        {
            bool anyUnselected = false;
            var keys = new List<string>(section.Slots.Count);
            for (int i = 0; i < section.Slots.Count; i++)
            {
                string key = section.Slots[i].Entry.Key;
                keys.Add(key);
                if (!_config.IsItemSelected(key))
                {
                    anyUnselected = true;
                }
            }

            _config.SetBatchSelections(keys, anyUnselected);
            for (int i = 0; i < section.Slots.Count; i++)
            {
                GridSlot s = section.Slots[i];
                RefreshSlotVisual(s, isFocused: _focusZone == 2 && _allSlots[_focusedSlotIndex] == s);
            }
            UpdateDetailFooter();
        }

        private void RebuildGrid()
        {
            if (_scrollContent == null) return;

            for (int i = _scrollContent.childCount - 1; i >= 0; i--)
            {
                UnityEngine.Object.Destroy(_scrollContent.GetChild(i).gameObject);
            }

            _sections.Clear();
            _allSlots.Clear();

            bool requireDiscovery = _config.RequirePreviousDiscovery.Value;
            Player? localPlayer = Player.m_localPlayer;

            var byCategory = new Dictionary<LocateCategory, List<LocateCatalogEntry>>();
            foreach (LocateCatalogEntry entry in _discovery.GetCatalogEntries())
            {
                if (!MatchesViewFilter(entry.Category))
                {
                    continue;
                }

                if (!_config.TrackSeagullsByDefault.Value &&
                    (entry.Key.Equals("Seagal", StringComparison.OrdinalIgnoreCase) ||
                     entry.Key.Equals("Seagull", StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                if (requireDiscovery)
                {
                    string? sharedMat = LocateClassifier.ResolveSharedItemName(entry.IconItemPrefab);
                    if (!_discovery.HasDiscovered(entry.Key, localPlayer, sharedMat))
                    {
                        continue;
                    }
                }

                if (!byCategory.TryGetValue(entry.Category, out List<LocateCatalogEntry>? list))
                {
                    list = new List<LocateCatalogEntry>();
                    byCategory[entry.Category] = list;
                }
                list.Add(entry);
            }

            for (int c = 0; c < OrderedCategories.Length; c++)
            {
                LocateCategory cat = OrderedCategories[c];
                if (!byCategory.TryGetValue(cat, out List<LocateCatalogEntry>? entries) || entries.Count == 0)
                {
                    continue;
                }

                entries.Sort((a, b) => string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase));

                var section = new GridSection
                {
                    Category = cat,
                    Title = GetCategoryDisplayName(cat)
                };
                int sectionIdx = _sections.Count;
                _sections.Add(section);

                BuildSectionUi(section, sectionIdx, entries);
            }

            if (_allSlots.Count == 0)
            {
                Text empty = UiComponents.CreateShadowedText(
                    _scrollContent, "EmptyState", _font, 14, MutedTextColor, TextAnchor.MiddleCenter);
                empty.text = requireDiscovery
                    ? "No locations or resources discovered in this view yet. Mine, pick, or approach them in explored areas to unlock."
                    : "Explore the world to populate nearby POIs and resources.";
                LayoutElement le = empty.gameObject.AddComponent<LayoutElement>();
                le.minHeight = 90f;
            }
            else
            {
                _focusedSlotIndex = Mathf.Clamp(_focusedSlotIndex, 0, _allSlots.Count - 1);
            }

            RefreshAllFocusVisuals();
        }

        private bool MatchesViewFilter(LocateCategory category)
        {
            return _viewFilter switch
            {
                ViewFilter.Dungeons => category == LocateCategory.Dungeon,
                ViewFilter.OtherLocations => category != LocateCategory.Dungeon,
                _ => true
            };
        }

        private void BuildSectionUi(GridSection section, int sectionIdx, List<LocateCatalogEntry> entries)
        {
            var sectionGo = new GameObject($"Category_{section.Category}", typeof(RectTransform));
            sectionGo.transform.SetParent(_scrollContent, worldPositionStays: false);

            VerticalLayoutGroup vLayout = sectionGo.AddComponent<VerticalLayoutGroup>();
            vLayout.spacing = 6f;
            vLayout.childControlWidth = true;
            vLayout.childControlHeight = true;
            vLayout.childForceExpandWidth = true;
            vLayout.childForceExpandHeight = false;

            var headerGo = new GameObject("Header", typeof(RectTransform));
            headerGo.transform.SetParent(sectionGo.transform, worldPositionStays: false);

            Image hBg = headerGo.AddComponent<Image>();
            hBg.sprite = _roundedSprite;
            hBg.type = Image.Type.Sliced;
            hBg.color = SectionHeaderBg;

            HorizontalLayoutGroup hLayout = headerGo.AddComponent<HorizontalLayoutGroup>();
            hLayout.padding = new RectOffset(10, 8, 3, 3);
            hLayout.spacing = 6f;
            hLayout.childAlignment = TextAnchor.MiddleLeft;
            hLayout.childControlWidth = true;
            hLayout.childControlHeight = true;
            hLayout.childForceExpandWidth = false;
            hLayout.childForceExpandHeight = false;

            LayoutElement hLe = headerGo.AddComponent<LayoutElement>();
            hLe.minHeight = 26f;
            hLe.preferredHeight = 26f;

            Text headerText = UiComponents.CreateShadowedText(
                headerGo.transform, "Title", _font, 13, FocusGoldColor, TextAnchor.MiddleLeft, FontStyle.Bold);
            headerText.text = $"{section.Title} ({entries.Count})";
            LayoutElement titleLe = headerText.gameObject.AddComponent<LayoutElement>();
            titleLe.flexibleWidth = 1f;

            UiComponents.CreateActionButton(
                headerGo.transform, "ToggleSectionBtn", _font, "All / None", 11, 74f, 20f, _roundedSprite,
                new Color(0.24f, 0.20f, 0.14f, 1f), new Color(0.36f, 0.28f, 0.18f, 1f),
                BtnPressed, Color.gray, BodyTextColor,
                () => ToggleWholeSection(section));

            var gridGo = new GameObject("InventoryGrid", typeof(RectTransform));
            gridGo.transform.SetParent(sectionGo.transform, worldPositionStays: false);

            GridLayoutGroup grid = gridGo.AddComponent<GridLayoutGroup>();
            grid.cellSize = new Vector2(SlotSize, SlotSize);
            grid.spacing = new Vector2(SlotSpacing, SlotSpacing);
            grid.padding = new RectOffset(6, 6, 4, 4);
            grid.constraint = GridLayoutGroup.Constraint.FixedColumnCount;
            grid.constraintCount = Columns;
            grid.childAlignment = TextAnchor.UpperLeft;

            for (int i = 0; i < entries.Count; i++)
            {
                GridSlot slot = CreateInventorySlot(gridGo.transform, section, sectionIdx, i, entries[i]);
                section.Slots.Add(slot);
                _allSlots.Add(slot);
            }
        }

        private GridSlot CreateInventorySlot(
            Transform parent,
            GridSection section,
            int sectionIdx,
            int localIdx,
            LocateCatalogEntry entry)
        {
            var slotGo = new GameObject($"Slot_{entry.Key}", typeof(RectTransform));
            slotGo.transform.SetParent(parent, worldPositionStays: false);

            Image slotBg = slotGo.AddComponent<Image>();
            slotBg.sprite = _roundedSprite;
            slotBg.type = Image.Type.Sliced;
            slotBg.color = SlotBgColor;

            Outline subtleEdge = slotGo.AddComponent<Outline>();
            subtleEdge.effectColor = SlotBorderUnselected;
            subtleEdge.effectDistance = new Vector2(1f, -1f);

            // Native icon leaving room at the bottom for the compact name strip
            var iconGo = new GameObject("Icon", typeof(RectTransform));
            iconGo.transform.SetParent(slotGo.transform, worldPositionStays: false);
            RectTransform iconRect = iconGo.GetComponent<RectTransform>();
            iconRect.anchorMin = Vector2.zero;
            iconRect.anchorMax = Vector2.one;
            iconRect.offsetMin = new Vector2(10f, 19f);
            iconRect.offsetMax = new Vector2(-10f, -6f);

            Image iconImg = iconGo.AddComponent<Image>();
            iconImg.sprite = LocateClassifier.ResolvePinSprite(
                Minimap.instance, null, entry.IconItemPrefab, entry.FallbackPinType);
            iconImg.preserveAspect = true;
            iconImg.raycastTarget = false;

            // Compact name strip along the bottom edge of the slot
            var nameStripGo = new GameObject("NameStrip", typeof(RectTransform));
            nameStripGo.transform.SetParent(slotGo.transform, worldPositionStays: false);
            RectTransform stripRect = nameStripGo.GetComponent<RectTransform>();
            stripRect.anchorMin = new Vector2(0f, 0f);
            stripRect.anchorMax = new Vector2(1f, 0f);
            stripRect.pivot = new Vector2(0.5f, 0f);
            stripRect.offsetMin = new Vector2(2f, 2f);
            stripRect.offsetMax = new Vector2(-2f, 18f);

            Image stripBg = nameStripGo.AddComponent<Image>();
            stripBg.color = NameStripBg;
            stripBg.raycastTarget = false;

            Text nameText = UiComponents.CreateShadowedText(
                nameStripGo.transform, "Name", _font, 9, BodyTextColor, TextAnchor.MiddleCenter, FontStyle.Normal,
                HorizontalWrapMode.Overflow);
            nameText.text = Truncate(entry.DisplayName, 11);
            RectTransform nameRect = nameText.rectTransform;
            nameRect.anchorMin = Vector2.zero;
            nameRect.anchorMax = Vector2.one;
            nameRect.offsetMin = new Vector2(2f, 0f);
            nameRect.offsetMax = new Vector2(-2f, 0f);

            // Red tracked border
            var redFrameGo = new GameObject("TrackedRedBox", typeof(RectTransform));
            redFrameGo.transform.SetParent(slotGo.transform, worldPositionStays: false);
            RectTransform redRect = redFrameGo.GetComponent<RectTransform>();
            redRect.anchorMin = Vector2.zero;
            redRect.anchorMax = Vector2.one;
            redRect.offsetMin = new Vector2(1f, 1f);
            redRect.offsetMax = new Vector2(-1f, -1f);

            Image redImg = redFrameGo.AddComponent<Image>();
            redImg.sprite = _frameSprite;
            redImg.type = Image.Type.Sliced;
            redImg.color = TrackedRedBoxColor;
            redImg.raycastTarget = false;

            // Gold focus cursor
            var goldFrameGo = new GameObject("FocusGoldCursor", typeof(RectTransform));
            goldFrameGo.transform.SetParent(slotGo.transform, worldPositionStays: false);
            RectTransform goldRect = goldFrameGo.GetComponent<RectTransform>();
            goldRect.anchorMin = Vector2.zero;
            goldRect.anchorMax = Vector2.one;
            goldRect.offsetMin = new Vector2(-3f, -3f);
            goldRect.offsetMax = new Vector2(3f, 3f);

            Image goldImg = goldFrameGo.AddComponent<Image>();
            goldImg.sprite = _frameSprite;
            goldImg.type = Image.Type.Sliced;
            goldImg.color = FocusGoldColor;
            goldImg.raycastTarget = false;

            var slot = new GridSlot
            {
                Entry = entry,
                Section = section,
                SectionIndex = sectionIdx,
                LocalIndex = localIdx,
                Rect = slotGo.GetComponent<RectTransform>(),
                IconImage = iconImg,
                TrackedRedFrame = redImg,
                FocusGoldFrame = goldImg
            };

            Button button = slotGo.AddComponent<Button>();
            button.targetGraphic = slotBg;
            button.transition = Selectable.Transition.ColorTint;
            button.navigation = new Navigation { mode = Navigation.Mode.None };

            ColorBlock cb = button.colors;
            cb.normalColor = Color.white;
            cb.highlightedColor = new Color(1.25f, 1.20f, 1.10f, 1f);
            cb.pressedColor = new Color(0.85f, 0.85f, 0.85f, 1f);
            cb.selectedColor = cb.highlightedColor;
            button.colors = cb;

            button.onClick.AddListener(() =>
            {
                int idx = _allSlots.IndexOf(slot);
                if (idx >= 0)
                {
                    _focusZone = 2;
                    _focusedSlotIndex = idx;
                }
                ToggleSlot(slot);
                RefreshAllFocusVisuals();
            });

            EventTrigger trigger = slotGo.AddComponent<EventTrigger>();
            var enterEntry = new EventTrigger.Entry { eventID = EventTriggerType.PointerEnter };
            enterEntry.callback.AddListener(_ =>
            {
                int idx = _allSlots.IndexOf(slot);
                if (idx >= 0)
                {
                    _focusZone = 2;
                    _focusedSlotIndex = idx;
                    RefreshAllFocusVisuals();
                }
            });
            trigger.triggers.Add(enterEntry);

            RefreshSlotVisual(slot, isFocused: false);
            return slot;
        }

        private void RefreshTopControlVisuals()
        {
            UpdateTopRowVisuals(_topRow1, zone: 0);
            UpdateTopRowVisuals(_topRow2, zone: 1);
        }

        private void UpdateTopRowVisuals(List<TopControlButton> row, int zone)
        {
            for (int i = 0; i < row.Count; i++)
            {
                TopControlButton ctrl = row[i];
                bool active = ctrl.IsActive();
                bool focused = _focusZone == zone && _focusedTopIndex == i;

                ctrl.Label.text = ctrl.GetLabelText();
                ctrl.Label.color = active ? FocusGoldColor : MutedTextColor;
                ctrl.FocusFrame.enabled = focused;

                ColorBlock cb = ctrl.Button.colors;
                cb.normalColor = active ? BtnOnNormal : BtnOffNormal;
                cb.highlightedColor = active ? BtnOnHighlight : BtnOffHighlight;
                cb.pressedColor = BtnPressed;
                cb.selectedColor = cb.highlightedColor;
                ctrl.Button.colors = cb;
            }
        }

        private void RefreshAllFocusVisuals()
        {
            RefreshTopControlVisuals();

            for (int i = 0; i < _allSlots.Count; i++)
            {
                bool isFocused = _focusZone == 2 && i == _focusedSlotIndex;
                RefreshSlotVisual(_allSlots[i], isFocused);
            }

            UpdateDetailFooter();
        }

        private void RefreshSlotVisual(GridSlot slot, bool isFocused)
        {
            bool tracked = _config.IsItemSelected(slot.Entry.Key);
            slot.TrackedRedFrame.enabled = tracked;
            slot.FocusGoldFrame.enabled = isFocused;
            slot.IconImage.color = tracked
                ? Color.white
                : (isFocused ? new Color(0.88f, 0.88f, 0.88f, 0.95f) : new Color(0.56f, 0.56f, 0.56f, 0.82f));
        }

        private void UpdateDetailFooter()
        {
            if (_detailLabel == null) return;

            if (_focusZone == 0 && _topRow1.Count > 0)
            {
                TopControlButton ctrl = _topRow1[Mathf.Clamp(_focusedTopIndex, 0, _topRow1.Count - 1)];
                _detailLabel.text = ctrl.Tooltip;
                _detailLabel.color = BodyTextColor;
                return;
            }

            if (_focusZone == 1 && _topRow2.Count > 0)
            {
                TopControlButton ctrl = _topRow2[Mathf.Clamp(_focusedTopIndex, 0, _topRow2.Count - 1)];
                _detailLabel.text = ctrl.Tooltip;
                _detailLabel.color = BodyTextColor;
                return;
            }

            if (_allSlots.Count == 0)
            {
                _detailLabel.text = "No discovered POIs or resources in this view yet.";
                _detailLabel.color = MutedTextColor;
                return;
            }

            GridSlot slot = _allSlots[Mathf.Clamp(_focusedSlotIndex, 0, _allSlots.Count - 1)];
            bool tracked = _config.IsItemSelected(slot.Entry.Key);
            string state = tracked ? "TRACKED" : "OFF";
            string biomePart = slot.Entry.PrimaryBiome != Heightmap.Biome.None
                ? $" ({slot.Entry.PrimaryBiome})"
                : string.Empty;

            _detailLabel.text = $"{slot.Entry.DisplayName}{biomePart}  —  {slot.Section.Title}  [{state}]";
            _detailLabel.color = tracked ? new Color(1f, 0.55f, 0.50f, 1f) : BodyTextColor;
        }

        private void ScrollSlotIntoView(GridSlot slot)
        {
            if (_scrollRect == null || _scrollContent == null || _scrollRect.viewport == null)
            {
                return;
            }

            Canvas.ForceUpdateCanvases();
            float contentHeight = _scrollContent.rect.height;
            float viewportHeight = _scrollRect.viewport.rect.height;
            if (contentHeight <= viewportHeight + 1f)
            {
                return;
            }

            Vector3 localInContent = _scrollContent.InverseTransformPoint(slot.Rect.position);
            float distFromTop = -localInContent.y;
            float targetScrollY = Mathf.Clamp(distFromTop - (viewportHeight * 0.5f), 0f, contentHeight - viewportHeight);
            float normalized = 1f - (targetScrollY / (contentHeight - viewportHeight));
            _scrollRect.verticalNormalizedPosition = Mathf.Clamp01(normalized);
        }

        private static string GetCategoryDisplayName(LocateCategory category)
        {
            return category switch
            {
                LocateCategory.Dungeon => "Dungeons",
                LocateCategory.Resource => "Resources & Nodes",
                LocateCategory.RuinOrCamp => "Ruins & Camps",
                LocateCategory.StoneOrAltar => "Stones & Altars",
                LocateCategory.Landmark => "Landmarks & POIs",
                _ => "Other"
            };
        }

        private static string Truncate(string text, int maxChars)
        {
            if (text.Length <= maxChars) return text;
            return text.Substring(0, maxChars - 1) + "…";
        }

        private static Texture2D CreateHollowFrameTexture(int size, int thickness)
        {
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, mipChain: false)
            {
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Point
            };

            var pixels = new Color32[size * size];
            var solid = new Color32(255, 255, 255, 255);
            var clear = new Color32(0, 0, 0, 0);

            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    bool edge = x < thickness || x >= size - thickness || y < thickness || y >= size - thickness;
                    pixels[y * size + x] = edge ? solid : clear;
                }
            }

            tex.SetPixels32(pixels);
            tex.Apply(updateMipmaps: false, makeNoLongerReadable: false);
            return tex;
        }

        public void Dispose()
        {
            if (_disposed) return;

            MyrkForgeMenu.UnregisterTab(TabId);

            if (_roundedSprite != null) UnityEngine.Object.Destroy(_roundedSprite);
            if (_roundedTex != null) UnityEngine.Object.Destroy(_roundedTex);
            if (_frameSprite != null) UnityEngine.Object.Destroy(_frameSprite);
            if (_frameTex != null) UnityEngine.Object.Destroy(_frameTex);

            _disposed = true;
        }
    }
}
