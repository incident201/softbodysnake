using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.UI;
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
        private const string RefreshKey = "graphics.refresh";
        private const string FullscreenKey = "graphics.fullscreen";
        private const string TechnologyKey = "graphics.upscaler";
        private const string PresetKey = "graphics.upscalerPreset";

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
            public readonly RefreshRate RefreshRate;

            public DisplayResolution(Resolution resolution)
            {
                Width = resolution.width;
                Height = resolution.height;
                RefreshRate = resolution.refreshRateRatio;
            }

            public string Label
            {
                get
                {
                    double hertz = RefreshRate.value;
                    return hertz > 1.0
                        ? $"{Width} x {Height} @ {hertz:0.##} Hz"
                        : $"{Width} x {Height}";
                }
            }
        }

        private static GraphicsSettingsMenu instance;

        private readonly List<DisplayResolution> resolutions = new List<DisplayResolution>();
        private GameObject menuRoot;
        private GameObject launcherRoot;
        private Dropdown resolutionDropdown;
        private Dropdown fullscreenDropdown;
        private Dropdown technologyDropdown;
        private Dropdown presetDropdown;
        private Text statusText;
        private bool lastDlssDetected;
        private bool lastFsr2Detected;
        private string lastLoggedUpscalerState;
        private bool menuOpen;
        private bool cursorWasVisible;
        private CursorLockMode cursorWasLocked;
        private float timeScaleBeforeMenu = 1f;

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
            EnsureEventSystem();
            BuildInterface();
            BuildResolutionList();
            LoadSelections();
            ApplyUpscalerSettings();
            SceneManager.sceneLoaded += HandleSceneLoaded;
        }

        private void Start()
        {
            ApplyUpscalerSettings();
        }

        private void Update()
        {
            if (Keyboard.current != null && Keyboard.current.escapeKey.wasPressedThisFrame)
                SetMenuOpen(!menuOpen);

            bool dlssDetected = HDDynamicResolutionPlatformCapabilities.DLSSDetected;
            bool fsr2Detected = HDDynamicResolutionPlatformCapabilities.FSR2Detected;
            if (dlssDetected != lastDlssDetected || fsr2Detected != lastFsr2Detected)
                ApplyUpscalerSettings();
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
        }

        private void ApplyAndSave()
        {
            if (resolutionDropdown.value >= 0 && resolutionDropdown.value < resolutions.Count)
            {
                DisplayResolution resolution = resolutions[resolutionDropdown.value];
                int modeIndex = Mathf.Clamp(fullscreenDropdown.value, 0, FullscreenModes.Length - 1);
                Screen.SetResolution(
                    resolution.Width,
                    resolution.Height,
                    FullscreenModes[modeIndex],
                    resolution.RefreshRate);
                PlayerPrefs.SetInt(WidthKey, resolution.Width);
                PlayerPrefs.SetInt(HeightKey, resolution.Height);
                PlayerPrefs.SetInt(RefreshKey, Mathf.RoundToInt((float)resolution.RefreshRate.value));
                PlayerPrefs.SetInt(FullscreenKey, modeIndex);
            }

            PlayerPrefs.SetInt(TechnologyKey, technologyDropdown.value);
            PlayerPrefs.SetInt(PresetKey, presetDropdown.value);
            PlayerPrefs.Save();
            ApplyUpscalerSettings();
        }

        private void ApplyUpscalerSettings()
        {
            lastDlssDetected = HDDynamicResolutionPlatformCapabilities.DLSSDetected;
            lastFsr2Detected = HDDynamicResolutionPlatformCapabilities.FSR2Detected;

            UpscalerTechnology requested = (UpscalerTechnology)Mathf.Clamp(
                technologyDropdown != null ? technologyDropdown.value : PlayerPrefs.GetInt(TechnologyKey, 0),
                0,
                TechnologyNames.Length - 1);
            UpscalerPreset preset = (UpscalerPreset)Mathf.Clamp(
                presetDropdown != null ? presetDropdown.value : PlayerPrefs.GetInt(PresetKey, 0),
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
            hdCamera.antialiasing = HDAdditionalCameraData.AntialiasingMode.None;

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

        private void SetMenuOpen(bool open)
        {
            menuOpen = open;
            menuRoot.SetActive(open);
            launcherRoot.SetActive(!open);

            if (open)
            {
                cursorWasVisible = Cursor.visible;
                cursorWasLocked = Cursor.lockState;
                timeScaleBeforeMenu = Time.timeScale;
                Cursor.visible = true;
                Cursor.lockState = CursorLockMode.None;
                Time.timeScale = 0f;
            }
            else
            {
                Cursor.visible = cursorWasVisible;
                Cursor.lockState = cursorWasLocked;
                Time.timeScale = timeScaleBeforeMenu;
            }
        }

        private void BuildResolutionList()
        {
            Resolution[] available = Screen.resolutions;
            var seen = new HashSet<string>();
            for (int i = 0; i < available.Length; i++)
            {
                Resolution resolution = available[i];
                string key = $"{resolution.width}x{resolution.height}@{resolution.refreshRateRatio.value:0.###}";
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
                return right.RefreshRate.value.CompareTo(left.RefreshRate.value);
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
            int refresh = PlayerPrefs.GetInt(RefreshKey, Mathf.RoundToInt((float)Screen.currentResolution.refreshRateRatio.value));
            int bestIndex = 0;
            int bestScore = int.MaxValue;
            for (int i = 0; i < resolutions.Count; i++)
            {
                DisplayResolution candidate = resolutions[i];
                int score = Mathf.Abs(candidate.Width - width) * 10000 +
                            Mathf.Abs(candidate.Height - height) * 100 +
                            Mathf.Abs(Mathf.RoundToInt((float)candidate.RefreshRate.value) - refresh);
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
            resolutionDropdown.RefreshShownValue();
            fullscreenDropdown.RefreshShownValue();
            technologyDropdown.RefreshShownValue();
            presetDropdown.RefreshShownValue();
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
            CanvasScaler scaler = canvasObject.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.matchWidthOrHeight = 0.5f;

            GameObject overlay = CreateImage(canvasObject.transform, "Overlay", new Color(0.015f, 0.025f, 0.035f, 0.82f));
            Stretch(overlay.GetComponent<RectTransform>());
            menuRoot = overlay;

            GameObject panel = CreateImage(overlay.transform, "Panel", new Color(0.055f, 0.085f, 0.105f, 0.98f));
            SetRect(panel.GetComponent<RectTransform>(), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(760f, 570f));

            CreateText(panel.transform, "Графика", 32, TextAnchor.MiddleCenter,
                new Vector2(0f, -42f), new Vector2(680f, 52f));

            resolutionDropdown = CreateRow(panel.transform, "Разрешение", -118f, Array.Empty<string>());
            fullscreenDropdown = CreateRow(panel.transform, "Режим экрана", -188f, FullscreenNames);
            technologyDropdown = CreateRow(panel.transform, "Апскейлер", -258f, TechnologyNames);
            presetDropdown = CreateRow(panel.transform, "Пресет", -328f, PresetNames);

            statusText = CreateText(panel.transform, string.Empty, 19, TextAnchor.MiddleCenter,
                new Vector2(0f, -398f), new Vector2(680f, 42f));
            statusText.color = new Color(0.60f, 0.86f, 0.94f, 1f);

            Button apply = CreateButton(panel.transform, "Применить", new Vector2(-165f, -485f), new Vector2(270f, 58f));
            apply.onClick.AddListener(ApplyAndSave);
            Button close = CreateButton(panel.transform, "Закрыть", new Vector2(165f, -485f), new Vector2(270f, 58f));
            close.onClick.AddListener(() => SetMenuOpen(false));

            launcherRoot = CreateButton(canvasObject.transform, "Настройки", new Vector2(-118f, -44f), new Vector2(210f, 54f)).gameObject;
            RectTransform launcherRect = launcherRoot.GetComponent<RectTransform>();
            launcherRect.anchorMin = launcherRect.anchorMax = new Vector2(1f, 1f);
            launcherRect.pivot = new Vector2(1f, 1f);
            launcherRoot.GetComponent<Button>().onClick.AddListener(() => SetMenuOpen(true));

            menuRoot.SetActive(false);
            menuOpen = false;
        }

        private static Dropdown CreateRow(Transform parent, string label, float y, IReadOnlyList<string> options)
        {
            CreateText(parent, label, 22, TextAnchor.MiddleLeft,
                new Vector2(-205f, y), new Vector2(250f, 50f));

            GameObject dropdownObject = DefaultControls.CreateDropdown(default);
            dropdownObject.name = label;
            dropdownObject.transform.SetParent(parent, false);
            SetRect(dropdownObject.GetComponent<RectTransform>(), new Vector2(0.5f, 1f), new Vector2(135f, y), new Vector2(400f, 52f));
            StyleSelectable(dropdownObject, new Color(0.09f, 0.14f, 0.17f, 1f));
            Dropdown dropdown = dropdownObject.GetComponent<Dropdown>();
            dropdown.template.sizeDelta = new Vector2(0f, 260f);
            dropdown.ClearOptions();
            var optionList = new List<string>(options.Count);
            for (int i = 0; i < options.Count; i++)
                optionList.Add(options[i]);
            dropdown.AddOptions(optionList);
            foreach (Text text in dropdownObject.GetComponentsInChildren<Text>(true))
            {
                text.fontSize = 20;
                text.color = Color.white;
            }
            return dropdown;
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
            return text;
        }

        private static GameObject CreateImage(Transform parent, string name, Color color)
        {
            GameObject imageObject = new GameObject(name, typeof(RectTransform), typeof(Image));
            imageObject.transform.SetParent(parent, false);
            imageObject.GetComponent<Image>().color = color;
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
            if (EventSystem.current != null)
                return;

            GameObject eventObject = new GameObject("Runtime Event System", typeof(EventSystem));
            DontDestroyOnLoad(eventObject);
            InputSystemUIInputModule module = eventObject.AddComponent<InputSystemUIInputModule>();
            module.AssignDefaultActions();
        }
    }
}
