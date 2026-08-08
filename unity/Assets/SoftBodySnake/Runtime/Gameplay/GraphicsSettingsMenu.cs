using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.UI;
using UnityEngine.Rendering;
using UnityEngine.Rendering.HighDefinition;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace SoftBodySnake.Gameplay
{
    /// <summary>
    /// Runtime graphics menu for the standalone player. HDRP performs the
    /// capability check; the unselected temporal upscaler is used only when the
    /// requested one is unavailable on the current device.
    /// </summary>
    [DefaultExecutionOrder(-1000)]
    public sealed class GraphicsSettingsMenu : MonoBehaviour
    {
        public const string DlssRuntimeVersion = "310.7.0";

        private const string WidthKey = "graphics.width";
        private const string HeightKey = "graphics.height";
        private const string LegacyRefreshKey = "graphics.refresh";
        private const string FullscreenKey = "graphics.fullscreen";
        private const string TechnologyKey = "graphics.upscaler";
        private const string PresetKey = "graphics.upscalerPreset";
        private const string ShowFpsKey = "graphics.showFps";

        private static readonly string[] TechnologyNames = { "DLSS", "FSR 2" };
        private static readonly string[] PresetNames =
        {
            "Quality",
            "Balanced",
            "Performance",
            "Ultra Performance"
        };

        private static readonly string[] FullscreenNames =
        {
            "Без рамки",
            "Полный экран",
            "Оконный"
        };

        private static readonly FullScreenMode[] FullscreenModes =
        {
            FullScreenMode.FullScreenWindow,
            FullScreenMode.ExclusiveFullScreen,
            FullScreenMode.Windowed
        };

        private enum UpscalerTechnology
        {
            Dlss,
            Fsr2
        }

        private enum UpscalerPreset
        {
            Quality,
            Balanced,
            Performance,
            UltraPerformance
        }

        private readonly struct DisplayResolution
        {
            public readonly int Width;
            public readonly int Height;

            public DisplayResolution(Resolution resolution)
            {
                Width = resolution.width;
                Height = resolution.height;
            }

            public string Label => $"{Width} x {Height}";
        }

        /// <summary>
        /// Small runtime-only dropdown made from ordinary Buttons. Unity's
        /// DefaultControls Dropdown template does not reliably instantiate its
        /// popup in a player when it was created without editor UI resources.
        /// This implementation keeps every option as a real raycastable Button.
        /// </summary>
        private sealed class RuntimeDropdown
        {
            private const float OptionHeight = 46f;
            private const int VisibleOptionCount = 6;
            private static RuntimeDropdown openDropdown;

            private readonly string controlName;
            private readonly GameObject root;
            private readonly Button headerButton;
            private readonly Text captionText;
            private readonly Text arrowText;
            private readonly GameObject listRoot;
            private readonly RectTransform listRect;
            private readonly RectTransform contentRect;
            private readonly List<string> options = new List<string>();
            private int selectedValue;

            public RuntimeDropdown(Transform parent, string name, float y)
            {
                controlName = name;
                root = new GameObject(name, typeof(RectTransform));
                root.transform.SetParent(parent, false);
                SetRect(root.GetComponent<RectTransform>(), new Vector2(0.5f, 1f), new Vector2(135f, y), new Vector2(400f, 52f));

                GameObject headerObject = DefaultControls.CreateButton(default);
                headerObject.name = "Header";
                headerObject.transform.SetParent(root.transform, false);
                Stretch(headerObject.GetComponent<RectTransform>());
                StyleSelectable(headerObject, new Color(0.09f, 0.14f, 0.17f, 1f));
                headerButton = headerObject.GetComponent<Button>();
                headerButton.navigation = new Navigation { mode = Navigation.Mode.None };
                headerButton.onClick.AddListener(ToggleList);

                captionText = headerObject.GetComponentInChildren<Text>();
                captionText.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
                captionText.fontSize = 20;
                captionText.alignment = TextAnchor.MiddleLeft;
                captionText.color = Color.white;
                captionText.raycastTarget = false;
                RectTransform captionRect = captionText.rectTransform;
                captionRect.anchorMin = Vector2.zero;
                captionRect.anchorMax = Vector2.one;
                captionRect.offsetMin = new Vector2(10f, 0f);
                captionRect.offsetMax = new Vector2(-48f, 0f);

                arrowText = CreateText(headerObject.transform, "▼", 18, TextAnchor.MiddleCenter, Vector2.zero, new Vector2(38f, 38f));
                RectTransform arrowRect = arrowText.rectTransform;
                arrowRect.anchorMin = new Vector2(1f, 0f);
                arrowRect.anchorMax = Vector2.one;
                arrowRect.pivot = new Vector2(1f, 0.5f);
                arrowRect.anchoredPosition = new Vector2(-7f, 0f);
                arrowRect.sizeDelta = new Vector2(38f, 0f);

                listRoot = new GameObject("Options", typeof(RectTransform), typeof(Image), typeof(ScrollRect));
                listRoot.transform.SetParent(root.transform, false);
                listRect = listRoot.GetComponent<RectTransform>();
                listRect.anchorMin = new Vector2(0f, 0f);
                listRect.anchorMax = new Vector2(1f, 0f);
                listRect.pivot = new Vector2(0.5f, 1f);
                listRect.anchoredPosition = new Vector2(0f, -2f);
                listRect.sizeDelta = new Vector2(0f, OptionHeight + 8f);
                Image listImage = listRoot.GetComponent<Image>();
                listImage.color = new Color(0.035f, 0.07f, 0.09f, 1f);
                listImage.raycastTarget = true;

                GameObject viewportObject = new GameObject("Viewport", typeof(RectTransform), typeof(RectMask2D));
                viewportObject.transform.SetParent(listRoot.transform, false);
                RectTransform viewportRect = viewportObject.GetComponent<RectTransform>();
                Stretch(viewportRect);
                viewportRect.offsetMin = new Vector2(4f, 4f);
                viewportRect.offsetMax = new Vector2(-4f, -4f);

                GameObject contentObject = new GameObject("Content", typeof(RectTransform));
                contentObject.transform.SetParent(viewportObject.transform, false);
                contentRect = contentObject.GetComponent<RectTransform>();
                contentRect.anchorMin = new Vector2(0f, 1f);
                contentRect.anchorMax = new Vector2(1f, 1f);
                contentRect.pivot = new Vector2(0.5f, 1f);
                contentRect.anchoredPosition = Vector2.zero;

                ScrollRect scroll = listRoot.GetComponent<ScrollRect>();
                scroll.viewport = viewportRect;
                scroll.content = contentRect;
                scroll.horizontal = false;
                scroll.vertical = true;
                scroll.movementType = ScrollRect.MovementType.Clamped;
                scroll.scrollSensitivity = 32f;

                listRoot.SetActive(false);
            }

            public int Value => selectedValue;
            public string SelectedLabel => options.Count == 0 ? string.Empty : options[selectedValue];

            public void ClearOptions()
            {
                CloseList();
                options.Clear();
                selectedValue = 0;
                captionText.text = string.Empty;
                for (int i = contentRect.childCount - 1; i >= 0; i--)
                    UnityEngine.Object.Destroy(contentRect.GetChild(i).gameObject);
            }

            public void AddOptions(IReadOnlyList<string> newOptions)
            {
                for (int i = 0; i < newOptions.Count; i++)
                    options.Add(newOptions[i]);
                RebuildOptionButtons();
                RefreshShownValue();
            }

            public void SetValueWithoutNotify(int value)
            {
                selectedValue = options.Count == 0 ? 0 : Mathf.Clamp(value, 0, options.Count - 1);
            }

            public void RefreshShownValue()
            {
                captionText.text = SelectedLabel;
            }

            public static void CloseOpenList()
            {
                if (openDropdown != null)
                    Debug.Log($"UI_DROPDOWN_DISMISSED control={openDropdown.controlName} reason=outside-click");
                openDropdown?.CloseList();
            }

            private void RebuildOptionButtons()
            {
                for (int i = contentRect.childCount - 1; i >= 0; i--)
                    UnityEngine.Object.Destroy(contentRect.GetChild(i).gameObject);

                float contentHeight = Mathf.Max(OptionHeight, options.Count * OptionHeight);
                contentRect.sizeDelta = new Vector2(0f, contentHeight);
                listRect.sizeDelta = new Vector2(
                    0f,
                    Mathf.Min(Mathf.Max(1, options.Count), VisibleOptionCount) * OptionHeight + 8f);

                for (int i = 0; i < options.Count; i++)
                {
                    int optionIndex = i;
                    Button option = CreateButton(contentRect, options[i], Vector2.zero, new Vector2(0f, OptionHeight - 2f));
                    option.gameObject.name = $"Option {i}: {options[i]}";
                    RectTransform optionRect = option.GetComponent<RectTransform>();
                    optionRect.anchorMin = new Vector2(0f, 1f);
                    optionRect.anchorMax = new Vector2(1f, 1f);
                    optionRect.pivot = new Vector2(0.5f, 1f);
                    optionRect.anchoredPosition = new Vector2(0f, -i * OptionHeight);
                    optionRect.sizeDelta = new Vector2(0f, OptionHeight - 2f);
                    option.GetComponentInChildren<Text>().alignment = TextAnchor.MiddleLeft;
                    option.onClick.AddListener(() => Select(optionIndex));
                }
            }

            private void ToggleList()
            {
                if (listRoot.activeSelf)
                {
                    CloseList();
                    return;
                }

                openDropdown?.CloseList();
                openDropdown = this;
                root.transform.SetAsLastSibling();
                listRoot.SetActive(true);
                arrowText.text = "▲";
                Debug.Log($"UI_DROPDOWN_OPEN control={controlName} options={options.Count}");
            }

            private void Select(int index)
            {
                selectedValue = Mathf.Clamp(index, 0, options.Count - 1);
                RefreshShownValue();
                Debug.Log($"UI_SELECTION_CHANGED control={controlName} index={selectedValue} value={SelectedLabel}");
                CloseList();
            }

            private void CloseList()
            {
                listRoot.SetActive(false);
                arrowText.text = "▼";
                if (openDropdown == this)
                    openDropdown = null;
            }
        }

        private static GraphicsSettingsMenu instance;

        private readonly List<DisplayResolution> resolutions = new List<DisplayResolution>();
        private GameObject mainMenuRoot;
        private GameObject settingsRoot;
        private GameObject launcherRoot;
        private GameObject returnToMainMenuButton;
        private RuntimeDropdown resolutionDropdown;
        private RuntimeDropdown fullscreenDropdown;
        private RuntimeDropdown technologyDropdown;
        private RuntimeDropdown presetDropdown;
        private Toggle showFpsToggle;
        private Text statusText;
        private Text fpsText;
        private bool lastDlssDetected;
        private bool lastFsr2Detected;
        private string lastLoggedUpscalerState;
        private bool settingsOpen;
        private bool gameStarted;
        private bool cursorWasVisible;
        private CursorLockMode cursorWasLocked;
        private float timeScaleBeforeMenu = 1f;
        private float fpsSampleTime;
        private int fpsSampleFrames;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            instance = null;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void Bootstrap()
        {
            if (instance != null)
                return;

            GameObject root = new GameObject("Runtime Graphics Settings");
            DontDestroyOnLoad(root);
            instance = root.AddComponent<GraphicsSettingsMenu>();
        }

        private void Awake()
        {
            if (instance != null && instance != this)
            {
                Destroy(gameObject);
                return;
            }

            instance = this;
            DontDestroyOnLoad(gameObject);
            Time.timeScale = 0f;
            EnsureEventSystem();
            BuildInterface();
            BuildResolutionList();
            LoadSelections();
            ApplyUpscalerSettings();
            ConfigureScenePresentation();
            SceneManager.sceneLoaded += HandleSceneLoaded;
        }

        private void Start()
        {
            ApplyUpscalerSettings();
            HoldGameplayForMainMenu();
        }

        private void Update()
        {
            if (Keyboard.current != null && Keyboard.current.escapeKey.wasPressedThisFrame)
            {
                if (settingsOpen)
                    CloseSettings();
                else if (gameStarted)
                    OpenSettings();
            }

            if (!gameStarted || settingsOpen)
                CaptureFrontendInput();

            bool dlssDetected = HDDynamicResolutionPlatformCapabilities.DLSSDetected;
            bool fsr2Detected = HDDynamicResolutionPlatformCapabilities.FSR2Detected;
            if (dlssDetected != lastDlssDetected || fsr2Detected != lastFsr2Detected)
                ApplyUpscalerSettings();

            UpdateFpsCounter();
        }

        private void LateUpdate()
        {
            if (gameStarted)
                return;

            SnakeGameSession[] sessions = FindObjectsByType<SnakeGameSession>(FindObjectsInactive.Include, FindObjectsSortMode.None);
            for (int i = 0; i < sessions.Length; i++)
            {
                if (sessions[i].State != SnakeGameSession.GameState.Paused)
                    sessions[i].SetState(SnakeGameSession.GameState.Paused);
            }
        }

        private void OnDestroy()
        {
            if (instance == this)
                instance = null;
            SceneManager.sceneLoaded -= HandleSceneLoaded;
        }

        private void HandleSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            ApplyUpscalerSettings();
            ConfigureScenePresentation();
            if (!gameStarted)
                HoldGameplayForMainMenu();
        }

        private void ApplyAndSave()
        {
            RuntimeDropdown.CloseOpenList();
            if (resolutionDropdown.Value >= 0 && resolutionDropdown.Value < resolutions.Count)
            {
                DisplayResolution resolution = resolutions[resolutionDropdown.Value];
                int modeIndex = Mathf.Clamp(fullscreenDropdown.Value, 0, FullscreenModes.Length - 1);
                Screen.SetResolution(
                    resolution.Width,
                    resolution.Height,
                    FullscreenModes[modeIndex],
                    Screen.currentResolution.refreshRateRatio);
                PlayerPrefs.SetInt(WidthKey, resolution.Width);
                PlayerPrefs.SetInt(HeightKey, resolution.Height);
                PlayerPrefs.SetInt(FullscreenKey, modeIndex);
            }

            PlayerPrefs.SetInt(TechnologyKey, technologyDropdown.Value);
            PlayerPrefs.SetInt(PresetKey, presetDropdown.Value);
            PlayerPrefs.SetInt(ShowFpsKey, showFpsToggle.isOn ? 1 : 0);
            PlayerPrefs.DeleteKey(LegacyRefreshKey);
            PlayerPrefs.Save();
            ApplyUpscalerSettings();
            RefreshFpsCounterVisibility();
            Debug.Log(
                $"GRAPHICS_SETTINGS_APPLIED resolution={resolutionDropdown.SelectedLabel} " +
                $"fullscreen={FullscreenNames[fullscreenDropdown.Value]} " +
                $"upscaler={TechnologyNames[technologyDropdown.Value]} preset={PresetNames[presetDropdown.Value]}",
                this);
        }

        private void ApplyUpscalerSettings()
        {
            lastDlssDetected = HDDynamicResolutionPlatformCapabilities.DLSSDetected;
            lastFsr2Detected = HDDynamicResolutionPlatformCapabilities.FSR2Detected;

            UpscalerTechnology requested = (UpscalerTechnology)Mathf.Clamp(
                technologyDropdown != null ? technologyDropdown.Value : PlayerPrefs.GetInt(TechnologyKey, 0),
                0,
                TechnologyNames.Length - 1);
            UpscalerPreset preset = (UpscalerPreset)Mathf.Clamp(
                presetDropdown != null ? presetDropdown.Value : PlayerPrefs.GetInt(PresetKey, 0),
                0,
                PresetNames.Length - 1);

            bool useDlss = requested == UpscalerTechnology.Dlss
                ? lastDlssDetected
                : !lastFsr2Detected && lastDlssDetected;
            bool useFsr2 = requested == UpscalerTechnology.Fsr2
                ? lastFsr2Detected
                : !lastDlssDetected && lastFsr2Detected;

            Camera[] cameras = Camera.allCameras;
            for (int i = 0; i < cameras.Length; i++)
                ConfigureCamera(cameras[i], preset, useDlss, useFsr2);
            if (Camera.main != null && Array.IndexOf(cameras, Camera.main) < 0)
                ConfigureCamera(Camera.main, preset, useDlss, useFsr2);

            if (statusText != null)
            {
                string active = useDlss
                    ? $"DLSS {DlssRuntimeVersion}"
                    : useFsr2
                        ? "FSR 2"
                        : "апскейлер недоступен";
                bool fallback = (requested == UpscalerTechnology.Dlss && useFsr2) ||
                                (requested == UpscalerTechnology.Fsr2 && useDlss);
                statusText.text = $"Активно: {active} / {PresetNames[(int)preset]}" +
                                  (fallback ? " (fallback)" : string.Empty);

                string state =
                    $"requested={TechnologyNames[(int)requested]} active={active} " +
                    $"preset={PresetNames[(int)preset]} dlssDetected={lastDlssDetected} " +
                    $"fsr2Detected={lastFsr2Detected}";
                if (!string.Equals(state, lastLoggedUpscalerState, StringComparison.Ordinal))
                {
                    lastLoggedUpscalerState = state;
                    Debug.Log($"GRAPHICS_UPSCALER {state}", this);
                }
            }
        }

        private static void ConfigureCamera(
            Camera camera,
            UpscalerPreset preset,
            bool useDlss,
            bool useFsr2)
        {
            if (camera == null || !camera.TryGetComponent(out HDAdditionalCameraData hdCamera))
                return;

            camera.allowDynamicResolution = true;
            hdCamera.allowDynamicResolution = true;

            // DLSS/FSR 2 provide their own temporal AA. If neither advanced
            // upscaler is available, retain a high-quality temporal fallback.
            hdCamera.antialiasing = useDlss || useFsr2
                ? HDAdditionalCameraData.AntialiasingMode.None
                : HDAdditionalCameraData.AntialiasingMode.TemporalAntialiasing;
            hdCamera.TAAQuality = HDAdditionalCameraData.TAAQualityLevel.High;

            // Advanced temporal upscalers require camera, opaque-object and
            // transparent-object motion vectors. Override these explicitly so
            // a quality-profile or scene setting cannot silently disable them.
            hdCamera.customRenderingSettings = true;
            EnableFrameSetting(hdCamera, FrameSettingsField.MotionVectors);
            EnableFrameSetting(hdCamera, FrameSettingsField.ObjectMotionVectors);
            EnableFrameSetting(hdCamera, FrameSettingsField.TransparentsWriteMotionVector);

            hdCamera.allowDeepLearningSuperSampling = useDlss;
            hdCamera.deepLearningSuperSamplingUseCustomQualitySettings = true;
            hdCamera.deepLearningSuperSamplingQuality = DlssQuality(preset);
            hdCamera.deepLearningSuperSamplingUseCustomAttributes = true;
            hdCamera.deepLearningSuperSamplingUseOptimalSettings = true;

            hdCamera.allowFidelityFX2SuperResolution = useFsr2;
            hdCamera.fidelityFX2SuperResolutionUseCustomQualitySettings = true;
            hdCamera.fidelityFX2SuperResolutionQuality = (uint)preset;
            hdCamera.fidelityFX2SuperResolutionUseCustomAttributes = true;
            hdCamera.fidelityFX2SuperResolutionUseOptimalSettings = true;
        }

        private static void EnableFrameSetting(HDAdditionalCameraData hdCamera, FrameSettingsField field)
        {
            hdCamera.renderingPathCustomFrameSettings.SetEnabled(field, true);
            hdCamera.renderingPathCustomFrameSettingsOverrideMask.mask[(uint)field] = true;
        }

        private static uint DlssQuality(UpscalerPreset preset)
        {
            switch (preset)
            {
                case UpscalerPreset.Quality:
                    return 2; // NVIDIA.DLSSQuality.MaximumQuality
                case UpscalerPreset.Balanced:
                    return 1;
                case UpscalerPreset.Performance:
                    return 0; // NVIDIA.DLSSQuality.MaximumPerformance
                case UpscalerPreset.UltraPerformance:
                    return 3;
                default:
                    return 2;
            }
        }

        private void BeginGame()
        {
            RuntimeDropdown.CloseOpenList();
            gameStarted = true;
            settingsOpen = false;
            mainMenuRoot.SetActive(false);
            settingsRoot.SetActive(false);
            launcherRoot.SetActive(true);
            returnToMainMenuButton.SetActive(true);
            RefreshFpsCounterVisibility();

            SnakeGameSession[] sessions = FindObjectsByType<SnakeGameSession>(FindObjectsInactive.Include, FindObjectsSortMode.None);
            for (int i = 0; i < sessions.Length; i++)
                sessions[i].ResetGame();

            Time.timeScale = 1f;
            Cursor.visible = true;
            Cursor.lockState = CursorLockMode.None;
            Debug.Log("MAIN_MENU_START_GAME", this);
        }

        private void OpenSettings()
        {
            settingsOpen = true;
            mainMenuRoot.SetActive(false);
            settingsRoot.SetActive(true);
            launcherRoot.SetActive(false);
            returnToMainMenuButton.SetActive(gameStarted);

            if (gameStarted)
            {
                cursorWasVisible = Cursor.visible;
                cursorWasLocked = Cursor.lockState;
                timeScaleBeforeMenu = Time.timeScale;
            }

            CaptureFrontendInput();
            EventSystem.current?.SetSelectedGameObject(null);
            Debug.Log($"GRAPHICS_SETTINGS_OPEN source={(gameStarted ? "game" : "main-menu")}", this);
        }

        private void CloseSettings()
        {
            RuntimeDropdown.CloseOpenList();
            settingsOpen = false;
            settingsRoot.SetActive(false);

            if (!gameStarted)
            {
                mainMenuRoot.SetActive(true);
                launcherRoot.SetActive(false);
                CaptureFrontendInput();
                Debug.Log("GRAPHICS_SETTINGS_CLOSED destination=main-menu", this);
                return;
            }

            launcherRoot.SetActive(true);
            Cursor.visible = cursorWasVisible;
            Cursor.lockState = cursorWasLocked;
            Time.timeScale = timeScaleBeforeMenu > 0f ? timeScaleBeforeMenu : 1f;
            Debug.Log("GRAPHICS_SETTINGS_CLOSED destination=game", this);
        }

        private void ReturnToMainMenu()
        {
            RuntimeDropdown.CloseOpenList();
            gameStarted = false;
            settingsOpen = false;
            settingsRoot.SetActive(false);
            launcherRoot.SetActive(false);
            mainMenuRoot.SetActive(true);
            returnToMainMenuButton.SetActive(false);
            RefreshFpsCounterVisibility();
            HoldGameplayForMainMenu();
            Debug.Log("MAIN_MENU_RETURNED", this);
        }

        private void HoldGameplayForMainMenu()
        {
            Time.timeScale = 0f;
            SnakeGameSession[] sessions = FindObjectsByType<SnakeGameSession>(FindObjectsInactive.Include, FindObjectsSortMode.None);
            for (int i = 0; i < sessions.Length; i++)
                sessions[i].SetState(SnakeGameSession.GameState.Paused);
            CaptureFrontendInput();
        }

        private static void CaptureFrontendInput()
        {
            Time.timeScale = 0f;
            Cursor.visible = true;
            Cursor.lockState = CursorLockMode.None;
            EnsureEventSystem();
        }

        private static void QuitGame()
        {
#if UNITY_EDITOR
            UnityEditor.EditorApplication.isPlaying = false;
#else
            Application.Quit();
#endif
        }

        private void BuildResolutionList()
        {
            Resolution[] available = Screen.resolutions;
            var seen = new HashSet<string>();
            for (int i = 0; i < available.Length; i++)
            {
                Resolution resolution = available[i];
                string key = $"{resolution.width}x{resolution.height}";
                if (seen.Add(key))
                    resolutions.Add(new DisplayResolution(resolution));
            }

            if (resolutions.Count == 0)
                resolutions.Add(new DisplayResolution(Screen.currentResolution));

            resolutions.Sort((left, right) =>
            {
                int pixels = (right.Width * right.Height).CompareTo(left.Width * left.Height);
                if (pixels != 0)
                    return pixels;
                return right.Width.CompareTo(left.Width);
            });

            resolutionDropdown.ClearOptions();
            var labels = new List<string>(resolutions.Count);
            for (int i = 0; i < resolutions.Count; i++)
                labels.Add(resolutions[i].Label);
            resolutionDropdown.AddOptions(labels);
        }

        private void LoadSelections()
        {
            int width = PlayerPrefs.GetInt(WidthKey, Screen.width);
            int height = PlayerPrefs.GetInt(HeightKey, Screen.height);
            int bestIndex = 0;
            int bestScore = int.MaxValue;
            for (int i = 0; i < resolutions.Count; i++)
            {
                DisplayResolution candidate = resolutions[i];
                int score = Mathf.Abs(candidate.Width - width) * 10000 +
                            Mathf.Abs(candidate.Height - height) * 100;
                if (score < bestScore)
                {
                    bestScore = score;
                    bestIndex = i;
                }
            }

            resolutionDropdown.SetValueWithoutNotify(bestIndex);
            fullscreenDropdown.SetValueWithoutNotify(Mathf.Clamp(
                PlayerPrefs.GetInt(FullscreenKey, FullscreenIndex(Screen.fullScreenMode)),
                0,
                FullscreenModes.Length - 1));
            technologyDropdown.SetValueWithoutNotify(Mathf.Clamp(
                PlayerPrefs.GetInt(TechnologyKey, 0),
                0,
                TechnologyNames.Length - 1));
            presetDropdown.SetValueWithoutNotify(Mathf.Clamp(
                PlayerPrefs.GetInt(PresetKey, 0),
                0,
                PresetNames.Length - 1));
            showFpsToggle.SetIsOnWithoutNotify(PlayerPrefs.GetInt(ShowFpsKey, 0) != 0);
            resolutionDropdown.RefreshShownValue();
            fullscreenDropdown.RefreshShownValue();
            technologyDropdown.RefreshShownValue();
            presetDropdown.RefreshShownValue();
            RefreshFpsCounterVisibility();
        }

        private static int FullscreenIndex(FullScreenMode mode)
        {
            for (int i = 0; i < FullscreenModes.Length; i++)
            {
                if (FullscreenModes[i] == mode)
                    return i;
            }
            return 0;
        }

        private void BuildInterface()
        {
            GameObject canvasObject = new GameObject(
                "Graphics Settings Canvas",
                typeof(RectTransform),
                typeof(Canvas),
                typeof(CanvasScaler),
                typeof(GraphicRaycaster));
            canvasObject.transform.SetParent(transform, false);
            Canvas canvas = canvasObject.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 32000;
            GraphicRaycaster raycaster = canvasObject.GetComponent<GraphicRaycaster>();
            raycaster.blockingObjects = GraphicRaycaster.BlockingObjects.None;
            CanvasScaler scaler = canvasObject.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.matchWidthOrHeight = 0.5f;

            GameObject mainOverlay = CreateImage(canvasObject.transform, "Main Menu", new Color(0.015f, 0.025f, 0.035f, 0.90f));
            Stretch(mainOverlay.GetComponent<RectTransform>());
            mainMenuRoot = mainOverlay;

            GameObject mainPanel = CreateImage(mainOverlay.transform, "Panel", new Color(0.055f, 0.085f, 0.105f, 0.98f));
            SetRect(mainPanel.GetComponent<RectTransform>(), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(620f, 560f));
            CreateText(mainPanel.transform, "SOFT BODY SNAKE", 42, TextAnchor.MiddleCenter,
                new Vector2(0f, -80f), new Vector2(540f, 70f));
            Text subtitle = CreateText(mainPanel.transform, "FEM", 20, TextAnchor.MiddleCenter,
                new Vector2(0f, -135f), new Vector2(540f, 35f));
            subtitle.color = new Color(0.60f, 0.86f, 0.94f, 1f);

            Button start = CreateButton(mainPanel.transform, "Начать игру", new Vector2(0f, -225f), new Vector2(360f, 64f));
            start.onClick.AddListener(BeginGame);
            Button settings = CreateButton(mainPanel.transform, "Настройки", new Vector2(0f, -310f), new Vector2(360f, 64f));
            settings.onClick.AddListener(OpenSettings);
            Button exit = CreateButton(mainPanel.transform, "Выход", new Vector2(0f, -395f), new Vector2(360f, 64f));
            exit.onClick.AddListener(QuitGame);

            GameObject settingsOverlay = CreateImage(canvasObject.transform, "Graphics Settings", new Color(0.015f, 0.025f, 0.035f, 0.90f));
            Stretch(settingsOverlay.GetComponent<RectTransform>());
            settingsRoot = settingsOverlay;
            Image settingsBackdrop = settingsOverlay.GetComponent<Image>();
            settingsBackdrop.raycastTarget = true;
            Button dismissOpenDropdown = settingsOverlay.AddComponent<Button>();
            dismissOpenDropdown.targetGraphic = settingsBackdrop;
            dismissOpenDropdown.transition = Selectable.Transition.None;
            dismissOpenDropdown.navigation = new Navigation { mode = Navigation.Mode.None };
            dismissOpenDropdown.onClick.AddListener(RuntimeDropdown.CloseOpenList);

            GameObject panel = CreateImage(settingsOverlay.transform, "Panel", new Color(0.055f, 0.085f, 0.105f, 0.98f));
            SetRect(panel.GetComponent<RectTransform>(), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(760f, 650f));

            CreateText(panel.transform, "Графика", 32, TextAnchor.MiddleCenter,
                new Vector2(0f, -42f), new Vector2(680f, 52f));

            resolutionDropdown = CreateRow(panel.transform, "Разрешение", -118f, Array.Empty<string>());
            fullscreenDropdown = CreateRow(panel.transform, "Режим экрана", -188f, FullscreenNames);
            technologyDropdown = CreateRow(panel.transform, "Апскейлер", -258f, TechnologyNames);
            presetDropdown = CreateRow(panel.transform, "Пресет", -328f, PresetNames);
            showFpsToggle = CreateToggleRow(panel.transform, "Счётчик FPS", -398f);

            statusText = CreateText(panel.transform, string.Empty, 19, TextAnchor.MiddleCenter,
                new Vector2(0f, -458f), new Vector2(680f, 42f));
            statusText.color = new Color(0.60f, 0.86f, 0.94f, 1f);

            Button apply = CreateButton(panel.transform, "Применить", new Vector2(-230f, -555f), new Vector2(210f, 58f));
            apply.onClick.AddListener(ApplyAndSave);
            Button close = CreateButton(panel.transform, "Назад", new Vector2(0f, -555f), new Vector2(210f, 58f));
            close.onClick.AddListener(CloseSettings);
            Button returnToMenu = CreateButton(panel.transform, "Главное меню", new Vector2(230f, -555f), new Vector2(210f, 58f));
            returnToMenu.onClick.AddListener(ReturnToMainMenu);
            returnToMainMenuButton = returnToMenu.gameObject;

            launcherRoot = CreateButton(canvasObject.transform, "Настройки", new Vector2(-118f, -44f), new Vector2(210f, 54f)).gameObject;
            RectTransform launcherRect = launcherRoot.GetComponent<RectTransform>();
            launcherRect.anchorMin = launcherRect.anchorMax = new Vector2(1f, 1f);
            launcherRect.pivot = new Vector2(1f, 1f);
            launcherRoot.GetComponent<Button>().onClick.AddListener(OpenSettings);

            fpsText = CreateText(canvasObject.transform, "", 22, TextAnchor.UpperRight,
                new Vector2(-28f, -112f), new Vector2(220f, 42f));
            fpsText.gameObject.name = "FPS Counter";
            RectTransform fpsRect = fpsText.rectTransform;
            fpsRect.anchorMin = fpsRect.anchorMax = new Vector2(1f, 1f);
            fpsRect.pivot = new Vector2(1f, 1f);
            fpsText.fontStyle = FontStyle.Bold;
            fpsText.color = new Color(0.82f, 0.96f, 1f, 1f);

            mainMenuRoot.SetActive(true);
            settingsRoot.SetActive(false);
            launcherRoot.SetActive(false);
            returnToMainMenuButton.SetActive(false);
            settingsOpen = false;
            gameStarted = false;
            RefreshFpsCounterVisibility();
            Debug.Log("UI_EVENT_SYSTEM_READY mainMenu=True input=Mouse", this);
        }

        private static RuntimeDropdown CreateRow(Transform parent, string label, float y, IReadOnlyList<string> options)
        {
            CreateText(parent, label, 22, TextAnchor.MiddleLeft,
                new Vector2(-205f, y), new Vector2(250f, 50f));

            var dropdown = new RuntimeDropdown(parent, label, y);
            dropdown.AddOptions(options);
            return dropdown;
        }

        private static Toggle CreateToggleRow(Transform parent, string label, float y)
        {
            CreateText(parent, label, 22, TextAnchor.MiddleLeft,
                new Vector2(-205f, y), new Vector2(250f, 50f));

            GameObject toggleObject = DefaultControls.CreateToggle(default);
            toggleObject.name = label;
            toggleObject.transform.SetParent(parent, false);
            SetRect(toggleObject.GetComponent<RectTransform>(), new Vector2(0.5f, 1f),
                new Vector2(135f, y), new Vector2(400f, 52f));

            Toggle toggle = toggleObject.GetComponent<Toggle>();
            toggle.navigation = new Navigation { mode = Navigation.Mode.None };
            Text toggleLabel = toggleObject.GetComponentInChildren<Text>();
            toggleLabel.text = "Показывать";
            toggleLabel.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            toggleLabel.fontSize = 20;
            toggleLabel.color = Color.white;
            toggleLabel.raycastTarget = false;
            Image background = toggle.targetGraphic as Image;
            if (background != null)
                background.color = new Color(0.09f, 0.14f, 0.17f, 1f);
            if (toggle.graphic is Image checkmark)
                checkmark.color = new Color(0.25f, 0.85f, 0.96f, 1f);
            return toggle;
        }

        private void UpdateFpsCounter()
        {
            if (fpsText == null || !fpsText.gameObject.activeSelf)
                return;

            fpsSampleTime += Time.unscaledDeltaTime;
            fpsSampleFrames++;
            if (fpsSampleTime < 0.25f)
                return;

            float fps = fpsSampleTime > 1e-5f ? fpsSampleFrames / fpsSampleTime : 0f;
            fpsText.text = $"{Mathf.RoundToInt(fps)} FPS";
            fpsSampleTime = 0f;
            fpsSampleFrames = 0;
        }

        private void RefreshFpsCounterVisibility()
        {
            if (fpsText == null)
                return;
            bool visible = gameStarted && showFpsToggle != null && showFpsToggle.isOn;
            fpsText.gameObject.SetActive(visible);
            if (visible && string.IsNullOrEmpty(fpsText.text))
                fpsText.text = "-- FPS";
            fpsSampleTime = 0f;
            fpsSampleFrames = 0;
        }

        private static void ConfigureScenePresentation()
        {
            // Overlay canvases are composited after the HDRP camera, keeping the
            // score and status text at native output resolution instead of the
            // reduced DLSS/FSR render resolution.
            SnakeHud[] huds = FindObjectsByType<SnakeHud>(FindObjectsInactive.Include, FindObjectsSortMode.None);
            for (int i = 0; i < huds.Length; i++)
            {
                Canvas canvas = huds[i].GetComponentInParent<Canvas>(true);
                if (canvas == null)
                    continue;
                canvas.renderMode = RenderMode.ScreenSpaceOverlay;
                canvas.worldCamera = null;
            }

            var temporalRenderers = new HashSet<Renderer>();
            FemSnakeController[] snakes = FindObjectsByType<FemSnakeController>(
                FindObjectsInactive.Include, FindObjectsSortMode.None);
            for (int snakeIndex = 0; snakeIndex < snakes.Length; snakeIndex++)
            {
                Renderer[] snakeRenderers = snakes[snakeIndex].GetComponentsInChildren<Renderer>(true);
                for (int rendererIndex = 0; rendererIndex < snakeRenderers.Length; rendererIndex++)
                    temporalRenderers.Add(snakeRenderers[rendererIndex]);
            }

            AppleSpawner[] spawners = FindObjectsByType<AppleSpawner>(
                FindObjectsInactive.Include, FindObjectsSortMode.None);
            for (int spawnerIndex = 0; spawnerIndex < spawners.Length; spawnerIndex++)
            {
                Transform apple = spawners[spawnerIndex].AppleTransform;
                if (apple == null)
                    continue;
                Renderer[] appleRenderers = apple.GetComponentsInChildren<Renderer>(true);
                for (int rendererIndex = 0; rendererIndex < appleRenderers.Length; rendererIndex++)
                    temporalRenderers.Add(appleRenderers[rendererIndex]);
            }

            foreach (Renderer renderer in temporalRenderers)
                ConfigureTemporalRenderer(renderer);
        }

        private static void ConfigureTemporalRenderer(Renderer renderer)
        {
            if (renderer == null)
                return;
            renderer.motionVectorGenerationMode = MotionVectorGenerationMode.Object;
            Material[] materials = renderer.sharedMaterials;
            for (int materialIndex = 0; materialIndex < materials.Length; materialIndex++)
            {
                Material material = materials[materialIndex];
                if (material == null || !material.HasProperty("_SurfaceType") ||
                    !material.HasProperty("_TransparentWritingMotionVec") ||
                    material.GetFloat("_SurfaceType") < 0.5f)
                    continue;
                material.SetFloat("_TransparentWritingMotionVec", 1f);
                HDMaterial.ValidateMaterial(material);
            }
        }

        private static Button CreateButton(Transform parent, string label, Vector2 position, Vector2 size)
        {
            GameObject buttonObject = DefaultControls.CreateButton(default);
            buttonObject.name = label;
            buttonObject.transform.SetParent(parent, false);
            SetRect(buttonObject.GetComponent<RectTransform>(), new Vector2(0.5f, 1f), position, size);
            StyleSelectable(buttonObject, new Color(0.10f, 0.34f, 0.42f, 1f));
            Text text = buttonObject.GetComponentInChildren<Text>();
            text.text = label;
            text.fontSize = 21;
            text.color = Color.white;
            text.raycastTarget = false;
            return buttonObject.GetComponent<Button>();
        }

        private static Text CreateText(
            Transform parent,
            string value,
            int fontSize,
            TextAnchor alignment,
            Vector2 position,
            Vector2 size)
        {
            GameObject textObject = new GameObject("Text", typeof(RectTransform), typeof(Text));
            textObject.transform.SetParent(parent, false);
            SetRect(textObject.GetComponent<RectTransform>(), new Vector2(0.5f, 1f), position, size);
            Text text = textObject.GetComponent<Text>();
            text.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            text.text = value;
            text.fontSize = fontSize;
            text.alignment = alignment;
            text.color = Color.white;
            text.raycastTarget = false;
            return text;
        }

        private static GameObject CreateImage(Transform parent, string name, Color color)
        {
            GameObject imageObject = new GameObject(name, typeof(RectTransform), typeof(Image));
            imageObject.transform.SetParent(parent, false);
            Image image = imageObject.GetComponent<Image>();
            image.color = color;
            image.raycastTarget = false;
            return imageObject;
        }

        private static void StyleSelectable(GameObject root, Color baseColor)
        {
            Image image = root.GetComponent<Image>();
            if (image != null)
                image.color = baseColor;
            Selectable selectable = root.GetComponent<Selectable>();
            if (selectable == null)
                return;
            ColorBlock colors = selectable.colors;
            colors.normalColor = Color.white;
            colors.highlightedColor = new Color(0.82f, 0.94f, 1f, 1f);
            colors.pressedColor = new Color(0.65f, 0.84f, 0.90f, 1f);
            colors.selectedColor = colors.highlightedColor;
            selectable.colors = colors;
        }

        private static void Stretch(RectTransform rect)
        {
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = Vector2.zero;
            rect.offsetMax = Vector2.zero;
        }

        private static void SetRect(RectTransform rect, Vector2 anchor, Vector2 position, Vector2 size)
        {
            rect.anchorMin = rect.anchorMax = anchor;
            rect.pivot = new Vector2(0.5f, 0.5f);
            rect.anchoredPosition = position;
            rect.sizeDelta = size;
        }

        private static void EnsureEventSystem()
        {
            EventSystem eventSystem = EventSystem.current;
            if (eventSystem == null)
                eventSystem = FindAnyObjectByType<EventSystem>(FindObjectsInactive.Include);

            if (eventSystem == null)
            {
                GameObject eventObject = new GameObject(
                    "Runtime Event System",
                    typeof(EventSystem),
                    typeof(InputSystemUIInputModule));
                DontDestroyOnLoad(eventObject);
                eventSystem = eventObject.GetComponent<EventSystem>();
            }

            eventSystem.gameObject.SetActive(true);
            eventSystem.enabled = true;
            eventSystem.sendNavigationEvents = true;

            InputSystemUIInputModule inputModule = eventSystem.GetComponent<InputSystemUIInputModule>();
            if (inputModule == null)
                inputModule = eventSystem.gameObject.AddComponent<InputSystemUIInputModule>();
            inputModule.enabled = true;
            if (inputModule.actionsAsset == null)
                inputModule.AssignDefaultActions();

            BaseInputModule[] modules = eventSystem.GetComponents<BaseInputModule>();
            for (int i = 0; i < modules.Length; i++)
            {
                if (modules[i] != inputModule)
                    modules[i].enabled = false;
            }
        }
    }
}
