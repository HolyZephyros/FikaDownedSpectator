using System;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using BepInEx.Unity.IL2CPP.Configuration;
using Comfort.Common;
using EFT;
using EFT.CameraControl;
using EFT.UI;
using Fika.Core.Main.FreeCamera;
using Fika.Core.Main.Players;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace FikaDownedSpectator
{
    [BepInPlugin("com.zephyros.fikadownedspectator", "Fika Downed Spectator", "2.0.2")]
    [BepInDependency("com.fika.core")]
    public class FikaDownedSpectatorPlugin : BasePlugin
    {
        internal static ManualLogSource Logger;
        private Harmony _harmony;

        internal static ConfigEntry<KeyboardShortcut> ToggleKey;
        internal static ConfigEntry<bool> ShowOverlayInfo;
        internal static ConfigEntry<string> UIPosition;
        internal static ConfigEntry<float> VerticalOffset;

        public override void Load()
        {
            Logger = Log;

            ToggleKey = Config.Bind(
                "Controls",
                "Toggle Spectator Key",
                new KeyboardShortcut(KeyCode.V),
                "Key to toggle spectating teammates while in the Downed state."
            );

            ShowOverlayInfo = Config.Bind(
                "UI",
                "Show On-Screen Helper",
                true,
                "Show the tactical Tarkov-styled banner when downed and when spectating."
            );

            UIPosition = Config.Bind(
                "UI",
                "Banner Position",
                "Top",
                "Position of the spectator banner. Options: 'Top' (recommended, completely clear of bottom timer), 'Center', 'UpperCenter'."
            );

            VerticalOffset = Config.Bind(
                "UI",
                "Vertical Offset",
                -75f,
                "Fine-tune vertical offset in pixels from the anchor point (negative moves downward)."
            );

            AddComponent<DownedSpectator>();

            _harmony = new Harmony("com.zephyros.fikadownedspectator");
            FikaRevivePatches.Apply(_harmony);

            Logger.LogInfo("Fika Downed Spectator 2.0.2 loaded!");
        }

        public override bool Unload()
        {
            _harmony?.UnpatchSelf();
            return base.Unload();
        }
    }

    internal static class FikaRevivePatches
    {
        public static void Apply(Harmony harmony)
        {
            var toggleRevive = AccessTools.Method(typeof(FikaPlayer), nameof(FikaPlayer.ToggleRevive), new[] { typeof(bool), typeof(string) });
            if (toggleRevive != null)
            {
                harmony.Patch(
                    toggleRevive,
                    prefix: new HarmonyMethod(typeof(FikaRevivePatches), nameof(ToggleRevivePrefix))
                );
            }
            else
            {
                FikaDownedSpectatorPlugin.Logger.LogWarning("Could not find FikaPlayer.ToggleRevive to patch.");
            }

            var toggleDowned = AccessTools.Method(typeof(FikaPlayer), nameof(FikaPlayer.ToggleDowned), new[] { typeof(bool) });
            if (toggleDowned != null)
            {
                harmony.Patch(
                    toggleDowned,
                    prefix: new HarmonyMethod(typeof(FikaRevivePatches), nameof(ToggleDownedPrefix)),
                    postfix: new HarmonyMethod(typeof(FikaRevivePatches), nameof(ToggleDownedPostfix))
                );
            }
            else
            {
                FikaDownedSpectatorPlugin.Logger.LogWarning("Could not find FikaPlayer.ToggleDowned to patch.");
            }
        }

        private static void ToggleRevivePrefix(FikaPlayer __instance, bool reviving, string nickname)
        {
            if (DownedSpectator.Instance != null)
            {
                DownedSpectator.Instance.HandleToggleRevive(__instance, reviving, nickname);
            }
        }

        private static void ToggleDownedPrefix(FikaPlayer __instance, bool downed)
        {
            if (DownedSpectator.Instance != null)
            {
                DownedSpectator.Instance.HandleToggleDownedPrefix(__instance, downed);
            }
        }

        private static void ToggleDownedPostfix(FikaPlayer __instance, bool downed)
        {
            if (DownedSpectator.Instance != null)
            {
                DownedSpectator.Instance.HandleToggleDownedPostfix(__instance, downed);
            }
        }
    }

    // BepInEx 6 plugins are not MonoBehaviours, so everything that runs per frame lives here.
    public class DownedSpectator : MonoBehaviour
    {
        internal static DownedSpectator Instance { get; private set; }

        private bool _isSpectatingWhileDowned = false;
        private bool _isBeingRevived = false;
        private bool _usedSpectateWhileDowned = false;

        // Native Tarkov TextMeshPro UI Elements
        private GameObject _uiRoot;
        private RectTransform _uiRect;
        private RectTransform _textRect;
        private Image _bgImage;
        private TextMeshProUGUI _tmpText;
        private TMP_FontAsset _cachedBenderFont;

        public DownedSpectator(IntPtr pointer) : base(pointer)
        {
        }

        private void Awake()
        {
            Instance = this;
            FikaPlayer.OnPlayerDownedChanged += OnPlayerDownedChanged;
        }

        private void Update()
        {
            if (!Singleton<GameWorld>.Instantiated || !Singleton<FreeCameraController>.Instantiated)
            {
                _isSpectatingWhileDowned = false;
                _isBeingRevived = false;
                _usedSpectateWhileDowned = false;
                HideUI();
                return;
            }

            var fcc = Singleton<FreeCameraController>.Instance;
            if (fcc == null)
            {
                HideUI();
                return;
            }

            var player = GetLocalPlayer();
            if (player == null)
            {
                HideUI();
                return;
            }

            // Fika's death spectating takes over from here, so leave the camera alone
            if (IsDead(player))
            {
                _isSpectatingWhileDowned = false;
                _isBeingRevived = false;
                _usedSpectateWhileDowned = false;
                HideUI();
                return;
            }

            bool isDowned = player.Downed;

            // Fallback: if player was spectating while downed and got revived outside hooked paths
            if (_isSpectatingWhileDowned && !isDowned)
            {
                FikaDownedSpectatorPlugin.Logger.LogInfo("Player was revived (Update fallback)! Restoring camera.");
                _isBeingRevived = false;
                ExitSpectating(fcc, player, restoringForRevive: true);
                player.ForceInteractionsChanged();
                HideUI();
                return;
            }

            // If not downed at all, ensure UI and revive state are clear
            if (!isDowned)
            {
                _isBeingRevived = false;
                _usedSpectateWhileDowned = false;
                HideUI();
                return;
            }

            // While a teammate is reviving us, stay in first-person body view and hide our banner
            if (_isBeingRevived)
            {
                HideUI();
                return;
            }

            // Check if toggle key pressed
            if (FikaDownedSpectatorPlugin.ToggleKey.Value.IsDown())
            {
                if (_isSpectatingWhileDowned)
                {
                    ExitSpectating(fcc, player, restoringForRevive: false);
                }
                else
                {
                    EnterSpectating(fcc, player);
                }
            }

            // Update on-screen tactical banner every frame while downed
            UpdateUI();
        }

        internal void HandleToggleRevive(FikaPlayer player, bool reviving, string nickname)
        {
            try
            {
                if (player == null || !player.IsYourPlayer || IsDead(player))
                {
                    return;
                }

                _isBeingRevived = reviving;

                if (reviving)
                {
                    if (_isSpectatingWhileDowned)
                    {
                        FikaDownedSpectatorPlugin.Logger.LogInfo("Revive started by " + (string.IsNullOrEmpty(nickname) ? "teammate" : nickname) + "; returning to body.");
                        var fcc = Singleton<FreeCameraController>.Instantiated ? Singleton<FreeCameraController>.Instance : null;
                        ExitSpectating(fcc, player, restoringForRevive: false);
                    }
                    HideUI();
                }
            }
            catch (Exception ex)
            {
                FikaDownedSpectatorPlugin.Logger.LogError("Error handling ToggleRevive: " + ex);
            }
        }

        internal void HandleToggleDownedPrefix(FikaPlayer player, bool downed)
        {
            try
            {
                if (player == null || !player.IsYourPlayer)
                {
                    return;
                }

                if (downed)
                {
                    _isBeingRevived = false;
                    _usedSpectateWhileDowned = false;
                    return;
                }

                if (!player.Downed && !_isSpectatingWhileDowned && !_isBeingRevived)
                {
                    return;
                }

                _isBeingRevived = false;

                // Exit spectating BEFORE Fika runs TrySetLastEquippedWeapon(true) and Revive()
                // so GamePlayerOwner is already enabled and POV is FirstPerson.
                if (_isSpectatingWhileDowned)
                {
                    FikaDownedSpectatorPlugin.Logger.LogInfo("Revive completing while spectating; exiting spectate synchronously before ToggleDowned(false).");
                    var fcc = Singleton<FreeCameraController>.Instantiated ? Singleton<FreeCameraController>.Instance : null;
                    ExitSpectating(fcc, player, restoringForRevive: true);
                }
                else if (_usedSpectateWhileDowned)
                {
                    EnsureFirstPersonCamera(player);
                }

                HideUI();
            }
            catch (Exception ex)
            {
                FikaDownedSpectatorPlugin.Logger.LogError("Error in HandleToggleDownedPrefix: " + ex);
            }
        }

        internal void HandleToggleDownedPostfix(FikaPlayer player, bool downed)
        {
            try
            {
                if (player == null || !player.IsYourPlayer || downed)
                {
                    return;
                }

                if (_usedSpectateWhileDowned)
                {
                    _usedSpectateWhileDowned = false;
                    EnsureFirstPersonCamera(player);

                    var effects = GetEffectsController();
                    effects?.DeathFade?.DisableEffect();
                    effects?._fastBlur?.Reset();

                    player.ForceInteractionsChanged();
                    FikaDownedSpectatorPlugin.Logger.LogInfo("Post-revive first-person camera and interactions verified.");
                }

                HideUI();
            }
            catch (Exception ex)
            {
                FikaDownedSpectatorPlugin.Logger.LogError("Error in HandleToggleDownedPostfix: " + ex);
            }
        }

        private void OnPlayerDownedChanged(FikaPlayer changedPlayer, bool downed)
        {
            try
            {
                if (changedPlayer == null || !changedPlayer.IsYourPlayer)
                {
                    return;
                }

                if (!downed)
                {
                    _isBeingRevived = false;
                    if (_isSpectatingWhileDowned)
                    {
                        FikaDownedSpectatorPlugin.Logger.LogInfo("OnPlayerDownedChanged(false) received while spectating; restoring camera synchronously.");
                        var fcc = Singleton<FreeCameraController>.Instantiated ? Singleton<FreeCameraController>.Instance : null;
                        ExitSpectating(fcc, changedPlayer, restoringForRevive: true);
                    }
                    HideUI();
                }
            }
            catch (Exception ex)
            {
                FikaDownedSpectatorPlugin.Logger.LogError("Error in OnPlayerDownedChanged: " + ex);
            }
        }

        private static FikaPlayer GetLocalPlayer()
        {
            return Singleton<GameWorld>.Instance.MainPlayer as FikaPlayer;
        }

        // Fika keeps Downed set after bleeding out, but only a dead player has a corpse
        private static bool IsDead(FikaPlayer player)
        {
            return player.Corpse != null;
        }

        // The camera's death effects live on EmptyEffectController in SPT 5.0's render stack.
        private static EmptyEffectController GetEffectsController()
        {
            return CameraManager.Instance?.EffectsController?.TryCast<EmptyEffectController>();
        }

        private static void EnsureFirstPersonCamera(FikaPlayer player)
        {
            if (player == null)
            {
                return;
            }

            var gamePlayerOwner = player.GetComponentInChildren<GamePlayerOwner>();
            if (gamePlayerOwner != null && !gamePlayerOwner.enabled)
            {
                gamePlayerOwner.enabled = true;
            }

            var cameraController = player.GetComponent<PlayerCameraController>();
            if (cameraController != null)
            {
                cameraController.ExternalControl = false;
            }

            player.PointOfView = EPointOfView.FirstPerson;
            if (player.PlayerBody != null)
            {
                player.PlayerBody.PointOfView.Value = EPointOfView.FirstPerson;
            }

            if (cameraController != null)
            {
                cameraController.UpdatePointOfView();
            }

            if (Singleton<BetterAudio>.Instantiated)
            {
                Singleton<BetterAudio>.Instance.TransitToEnvironment(player.Environment);
            }
        }

        private void EnterSpectating(FreeCameraController fcc, FikaPlayer player)
        {
            try
            {
                _isSpectatingWhileDowned = true;
                _usedSpectateWhileDowned = true;

                // 1. Toggle Fika's Spectate Camera
                fcc.ToggleSpectateCamera();

                // 2. Disable DeathFade and downed FastBlur effects on the camera
                var effects = GetEffectsController();
                effects?.DeathFade?.DisableEffect();
                effects?._fastBlur?.Reset();

                // 3. Ensure Preloader black image is completely transparent
                if (PreloaderUI.Instantiated && PreloaderUI.Instance != null)
                {
                    PreloaderUI.Instance.SetBlackImageAlpha(0f);
                }

                // 4. Restore FOV if clamped
                Camera mainCam = fcc.CameraMain != null ? fcc.CameraMain : Camera.main;
                if (mainCam != null && mainCam.fieldOfView < 40f)
                {
                    mainCam.fieldOfView = 75f;
                }

                FikaDownedSpectatorPlugin.Logger.LogInfo("Entered Downed Spectator Mode cleanly!");
            }
            catch (Exception ex)
            {
                FikaDownedSpectatorPlugin.Logger.LogError("Error entering spectate mode: " + ex);
                _isSpectatingWhileDowned = false;
            }
        }

        private void ExitSpectating(FreeCameraController fcc, FikaPlayer player, bool restoringForRevive = false)
        {
            try
            {
                _isSpectatingWhileDowned = false;

                // 1. Return to first person. ToggleCamera would enter free cam if Fika's camera is already off.
                if (fcc != null && fcc.IsScriptActive)
                {
                    fcc.ToggleCamera();
                }

                // 2. Explicitly ensure GamePlayerOwner, ExternalControl, PlayerBody POV, and audio environment are restored.
                EnsureFirstPersonCamera(player);

                // 3. If still downed (and not completing revive), re-enable natural downed screen effects.
                var effects = GetEffectsController();
                if (!restoringForRevive && player != null && player.Downed)
                {
                    effects?.DeathFade?.EnableEffect();
                    effects?._fastBlur?.Die();

                    // Keep PreloaderUI black curtain at 0 alpha so it NEVER blocks our UI!
                    if (PreloaderUI.Instantiated && PreloaderUI.Instance != null)
                    {
                        PreloaderUI.Instance.SetBlackImageAlpha(0f);
                    }
                }
                else
                {
                    effects?.DeathFade?.DisableEffect();
                    effects?._fastBlur?.Reset();
                }

                // 4. Refresh UI (keep hidden while being revived or after revive)
                if (restoringForRevive || _isBeingRevived || player == null || !player.Downed)
                {
                    HideUI();
                }
                else
                {
                    UpdateUI();
                }

                FikaDownedSpectatorPlugin.Logger.LogInfo("Exited Downed Spectator Mode.");
            }
            catch (Exception ex)
            {
                FikaDownedSpectatorPlugin.Logger.LogError("Error exiting spectate mode: " + ex);
            }
        }

        #region Native Tarkov TextMeshPro UI

        private TMP_FontAsset GetTarkovBenderFont()
        {
            if (_cachedBenderFont != null) return _cachedBenderFont;

            try
            {
                // 1. Check default font asset in TMP_Settings
                if (TMP_Settings.defaultFontAsset != null)
                {
                    _cachedBenderFont = TMP_Settings.defaultFontAsset;
                    return _cachedBenderFont;
                }

                // 2. Check any TextMeshProUGUI under PreloaderUI
                if (PreloaderUI.Instantiated && PreloaderUI.Instance != null)
                {
                    var anyTmp = PreloaderUI.Instance.GetComponentInChildren<TextMeshProUGUI>();
                    if (anyTmp != null && anyTmp.font != null)
                    {
                        _cachedBenderFont = anyTmp.font;
                        return _cachedBenderFont;
                    }
                }

                // 3. Scan loaded TMP_FontAsset objects for Bender
                var fonts = Resources.FindObjectsOfTypeAll<TMP_FontAsset>();
                if (fonts != null)
                {
                    foreach (var f in fonts)
                    {
                        if (f != null && !string.IsNullOrEmpty(f.name))
                        {
                            string n = f.name.ToLower();
                            if (n.Contains("bender"))
                            {
                                _cachedBenderFont = f;
                                return _cachedBenderFont;
                            }
                        }
                    }
                }
            }
            catch { }

            return null;
        }

        private void EnsureUIInitialized()
        {
            if (_uiRoot != null) return;
            if (!PreloaderUI.Instantiated || PreloaderUI.Instance == null) return;

            try
            {
                // Create root GameObject
                _uiRoot = new GameObject("FikaDownedSpectatorUI");
                _uiRoot.layer = LayerMask.NameToLayer("UI");

                // Attach to Tarkov's main Preloader canvas children container
                PreloaderUI.Instance.SetCanvasAsParent(_uiRoot);
                _uiRoot.transform.SetAsLastSibling();

                // Setup RectTransform
                _uiRect = _uiRoot.GetComponent<RectTransform>();
                if (_uiRect == null)
                {
                    _uiRect = _uiRoot.AddComponent<RectTransform>();
                }
                ApplyUIPosition();

                // Setup tactical dark background image
                _bgImage = _uiRoot.GetComponent<Image>();
                if (_bgImage == null)
                {
                    _bgImage = _uiRoot.AddComponent<Image>();
                }
                _bgImage.color = new Color(0.05f, 0.06f, 0.07f, 0.88f);
                _bgImage.raycastTarget = false;

                // Create text container
                GameObject textObj = new GameObject("Label");
                textObj.transform.SetParent(_uiRoot.transform, false);

                _textRect = textObj.GetComponent<RectTransform>();
                if (_textRect == null)
                {
                    _textRect = textObj.AddComponent<RectTransform>();
                }
                _textRect.anchorMin = Vector2.zero;
                _textRect.anchorMax = Vector2.one;
                _textRect.offsetMin = Vector2.zero;
                _textRect.offsetMax = Vector2.zero;
                _textRect.pivot = new Vector2(0.5f, 0.5f);

                // Setup TextMeshProUGUI with Tarkov Bender font
                _tmpText = textObj.AddComponent<TextMeshProUGUI>();
                _tmpText.horizontalAlignment = HorizontalAlignmentOptions.Center;
                _tmpText.verticalAlignment = VerticalAlignmentOptions.Middle;
                _tmpText.fontSize = 17f;
                _tmpText.characterSpacing = 2f;
                _tmpText.richText = true;
                _tmpText.raycastTarget = false;

                var font = GetTarkovBenderFont();
                if (font != null)
                {
                    _tmpText.font = font;
                    if (font.material != null)
                    {
                        _tmpText.fontSharedMaterial = font.material;
                    }
                }

                _uiRoot.SetActive(false);
                FikaDownedSpectatorPlugin.Logger.LogInfo("FikaDownedSpectator native UI initialized successfully!");
            }
            catch (Exception ex)
            {
                FikaDownedSpectatorPlugin.Logger.LogError("Failed to initialize native Tarkov UI: " + ex);
                _uiRoot = null;
            }
        }

        private void ApplyUIPosition()
        {
            if (_uiRect == null) return;

            string pos = FikaDownedSpectatorPlugin.UIPosition.Value != null ? FikaDownedSpectatorPlugin.UIPosition.Value.Trim().ToLower() : "top";
            float offset = FikaDownedSpectatorPlugin.VerticalOffset.Value;

            if (pos == "center")
            {
                _uiRect.anchorMin = new Vector2(0.5f, 0.5f);
                _uiRect.anchorMax = new Vector2(0.5f, 0.5f);
                _uiRect.pivot = new Vector2(0.5f, 0.5f);
                _uiRect.anchoredPosition = new Vector2(0f, offset);
            }
            else if (pos == "uppercenter")
            {
                _uiRect.anchorMin = new Vector2(0.5f, 0.5f);
                _uiRect.anchorMax = new Vector2(0.5f, 0.5f);
                _uiRect.pivot = new Vector2(0.5f, 0.5f);
                _uiRect.anchoredPosition = new Vector2(0f, offset <= -70f ? 160f : offset);
            }
            else // "Top" (default - completely clear of bottom timer!)
            {
                _uiRect.anchorMin = new Vector2(0.5f, 1f);
                _uiRect.anchorMax = new Vector2(0.5f, 1f);
                _uiRect.pivot = new Vector2(0.5f, 1f);
                _uiRect.anchoredPosition = new Vector2(0f, offset > 0f ? -75f : offset);
            }
        }

        private void UpdateUI()
        {
            if (!FikaDownedSpectatorPlugin.ShowOverlayInfo.Value)
            {
                HideUI();
                return;
            }

            EnsureUIInitialized();

            if (_uiRoot == null || _tmpText == null || _uiRect == null) return;

            // Ensure UI stays on top of any newly activated elements
            _uiRoot.transform.SetAsLastSibling();

            ApplyUIPosition();

            string text;
            if (_isSpectatingWhileDowned)
            {
                // Spectating Active Banner
                text = string.Format(
                    "<color=#38E07B><b>● LIVE SPECTATING</b></color>   <color=#4B5563>|</color>   <color=#E1DFD6>Watching Teammate</color>   <color=#4B5563>|</color>   <color=#E5B358><b>[ {0} ]</b></color> <color=#E1DFD6>Return to Body</color>   <color=#4B5563>|</color>   <color=#9CA3AF>LMB / RMB: Switch</color>",
                    FikaDownedSpectatorPlugin.ToggleKey.Value.MainKey
                );
            }
            else
            {
                // Downed Prompt Banner (Always visible on top of black screen, zero overlap with bottom seconds!)
                text = string.Format(
                    "<color=#E5B358><b>[ {0} ]</b></color>  <color=#E1DFD6>SPECTATE TEAMMATES</color>",
                    FikaDownedSpectatorPlugin.ToggleKey.Value.MainKey
                );
            }

            _tmpText.text = text;
            _tmpText.horizontalAlignment = HorizontalAlignmentOptions.Center;
            _tmpText.verticalAlignment = VerticalAlignmentOptions.Middle;
            _tmpText.ForceMeshUpdate();

            // Auto-fit box width to text with exactly 28px symmetrical padding on each side
            float boxWidth = Mathf.Max(_tmpText.preferredWidth + 56f, 360f);
            _uiRect.sizeDelta = new Vector2(boxWidth, 38f);

            // Ensure child textRect matches _uiRect size perfectly with zero offset
            if (_textRect != null)
            {
                _textRect.anchorMin = Vector2.zero;
                _textRect.anchorMax = Vector2.one;
                _textRect.offsetMin = Vector2.zero;
                _textRect.offsetMax = Vector2.zero;
            }

            if (!_uiRoot.activeSelf)
            {
                _uiRoot.SetActive(true);
            }
        }

        private void HideUI()
        {
            if (_uiRoot != null && _uiRoot.activeSelf)
            {
                _uiRoot.SetActive(false);
            }
        }

        private void OnDestroy()
        {
            FikaPlayer.OnPlayerDownedChanged -= OnPlayerDownedChanged;
            if (Instance == this)
            {
                Instance = null;
            }

            if (_uiRoot != null)
            {
                Destroy(_uiRoot);
                _uiRoot = null;
            }
        }

        #endregion

        #region IMGUI Fallback

        private void OnGUI()
        {
            if (!FikaDownedSpectatorPlugin.ShowOverlayInfo.Value) return;
            if (_isBeingRevived) return;

            // If native UGUI is active and rendering, we do not need IMGUI
            if (_uiRoot != null && _uiRoot.activeSelf) return;

            // Failsafe: If UGUI was not active, display via IMGUI so the player is never left without text
            if (!Singleton<GameWorld>.Instantiated || !Singleton<FreeCameraController>.Instantiated) return;
            var fcc = Singleton<FreeCameraController>.Instance;
            if (fcc == null) return;
            var player = GetLocalPlayer();
            if (player == null || !player.Downed || IsDead(player)) return;

            string text = _isSpectatingWhileDowned
                ? string.Format("[ LIVE SPECTATING ]  Watching Teammate  |  [{0}] Return to Body  |  LMB/RMB: Switch", FikaDownedSpectatorPlugin.ToggleKey.Value.MainKey)
                : string.Format("[ {0} ]  SPECTATE TEAMMATES", FikaDownedSpectatorPlugin.ToggleKey.Value.MainKey);

            float width = _isSpectatingWhileDowned ? 720f : 440f;
            float height = 34f;
            float x = (Screen.width - width) / 2f;
            float y = 50f;

            GUI.Box(new Rect(x, y, width, height), text);
        }

        #endregion
    }
}
