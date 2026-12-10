using System;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace NeedleUpthrow
{
    /// <summary>
    /// Needle Upthrow: новый приём для Hornet, бросок иглы вверх.
    /// Сейчас в моде только разведка (<see cref="Recon"/>): он выгружает в файл устройство
    /// автомата "Harpoon Dash" и анимации Hornet, чтобы понять, как встроить новый бросок.
    /// </summary>
    [BepInPlugin(PluginInfo.Guid, PluginInfo.Name, PluginInfo.Version)]
    public class Plugin : BaseUnityPlugin
    {
        internal static ManualLogSource Log;
        internal static HeroController Hero;

        internal static ConfigEntry<bool> VerboseLog;
        internal static ConfigEntry<bool> ReconEnabled;
        internal static ConfigEntry<string> ReconFsmNames;
        internal static ConfigEntry<string> ReconClipFilter;
        internal static ConfigEntry<float> ReconDelay;

        private bool _reconDone;
        private float _heroSeenAt = -1f;

        internal static void Dbg(string message)
        {
            if (VerboseLog != null && VerboseLog.Value) Log.LogInfo(message);
        }

        private void Awake()
        {
            Log = Logger;

            VerboseLog = Config.Bind("Debug", "VerboseLog", false,
                "Подробный лог для отчётов о багах.");
            ReconEnabled = Config.Bind("Recon", "Enabled", true,
                "Разведка: один раз за запуск игры выгрузить в файл BepInEx\\needle-upthrow-recon.txt " +
                "устройство автоматов Hornet и список её анимаций. Нужна только для разработки.");
            ReconFsmNames = Config.Bind("Recon", "FsmNames", "Harpoon Dash",
                "Автоматы Hornet (через запятую), которые выгружаются целиком: состояния, действия, переходы. " +
                "Список всех остальных автоматов выгружается кратко.");
            ReconClipFilter = Config.Bind("Recon", "ClipFilter", "harpoon,needle,throw,look,up",
                "Анимации, у которых в названии есть любое из этих слов (через запятую, без учёта регистра), " +
                "выгружаются покадрово с названиями спрайтов. Остальные только списком.");
            ReconDelay = Config.Bind("Recon", "DelaySeconds", 3f,
                "Сколько секунд ждать после появления героя, прежде чем выгружать (автоматы должны успеть загрузиться).");

            var harmony = new Harmony(PluginInfo.Guid);
            harmony.PatchAll();

            Logger.LogInfo($"{PluginInfo.Name} {PluginInfo.Version} loaded");
        }

        private void Update()
        {
            if (_reconDone || !ReconEnabled.Value || Hero == null) return;
            if (_heroSeenAt < 0f) _heroSeenAt = Time.unscaledTime;
            if (Time.unscaledTime - _heroSeenAt < ReconDelay.Value) return;
            _reconDone = true;
            try
            {
                Recon.Run(Hero);
            }
            catch (Exception e)
            {
                Log.LogError("Recon failed: " + e);
            }
        }
    }

    internal static class PluginInfo
    {
        public const string Guid = "silksong.needleupthrow";
        public const string Name = "Needle Upthrow";
        public const string Version = "0.1.0";
    }

    /// <summary>Запоминает героя: HeroController.Update вызывается каждый кадр, пока герой в игре.</summary>
    [HarmonyPatch(typeof(HeroController), "Update")]
    internal static class HeroTracker
    {
        [HarmonyPostfix]
        private static void Postfix(HeroController __instance)
        {
            Plugin.Hero = __instance;
        }
    }
}
