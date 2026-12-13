using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using BepInEx;
using BepInEx.Configuration;
using HarmonyLib;
using MenuLib;
using UnityEngine;
using UnityEngine.InputSystem;

[BepInPlugin("mvrkz.REPOLocalCoopMode", "REPO Local Co-op Mode", "0.2.1")]
[BepInDependency("nickklmao.menulib")]
[BepInDependency("com.github.zehsteam.LocalMultiplayer")]
public sealed class REPOLocalCoopMode : BaseUnityPlugin
{
    private const string SeatArgument = "--repo-local-seat=2";
    private const string SteamAppUri = "steam://run/3241660";
    private static REPOLocalCoopMode _instance;
    private static bool _isSeatTwo;
    private static bool _hostLaunchPending;
    private static bool _secondInstanceStarted;
    private static float _lastInputBindingPass;
    private static float _lastWindowSettingsSync;
    private static float _lastWindowPass;
    private static float _lastWindowDiagnostic;
    private static float _seatTwoAutoJoinAt;
    private static bool _seatTwoJoinInvoked;
    private static bool _seatTwoWaitLogged;
    private static bool _windowedModeApplied;
    private static int _lastResolutionWidth;
    private static int _lastResolutionHeight;
    private static IntPtr _styledWindow;
    private static readonly Dictionary<string, string> OriginalOverrides = new Dictionary<string, string>();

    private ConfigEntry<string> _layout;
    private ConfigEntry<bool> _swapScreens;
    private ConfigEntry<bool> _inputIsolation;
    private string _effectiveLayout = "Left / right";
    private bool _effectiveSwapScreens;
    private Harmony _harmony;

    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr extraData);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr handle);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr handle, out uint processId);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetWindowPos(IntPtr handle, IntPtr insertAfter, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr handle, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)] private static extern IntPtr SetWindowLongPtr(IntPtr handle, int index, IntPtr newValue);
    [DllImport("user32.dll", EntryPoint = "GetWindowTextW", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr handle, StringBuilder text, int maxCount);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool GetWindowRect(IntPtr handle, out WindowRect rect);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr handle);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr handle, int command);
    private delegate bool EnumWindowsProc(IntPtr handle, IntPtr extraData);

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    private void Awake()
    {
        _instance = this;
        _isSeatTwo = Array.IndexOf(Environment.GetCommandLineArgs(), SeatArgument) >= 0;
        _layout = Config.Bind("Local Co-op", "Split layout", "Left / right",
            new ConfigDescription("Window arrangement for the two game instances.", new AcceptableValueList<string>("Left / right", "Top / bottom")));
        _swapScreens = Config.Bind("Local Co-op", "Swap P1 and P2 screens", false,
            "Swap which player appears in the first and second screen position.");
        _inputIsolation = Config.Bind("Local Co-op", "Separate keyboard and controller", true,
            "P1 ignores gamepad bindings; P2 ignores keyboard bindings and keeps mouse bindings available.");
        _effectiveLayout = _layout.Value;
        _effectiveSwapScreens = _swapScreens.Value;

        MenuAPI.AddElementToMainMenu(BuildMainMenu);
        _harmony = new Harmony("mvrkz.REPOLocalCoopMode");
        _harmony.PatchAll(typeof(LobbyCreatedPatch));

        if (_isSeatTwo)
            _seatTwoAutoJoinAt = Time.unscaledTime + 8f;

        Logger.LogInfo("Local Co-op Mode loaded. Seat=" + (_isSeatTwo ? "P2" : "P1") + ".");
        WriteSeatDiagnostic("Plugin loaded. Seat=" + (_isSeatTwo ? "P2" : "P1") +
            "; args=" + string.Join(" ", Environment.GetCommandLineArgs()));
    }

    private void OnDestroy()
    {
        RestoreInputBindings();
        if (_harmony != null) _harmony.UnpatchSelf();
        if (_instance == this) _instance = null;
    }

    private static void BuildMainMenu(Transform root)
    {
        if (_isSeatTwo || root == null) return;
        Transform tutorial = MenuPageMain.instance != null && MenuPageMain.instance.tutorialButton != null
            ? MenuPageMain.instance.tutorialButton.transform
            : null;

        // MenuLib expects coordinates relative to the supplied main-menu root. The game's
        // tutorialButton.localPosition is relative to a different parent, which caused the
        // old button to drift down beside Mods/Quit. Create first, then measure both controls
        // in the actual root's coordinate space so the placement follows the UI scale/layout.
        Vector3 position = tutorial != null
            ? root.InverseTransformPoint(tutorial.position)
            : new Vector3(0f, -360f, 0f);
        MenuLib.MonoBehaviors.REPOButton coopButton = MenuAPI.CreateREPOButton(
            "CO-OP LOCAL", StartLocalCoop, root, new Vector2(position.x, position.y));

        if (tutorial != null && coopButton != null)
        {
            float tutorialHeight = GetHeightInRoot(tutorial, root);
            float tutorialWidth = GetWidthInRoot(tutorial, root);
            float coopWidth = GetWidthInRoot(coopButton.transform, root);
            float gap = Mathf.Max(16f, tutorialHeight * 0.35f);
            position = root.InverseTransformPoint(tutorial.position);
            position.x += (tutorialWidth + coopWidth) * 0.5f + gap;
            coopButton.transform.localPosition = new Vector3(position.x, position.y, position.z);
        }
        else if (coopButton != null)
        {
            coopButton.transform.localPosition = position;
        }
    }

    private static float GetHeightInRoot(Transform element, Transform root)
    {
        RectTransform rect = element as RectTransform;
        if (rect == null) rect = element.GetComponent<RectTransform>();
        if (rect == null) return 40f;

        Vector3[] corners = new Vector3[4];
        rect.GetWorldCorners(corners);
        float bottom = root.InverseTransformPoint((corners[0] + corners[3]) * 0.5f).y;
        float top = root.InverseTransformPoint((corners[1] + corners[2]) * 0.5f).y;
        return Mathf.Abs(top - bottom);
    }

    private static float GetWidthInRoot(Transform element, Transform root)
    {
        RectTransform rect = element as RectTransform;
        if (rect == null) rect = element.GetComponent<RectTransform>();
        if (rect == null) return 180f;

        Vector3[] corners = new Vector3[4];
        rect.GetWorldCorners(corners);
        float left = root.InverseTransformPoint((corners[0] + corners[1]) * 0.5f).x;
        float right = root.InverseTransformPoint((corners[2] + corners[3]) * 0.5f).x;
        return Mathf.Abs(right - left);
    }

    private static void StartLocalCoop()
    {
        if (_instance == null || MenuPageMain.instance == null) return;
        if (_hostLaunchPending)
        {
            MenuAPI.OpenPopup("CREANDO SALA", new Color(0.08f, 0.18f, 0.28f),
                "Steam todavía está intentando crear la sala. Espera un momento antes de volver a pulsar.", null, null);
            return;
        }
        if (!HasLocalMultiplayerConfig())
        {
            MenuAPI.OpenPopup("CONFIGURACIÓN NECESARIA", new Color(0.08f, 0.18f, 0.28f),
                "Instala LocalMultiplayer y configura tus App ID de Photon PUN y Voice. Después vuelve a pulsar CO-OP LOCAL.", null, null);
            return;
        }

        _hostLaunchPending = true;
        _secondInstanceStarted = false;
        ConfigureWindow(1);
        MenuPageMain.instance.ButtonEventHostGame();
        _instance.Logger.LogInfo("P1 is hosting. Waiting for the lobby callback before starting P2.");
    }

    private static bool HasLocalMultiplayerConfig()
    {
        string localLow = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string repoRoot = Path.GetFullPath(Path.Combine(localLow, @"..\LocalLow\semiwork\Repo\LocalMultiplayer"));
        string config = Path.Combine(repoRoot, "global.cfg");
        if (!File.Exists(config)) return false;
        string content = File.ReadAllText(config);
        string realtime = ReadConfigValue(content, "AppIdRealtime");
        string voice = ReadConfigValue(content, "AppIdVoice");
        return !string.IsNullOrEmpty(realtime) && !string.IsNullOrEmpty(voice);
    }

    private static string ReadConfigValue(string content, string key)
    {
        Match match = Regex.Match(content, "(?im)^\\s*" + Regex.Escape(key) + "\\s*=\\s*([^\\r\\n#]+)");
        return match.Success ? match.Groups[1].Value.Trim() : string.Empty;
    }

    private void Update()
    {
        if (_isSeatTwo && !_seatTwoJoinInvoked && Time.unscaledTime >= _seatTwoAutoJoinAt)
            TryAutoJoin();

        if (Time.unscaledTime >= _lastWindowSettingsSync + 0.5f)
        {
            _lastWindowSettingsSync = Time.unscaledTime;
            SyncWindowSettings();
        }

        if (_inputIsolation.Value && Time.unscaledTime >= _lastInputBindingPass + 1f)
        {
            _lastInputBindingPass = Time.unscaledTime;
            ApplyInputIsolation();
        }

        if (Time.unscaledTime >= _lastWindowPass + 1f)
        {
            _lastWindowPass = Time.unscaledTime;
            ConfigureWindow(_isSeatTwo ? 2 : 1);
        }
    }

    private void SyncWindowSettings()
    {
        string layout = _layout.Value;
        bool swapScreens = _swapScreens.Value;

        // P1 owns the settings UI. P2 has its own BepInEx ConfigFile instance, so
        // its cached ConfigEntry does not see changes P1 makes while both games run.
        // Read the shared file to keep both windows in the same orientation/ordering.
        if (_isSeatTwo)
        {
            try
            {
                string path = Path.Combine(Paths.ConfigPath, "mvrkz.REPOLocalCoopMode.cfg");
                if (File.Exists(path))
                {
                    string content = File.ReadAllText(path);
                    string savedLayout = ReadConfigValue(content, "Split layout");
                    if (savedLayout == "Left / right" || savedLayout == "Top / bottom") layout = savedLayout;
                    bool savedSwap;
                    if (bool.TryParse(ReadConfigValue(content, "Swap P1 and P2 screens"), out savedSwap))
                        swapScreens = savedSwap;
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        if (layout == _effectiveLayout && swapScreens == _effectiveSwapScreens) return;
        _effectiveLayout = layout;
        _effectiveSwapScreens = swapScreens;
        Logger.LogInfo("Split display settings updated: layout=" + layout + ", swap=" + swapScreens + ".");
        if (_isSeatTwo)
            WriteSeatDiagnostic("Display settings updated: layout=" + layout + ", swap=" + swapScreens + ".");
    }

    private void TryAutoJoin()
    {
        Type mainMenuType = typeof(MenuPageMain);
        object menu = MenuPageMain.instance;
        if (menu == null)
        {
            _seatTwoAutoJoinAt = Time.unscaledTime + 1f;
            if (!_seatTwoWaitLogged)
            {
                _seatTwoWaitLogged = true;
                WriteSeatDiagnostic("Waiting for the P2 main menu before auto-joining.");
            }
            return;
        }
        MethodInfo join = mainMenuType.GetMethod("ButtonEventJoinGame", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        if (join == null)
        {
            _seatTwoAutoJoinAt = Time.unscaledTime + 1f;
            if (!_seatTwoWaitLogged)
            {
                _seatTwoWaitLogged = true;
                WriteSeatDiagnostic("Waiting for ButtonEventJoinGame before auto-joining.");
            }
            return;
        }

        _seatTwoJoinInvoked = true;
        join.Invoke(menu, null); // LocalMultiplayer intercepts this and joins P1's saved Steam lobby as a distinct Photon player.
        Logger.LogInfo("P2 requested the saved LocalMultiplayer lobby join.");
        WriteSeatDiagnostic("Auto-join invoked ButtonEventJoinGame.");
    }

    private static void WriteSeatDiagnostic(string message)
    {
        try
        {
            string directory = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "BepInEx");
            string path = Path.Combine(directory, "LocalCoop-" + (_isSeatTwo ? "P2" : "P1") + ".log");
            File.AppendAllText(path, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + " " + message + Environment.NewLine);
        }
        catch { }
    }

    private static void ApplyInputIsolation()
    {
        if (InputManager.instance == null) return;
        FieldInfo actionsField = typeof(InputManager).GetField("inputActions", BindingFlags.Instance | BindingFlags.NonPublic);
        IDictionary<string, InputAction> actions = actionsField == null ? null : actionsField.GetValue(InputManager.instance) as IDictionary<string, InputAction>;
        if (actions == null)
        {
            object raw = actionsField == null ? null : actionsField.GetValue(InputManager.instance);
            System.Collections.IDictionary dictionary = raw as System.Collections.IDictionary;
            if (dictionary != null)
            {
                foreach (System.Collections.DictionaryEntry entry in dictionary)
                    ApplyToAction(entry.Value as InputAction);
            }
            return;
        }
        foreach (InputAction action in actions.Values) ApplyToAction(action);
    }

    private static void ApplyToAction(InputAction action)
    {
        if (action == null) return;
        var bindings = action.bindings;
        for (int i = 0; i < bindings.Count; i++)
        {
            string groups = bindings[i].groups ?? string.Empty;
            string path = bindings[i].effectivePath;
            if (string.IsNullOrEmpty(path)) path = bindings[i].path ?? string.Empty;

            // Some REPO actions put both devices in one "Keyboard&Mouse" group.
            // Classify by the binding path first so P2's keyboard can be disabled
            // without also disabling the mouse used by P1.
            bool deviceToHide;
            if (_isSeatTwo)
            {
                bool isMousePath = path.IndexOf("<Mouse>", StringComparison.OrdinalIgnoreCase) >= 0;
                bool isKeyboardPath = path.IndexOf("<Keyboard>", StringComparison.OrdinalIgnoreCase) >= 0;
                deviceToHide = isKeyboardPath || (!isMousePath && path.Length == 0 &&
                    string.Equals(groups.Trim(), "Keyboard", StringComparison.OrdinalIgnoreCase));
            }
            else
            {
                deviceToHide = path.IndexOf("<Gamepad>", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    (path.Length == 0 && groups.IndexOf("Gamepad", StringComparison.OrdinalIgnoreCase) >= 0);
            }
            if (!deviceToHide) continue;

            string key = action.GetHashCode() + ":" + i;
            if (!OriginalOverrides.ContainsKey(key)) OriginalOverrides[key] = bindings[i].overridePath;
            if (bindings[i].overridePath == string.Empty) continue;
            action.ApplyBindingOverride(i, string.Empty);
        }
    }

    private static void RestoreInputBindings()
    {
        if (OriginalOverrides.Count == 0) return;
        FieldInfo actionsField = typeof(InputManager).GetField("inputActions", BindingFlags.Instance | BindingFlags.NonPublic);
        object raw = InputManager.instance == null || actionsField == null ? null : actionsField.GetValue(InputManager.instance);
        System.Collections.IDictionary dictionary = raw as System.Collections.IDictionary;
        if (dictionary != null)
        {
            foreach (System.Collections.DictionaryEntry entry in dictionary)
            {
                InputAction action = entry.Value as InputAction;
                if (action == null) continue;
                for (int i = 0; i < action.bindings.Count; i++)
                {
                    string key = action.GetHashCode() + ":" + i;
                    string original;
                    if (OriginalOverrides.TryGetValue(key, out original))
                        action.ApplyBindingOverride(i, original);
                }
            }
        }
        OriginalOverrides.Clear();
    }

    private static void ConfigureWindow(int seat)
    {
        EnsureWindowedMode();
        int screenWidth = GetSystemMetrics(0);
        int screenHeight = GetSystemMetrics(1);
        if (screenWidth < 640 || screenHeight < 480) return;

        bool topBottom = _instance != null && _instance._effectiveLayout == "Top / bottom";
        int positionSeat = _instance != null && _instance._effectiveSwapScreens
            ? (seat == 1 ? 2 : 1)
            : seat;
        int x = 0, y = 0, width, height;
        if (topBottom)
        {
            width = screenWidth;
            height = screenHeight / 2;
            if (positionSeat == 2) y = height;
        }
        else
        {
            width = screenWidth / 2;
            height = screenHeight;
            if (positionSeat == 2) x = width;
        }
        // Change Unity's resolution only once per target size. Repeating SetResolution
        // while Unity reports the desktop size causes visible resize/flicker loops. The
        // native window is positioned below on every pass to keep it in its half.
        if (_lastResolutionWidth != width || _lastResolutionHeight != height)
        {
            Screen.fullScreenMode = FullScreenMode.Windowed;
            Screen.SetResolution(width, height, FullScreenMode.Windowed);
            _lastResolutionWidth = width;
            _lastResolutionHeight = height;
        }

        IntPtr targetWindow = FindWindowForProcess((uint)Process.GetCurrentProcess().Id);
        if (targetWindow != IntPtr.Zero)
        {
            const int styleIndex = -16;
            const long popupStyle = 0x80000000L;
            const long maximizedStyle = 0x01000000L;
            const long removeFrame = 0x00C00000L | 0x00040000L | 0x00020000L | 0x00010000L |
                                     0x00080000L | 0x00800000L | 0x00400000L;
            long style = GetWindowLongPtr(targetWindow, styleIndex).ToInt64();
            long windowedStyle = style & ~(popupStyle | maximizedStyle | removeFrame);
            int styleError = 0;
            if (windowedStyle != style)
            {
                SetWindowLongPtr(targetWindow, styleIndex, new IntPtr(windowedStyle));
                styleError = Marshal.GetLastWin32Error();
            }

            if (IsIconic(targetWindow)) ShowWindow(targetWindow, 9 /* SW_RESTORE */);
            WindowRect before;
            GetWindowRect(targetWindow, out before);
            bool needsPosition = Math.Abs(before.Left - x) > 2 || Math.Abs(before.Top - y) > 2 ||
                Math.Abs((before.Right - before.Left) - width) > 2 ||
                Math.Abs((before.Bottom - before.Top) - height) > 2;
            bool needsTopmost = (GetWindowLongPtr(targetWindow, -20).ToInt64() & 0x00000008L) == 0;
            bool positioned = (!needsPosition && !needsTopmost) || SetWindowPos(targetWindow, new IntPtr(-1), x, y, width, height,
                0x0040 | 0x0020 | 0x0010 /* SHOWWINDOW | FRAMECHANGED | NOACTIVATE; HWND_TOPMOST */);
            int positionError = needsPosition ? Marshal.GetLastWin32Error() : 0;
            if (GetWindowLongPtr(targetWindow, styleIndex).ToInt64() == windowedStyle)
                _styledWindow = targetWindow;

            // Keep a low-rate trace for both game processes. This tells us whether Unity
            // accepted the borderless-window layout and, crucially, which HWND was changed.
            if (_instance != null && Time.unscaledTime >= _lastWindowDiagnostic + 5f)
            {
                _lastWindowDiagnostic = Time.unscaledTime;
                WindowRect actual;
                GetWindowRect(targetWindow, out actual);
                StringBuilder title = new StringBuilder(128);
                GetWindowText(targetWindow, title, title.Capacity);
                long actualStyle = GetWindowLongPtr(targetWindow, styleIndex).ToInt64();
                _instance.Logger.LogInfo("Window diag: seat=" + seat + ", pid=" + Process.GetCurrentProcess().Id +
                    ", positionSeat=" + positionSeat +
                    ", layout=" + (_instance == null ? "unknown" : _instance._effectiveLayout) +
                    ", swap=" + (_instance != null && _instance._effectiveSwapScreens) +
                    ", hwnd=0x" + targetWindow.ToInt64().ToString("X") + ", title='" + title + "'" +
                    ", rect=" + actual.Left + "," + actual.Top + " " + (actual.Right - actual.Left) + "x" + (actual.Bottom - actual.Top) +
                    ", target=" + x + "," + y + " " + width + "x" + height +
                    ", style=0x" + actualStyle.ToString("X") + ", setPos=" + positioned +
                    ", win32=" + positionError + ", styleWin32=" + styleError +
                    ", unity=" + Screen.width + "x" + Screen.height + "/" + Screen.fullScreenMode + ".");
            }
        }
        else if (_instance != null && Time.unscaledTime >= _lastWindowDiagnostic + 5f)
        {
            _lastWindowDiagnostic = Time.unscaledTime;
            _instance.Logger.LogWarning("Window diag: no visible R.E.P.O. window found for pid=" + Process.GetCurrentProcess().Id +
                ", seat=" + seat + ".");
        }
    }

    private static void EnsureWindowedMode()
    {
        if (_windowedModeApplied) return;
        try
        {
            Type dataDirectorType = AccessTools.TypeByName("DataDirector");
            Type graphicsManagerType = AccessTools.TypeByName("GraphicsManager");
            FieldInfo dataInstanceField = dataDirectorType == null ? null : AccessTools.Field(dataDirectorType, "instance");
            FieldInfo graphicsInstanceField = graphicsManagerType == null ? null : AccessTools.Field(graphicsManagerType, "instance");
            object dataInstance = dataInstanceField == null ? null : dataInstanceField.GetValue(null);
            object graphicsInstance = graphicsInstanceField == null ? null : graphicsInstanceField.GetValue(null);
            if (dataInstance == null || graphicsInstance == null) return;

            MethodInfo setSetting = AccessTools.Method(dataDirectorType, "SettingValueSet");
            MethodInfo applyWindowMode = AccessTools.Method(graphicsManagerType, "UpdateWindowMode");
            if (setSetting == null || applyWindowMode == null)
                throw new MissingMethodException("R.E.P.O. graphics settings methods were not found.");

            Type settingType = setSetting.GetParameters()[0].ParameterType;
            object windowedSetting = Enum.ToObject(settingType, 24);
            setSetting.Invoke(dataInstance, new object[] { windowedSetting, 1 });
            applyWindowMode.Invoke(graphicsInstance, new object[] { true });
            _windowedModeApplied = true;
            if (_instance != null)
                _instance.Logger.LogInfo("R.E.P.O. graphics setting 24 set to windowed before split placement.");
        }
        catch (Exception ex)
        {
            _windowedModeApplied = true;
            if (_instance != null)
                _instance.Logger.LogError("Could not switch R.E.P.O. to windowed mode: " + ex);
        }
    }

    private static IntPtr FindWindowForProcess(uint targetPid)
    {
        IntPtr found = IntPtr.Zero;
        EnumWindows(delegate(IntPtr handle, IntPtr extra)
        {
            uint pid;
            GetWindowThreadProcessId(handle, out pid);
            if (pid == targetPid && handle != IntPtr.Zero && IsWindowVisible(handle))
            {
                StringBuilder title = new StringBuilder(128);
                GetWindowText(handle, title, title.Capacity);
                string windowTitle = title.ToString();
                if (string.Equals(windowTitle, "R.E.P.O.", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(windowTitle, "REPO", StringComparison.OrdinalIgnoreCase))
                {
                    found = handle;
                    return false;
                }
            }
            return true;
        }, IntPtr.Zero);
        return found;
    }

    private static void OnHostLobbyCreated()
    {
        if (_instance == null || !_hostLaunchPending || _secondInstanceStarted) return;
        _hostLaunchPending = false;
        _instance.StartCoroutine(_instance.LaunchSecondAfterSave());
    }

    private System.Collections.IEnumerator LaunchSecondAfterSave()
    {
        string localLow = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string repoRoot = Path.GetFullPath(Path.Combine(localLow, @"..\LocalLow\semiwork\Repo\LocalMultiplayer"));
        string save = Path.Combine(repoRoot, "GlobalSave");
        bool lobbySaved = false;
        for (int attempt = 0; attempt < 30; attempt++)
        {
            if (File.Exists(save))
            {
                string json = File.ReadAllText(save);
                Match match = Regex.Match(json, "\\\"SteamLobbyId\\\"\\s*:\\s*(\\d+)");
                if (match.Success && match.Groups[1].Value != "0")
                {
                    lobbySaved = true;
                    break;
                }
            }
            yield return new WaitForSecondsRealtime(1f);
        }
        if (!lobbySaved)
        {
            _hostLaunchPending = false;
            _secondInstanceStarted = false;
            Logger.LogWarning("P2 was not launched because LocalMultiplayer did not save a lobby ID. Check Photon and the BepInEx log.");
            MenuAPI.OpenPopup("STEAM NO CREÓ LA SALA", new Color(0.32f, 0.12f, 0.08f),
                "Steam no llegó a guardar la sala, así que no se puede abrir P2. Cierra el juego y vuelve a abrirlo desde Steam. " +
                "Si vuelve a pasar, prueba primero «Partida privada» normal y envíanos el nuevo BepInEx/LogOutput.log.", null, null);
            yield break;
        }

        // Steam's lobby-created callback fires before Photon finishes joining the
        // room. Starting P2 here races LocalMultiplayer's save/load path and can
        // produce a child process that never gets initialized by BepInEx.
        bool photonRoomReady = false;
        for (int attempt = 0; attempt < 90; attempt++)
        {
            if (IsPhotonRoomReady())
            {
                photonRoomReady = true;
                break;
            }
            if (attempt == 0)
                Logger.LogInfo("Waiting for P1 to finish joining its Photon room before starting P2.");
            yield return new WaitForSecondsRealtime(1f);
        }
        if (!photonRoomReady)
        {
            _secondInstanceStarted = false;
            Logger.LogWarning("P2 was not launched because P1 never reached Photon InRoom state.");
            MenuAPI.OpenPopup("LA SALA NO TERMINÓ DE CARGAR", new Color(0.32f, 0.12f, 0.08f),
                "La sala de Steam se creó, pero REPO no terminó de conectarse. Espera a que aparezca la sala y vuelve a intentarlo.", null, null);
            yield break;
        }
        // LocalMultiplayer still unlocks the Steam lobby immediately after Photon
        // joins. Give that callback time to finish before starting a same-account P2.
        yield return new WaitForSecondsRealtime(10f);
        if (_secondInstanceStarted) yield break;

        string executable = Process.GetCurrentProcess().MainModule.FileName;
        string preloader = Path.Combine(Path.GetDirectoryName(executable), "BepInEx", "core", "BepInEx.Preloader.dll");
        string childArguments = SeatArgument;
        if (File.Exists(preloader))
            childArguments = "--doorstop-enable true --doorstop-target \"" + preloader + "\" " + SeatArgument;

        string workingDirectory = Path.GetDirectoryName(executable);
        string powershell = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),
            @"WindowsPowerShell\v1.0\powershell.exe");
        string command = "Start-Process -FilePath '" + EscapePowerShell(executable) +
            "' -ArgumentList '" + EscapePowerShell(childArguments) +
            "' -WorkingDirectory '" + EscapePowerShell(workingDirectory) + "'";
        string encodedCommand = Convert.ToBase64String(Encoding.Unicode.GetBytes(command));
        ProcessStartInfo start = new ProcessStartInfo
        {
            FileName = powershell,
            Arguments = "-NoProfile -NonInteractive -WindowStyle Hidden -EncodedCommand " + encodedCommand,
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        ClearInheritedLoaderEnvironment(start);
        Process.Start(start);
        _secondInstanceStarted = true;
        Logger.LogInfo("Started P2 game instance; it will auto-join the saved LocalMultiplayer lobby.");
    }

    private static string EscapePowerShell(string value)
    {
        return (value ?? string.Empty).Replace("'", "''");
    }

    private static void ClearInheritedLoaderEnvironment(ProcessStartInfo start)
    {
        List<string> inheritedLoaderVariables = new List<string>();
        foreach (string name in start.EnvironmentVariables.Keys)
        {
            if (name.StartsWith("DOORSTOP_", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("BEPINEX_", StringComparison.OrdinalIgnoreCase))
                inheritedLoaderVariables.Add(name);
        }
        for (int i = 0; i < inheritedLoaderVariables.Count; i++)
            start.EnvironmentVariables.Remove(inheritedLoaderVariables[i]);
    }

    private static bool IsPhotonRoomReady()
    {
        try
        {
            Type photonNetwork = AccessTools.TypeByName("Photon.Pun.PhotonNetwork");
            PropertyInfo inRoom = photonNetwork == null ? null : photonNetwork.GetProperty("InRoom", BindingFlags.Public | BindingFlags.Static);
            return inRoom != null && (bool)inRoom.GetValue(null, null);
        }
        catch (Exception ex)
        {
            if (_instance != null)
                _instance.Logger.LogWarning("Could not read Photon room state while waiting to launch P2: " + ex.Message);
            return false;
        }
    }

    [HarmonyPatch]
    private static class LobbyCreatedPatch
    {
        private static MethodBase TargetMethod()
        {
            Type type = AccessTools.TypeByName("SteamLobbyManager");
            return type == null ? null : AccessTools.Method(type, "OnLobbyCreated");
        }

        [HarmonyPostfix]
        [HarmonyPriority(Priority.Last)]
        private static void Postfix() { OnHostLobbyCreated(); }
    }
}
