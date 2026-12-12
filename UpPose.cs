using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace NeedleUpthrow
{
    /// <summary>
    /// Позы Hornet для броска вверх. Никаких своих картинок: берём родной кадр игры (тот же, что сейчас
    /// показывает аниматор) и рисуем его повёрнутым на 90°, так что «вперёд» превращается в «вверх».
    /// Бросок, рывок и ловля в игре и так нарисованы как полёт головой вперёд, поэтому после поворота
    /// они выглядят правильно: те же пропорции, объём и контур. Замах оставляем родным.
    ///
    /// Как рисуем: у tk2d-кадра есть вершины (positions), текстурные координаты (uvs) и треугольники (indices).
    /// Делаем меш с теми же uvs и тем же материалом, а вершины поворачиваем. Родной спрайт Hornet на это время
    /// скрывается. Меш висит ребёнком героя, поэтому поворот налево и направо получается сам собой.
    /// </summary>
    internal static class UpPose
    {
        private sealed class Cached { public Mesh Mesh; public Material Mat; }

        private static readonly Dictionary<object, Cached> Meshes = new Dictionary<object, Cached>();

        private static GameObject _go;
        private static MeshFilter _mf;
        private static MeshRenderer _mr;
        private static Renderer _heroR;
        private static bool _heroHidden;
        private static MaterialPropertyBlock _mpb;

        private static Type _animType;
        private static Component _animator;
        private static HeroController _animatorFor;
        private static PropertyInfo _curClip, _curFrame;
        private static bool _warned;

        /// <summary>Вызывается каждый кадр после обновления анимаций (LateUpdate плагина).</summary>
        internal static void Tick()
        {
            var hero = Plugin.Hero;
            try
            {
                bool antic = false;
                object def = hero != null && Plugin.UpPoses.Value && UpThrow.WantsUpPose ? CurrentDef(hero, out antic) : null;
                if (def == null) { Hide(); return; }
                Show(hero, def, antic);
            }
            catch (Exception e)
            {
                Hide();
                if (!_warned) { _warned = true; Plugin.Log.LogError("UpPose failed, showing the normal sprite: " + e); }
            }
        }

        // ---------- какой кадр рисуем ----------

        /// <summary>Определение родного спрайта текущего кадра, если анимация из тех, что поворачиваем.</summary>
        private static float _bounceSince = -1f;

        private static object CurrentDef(HeroController hero, out bool antic)
        {
            antic = false;
            if (_animType == null) _animType = Recon.FindType("tk2dSpriteAnimator");
            if (_animType == null) return null;
            if (_animator == null || _animatorFor != hero)
            {
                _animator = hero.GetComponent(_animType);
                _animatorFor = hero;
                _curClip = _animType.GetProperty("CurrentClip", BindingFlags.Public | BindingFlags.Instance);
                _curFrame = _animType.GetProperty("CurrentFrame", BindingFlags.Public | BindingFlags.Instance);
                if (_animator == null || _curClip == null || _curFrame == null)
                {
                    if (!_warned) { _warned = true; Plugin.Log.LogWarning("UpPose: animator, CurrentClip or CurrentFrame not found"); }
                    return null;
                }
            }
            if (_animator == null || _curClip == null || _curFrame == null) return null;
            var clip = _curClip.GetValue(_animator, null);
            string name = Recon.Get(clip, "name") as string;
            int frame = (int)_curFrame.GetValue(_animator, null);

            // конец холостого броска: родной «Silk Charge End» (наклон вперёд) → поза «встаёт с иглой за спиной»
            if (Plugin.SoarPoses.Value && UpThrow.EndPose && name == "Silk Charge End")
            {
                var ed = FrameOf(hero, "Super Jump Catch Cancel", 4);
                if (ed != null) { antic = true; return ed; }
            }

            // отскок после попадания вверх: вместо родного кувырка (DownSpikeBounce / Recoil Twirl) кадры Silk Soar
            if (Plugin.BouncePose.Value && UpThrow.Bouncing &&
                (name == "DownSpikeBounce 1" || name == "DownSpikeBounce 2" || name == "Recoil Twirl"))
            {
                if (_bounceSince < UpThrow.BounceStart) _bounceSince = Time.time; // новый отскок: отсчёт заново
                float bt = Time.time - _bounceSince;
                var bd = bt < 0.58f ? FrameOf(hero, "Super Jump Hit Roof", Mathf.Clamp((int)(bt * 12f), 0, 6))
                                    : FrameOf(hero, "Super Jump Fall", 0);
                if (bd != null) { antic = true; return bd; }
            }
            else _bounceSince = -1f;

            // свои родные позы Silk Soar (Super Jump), без поворота: они уже нарисованы «вверх»
            if (Plugin.SoarPoses.Value && (name == "Harpoon Antic" || name == "Harpoon Throw" || name == "Harpoon Dash" ||
                                           name == "Harpoon Catch" || name == "Harpoon Catch Back"))
            {
                var d = SoarDef(hero, name, frame);
                if (d != null) { antic = true; return d; }
            }
            // запасной вариант (если клипов Silk Soar нет): родные кадры, повёрнутые на 90°
            if (name == "Harpoon Throw") { if (!UpThrow.Active && !UpThrow.Whiff) return null; }
            else if (name == "Harpoon Dash" || name == "Harpoon Catch") { if (!UpThrow.Active) return null; }
            else return null;

            var frames = Recon.Get(clip, "frames") as Array;
            if (frames == null || frame < 0 || frame >= frames.Length) return null;
            var fr = frames.GetValue(frame);
            var coll = Recon.Get(fr, "spriteCollection");
            int id = Recon.Get(fr, "spriteId") is int n ? n : -1;
            var defs = Recon.Get(coll, "spriteDefinitions") as Array;
            if (defs == null || id < 0 || id >= defs.Length) return null;
            return defs.GetValue(id);
        }

        private static readonly Dictionary<string, Array> ClipDefs = new Dictionary<string, Array>();
        private static HeroController _clipsFor;

        /// <summary>Спрайты кадров клипа с таким именем (из любой библиотеки героя; null, если клипа нет).</summary>
        private static Array ClipFrames(HeroController hero, string clipName)
        {
            if (_clipsFor != hero) { ClipDefs.Clear(); _clipsFor = hero; }
            if (ClipDefs.TryGetValue(clipName, out var cached)) return cached;
            Array result = null;
            foreach (var anim in hero.GetComponentsInChildren(_animType, true))
            {
                var lib = Recon.Get(anim, "Library");
                var clips = lib != null ? Recon.Get(lib, "clips") as Array : null;
                if (clips == null) continue;
                foreach (var clip in clips)
                {
                    if (!(Recon.Get(clip, "name") is string cn) || cn != clipName) continue;
                    var fr = Recon.Get(clip, "frames") as Array;
                    if (fr == null || fr.Length == 0) continue;
                    var list = new List<object>();
                    foreach (var f in fr)
                    {
                        var defs = Recon.Get(Recon.Get(f, "spriteCollection"), "spriteDefinitions") as Array;
                        int id = Recon.Get(f, "spriteId") is int n ? n : -1;
                        if (defs != null && id >= 0 && id < defs.Length) list.Add(defs.GetValue(id));
                    }
                    var arr = Array.CreateInstance(typeof(object), list.Count);
                    for (int i = 0; i < list.Count; i++) arr.SetValue(list[i], i);
                    result = arr;
                    break;
                }
                if (result != null) break;
            }
            if (result == null && !_warned) { _warned = true; Plugin.Log.LogWarning("UpPose: clip '" + clipName + "' not found, falling back"); }
            ClipDefs[clipName] = result;
            return result;
        }

        private static object FrameOf(HeroController hero, string clip, int index)
        {
            var a = ClipFrames(hero, clip);
            if (a == null || a.Length == 0) return null;
            return a.GetValue(Mathf.Clamp(index, 0, a.Length - 1));
        }

        /// <summary>
        /// Позы из родной анимации Silk Soar («заряжаемый бросок иглы вверх»): какому кадру нашего броска какой кадр
        /// Super Jump соответствует. Замах: Super Jump Antic 1-3 (игла поднимается вертикально, присела).
        /// Бросок: Super Jump Throw 1-3. Полёт к врагу: Super Jump Loop (голова вверх). Ловля: Catch Cancel 0-1.
        /// Холостой бросок, игла возвращается: Catch Cancel 2-3.
        /// </summary>
        /// <summary>Имя текущего клипа героя (для диагностики).</summary>
        internal static string ClipName(HeroController hero)
        {
            try
            {
                if (_animator == null || _animatorFor != hero || _curClip == null) return null;
                return Recon.Get(_curClip.GetValue(_animator, null), "name") as string;
            }
            catch { return null; }
        }

        private static object SoarDef(HeroController hero, string name, int frame)
        {
            switch (name)
            {
                case "Harpoon Antic":
                    return UpThrow.Intent ? FrameOf(hero, "Super Jump Antic", 1 + Mathf.Clamp(frame, 0, 2)) : null;
                case "Harpoon Throw":
                    return UpThrow.Active || UpThrow.Whiff ? FrameOf(hero, "Super Jump Throw", 1 + Mathf.Clamp(frame, 0, 2)) : null;
                case "Harpoon Dash":
                    if (UpThrow.Whiff) return FrameOf(hero, "Super Jump Throw", 4); // холостой: короткая пауза в позе после броска
                    return UpThrow.Active ? FrameOf(hero, "Super Jump Loop", (int)(Time.time * 18f) % 3) : null;
                case "Harpoon Catch":
                    return UpThrow.Active ? FrameOf(hero, "Super Jump Catch Cancel", frame >= 1 ? 1 : 0) : null;
                case "Harpoon Catch Back":
                    return UpThrow.Whiff ? FrameOf(hero, "Super Jump Catch Cancel", frame >= 1 ? 3 : 2) : null;
            }
            return null;
        }

        // ---------- меш из кадра ----------

        private static readonly Dictionary<object, Cached> AnticMeshes = new Dictionary<object, Cached>();

        private static Cached Build(object def, bool antic)
        {
            var cache = antic ? AnticMeshes : Meshes;
            if (cache.TryGetValue(def, out var c)) return c;
            var pos = Recon.Get(def, "positions") as Vector3[];
            var uv = Recon.Get(def, "uvs") as Vector2[];
            var idx = Recon.Get(def, "indices") as int[];
            var mat = Recon.Get(def, "materialInst") as Material ?? Recon.Get(def, "material") as Material;
            if (pos == null || uv == null || idx == null || mat == null)
                throw new InvalidOperationException("sprite definition has no positions/uvs/indices/material");

            float angle = antic ? 0f : Plugin.UpAngle.Value * Mathf.Deg2Rad; // по часовой стрелке: «влево» -> «вверх»
            float cos = Mathf.Cos(angle), sin = Mathf.Sin(angle);
            float ox = antic ? 0f : Plugin.UpOffsetX.Value, oy = antic ? Plugin.SoarOffsetY.Value : Plugin.UpOffsetY.Value;
            float mirror = antic && Plugin.SoarMirror.Value ? -1f : 1f;
            var v = new Vector3[pos.Length];
            for (int i = 0; i < pos.Length; i++)
            {
                // поворот на -angle (по часовой): (x, y) -> (x cos + y sin, -x sin + y cos)
                v[i] = new Vector3(mirror * (pos[i].x * cos + pos[i].y * sin) + ox,
                                   -pos[i].x * sin + pos[i].y * cos + oy, pos[i].z);
            }
            var mesh = new Mesh { hideFlags = HideFlags.HideAndDontSave };
            mesh.vertices = v;
            mesh.uv = uv;
            if (mirror < 0f)
            {
                idx = (int[])idx.Clone();
                for (int i = 0; i + 2 < idx.Length; i += 3) { int t = idx[i + 1]; idx[i + 1] = idx[i + 2]; idx[i + 2] = t; }
            }
            mesh.triangles = idx;
            c = new Cached { Mesh = mesh, Mat = mat };
            cache[def] = c;
            return c;
        }

        // ---------- показ ----------

        private static void EnsureObject(HeroController hero)
        {
            if (_go != null && _go.transform.parent == hero.transform) return;
            if (_go != null) UnityEngine.Object.Destroy(_go);
            _go = new GameObject("NeedleUpthrowPose") { layer = hero.gameObject.layer };
            _go.transform.SetParent(hero.transform, false);
            _mf = _go.AddComponent<MeshFilter>();
            _mr = _go.AddComponent<MeshRenderer>();
            _mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            _mr.receiveShadows = false;
            _heroR = hero.GetComponent<Renderer>();
            if (_mpb == null) _mpb = new MaterialPropertyBlock();
        }

        private static void Show(HeroController hero, object def, bool antic)
        {
            EnsureObject(hero);
            var c = Build(def, antic);
            _mf.sharedMesh = c.Mesh;
            _mr.sharedMaterial = c.Mat;
            if (_heroR != null)
            {
                _mr.sortingLayerID = _heroR.sortingLayerID;
                _mr.sortingOrder = _heroR.sortingOrder;
                // вспышки и подсветка героя (урон, свет) задаются у него через PropertyBlock: копируем
                _heroR.GetPropertyBlock(_mpb);
                _mr.SetPropertyBlock(_mpb);
            }
            _go.transform.localPosition = Vector3.zero;
            _mr.enabled = true;
            if (_heroR != null && _heroR.enabled) { _heroR.enabled = false; _heroHidden = true; }
        }

        internal static void Hide()
        {
            if (_mr != null && _mr.enabled) _mr.enabled = false;
            if (_heroHidden)
            {
                if (_heroR != null) _heroR.enabled = true;
                _heroHidden = false;
            }
        }
    }
}
