using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEngine;

namespace AvatarPhotoStudio.Editor
{
    /// <summary>
    /// LUT(色の対応表)を読み込んで 3D テクスチャにする。
    ///   .cube … Adobe / Resolve 形式の 3D LUT(LUT_3D_SIZE 2〜64、DOMAIN_MIN/MAX 対応。1D LUT は非対応)
    ///   .png  … 横並びの LUT(縦 N・横 N×N。例 256×16、1024×32。左から青の段、各段の中は左→右が赤・下→上が緑。
    ///           上→下が緑の画像もあるので、左上と左下の色で向きを見分ける)
    /// 色は PNG の値のまま引く(sRGB の値を入れて sRGB の値が出る LUT を想定。多くの写真用の LUT はこの形)
    /// </summary>
    public static class CubeLut
    {
        public const int MaxSize = 64;

        /// <summary>読み込んで 3D テクスチャを作る(呼び出し側で破棄する)。読めないときは null と理由</summary>
        public static Texture3D Load(string path, out string error)
        {
            error = null;
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) { error = "LUT のファイルが見つかりません。"; return null; }
                string ext = Path.GetExtension(path).ToLowerInvariant();
                Color[] colors; int size;
                if (ext == ".cube") colors = ParseCube(File.ReadAllLines(path), out size, out error);
                else if (ext == ".png" || ext == ".jpg" || ext == ".jpeg") colors = ParseStrip(File.ReadAllBytes(path), out size, out error);
                else { error = "LUT は .cube か .png を選んでください。"; return null; }
                if (colors == null) return null;
                return Make(colors, size);
            }
            catch (Exception e)
            {
                error = "LUT を読み込めませんでした: " + e.Message;
                return null;
            }
        }

        /// <summary>何もしない LUT(大きさ 2)。LUT を使わないときもシェーダーに渡しておく</summary>
        public static Texture3D Identity()
        {
            var c = new Color[8];
            for (int b = 0; b < 2; b++) for (int g = 0; g < 2; g++) for (int r = 0; r < 2; r++) c[r + g * 2 + b * 4] = new Color(r, g, b, 1);
            return Make(c, 2);
        }

        static Texture3D Make(Color[] colors, int size)
        {
            var tex = new Texture3D(size, size, size, TextureFormat.RGBAHalf, false)
            {
                name = "PhotoStudio_Lut", hideFlags = HideFlags.HideAndDontSave,
                wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear,
            };
            tex.SetPixels(colors);
            tex.Apply(false);
            return tex;
        }

        /// <summary>.cube を読む。並びは赤がいちばん速く変わる(r + g*N + b*N*N)= Texture3D の並びと同じ</summary>
        public static Color[] ParseCube(IEnumerable<string> lines, out int size, out string error)
        {
            size = 0; error = null;
            var min = Vector3.zero; var max = Vector3.one;
            var list = new List<Color>();
            var inv = CultureInfo.InvariantCulture;
            foreach (var raw in lines)
            {
                string line = raw.Trim();
                if (line.Length == 0 || line[0] == '#') continue;
                var parts = line.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
                string key = parts[0].ToUpperInvariant();
                if (key == "TITLE") continue;
                if (key == "LUT_1D_SIZE") { error = "1D の LUT には対応していません(3D の .cube を選んでください)。"; return null; }
                if (key == "LUT_3D_SIZE") { size = int.Parse(parts[1], inv); continue; }
                if (key == "DOMAIN_MIN" && parts.Length >= 4) { min = new Vector3(float.Parse(parts[1], inv), float.Parse(parts[2], inv), float.Parse(parts[3], inv)); continue; }
                if (key == "DOMAIN_MAX" && parts.Length >= 4) { max = new Vector3(float.Parse(parts[1], inv), float.Parse(parts[2], inv), float.Parse(parts[3], inv)); continue; }
                if (key == "LUT_3D_INPUT_RANGE" && parts.Length >= 3)
                {
                    float a = float.Parse(parts[1], inv), b = float.Parse(parts[2], inv);
                    min = new Vector3(a, a, a); max = new Vector3(b, b, b); continue;
                }
                if (parts.Length < 3 || !(char.IsDigit(parts[0][0]) || parts[0][0] == '-' || parts[0][0] == '.')) continue; // 知らない項目は飛ばす
                list.Add(new Color(float.Parse(parts[0], inv), float.Parse(parts[1], inv), float.Parse(parts[2], inv), 1f));
            }
            if (size < 2 || size > MaxSize) { error = $"LUT の大きさ({size})に対応していません(2〜{MaxSize})。"; return null; }
            if (list.Count != size * size * size) { error = $"LUT の値の数が合いません({list.Count} / {size * size * size})。"; return null; }
            // 出力の範囲は 0〜1 に直す(DOMAIN は入力の範囲だが、出力も同じ範囲で書かれていることが多い)
            if (min != Vector3.zero || max != Vector3.one)
            {
                for (int i = 0; i < list.Count; i++)
                {
                    var c = list[i];
                    list[i] = new Color(Mathf.InverseLerp(min.x, max.x, c.r), Mathf.InverseLerp(min.y, max.y, c.g), Mathf.InverseLerp(min.z, max.z, c.b), 1f);
                }
            }
            return list.ToArray();
        }

        /// <summary>横並びの PNG を読む(縦 N・横 N×N)</summary>
        public static Color[] ParseStrip(byte[] png, out int size, out string error)
        {
            size = 0; error = null;
            var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false, true);
            try
            {
                if (!tex.LoadImage(png)) { error = "LUT の画像を読み込めませんでした。"; return null; }
                int n = tex.height;
                if (n < 2 || n > MaxSize || tex.width != n * n) { error = $"横並びの LUT は「縦 N・横 N×N」の画像にしてください(今は {tex.width}×{tex.height})。"; return null; }
                size = n;
                var px = tex.GetPixels32(); // 下の行から
                // 向き:緑が上へ増える(Unity の標準)なら左下が黒・左上が緑。逆の画像は上下を反転して読む
                var bottomLeft = px[0];
                var topLeft = px[(n - 1) * tex.width];
                bool greenUp = topLeft.g >= bottomLeft.g;
                var colors = new Color[n * n * n];
                for (int b = 0; b < n; b++)
                for (int g = 0; g < n; g++)
                for (int r = 0; r < n; r++)
                {
                    int y = greenUp ? g : n - 1 - g;
                    var c = px[y * tex.width + b * n + r];
                    colors[r + g * n + b * n * n] = new Color(c.r / 255f, c.g / 255f, c.b / 255f, 1f);
                }
                return colors;
            }
            finally { UnityEngine.Object.DestroyImmediate(tex); }
        }
    }
}
