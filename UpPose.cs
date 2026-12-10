using System;
using System.IO;
using System.Reflection;
using UnityEngine;

namespace NeedleUpthrow
{
    /// <summary>
    /// Рисует позы Hornet для броска вверх. Пока идёт бросок вверх, родной спрайт Hornet скрывается, а на его
    /// месте показывается картинка из папки frames рядом с DLL (по кадру родной анимации: замах, бросок, рывок,
    /// ловля). Картинки лежат на холсте 478x294, точка героя в пикселе (172, 167), 64 пикселя на игровую единицу,
    /// лицом влево (вправо отражает масштаб героя).
    /// Если картинок нет, мод работает как раньше: с родными горизонтальными позами.
    /// Рисование как в Hunter's Grace: меш с шейдером Sprites/Default, тот же слой и порядок сортировки, что у Hornet.
    /// </summary>
    internal static class UpPose
    {
        private const float CanvasW = 478f, CanvasH = 294f, OriginX = 172f, OriginY = 167f, Ppu = 64f;

        private static readonly string[] Names = { "up_antic_1", "up_antic_2", "up_throw", "up_dash", "up_catch_1", "up_catch_2" };
        private static Texture2D[] _tex;
        private static bool _loadTried;

        private static GameObject _go;
        private static MeshRenderer _mr;
        private static Material _mat;
        private static Renderer _heroR;
        private static bool _heroHidden;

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
                int pose = hero != null && Plugin.UpPoses.Value && UpThrow.WantsUpPose ? CurrentPose(hero) : -1;
                if (pose < 0) { Hide(); return; }
                if (!Load()) { Hide(); return; }
                Show(hero, pose);
            }
            catch (Exception e)
            {
                Hide();
                if (!_warned) { _warned = true; Plugin.Log.LogError("UpPose failed, showing the normal sprite: " + e); }
            }
        }

        // ---------- какая поза сейчас ----------

        private static int CurrentPose(HeroController hero)
        {
            if (_animType == null) _animType = Recon.FindType("tk2dSpriteAnimator");
            if (_animType == null) return -1;
            if (_animator == null || _animatorFor != hero)
            {
                _animator = hero.GetComponent(_animType);
                _animatorFor = hero;
                _curClip = _animType.GetProperty("CurrentClip", BindingFlags.Public | BindingFlags.Instance);
                _curFrame = _animType.GetProperty("CurrentFrame", BindingFlags.Public | BindingFlags.Instance);
                if (_animator == null || _curClip == null || _curFrame == null)
                {
                    if (!_warned) { _warned = true; Plugin.Log.LogWarning("UpPose: animator, CurrentClip or CurrentFrame not found"); }
                    return -1;
                }
            }
            if (_animator == null || _curClip == null || _curFrame == null) return -1;
            var clip = _curClip.GetValue(_animator, null);
            string name = Recon.Get(clip, "name") as string;
            int frame = (int)_curFrame.GetValue(_animator, null);
            switch (name)
            {
                case "Harpoon Antic": return frame >= 2 ? 1 : 0;
                case "Harpoon Throw": return 2;
                case "Harpoon Dash": return 3;
                case "Harpoon Catch": return frame >= 1 ? 5 : 4;
                default: return -1;
            }
        }

        // ---------- картинки ----------

        private static bool Load()
        {
            if (_tex != null) return true;
            if (_loadTried) return false;
            _loadTried = true;
            string dir = Path.Combine(Path.GetDirectoryName(Plugin.PluginPath), "frames");
            var list = new Texture2D[Names.Length];
            for (int i = 0; i < Names.Length; i++)
            {
                string path = Path.Combine(dir, Names[i] + ".png");
                if (!File.Exists(path))
                {
                    Plugin.Log.LogInfo($"UpPose: {path} not found, native poses are used");
                    return false;
                }
                var t = new Texture2D(2, 2, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };
                if (!LoadImageBytes(t, File.ReadAllBytes(path)))
                {
                    Plugin.Log.LogWarning("UpPose: cannot read " + path);
                    return false;
                }
                t.filterMode = FilterMode.Bilinear;
                t.wrapMode = TextureWrapMode.Clamp;
                list[i] = t;
            }
            _tex = list;
            Plugin.Log.LogInfo("UpPose: " + Names.Length + " frames loaded from " + dir);
            return true;
        }

        // ImageConversion вызывается через рефлексию: модуль Unity 6 собран под netstandard 2.1
        private static MethodInfo _loadImage;

        private static bool LoadImageBytes(Texture2D tex, byte[] data)
        {
            if (_loadImage == null)
            {
                var type = Type.GetType("UnityEngine.ImageConversion, UnityEngine.ImageConversionModule");
                if (type == null)
                    foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
                    {
                        type = asm.GetType("UnityEngine.ImageConversion");
                        if (type != null) break;
                    }
                _loadImage = type?.GetMethod("LoadImage", BindingFlags.Public | BindingFlags.Static,
                    null, new[] { typeof(Texture2D), typeof(byte[]) }, null);
            }
            return _loadImage != null && (bool)_loadImage.Invoke(null, new object[] { tex, data });
        }

        // ---------- показ ----------

        private static void EnsureObject(HeroController hero)
        {
            if (_go != null && _go.transform.parent == hero.transform) return;
            if (_go != null) UnityEngine.Object.Destroy(_go);
            var shader = Shader.Find("Sprites/Default") ?? Shader.Find("UI/Default");
            if (shader == null) throw new InvalidOperationException("no sprite shader");
            _go = new GameObject("NeedleUpthrowPose") { layer = hero.gameObject.layer };
            _go.transform.SetParent(hero.transform, false);
            var mesh = new Mesh();
            float x0 = -OriginX / Ppu, x1 = (CanvasW - OriginX) / Ppu;
            float y0 = (OriginY - CanvasH) / Ppu, y1 = OriginY / Ppu;
            mesh.vertices = new[] { new Vector3(x0, y0), new Vector3(x1, y0), new Vector3(x0, y1), new Vector3(x1, y1) };
            mesh.uv = new[] { new Vector2(0, 0), new Vector2(1, 0), new Vector2(0, 1), new Vector2(1, 1) };
            mesh.triangles = new[] { 0, 2, 1, 2, 3, 1 };
            mesh.hideFlags = HideFlags.HideAndDontSave;
            _go.AddComponent<MeshFilter>().sharedMesh = mesh;
            _mat = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            _mr = _go.AddComponent<MeshRenderer>();
            _mr.sharedMaterial = _mat;
            _mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            _mr.receiveShadows = false;
            _heroR = hero.GetComponent<Renderer>();
        }

        private static void Show(HeroController hero, int pose)
        {
            EnsureObject(hero);
            if (_heroR != null)
            {
                _mr.sortingLayerID = _heroR.sortingLayerID;
                _mr.sortingOrder = _heroR.sortingOrder;
            }
            _go.transform.localPosition = new Vector3(0f, 0f, -0.01f);
            _mat.mainTexture = _tex[pose];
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
