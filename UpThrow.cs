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
        internal static bool WantsUpPose => Active || Whiff || Intent || Bouncing || EndPose;

        // после холостого броска игра играет клип «Silk Charge End» (наклонённая поза, ~0.4 с): окно, в котором его подменяем
        internal static float EndPoseUntil = -1f;
        internal static bool EndPose => Time.time < EndPoseUntil;

        // отскок после попадания вверх (родная анимация там горизонтальная, кувырок): окно, в котором рисуем свою позу
        // Родной отскок играет клип DownSpikeBounce 1/2 или Recoil Twirl (по логу), начинается через ~0.1 с после
        // «Enemy Bounce» и длится 0.2-0.9 с. Окно разрешает подмену только сразу после нашего попадания вверх.
        internal const float BounceWindow = 1.2f;
        internal static float BounceStart = -10f;
        // окно неуязвимости после попадания вверх: Hornet подбрасывает в врага, управления нет (DamageGuard)
        internal static float InvulnUntil = -10f;
        internal static bool Bouncing => Time.time - BounceStart < BounceWindow;
        /// <summary>Холостой бросок вверх: врага нет, игла летит вверх и возвращается, Hornet остаётся на месте.</summary>
        internal static bool Whiff;
        private static float _needleY, _whiffY, _blockDist;
        private static float _ceilY = float.NaN; // низ потолка/платформы над героем при холостом броске
        private static bool _pendingPull;
        // после холостого броска, пока игла возвращается (Pull Back → Catch Back), герой стоит на месте
        private static bool _hold;
        private static Vector3 _dmgScale;
        private static bool _scaled;
        private static MethodInfo _fsmEventStr, _setState;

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
            _fsmEventStr = fsmType.GetMethod("Event", new[] { typeof(string) });
            _setState = fsmType.GetMethod("SetState", new[] { typeof(string) });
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
                    if (!Plugin.UpWhiff.Value)
                    {
                        Intent = false;
                        Plugin.Log.LogInfo("[Upthrow] no target above (" + why + "): normal throw");
                        return true;
                    }
                    // холостой бросок: ставим цель над головой, дальше идёт путь «Air Needle» без рывка к игле
                    float top = hero.transform.position.y + 0.5f + Plugin.UpRange.Value;
                    if (_blockDist >= 0f) top = Mathf.Min(top, hero.transform.position.y + 0.5f + _blockDist - 0.5f);
                    _whiffY = Mathf.Max(top, hero.transform.position.y + 1.3f);
                    Whiff = true;
                    _ceilY = _blockDist >= 0f ? hero.transform.position.y + 0.5f + _blockDist : float.NaN;
                    SetValue(Field(__instance, "StoreHitPoint"), new Vector2(hero.transform.position.x, _whiffY));
                    Plugin.Log.LogInfo($"[Upthrow] whiff ({why}): needle y={_whiffY:F2}, no pull");
                    _finish.Invoke(__instance, null);
                    return false;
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
                // замах вверх рисуем при любом броске с зажатой «вверх»: врага может и не быть (холостой бросок)
                return Plugin.UpEnabled.Value && HarpoonProbe.UpHeld() &&
                       (Plugin.UpWhiff.Value || FindEnemyAbove(hero, out _, out _, out _));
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
            _blockDist = -1f;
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
                    _blockDist = dist;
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
                if ((!Active && !Whiff) || Plugin.Hero == null) return;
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
                    Whiff = false;
                    _pendingPull = false;
                    _hold = false;
                    Intent = false;
                    if (state == "Antic") { BounceStart = -10f; EndPoseUntil = -1f; }
                    ResetGeometry(hero);
                    if (state == "Antic") Intent = GuessUp(hero);
                    break;
                case "Air Needle L":
                case "Air Needle R":
                    if (Whiff) { PlaceNeedle(hero, _whiffY, state.EndsWith("L")); RotateEffects(hero); }
                    break;
                case "Dash":
                    if (Whiff) HaltDash(hero);
                    break;
                case "Catch Back":
                    if (Whiff) EndPoseUntil = Time.time + 1.2f;
                    break;
                case "Enemy Bounce":
                    if (Active)
                    {
                        BounceStart = Time.time;
                        float inv = Plugin.BounceInvuln.Value;
                        if (inv > 0f)
                        {
                            InvulnUntil = Time.time + inv;
                            Plugin.Log.LogInfo($"[Upthrow] hit: no contact damage for {inv:F2}s");
                        }
                    }
                    break;
                case "Anim To Idle":
                case "Harpoon Dash End":
                    _hold = false;
                    break;
                case "Enemy Needle L":
                case "Enemy Needle R":
                    if (Active) PlaceUpward(hero, state.EndsWith("L"));
                    break;
            }
        }

        private static Transform Child(HeroController hero, string path)
        {
            return hero.transform.Find(path);
        }

        internal static Transform Needle(HeroController hero)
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

        private static void PlaceNeedle(HeroController hero, float y, bool left)
        {
            var needle = Needle(hero);
            if (needle != null)
            {
                var p = needle.position;
                needle.position = new Vector3(hero.transform.position.x, y, p.z);
                // масштаб иглы на входе в Air/Enemy Needle ещё от прошлого броска, поэтому сторону берём из имени состояния.
                // Бросок L (острие к -X, нить сзади к +X): -90° ставит острие вверх. Бросок R (острие к +X): +90°.
                // По логу 0.9.0: при +90° в обе стороны у L нить уходила вверх, а острие смотрело на Hornet.
                float angle = left ? -90f : 90f;
                needle.rotation = Quaternion.Euler(0f, 0f, angle);
                Plugin.Dbg($"[Upthrow] needle placed at {needle.position}, rotation z={angle}");
            }
            else Plugin.Log.LogWarning("[Upthrow] needle object not found");
        }

        private static void PlaceUpward(HeroController hero, bool left)
        {
            PlaceNeedle(hero, _needleY, left);
            RotateEffects(hero);

            // дети героя зеркалятся вместе с ним, поэтому один и тот же локальный поворот -90° даёт «вверх» в обе стороны
            foreach (var path in new[] { "Attacks/Harpoon Dash Damager", "Attacks/Harpoon Breaker", "Attacks/Harpoon Breaker Extend" })
            {
                var t = Child(hero, path);
                if (t != null) t.localRotation = Quaternion.Euler(0f, 0f, -90f);
            }
            // зона урона рывка 3 x 1.5 (длина x ширина); после поворота ширина смотрит вбок: растягиваем её до Width
            var dmg = Child(hero, "Attacks/Harpoon Dash Damager");
            if (dmg != null)
            {
                if (!_scaled) { _dmgScale = dmg.localScale; _scaled = true; }
                dmg.localScale = new Vector3(_dmgScale.x, _dmgScale.y * Mathf.Max(1f, Plugin.UpWidth.Value / 1.5f), _dmgScale.z);
            }
        }

        private static readonly string[] EffectPaths = { "Effects/Hornet_harpoon_throw_effect", "Effects/Hornet_harpoon_dash" };

        /// <summary>Родные эффекты броска (взмах) и рывка (полоса) нарисованы вбок: поворачиваем вверх тем же локальным -90°.</summary>
        private static void RotateEffects(HeroController hero)
        {
            foreach (var path in EffectPaths)
            {
                var t = Child(hero, path);
                if (t != null) t.localRotation = Quaternion.Euler(0f, 0f, -90f);
            }
        }

        private static void ResetGeometry(HeroController hero)
        {
            foreach (var path in EffectPaths)
            {
                var t = Child(hero, path);
                if (t != null) t.localRotation = Quaternion.identity;
            }
            foreach (var path in new[] { "Attacks/Harpoon Dash Damager", "Attacks/Harpoon Breaker", "Attacks/Harpoon Breaker Extend" })
            {
                var t = Child(hero, path);
                if (t != null) t.localRotation = Quaternion.identity;
            }
            if (_scaled)
            {
                var dmg = Child(hero, "Attacks/Harpoon Dash Damager");
                if (dmg != null) dmg.localScale = _dmgScale;
                _scaled = false;
            }
            var needle = Needle(hero);
            if (needle != null) needle.rotation = Quaternion.identity;
        }

        // ---------- холостой бросок: без рывка к игле ----------

        private static bool _rbWarned;
        private static Type _rbType;
        private static PropertyInfo _rbVel;

        /// <summary>Свойство скорости Rigidbody2D. Тип лежит в пространстве имён UnityEngine, поэтому ищем по полному имени.</summary>
        internal static PropertyInfo VelocityProp(out Type rbType)
        {
            if (_rbType == null)
            {
                _rbType = AccessTools.TypeByName("UnityEngine.Rigidbody2D");
                _rbVel = _rbType != null ? (_rbType.GetProperty("linearVelocity") ?? _rbType.GetProperty("velocity")) : null;
            }
            rbType = _rbType;
            return _rbVel;
        }

        private static void StopHero(HeroController hero)
        {
            var p = VelocityProp(out var t);
            var rb = t != null ? hero.GetComponent(t) : null;
            if (rb == null || p == null) { if (!_rbWarned) { _rbWarned = true; Plugin.Log.LogWarning("[Upthrow] Rigidbody2D velocity not found: cannot stop hero"); } return; }
            p.SetValue(rb, Vector2.zero, null);
        }

        /// <summary>
        /// Вход в состояние «Dash» при холостом броске: гасим скорость героя и просим Tick (в конце этого же кадра,
        /// до того как действие «скорость по углу» успеет сработать снова) перевести автомат в штатный путь
        /// «Pull Back» → «Catch Back»: игла возвращается к Hornet, рывка нет.
        /// </summary>
        private static void HaltDash(HeroController hero)
        {
            try
            {
                StopHero(hero);
                _pendingPull = true;
                _hold = true;
                // рывка при холостом броске нет: полосу рывка прячем
                var fx = Child(hero, "Effects/Hornet_harpoon_dash");
                if (fx != null) fx.gameObject.SetActive(false);
            }
            catch (Exception e)
            {
                Plugin.Log.LogError("UpThrow HaltDash failed: " + e.Message);
            }
        }

        /// <summary>
        /// Спрайт иглы почти 4 единицы длиной и стоит на точке «посередине», поэтому у платформы он заходил внутрь и
        /// торчал с другой стороны. Каждый кадр, пока игла стоит, опускаем её так, чтобы верх спрайта не выше низа потолка.
        /// </summary>
        private static void ClampNeedle(HeroController hero)
        {
            if (!Whiff || float.IsNaN(_ceilY)) return;
            var n = Needle(hero);
            if (n == null || !n.gameObject.activeInHierarchy) return;
            var r = n.GetComponent<Renderer>();
            if (r == null || !r.enabled) return;
            float over = r.bounds.max.y - (_ceilY - Plugin.UpNeedleGap.Value);
            if (over <= 0f) return;
            var p = n.position;
            n.position = new Vector3(p.x, p.y - over, p.z);
        }

        internal static void Tick()
        {
            if (Plugin.Hero != null) ClampNeedle(Plugin.Hero);
            if (_hold && Whiff && Plugin.Hero != null) StopHero(Plugin.Hero);
            if (!_pendingPull) return;
            _pendingPull = false;
            try
            {
                var hero = Plugin.Hero;
                if (hero == null || !Whiff) return;
                StopHero(hero);
                var fsm = HarpoonProbe.CurrentFsm;
                try
                {
                    _setState.Invoke(fsm, new object[] { "Pull Back" });
                    Plugin.Log.LogInfo("[Upthrow] whiff: pull skipped, needle goes back (Pull Back)");
                }
                catch (Exception e)
                {
                    Plugin.Log.LogWarning("[Upthrow] whiff: SetState(Pull Back) failed (" + e.Message + "), trying CATCH");
                    _fsmEventStr.Invoke(fsm, new object[] { "CATCH" });
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogError("UpThrow Tick failed: " + e.Message);
            }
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
