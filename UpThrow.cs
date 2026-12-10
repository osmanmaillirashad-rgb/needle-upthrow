using System;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace NeedleUpthrow
{
    /// <summary>
    /// Бросок иглы вверх. Игра сама ищет врага для броска в состояниях "Ring Check L/R" действием
    /// HarpoonDashRayCheck (луч строго вбок). Мы подменяем это действие: если зажата «вверх» и над
    /// головой есть враг, подставляем его игре как найденную цель и дальше всё идёт по штатному пути
    /// (бросок, рывок к игле, удар, отскок). Горизонтальные места обходим:
    ///  - угол рывка (Travel Angle) ставим 90°;
    ///  - зону урона рывка и «разрыватель» поворачиваем вверх;
    ///  - иглу поворачиваем и ставим над Hornet;
    ///  - расстояние до иглы (GetXDistance) считаем по вертикали, иначе рывок кончился бы сразу.
    /// Если врага над головой нет, бросок остаётся обычным.
    /// </summary>
    internal static class UpThrow
    {
        private const int LayerTerrain = 8;
        private const int LayerEnemies = 11;
        private const float UpAngle = 90f;

        /// <summary>Идёт ли сейчас бросок вверх (с момента подмены поиска до начала следующего броска).</summary>
        internal static bool Active;
        /// <summary>С начала броска (замах) известно, что бросок будет вверх: над головой есть враг и зажата «вверх».</summary>
        internal static bool Intent;
        internal static bool WantsUpPose => Active || Intent;
        private static float _needleY;

        private static Type _fsmEventType;
        private static MethodInfo _fsmEvent, _finish, _raycastAll;
        private static PropertyInfo _actFsm;
        private static Type _hitType;

        internal static void Apply(Harmony harmony)
        {
            var rayType = AccessTools.TypeByName("HutongGames.PlayMaker.Actions.HarpoonDashRayCheck");
            var distType = AccessTools.TypeByName("HutongGames.PlayMaker.Actions.GetXDistance");
            _fsmEventType = AccessTools.TypeByName("HutongGames.PlayMaker.FsmEvent");
            var fsmType = AccessTools.TypeByName("HutongGames.PlayMaker.Fsm");
            var actType = AccessTools.TypeByName("HutongGames.PlayMaker.FsmStateAction");
            var phys = AccessTools.TypeByName("UnityEngine.Physics2D");
            _hitType = AccessTools.TypeByName("UnityEngine.RaycastHit2D");
            if (rayType == null || distType == null || _fsmEventType == null || fsmType == null || actType == null ||
                phys == null || _hitType == null)
            {
                Plugin.Log.LogWarning("UpThrow: needed game types not found, upward throw disabled");
                return;
            }
            _actFsm = AccessTools.Property(actType, "Fsm");
            _fsmEvent = fsmType.GetMethod("Event", new[] { _fsmEventType });
            _finish = actType.GetMethod("Finish", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            _raycastAll = phys.GetMethod("BoxCastAll",
                new[] { typeof(Vector2), typeof(Vector2), typeof(float), typeof(Vector2), typeof(float), typeof(int) });
            var onEnter = AccessTools.Method(rayType, "OnEnter");
            var doDist = AccessTools.Method(distType, "DoGetDistance");
            if (_actFsm == null || _fsmEvent == null || _finish == null || _raycastAll == null || onEnter == null || doDist == null)
            {
                Plugin.Log.LogWarning("UpThrow: needed methods not found, upward throw disabled");
                return;
            }
            harmony.Patch(onEnter, prefix: new HarmonyMethod(typeof(UpThrow).GetMethod(nameof(RayCheckPrefix),
                BindingFlags.NonPublic | BindingFlags.Static)));
            harmony.Patch(doDist, postfix: new HarmonyMethod(typeof(UpThrow).GetMethod(nameof(DistancePostfix),
                BindingFlags.NonPublic | BindingFlags.Static)));
        }

        // ---------- подмена поиска цели ----------

        private static bool RayCheckPrefix(object __instance)
        {
            try
            {
                if (!Plugin.UpEnabled.Value) return true;
                var hero = Plugin.Hero;
                if (hero == null) return true;
                var fsm = _actFsm.GetValue(__instance, null);
                if (!HarpoonProbe.IsHarpoonFsm(fsm) || !HarpoonProbe.UpHeld()) return true;

                if (!FindEnemyAbove(hero, out GameObject enemy, out float needleY, out string why))
                {
                    Plugin.Log.LogInfo("[Upthrow] no target above (" + why + "): normal throw");
                    Intent = false;
                    return true;
                }

                _needleY = needleY;
                var hit = new Vector2(hero.transform.position.x, needleY);
                SetValue(Field(__instance, "StoreHitObject"), enemy);
                SetValue(Field(__instance, "StoreHitPoint"), hit);
                SetFloatVar(fsm, "Travel Angle", UpAngle);
                SetDamageDirection(hero, UpAngle);
                Active = true;
                Plugin.Log.LogInfo($"[Upthrow] target '{enemy.name}', needle y={needleY:F2}");

                var ev = Field(__instance, "EnemyEvent");
                _fsmEvent.Invoke(fsm, new[] { ev });
                _finish.Invoke(__instance, null);
                return false;
            }
            catch (Exception e)
            {
                Plugin.Log.LogError("UpThrow prefix failed, falling back to normal throw: " + e);
                Active = false;
                return true;
            }
        }

        /// <summary>В начале броска (замах) смотрим, будет ли он вверх: нужно, чтобы замах уже был нарисован «вверх».</summary>
        private static bool GuessUp(HeroController hero)
        {
            try
            {
                return Plugin.UpEnabled.Value && HarpoonProbe.UpHeld() &&
                       FindEnemyAbove(hero, out _, out _, out _);
            }
            catch (Exception e)
            {
                Plugin.Dbg("[Upthrow] GuessUp failed: " + e.Message);
                return false;
            }
        }

        private static bool FindEnemyAbove(HeroController hero, out GameObject enemy, out float needleY, out string why)
        {
            enemy = null;
            needleY = 0f;
            why = "";
            Vector2 origin = (Vector2)hero.transform.position + new Vector2(0f, 0.5f);
            float range = Plugin.UpRange.Value;
            int mask = (1 << LayerTerrain) | (1 << LayerEnemies);
            var hits = (Array)_raycastAll.Invoke(null,
                new object[] { origin, new Vector2(Plugin.UpWidth.Value, 0.3f), 0f, Vector2.up, range, mask });

            var pDist = _hitType.GetProperty("distance");
            var pCol = _hitType.GetProperty("collider");
            foreach (var h in hits.Cast<object>().OrderBy(x => (float)pDist.GetValue(x, null)))
            {
                var col = pCol.GetValue(h, null) as Component;
                if (col == null) continue;
                var go = col.gameObject;
                float dist = (float)pDist.GetValue(h, null);
                if (go.layer == LayerTerrain)
                {
                    bool trig = (bool)col.GetType().GetProperty("isTrigger").GetValue(col, null);
                    if (trig) continue;
                    why = $"terrain '{go.name}' at {dist:F1}";
                    return false;
                }
                if (go.GetComponentInParent<HealthManager>() == null) continue;
                enemy = go;
                needleY = origin.y + dist + 0.15f;
                return true;
            }
            why = "no enemy within " + range;
            return false;
        }

        // ---------- расстояние до иглы по вертикали ----------

        private static void DistancePostfix(object __instance)
        {
            try
            {
                if (!Active || Plugin.Hero == null) return;
                if (!HarpoonProbe.IsHarpoonFsm(_actFsm.GetValue(__instance, null))) return;
                var target = Get(Field(__instance, "target"), "Value") as GameObject;
                if (target == null) return;
                float dy = Mathf.Abs(target.transform.position.y - Plugin.Hero.transform.position.y);
                SetValue(Field(__instance, "storeResult"), dy);
            }
            catch (Exception e)
            {
                Plugin.Log.LogError("UpThrow distance patch: " + e.Message);
            }
        }

        // ---------- положение и поворот объектов ----------

        /// <summary>Вызывается из HarpoonProbe при входе автомата броска в состояние.</summary>
        internal static void OnState(string state)
        {
            var hero = Plugin.Hero;
            if (hero == null) return;
            switch (state)
            {
                case "Antic":
                case "Idle":
                case "Cancel All":
                    if (Active) Plugin.Dbg("[Upthrow] reset on " + state);
                    Active = false;
                    Intent = false;
                    ResetGeometry(hero);
                    if (state == "Antic") Intent = GuessUp(hero);
                    break;
                case "Enemy Needle L":
                case "Enemy Needle R":
                    if (Active) PlaceUpward(hero);
                    break;
            }
        }

        private static Transform Child(HeroController hero, string path)
        {
            return hero.transform.Find(path);
        }

        private static Transform Needle(HeroController hero)
        {
            // игла то в мире (во время броска), то ребёнок героя (после ловли): ищем и там и там
            foreach (var t in hero.GetComponentsInChildren<Transform>(true))
                if (t.name == "Harpoon Needle") return t;
            return FindWorld("Harpoon Needle");
        }

        private static Transform FindWorld(string name)
        {
            var go = GameObject.Find(name);
            return go != null ? go.transform : null;
        }

        private static void PlaceUpward(HeroController hero)
        {
            var needle = Needle(hero);
            if (needle != null)
            {
                float sign = needle.localScale.x < 0f ? -1f : 1f;
                var p = needle.position;
                needle.position = new Vector3(hero.transform.position.x, _needleY, p.z);
                // игла нарисована остриём к -X при масштабе +1; поворот на -90° * знак ставит остриё вверх
                needle.rotation = Quaternion.Euler(0f, 0f, -90f * sign);
                Plugin.Dbg($"[Upthrow] needle placed at {needle.position}, rotation z={-90f * sign}");
            }
            else Plugin.Log.LogWarning("[Upthrow] needle object not found");

            // дети героя зеркалятся вместе с ним, поэтому один и тот же локальный поворот -90° даёт «вверх» в обе стороны
            foreach (var path in new[] { "Attacks/Harpoon Dash Damager", "Attacks/Harpoon Breaker", "Attacks/Harpoon Breaker Extend" })
            {
                var t = Child(hero, path);
                if (t != null) t.localRotation = Quaternion.Euler(0f, 0f, -90f);
            }
        }

        private static void ResetGeometry(HeroController hero)
        {
            foreach (var path in new[] { "Attacks/Harpoon Dash Damager", "Attacks/Harpoon Breaker", "Attacks/Harpoon Breaker Extend" })
            {
                var t = Child(hero, path);
                if (t != null) t.localRotation = Quaternion.identity;
            }
            var needle = Needle(hero);
            if (needle != null) needle.rotation = Quaternion.identity;
        }

        private static void SetDamageDirection(HeroController hero, float angle)
        {
            foreach (var path in new[] { "Attacks/Harpoon Dash Damager", "Attacks/Harpoon Damager" })
            {
                var t = Child(hero, path);
                var de = t != null ? t.GetComponent<DamageEnemies>() : null;
                if (de == null) continue;
                var f = AccessTools.Field(typeof(DamageEnemies), "direction");
                if (f != null) f.SetValue(de, angle);
                else Plugin.Log.LogWarning("[Upthrow] DamageEnemies.direction not found");
            }
        }

        // ---------- мелочи для PlayMaker через reflection ----------

        private static object Field(object o, string name)
        {
            var f = o.GetType().GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (f == null) throw new MissingFieldException(o.GetType().Name, name);
            return f.GetValue(o);
        }

        private static object Get(object o, string prop)
        {
            return o?.GetType().GetProperty(prop, BindingFlags.Public | BindingFlags.Instance)?.GetValue(o, null);
        }

        private static void SetValue(object fsmVar, object value)
        {
            var p = fsmVar.GetType().GetProperty("Value", BindingFlags.Public | BindingFlags.Instance);
            if (p == null) throw new MissingMemberException(fsmVar.GetType().Name, "Value");
            p.SetValue(fsmVar, value, null);
        }

        private static void SetFloatVar(object fsm, string name, float value)
        {
            var vars = Get(fsm, "Variables");
            var m = vars?.GetType().GetMethod("FindFsmFloat", new[] { typeof(string) });
            var v = m?.Invoke(vars, new object[] { name });
            if (v == null) throw new MissingMemberException("FSM variable " + name);
            SetValue(v, value);
        }
    }
}
