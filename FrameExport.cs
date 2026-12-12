using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using BepInEx;
using UnityEngine;

namespace NeedleUpthrow
{
    /// <summary>
    /// Выгрузка кадров анимаций Hornet в PNG, чтобы автор мог взять их за основу для своих рисунков.
    /// Кадры лежат в атласах игры (текстурах), в DLL их нет, поэтому выгрузка работает на компьютере игрока.
    /// Результат: BepInEx\needle-upthrow-frames\ (PNG по кадрам и manifest.txt). Это графика игры:
    /// она остаётся у автора и не попадает ни в репозиторий, ни в архив мода.
    /// Все кадры лежат на общем холсте, точка (0,0) героя в одном и том же пикселе, поэтому кадры можно
    /// накладывать друг на друга и анимация не «прыгает».
    /// Работает через reflection: типы tk2d к проекту не подключены.
    /// </summary>
    internal static class FrameExport
    {
        private sealed class Frame
        {
            public string Clip, Name;
            public int Index;
            public Vector3[] Pos;
            public Vector2[] Uv;
            public Texture Tex;
            public float MinX, MaxX, MinY, MaxY;
        }

        internal static void Run(HeroController hero)
        {
            string dir = Path.Combine(Paths.BepInExRootPath, "needle-upthrow-frames-3");
            string manifestPath = Path.Combine(dir, "manifest.txt");
            if (File.Exists(manifestPath) && !Plugin.FramesForce.Value)
            {
                Plugin.Log.LogInfo("Frame export: already done (" + dir + "), set [Frames] Force=true to redo");
                return;
            }
            Directory.CreateDirectory(dir);
            foreach (var old in Directory.GetFiles(dir, "*.png")) File.Delete(old);

            var animType = Recon.FindType("tk2dSpriteAnimator");
            if (animType == null) { Plugin.Log.LogWarning("Frame export: tk2dSpriteAnimator not found"); return; }

            var wanted = Plugin.FramesClips.Value.Split(',').Select(s => s.Trim()).Where(s => s.Length > 0).ToList();
            string libFilter = Plugin.FramesLibrary.Value.Trim();
            var log = new StringBuilder();
            var allClips = new StringBuilder();
            var frames = new List<Frame>();
            var seenLibs = new HashSet<object>();

            foreach (var anim in hero.GetComponentsInChildren(animType, true))
            {
                var lib = Recon.Get(anim, "Library");
                if (lib == null || !seenLibs.Add(lib)) continue;
                string libName = ((UnityEngine.Object)lib).name;
                if (libFilter.Length > 0 && !string.Equals(libName, libFilter, StringComparison.OrdinalIgnoreCase)) continue;
                var clips = Recon.Get(lib, "clips") as Array;
                if (clips == null) continue;
                var names = new List<string>();
                foreach (var clip in clips)
                {
                    string cname = Recon.Get(clip, "name") as string;
                    if (cname != null) names.Add(cname);
                    if (cname == null || !wanted.Contains(cname)) continue;
                    var fr = Recon.Get(clip, "frames") as Array;
                    if (fr == null) continue;
                    for (int i = 0; i < fr.Length; i++)
                    {
                        var f = Collect(fr.GetValue(i), cname, i, log);
                        if (f != null) frames.Add(f);
                    }
                    log.AppendLine($"clip \"{cname}\" ({libName}): fps={Recon.Get(clip, "fps")}, frames={fr.Length}, wrap={Recon.Get(clip, "wrapMode")}");
                }
                allClips.AppendLine($"library \"{libName}\" ({names.Count} clips): " + string.Join(", ", names.ToArray()));
            }
            if (frames.Count == 0)
            {
                Plugin.Log.LogWarning("Frame export: no frames found for: " + string.Join(", ", wanted.ToArray()) + "\n" + log);
                return;
            }

            // общий холст: объединение рамок всех кадров, точка (0,0) героя в одном пикселе
            float minX = frames.Min(f => f.MinX) - 0.1f, maxX = frames.Max(f => f.MaxX) + 0.1f;
            float minY = frames.Min(f => f.MinY) - 0.1f, maxY = frames.Max(f => f.MaxY) + 0.1f;
            float ppu = Mathf.Max(1f, Plugin.FramesScale.Value * frames.Max(f => PixelsPerUnit(f)));
            int w = Mathf.CeilToInt((maxX - minX) * ppu), h = Mathf.CeilToInt((maxY - minY) * ppu);
            int originX = Mathf.RoundToInt(-minX * ppu), originY = Mathf.RoundToInt(maxY * ppu);

            var atlases = new Dictionary<Texture, Color32[]>();
            var atlasSize = new Dictionary<Texture, Vector2Int>();
            int written = 0;
            var sbm = new StringBuilder();
            sbm.AppendLine($"# {PluginInfo.Name} {PluginInfo.Version}: frames exported {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
            sbm.AppendLine("# Это графика игры. Она нужна только как основа для рисунка и не должна попадать в репозиторий и в архив мода.");
            sbm.AppendLine($"canvas: {w}x{h} px, {ppu:F2} px per game unit");
            sbm.AppendLine($"origin (hero position, the point (0,0)) is at pixel x={originX}, y={originY} from the top-left corner, in every file");
            sbm.AppendLine("frames face LEFT (that is how the game draws them; facing right is the same image mirrored)");
            sbm.AppendLine();
            sbm.Append(log.ToString());
            sbm.AppendLine();
            sbm.AppendLine("# все клипы в библиотеках героя:");
            sbm.Append(allClips.ToString());
            sbm.AppendLine();

            foreach (var f in frames)
            {
                try
                {
                    if (!atlases.TryGetValue(f.Tex, out var pixels))
                    {
                        pixels = ReadTexture(f.Tex, out var size);
                        atlases[f.Tex] = pixels;
                        atlasSize[f.Tex] = size;
                    }
                    var img = Render(f, pixels, atlasSize[f.Tex], w, h, ppu, minX, maxY);
                    string file = $"{Safe(f.Clip)}_{f.Index:D2}_{Safe(f.Name)}.png";
                    File.WriteAllBytes(Path.Combine(dir, file), Png.Encode(img, w, h));
                    sbm.AppendLine($"{file}   clip \"{f.Clip}\" frame {f.Index}, sprite \"{f.Name}\"");
                    written++;
                }
                catch (Exception e)
                {
                    sbm.AppendLine($"!! {f.Clip} frame {f.Index} ({f.Name}) failed: {e.Message}");
                    Plugin.Log.LogError($"Frame export: {f.Clip} #{f.Index}: {e}");
                }
            }
            File.WriteAllText(manifestPath, sbm.ToString(), new UTF8Encoding(false));
            Plugin.Log.LogInfo($"Frame export: {written}/{frames.Count} frames written to {dir} (canvas {w}x{h})");
        }

        private static string Safe(string s)
        {
            foreach (var c in Path.GetInvalidFileNameChars()) s = s.Replace(c, '_');
            return s.Replace(' ', '_');
        }

        private static Frame Collect(object frame, string clip, int index, StringBuilder log)
        {
            try
            {
                var coll = Recon.Get(frame, "spriteCollection");
                int id = Recon.Get(frame, "spriteId") is int n ? n : -1;
                var defs = Recon.Get(coll, "spriteDefinitions") as Array;
                if (defs == null || id < 0 || id >= defs.Length) return null;
                var def = defs.GetValue(id);
                var pos = Recon.Get(def, "positions") as Vector3[];
                var uv = Recon.Get(def, "uvs") as Vector2[];
                var mat = Recon.Get(def, "material") as Material ?? Recon.Get(def, "materialInst") as Material;
                if (pos == null || uv == null || mat == null || mat.mainTexture == null || pos.Length < 3 || pos.Length != uv.Length)
                {
                    log.AppendLine($"!! {clip} frame {index}: no usable geometry (pos={pos?.Length}, uv={uv?.Length}, material={(mat != null)})");
                    return null;
                }
                return new Frame
                {
                    Clip = clip, Index = index, Name = Recon.Get(def, "name") as string ?? "sprite",
                    Pos = pos, Uv = uv, Tex = mat.mainTexture,
                    MinX = pos.Min(p => p.x), MaxX = pos.Max(p => p.x),
                    MinY = pos.Min(p => p.y), MaxY = pos.Max(p => p.y),
                };
            }
            catch (Exception e)
            {
                log.AppendLine($"!! {clip} frame {index}: {e.Message}");
                return null;
            }
        }

        /// <summary>Сколько пикселей атласа приходится на единицу мира у этого спрайта.</summary>
        private static float PixelsPerUnit(Frame f)
        {
            var ts = new Vector2(f.Tex.width, f.Tex.height);
            float world = Vector2.Distance(f.Pos[0], f.Pos[1]);
            float tex = Vector2.Distance(Vector2.Scale(f.Uv[0], ts), Vector2.Scale(f.Uv[1], ts));
            if (world < 1e-4f)
            {
                world = Vector2.Distance(f.Pos[0], f.Pos[2]);
                tex = Vector2.Distance(Vector2.Scale(f.Uv[0], ts), Vector2.Scale(f.Uv[2], ts));
            }
            return world < 1e-4f ? 100f : tex / world;
        }

        // ---------- чтение текстуры (она может быть нечитаемой, поэтому через RenderTexture) ----------

        private static Color32[] ReadTexture(Texture tex, out Vector2Int size)
        {
            var rt = RenderTexture.GetTemporary(tex.width, tex.height, 0, RenderTextureFormat.ARGB32);
            var prev = RenderTexture.active;
            try
            {
                Graphics.Blit(tex, rt);
                RenderTexture.active = rt;
                var t = new Texture2D(tex.width, tex.height, TextureFormat.RGBA32, false);
                t.ReadPixels(new Rect(0, 0, tex.width, tex.height), 0, 0);
                var px = t.GetPixels32();
                UnityEngine.Object.Destroy(t);
                size = new Vector2Int(tex.width, tex.height);
                return px;
            }
            finally
            {
                RenderTexture.active = prev;
                RenderTexture.ReleaseTemporary(rt);
            }
        }

        // ---------- рисование кадра на холст ----------

        /// <summary>
        /// Аффинное соответствие «точка мира → координаты в текстуре» по вершинам спрайта (метод наименьших
        /// квадратов), поэтому работает и для повёрнутых в атласе спрайтов (tk2d хранит часть спрайтов повёрнутыми).
        /// Результат строка за строкой снизу вверх, как ждёт <see cref="Png.Encode"/>.
        /// </summary>
        private static Color32[] Render(Frame f, Color32[] atlas, Vector2Int size, int w, int h, float ppu, float minX, float maxY)
        {
            Solve(f.Pos, f.Uv, out float a, out float b, out float c, out float d, out float e, out float g);
            var outPx = new Color32[w * h];
            for (int cy = 0; cy < h; cy++)
            {
                float wy = maxY - (cy + 0.5f) / ppu;
                if (wy < f.MinY - 1e-4f || wy > f.MaxY + 1e-4f) continue;
                for (int cx = 0; cx < w; cx++)
                {
                    float wx = minX + (cx + 0.5f) / ppu;
                    if (wx < f.MinX - 1e-4f || wx > f.MaxX + 1e-4f) continue;
                    float u = (a * wx + b * wy + c) * size.x - 0.5f;
                    float v = (d * wx + e * wy + g) * size.y - 0.5f;
                    outPx[(h - 1 - cy) * w + cx] = Bilinear(atlas, size, u, v);
                }
            }
            return outPx;
        }

        private static Color32 Bilinear(Color32[] px, Vector2Int s, float u, float v)
        {
            int x0 = Mathf.Clamp(Mathf.FloorToInt(u), 0, s.x - 1), y0 = Mathf.Clamp(Mathf.FloorToInt(v), 0, s.y - 1);
            int x1 = Mathf.Min(x0 + 1, s.x - 1), y1 = Mathf.Min(y0 + 1, s.y - 1);
            float fx = Mathf.Clamp01(u - x0), fy = Mathf.Clamp01(v - y0);
            Color32 c00 = px[y0 * s.x + x0], c10 = px[y0 * s.x + x1], c01 = px[y1 * s.x + x0], c11 = px[y1 * s.x + x1];
            // смешиваем с учётом альфы, чтобы у краёв не было тёмной каймы
            float a00 = c00.a * (1 - fx) * (1 - fy), a10 = c10.a * fx * (1 - fy), a01 = c01.a * (1 - fx) * fy, a11 = c11.a * fx * fy;
            float a = a00 + a10 + a01 + a11;
            if (a < 1e-3f) return new Color32(0, 0, 0, 0);
            float r = (c00.r * a00 + c10.r * a10 + c01.r * a01 + c11.r * a11) / a;
            float gr = (c00.g * a00 + c10.g * a10 + c01.g * a01 + c11.g * a11) / a;
            float bl = (c00.b * a00 + c10.b * a10 + c01.b * a01 + c11.b * a11) / a;
            return new Color32((byte)Mathf.Clamp(r, 0, 255), (byte)Mathf.Clamp(gr, 0, 255),
                               (byte)Mathf.Clamp(bl, 0, 255), (byte)Mathf.Clamp(a, 0, 255));
        }

        private static void Solve(Vector3[] pos, Vector2[] uv, out float a, out float b, out float c,
                                  out float d, out float e, out float g)
        {
            // нормальные уравнения для u = a*x + b*y + c (и так же для v)
            double sxx = 0, sxy = 0, sx = 0, syy = 0, sy = 0, n = pos.Length;
            double sxu = 0, syu = 0, su = 0, sxv = 0, syv = 0, sv = 0;
            for (int i = 0; i < pos.Length; i++)
            {
                double x = pos[i].x, y = pos[i].y, u = uv[i].x, v = uv[i].y;
                sxx += x * x; sxy += x * y; sx += x; syy += y * y; sy += y;
                sxu += x * u; syu += y * u; su += u; sxv += x * v; syv += y * v; sv += v;
            }
            Cramer(sxx, sxy, sx, sxy, syy, sy, sx, sy, n, sxu, syu, su, out double ra, out double rb, out double rc);
            Cramer(sxx, sxy, sx, sxy, syy, sy, sx, sy, n, sxv, syv, sv, out double rd, out double re, out double rg);
            a = (float)ra; b = (float)rb; c = (float)rc; d = (float)rd; e = (float)re; g = (float)rg;
        }

        private static void Cramer(double a11, double a12, double a13, double a21, double a22, double a23,
                                   double a31, double a32, double a33, double b1, double b2, double b3,
                                   out double x, out double y, out double z)
        {
            double det = a11 * (a22 * a33 - a23 * a32) - a12 * (a21 * a33 - a23 * a31) + a13 * (a21 * a32 - a22 * a31);
            if (Math.Abs(det) < 1e-12) throw new InvalidOperationException("degenerate sprite geometry");
            x = (b1 * (a22 * a33 - a23 * a32) - a12 * (b2 * a33 - a23 * b3) + a13 * (b2 * a32 - a22 * b3)) / det;
            y = (a11 * (b2 * a33 - a23 * b3) - b1 * (a21 * a33 - a23 * a31) + a13 * (a21 * b3 - b2 * a31)) / det;
            z = (a11 * (a22 * b3 - b2 * a32) - a12 * (a21 * b3 - b2 * a31) + b1 * (a21 * a32 - a22 * a31)) / det;
        }
    }

    /// <summary>Минимальный кодировщик PNG (RGBA 8 бит): модуль изображений Unity 6 к проекту не подключается.</summary>
    internal static class Png
    {
        private static uint[] _crcTable;

        /// <param name="bottomUp">Пиксели строками снизу вверх, как в Unity.</param>
        internal static byte[] Encode(Color32[] bottomUp, int w, int h)
        {
            var raw = new byte[(w * 4 + 1) * h];
            for (int y = 0; y < h; y++)
            {
                int row = y * (w * 4 + 1);
                raw[row] = 0;
                int src = (h - 1 - y) * w;
                for (int x = 0; x < w; x++)
                {
                    var c = bottomUp[src + x];
                    int i = row + 1 + x * 4;
                    raw[i] = c.r; raw[i + 1] = c.g; raw[i + 2] = c.b; raw[i + 3] = c.a;
                }
            }
            byte[] z;
            using (var ms = new MemoryStream())
            {
                ms.WriteByte(0x78); ms.WriteByte(0x9C);
                using (var ds = new DeflateStream(ms, CompressionMode.Compress, true)) ds.Write(raw, 0, raw.Length);
                uint a = 1, b = 0;
                foreach (var v in raw) { a = (a + v) % 65521; b = (b + a) % 65521; }
                uint ad = (b << 16) | a;
                ms.WriteByte((byte)(ad >> 24)); ms.WriteByte((byte)(ad >> 16)); ms.WriteByte((byte)(ad >> 8)); ms.WriteByte((byte)ad);
                z = ms.ToArray();
            }
            using (var o = new MemoryStream())
            {
                o.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }, 0, 8);
                var ihdr = new byte[13];
                Be(ihdr, 0, (uint)w); Be(ihdr, 4, (uint)h);
                ihdr[8] = 8; ihdr[9] = 6;
                Chunk(o, "IHDR", ihdr);
                Chunk(o, "IDAT", z);
                Chunk(o, "IEND", new byte[0]);
                return o.ToArray();
            }
        }

        private static void Be(byte[] b, int i, uint v)
        {
            b[i] = (byte)(v >> 24); b[i + 1] = (byte)(v >> 16); b[i + 2] = (byte)(v >> 8); b[i + 3] = (byte)v;
        }

        private static void Chunk(Stream o, string type, byte[] data)
        {
            var len = new byte[4]; Be(len, 0, (uint)data.Length); o.Write(len, 0, 4);
            var td = new byte[4 + data.Length];
            for (int i = 0; i < 4; i++) td[i] = (byte)type[i];
            Buffer.BlockCopy(data, 0, td, 4, data.Length);
            o.Write(td, 0, td.Length);
            var crc = new byte[4]; Be(crc, 0, Crc(td)); o.Write(crc, 0, 4);
        }

        private static uint Crc(byte[] d)
        {
            if (_crcTable == null)
            {
                _crcTable = new uint[256];
                for (uint n = 0; n < 256; n++)
                {
                    uint c = n;
                    for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
                    _crcTable[n] = c;
                }
            }
            uint r = 0xFFFFFFFFu;
            foreach (var b in d) r = _crcTable[(r ^ b) & 0xFF] ^ (r >> 8);
            return r ^ 0xFFFFFFFFu;
        }
    }
}
