using HarmonyLib;
using UnityEngine;

namespace NeedleUpthrow
{
    /// <summary>
    /// После попадания иглой вверх Hornet отскакивает вверх, в того же врага, и без управления получает контактный урон.
    /// На короткое окно (<c>[Upthrow] BounceInvulnerability</c>) блокируем урон от врагов. Ловушки уровня
    /// (шипы, кислота, лава) ранят как обычно.
    /// </summary>
    [HarmonyPatch(typeof(HeroController), "TakeDamage")]
    internal static class DamageGuard
    {
        private static bool IsEnemyDamage(string hazard)
        {
            return hazard == null || hazard == "ENEMY" || hazard == "NON_HAZARD";
        }

        [HarmonyPrefix]
        private static bool Prefix(object[] __args)
        {
            float now = Time.time;
            if (now > UpThrow.InvulnUntil + 0.5f) return true;

            string hazard = __args != null && __args.Length > 3 && __args[3] != null ? __args[3].ToString() : null;
            var source = __args != null && __args.Length > 0 ? __args[0] as GameObject : null;
            string who = source != null ? source.name : "?";

            if (now <= UpThrow.InvulnUntil && IsEnemyDamage(hazard))
            {
                Plugin.Log.LogInfo($"[Upthrow] damage blocked after hit: '{who}' type={hazard}, " +
                                   $"{UpThrow.InvulnUntil - now:F2}s left");
                return false;
            }
            // для подбора длины окна: урон сразу после окна или от ловушки внутри окна
            Plugin.Log.LogInfo($"[Upthrow] damage taken near hit window: '{who}' type={hazard}, " +
                               $"window {(now <= UpThrow.InvulnUntil ? "open" : $"ended {now - UpThrow.InvulnUntil:F2}s ago")}");
            return true;
        }
    }
}
