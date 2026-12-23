using System;
using System.Collections.Generic;
using System.IO;

namespace AvatarPhotoStudio.Editor
{
    /// <summary>
    /// アニメーション GIF の書き出し(外部ライブラリなし)。
    ///   1. Add でコマ(RGBA、上の行から)を一時ファイルにためる(同時に色の見本を集める)
    ///   2. Finish で、全コマの見本から 1 つのパレット(255 色 + 透明)をメディアンカットで作る
    ///      (コマごとにパレットが変わらないので、色がちらつかない)
    ///   3. 4×4 の規則的なディザ(コマの間で模様が動かない)で色番号にし、LZW で圧縮して書く。無限ループ
    /// 透過:アルファが半分より小さい画素を透明(色番号 0)にする。透過のときは、コマごとに前のコマを消してから描く。
    /// Unity に依存しない(テストしやすいように)
    /// </summary>
    public sealed class GifWriter : IDisposable
    {
        public readonly int Width, Height;
        readonly string _path;
        readonly bool _transparent;
        readonly float _dither;
        readonly int _fps;
        string _tempPath;
        FileStream _temp;
        int _frames;
        // 色の見本(6 bit / ch の色ごとの数)
        readonly Dictionary<int, int> _hist = new Dictionary<int, int>();
        long _samples;

        const int MaxSamplesPerFrame = 40000;
        const int MaxPaletteColors = 255; // 0 番は透明用に空ける

        /// <summary>書いたファイルの大きさ(Finish の後)</summary>
        public long FileBytes { get; private set; }
        public int FrameCount => _frames;
        /// <summary>作ったパレット(Finish の後。0 番は透明用)</summary>
        public byte[] Palette { get; private set; }

        public GifWriter(string path, int width, int height, int fps, bool transparent, float dither = 1f)
        {
            if (width < 1 || height < 1 || width > 65535 || height > 65535) throw new ArgumentOutOfRangeException(nameof(width));
            _path = path;
            Width = width;
            Height = height;
            _fps = Math.Max(1, fps);
            _transparent = transparent;
            _dither = Math.Max(0f, Math.Min(2f, dither));
            _tempPath = path + ".frames.tmp";
            _temp = new FileStream(_tempPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None, 1 << 16);
        }

        /// <summary>1 コマ足す。rgba は Width × Height × 4。flipY なら下の行から並んでいる(Unity のテクスチャ)</summary>
        public void Add(byte[] rgba, bool flipY)
        {
            if (_temp == null) throw new InvalidOperationException("already finished");
            int stride = Width * 4;
            if (rgba == null || rgba.Length < stride * Height) throw new ArgumentException("frame size");
            for (int y = 0; y < Height; y++)
            {
                int src = (flipY ? Height - 1 - y : y) * stride;
                _temp.Write(rgba, src, stride);
            }
            Sample(rgba);
            _frames++;
        }

        void Sample(byte[] rgba)
        {
            int n = Width * Height;
            int step = Math.Max(1, n / MaxSamplesPerFrame);
            // 規則的に間引くと模様と重なるので、ずらしながら拾う
            int offset = (_frames * 7919) % step;
            for (int i = offset; i < n; i += step)
            {
                int p = i * 4;
                if (_transparent && rgba[p + 3] < 128) continue;
                int key = ((rgba[p] >> 2) << 12) | ((rgba[p + 1] >> 2) << 6) | (rgba[p + 2] >> 2);
                _hist.TryGetValue(key, out int c);
                _hist[key] = c + 1;
                _samples++;
            }
        }

        /// <summary>パレットを作って GIF を書く。progress(0〜1)が true を返したら中止(ファイルは消す)。書けたら true</summary>
        public bool Finish(Func<float, bool> progress = null)
        {
            if (_temp == null) throw new InvalidOperationException("already finished");
            bool ok = false;
            try
            {
                Palette = BuildPalette();
                var lookup = new int[1 << 18];
                for (int i = 0; i < lookup.Length; i++) lookup[i] = -1;

                using (var fs = new FileStream(_path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16))
                {
                    WriteHeader(fs);
                    int stride = Width * 4;
                    var frame = new byte[stride * Height];
                    var indices = new byte[Width * Height];
                    var lzw = new LzwEncoder();
                    _temp.Position = 0;
                    for (int f = 0; f < _frames; f++)
                    {
                        if (progress != null && progress((float)f / Math.Max(1, _frames))) return false;
                        ReadFully(_temp, frame);
                        Quantize(frame, indices, lookup);
                        int delay = (int)Math.Round((f + 1) * 100.0 / _fps) - (int)Math.Round(f * 100.0 / _fps);
                        WriteFrame(fs, indices, Math.Max(2, delay), lzw);
                    }
                    fs.WriteByte(0x3B); // 終わり
                    FileBytes = fs.Length;
                }
                ok = true;
                return true;
            }
            finally
            {
                CloseTemp();
                if (!ok) TryDelete(_path);
            }
        }

        public void Dispose()
        {
            if (_temp != null)
            {
                // Finish せずに捨てた(キャンセル・失敗):作りかけを残さない
                CloseTemp();
                TryDelete(_path);
            }
        }

        void CloseTemp()
        {
            _temp?.Dispose();
            _temp = null;
            TryDelete(_tempPath);
        }

        static void TryDelete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

        static void ReadFully(Stream s, byte[] buf)
        {
            int read = 0;
            while (read < buf.Length)
            {
                int n = s.Read(buf, read, buf.Length - read);
                if (n <= 0) throw new EndOfStreamException();
                read += n;
            }
        }

        // ---- パレット(メディアンカット) ---------------------------------------------

        struct Bin { public int R, G, B, Count; }

        sealed class Box
        {
            public int Start, Length;
            public long Weight;
            public double Score;  // 箱の中の色のばらつき(誤差の二乗の和。重み付き)
            public int Axis;      // いちばんばらついている色の軸
        }

        // 色の軸の重み(人の目は緑に敏感、青に鈍い)
        static readonly double[] AxisWeight = { 3.0, 4.0, 2.0 };

        byte[] BuildPalette()
        {
            var bins = new Bin[_hist.Count];
            int k = 0;
            foreach (var kv in _hist)
            {
                // 6 bit の箱の真ん中の色
                bins[k++] = new Bin { R = ((kv.Key >> 12) & 63) * 4 + 2, G = ((kv.Key >> 6) & 63) * 4 + 2, B = (kv.Key & 63) * 4 + 2, Count = kv.Value };
            }

            var palette = new byte[256 * 3];
            if (bins.Length == 0) return palette;

            // ばらつきのいちばん大きい箱を、ばらつきが最も減る所で 2 つに分ける(分散で分けるメディアンカット)
            var boxes = new List<Box> { MakeBox(bins, 0, bins.Length) };
            while (boxes.Count < MaxPaletteColors)
            {
                int best = -1;
                double bestScore = 1e-9;
                for (int i = 0; i < boxes.Count; i++)
                    if (boxes[i].Length > 1 && boxes[i].Score > bestScore) { bestScore = boxes[i].Score; best = i; }
                if (best < 0) break;
                var box = boxes[best];
                int axis = box.Axis;
                Array.Sort(bins, box.Start, box.Length, BinComparer.ByAxis[axis]);
                // 分ける所:左右それぞれのばらつきの和が最小になる所
                double totalW = 0, totalS = 0, totalQ = 0;
                for (int i = box.Start; i < box.Start + box.Length; i++)
                {
                    double v = Channel(bins[i], axis); totalW += bins[i].Count; totalS += v * bins[i].Count; totalQ += v * v * bins[i].Count;
                }
                double w = 0, sum = 0, sq = 0, bestCost = double.MaxValue;
                int split = box.Start + 1;
                for (int i = box.Start; i < box.Start + box.Length - 1; i++)
                {
                    double v = Channel(bins[i], axis);
                    w += bins[i].Count; sum += v * bins[i].Count; sq += v * v * bins[i].Count;
                    if (Channel(bins[i + 1], axis) == v) continue; // 同じ値の間では分けない
                    double rw = totalW - w, rs = totalS - sum, rq = totalQ - sq;
                    double cost = (sq - sum * sum / w) + (rq - rs * rs / Math.Max(1e-9, rw));
                    if (cost < bestCost) { bestCost = cost; split = i + 1; }
                }
                boxes[best] = MakeBox(bins, box.Start, split - box.Start);
                boxes.Add(MakeBox(bins, split, box.Start + box.Length - split));
            }

            for (int i = 0; i < boxes.Count; i++)
            {
                long r = 0, g = 0, b = 0, w = 0;
                var box = boxes[i];
                for (int j = box.Start; j < box.Start + box.Length; j++)
                {
                    r += (long)bins[j].R * bins[j].Count; g += (long)bins[j].G * bins[j].Count; b += (long)bins[j].B * bins[j].Count; w += bins[j].Count;
                }
                if (w == 0) continue;
                int o = (i + 1) * 3;
                palette[o] = (byte)Math.Min(255, (r + w / 2) / w);
                palette[o + 1] = (byte)Math.Min(255, (g + w / 2) / w);
                palette[o + 2] = (byte)Math.Min(255, (b + w / 2) / w);
            }
            _paletteCount = boxes.Count;
            return palette;
        }

        int _paletteCount;

        static int Channel(in Bin b, int axis) => axis == 0 ? b.R : axis == 1 ? b.G : b.B;

        static Box MakeBox(Bin[] bins, int start, int length)
        {
            var box = new Box { Start = start, Length = length };
            double w = 0;
            var s = new double[3];
            var q = new double[3];
            for (int i = start; i < start + length; i++)
            {
                var b = bins[i];
                w += b.Count;
                s[0] += (double)b.R * b.Count; s[1] += (double)b.G * b.Count; s[2] += (double)b.B * b.Count;
                q[0] += (double)b.R * b.R * b.Count; q[1] += (double)b.G * b.G * b.Count; q[2] += (double)b.B * b.B * b.Count;
            }
            box.Weight = (long)w;
            double bestVar = -1;
            for (int a = 0; a < 3; a++)
            {
                double v = w > 0 ? (q[a] - s[a] * s[a] / w) * AxisWeight[a] : 0;
                box.Score += v;
                if (v > bestVar) { bestVar = v; box.Axis = a; }
            }
            return box;
        }

        sealed class BinComparer : IComparer<Bin>
        {
            readonly int _axis;
            BinComparer(int axis) { _axis = axis; }
            public static readonly BinComparer[] ByAxis = { new BinComparer(0), new BinComparer(1), new BinComparer(2) };
            public int Compare(Bin a, Bin b) => _axis == 0 ? a.R.CompareTo(b.R) : _axis == 1 ? a.G.CompareTo(b.G) : a.B.CompareTo(b.B);
        }

        // ---- 色番号へ ----------------------------------------------------------------

        // 4×4 のベイヤー配列(-0.5〜0.5)
        static readonly float[] Bayer =
        {
            0f / 16f - 0.5f, 8f / 16f - 0.5f, 2f / 16f - 0.5f, 10f / 16f - 0.5f,
            12f / 16f - 0.5f, 4f / 16f - 0.5f, 14f / 16f - 0.5f, 6f / 16f - 0.5f,
            3f / 16f - 0.5f, 11f / 16f - 0.5f, 1f / 16f - 0.5f, 9f / 16f - 0.5f,
            15f / 16f - 0.5f, 7f / 16f - 0.5f, 13f / 16f - 0.5f, 5f / 16f - 0.5f,
        };

        void Quantize(byte[] rgba, byte[] indices, int[] lookup)
        {
            float amp = 14f * _dither; // ディザの振れ幅(0〜255 の段階で)
            for (int y = 0; y < Height; y++)
            {
                int row = y * Width;
                for (int x = 0; x < Width; x++)
                {
                    int i = row + x, p = i * 4;
                    if (_transparent && rgba[p + 3] < 128) { indices[i] = 0; continue; }
                    int d = (int)Math.Round(Bayer[((y & 3) << 2) | (x & 3)] * amp);
                    int r = Clamp(rgba[p] + d), g = Clamp(rgba[p + 1] + d), b = Clamp(rgba[p + 2] + d);
                    int key = ((r >> 2) << 12) | ((g >> 2) << 6) | (b >> 2);
                    int idx = lookup[key];
                    if (idx < 0) lookup[key] = idx = Nearest((r & ~3) + 2, (g & ~3) + 2, (b & ~3) + 2);
                    indices[i] = (byte)idx;
                }
            }
        }

        static int Clamp(int v) => v < 0 ? 0 : v > 255 ? 255 : v;

        int Nearest(int r, int g, int b)
        {
            int best = 1;
            long bestD = long.MaxValue;
            var pal = Palette;
            int count = Math.Max(1, _paletteCount);
            for (int i = 1; i <= count; i++)
            {
                int o = i * 3;
                int dr = pal[o] - r, dg = pal[o + 1] - g, db = pal[o + 2] - b;
                long dist = dr * dr * 3L + dg * dg * 4L + db * db * 2L;
                if (dist < bestD) { bestD = dist; best = i; }
            }
            return best;
        }

        // ---- ファイル ----------------------------------------------------------------

        void WriteHeader(Stream s)
        {
            WriteAscii(s, "GIF89a");
            WriteU16(s, Width);
            WriteU16(s, Height);
            s.WriteByte(0xF7); // 大域パレットあり・8 bit・256 色
            s.WriteByte(0);    // 背景の色番号
            s.WriteByte(0);    // 画素の縦横比
            s.Write(Palette, 0, Palette.Length);
            // NETSCAPE2.0:無限ループ
            s.WriteByte(0x21); s.WriteByte(0xFF); s.WriteByte(11);
            WriteAscii(s, "NETSCAPE2.0");
            s.WriteByte(3); s.WriteByte(1); WriteU16(s, 0); s.WriteByte(0);
        }

        void WriteFrame(Stream s, byte[] indices, int delayCs, LzwEncoder lzw)
        {
            // 画像の制御:待ち時間、透過なら前のコマを消して(背景に戻して)から描く
            s.WriteByte(0x21); s.WriteByte(0xF9); s.WriteByte(4);
            s.WriteByte((byte)(_transparent ? (2 << 2) | 1 : (1 << 2)));
            WriteU16(s, delayCs);
            s.WriteByte(0);   // 透明の色番号
            s.WriteByte(0);
            // 画像
            s.WriteByte(0x2C);
            WriteU16(s, 0); WriteU16(s, 0); WriteU16(s, Width); WriteU16(s, Height);
            s.WriteByte(0);
            s.WriteByte(8);   // LZW の最小の符号の長さ
            lzw.Encode(indices, indices.Length, s);
        }

        static void WriteU16(Stream s, int v) { s.WriteByte((byte)(v & 0xFF)); s.WriteByte((byte)((v >> 8) & 0xFF)); }

        static void WriteAscii(Stream s, string text) { foreach (char c in text) s.WriteByte((byte)c); }

        // ---- LZW --------------------------------------------------------------------

        /// <summary>GIF の LZW 圧縮(色番号 8 bit、符号は 12 bit まで、表がいっぱいになったら Clear)</summary>
        public sealed class LzwEncoder
        {
            const int MaxBits = 12, MaxMaxCode = 1 << MaxBits, InitBits = 9;
            const int TableBits = 20; // (prefix 12 bit << 8) | 色番号 8 bit
            readonly int[] _code = new int[1 << TableBits];
            readonly int[] _stamp = new int[1 << TableBits];
            int _gen = 1;
            int _nBits, _maxCode, _freeEnt;
            bool _clearFlag;
            int _accum, _bits;
            readonly byte[] _block = new byte[256];
            int _blockLen;
            Stream _out;

            const int ClearCode = 256, EofCode = 257;

            public void Encode(byte[] pixels, int count, Stream output)
            {
                _out = output;
                _accum = 0; _bits = 0; _blockLen = 0;
                _nBits = InitBits; _maxCode = (1 << _nBits) - 1;
                _freeEnt = ClearCode + 2;
                _clearFlag = false;
                NewTable();
                Output(ClearCode);
                if (count > 0)
                {
                    int ent = pixels[0];
                    for (int i = 1; i < count; i++)
                    {
                        int c = pixels[i];
                        int key = (ent << 8) | c;
                        if (_stamp[key] == _gen) { ent = _code[key]; continue; }
                        Output(ent);
                        ent = c;
                        if (_freeEnt < MaxMaxCode)
                        {
                            _code[key] = _freeEnt++;
                            _stamp[key] = _gen;
                        }
                        else
                        {
                            // 表がいっぱい:Clear を出して作り直す
                            NewTable();
                            _freeEnt = ClearCode + 2;
                            _clearFlag = true;
                            Output(ClearCode);
                        }
                    }
                    Output(ent);
                }
                Output(EofCode);
                FlushBits();
                FlushBlock();
                output.WriteByte(0); // 画像のデータの終わり
            }

            void NewTable()
            {
                _gen++;
                if (_gen == int.MaxValue) { Array.Clear(_stamp, 0, _stamp.Length); _gen = 1; }
            }

            void Output(int code)
            {
                _accum |= code << _bits;
                _bits += _nBits;
                while (_bits >= 8)
                {
                    AddByte((byte)(_accum & 0xFF));
                    _accum >>= 8;
                    _bits -= 8;
                }
                // 符号の長さを上げる(デコーダと同じ時点で)
                if (_freeEnt > _maxCode || _clearFlag)
                {
                    if (_clearFlag)
                    {
                        _nBits = InitBits;
                        _maxCode = (1 << _nBits) - 1;
                        _clearFlag = false;
                    }
                    else
                    {
                        _nBits++;
                        _maxCode = _nBits == MaxBits ? MaxMaxCode : (1 << _nBits) - 1;
                    }
                }
            }

            void FlushBits()
            {
                while (_bits > 0)
                {
                    AddByte((byte)(_accum & 0xFF));
                    _accum >>= 8;
                    _bits -= 8;
                }
                _bits = 0;
                _accum = 0;
            }

            void AddByte(byte b)
            {
                _block[_blockLen++] = b;
                if (_blockLen >= 255) FlushBlock();
            }

            void FlushBlock()
            {
                if (_blockLen == 0) return;
                _out.WriteByte((byte)_blockLen);
                _out.Write(_block, 0, _blockLen);
                _blockLen = 0;
            }
        }
    }
}
