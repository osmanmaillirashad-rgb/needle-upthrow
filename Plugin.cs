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
    /// Сейчас в моде только разведка (<see cref="Recon"/> и <see cref="HarpoonProbe"/>): мод выгружает в файл
    /// устройство автомата "Harpoon Dash", объекты броска, слои и анимации Hornet, а в лог пишет,
    /// что происходит при броске иглы. Игру он не меняет.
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
        internal static ConfigEntry<bool> ProbeEnabled;
        internal static ConfigEntry<bool> TraceEnabled;
        internal static ConfigEntry<bool> UpEnabled;
        internal static ConfigEntry<bool> UpPoses;
        internal static ConfigEntry<float> UpAngle, UpOffsetX, UpOffsetY;
        internal static ConfigEntry<bool> FramesExport, FramesForce;
        internal static ConfigEntry<string> FramesClips, FramesLibrary;
        internal static ConfigEntry<float> FramesScale;
        internal static ConfigEntry<float> UpRange;
        internal static ConfigEntry<float> UpWidth;
        internal static ConfigEntry<bool> UpWhiff, SoarPoses, SoarMirror, BouncePose;
        internal static ConfigEntry<float> UpNeedleGap, BounceInvuln;
        internal static ConfigEntry<float> SoarOffsetY;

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
            ReconFsmNames = Config.Bind("Recon", "FsmNames", "",
                "Автоматы Hornet (через запятую), которые выгружаются целиком: состояния, действия, переходы. " +
                "Список всех остальных автоматов выгружается кратко.");
            ReconClipFilter = Config.Bind("Recon", "ClipFilter", "harpoon,needle,throw,look,up",
                "Анимации, у которых в названии есть любое из этих слов (через запятую, без учёта регистра), " +
                "выгружаются покадрово с названиями спрайтов. Остальные только списком.");
            ReconDelay = Config.Bind("Recon", "DelaySeconds", 3f,
                "Сколько секунд ждать после появления героя, прежде чем выгружать (автоматы должны успеть загрузиться).");

            TraceEnabled = Config.Bind("Debug", "TraceThrow", true,
                "Log hero position, velocity and every hero FSM state for 1.5 s after each needle throw (diagnostics).");
            ProbeEnabled = Config.Bind("Recon", "LogHarpoon", true,
                "Писать в лог каждый переход автомата броска иглы, нажатие «вверх» и результат луча вверх. " +
                "Нужно только для разработки.");

            UpEnabled = Config.Bind("Upthrow", "Enabled", true,
                "Бросок иглы вверх: если при броске зажата «вверх» и над головой есть враг, игла летит к нему.");
            UpPoses = Config.Bind("Upthrow", "Poses", true,
                "Рисовать Hornet в броске, рывке и ловле повёрнутыми на 90° родными кадрами (головой вверх). " +
                "Выключено: родные горизонтальные позы.");
            UpAngle = Config.Bind("Upthrow", "PoseAngle", 90f,
                "Угол поворота поз в градусах по часовой стрелке (90 = голова влево становится головой вверх).");
            UpOffsetX = Config.Bind("Upthrow", "PoseOffsetX", 0f, "Сдвиг поз по X (в единицах игры, до зеркала).");
            UpOffsetY = Config.Bind("Upthrow", "PoseOffsetY", 0f, "Сдвиг поз по Y (в единицах игры).");
            UpRange = Config.Bind("Upthrow", "Range", 9f,
                "Дальность броска вверх (обычный бросок иглы вбок примерно 9,25).");
            UpWidth = Config.Bind("Upthrow", "Width", 2.6f,
                "Ширина полосы над головой, в которой ищется враг. Шире, потому что летающие враги дёргаются. " +
                "Зона урона рывка вверх растягивается на ту же ширину.");
            SoarPoses = Config.Bind("Upthrow", "SoarPoses", true,
                "Позы броска вверх берутся из родной анимации Silk Soar (Super Jump): замах, бросок, полёт, ловля. " +
                "Выключено: родные горизонтальные позы, повёрнутые на 90°.");
            SoarOffsetY = Config.Bind("Upthrow", "SoarOffsetY", 0f, "Сдвиг поз Silk Soar по Y.");
            UpNeedleGap = Config.Bind("Upthrow", "NeedleGap", 0.1f,
                "Зазор между верхом иглы и низом платформы при холостом броске (игла не заходит в платформу).");
            BouncePose = Config.Bind("Upthrow", "BouncePose", true,
                "После попадания вверх вместо родного горизонтального кувырка показывать позу Silk Soar «удар о потолок».");
            BounceInvuln = Config.Bind("Upthrow", "BounceInvulnerability", 0.4f,
                "Сколько секунд после попадания иглой вверх Hornet не получает контактный урон от врагов " +
                "(пока её подбрасывает и управления нет). Шипы, кислота и прочие ловушки ранят как обычно. 0 = выключено.");
            SoarMirror = Config.Bind("Upthrow", "SoarMirror", false, "Отразить позы Silk Soar, если они смотрят не туда.");
            UpWhiff = Config.Bind("Upthrow", "Whiff", true,
                "Бросок вверх без врага над головой: игла летит вверх и возвращается, Hornet на месте не подтягивается. " +
                "Выключено: без врага бросок обычный, горизонтальный.");

            FramesExport = Config.Bind("Frames", "Export", true,
                "Один раз выгрузить кадры анимаций Hornet в PNG, папка BepInEx\\needle-upthrow-frames. " +
                "Это графика игры, она только для вдохновения и в репозиторий и в архив мода не попадает.");
            FramesForce = Config.Bind("Frames", "Force", false,
                "Выгрузить заново, даже если папка уже есть (старые PNG удаляются).");
            FramesClips = Config.Bind("Frames", "ClipsSoar",
                "Super Jump Antic,Super Jump Antic Cancel,Super Jump Jump Antic,Super Jump Throw,Super Jump Throw Wait,Super Jump Loop,Super Jump Loop Cancel,Super Jump Fall,Super Jump Hit Roof,Super Jump Catch Cancel,Super Jump Thread,Super Jump Thread Loop,Super Jump Antic Effect,Super Jump Antic Effect End,Updraft Rise,Updraft Shoot",
                "Какие анимации выгружать (названия клипов через запятую).");
            FramesLibrary = Config.Bind("Frames", "LibraryFilter", "",
                "Из какой библиотеки анимаций брать клипы (пусто: из всех).");
            FramesScale = Config.Bind("Frames", "Scale", 1f,
                "Во сколько раз увеличить кадры при выгрузке (1 = родной размер игры).");

            var harmony = new Harmony(PluginInfo.Guid);
            harmony.PatchAll();
            HarpoonProbe.Apply(harmony);
            UpThrow.Apply(harmony);

            Logger.LogInfo($"{PluginInfo.Name} {PluginInfo.Version} loaded");
        }

        private bool _framesDone;

        private void LateUpdate()
        {
            UpPose.Tick();
            UpThrow.Tick();
            Trace.Tick();
        }

        private void Update()
        {
            if (Hero == null) return;
            if (_heroSeenAt < 0f) _heroSeenAt = Time.unscaledTime;
            if (Time.unscaledTime - _heroSeenAt < ReconDelay.Value) return;

            if (!_reconDone && ReconEnabled.Value)
            {
                _reconDone = true;
                try { Recon.Run(Hero); }
                catch (Exception e) { Log.LogError("Recon failed: " + e); }
            }
            if (!_framesDone && FramesExport.Value)
            {
                _framesDone = true;
                try { FrameExport.Run(Hero); }
                catch (Exception e) { Log.LogError("Frame export failed: " + e); }
            }
        }
    }

    internal static class PluginInfo
    {
        public const string Guid = "silksong.needleupthrow";
        public const string Name = "Needle Upthrow";
        public const string Version = "0.9.2";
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
