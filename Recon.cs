using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using BepInEx;
using UnityEngine;

namespace NeedleUpthrow
{
    /// <summary>
    /// Разведка: выгружает в текстовый файл то, чего нет в DLL игры, потому что лежит в её данных.
    /// 1. PlayMaker-автоматы Hornet: у выбранных (по умолчанию "Harpoon Dash") полностью,
    ///    с состояниями, действиями и их параметрами, переходами, событиями и переменными.
    /// 2. Анимации Hornet (tk2d): название, fps, число кадров, а у подходящих под фильтр
    ///    ещё и название спрайта каждого кадра.
    /// Всё читается через reflection: типы PlayMaker и tk2d не подключены к проекту.
    /// </summary>
    internal static class Recon
    {
        private const BindingFlags Inst = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

        internal static void Run(HeroController hero)
        {
            string path = Path.Combine(Paths.BepInExRootPath, "needle-upthrow-recon.txt");
            var sb = new StringBuilder();
            sb.AppendLine($"# {PluginInfo.Name} {PluginInfo.Version} recon, {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
            sb.AppendLine($"# hero object: {hero.gameObject.name}");
            sb.AppendLine();

            int fsms = DumpFsms(sb, hero);
            int clips = DumpAnimations(sb, hero);

            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
            Plugin.Log.LogInfo($"Recon written: {path} ({fsms} FSMs, {clips} animation clips, {sb.Length / 1024} KB)");
        }

        // ---------- PlayMaker ----------

        private static int DumpFsms(StringBuilder sb, HeroController hero)
        {
            var pmType = FindType("PlayMakerFSM");
            if (pmType == null)
            {
                sb.AppendLine("!! PlayMakerFSM type not found");
                return 0;
            }
            var full = new HashSet<string>(
                Plugin.ReconFsmNames.Value.Split(',').Select(s => s.Trim()).Where(s => s.Length > 0),
                StringComparer.OrdinalIgnoreCase);

            var comps = hero.GetComponentsInChildren(pmType, true);
            sb.AppendLine("======== FSM LIST (all PlayMaker FSMs on the hero and its children) ========");
            foreach (var c in comps)
            {
                var fsm = Get(c, "Fsm");
                var states = Get(fsm, "States") as Array;
                sb.AppendLine($"{PathOf(((Component)c).transform)} :: \"{Get(c, "FsmName")}\" ({states?.Length ?? 0} states)");
            }
            sb.AppendLine();

            foreach (var c in comps)
            {
                string name = Get(c, "FsmName") as string;
                if (name == null || !full.Contains(name)) continue;
                DumpFsm(sb, c, name);
            }
            return comps.Length;
        }

        private static void DumpFsm(StringBuilder sb, object pm, string name)
        {
            sb.AppendLine($"======== FSM \"{name}\" on {PathOf(((Component)pm).transform)} ========");
            var fsm = Get(pm, "Fsm");
            sb.AppendLine($"start state: {Get(fsm, "StartState")}");
            sb.AppendLine($"description: {Cut(Get(fsm, "Description") as string, 300)}");

            var events = Get(fsm, "Events") as Array;
            if (events != null && events.Length > 0)
                sb.AppendLine("events: " + string.Join(", ", events.Cast<object>().Select(e => Get(e, "Name") as string)));

            var globals = Get(fsm, "GlobalTransitions") as Array;
            if (globals != null && globals.Length > 0)
            {
                sb.AppendLine("global transitions:");
                foreach (var t in globals) sb.AppendLine("  " + Transition(t));
            }

            DumpVariables(sb, Get(fsm, "Variables"));

            var states = Get(fsm, "States") as Array;
            if (states == null) return;
            sb.AppendLine();
            foreach (var st in states)
            {
                sb.AppendLine($"--- state \"{Get(st, "Name")}\"");
                var desc = Get(st, "Description") as string;
                if (!string.IsNullOrEmpty(desc)) sb.AppendLine($"    description: {Cut(desc, 300)}");

                var trans = Get(st, "Transitions") as Array;
                if (trans != null)
                    foreach (var t in trans) sb.AppendLine("    -> " + Transition(t));

                var actions = Get(st, "Actions") as Array;
                if (actions == null) continue;
                int i = 0;
                foreach (var a in actions)
                {
                    bool enabled = !(Get(a, "Enabled") is bool b) || b;
                    sb.AppendLine($"    [{i++}] {a.GetType().FullName}{(enabled ? "" : " (DISABLED)")}");
                    foreach (var line in ActionFields(a)) sb.AppendLine("        " + line);
                }
            }
            sb.AppendLine();
        }

        private static string Transition(object t)
        {
            string ev = Get(t, "EventName") as string ?? Get(Get(t, "FsmEvent"), "Name") as string ?? "?";
            string to = Get(t, "ToState") as string ?? "?";
            return $"on {ev} => {to}";
        }

        private static IEnumerable<string> ActionFields(object action)
        {
            var seen = new HashSet<string>();
            for (var t = action.GetType(); t != null && t != typeof(object) && t.Name != "FsmStateAction"; t = t.BaseType)
            {
                foreach (var f in t.GetFields(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
                {
                    if (!seen.Add(f.Name)) continue;
                    string text;
                    try { text = Fmt(f.GetValue(action), 0); }
                    catch (Exception e) { text = "<error: " + e.Message + ">"; }
                    yield return $"{f.Name} = {text}";
                }
            }
        }

        private static void DumpVariables(StringBuilder sb, object vars)
        {
            if (vars == null) return;
            sb.AppendLine("variables:");
            foreach (var p in vars.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (!p.PropertyType.IsArray || p.GetIndexParameters().Length != 0) continue;
                Array arr;
                try { arr = p.GetValue(vars, null) as Array; }
                catch { continue; }
                if (arr == null || arr.Length == 0 || p.Name == "Categories") continue;
                sb.AppendLine($"  {p.Name}:");
                foreach (var v in arr)
                {
                    try { sb.AppendLine("    " + Fmt(v, 0)); }
                    catch (Exception e) { sb.AppendLine("    <error: " + e.Message + ">"); }
                }
            }
        }

        // ---------- анимации tk2d ----------

        private static int DumpAnimations(StringBuilder sb, HeroController hero)
        {
            var animType = FindType("tk2dSpriteAnimator");
            sb.AppendLine("======== ANIMATIONS (tk2dSpriteAnimator libraries on the hero) ========");
            if (animType == null)
            {
                sb.AppendLine("!! tk2dSpriteAnimator type not found");
                return 0;
            }
            var filter = Plugin.ReconClipFilter.Value.Split(',').Select(s => s.Trim().ToLowerInvariant())
                .Where(s => s.Length > 0).ToArray();

            var libs = new List<object>();
            foreach (var anim in hero.GetComponentsInChildren(animType, true))
            {
                var lib = Get(anim, "Library");
                sb.AppendLine($"animator on {PathOf(((Component)anim).transform)}: library = {(lib is UnityEngine.Object o ? o.name : "none")}");
                if (lib != null && !libs.Contains(lib)) libs.Add(lib);
            }
            sb.AppendLine();

            int total = 0;
            foreach (var lib in libs)
            {
                var clips = Get(lib, "clips") as Array;
                if (clips == null) continue;
                sb.AppendLine($"---- library \"{((UnityEngine.Object)lib).name}\": {clips.Length} clips");
                foreach (var clip in clips)
                {
                    if (clip == null) continue;
                    total++;
                    string cname = Get(clip, "name") as string ?? "?";
                    var frames = Get(clip, "frames") as Array;
                    sb.AppendLine($"clip \"{cname}\": fps={Get(clip, "fps")}, frames={frames?.Length ?? 0}, " +
                                  $"wrap={Get(clip, "wrapMode")}, loopStart={Get(clip, "loopStart")}");
                    string lower = cname.ToLowerInvariant();
                    if (frames == null || !filter.Any(lower.Contains)) continue;
                    int i = 0;
                    foreach (var fr in frames)
                    {
                        sb.AppendLine($"    frame {i++}: {SpriteName(fr)}{FrameEvent(fr)}");
                    }
                }
                sb.AppendLine();
            }
            return total;
        }

        private static string SpriteName(object frame)
        {
            try
            {
                var coll = Get(frame, "spriteCollection");
                string collName = coll is UnityEngine.Object o ? o.name : "?";
                int id = Get(frame, "spriteId") is int n ? n : -1;
                var defs = Get(coll, "spriteDefinitions") as Array;
                string sprite = defs != null && id >= 0 && id < defs.Length ? Get(defs.GetValue(id), "name") as string : "?";
                return $"{collName} / {sprite} (id {id})";
            }
            catch (Exception e)
            {
                return "<error: " + e.Message + ">";
            }
        }

        private static string FrameEvent(object frame)
        {
            if (!(Get(frame, "triggerEvent") is bool b) || !b) return "";
            return $"  [event: {Get(frame, "eventInfo")} / int {Get(frame, "eventInt")} / float {Get(frame, "eventFloat")}]";
        }

        // ---------- вспомогательное ----------

        private static Type FindType(string name)
        {
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                Type[] types;
                try { types = asm.GetTypes(); }
                catch (ReflectionTypeLoadException e) { types = e.Types.Where(t => t != null).ToArray(); }
                catch { continue; }
                foreach (var t in types)
                    if (t.Name == name && string.IsNullOrEmpty(t.Namespace)) return t;
            }
            return null;
        }

        private static object Get(object o, string name)
        {
            if (o == null) return null;
            var t = o.GetType();
            try
            {
                var p = t.GetProperty(name, Inst);
                if (p != null && p.GetIndexParameters().Length == 0) return p.GetValue(o, null);
                var f = t.GetField(name, Inst);
                if (f != null) return f.GetValue(o);
            }
            catch
            {
                // нечитаемое поле для разведки то же, что отсутствующее
            }
            return null;
        }

        private static string PathOf(Transform t)
        {
            var parts = new List<string>();
            for (; t != null; t = t.parent) parts.Add(t.name);
            parts.Reverse();
            return string.Join("/", parts);
        }

        private static string Cut(string s, int max)
        {
            if (s == null) return "";
            s = s.Replace("\r", " ").Replace("\n", " ");
            return s.Length <= max ? s : s.Substring(0, max) + "…";
        }

        /// <summary>Читаемая строка для значения параметра действия или переменной PlayMaker.</summary>
        private static string Fmt(object v, int depth)
        {
            if (v == null) return "null";
            if (v is string s) return "\"" + Cut(s, 120) + "\"";
            var t = v.GetType();
            if (t.IsPrimitive || t.IsEnum) return v.ToString();
            if (v is UnityEngine.Object uo) return uo ? $"{t.Name}({uo.name})" : "null(destroyed)";
            if (v is Array a)
            {
                if (depth > 1) return $"{t.GetElementType()?.Name}[{a.Length}]";
                var items = a.Cast<object>().Take(12).Select(x => Fmt(x, depth + 1));
                return "[" + string.Join(", ", items) + (a.Length > 12 ? $", … ({a.Length} total)" : "") + "]";
            }
            if (t.Name == "FsmEvent") return "event:" + (Get(v, "Name") as string ?? "?");
            if (t.Name == "FsmOwnerDefault")
                return $"Owner({Get(v, "OwnerOption")}{(Get(v, "OwnerOption")?.ToString() == "SpecifyGameObject" ? ", " + Fmt(Get(Get(v, "GameObject"), "Value"), depth + 1) : "")})";
            if (t.Name.StartsWith("Fsm") && t.GetProperty("Value", Inst) != null)
            {
                string name = Get(v, "Name") as string;
                bool useVar = Get(v, "UseVariable") is bool b && b;
                string val = Fmt(Get(v, "Value"), depth + 1);
                return string.IsNullOrEmpty(name) ? val : $"{val} (var '{name}'{(useVar ? ", bound" : "")})";
            }
            return Cut(v.ToString(), 160);
        }
    }
}
