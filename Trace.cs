using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using UnityEngine;

namespace NeedleUpthrow
{
    /// <summary>
    /// Диагностика: после начала броска иглы 1.5 секунды пишет в лог каждый кадр (позиция героя, скорость,
    /// название текущей анимации) и каждый переход состояний ЛЮБОГО автомата героя. Нужно, чтобы найти,
    /// что именно толкает Hornet вбок после холостого броска. Ничего в игре не меняет.
    /// </summary>
    internal static class Trace
    {
        private const float Window = 1.5f;
        private static float _until = -1f;
        private static float _start;
        private static int _frames;
        private static string _lastClip;
        private static readonly Dictionary<object, string> _fsmNames = new Dictionary<object, string>();
        private static HeroController _mapHero;

        internal static bool Active => Plugin.TraceEnabled != null && Plugin.TraceEnabled.Value && Time.unscaledTime < _until;

        internal static void Begin(string why)
        {
            if (Plugin.TraceEnabled == null || !Plugin.TraceEnabled.Value) return;
            _start = Time.unscaledTime;
            _until = _start + Window;
            _frames = 0;
            MapFsms();
            Plugin.Log.LogInfo($"[Trace] ---- start ({why}) ----");
        }

        private static void MapFsms()
        {
            var hero = Plugin.Hero;
            if (hero == null) return;
            if (ReferenceEquals(hero, _mapHero) && _fsmNames.Count > 0) return;
            _mapHero = hero;
            _fsmNames.Clear();
            var pm = AccessTools_Type("PlayMakerFSM");
            if (pm == null) return;
            var pName = pm.GetProperty("FsmName");
            var pFsm = pm.GetProperty("Fsm");
            foreach (var c in hero.GetComponents(pm))
            {
                var fsm = pFsm.GetValue(c, null);
                if (fsm != null) _fsmNames[fsm] = pName.GetValue(c, null) as string;
            }
        }

        private static Type AccessTools_Type(string n) => HarmonyLib.AccessTools.TypeByName(n);

        /// <summary>Вызывается из HarpoonProbe.Postfix для чужих автоматов.</summary>
        internal static void OnOtherState(object fsm, string state)
        {
            if (!Active) return;
            string name;
            if (!_fsmNames.TryGetValue(fsm, out name)) return;
            if (name == "Harpoon Dash") return;
            Plugin.Log.LogInfo($"[Trace] +{Time.unscaledTime - _start:F2}s fsm '{name}' state '{state}'");
        }

        private static string _lastNeedle;

        /// <summary>Игла и нить: положение, поворот, масштаб и мировые границы (чтобы сверить с платформой).</summary>
        private static void TraceNeedle(HeroController hero)
        {
            var n = UpThrow.Needle(hero);
            if (n == null || !n.gameObject.activeInHierarchy) return;
            var th = n.Find("Thread");
            string ns = Bounds(n), ts = th != null && th.gameObject.activeInHierarchy ? Bounds(th) : "off";
            string line = $"needle pos=({n.position.x:F2},{n.position.y:F2}) rotZ={n.eulerAngles.z:F0} scaleX={n.localScale.x:F1} bounds[{ns}] thread[{ts}]";
            if (line == _lastNeedle) return;
            _lastNeedle = line;
            Plugin.Log.LogInfo($"[Trace] +{Time.unscaledTime - _start:F2}s {line}");
        }

        private static string Bounds(Transform t)
        {
            var r = t.GetComponent<Renderer>();
            if (r == null || !r.enabled) return "no renderer";
            var b = r.bounds;
            return $"x {b.min.x:F2}..{b.max.x:F2} y {b.min.y:F2}..{b.max.y:F2}";
        }

        private static PropertyInfo _vel;
        private static Type _rbType;

        internal static void Tick()
        {
            if (!Active) return;
            var hero = Plugin.Hero;
            if (hero == null) return;
            try
            {
                _vel = UpThrow.VelocityProp(out _rbType);
                var rb = _rbType != null ? hero.GetComponent(_rbType) : null;
                var v = rb != null && _vel != null ? (Vector2)_vel.GetValue(rb, null) : Vector2.zero;
                var p = hero.transform.position;
                _frames++;
                TraceNeedle(hero);
                var cn = UpPose.ClipName(hero);
                if (cn != _lastClip) { _lastClip = cn; Plugin.Log.LogInfo($"[Trace] +{Time.unscaledTime - _start:F2}s clip '{cn}'"); }
                Plugin.Log.LogInfo($"[Trace] +{Time.unscaledTime - _start:F2}s pos=({p.x:F2},{p.y:F2}) vel=({v.x:F1},{v.y:F1}) " +
                                   $"scaleX={hero.transform.localScale.x:F0} whiff={UpThrow.Whiff} active={UpThrow.Active}");
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("Trace tick failed: " + e.Message);
                _until = -1f;
            }
        }
    }
}
