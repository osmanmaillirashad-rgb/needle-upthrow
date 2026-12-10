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
                object def = hero != null && Plugin.UpPoses.Value && UpThrow.WantsUpPose ? CurrentDef(hero) : null;
                if (def == null) { Hide(); return; }
                Show(hero, def);
            }
            catch (Exception e)
            {
                Hide();
                if (!_warned) { _warned = true; Plugin.Log.LogError("UpPose failed, showing the normal sprite: " + e); }
            }
        }

        // ---------- какой кадр рисуем ----------

        /// <summary>Определение родного спрайта текущего кадра, если анимация из тех, что поворачиваем.</summary>
        private static object CurrentDef(HeroController hero)
        {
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
            // замах (Harpoon Antic) оставляем родным: там Hornet стоит и держит иглу
            if (name != "Harpoon Throw" && name != "Harpoon Dash" && name != "Harpoon Catch") return null;

            int frame = (int)_curFrame.GetValue(_animator, null);
            var frames = Recon.Get(clip, "frames") as Array;
            if (frames == null || frame < 0 || frame >= frames.Length) return null;
            var fr = frames.GetValue(frame);
            var coll = Recon.Get(fr, "spriteCollection");
            int id = Recon.Get(fr, "spriteId") is int n ? n : -1;
            var defs = Recon.Get(coll, "spriteDefinitions") as Array;
            if (defs == null || id < 0 || id >= defs.Length) return null;
            return defs.GetValue(id);
        }

        // ---------- меш из кадра ----------

        private static Cached Build(object def)
        {
            if (Meshes.TryGetValue(def, out var c)) return c;
            var pos = Recon.Get(def, "positions") as Vector3[];
            var uv = Recon.Get(def, "uvs") as Vector2[];
            var idx = Recon.Get(def, "indices") as int[];
            var mat = Recon.Get(def, "materialInst") as Material ?? Recon.Get(def, "material") as Material;
            if (pos == null || uv == null || idx == null || mat == null)
                throw new InvalidOperationException("sprite definition has no positions/uvs/indices/material");

            float angle = Plugin.UpAngle.Value * Mathf.Deg2Rad; // по часовой стрелке: «влево» -> «вверх»
            float cos = Mathf.Cos(angle), sin = Mathf.Sin(angle);
            float ox = Plugin.UpOffsetX.Value, oy = Plugin.UpOffsetY.Value;
            var v = new Vector3[pos.Length];
            for (int i = 0; i < pos.Length; i++)
            {
                // поворот на -angle (по часовой): (x, y) -> (x cos + y sin, -x sin + y cos)
                v[i] = new Vector3(pos[i].x * cos + pos[i].y * sin + ox,
                                   -pos[i].x * sin + pos[i].y * cos + oy, pos[i].z);
            }
            var mesh = new Mesh { hideFlags = HideFlags.HideAndDontSave };
            mesh.vertices = v;
            mesh.uv = uv;
            mesh.triangles = idx;
            c = new Cached { Mesh = mesh, Mat = mat };
            Meshes[def] = c;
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

        private static void Show(HeroController hero, object def)
        {
            EnsureObject(hero);
            var c = Build(def);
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
