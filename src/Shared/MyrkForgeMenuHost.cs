using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace ValheimModShared
{
    /// <summary>
    /// Static facade compiled into each MyrkForge mod. Finds or creates the single shared
    /// "MyrkForge_PauseMenuHost" GameObject so multiple independent mod DLLs share one
    /// Pause Menu button and tabbed controller-friendly modal with zero extra runtime DLLs.
    /// </summary>
    public static class MyrkForgeMenu
    {
        public const string HostObjectName = "MyrkForge_PauseMenuHost";
        private const string HostComponentTypeName = "MyrkForgeMenuHost";

        public static void RegisterTab(
            string tabId,
            string tabTitle,
            int sortOrder,
            Action<Transform> buildContent,
            Action onActivated,
            Action onDeactivated,
            Func<string, bool> handleCommand,
            Func<bool, string[]> getPromptPairs)
        {
            Component host = GetOrCreateHostComponent();
            MethodInfo? registerMethod = host.GetType().GetMethod(
                "RegisterTabRemote",
                BindingFlags.Public | BindingFlags.Instance);

            registerMethod?.Invoke(host, new object[]
            {
                tabId,
                tabTitle,
                sortOrder,
                buildContent,
                onActivated,
                onDeactivated,
                handleCommand,
                getPromptPairs
            });
        }

        public static void UnregisterTab(string tabId)
        {
            GameObject? hostObj = GameObject.Find(HostObjectName);
            if (hostObj == null)
            {
                return;
            }

            Component? host = hostObj.GetComponent(HostComponentTypeName);
            if (host == null)
            {
                return;
            }

            MethodInfo? unregisterMethod = host.GetType().GetMethod(
                "UnregisterTabRemote",
                BindingFlags.Public | BindingFlags.Instance);

            unregisterMethod?.Invoke(host, new object[] { tabId });
        }

        public static void RefreshActivePrompts()
        {
            GameObject? hostObj = GameObject.Find(HostObjectName);
            Component? host = hostObj != null ? hostObj.GetComponent(HostComponentTypeName) : null;
            MethodInfo? method = host?.GetType().GetMethod("RefreshPromptsRemote", BindingFlags.Public | BindingFlags.Instance);
            method?.Invoke(host, null);
        }

        private static Component GetOrCreateHostComponent()
        {
            GameObject? existingObj = GameObject.Find(HostObjectName);
            if (existingObj != null)
            {
                Component? existingComp = existingObj.GetComponent(HostComponentTypeName);
                if (existingComp != null)
                {
                    return existingComp;
                }

                return existingObj.AddComponent<MyrkForgeMenuHost>();
            }

            var hostObj = new GameObject(HostObjectName);
            UnityEngine.Object.DontDestroyOnLoad(hostObj);
            return hostObj.AddComponent<MyrkForgeMenuHost>();
        }
    }

    /// <summary>
    /// Singleton scene host created by whichever MyrkForge mod registers first.
    /// Owns the single "MyrkForge" Pause Menu button, tab bar, modal backdrop,
    /// controller/KBM navigation dispatch, and Harmony Pause Menu input isolation.
    /// </summary>
    public sealed class MyrkForgeMenuHost : MonoBehaviour
    {
        private const string PauseButtonName = "MyrkForge_PauseMenuButton";
        private const string SharedHarmonyId = "com.myrkforge.valheim.shared.pausemenu";

        private sealed class TabEntry
        {
            public string TabId = string.Empty;
            public string Title = string.Empty;
            public int SortOrder;
            public Action<Transform> BuildContent = null!;
            public Action OnActivated = null!;
            public Action OnDeactivated = null!;
            public Func<string, bool> HandleCommand = null!;
            public Func<bool, string[]> GetPromptPairs = null!;

            public GameObject? ContentRoot;
            public Button? TabButton;
            public Image? TabBg;
            public Text? TabText;
            public bool ContentBuilt;
        }

        private static readonly Color PanelBgColor = new Color(0.08f, 0.07f, 0.06f, 0.96f);
        private static readonly Color PanelBorderColor = new Color(0.62f, 0.49f, 0.24f, 0.92f);
        private static readonly Color TabActiveColor = new Color(0.36f, 0.27f, 0.14f, 1f);
        private static readonly Color TabInactiveColor = new Color(0.15f, 0.13f, 0.11f, 0.95f);
        private static readonly Color GoldTextColor = new Color(0.95f, 0.80f, 0.38f, 1f);
        private static readonly Color BodyTextColor = new Color(0.93f, 0.91f, 0.86f, 1f);

        private static MyrkForgeMenuHost? _instance;
        private static Harmony? _sharedHarmony;
        private static FieldInfo? _menuDialogField;
        private static bool _menuFieldProbed;

        private readonly List<TabEntry> _tabs = new List<TabEntry>();

        private Canvas? _canvas;
        private GameObject? _modalRoot;
        private Transform? _tabBarRoot;
        private Transform? _contentHost;
        private PromptGuideBar? _promptBar;
        private Texture2D? _roundedTex;
        private Sprite? _roundedSprite;
        private Font? _font;

        private GameObject? _injectedPauseButton;
        private GameObject? _hiddenMenuDialog;
        private MenuEntriesWatcher? _menuWatcher;
        private bool _navRebuildPending;
        private bool _navRestoreFocusPending;
        private static string _lastLoggedNavChain = string.Empty;
        private int _activeTabIndex = -1;
        private bool _isOpen;
        private int _openedFrame = -1;
        private int _closedFrame = -1;
        private bool _lastGamepadActive;

        // Analog stick / D-pad hold repeat state
        private string? _heldDir;
        private float _nextRepeatTime;

        public bool IsModalOpen => _isOpen;
        private bool ShouldBlockUnderlyingMenu => _isOpen || Time.frameCount == _closedFrame;

        private void Awake()
        {
            if (_instance != null && !ReferenceEquals(_instance, this))
            {
                Destroy(this);
                return;
            }

            _instance = this;
            ApplySharedHarmonyPatches();
            enabled = false; // Zero Update() overhead until the MyrkForge modal is actually open.
        }

        private void Update()
        {
            if (!_isOpen)
            {
                enabled = false;
                return;
            }

            if (!Menu.IsVisible())
            {
                CloseModal();
                return;
            }

            // Skip input on the exact frame the button opened the modal so the A press doesn't double-toggle tile #0.
            if (Time.frameCount <= _openedFrame)
            {
                return;
            }

            bool gamepadActive = ZInput.instance != null && ZInput.IsGamepadActive();
            if (gamepadActive != _lastGamepadActive)
            {
                _lastGamepadActive = gamepadActive;
                RebuildPromptBar();
            }

            // Close modal cleanly back to Pause Menu
            if (ZInput.GetKeyDown(KeyCode.Escape) || ZInput.GetButtonDown("JoyButtonB"))
            {
                CloseModal();
                return;
            }

            // Tab switching with LB / RB (when multiple MyrkForge tabs exist)
            if (_tabs.Count > 1)
            {
                if (ZInput.GetButtonDown("JoyLBumper") || ZInput.GetButtonDown("JoyTabLeft") || ZInput.GetKeyDown(KeyCode.Q))
                {
                    SelectTab((_activeTabIndex - 1 + _tabs.Count) % _tabs.Count);
                    return;
                }

                if (ZInput.GetButtonDown("JoyRBumper") || ZInput.GetButtonDown("JoyTabRight") || ZInput.GetKeyDown(KeyCode.E))
                {
                    SelectTab((_activeTabIndex + 1) % _tabs.Count);
                    return;
                }
            }

            if (_activeTabIndex < 0 || _activeTabIndex >= _tabs.Count)
            {
                return;
            }

            TabEntry activeTab = _tabs[_activeTabIndex];

            // Directional navigation (D-Pad + Left Stick + Arrow keys with hold-to-repeat)
            string? dirCmd = PollDirectionalInput();
            if (dirCmd != null)
            {
                activeTab.HandleCommand(dirCmd);
                return;
            }

            // Confirm / Toggle (A / Enter / Space)
            if (ZInput.GetButtonDown("JoyButtonA") || ZInput.GetKeyDown(KeyCode.Return) || ZInput.GetKeyDown(KeyCode.Space))
            {
                activeTab.HandleCommand("Confirm");
                return;
            }

            // Secondary action (X — e.g. toggle whole biome section)
            if (ZInput.GetButtonDown("JoyButtonX"))
            {
                activeTab.HandleCommand("AltX");
                return;
            }

            // Tertiary action (Y)
            if (ZInput.GetButtonDown("JoyButtonY"))
            {
                activeTab.HandleCommand("AltY");
                return;
            }

            // Section jump (LT / RT or PageUp / PageDown)
            if (ZInput.GetButtonDown("JoyLTrigger") || ZInput.GetKeyDown(KeyCode.PageUp))
            {
                activeTab.HandleCommand("PrevSection");
                return;
            }

            if (ZInput.GetButtonDown("JoyRTrigger") || ZInput.GetKeyDown(KeyCode.PageDown))
            {
                activeTab.HandleCommand("NextSection");
            }
        }

        public void RegisterTabRemote(
            string tabId,
            string tabTitle,
            int sortOrder,
            Action<Transform> buildContent,
            Action onActivated,
            Action onDeactivated,
            Func<string, bool> handleCommand,
            Func<bool, string[]> getPromptPairs)
        {
            if (string.IsNullOrWhiteSpace(tabId))
            {
                return;
            }

            int existingIdx = _tabs.FindIndex(t => string.Equals(t.TabId, tabId, StringComparison.OrdinalIgnoreCase));
            if (existingIdx >= 0)
            {
                CleanupTabVisuals(_tabs[existingIdx]);
                _tabs.RemoveAt(existingIdx);
            }

            _tabs.Add(new TabEntry
            {
                TabId = tabId,
                Title = string.IsNullOrWhiteSpace(tabTitle) ? tabId : tabTitle,
                SortOrder = sortOrder,
                BuildContent = buildContent,
                OnActivated = onActivated,
                OnDeactivated = onDeactivated,
                HandleCommand = handleCommand,
                GetPromptPairs = getPromptPairs
            });
            Debug.Log($"[MyrkForgeMenuHost] Registered tab '{tabId}' ('{tabTitle}'). Total tabs={_tabs.Count}");

            _tabs.Sort((a, b) =>
            {
                int cmp = a.SortOrder.CompareTo(b.SortOrder);
                return cmp != 0 ? cmp : string.Compare(a.Title, b.Title, StringComparison.OrdinalIgnoreCase);
            });

            if (_modalRoot != null)
            {
                RebuildTabBar();
                if (_isOpen)
                {
                    SelectTab(Mathf.Clamp(_activeTabIndex < 0 ? 0 : _activeTabIndex, 0, _tabs.Count - 1));
                }
            }
        }

        public void UnregisterTabRemote(string tabId)
        {
            int idx = _tabs.FindIndex(t => string.Equals(t.TabId, tabId, StringComparison.OrdinalIgnoreCase));
            if (idx < 0)
            {
                return;
            }

            if (idx == _activeTabIndex)
            {
                _tabs[idx].OnDeactivated?.Invoke();
                _activeTabIndex = -1;
            }

            CleanupTabVisuals(_tabs[idx]);
            _tabs.RemoveAt(idx);

            if (_tabs.Count == 0)
            {
                CloseModal();
                if (_injectedPauseButton != null)
                {
                    Destroy(_injectedPauseButton);
                    _injectedPauseButton = null;
                }
                return;
            }

            if (_modalRoot != null)
            {
                RebuildTabBar();
                if (_isOpen)
                {
                    SelectTab(Mathf.Clamp(_activeTabIndex < 0 ? 0 : _activeTabIndex, 0, _tabs.Count - 1));
                }
            }
        }

        public void RefreshPromptsRemote()
        {
            if (_isOpen)
            {
                RebuildPromptBar();
            }
        }

        private string? PollDirectionalInput()
        {
            bool upDown = ZInput.GetButtonDown("JoyDPadUp") || ZInput.GetKeyDown(KeyCode.UpArrow);
            bool downDown = ZInput.GetButtonDown("JoyDPadDown") || ZInput.GetKeyDown(KeyCode.DownArrow);
            bool leftDown = ZInput.GetButtonDown("JoyDPadLeft") || ZInput.GetKeyDown(KeyCode.LeftArrow);
            bool rightDown = ZInput.GetButtonDown("JoyDPadRight") || ZInput.GetKeyDown(KeyCode.RightArrow);

            if (upDown) return StartHold("Up");
            if (downDown) return StartHold("Down");
            if (leftDown) return StartHold("Left");
            if (rightDown) return StartHold("Right");

            string? currentHeld = null;
            if (ZInput.GetButton("JoyDPadUp")) currentHeld = "Up";
            else if (ZInput.GetButton("JoyDPadDown")) currentHeld = "Down";
            else if (ZInput.GetButton("JoyDPadLeft")) currentHeld = "Left";
            else if (ZInput.GetButton("JoyDPadRight")) currentHeld = "Right";
            else if (ZInput.instance != null && ZInput.IsGamepadActive())
            {
                float sx = ZInput.GetJoyLeftStickX();
                float sy = ZInput.GetJoyLeftStickY();
                if (Mathf.Abs(sx) > 0.6f || Mathf.Abs(sy) > 0.6f)
                {
                    if (Mathf.Abs(sx) > Mathf.Abs(sy))
                    {
                        currentHeld = sx > 0f ? "Right" : "Left";
                    }
                    else
                    {
                        // Valheim's GetJoyLeftStickY is typically inverted (-1 = up, +1 = down) on standard XInput/SDL pads.
                        currentHeld = sy < 0f ? "Up" : "Down";
                    }
                }
            }

            if (currentHeld == null)
            {
                _heldDir = null;
                return null;
            }

            float now = Time.unscaledTime;
            if (!string.Equals(currentHeld, _heldDir, StringComparison.Ordinal))
            {
                _heldDir = currentHeld;
                _nextRepeatTime = now + 0.30f;
                return currentHeld;
            }

            if (now >= _nextRepeatTime)
            {
                _nextRepeatTime = now + 0.11f;
                return currentHeld;
            }

            return null;
        }

        private void ScheduleHostNavRebuild(bool restoreGamepadFocus)
        {
            _navRestoreFocusPending |= restoreGamepadFocus;
            if (_navRebuildPending || !gameObject.activeInHierarchy)
            {
                return;
            }

            _navRebuildPending = true;
            StartCoroutine(RebuildNavNextFrame());
        }

        private IEnumerator RebuildNavNextFrame()
        {
            yield return null;
            _navRebuildPending = false;
            bool restoreFocus = _navRestoreFocusPending;
            _navRestoreFocusPending = false;

            if (_isOpen || _injectedPauseButton == null || !Menu.IsVisible())
            {
                yield break;
            }

            Transform? listParent = _injectedPauseButton.transform.parent;
            RebuildPauseMenuNavigation(listParent);
            if (restoreFocus)
            {
                EnsureGamepadSelectionInMenu(listParent);
            }
        }

        private void AttachMenuWatcher(Transform listParent)
        {
            MenuEntriesWatcher watcher = listParent.GetComponent<MenuEntriesWatcher>()
                ?? listParent.gameObject.AddComponent<MenuEntriesWatcher>();
            watcher.Bind(ScheduleHostNavRebuild);
            _menuWatcher = watcher;

            // Hook Continue's Unity ISelectHandler so returning from Settings or Mod Configs
            // ("Activating default element Continue") triggers a 1-frame deferred nav rebuild with zero polling.
            for (int i = 0; i < listParent.childCount; i++)
            {
                Transform child = listParent.GetChild(i);
                if (child.name.IndexOf("Continue", StringComparison.OrdinalIgnoreCase) >= 0 &&
                    child.GetComponent<Button>() != null)
                {
                    PauseSelectionWatcher selWatcher = child.GetComponent<PauseSelectionWatcher>()
                        ?? child.gameObject.AddComponent<PauseSelectionWatcher>();
                    selWatcher.Bind(() =>
                    {
                        if (!_isOpen && Menu.IsVisible())
                        {
                            ScheduleHostNavRebuild(restoreGamepadFocus: false);
                        }
                    });
                    break;
                }
            }
        }

        private sealed class PauseSelectionWatcher : MonoBehaviour, ISelectHandler
        {
            private Action? _onSelected;

            public void Bind(Action onSelected) => _onSelected = onSelected;

            public void OnSelect(BaseEventData eventData) => _onSelected?.Invoke();
        }

        private sealed class MenuEntriesWatcher : MonoBehaviour
        {
            private Action<bool>? _onSchedule;

            public void Bind(Action<bool> onSchedule) => _onSchedule = onSchedule;

            private void OnEnable() => _onSchedule?.Invoke(true);
            private void OnTransformChildrenChanged() => _onSchedule?.Invoke(false);
            private void OnRectTransformDimensionsChange() => _onSchedule?.Invoke(false);
        }

        private string StartHold(string dir)
        {
            _heldDir = dir;
            _nextRepeatTime = Time.unscaledTime + 0.32f;
            return dir;
        }

        private void EnsurePauseMenuButton(Menu menu)
        {
            if (_tabs.Count == 0 || menu == null)
            {
                return;
            }

            if (_injectedPauseButton != null)
            {
                if (!_injectedPauseButton.activeSelf)
                {
                    _injectedPauseButton.SetActive(true);
                }
                AttachMenuWatcher(_injectedPauseButton.transform.parent);
                RebuildPauseMenuNavigation(_injectedPauseButton.transform.parent);
                return;
            }

            if (!TryFindPauseMenuTemplate(menu, out Button? template, out Button? continueBtn) || template == null)
            {
                LogPauseMenuButtons(menu, "Could not locate MenuEntries Pause Menu buttons");
                return;
            }

            Transform listParent = template.transform.parent;
            Transform? existing = listParent.Find(PauseButtonName);
            if (existing != null)
            {
                _injectedPauseButton = existing.gameObject;
                _injectedPauseButton.SetActive(true);
                AttachMenuWatcher(listParent);
                RebuildPauseMenuNavigation(listParent);
                return;
            }

            GameObject btnObj = Instantiate(template.gameObject, listParent);
            btnObj.name = PauseButtonName;
            btnObj.SetActive(true);

            // Place directly below the template button (Settings, or Continue if Settings wasn't found).
            int insertIdx = template.transform.GetSiblingIndex() + 1;
            btnObj.transform.SetSiblingIndex(insertIdx);

            // Strip any UIGamePad hotkey hint cloned from Settings so pressing another pad button won't misfire it.
            Component[] allComps = btnObj.GetComponentsInChildren<Component>(includeInactive: true);
            for (int i = 0; i < allComps.Length; i++)
            {
                if (allComps[i] != null &&
                    string.Equals(allComps[i].GetType().Name, "UIGamePad", StringComparison.OrdinalIgnoreCase))
                {
                    Destroy(allComps[i]);
                }
            }

            SetAnyButtonLabel(btnObj, "MyrkForge");

            Button btn = btnObj.GetComponent<Button>();
            btn.onClick = new Button.ButtonClickedEvent();
            btn.onClick.AddListener(OpenModal);

            LayoutGroup? layoutGroup = listParent.GetComponent<LayoutGroup>();
            if (layoutGroup != null)
            {
                if (listParent is RectTransform parentRt)
                {
                    LayoutRebuilder.ForceRebuildLayoutImmediate(parentRt);
                }
            }
            else
            {
                Transform dialog = GetMenuDialog(menu) ?? listParent;
                PositionButtonWithoutLayoutGroup(
                    dialog,
                    listParent,
                    template.GetComponent<RectTransform>(),
                    btnObj.GetComponent<RectTransform>(),
                    continueBtn?.GetComponent<RectTransform>());
            }

            _injectedPauseButton = btnObj;
            AttachMenuWatcher(listParent);
            RebuildPauseMenuNavigation(listParent);
            ScheduleHostNavRebuild(restoreGamepadFocus: false);

            RectTransform? newRt = btnObj.GetComponent<RectTransform>();
            UnityEngine.Debug.Log(
                $"[MyrkForgeMenuHost] Injected 'MyrkForge' under '{GetHierarchyPath(listParent)}' " +
                $"| template='{template.gameObject.name}' | layout={(layoutGroup != null ? layoutGroup.GetType().Name : "None")} " +
                $"| activeSelf={btnObj.activeSelf} " +
                $"| pos={(newRt != null ? newRt.anchoredPosition.ToString() : "n/a")} " +
                $"| size={(newRt != null ? newRt.rect.size.ToString() : "n/a")}");
        }

        private static bool TryFindPauseMenuTemplate(Menu menu, out Button? template, out Button? continueBtn)
        {
            template = null;
            continueBtn = null;

            // 1. Direct lookup on Valheim's Pause Menu button list (works even while MenuRoot is inactive in Menu.Start).
            Transform? entries = menu.transform.Find("MenuRoot/Menu/MenuEntries");
            if (entries != null && TryPickTemplateFromContainer(entries, out template, out continueBtn))
            {
                return true;
            }

            // 2. Fallback: find a 'Continue' button whose parent also holds 'Settings', 'Logout', or 'Exit'.
            Button[] allButtons = menu.GetComponentsInChildren<Button>(includeInactive: true);
            for (int i = 0; i < allButtons.Length; i++)
            {
                Button b = allButtons[i];
                if (b == null || b.gameObject.name == PauseButtonName) continue;
                if (b.gameObject.name.IndexOf("Continue", StringComparison.OrdinalIgnoreCase) < 0) continue;

                Transform parent = b.transform.parent;
                if (parent != null && HasPauseMenuSiblings(parent) &&
                    TryPickTemplateFromContainer(parent, out template, out continueBtn))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool HasPauseMenuSiblings(Transform parent)
        {
            for (int i = 0; i < parent.childCount; i++)
            {
                Transform child = parent.GetChild(i);
                if (child.GetComponent<Button>() == null) continue;
                string name = child.name;
                if (name.IndexOf("Settings", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    name.IndexOf("Logout", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    name.IndexOf("Exit", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return true;
                }
            }
            return false;
        }

        private static bool TryPickTemplateFromContainer(Transform container, out Button? template, out Button? continueBtn)
        {
            template = null;
            continueBtn = null;

            for (int i = 0; i < container.childCount; i++)
            {
                Transform child = container.GetChild(i);
                if (child.name == PauseButtonName) continue;
                Button? b = child.GetComponent<Button>();
                if (b == null) continue;

                if (child.name.IndexOf("Settings", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    template ??= b;
                }
                else if (child.name.IndexOf("Continue", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    continueBtn ??= b;
                }
            }

            template ??= continueBtn;
            return template != null;
        }

        private void OpenModal()
        {
            if (_tabs.Count == 0)
            {
                return;
            }

            EnsureModalBuilt();
            if (_modalRoot == null || _canvas == null)
            {
                return;
            }

            Menu? activeMenu = FindActiveMenu();
            int menuMaxOrder = GetHighestCanvasOrder(activeMenu, out int menuSortingLayerId);
            _canvas.overrideSorting = true;
            _canvas.sortingLayerID = menuSortingLayerId;
            _canvas.sortingOrder = Mathf.Max(5000, menuMaxOrder + 500);

            // Hide MenuRoot/Menu (m_menuDialog) while our modal is open—just like Valheim's Settings panel—
            // so Pause Menu buttons never draw over our modal and UIGroupHandler stops snapping focus to Continue.
            HidePauseMenuDialog(activeMenu);

            UnityEngine.Debug.Log(
                $"[MyrkForgeMenuHost] Modal opened | MenuMaxOrder={menuMaxOrder} | ModalOrder={_canvas.sortingOrder} | DialogHidden={(_hiddenMenuDialog != null ? _hiddenMenuDialog.name : "none")}");

            _lastGamepadActive = ZInput.instance != null && ZInput.IsGamepadActive();
            _openedFrame = Time.frameCount;
            _heldDir = null;

            if (EventSystem.current != null)
            {
                EventSystem.current.SetSelectedGameObject(null);
            }

            _modalRoot.SetActive(true);
            _isOpen = true;
            enabled = true;

            int targetIdx = _activeTabIndex >= 0 && _activeTabIndex < _tabs.Count ? _activeTabIndex : 0;
            SelectTab(targetIdx);
        }

        private void HidePauseMenuDialog(Menu? activeMenu)
        {
            if (_hiddenMenuDialog != null)
            {
                return;
            }

            Transform? dialog = GetMenuDialog(activeMenu)
                ?? _injectedPauseButton?.transform.parent?.parent;

            if (dialog == null || activeMenu == null)
            {
                return;
            }

            // Never hide Menu itself or MenuRoot (Menu.IsVisible() relies on MenuRoot staying active).
            if (dialog == activeMenu.transform ||
                string.Equals(dialog.name, "MenuRoot", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            if (dialog.gameObject.activeSelf)
            {
                _hiddenMenuDialog = dialog.gameObject;
                _hiddenMenuDialog.SetActive(false);
            }
        }

        private static int GetHighestCanvasOrder(Menu? menu, out int sortingLayerId)
        {
            int highest = 0;
            sortingLayerId = 0;
            if (menu == null)
            {
                return highest;
            }

            Canvas[] parentCanvases = menu.GetComponentsInParent<Canvas>(includeInactive: true);
            for (int i = 0; i < parentCanvases.Length; i++)
            {
                Canvas c = parentCanvases[i];
                if (c != null && c.sortingOrder >= highest)
                {
                    highest = c.sortingOrder;
                    sortingLayerId = c.sortingLayerID;
                }
            }

            Canvas[] childCanvases = menu.GetComponentsInChildren<Canvas>(includeInactive: true);
            for (int i = 0; i < childCanvases.Length; i++)
            {
                Canvas c = childCanvases[i];
                if (c != null && c.sortingOrder >= highest)
                {
                    highest = c.sortingOrder;
                    sortingLayerId = c.sortingLayerID;
                }
            }

            return highest;
        }

        private void CloseModal()
        {
            if (!_isOpen)
            {
                return;
            }

            if (_activeTabIndex >= 0 && _activeTabIndex < _tabs.Count)
            {
                _tabs[_activeTabIndex].OnDeactivated?.Invoke();
            }

            if (_modalRoot != null && _modalRoot.activeSelf)
            {
                _modalRoot.SetActive(false);
            }

            RestorePauseMenuDialog();

            _isOpen = false;
            enabled = false;
            _closedFrame = Time.frameCount;
            _heldDir = null;

            if (_injectedPauseButton != null)
            {
                ScheduleHostNavRebuild(restoreGamepadFocus: false);

                if (EventSystem.current != null)
                {
                    EventSystem.current.SetSelectedGameObject(_injectedPauseButton);
                }
            }
        }

        private void RestorePauseMenuDialog()
        {
            if (_hiddenMenuDialog != null)
            {
                _hiddenMenuDialog.SetActive(true);
                _hiddenMenuDialog = null;
            }
        }

        private void SelectTab(int index)
        {
            if (index < 0 || index >= _tabs.Count || _contentHost == null)
            {
                return;
            }

            if (_activeTabIndex >= 0 && _activeTabIndex < _tabs.Count && _activeTabIndex != index)
            {
                TabEntry prev = _tabs[_activeTabIndex];
                prev.OnDeactivated?.Invoke();
                if (prev.ContentRoot != null)
                {
                    prev.ContentRoot.SetActive(false);
                }
            }

            _activeTabIndex = index;
            TabEntry current = _tabs[index];

            if (!current.ContentBuilt)
            {
                var tabContentGo = new GameObject($"TabContent_{current.TabId}", typeof(RectTransform));
                tabContentGo.transform.SetParent(_contentHost, worldPositionStays: false);
                RectTransform rt = tabContentGo.GetComponent<RectTransform>();
                rt.anchorMin = Vector2.zero;
                rt.anchorMax = Vector2.one;
                rt.offsetMin = Vector2.zero;
                rt.offsetMax = Vector2.zero;

                current.ContentRoot = tabContentGo;
                current.ContentBuilt = true;
                current.BuildContent(tabContentGo.transform);
            }

            if (current.ContentRoot != null)
            {
                current.ContentRoot.SetActive(true);
            }

            UpdateTabVisuals();
            current.OnActivated?.Invoke();
            RebuildPromptBar();
        }

        private void EnsureModalBuilt()
        {
            if (_canvas != null)
            {
                return;
            }

            _font = UiComponents.ResolveUiFont(out _);
            _roundedTex = UiComponents.CreateRoundedRectTexture(32, 6);
            _roundedSprite = UiComponents.CreateSlicedSprite(_roundedTex, 6f);

            _canvas = UiComponents.CreateOverlayCanvas("MyrkForge_SharedMenuCanvas", sortingOrder: 5000, interactive: true);
            _canvas.overrideSorting = true;

            _modalRoot = new GameObject("ModalBackdrop", typeof(RectTransform));
            _modalRoot.transform.SetParent(_canvas.transform, worldPositionStays: false);
            RectTransform backdropRect = _modalRoot.GetComponent<RectTransform>();
            backdropRect.anchorMin = Vector2.zero;
            backdropRect.anchorMax = Vector2.one;
            backdropRect.offsetMin = Vector2.zero;
            backdropRect.offsetMax = Vector2.zero;

            Image dim = _modalRoot.AddComponent<Image>();
            dim.color = new Color(0f, 0f, 0f, 0.78f);
            dim.raycastTarget = true;

            // Main modal window
            var panelGo = new GameObject("Panel", typeof(RectTransform));
            panelGo.transform.SetParent(_modalRoot.transform, worldPositionStays: false);
            RectTransform panelRect = panelGo.GetComponent<RectTransform>();
            panelRect.anchorMin = new Vector2(0.5f, 0.5f);
            panelRect.anchorMax = new Vector2(0.5f, 0.5f);
            panelRect.pivot = new Vector2(0.5f, 0.5f);
            panelRect.sizeDelta = new Vector2(720f, 560f);

            Image panelBg = panelGo.AddComponent<Image>();
            panelBg.sprite = _roundedSprite;
            panelBg.type = Image.Type.Sliced;
            panelBg.color = PanelBgColor;

            Outline border = panelGo.AddComponent<Outline>();
            border.effectColor = PanelBorderColor;
            border.effectDistance = new Vector2(2f, -2f);

            VerticalLayoutGroup panelLayout = panelGo.AddComponent<VerticalLayoutGroup>();
            panelLayout.padding = new RectOffset(16, 16, 12, 12);
            panelLayout.spacing = 8f;
            panelLayout.childControlWidth = true;
            panelLayout.childControlHeight = true;
            panelLayout.childForceExpandWidth = true;
            panelLayout.childForceExpandHeight = false;

            // Header bar (Title + Close button)
            var headerGo = new GameObject("Header", typeof(RectTransform));
            headerGo.transform.SetParent(panelGo.transform, worldPositionStays: false);
            HorizontalLayoutGroup headerLayout = headerGo.AddComponent<HorizontalLayoutGroup>();
            headerLayout.spacing = 8f;
            headerLayout.childAlignment = TextAnchor.MiddleLeft;
            headerLayout.childControlWidth = true;
            headerLayout.childControlHeight = true;
            headerLayout.childForceExpandWidth = false;
            headerLayout.childForceExpandHeight = false;

            LayoutElement headerLe = headerGo.AddComponent<LayoutElement>();
            headerLe.minHeight = 32f;
            headerLe.preferredHeight = 32f;

            Text brandTitle = UiComponents.CreateShadowedText(
                headerGo.transform, "BrandTitle", _font, 19, GoldTextColor, TextAnchor.MiddleLeft, FontStyle.Bold);
            brandTitle.text = "MyrkForge";
            LayoutElement titleLe = brandTitle.gameObject.AddComponent<LayoutElement>();
            titleLe.flexibleWidth = 1f;

            UiComponents.CreateActionButton(
                headerGo.transform, "CloseBtn", _font, "Close", 13, 76f, 28f, _roundedSprite,
                new Color(0.28f, 0.20f, 0.14f, 1f), new Color(0.42f, 0.30f, 0.20f, 1f),
                new Color(0.20f, 0.14f, 0.10f, 1f), Color.gray, BodyTextColor,
                CloseModal);

            // Tab bar
            var tabBarGo = new GameObject("TabBar", typeof(RectTransform));
            tabBarGo.transform.SetParent(panelGo.transform, worldPositionStays: false);
            HorizontalLayoutGroup tabLayout = tabBarGo.AddComponent<HorizontalLayoutGroup>();
            tabLayout.spacing = 6f;
            tabLayout.childAlignment = TextAnchor.MiddleLeft;
            tabLayout.childControlWidth = true;
            tabLayout.childControlHeight = true;
            tabLayout.childForceExpandWidth = false;
            tabLayout.childForceExpandHeight = false;

            LayoutElement tabBarLe = tabBarGo.AddComponent<LayoutElement>();
            tabBarLe.minHeight = 30f;
            tabBarLe.preferredHeight = 30f;
            _tabBarRoot = tabBarGo.transform;

            // Active tab content container
            var contentGo = new GameObject("TabContentHost", typeof(RectTransform));
            contentGo.transform.SetParent(panelGo.transform, worldPositionStays: false);
            LayoutElement contentLe = contentGo.AddComponent<LayoutElement>();
            contentLe.flexibleHeight = 1f;
            contentLe.minHeight = 420f;
            _contentHost = contentGo.transform;

            // Bottom controller/KBM prompt guide bar
            _promptBar = new PromptGuideBar(_modalRoot.transform, "PromptGuideBar", _font, _roundedSprite, bottomOffsetPixels: 18f);

            RebuildTabBar();
            _modalRoot.SetActive(false);
        }

        private void RebuildTabBar()
        {
            if (_tabBarRoot == null)
            {
                return;
            }

            for (int i = _tabBarRoot.childCount - 1; i >= 0; i--)
            {
                Destroy(_tabBarRoot.GetChild(i).gameObject);
            }

            for (int i = 0; i < _tabs.Count; i++)
            {
                int capturedIndex = i;
                TabEntry tab = _tabs[i];

                Button btn = UiComponents.CreateActionButton(
                    _tabBarRoot,
                    $"Tab_{tab.TabId}",
                    _font,
                    tab.Title,
                    13,
                    126f,
                    28f,
                    _roundedSprite,
                    TabInactiveColor,
                    new Color(0.28f, 0.22f, 0.15f, 1f),
                    TabActiveColor,
                    Color.gray,
                    BodyTextColor,
                    () => SelectTab(capturedIndex));

                tab.TabButton = btn;
                tab.TabBg = btn.GetComponent<Image>();
                tab.TabText = btn.GetComponentInChildren<Text>();
            }

            UpdateTabVisuals();
        }

        private void UpdateTabVisuals()
        {
            for (int i = 0; i < _tabs.Count; i++)
            {
                TabEntry tab = _tabs[i];
                bool active = i == _activeTabIndex;
                if (tab.TabButton != null)
                {
                    ColorBlock cb = tab.TabButton.colors;
                    cb.normalColor = active ? TabActiveColor : TabInactiveColor;
                    tab.TabButton.colors = cb;
                }
                if (tab.TabText != null)
                {
                    tab.TabText.color = active ? GoldTextColor : BodyTextColor;
                }
            }
        }

        private void RebuildPromptBar()
        {
            if (_promptBar == null)
            {
                return;
            }

            var entries = new List<PromptGuideEntry>();

            if (_tabs.Count > 1)
            {
                entries.Add(new PromptGuideEntry(_lastGamepadActive ? "LB / RB" : "Q / E", "Switch Tab"));
            }

            if (_activeTabIndex >= 0 && _activeTabIndex < _tabs.Count)
            {
                string[]? tabPairs = _tabs[_activeTabIndex].GetPromptPairs?.Invoke(_lastGamepadActive);
                if (tabPairs != null)
                {
                    for (int i = 0; i + 1 < tabPairs.Length; i += 2)
                    {
                        entries.Add(new PromptGuideEntry(tabPairs[i], tabPairs[i + 1]));
                    }
                }
            }

            entries.Add(new PromptGuideEntry(_lastGamepadActive ? "B" : "Esc", "Back"));
            _promptBar.SetEntries(entries);
            _promptBar.SetVisible(true);
        }

        private static void CleanupTabVisuals(TabEntry tab)
        {
            if (tab.ContentRoot != null)
            {
                Destroy(tab.ContentRoot);
                tab.ContentRoot = null;
            }
            tab.ContentBuilt = false;
        }

        private static Transform? GetMenuDialog(Menu? menu)
        {
            if (menu == null) return null;
            if (!_menuFieldProbed)
            {
                _menuFieldProbed = true;
                _menuDialogField = AccessTools.Field(typeof(Menu), "m_menuDialog");
            }

            if (_menuDialogField?.GetValue(menu) is Transform t)
            {
                return t;
            }

            return menu.transform.Find("MenuDialog");
        }

        private static void PositionButtonWithoutLayoutGroup(
            Transform dialog,
            Transform listParent,
            RectTransform? templateRect,
            RectTransform? newRect,
            RectTransform? continueRect)
        {
            if (templateRect == null || newRect == null) return;

            // Measure real vertical step between active sibling buttons rather than guessing sizeDelta.
            float step = MeasureSiblingStepY(listParent, templateRect, continueRect);
            float insertY = templateRect.anchoredPosition.y - step;

            newRect.anchorMin = templateRect.anchorMin;
            newRect.anchorMax = templateRect.anchorMax;
            newRect.pivot = templateRect.pivot;
            newRect.sizeDelta = templateRect.sizeDelta;
            newRect.localScale = templateRect.localScale;
            newRect.anchoredPosition = new Vector2(templateRect.anchoredPosition.x, insertY);

            // Shift all buttons below the template down by one step so nothing overlaps Log Out / Quit.
            for (int i = 0; i < listParent.childCount; i++)
            {
                Transform child = listParent.GetChild(i);
                if (child == templateRect || child == newRect) continue;
                if (child.GetComponent<Button>() == null) continue;

                RectTransform? rt = child.GetComponent<RectTransform>();
                if (rt != null && rt.anchoredPosition.y < templateRect.anchoredPosition.y - 2f)
                {
                    rt.anchoredPosition = new Vector2(rt.anchoredPosition.x, rt.anchoredPosition.y - step);
                }
            }

            if (dialog is RectTransform dialogRect && dialog != listParent)
            {
                dialogRect.sizeDelta = new Vector2(dialogRect.sizeDelta.x, dialogRect.sizeDelta.y + step);
            }
        }

        private static float MeasureSiblingStepY(Transform listParent, RectTransform templateRect, RectTransform? continueRect)
        {
            var ys = new List<float>();
            for (int i = 0; i < listParent.childCount; i++)
            {
                Transform child = listParent.GetChild(i);
                if (!child.gameObject.activeInHierarchy || child.name == PauseButtonName) continue;
                if (child.GetComponent<Button>() == null) continue;
                if (child is RectTransform rt)
                {
                    ys.Add(rt.anchoredPosition.y);
                }
            }

            ys.Sort((a, b) => b.CompareTo(a)); // top to bottom (descending Y)
            for (int i = 0; i + 1 < ys.Count; i++)
            {
                float diff = ys[i] - ys[i + 1];
                if (diff > 10f && diff < 200f)
                {
                    return diff;
                }
            }

            if (continueRect != null)
            {
                float h = continueRect.rect.height;
                if (h > 8f) return h + 8f;
            }

            float fallbackH = templateRect.rect.height > 8f ? templateRect.rect.height : templateRect.sizeDelta.y;
            return fallbackH > 8f ? fallbackH + 8f : 42f;
        }

        private static void RebuildPauseMenuNavigation(Transform? listParent)
        {
            if (listParent == null)
            {
                return;
            }

            var activeButtons = new List<Button>(8);
            for (int i = 0; i < listParent.childCount; i++)
            {
                Transform child = listParent.GetChild(i);
                if (!child.gameObject.activeInHierarchy)
                {
                    continue;
                }

                Button? b = child.GetComponent<Button>();
                if (b != null && b.enabled && b.interactable)
                {
                    activeButtons.Add(b);
                }
            }

            if (activeButtons.Count < 2)
            {
                return;
            }

            var chainNames = new List<string>(activeButtons.Count);
            for (int i = 0; i < activeButtons.Count; i++)
            {
                Button cur = activeButtons[i];
                Button prev = activeButtons[(i - 1 + activeButtons.Count) % activeButtons.Count];
                Button next = activeButtons[(i + 1) % activeButtons.Count];

                Navigation nav = cur.navigation;
                nav.mode = Navigation.Mode.Explicit;
                nav.selectOnUp = prev;
                nav.selectOnDown = next;
                cur.navigation = nav;

                chainNames.Add(cur.gameObject.name);
            }

            string chain = string.Join(" -> ", chainNames);
            if (!string.Equals(chain, _lastLoggedNavChain, StringComparison.Ordinal))
            {
                _lastLoggedNavChain = chain;
                UnityEngine.Debug.Log($"[MyrkForgeMenuHost] MenuEntries nav chain: {chain}");
            }
        }

        private static void EnsureGamepadSelectionInMenu(Transform? listParent)
        {
            if (listParent == null || EventSystem.current == null)
            {
                return;
            }

            if (ZInput.instance == null || !ZInput.IsGamepadActive())
            {
                return;
            }

            GameObject? current = EventSystem.current.currentSelectedGameObject;
            if (current != null &&
                current.activeInHierarchy &&
                current.transform.IsChildOf(listParent))
            {
                Button? currentBtn = current.GetComponent<Button>();
                if (currentBtn != null && currentBtn.enabled && currentBtn.interactable)
                {
                    return;
                }
            }

            for (int i = 0; i < listParent.childCount; i++)
            {
                Transform child = listParent.GetChild(i);
                if (!child.gameObject.activeInHierarchy)
                {
                    continue;
                }

                Button? b = child.GetComponent<Button>();
                if (b != null && b.enabled && b.interactable)
                {
                    EventSystem.current.SetSelectedGameObject(b.gameObject);
                    return;
                }
            }
        }

        private static void SetAnyButtonLabel(GameObject btnObj, string text)
        {
            int updated = 0;
            Component[] components = btnObj.GetComponentsInChildren<Component>(includeInactive: true);
            for (int i = 0; i < components.Length; i++)
            {
                Component c = components[i];
                if (c == null) continue;

                if (c is Text uiText)
                {
                    uiText.text = text;
                    updated++;
                    continue;
                }

                PropertyInfo? textProp = c.GetType().GetProperty("text", BindingFlags.Public | BindingFlags.Instance);
                if (textProp != null && textProp.PropertyType == typeof(string) && textProp.CanWrite &&
                    c.GetType().Name.IndexOf("Text", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    textProp.SetValue(c, text);
                    updated++;
                }
            }

            if (updated == 0)
            {
                UnityEngine.Debug.LogWarning($"[MyrkForgeMenuHost] Could not find any Text/TMP component on '{btnObj.name}'.");
            }
        }

        private static void LogPauseMenuButtons(Menu menu, string reason)
        {
            Button[] all = menu.GetComponentsInChildren<Button>(includeInactive: true);
            var summary = new List<string>(all.Length);
            for (int i = 0; i < all.Length; i++)
            {
                Button b = all[i];
                if (b == null) continue;
                summary.Add($"{GetHierarchyPath(b.transform)}(active={b.gameObject.activeInHierarchy})");
            }
            UnityEngine.Debug.LogWarning($"[MyrkForgeMenuHost] {reason}. Buttons({all.Length}): {string.Join(" | ", summary)}");
        }

        private static string GetHierarchyPath(Transform t)
        {
            var parts = new List<string>();
            Transform? cur = t;
            int guard = 0;
            while (cur != null && guard++ < 8)
            {
                parts.Add(cur.name);
                cur = cur.parent;
            }
            parts.Reverse();
            return string.Join("/", parts);
        }

        private static Menu? FindActiveMenu()
        {
            PropertyInfo? instProp = AccessTools.Property(typeof(Menu), "instance");
            if (instProp?.GetValue(null) is Menu propMenu && propMenu != null)
            {
                return propMenu;
            }

            FieldInfo? instField = AccessTools.Field(typeof(Menu), "m_instance");
            if (instField?.GetValue(null) is Menu fieldMenu && fieldMenu != null)
            {
                return fieldMenu;
            }

            return UnityEngine.Object.FindFirstObjectByType<Menu>();
        }

        private static void ApplySharedHarmonyPatches()
        {
            if (_sharedHarmony != null)
            {
                return;
            }

            _sharedHarmony = new Harmony(SharedHarmonyId);

            MethodInfo? startMethod = AccessTools.Method(typeof(Menu), "Start", Type.EmptyTypes);
            MethodInfo? showMethod = AccessTools.Method(typeof(Menu), "Show", Type.EmptyTypes)
                ?? AccessTools.Method(typeof(Menu), "Show");
            MethodInfo? hideMethod = AccessTools.Method(typeof(Menu), "Hide", Type.EmptyTypes)
                ?? AccessTools.Method(typeof(Menu), "Hide");
            MethodInfo? updateMethod = AccessTools.Method(typeof(Menu), "Update", Type.EmptyTypes)
                ?? AccessTools.Method(typeof(Menu), "Update");

            Type? uiGroupHandlerType = AccessTools.TypeByName("UIGroupHandler");
            MethodInfo? setActiveMethod = uiGroupHandlerType != null
                ? AccessTools.Method(uiGroupHandlerType, "SetActive", new[] { typeof(bool) })
                : null;

            if (uiGroupHandlerType != null)
            {
                MethodInfo? groupUpdate = AccessTools.Method(uiGroupHandlerType, "Update", Type.EmptyTypes);
                if (groupUpdate != null)
                {
                    _sharedHarmony.Patch(
                        groupUpdate,
                        prefix: new HarmonyMethod(typeof(MyrkForgeMenuHost), nameof(OnUiGroupUpdatePrefix)));
                }
            }

            Debug.Log(
                $"[MyrkForgeMenuHost] Harmony probe | Menu.Start={(startMethod != null)} | Menu.Show={(showMethod != null)} " +
                $"| Menu.Hide={(hideMethod != null)} | Menu.Update={(updateMethod != null)} | UIGroupHandler.SetActive={(setActiveMethod != null)}");

            if (startMethod != null)
            {
                _sharedHarmony.Patch(startMethod, postfix: new HarmonyMethod(typeof(MyrkForgeMenuHost), nameof(OnMenuStartPostfix)));
            }

            if (showMethod != null)
            {
                _sharedHarmony.Patch(showMethod, postfix: new HarmonyMethod(typeof(MyrkForgeMenuHost), nameof(OnMenuShowPostfix)));
            }

            if (hideMethod != null)
            {
                _sharedHarmony.Patch(hideMethod, postfix: new HarmonyMethod(typeof(MyrkForgeMenuHost), nameof(OnMenuHidePostfix)));
            }

            if (updateMethod != null)
            {
                _sharedHarmony.Patch(updateMethod, prefix: new HarmonyMethod(typeof(MyrkForgeMenuHost), nameof(OnMenuUpdatePrefix)));
            }

            // Isolate Valheim's UIGamePad button handlers behind the Pause Menu while our modal is open.
            Type? uiGamePadType = AccessTools.TypeByName("UIGamePad");
            if (uiGamePadType != null)
            {
                MethodInfo? gpUpdate = AccessTools.Method(uiGamePadType, "Update");
                if (gpUpdate != null)
                {
                    _sharedHarmony.Patch(gpUpdate, prefix: new HarmonyMethod(typeof(MyrkForgeMenuHost), nameof(OnUiGamePadPrefix)));
                }
            }

            if (setActiveMethod != null)
            {
                _sharedHarmony.Patch(
                    setActiveMethod,
                    postfix: new HarmonyMethod(typeof(MyrkForgeMenuHost), nameof(OnUiGroupSetActivePostfix)));
            }
        }

        private static void OnMenuStartPostfix(Menu __instance)
        {
            _instance?.EnsurePauseMenuButton(__instance);
        }

        private static void OnMenuShowPostfix(Menu __instance)
        {
            _instance?.EnsurePauseMenuButton(__instance);
        }

        private static void OnUiGroupSetActivePostfix(MonoBehaviour __instance, bool __0)
        {
            if (!__0 || _instance == null || _instance._isOpen)
            {
                return;
            }

            if (_instance._injectedPauseButton == null)
            {
                Menu? menu = FindActiveMenu();
                if (menu != null)
                {
                    _instance.EnsurePauseMenuButton(menu);
                }
            }

            if (_instance._injectedPauseButton != null &&
                __instance != null &&
                _instance._injectedPauseButton.transform.IsChildOf(__instance.transform))
            {
                _instance.ScheduleHostNavRebuild(restoreGamepadFocus: true);
            }
        }

        private static void OnMenuHidePostfix()
        {
            _instance?.CloseModal();
        }

        private static bool OnMenuUpdatePrefix()
        {
            return _instance == null || !_instance.ShouldBlockUnderlyingMenu;
        }

        private static bool OnUiGamePadPrefix()
        {
            return _instance == null || !_instance.ShouldBlockUnderlyingMenu;
        }

        private static bool OnUiGroupUpdatePrefix()
        {
            return _instance == null || !_instance.ShouldBlockUnderlyingMenu;
        }

        private void OnDestroy()
        {
            RestorePauseMenuDialog();

            if (_canvas != null)
            {
                Destroy(_canvas.gameObject);
                _canvas = null;
            }

            if (_roundedSprite != null)
            {
                Destroy(_roundedSprite);
                _roundedSprite = null;
            }

            if (_roundedTex != null)
            {
                Destroy(_roundedTex);
                _roundedTex = null;
            }

            if (ReferenceEquals(_instance, this))
            {
                _sharedHarmony?.UnpatchSelf();
                _sharedHarmony = null;
                _instance = null;
            }
        }
    }
}
