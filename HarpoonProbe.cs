using System;
using System.Linq;
using System.Reflection;
using System.Text;
using HarmonyLib;
using UnityEngine;

namespace NeedleUpthrow
{
    /// <summary>
    /// Пробник: пишет в лог каждый переход автомата "Harpoon Dash" и, на старте броска, зажата ли
    /// кнопка «вверх». Заодно бросает луч вверх и пишет, во что он попал, чтобы узнать слои врагов
    /// и дальность. Ничего в игре не меняет.
    /// </summary>
    internal static class HarpoonProbe
    {
        private const string FsmName = "Harpoon Dash";
        private static Type _pmType;
        private static PropertyInfo _pmFsmName, _pmFsm, _stateName;
        private static object _fsm;
        private static HeroController _fsmHero;

        internal static void Apply(Harmony harmony)
        {
            var fsmType = AccessTools.TypeByName("HutongGames.PlayMaker.Fsm");
            var stateType = AccessTools.TypeByName("HutongGames.PlayMaker.FsmState");
            _pmType = AccessTools.TypeByName("PlayMakerFSM");
            if (fsmType == null || stateType == null || _pmType == null)
            {
                Plugin.Log.LogWarning("HarpoonProbe: PlayMaker types not found");
                return;
            }
            _pmFsmName = AccessTools.Property(_pmType, "FsmName");
            _pmFsm = AccessTools.Property(_pmType, "Fsm");
            _stateName = AccessTools.Property(stateType, "Name");
            var target = AccessTools.Method(fsmType, "EnterState", new[] { stateType });
            if (target == null || _pmFsmName == null || _pmFsm == null || _stateName == null)
            {
                Plugin.Log.LogWarning("HarpoonProbe: Fsm.EnterState or properties not found");
                return;
            }
            harmony.Patch(target, postfix: new HarmonyMethod(typeof(HarpoonProbe).GetMethod(nameof(Postfix),
                BindingFlags.NonPublic | BindingFlags.Static)));
        }

        private static void FindFsm()
        {
            var hero = Plugin.Hero;
            if (hero == null) return;
            if (ReferenceEquals(hero, _fsmHero) && _fsm != null) return;
            _fsmHero = hero;
            _fsm = null;
            foreach (var c in hero.GetComponents(_pmType))
                if (_pmFsmName.GetValue(c, null) as string == FsmName) _fsm = _pmFsm.GetValue(c, null);
        }

        internal static object CurrentFsm { get { FindFsm(); return _fsm; } }

        internal static bool IsHarpoonFsm(object fsm)
        {
            FindFsm();
            return fsm != null && _fsm != null && ReferenceEquals(fsm, _fsm);
        }

        private static void Postfix(object __instance, object state)
        {
            try
            {
                if (state == null) return;
                FindFsm();
                if (_fsm == null) return;
                if (!ReferenceEquals(__instance, _fsm))
                {
                    if (Trace.Active) Trace.OnOtherState(__instance, _stateName.GetValue(state, null) as string);
                    return;
                }
                string name = _stateName.GetValue(state, null) as string;
                if (name == "Antic") Trace.Begin("Antic");
                UpThrow.OnState(name);
                if (!Plugin.ProbeEnabled.Value) return;
                Plugin.Log.LogInfo($"[Harpoon] t={Time.time:F2} state '{name}'");
                if (name == "Antic") LogInput("Antic");
                if (name == "Dir") ProbeUp();
            }
            catch (Exception e)
            {
                Plugin.Log.LogError("HarpoonProbe: " + e);
            }
        }

        // ---------- ввод ----------

        private static bool Pressed(string action)
        {
            try
            {
                var ih = InputHandler.Instance;
                if (ih == null) return false;
                var actions = ih.inputActions;
                var pa = actions.GetType().GetField(action, BindingFlags.Public | BindingFlags.Instance)?.GetValue(actions);
                if (pa == null) return false;
                var p = pa.GetType().GetProperty("IsPressed", BindingFlags.Public | BindingFlags.Instance);
                return p != null && (bool)p.GetValue(pa, null);
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("Input read failed for " + action + ": " + e.Message);
                return false;
            }
        }

        internal static bool UpHeld() => Pressed("Up") || Pressed("RsUp");

        private static void LogInput(string where)
        {
            Plugin.Log.LogInfo($"[Harpoon] {where}: up={Pressed("Up")} rsUp={Pressed("RsUp")} down={Pressed("Down")} " +
                               $"left={Pressed("Left")} right={Pressed("Right")}");
        }

        // ---------- луч вверх ----------

        private static MethodInfo _raycastAll;
        private static Type _hitType;

        private static void ProbeUp()
        {
            LogInput("Dir");
            var hero = Plugin.Hero;
            if (hero == null) return;
            if (_raycastAll == null)
            {
                var phys = AccessTools.TypeByName("UnityEngine.Physics2D");
                _hitType = AccessTools.TypeByName("UnityEngine.RaycastHit2D");
                _raycastAll = phys?.GetMethod("RaycastAll",
                    new[] { typeof(Vector2), typeof(Vector2), typeof(float), typeof(int) });
                if (_raycastAll == null || _hitType == null)
                {
                    Plugin.Log.LogWarning("[Harpoon] Physics2D.RaycastAll not found");
                    return;
                }
            }
            Vector2 origin = (Vector2)hero.transform.position + new Vector2(0f, 0.5f);
            var hits = (Array)_raycastAll.Invoke(null, new object[] { origin, Vector2.up, 14f, ~0 });
            var sb = new StringBuilder($"[Harpoon] ray up from {origin}: {hits.Length} hits");
            int n = 0;
            foreach (var h in hits.Cast<object>().OrderBy(x => (float)_hitType.GetProperty("distance").GetValue(x, null)))
            {
                if (++n > 12) break;
                var col = _hitType.GetProperty("collider").GetValue(h, null) as Component;
                if (col == null) continue;
                float dist = (float)_hitType.GetProperty("distance").GetValue(h, null);
                bool trig = (bool)col.GetType().GetProperty("isTrigger").GetValue(col, null);
                var go = col.gameObject;
                sb.Append($"\n    {dist:F2}  '{go.name}' layer={go.layer}({LayerMask.LayerToName(go.layer)}) tag={go.tag} trigger={trig} hm={(go.GetComponentInParent<HealthManager>() != null)}");
            }
            Plugin.Log.LogInfo(sb.ToString());
        }
    }
}
